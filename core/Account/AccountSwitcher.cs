using NG_bear.core.Capture;
using NG_bear.core.Input;
using NG_bear.core.Logging;
using NG_bear.core.Recognition;
using NG_bear.core.Window;
using OpenCvSharp;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace NG_bear.core.Account
{
    public class AccountSwitcher : IAccountSwitcher, IDisposable
    {
        // 清空输入框：游戏是自绘输入框，不认 Ctrl+A，双击也不保证全选，
        // 但点击位置落在文字右侧时光标在末尾，退格能一路删干净。
        // 账号最长 12 位，20 次足够；一次批量发送，几乎不花时间。
        private const uint VK_BACK = 0x08;
        private const int ClearBackspaces = 20;

        private const int SwitchTimeoutMs = 15000;   // 整个切换的总时限
        private const int MouseLockMs = 5000;        // 鼠标锁保险时长（每次输入前续期）
        private const int ForegroundWaitMs = 1500;   // 等游戏窗口拿到前台
        private const int VerifyTimeoutMs = 2500;    // 单次输入后的校验时限
        private const int VerifyPollMs = 100;        // 校验轮询间隔
        private const int RowHeight = 60;            // 校验时截取的输入框行高
        private const int TypeKeyDelayMs = 45;       // 逐字输入的段间间隔（太快游戏会丢字）
        private const int RetryKeyDelayMs = 80;      // 重试时再放慢一档
        private const double StandardThreshold = 0.8;
        private const int ChangedPixelThreshold = 30; // 密码掩码：变化像素数达到这个值算输入生效

        // 点击高度比例（相对模板高度）：模板是输入框右端的竖条，
        // 账号模板里账号框在上半部（0.30 落在框内），密码模板里密码框在下半部（0.70 落在框内）
        private const double UserBoxClickRatio = 0.30;
        private const double PassBoxClickRatio = 0.70;

        private readonly IWindowManager _windowManager;
        private readonly IScreenCapture _capture;
        private readonly ITemplateMatcher _matcher;
        private readonly IOcrEngine _ocrEngine;
        private readonly IInputSimulator _inputSimulator;
        private readonly ILogService _logService;

        private readonly Mat _usernameTemplate;
        private readonly Mat _passwordTemplate;

        // 窗口尺寸变化后的兜底模板（和状态机保持同一组比例）：
        // 定位现在完全依赖模板匹配，缩放后原尺寸模板对不上时用它们再认一次
        private readonly (double Scale, Mat User, Mat Pass)[] _scaledTemplates;

        // 切号期间临时锁鼠标：用户手一动，光标不会被带走
        private readonly MouseLockService _mouseLock = new();

        // 防重入：HUD 切号和主页「启动并切换」都是即发即忘，
        // 两条切换线程交错会互相覆盖坐标、把 A 的账号打进 B 的框
        private int _switching;
        private long _deadline;

        public AccountSwitcher(
            IWindowManager windowManager,
            IScreenCapture capture,
            ITemplateMatcher matcher,
            IOcrEngine ocrEngine,
            IInputSimulator inputSimulator,
            ILogService logService,
            string usernameTemplatePath,
            string passwordTemplatePath)
        {
            _windowManager = windowManager;
            _capture = capture;
            _matcher = matcher;
            _ocrEngine = ocrEngine;
            _inputSimulator = inputSimulator;
            _logService = logService;

            // 模板图只在构造时加载一次，之后每次切换都复用这两个 Mat。
            // 为空说明路径不对或文件损坏，直接抛异常，避免后面拿着空 Mat 去做匹配。
            _usernameTemplate = Cv2.ImRead(usernameTemplatePath);
            _passwordTemplate = Cv2.ImRead(passwordTemplatePath);
            if (_usernameTemplate.Empty() || _passwordTemplate.Empty())
                throw new InvalidOperationException("模板图加载失败，检查路径");

            _scaledTemplates = new[] { 0.9, 1.1 }
                .Select(scale => (
                    Scale: scale,
                    User: ResizeTemplate(_usernameTemplate, scale),
                    Pass: ResizeTemplate(_passwordTemplate, scale)))
                .ToArray();
        }

        public bool SwitchTo(Account account)
        {
            // 不排队：正在切换时直接拒绝，避免两条线程互相覆盖坐标
            if (Interlocked.CompareExchange(ref _switching, 1, 0) != 0)
            {
                _logService.Warning("账号切换", "上一次切换还没结束，已忽略本次请求");
                return false;
            }

            string name = DisplayNameOf(account);
            var stopwatch = Stopwatch.StartNew();
            _deadline = Environment.TickCount64 + SwitchTimeoutMs;
            bool locked = false;

            try
            {
                // 1. 找游戏窗口并切到前台（输入前必须做，否则按键打到别的窗口）
                var hwnd = _windowManager.FindWindow(GameProfile.ProcessName);
                if (hwnd == IntPtr.Zero)
                    return Fail(name, "未找到游戏进程 (netcraft.exe)");

                if (!EnsureForeground(hwnd))
                    return Fail(name, "无法把游戏窗口切到前台");

                var clientRect = _windowManager.GetClientScreenRect(hwnd);
                if (clientRect.Width <= 0 || clientRect.Height <= 0)
                    return Fail(name, "客户区尺寸无效");

                // 2. 只截一次图：账号框和密码框都在同一帧里定位
                using var bigImage = _capture.Capture(hwnd);
                if (bigImage.Empty())
                    return Fail(name, "截图失败");

                var userBox = LocateInputBox(bigImage, _usernameTemplate, "账号", UserBoxClickRatio);
                if (userBox == null)
                    return Fail(name, "未定位到账号输入框");

                InputBox? passBox = null;
                if (!string.IsNullOrEmpty(account.Password))
                {
                    passBox = LocateInputBox(bigImage, _passwordTemplate, "密码", PassBoxClickRatio);
                    if (passBox == null)
                        return Fail(name, "未定位到密码输入框");
                }

                // 3. 输入期间把「用户真实移动的鼠标」拦下来，否则光标被带走，点击和输入就落到别处
                locked = _mouseLock.TryLock(MouseLockMs);
                _logService.Detail("账号切换", locked ? "鼠标锁已启用" : "鼠标锁不可用，按普通流程继续");

                // 4. 账号：清空 → 输入 → OCR 回读校验（必须完全相等）
                var userScreenX = clientRect.X + userBox.Value.ClickX;
                var userScreenY = clientRect.Y + userBox.Value.ClickY;
                if (!InputAndVerify(hwnd, userScreenX, userScreenY, userBox.Value.RowRect,
                        account.AccountName, verifyByOcr: true))
                {
                    return Fail(name, "账号输入校验失败（已清空输入框）");
                }

                // 5. 未设置密码：跳过密码框的所有操作
                if (passBox != null)
                {
                    if (TimedOut)
                        return Fail(name, "切换超时");

                    var passScreenX = clientRect.X + passBox.Value.ClickX;
                    var passScreenY = clientRect.Y + passBox.Value.ClickY;
                    if (!InputAndVerify(hwnd, passScreenX, passScreenY, passBox.Value.RowRect,
                            account.Password, verifyByOcr: false))
                    {
                        return Fail(name, "密码输入校验失败（已清空输入框）");
                    }
                }

                stopwatch.Stop();
                _logService.Action("账号切换", $"{name} 成功切换（耗时 {stopwatch.ElapsedMilliseconds} ms）");
                return true;
            }
            catch (Exception ex)
            {
                return Fail(name, $"异常：{ex.Message}");
            }
            finally
            {
                // 干完活（成功/失败/异常）一律把鼠标还给用户
                if (locked) _mouseLock.Unlock();
                Interlocked.Exchange(ref _switching, 0);
            }
        }

        private bool TimedOut => Environment.TickCount64 > _deadline;

        /// <summary>
        /// 把游戏窗口切到前台，并等它真正拿到键盘焦点。
        /// 已经在前台就不用等，省掉几百毫秒。
        /// </summary>
        private bool EnsureForeground(IntPtr hwnd)
        {
            if (_windowManager.IsForeground(hwnd))
                return true;

            _windowManager.Activate(hwnd);

            var deadline = Environment.TickCount64 + ForegroundWaitMs;
            while (Environment.TickCount64 < deadline)
            {
                if (_windowManager.IsForeground(hwnd))
                {
                    Thread.Sleep(80);   // 前台切换完成后再等一下键盘焦点
                    return true;
                }
                Thread.Sleep(50);
            }

            return _windowManager.IsForeground(hwnd);
        }

        /// <summary>
        /// 点中输入框 → 批量退格清空 → 逐字输入 → 轮询校验。
        /// verifyByOcr=true（账号，明文可回读）校验「输入内容完全等于目标」；
        /// false（密码，掩码）校验「清空基线到输入后区域确实发生了变化」。
        ///
        /// 第一次输入没通过就清空重试一次，并把节奏再放慢一档；
        /// 每次输入前都给鼠标锁续期，避免校验等待把保险时长耗光后用户一动鼠标就打偏。
        /// 两次都没通过，就把输入框清空，绝不留下「半截账号」。
        /// </summary>
        private bool InputAndVerify(IntPtr hwnd, int screenX, int screenY,
            Rect rowRect, string text, bool verifyByOcr)
        {
            if (TimedOut)
                return false;

            // 1. 点进输入框（点击点 = 客户区横向中心 + 模板比例纵向位置，落在文字区内）
            _inputSimulator.MoveMouseTo(screenX, screenY);
            _inputSimulator.LeftClick();
            Thread.Sleep(120);

            // 2. 清空旧内容
            _inputSimulator.PressKeyRepeat(VK_BACK, ClearBackspaces);
            Thread.Sleep(120);

            Mat? baseline = null;
            if (!verifyByOcr)
            {
                // 密码是掩码，读不回原文：先拍一帧「空框基线」，输入后比像素变化
                baseline = CaptureRow(hwnd, rowRect);
                if (baseline == null)
                    return false;
            }

            try
            {
                // 3. 逐字输入（带段间停顿），校验是否真的输进去了
                RenewMouseLock();
                _inputSimulator.TypeText(text, TypeKeyDelayMs);
                Thread.Sleep(150);

                if (WaitUntilVerified(hwnd, rowRect, text, verifyByOcr, baseline))
                    return true;

                // 4. 没通过：清空后放慢节奏再试一次；这里必须先续鼠标锁，
                //    否则上面等满 2.5s 校验后保险时长已经用完，用户一动鼠标光标就被带走
                _logService.Detail("账号切换", "输入校验未通过，放慢节奏重试");
                _inputSimulator.PressKeyRepeat(VK_BACK, ClearBackspaces);
                Thread.Sleep(120);
                RenewMouseLock();
                _inputSimulator.TypeText(text, RetryKeyDelayMs);
                Thread.Sleep(200);

                if (WaitUntilVerified(hwnd, rowRect, text, verifyByOcr, baseline))
                    return true;

                // 5. 两次都失败：清空，避免界面上留着一个「半截账号」
                _inputSimulator.PressKeyRepeat(VK_BACK, ClearBackspaces);
                Thread.Sleep(120);
                return false;
            }
            finally
            {
                baseline?.Dispose();
            }
        }

        /// <summary>给鼠标锁续期：TryLock 在已锁定时会重置保险计时，长流程靠它撑住</summary>
        private void RenewMouseLock()
        {
            _mouseLock.TryLock(MouseLockMs);
        }

        /// <summary>
        /// 反复截图校验，一看到输入生效就立刻返回（不傻等固定延时）。
        /// </summary>
        private bool WaitUntilVerified(IntPtr hwnd, Rect rowRect, string text,
            bool verifyByOcr, Mat? baseline)
        {
            var deadline = Environment.TickCount64 + VerifyTimeoutMs;

            while (Environment.TickCount64 < deadline && !TimedOut)
            {
                using var current = CaptureRow(hwnd, rowRect);
                if (current != null)
                {
                    bool ok = verifyByOcr
                        ? OcrTextEquals(current, text)
                        : ChangedPixels(baseline!, current) >= ChangedPixelThreshold;

                    if (ok)
                        return true;
                }

                Thread.Sleep(VerifyPollMs);
            }

            return false;
        }

        /// <summary>
        /// 账号回读校验：要求「完全相等」。
        /// 用 Contains 会放过「旧内容+新内容」这种残留（比如旧号后面又拼上新号）。
        /// </summary>
        private bool OcrTextEquals(Mat image, string expected)
        {
            var result = _ocrEngine.Recognize(image);
            return result.Blocks.Any(b =>
                string.Equals(b.Text?.Trim(), expected, StringComparison.Ordinal));
        }

        /// <summary>比两帧同一区域的像素变化量（密码掩码只能这样确认输入生效）</summary>
        private static int ChangedPixels(Mat before, Mat after)
        {
            if (before.Size() != after.Size())
                return int.MaxValue;

            using var diff = new Mat();
            Cv2.Absdiff(before, after, diff);
            if (diff.Channels() > 1)
                Cv2.CvtColor(diff, diff, ColorConversionCodes.BGR2GRAY);

            using var mask = new Mat();
            Cv2.Threshold(diff, mask, 20, 255, ThresholdTypes.Binary);
            return Cv2.CountNonZero(mask);
        }

        /// <summary>截取输入框所在的那一行（横向放宽，覆盖文字可能延伸到模板左侧的情况）</summary>
        private Mat? CaptureRow(IntPtr hwnd, Rect rowRect)
        {
            using var full = _capture.Capture(hwnd);
            if (full.Empty())
                return null;

            int x = Math.Clamp(rowRect.X, 0, Math.Max(0, full.Width - 1));
            int y = Math.Clamp(rowRect.Y, 0, Math.Max(0, full.Height - 1));
            int width = Math.Min(rowRect.Width, full.Width - x);
            int height = Math.Min(rowRect.Height, full.Height - y);

            if (width <= 2 || height <= 2)
                return null;

            using var view = new Mat(full, new Rect(x, y, width, height));
            return view.Clone();
        }

        /// <summary>
        /// 定位输入框（客户区坐标）。
        /// 定位只依赖模板匹配：模板是输入框右端的竖条，且包含对应输入框的上下边缘，
        /// 所以纵向点击点按模板高度的比例取——账号框在模板上半部（0.30），
        /// 密码框在下半部（0.70）。横向不跟随模板位置，直接取识别画面（客户区）
        /// 的横向中心，保证点击落在输入框的文字区域中间。
        /// </summary>
        private InputBox? LocateInputBox(Mat bigImage, Mat template, string label, double clickYRatio)
        {
            int roiX = (int)(bigImage.Width * 0.3);
            int roiY = (int)(bigImage.Height * 0.3);
            int roiW = (int)(bigImage.Width * 0.4);
            int roiH = (int)(bigImage.Height * 0.4);

            roiX = Math.Max(0, roiX);
            roiY = Math.Max(0, roiY);
            roiW = Math.Min(bigImage.Width - roiX, roiW);
            roiH = Math.Min(bigImage.Height - roiY, roiH);
            if (roiW <= 0 || roiH <= 0)
                return null;

            using var roi = new Mat(bigImage, new Rect(roiX, roiY, roiW, roiH));

            // 模板匹配：找到输入框右端的竖条，纵向位置按比例换算到目标输入框内部。
            // 原尺寸模板没命中时，再用缩放模板兜底（窗口尺寸变过的情况）
            Mat usedTemplate = template;
            var match = _matcher.Find(roi, template, StandardThreshold);
            if (!match.IsFound)
            {
                bool isUserTemplate = ReferenceEquals(template, _usernameTemplate);
                foreach (var (_, user, pass) in _scaledTemplates)
                {
                    var scaled = isUserTemplate ? user : pass;
                    match = _matcher.Find(roi, scaled, StandardThreshold);
                    if (match.IsFound)
                    {
                        usedTemplate = scaled;
                        break;
                    }
                }
            }

            if (!match.IsFound)
                return null;

            int clickX = bigImage.Width / 2;
            int clickY = roiY + match.Y + (int)Math.Round(usedTemplate.Height * clickYRatio);

            _logService.Detail("账号切换",
                $"模板定位「{label}」：点击点=({clickX},{clickY})，置信度={match.Confidence:F3}");

            int rowX = Math.Max(0, bigImage.Width / 10);
            // 行矩形至少覆盖到客户区 3/4 宽：账号文字可能比模板左端还长，
            // 只截到点击点附近会把后半截漏在 OCR 之外，校验就永远不通过
            int rowRight = Math.Min(bigImage.Width,
                Math.Max(clickX + usedTemplate.Width, bigImage.Width * 3 / 4));
            int rowWidth = Math.Max(60, rowRight - rowX);

            var row = new Rect(rowX, Math.Max(0, clickY - RowHeight / 2), rowWidth, RowHeight);

            return new InputBox
            {
                ClickX = clickX,
                ClickY = clickY,
                RowRect = row
            };
        }

        /// <summary>按比例缩放模板；结果由调用方长期持有，Dispose 时统一释放</summary>
        private static Mat ResizeTemplate(Mat source, double scale)
        {
            var dst = new Mat();
            Cv2.Resize(source, dst, new Size(
                Math.Max(1, (int)Math.Round(source.Width * scale)),
                Math.Max(1, (int)Math.Round(source.Height * scale))), 0, 0, InterpolationFlags.Area);
            return dst;
        }

        /// <summary>切换失败：只写一条最终结果日志（带失败原因）</summary>
        private bool Fail(string name, string reason)
        {
            _logService.Error("账号切换", $"{name} 切换失败：{reason}");
            return false;
        }

        /// <summary>日志里用的账号名，跟列表显示保持一致：备注名优先，为空时用脱敏账号名</summary>
        private static string DisplayNameOf(Account account)
        {
            if (!string.IsNullOrEmpty(account.DisplayName)) return account.DisplayName;

            var name = account.AccountName;
            if (string.IsNullOrEmpty(name)) return "(未命名)";
            return name.Length <= 4 ? "****" : name.Substring(0, 2) + "***" + name.Substring(name.Length - 2);
        }

        /// <summary>输入框在客户区里的位置：点击点 + 校验用的行矩形</summary>
        private readonly struct InputBox
        {
            public int ClickX { get; init; }
            public int ClickY { get; init; }
            public Rect RowRect { get; init; }
        }

        public void Dispose()
        {
            _mouseLock.Dispose();
            _usernameTemplate?.Dispose();
            _passwordTemplate?.Dispose();

            foreach (var (_, user, pass) in _scaledTemplates)
            {
                user?.Dispose();
                pass?.Dispose();
            }
        }
    }
}
