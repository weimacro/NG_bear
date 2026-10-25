using NG_bear.core.Capture;
using NG_bear.core.Logging;
using NG_bear.core.Recognition;
using NG_bear.core.Window;
using OpenCvSharp;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NG_bear.core.StateMachine
{
    public class LoginStateMachine : ILoginStateMachine, IDisposable
    {
        // 依赖服务
        private readonly IWindowManager _windowManager;
        private readonly IScreenCapture _capture;
        private readonly IOcrEngine _ocrEngine;
        private readonly ITemplateMatcher _matcher;
        private readonly ILogService _logService;

        // 模板图：初始化时读进内存，避免每次循环重复读盘（之前读盘将近 1 秒）
        private readonly Mat _usernameTemplate;
        private readonly Mat _passwordTemplate;

        // 按比例缩放出来的模板组（窗口变大变小后用来兜底），构造时一次生成
        private readonly (double Scale, Mat User, Mat Pass)[] _scaledTemplates;

        // 后台运行控制
        private CancellationTokenSource? _cts;
        private Task? _loopTask;

        // 循环代际：每次 Start 自增；旧循环每一轮、每次广播前都要确认自己还是当前这一代
        private int _runId;

        // ===== 状态机内部状态 =====
        private bool _currentState;             // 当前广播出去的状态
        private int _consecutiveTrueCount;      // 连续识别到登录界面的次数

        // ===== 参数配置 =====
        private const int SlowIntervalMs = 500;   // 低频：非登录状态下的检查间隔（省电）
        private const int FastIntervalMs = 100;   // 高频：100ms 一次，3 帧仍能在 300ms 内确认，CPU 占用约为 20ms 时的 1/5
        private const int RequiredTrueCount = 3;  // 连续 3 次（约 300ms）确认显示，防抖

        // 隐藏确认期：HUD 已经显示时，未命中必须持续这么久才真的隐藏。
        // 高频模式是 100ms 一轮，250ms 约等于连续 3 帧未命中：
        // 既不会被单帧空截图带出闪烁，离开登录界面时也能在半秒内收掉
        private const int HiddenConfirmMs = 250;

        // 宽松阈值 / 多尺度兜底的节流间隔，避免每 100ms 都跑一遍贵操作
        private const int LooseRetryMs = 300;
        private const int ScaleRetryMs = 1000;

        private const double StandardThreshold = 0.8;
        private const double LooseThreshold = 0.65;

        // ===== 模板里账号输入框的几何比例 =====
        // 两个模板都是输入框右端的竖条（17px 宽），同时包含账号框和密码框的边缘：
        //   username_template：账号框上边框 → 账号框下边框 → 密码框上边框
        //   password_template：账号框下边框 → 密码框上边框 → 密码框下边框
        // 比例是数模板图得到的（74 / 73 高），换成等比缩放模板时同样适用。
        private const double UsernameBoxBottomRatio = 42.0 / 74.0;
        private const double UsernameBoxHeightRatio = 40.0 / 74.0;
        private const double PasswordBoxBottomRatio = 15.0 / 73.0;
        private const double PasswordBoxHeightRatio = 40.0 / 73.0;

        // ===== 登录按钮监视区（相对账号输入框的比例，按游戏截图实测）=====
        // 登录按钮在输入框正下方居中：左边界距输入框左边 0.50 框宽，
        // 宽度 0.50 框宽；顶边在输入框下方 2.78 倍框高，高度 1.30 倍框高
        private const double LoginButtonLeftRatio = 0.50;
        private const double LoginButtonWidthRatio = 0.50;
        private const double LoginButtonBelowRatio = 2.78;
        private const double LoginButtonHeightRatio = 1.30;

        // 单一通道差超过 45 算这个像素变了；变化像素占比达到 40% 判「登录按钮被点过」。
        // 阈值不能太低：登录界面可能有呼吸 / 高光变化，误判会直接把 HUD 收掉
        private const int LoginButtonPixelDelta = 45;
        private const double LoginButtonChangedRatio = 0.40;

        // 点过登录按钮后的冷却期：这段时间内一律当「已离开登录界面」，
        // 不重新识别，避免按钮按下态 / 界面淡出的过渡帧让 HUD 又闪回来
        private const int LoginButtonHideCooldownMs = 1500;

        // 回到前台后的稳定时间：展开 / 收起 HUD 会让游戏丢掉再拿回前台，
        // 这段过渡里游戏可能重绘 / 变暗，先等它稳下来再做按钮比对和模板匹配
        private const int LoginButtonArmDelayMs = 400;

        // ===== 登录按钮变化检测 =====
        private System.Drawing.Rectangle _loginButtonRect = System.Drawing.Rectangle.Empty; // 客户区坐标
        private Mat? _loginButtonBaseline;      // 未点击时的按钮区域基线
        private bool _loginButtonClicked;       // 本轮检测到「已经点过登录」
        private long _loginButtonHideUntil;     // 冷却截止时间（Environment.TickCount64）
        private long _foregroundSince;          // 游戏重新回到前台的时刻

        private DateTime _hideSince = DateTime.MinValue;   // 本轮连续未命中的起点
        private DateTime _lastLooseTry = DateTime.MinValue;
        private DateTime _lastScaleTry = DateTime.MinValue;

        // 最近一次发布的账号输入框矩形：坐标没变就不重复发事件
        private System.Drawing.Rectangle _lastInputBounds = System.Drawing.Rectangle.Empty;

        public event Action<bool>? LoginStateChanged;

        public event Action? LoginButtonClicked;

        public event Action<System.Drawing.Rectangle>? LoginInputBoundsChanged;

        public LoginStateMachine(
            IWindowManager windowManager,
            IScreenCapture capture,
            IOcrEngine ocrEngine,
            ITemplateMatcher matcher,
            ILogService logService,
            string usernameTemplatePath,
            string passwordTemplatePath)
        {
            _windowManager = windowManager;
            _capture = capture;
            _ocrEngine = ocrEngine;
            _matcher = matcher;
            _logService = logService;

            _usernameTemplate = Cv2.ImRead(usernameTemplatePath);
            _passwordTemplate = Cv2.ImRead(passwordTemplatePath);
            if (_usernameTemplate.Empty() || _passwordTemplate.Empty())
                throw new InvalidOperationException("状态机模板图加载失败，检查路径");

            // 预先缩好其它比例：窗口变大变小时，用对应比例的模板去认，不用重拍模板
            _scaledTemplates = new[] { 0.9, 1.1 }
                .Select(scale => (
                    Scale: scale,
                    User: ResizeTemplate(_usernameTemplate, scale),
                    Pass: ResizeTemplate(_passwordTemplate, scale)))
                .ToArray();
        }

        public void Start()
        {
            if (_loopTask != null && !_loopTask.IsCompleted) return;

            _runId++;
            var cts = new CancellationTokenSource();
            _cts = cts;
            int runId = _runId;

            _loopTask = Task.Run(() => LoopAsync(cts, runId));
        }

        public void Stop()
        {
            var cts = _cts;
            _cts = null;

            // 作废这一代：旧循环每轮和每次广播前都会校验 runId，发现过期就自己退出
            _runId++;

            // 只发取消信号，**不在这里 Dispose**：循环可能正拿着这个 token 在 Task.Delay 里，
            // Dispose 之后再用会抛 ObjectDisposedException。释放交给循环自己的 finally。
            if (cts != null) cts.Cancel();

            _loopTask = null;

            // 复位状态：否则「停止后再启动」时，如果游戏仍停在登录界面，
            // _currentState 还是 true，就不会再广播事件，HUD 也就不会自动显示
            _currentState = false;
            _consecutiveTrueCount = 0;
            _hideSince = DateTime.MinValue;

            // 登录按钮基线跟着这次识别一起作废
            _loginButtonClicked = false;
            _loginButtonHideUntil = 0;
            _foregroundSince = 0;
            _loginButtonRect = System.Drawing.Rectangle.Empty;
            _loginButtonBaseline?.Dispose();
            _loginButtonBaseline = null;

            // 重新启动后要重新发布一次位置，否则坐标没变时 HUD 拿不到锚点
            _lastInputBounds = System.Drawing.Rectangle.Empty;
        }

        private async Task LoopAsync(CancellationTokenSource cts, int runId)
        {
            var token = cts.Token;

            try
            {
                while (!token.IsCancellationRequested)
                {
                    if (runId != Volatile.Read(ref _runId))
                        return;

                    int delayMs = SlowIntervalMs; // 默认低频

                    try
                    {
                        // 1. 判断当前画面
                        bool isLogin = DetectLoginScreen();

                        // Stop 已经把这一代作废：不要再碰任何状态，更不要广播
                        if (runId != Volatile.Read(ref _runId))
                            return;

                        if (_loginButtonClicked)
                        {
                            // 用户已经点了登录：登录界面必然马上切走，立刻收 HUD，
                            // 不用再等 250ms 隐藏确认；冷却期内也不许重新判成登录界面
                            _loginButtonClicked = false;
                            _loginButtonHideUntil = Environment.TickCount64 + LoginButtonHideCooldownMs;
                            _consecutiveTrueCount = 0;
                            _hideSince = DateTime.MinValue;

                            // 基线对应的是「未点击」的画面，登录界面再回来时要重新拍
                            _loginButtonBaseline?.Dispose();
                            _loginButtonBaseline = null;

                            if (_currentState)
                            {
                                _currentState = false;
                                // 锚点已经作废：下次回到登录界面要重新发布一次位置
                                _lastInputBounds = System.Drawing.Rectangle.Empty;
                                LoginStateChanged?.Invoke(false);
                            }

                            // 单独广播一次「点了登录」：HudManager 据此立即隐藏；
                            // 普通的状态 false 在 HudManager 里会先等一小段，避免识别抖动把 HUD 收掉又显示
                            LoginButtonClicked?.Invoke();

                            delayMs = FastIntervalMs;
                        }
                        else if (isLogin)
                        {
                            _hideSince = DateTime.MinValue;
                            _consecutiveTrueCount++;

                            // 一到登录界面就切高频，尽快确认
                            delayMs = FastIntervalMs;

                            if (_consecutiveTrueCount >= RequiredTrueCount && !_currentState)
                            {
                                _currentState = true;
                                LoginStateChanged?.Invoke(true);
                            }
                        }
                        else
                        {
                            _consecutiveTrueCount = 0;

                            if (_currentState)
                            {
                                // 正在显示 HUD：先进入隐藏确认期，这段时间内的未命中一律忽略。
                                // 前台眨眼、截图空帧都熬不过这里，HUD 就不会跟着一起闪
                                if (_hideSince == DateTime.MinValue)
                                    _hideSince = DateTime.Now;

                                delayMs = FastIntervalMs;

                                if ((DateTime.Now - _hideSince).TotalMilliseconds >= HiddenConfirmMs)
                                {
                                    _currentState = false;
                                    _hideSince = DateTime.MinValue;
                                    // 锚点已经作废：下次回到登录界面要重新发布一次位置
                                    _lastInputBounds = System.Drawing.Rectangle.Empty;
                                    LoginStateChanged?.Invoke(false);
                                }
                            }
                            else
                            {
                                // 本来就是非登录界面：继续低频挂机
                                delayMs = SlowIntervalMs;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        // 发生异常时，暂时不改变状态，等待下次循环
                        _logService.Error("状态机", $"识别异常: {ex.Message}");
                    }

                    // 2. 按当前模式等待（变频）
                    try
                    {
                        await Task.Delay(delayMs, token);
                    }
                    catch (TaskCanceledException)
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                // 兜住所有意外：绝不让异常沉进无人 await 的 Task（那会被静默吞掉）
                _logService.Error("状态机", $"循环异常退出: {ex.Message}");
            }
            finally
            {
                // 只有一个地方释放 CTS：循环自己彻底退出之后
                cts.Dispose();
            }
        }

        /// <summary>
        /// 核心识别逻辑：前台检查 → 中心 ROI → 三层模板匹配。
        ///   1. 标准阈值 0.80：平时的快路径；
        ///   2. 宽松阈值 0.65：画面略有不同、窗口尺寸稍有变化时还能认出来（节流）；
        ///   3. 换缩放比例再认：窗口调大调小后，模板按比例缩放（节流）。
        /// 刻意不做 OCR 兜底：OCR 单次 100~300ms，会把隐藏延迟拉长。
        /// </summary>
        private bool DetectLoginScreen()
        {
            var hwnd = _windowManager.FindWindow(GameProfile.ProcessName);
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            // 刚点过登录按钮：冷却期内一律判「不在登录界面」，不再截图识别
            if (Environment.TickCount64 < Volatile.Read(ref _loginButtonHideUntil))
                return false;

            // 看不到游戏画面（最小化 / 不在前台 / 前台是我们自己的 HUD）时，这一轮不做判定，
            // 沿用上一次结论。显隐已经不归状态机管了：
            // HudManager 收到前台事件会立即收掉 HUD，切回来也立即恢复，
            // 状态机只负责「游戏在前台、画面可截取时，登录界面还在不在」。
            if (_windowManager.IsWindowMinimized(hwnd) || !_windowManager.IsForeground(hwnd))
            {
                // 重新回到前台后要重新计时：刚切回来的过渡帧可能还在重绘
                _foregroundSince = 0;
                return _currentState;
            }

            if (_foregroundSince == 0)
                _foregroundSince = Environment.TickCount64;

            // 刚切回前台的一小段时间内，游戏还在重绘（进出焦点有过渡帧），
            // 这时既不做按钮比对，也不做模板匹配，直接沿用上一次结论：
            // 否则「收起 HUD → 游戏重新获得焦点」的过渡帧会被当成离开登录界面，
            // 状态机广播 false 收掉 HUD，几帧后又广播 true 显示回来，看起来就是闪一下
            if (Environment.TickCount64 - _foregroundSince < LoginButtonArmDelayMs)
                return _currentState;

            using var mat = _capture.Capture(hwnd);
            if (mat.Empty()) return false;

            // 先比登录按钮（比重走三层模板匹配便宜）：HUD 已经显示时，
            // 按钮区域明显变化就说明用户点了登录，直接标记「点过登录」并返回非登录界面
            if (_currentState)
            {
                if (LoginButtonChanged(mat))
                {
                    // 登录按钮区域明显变化 = 用户点了登录，立即收 HUD，不等状态机确认。
                    // 不要求「连续多帧」：真实点击后游戏开始切场景，帧与帧之间会断档，
                    // 累计不到连续帧数，HUD 就会一直拖到状态机确认后才消失。
                    // 40% 的变化阈值已经能过滤登录界面的呼吸 / 高光漂移
                    _loginButtonClicked = true;
                    return false;
                }
            }

            // ROI 裁剪（限制在屏幕中间 40% 区域，排除边缘 UI 干扰）
            int roiX = (int)(mat.Width * 0.3);
            int roiY = (int)(mat.Height * 0.2);
            int roiW = (int)(mat.Width * 0.4);
            int roiH = (int)(mat.Height * 0.6);
            using var roi = new Mat(mat, new Rect(
                Math.Max(0, roiX), Math.Max(0, roiY),
                Math.Min(mat.Width - roiX, roiW), Math.Min(mat.Height - roiY, roiH)));

            // 第 1 层：标准阈值。
            // 命中时顺便把账号输入框的屏幕矩形算出来（账号 HUD 靠它定位按钮和面板）
            var userMatch = _matcher.Find(roi, _usernameTemplate, StandardThreshold);
            if (userMatch.IsFound)
            {
                PublishInputBounds(hwnd, mat, roiX, roiY, userMatch, _usernameTemplate,
                    UsernameBoxBottomRatio, UsernameBoxHeightRatio);
                return true;
            }

            var passMatch = _matcher.Find(roi, _passwordTemplate, StandardThreshold);
            if (passMatch.IsFound)
            {
                PublishInputBounds(hwnd, mat, roiX, roiY, passMatch, _passwordTemplate,
                    PasswordBoxBottomRatio, PasswordBoxHeightRatio);
                return true;
            }

            var now = DateTime.Now;

            // 第 2 层：宽松阈值（节流）
            if ((now - _lastLooseTry).TotalMilliseconds >= LooseRetryMs)
            {
                _lastLooseTry = now;

                var looseUser = _matcher.Find(roi, _usernameTemplate, LooseThreshold);
                if (looseUser.IsFound)
                {
                    PublishInputBounds(hwnd, mat, roiX, roiY, looseUser, _usernameTemplate,
                        UsernameBoxBottomRatio, UsernameBoxHeightRatio);
                    _logService.Detail("状态机", "登录界面：宽松阈值命中");
                    return true;
                }

                var loosePass = _matcher.Find(roi, _passwordTemplate, LooseThreshold);
                if (loosePass.IsFound)
                {
                    PublishInputBounds(hwnd, mat, roiX, roiY, loosePass, _passwordTemplate,
                        PasswordBoxBottomRatio, PasswordBoxHeightRatio);
                    _logService.Detail("状态机", "登录界面：宽松阈值命中");
                    return true;
                }
            }

            // 第 3 层：换缩放比例（节流）
            if ((now - _lastScaleTry).TotalMilliseconds >= ScaleRetryMs)
            {
                _lastScaleTry = now;
                foreach (var (scale, user, pass) in _scaledTemplates)
                {
                    var scaledUser = _matcher.Find(roi, user, StandardThreshold);
                    if (scaledUser.IsFound)
                    {
                        PublishInputBounds(hwnd, mat, roiX, roiY, scaledUser, user,
                            UsernameBoxBottomRatio, UsernameBoxHeightRatio);
                        _logService.Detail("状态机", $"登录界面：{scale:P0} 缩放模板命中");
                        return true;
                    }

                    var scaledPass = _matcher.Find(roi, pass, StandardThreshold);
                    if (scaledPass.IsFound)
                    {
                        PublishInputBounds(hwnd, mat, roiX, roiY, scaledPass, pass,
                            PasswordBoxBottomRatio, PasswordBoxHeightRatio);
                        _logService.Detail("状态机", $"登录界面：{scale:P0} 缩放模板命中");
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// 由模板匹配位置反推账号输入框的屏幕矩形。
        /// 模板是输入框右端的一条竖条，宽度只覆盖右边框，所以：
        ///   · 右边界 = 匹配 X + 模板宽度
        ///   · 上下边界 = 匹配 Y + 模板里账号框的固定比例
        ///   · 左边界 = 在框内一行上从右往左扫，碰到边框（非白色）就停
        /// </summary>
        private void PublishInputBounds(IntPtr hwnd, Mat mat, int roiX, int roiY,
            MatchResult match, Mat template, double boxBottomRatio, double boxHeightRatio)
        {
            if (mat.Empty()) return;

            int right = Math.Min(mat.Width - 1, roiX + match.X + template.Width);
            int bottom = roiY + match.Y + (int)Math.Round(template.Height * boxBottomRatio);
            int boxHeight = Math.Max(1, (int)Math.Round(template.Height * boxHeightRatio));
            int top = bottom - boxHeight;

            // 在输入框靠上的一行扫（位于上边框和垂直居中的文字之间），从右端内部往左找边框
            int scanY = Math.Clamp(top + Math.Max(2, (int)Math.Round(boxHeight * 0.2)),
                0, mat.Height - 1);
            // 从模板内部偏左的位置起步向左扫：模板左边缘本身就在输入框内部，
            // 不管模板右端带不带边框 / 外部像素，都能一路扫到输入框的左边框
            int x = Math.Min(roiX + match.X + Math.Max(1, template.Width / 4), mat.Width - 1);
            if (x <= 1) return;

            while (x > 1)
            {
                Vec3b px = mat.At<Vec3b>(scanY, x - 1);
                if (px.Item0 < 235 || px.Item1 < 235 || px.Item2 < 235)
                    break;
                x--;
            }

            int left = x;
            int width = right - left + 3;   // +3：把左边框一起算进输入框宽度

            // 扫描跑飞（一路扫到画面边缘）时不发布，避免面板被拉成整屏宽
            if (left < mat.Width * 0.05 || width < 80 || width > mat.Width * 0.5)
                return;

            // 模板命中 = 现在正停在登录界面：按输入框位置刷新登录按钮监视区，
            // 并在还没点过登录时重拍一次按钮基线
            UpdateLoginButtonRect(left, top, width, boxHeight + 2);
            EnsureLoginButtonBaseline(mat);

            var client = _windowManager.GetClientScreenRect(hwnd);
            if (client.Width <= 0) return;

            var bounds = new System.Drawing.Rectangle(
                client.X + left,
                client.Y + top,
                width,
                boxHeight + 2);

            if (bounds == _lastInputBounds) return;

            _lastInputBounds = bounds;
            LoginInputBoundsChanged?.Invoke(bounds);
        }

        /// <summary>
        /// 按账号输入框的位置算出登录按钮的监视区（客户区坐标）。
        /// 矩形变了（窗口移动 / 缩放）说明旧基线对不上，直接作废，等下一次模板命中重拍。
        /// </summary>
        private void UpdateLoginButtonRect(int inputLeft, int inputTop, int inputWidth, int inputHeight)
        {
            var rect = new System.Drawing.Rectangle(
                inputLeft + (int)Math.Round(inputWidth * LoginButtonLeftRatio),
                inputTop + inputHeight + (int)Math.Round(inputHeight * LoginButtonBelowRatio),
                Math.Max(1, (int)Math.Round(inputWidth * LoginButtonWidthRatio)),
                Math.Max(1, (int)Math.Round(inputHeight * LoginButtonHeightRatio)));

            if (rect == _loginButtonRect) return;

            _loginButtonRect = rect;
            _loginButtonBaseline?.Dispose();
            _loginButtonBaseline = null;
        }

        /// <summary>按钮区域基线：只在尺寸变化时重拍一次，之后逐帧做差</summary>
        private void EnsureLoginButtonBaseline(Mat mat)
        {
            var rect = ClampToMat(mat, _loginButtonRect);
            if (rect.Width <= 0 || rect.Height <= 0) return;

            if (_loginButtonBaseline != null
                && _loginButtonBaseline.Width == rect.Width
                && _loginButtonBaseline.Height == rect.Height)
                return;

            _loginButtonBaseline?.Dispose();
            using var region = new Mat(mat, rect);
            _loginButtonBaseline = region.Clone();
        }

        /// <summary>
        /// 登录按钮区域和基线比差：任一通道变化超过阈值就算该像素变了，
        /// 变化像素占比达到阈值就认为按钮被点过（按下态 / 界面开始切换）。
        /// </summary>
        private bool LoginButtonChanged(Mat mat)
        {
            if (_loginButtonBaseline == null) return false;

            var rect = ClampToMat(mat, _loginButtonRect);
            if (rect.Width <= 0 || rect.Height <= 0) return false;
            if (_loginButtonBaseline.Width != rect.Width || _loginButtonBaseline.Height != rect.Height)
                return false;

            using var current = new Mat(mat, rect);
            using var diff = new Mat();
            Cv2.Absdiff(current, _loginButtonBaseline, diff);

            // 三个通道取最大差值：任一通道明显变化都算这个像素变了
            var channels = Cv2.Split(diff);
            using var maxDiff = new Mat();
            Cv2.Max(channels[0], channels[1], maxDiff);
            Cv2.Max(maxDiff, channels[2], maxDiff);
            foreach (var channel in channels) channel.Dispose();

            using var mask = new Mat();
            Cv2.Threshold(maxDiff, mask, LoginButtonPixelDelta, 255, ThresholdTypes.Binary);

            int changed = Cv2.CountNonZero(mask);
            double ratio = (double)changed / (rect.Width * rect.Height);

            // 画面基本没变时顺手把基线换成当前帧：游戏登录界面可能有缓慢的呼吸 / 高光变化，
            // 固定基线时间长了会漂移，累积够 40% 就被误判成点击。
            // 真正的点击是瞬间大面积变化，不会被这一步吃掉
            if (ratio < 0.02)
            {
                using var region = new Mat(mat, rect);
                _loginButtonBaseline?.Dispose();
                _loginButtonBaseline = region.Clone();
                return false;
            }

            if (ratio < LoginButtonChangedRatio) return false;

            _logService.Detail("状态机", $"登录按钮区域变化 {ratio:P0}，疑似点击");
            return true;
        }

        /// <summary>把客户区矩形夹到截图范围内，越界时返回空矩形</summary>
        private static Rect ClampToMat(Mat mat, System.Drawing.Rectangle rect)
        {
            if (rect.Width <= 0 || rect.Height <= 0) return new Rect();

            int x = Math.Clamp(rect.X, 0, mat.Width);
            int y = Math.Clamp(rect.Y, 0, mat.Height);
            int right = Math.Clamp(rect.Right, x, mat.Width);
            int bottom = Math.Clamp(rect.Bottom, y, mat.Height);
            return new Rect(x, y, right - x, bottom - y);
        }

        /// <summary>按比例缩放模板；缩放结果由调用方长期持有，Dispose 时统一释放</summary>
        private static Mat ResizeTemplate(Mat source, double scale)
        {
            var dst = new Mat();
            Cv2.Resize(source, dst, new Size(
                Math.Max(1, (int)Math.Round(source.Width * scale)),
                Math.Max(1, (int)Math.Round(source.Height * scale))), 0, 0, InterpolationFlags.Area);
            return dst;
        }

        public void Dispose()
        {
            Stop();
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
