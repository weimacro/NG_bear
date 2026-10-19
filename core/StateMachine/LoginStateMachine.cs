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

        // 后台运行控制
        private CancellationTokenSource? _cts;
        private Task? _loopTask;

        // ===== 状态机内部状态 =====
        private bool _currentState;             // 当前广播出去的状态
        private int _consecutiveTrueCount;      // 连续识别到登录界面的次数
        private int _consecutiveFalseCount;     // 连续未识别到的次数

        // ===== 参数配置 =====
        private const int SlowIntervalMs = 500;   // 低频：非登录状态下的检查间隔（省电）
        private const int FastIntervalMs = 20;    // 高频：识别已经很快，顶到 20ms 一次，极速响应
        private const int RequiredTrueCount = 3;  // 连续 3 次（约 60ms）确认显示，防抖
        private const int RequiredFalseCount = 3; // 连续 3 次（约 60ms）确认隐藏，防抖

        // ===== 前台宽限期 =====
        // 显示 HUD 的瞬间会短暂把前台从游戏抢走（Show / SetParent 的句柄绑定过程），
        // 这段时间内不能判定「游戏不在前台」，否则 HUD 刚显示就会被自己误判隐藏，形成闪烁。
        private const int ForegroundGraceMs = 500;
        private DateTime _showGraceUntil = DateTime.MinValue;

        public event Action<bool>? LoginStateChanged;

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
        }

        public void Start()
        {
            if (_loopTask != null && !_loopTask.IsCompleted) return;

            _cts = new CancellationTokenSource();
            _loopTask = Task.Run(() => LoopAsync(_cts.Token));
        }

        public void Stop()
        {
            if (_cts == null) return;
            _cts.Cancel();
            _cts.Dispose();
            _cts = null;
            // 清空任务引用，允许之后再次 Start（Cancel 只是发出信号，
            // 正在执行的那一轮循环要等它自己退出）
            _loopTask = null;

            // 复位状态：否则「停止后再启动」时，如果游戏仍停在登录界面，
            // _currentState 还是 true，就不会再广播事件，HUD 也就不会自动显示
            _currentState = false;
            _consecutiveTrueCount = 0;
            _consecutiveFalseCount = 0;
        }

        private async Task LoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                int delayMs = SlowIntervalMs; // 默认低频

                try
                {
                    // 1. 判断当前画面
                    bool isLogin = DetectLoginScreen();

                    if (isLogin)
                    {
                        _consecutiveTrueCount++;
                        _consecutiveFalseCount = 0;

                        // 一到登录界面就切高频，尽快确认
                        delayMs = FastIntervalMs;

                        if (_consecutiveTrueCount >= RequiredTrueCount && !_currentState)
                        {
                            _currentState = true;
                            // 马上要显示 HUD 了，给这段时间留出前台宽限
                            _showGraceUntil = DateTime.Now.AddMilliseconds(ForegroundGraceMs);
                            LoginStateChanged?.Invoke(true);
                        }
                    }
                    else
                    {
                        _consecutiveFalseCount++;
                        _consecutiveTrueCount = 0;

                        // 已确认是登录界面时，遇到未命中的帧要高频复检；
                        // 本来就是非登录界面，就继续低频挂机
                        delayMs = _currentState ? FastIntervalMs : SlowIntervalMs;

                        if (_consecutiveFalseCount >= RequiredFalseCount && _currentState)
                        {
                            _currentState = false;
                            LoginStateChanged?.Invoke(false);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logService.Error("状态机", $"识别异常: {ex.Message}");
                    // 发生异常时，暂时不改变状态，等待下次循环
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

        /// <summary>
        /// 核心识别逻辑：前台检查 → 中心 ROI → 模板匹配，命中即算登录界面。
        /// 刻意不做 OCR 兜底：模板命中是唯一判定标准，单次识别约 5ms，
        /// 这样显示/隐藏能做到 20ms 级响应；而 OCR 单次要 100~300ms，会把隐藏延迟拉长。
        /// 中间的判定细节（前台状态、命中原因、置信度）不写日志：
        /// 识别结果只有「登录界面 / 非登录界面」两种，对应的 HUD 显隐由 HudManager 记日志。
        /// </summary>
        private bool DetectLoginScreen()
        {
            var hwnd = _windowManager.FindWindow("netcraft.exe");
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            // 游戏最小化：直接按「非登录界面」处理。
            // 必须放在前台判定之前：HUD 在前台（编辑模式）时前台豁免会保住「登录」判定，
            // 但游戏都最小化了，HUD 不该继续浮在桌面上
            if (_windowManager.IsWindowMinimized(hwnd))
            {
                return false;
            }

            if (!_windowManager.IsForeground(hwnd))
            {
                // 前台是我们自己的 HUD（用户正在 HUD 里点选 / 编辑密码）：
                // 不能算「游戏不在前台」，否则状态机会把正在编辑的 HUD 直接隐藏掉
                // （HideHud → ForceExitEditMode → 未保存的修改被清空）。
                // 而且这时游戏画面被 HUD 挡住一块，再截图做模板匹配极易误判，
                // 所以这里沿用上一次判定，等用户点回游戏再重新识别。
                if (_windowManager.IsForegroundExempt())
                {
                    return _currentState;
                }

                // 刚显示 HUD 的瞬间前台会短暂离开游戏，宽限期内沿用上一次判定（即保持显示）
                if (_currentState && DateTime.Now < _showGraceUntil)
                {
                    return true;
                }

                return false;
            }

            using var mat = _capture.Capture(hwnd);
            if (mat.Empty()) return false;

            // ROI 裁剪（限制在屏幕中间 40% 区域，排除边缘 UI 干扰）
            int roiX = (int)(mat.Width * 0.3);
            int roiY = (int)(mat.Height * 0.2);
            int roiW = (int)(mat.Width * 0.4);
            int roiH = (int)(mat.Height * 0.6);
            using var roi = new Mat(mat, new Rect(
                Math.Max(0, roiX), Math.Max(0, roiY),
                Math.Min(mat.Width - roiX, roiW), Math.Min(mat.Height - roiY, roiH)));

            // 1. 模板匹配
            var userMatch = _matcher.Find(roi, _usernameTemplate);
            if (userMatch.IsFound)
            {
                return true;
            }

            var passMatch = _matcher.Find(roi, _passwordTemplate);
            if (passMatch.IsFound)
            {
                return true;
            }

            // 2. 模板都没命中 → 不是登录界面
            // 刻意不做 OCR 兜底：只要有一个输入框在（不管空不空），模板都能稳定命中；
            // OCR 单次 100~300ms，留在主循环里会把隐藏延迟拉长、还会增加误判风险。
            return false;
        }

        public void Dispose()
        {
            Stop();
            _usernameTemplate?.Dispose();
            _passwordTemplate?.Dispose();
        }
    }
}
