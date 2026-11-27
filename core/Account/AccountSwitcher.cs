using NG_bear.core.Automation;
using NG_bear.core.Automation.Steps;
using NG_bear.core.Capture;
using NG_bear.core.Logging;
using NG_bear.core.Recognition;
using NG_bear.core.Vision;
using NG_bear.core.Window;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace NG_bear.core.Account
{
    public class AccountSwitcher : IAccountSwitcher, IDisposable
    {
        private const int SwitchTimeoutMs = 15000;   // 整个切换的总时限
        private const int RowHeight = 60;            // 校验时截取的输入框行高
        private const double StandardThreshold = 0.8;

        // 点击高度比例（相对模板高度）：模板是输入框右端的竖条，
        // 账号模板里账号框在上半部（0.30 落在框内），密码模板里密码框在下半部（0.70 落在框内）
        private const double UserBoxClickRatio = 0.30;
        private const double PassBoxClickRatio = 0.70;

        private readonly IWindowManager _windowManager;
        private readonly IWindowTarget _windowTarget;
        private readonly IScreenCapture _capture;
        private readonly ITemplateMatcher _matcher;
        private readonly ILogService _logService;

        // 自动化模块：动作 / 校验 / 步骤执行，账号切换是第一个组合它们的 Recipe
        private readonly ActionKit _actions;
        private readonly Verifier _verifier;
        private readonly StepRunner _stepRunner;

        private readonly Mat _usernameTemplate;
        private readonly Mat _passwordTemplate;

        // 窗口尺寸变化后的兜底模板（和状态机保持同一组比例）：
        // 定位现在完全依赖模板匹配，缩放后原尺寸模板对不上时用它们再认一次
        private readonly (double Scale, Mat User, Mat Pass)[] _scaledTemplates;

        // 防重入：HUD 切号和主页「启动并切换」都是即发即忘，
        // 两条切换线程交错会互相覆盖坐标、把 A 的账号打进 B 的框
        private int _switching;
        private long _deadline;

        /// <summary>最近一次切换失败的界面可读原因；成功时清空</summary>
        public string LastFailureReason { get; private set; } = string.Empty;

        public AccountSwitcher(
            IWindowManager windowManager,
            IWindowTarget windowTarget,
            IScreenCapture capture,
            ITemplateMatcher matcher,
            ILogService logService,
            ActionKit actions,
            Verifier verifier,
            StepRunner stepRunner,
            string usernameTemplatePath,
            string passwordTemplatePath)
        {
            _windowManager = windowManager;
            _windowTarget = windowTarget;
            _capture = capture;
            _matcher = matcher;
            _logService = logService;
            _actions = actions;
            _verifier = verifier;
            _stepRunner = stepRunner;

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
                LastFailureReason = "上一次切换还没结束，请稍后再试";
                _logService.Warning("账号切换", "上一次切换还没结束，已忽略本次请求");
                return false;
            }

            LastFailureReason = string.Empty;
            string name = DisplayNameOf(account);
            var stopwatch = Stopwatch.StartNew();
            _deadline = Environment.TickCount64 + SwitchTimeoutMs;

            try
            {
                // 1. 只找窗口，不激活：切号改走消息级输入，不抢焦点、不移动真实鼠标。
                //    最小化时 PrintWindow 拿不到画面，直接拒绝并提示还原。
                //    用 IWindowTarget.Active 而不是按进程名找第一个窗口：多开时切号要打在前台实例上。
                var hwnd = _windowTarget.Active;
                if (hwnd == IntPtr.Zero)
                    return Fail(name, "未找到游戏进程 (netcraft.exe)");

                if (_windowManager.IsWindowMinimized(hwnd))
                    return Fail(name, "游戏窗口已最小化，请先还原窗口再切换");

                var clientRect = _windowManager.GetClientScreenRect(hwnd);
                if (clientRect.Width <= 0 || clientRect.Height <= 0)
                    return Fail(name, "客户区尺寸无效");

                _logService.Detail("账号切换",
                    $"后台输入模式：窗口{(_windowManager.IsForeground(hwnd) ? "在前台" : "在后台")}");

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

                // 3. 账号 + 密码：组合成一张配方，由 StepRunner 顺序执行。
                //    每步内部完成 点击 → 清空 → 输入 → 回读校验（失败换 WM_CHAR 重试一次）。
                var steps = new List<IAutomationStep>
                {
                    new FillInputBoxStep("账号", userBox.Value.ClickX, userBox.Value.ClickY,
                        userBox.Value.RowRect, account.AccountName, verifyByOcr: true),
                };
                if (passBox != null)
                {
                    steps.Add(new FillInputBoxStep("密码", passBox.Value.ClickX, passBox.Value.ClickY,
                        passBox.Value.RowRect, account.Password, verifyByOcr: false));
                }

                var context = new AutomationContext(
                    hwnd, _actions, _verifier, _logService, () => TimedOut);
                StepRunResult result = _stepRunner.Run(
                    new Recipe($"切换账号:{name}", steps.ToArray()), context);

                if (!result.Succeeded)
                {
                    if (result.Outcome == StepOutcome.Aborted)
                        return Fail(name, "切换超时");

                    return Fail(name, result.FailedStepName == "填写账号"
                        ? "账号输入校验失败（已清空输入框）"
                        : "密码输入校验失败（已清空输入框）");
                }

                stopwatch.Stop();
                _logService.Action("账号切换", $"{name} 成功填写，请在游戏里点击登录（耗时 {stopwatch.ElapsedMilliseconds} ms）");
                return true;
            }
            catch (Exception ex)
            {
                return Fail(name, $"异常：{ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _switching, 0);
            }
        }

        private bool TimedOut => Environment.TickCount64 > _deadline;

        /// <summary>
        /// 定位输入框（客户区坐标）。
        /// 定位只依赖模板匹配：模板是输入框右端的竖条，且包含对应输入框的上下边缘，
        /// 所以纵向点击点按模板高度的比例取——账号框在模板上半部（0.30），
        /// 密码框在下半部（0.70）。横向不跟随模板位置，直接取识别画面（客户区）
        /// 的横向中心，保证点击落在输入框的文字区域中间。
        /// </summary>
        private InputBox? LocateInputBox(Mat bigImage, Mat template, string label, double clickYRatio)
        {
            // 输入框只在画面中间偏上区域找：用统一的比例 ROI 裁剪，避免各处手写 clamp
            using Mat? roi = RoiMatcher.Crop(
                bigImage, new System.Drawing.RectangleF(0.3f, 0.3f, 0.4f, 0.4f),
                out _, out int roiY);
            if (roi == null || roi.Empty())
                return null;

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

            var row = new System.Drawing.Rectangle(
                rowX, Math.Max(0, clickY - RowHeight / 2), rowWidth, RowHeight);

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
            LastFailureReason = reason;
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
            public System.Drawing.Rectangle RowRect { get; init; }
        }

        public void Dispose()
        {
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
