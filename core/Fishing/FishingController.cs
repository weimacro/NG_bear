using NG_bear.core.Automation;
using NG_bear.core.Logging;
using NG_bear.core.MultiInstance;
using NG_bear.core.Platform;
using NG_bear.core.Recognition;
using NG_bear.core.Vision;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NG_bear.core.Fishing
{
    /// <summary>钓鱼阶段。</summary>
    public enum FishingPhase
    {
        Idle,
        Casting,       // 自动模式：程序抛竿
        WaitingCast,   // 手动模式：等待玩家抛竿
        WaitingBite,
        Reeling,
        Slack,
        WaitingExit,   // 本轮结束后等画面稳定退出钓鱼状态
        Retrying,
        Completed,
        Failed,
        Stopped,
    }

    /// <summary>钓鱼期间需要避让的其他界面（地图 / 背包 / 聊天 / 容器等）。</summary>
    public sealed record FishingInterferenceTemplate(
        string Name, string Path, System.Drawing.RectangleF? Roi, double Threshold = 0.8);

    /// <summary>
    /// 单轮钓鱼托管：
    /// 右键长按抛竿（随机 1400~2000ms 后松手）→ 等待上钩（中央白色水花突增）→
    /// 左键长按收杆，鱼竿偏红时 300ms 内松手，恢复后重新按住。
    ///
    /// 约定：
    /// - 画面只从 FrameHub 借帧，输入只走 ActionKit，不直接截图、不直接碰 IGameInputService；
    /// - 游戏不在前台时没有画面，所有计时暂停，避免用户打开控制台查看状态被误判超时；
    /// - 钓竿皮肤不参与模板匹配，只比较鱼竿区域「强红像素占比」相对基线的抬升；
    /// - 是否进入 / 退出钓鱼模式统一由 FishingModeRecognizer 判定（右下地图图标 + 左下聊天按钮 +
    ///   左上 fps/ping 交叉验证），本类只消费 Unknown / Normal / Fishing，不再自行推断；
    /// - 左上角 5% 基准差只作为辅助诊断日志，不参与任何模式切换。
    /// </summary>
    public sealed class FishingController : IDisposable
    {
        // ===== 时序 =====
        private const int LoopIntervalMs = 30;
        private const int MaxFrameAgeMs = 200;
        private const int WarmupFrames = 4;

        private const int CastHoldMinMs = 1400;
        private const int CastHoldMaxMs = 2000;
        private const int BiteBaselineMs = 1500;   // 进入等待后先稳定，不判上钩
        private const int BiteWindowMs = 3000;     // 滑动基线窗口：每次抛竿后按最近 3 秒水面滚动计算
        private const int BiteWindowMinSamples = 20;
        // 上钩 / 收杆超时不再写死在这里：由 FishingOptions 按任务类型传入并夹取
        // 上钩分两档：明显爆发 1 帧直接收杆；边缘抬升要连续 2 个「不同帧」确认，
        // 避免高亮水面/浪花单帧抖动误触，同时仍能在 100ms 左右响应真正的气泡。
        private const int BiteConfirmFrames = 2;
        private const int RedConfirmFrames = 1;
        private const int SlackTimeoutMs = 5000;   // 松手后等鱼竿真正恢复，不能提前重按
        private const int SlackMinMs = 250;        // 松手后最短等待，避免立刻重按
        private const int MaxFailures = 3;
        // 每轮退出后必须等识别器连续确认 Normal，再随机等 1000~3000ms 才抛下一竿，
        // 避免刚收杆/结算动画还没结束就右键，导致抛竿无效或误判“已退出”。
        // （500ms 的连续确认由 FishingModeRecognizer 内部完成，本类不重复维护退出阈值。）
        private const int ExitSettleMinMs = 1000;
        private const int ExitSettleMaxMs = 3000;
        // 退出确认的硬上限：识别器长期给不出 Normal（基准/模板失准、画面一直 Unknown）时，
        // 保持安全状态并停止任务，不能无限停在 WaitingExit，也不能把 Unknown 伪装成已退出。
        private const int ExitWaitMaxMs = 15000;

        // 异常退出时保存识别区域裁剪的目录（与控制台「截图到 debug」一致）
        private static readonly string DebugDir = NG_bear.core.Platform.AppPaths.Current.DebugDirectory;
        // 地图/背包模板是全帧匹配（实测 5 个探针合计约 240ms）。原来 300ms 一次会把
        // 30ms 的钓鱼循环拖到 6~7fps，气泡最亮的那几帧经常采样不到；
        // 放宽到 1s 后循环基本保持 30ms，手动打开界面最多 1s 内仍会被检测到并停止。
        private const int InterferenceIntervalMs = 1000;

        // ===== 视觉阈值 =====
        // 上钩：屏幕正中出现白色气泡 + 浅蓝色水花，只盯准星附近的小区域；
        // 区域越大越容易把远处浪花/亮水面算进来，鱼漂本身就在准星附近。
        private static readonly System.Drawing.RectangleF BiteRoi = new(0.40f, 0.40f, 0.20f, 0.22f);
        // 上钩只看相对基线的抬升：不同钓点水面本身的白色占比差别很大（实测 0.2%~6.6%），
        // 固定阈值或单纯 1.8 倍都会漏判。这里用中位基线 + 普通/强两档：
        // 亮水面只抬升 1pp 左右的气泡也能被普通档连续 2 帧抓到，大爆发则 1 帧直接收杆。
        private const double BiteWhiteFloor = 0.005;
        private const double BiteNormalRatio = 1.20;
        private const double BiteNormalDelta = 0.006;
        private const double BiteStrongRatio = 1.60;
        private const double BiteStrongDelta = 0.015;

        // 变色：右侧鱼竿区域的强红像素占比相对基线抬升（皮肤无关）
        private static readonly System.Drawing.RectangleF RodRoi = new(0.68f, 0.12f, 0.32f, 0.88f);
        private const double RedDelta = 0.02;
        private const double RedFloor = 0.015;

        // 钓鱼状态识别：统一交给 FishingModeRecognizer（Unknown / Normal / Fishing）。
        // 左上角 5% 基准差只保留为诊断数据（区域含 fps/ping 数字，本身会漂移），不参与模式判定。
        private static readonly System.Drawing.RectangleF ModeRoi = new(0f, 0f, 0.05f, 0.05f);
        private const int CastEnterTimeoutMs = 6000;
        private const int UnknownWarnMs = 3000;

        // 上钩气泡：白色 + 浅蓝色（OpenCV 是 BGR 顺序）。
        // 水面本身是更深的蓝（红通道低），浅蓝范围把 R 抬高，避免把水面算进来。
        private static readonly Scalar BubbleWhiteLow = new(200, 200, 200);
        private static readonly Scalar BubbleWhiteHigh = new(255, 255, 255);
        private static readonly Scalar BubbleBlueLow = new(190, 170, 140);
        private static readonly Scalar BubbleBlueHigh = new(255, 255, 235);

        // 变色：强红
        private static readonly Scalar RedLow = new(0, 0, 140);
        private static readonly Scalar RedHigh = new(110, 110, 255);

        private readonly FrameHub _frames;
        private readonly ITemplateMatcher _matcher;
        private readonly ActionKit _actions;
        private readonly ILogService _log;
        private readonly TemplateStore _templateStore;
        private readonly IReadOnlyList<FishingInterferenceTemplate> _interferenceTemplates;
        private readonly FishingModeRecognizer _mode;
        private readonly Random _random = new();
        private readonly object _inputGate = new();

        private List<(TemplateProbe Probe, string Name)>? _interferenceProbes;
        private CancellationTokenSource? _cts;
        private Task? _runTask;
        private volatile bool _running;
        private bool _autoCast = true;
        private int _targetCount = 1;
        private int _completedCount;

        // 超时参数由 UI 线程在保存 / 启动时写入，后台循环每轮读取
        private volatile int _biteTimeoutMs = FishingOptions.DefaultBiteTimeoutMs;
        private volatile int _reelTimeoutMs = FishingOptions.DefaultReelTimeoutMs;
        private bool _disposed;

        // ===== 循环状态（循环线程读写；跨线程读的只有 Phase / StatusText）=====
        private FishingPhase _phase = FishingPhase.Idle;
        private volatile string _statusText = "未启动";
        private long _phaseStartedAt;
        private long _castStartedAt;
        private int _castHoldMs;
        private long _waitStartedAt;
        private long _reelStartedAt;
        private long _slackStartedAt;
        private long _nextCastAt;
        private long _exitWaitStartedAt;
        private long _pauseStartedAt;
        private int _warmup;
        private Mat? _modeBaseline;
        private double _modeDiff;
        private FishingModeState _lastModeState = FishingModeState.Unknown;
        private long _unknownSince;
        private bool _unknownLogged;
        private long _castReleasedAt;
        private long _lastStateLogAt;
        private readonly Queue<(long At, double Ratio)> _biteWindow = new();
        private long _lastBiteSeq;
        private double _rodRedSum;
        private int _rodRedSamples;
        private double _rodRedBaseline;
        private double _bitePeakRatio;
        private int _whiteFrames;
        private int _redFrames;
        private int _recoverFrames;
        private int _failures;
        private long _lastMetricLogAt;
        private long _lastInterferenceAt;
        private long _lastRetryCancelAt;
        private bool _frameMissingLogged;
        private IntPtr _hwnd;
        private bool _leftDown;
        private bool _rightDown;

        public FishingController(
            FrameHub frames,
            ITemplateMatcher matcher,
            ActionKit actions,
            ILogService log,
            TemplateStore templateStore,
            IReadOnlyList<FishingInterferenceTemplate> interferenceTemplates,
            string worldHudTemplatePath,
            string chatClosedTemplatePath,
            string chatOpenTemplatePath)
        {
            _frames = frames;
            _matcher = matcher;
            _actions = actions;
            _log = log;
            _templateStore = templateStore;
            _interferenceTemplates = interferenceTemplates;
            _mode = new FishingModeRecognizer(
                matcher, templateStore,
                worldHudTemplatePath, chatClosedTemplatePath, chatOpenTemplatePath);
        }

        /// <summary>循环是否还在跑（自动模式完成 / 失败后结束；手动模式保持运行等待下一次抛竿）。</summary>
        public bool IsRunning => _running;

        /// <summary>当前是否为手动抛竿模式（开关常驻）。</summary>
        public bool IsManualMode => !_autoCast;

        public FishingPhase Phase => _phase;

        /// <summary>给功能页显示的中文状态。</summary>
        public string StatusText => _statusText;

        /// <summary>阶段或状态文字变化；由后台线程触发，UI 需要自行切回 Dispatcher。</summary>
        public event Action? StatusChanged;

        /// <param name="autoCast">
        /// true = 程序右键抛竿；false = 玩家手动抛竿，程序只负责检测进入钓鱼模式、上钩识别与收杆。
        /// </param>
        /// <param name="options">
        /// 时序参数（上钩 / 收杆超时）；不传时用默认值，传入值会先夹取到允许范围。
        /// </param>
        public void Start(bool autoCast = true, int targetCount = 1, FishingOptions? options = null)
        {
            if (_disposed || IsRunning) return;

            if (!_frames.IsRunning)
            {
                SetPhase(FishingPhase.Failed, "请先启动辅助（画面未运行）");
                return;
            }

            _autoCast = autoCast;
            _targetCount = Math.Max(1, targetCount);

            FishingOptions timing = (options ?? new FishingOptions()).Normalized();
            _biteTimeoutMs = timing.BiteTimeoutMs;
            _reelTimeoutMs = timing.ReelTimeoutMs;
            _completedCount = 0;
            CleanupRun();
            ResetRunState();
            EnsureInterferenceProbes();

            _running = true;
            SetPhase(
                autoCast ? FishingPhase.Casting : FishingPhase.WaitingCast,
                autoCast ? "准备抛竿" : "已开启手动模式，等待抛竿");

            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            _runTask = Task.Run(async () =>
            {
                try { await RunAsync(token); }
                finally
                {
                    _running = false;
                    StatusChanged?.Invoke();
                }
            });
        }

        public void Stop()
        {
            CancellationTokenSource? cts = _cts;
            if (cts == null && !IsRunning) return;

            try { cts?.Cancel(); } catch { /* 已释放 / 已取消 */ }

            // 先释放按键，避免停止后游戏一直按着左键/右键
            ReleaseAllButtons();

            try { _runTask?.Wait(800); } catch { /* 超时后后台循环自行退出 */ }

            _running = false;
            CleanupRun();

            if (_phase != FishingPhase.Completed && _phase != FishingPhase.Failed)
                SetPhase(FishingPhase.Stopped, "已停止");
        }

        /// <summary>
        /// 运行中更新时序参数：只影响后续的超时判定，不打断当前一轮、不重启任务。
        /// 供实时触发页保存参数后立即生效；字段是 volatile，后台循环下一轮即可读到。
        /// </summary>
        public void ApplyOptions(FishingOptions options)
        {
            FishingOptions timing = options.Normalized();

            _biteTimeoutMs = timing.BiteTimeoutMs;
            _reelTimeoutMs = timing.ReelTimeoutMs;
        }

        private void CleanupRun()
        {
            _cts?.Dispose();
            _cts = null;
            _runTask = null;
        }

        private void ResetRunState()
        {
            _phase = FishingPhase.Casting;
            _phaseStartedAt = 0;
            _castStartedAt = 0;
            _castHoldMs = 0;
            _waitStartedAt = 0;
            _reelStartedAt = 0;
            _slackStartedAt = 0;
            _nextCastAt = 0;
            _pauseStartedAt = 0;
            _warmup = 0;
            _modeBaseline?.Dispose();
            _modeBaseline = null;
            _modeDiff = 0;
            _mode.Reset();
            _lastModeState = FishingModeState.Unknown;
            _unknownSince = 0;
            _unknownLogged = false;
            _castReleasedAt = 0;
            _lastStateLogAt = 0;
            _exitWaitStartedAt = 0;
            _biteWindow.Clear();
            _lastBiteSeq = 0;
            _rodRedSum = 0;
            _rodRedSamples = 0;
            _rodRedBaseline = 0;
            _bitePeakRatio = 0;
            _whiteFrames = 0;
            _redFrames = 0;
            _recoverFrames = 0;
            _failures = 0;
            _frameMissingLogged = false;
            _lastMetricLogAt = 0;
            _lastInterferenceAt = 0;
            _lastRetryCancelAt = 0;
        }

        private void EnsureInterferenceProbes()
        {
            if (_interferenceProbes != null) return;

            var probes = new List<(TemplateProbe Probe, string Name)>();

            foreach (FishingInterferenceTemplate template in _interferenceTemplates)
            {
                try
                {
                    probes.Add((new TemplateProbe(new TemplateProbeConfig
                    {
                        Image = _templateStore.Get(template.Path),
                        Roi = template.Roi,
                        Threshold = template.Threshold,
                        ConfirmHitFrames = 2,
                        ConfirmMissFrames = 2,
                    }), template.Name));
                }
                catch (Exception ex)
                {
                    _log.Warning("钓鱼", $"干扰界面模板 {template.Name} 不可用：{ex.Message}");
                }
            }

            _interferenceProbes = probes;
        }

        private async Task RunAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                using FrameLease lease = _frames.Acquire(MaxFrameAgeMs);

                if (!lease.IsValid)
                {
                    // 游戏不在前台：真实按键必须立刻释放，否则会落到别的窗口上
                    ReleaseAllButtons();

                    // 暂停所有计时，避免看控制台时误判超时；恢复后必须重新确认视觉模式
                    if (_pauseStartedAt == 0)
                    {
                        _pauseStartedAt = Environment.TickCount64;
                        _mode.Reset();
                        _lastModeState = FishingModeState.Unknown;
                        _unknownSince = 0;
                        _unknownLogged = false;

                        if (!_frameMissingLogged)
                        {
                            _frameMissingLogged = true;
                            _log.Warning("钓鱼", "没有可用画面（游戏需在前台），计时已暂停");
                        }
                    }

                    try { await Task.Delay(LoopIntervalMs, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }

                    continue;
                }

                if (_pauseStartedAt != 0)
                {
                    ShiftTimers(Environment.TickCount64 - _pauseStartedAt);
                    _pauseStartedAt = 0;
                    _frameMissingLogged = false;
                }

                _hwnd = lease.Hwnd;

                // 启动后先用第一帧捕获左上角基准，作为「未抛竿」状态
                if (_modeBaseline == null)
                {
                    CaptureModeBaseline(lease.Image);

                    try { await Task.Delay(LoopIntervalMs, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }

                    continue;
                }

                // 画面稳定几帧再开始，避免刚激活窗口的过渡帧影响判定
                if (_warmup < WarmupFrames)
                {
                    _warmup++;

                    try { await Task.Delay(LoopIntervalMs, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }

                    continue;
                }

                long now = Environment.TickCount64;
                // 统一模式识别：Unknown / Normal / Fishing 是业务阶段唯一可消费的视觉结论
                FishingModeState mode = _mode.Tick(lease.Image, now);
                double modeDiff = ModeDiff(lease.Image); // 仅诊断，不参与任何切换

                if (mode != _lastModeState)
                {
                    _log.Info("钓鱼", $"[钓鱼识别] {_lastModeState} → {mode}：{_mode.Describe()}");
                    _lastModeState = mode;
                }

                UpdateUnknownWatch(now, mode);

                if (now - _lastStateLogAt >= 1000)
                {
                    _lastStateLogAt = now;
                    _log.Detail("钓鱼",
                        $"[钓鱼识别] {_mode.Describe()} / 左上角差异 {modeDiff:F1}");
                }

                // 进入地图 / 背包 / 聊天等界面：立即松手并停止本轮
                if (ShouldCheckInterference(now)
                    && CheckInterference(lease.Image) is string interfaceName)
                {
                    AbortForInterference(interfaceName);
                    return;
                }

                switch (_phase)
                {
                    case FishingPhase.Casting:
                        TickCasting(now, mode);
                        break;
                    case FishingPhase.WaitingCast:
                        TickWaitingCast(mode);
                        break;
                    case FishingPhase.WaitingBite:
                        TickWaitingBite(now, lease.Image, lease.Sequence, mode);
                        break;
                    case FishingPhase.Reeling:
                        TickReeling(now, lease.Image, mode);
                        break;
                    case FishingPhase.Slack:
                        TickSlack(now, lease.Image, mode);
                        break;
                    case FishingPhase.WaitingExit:
                    case FishingPhase.Retrying:
                        TickExit(now, lease.Image, mode);
                        break;
                    default:
                        ReleaseAllButtons();
                        return;
                }

                try { await Task.Delay(LoopIntervalMs, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }

            ReleaseAllButtons();
        }

        /// <summary>Unknown 持续过久时提示识别异常（每段 Unknown 只记一次）。</summary>
        private void UpdateUnknownWatch(long now, FishingModeState mode)
        {
            if (mode != FishingModeState.Unknown)
            {
                _unknownSince = 0;
                _unknownLogged = false;
                return;
            }

            if (_unknownSince == 0)
            {
                _unknownSince = now;
                return;
            }

            if (_unknownLogged || now - _unknownSince < UnknownWarnMs) return;

            _unknownLogged = true;
            _log.Warning("钓鱼",
                $"[钓鱼识别] 画面无法判断钓鱼模式（已持续 {now - _unknownSince}ms，不推进任何阶段）：{_mode.Describe()}");
        }

        // ===== 各阶段 =====

        private void TickCasting(long now, FishingModeState mode)
        {
            if (_castStartedAt == 0 && _castReleasedAt == 0)
            {
                if (_nextCastAt != 0 && now < _nextCastAt) return;

                _nextCastAt = 0;

                // 没确认正常游戏画面就不按右键：Unknown / 仍在钓鱼都不允许抛竿
                if (mode != FishingModeState.Normal)
                {
                    if (now - _phaseStartedAt > CastEnterTimeoutMs)
                        Fail("抛竿前未确认正常游戏画面");

                    return;
                }

                _castHoldMs = _random.Next(CastHoldMinMs, CastHoldMaxMs + 1);
                _castStartedAt = now;

                if (!PressOrFail(BackgroundMouseButton.Right)) return;
                SetPhase(FishingPhase.Casting, $"抛竿：右键长按 {_castHoldMs}ms");
                return;
            }

            // 长按中：到时间松手，再等识别器确认进入钓鱼模式
            if (_castStartedAt != 0)
            {
                if (now - _castStartedAt < _castHoldMs) return;

                ReleaseButton(BackgroundMouseButton.Right);
                _castStartedAt = 0;
                _castReleasedAt = now;

                SetPhase(FishingPhase.Casting, "已松手，等待进入钓鱼模式");
                return;
            }

            if (mode == FishingModeState.Fishing)
            {
                _castReleasedAt = 0;
                BeginBiteWait(now, "已确认进入钓鱼模式，等待上钩");
                return;
            }

            if (now - _castReleasedAt > CastEnterTimeoutMs)
                Fail("抛竿后未确认进入钓鱼模式");
        }

        /// <summary>
        /// 手动模式：常驻等待玩家抛竿。识别器确认进入钓鱼模式后开始上钩识别；
        /// Unknown 只更新提示文字，不切换阶段。
        /// </summary>
        private void TickWaitingCast(FishingModeState mode)
        {
            if (mode == FishingModeState.Fishing)
            {
                BeginBiteWait(Environment.TickCount64, "已确认进入钓鱼模式，等待上钩");
                return;
            }

            string text = mode == FishingModeState.Normal
                ? "手动模式：等待抛竿"
                : _mode.HasSeenNormal
                    ? "手动模式：等待抛竿（画面识别不确定）"
                    : "手动模式：等待确认正常游戏画面";

            if (text != _statusText)
                SetPhase(FishingPhase.WaitingCast, text);
        }

        private void BeginBiteWait(long now, string text)
        {
            _exitWaitStartedAt = 0;
            _waitStartedAt = now;
            _biteWindow.Clear();
            _lastBiteSeq = 0;
            _rodRedSum = 0;
            _rodRedSamples = 0;
            _bitePeakRatio = 0;
            _whiteFrames = 0;
            _lastMetricLogAt = 0;

            SetPhase(FishingPhase.WaitingBite, text);
        }

        private void TickWaitingBite(long now, Mat frame, long sequence, FishingModeState mode)
        {
            // 识别器已连续确认正常 HUD 恢复：鱼跑了 / 用户取消
            if (mode == FishingModeState.Normal)
            {
                Fail("已退出钓鱼模式（鱼跑了或取消了）");
                return;
            }

            double white = BubbleRatio(frame);
            double red = StrongRedRatio(frame);
            _rodRedSum += red;
            _rodRedSamples++;
            _bitePeakRatio = Math.Max(_bitePeakRatio, white);

            // 滑动基线：每次抛竿重新累积最近 3 秒的水面占比，用中位数避免气泡本身把阈值抬高
            _biteWindow.Enqueue((now, white));
            while (_biteWindow.Count > 0 && now - _biteWindow.Peek().At > BiteWindowMs)
                _biteWindow.Dequeue();

            if (now - _waitStartedAt < BiteBaselineMs || _biteWindow.Count < BiteWindowMinSamples)
                return;

            double baseline = Median(_biteWindow);
            double normalTrigger = Math.Max(
                Math.Max(baseline * BiteNormalRatio, baseline + BiteNormalDelta), BiteWhiteFloor);
            double strongTrigger = Math.Max(baseline * BiteStrongRatio, baseline + BiteStrongDelta);

            if (now - _lastMetricLogAt >= 1000)
            {
                _lastMetricLogAt = now;
                _log.Detail("钓鱼",
                    $"等待上钩指标：中心气泡（白+浅蓝）{white:P1} / 峰值 {_bitePeakRatio:P1} / 中位基线 {baseline:P1} / 普通阈值 {normalTrigger:P1} / 强阈值 {strongTrigger:P1}，鱼竿红 {red:P1}");
            }

            // 同一帧会被 30ms 循环重复取到，确认帧必须按「不同帧」计数，
            // 否则 2 帧确认可能只用了同一张图，去抖就失效了。
            if (sequence != _lastBiteSeq)
            {
                _lastBiteSeq = sequence;

                if (white >= strongTrigger)
                    _whiteFrames = BiteConfirmFrames;
                else if (white >= normalTrigger)
                    _whiteFrames++;
                else
                    _whiteFrames = 0;
            }

            if (_whiteFrames >= BiteConfirmFrames)
            {
                _rodRedBaseline = _rodRedSamples > 0 ? _rodRedSum / _rodRedSamples : red;
                _reelStartedAt = now;
                _redFrames = 0;
                _lastMetricLogAt = 0;

                // 上钩当帧直接按左键，不再经过额外阶段，保证 100ms 内开始收杆
                if (!PressOrFail(BackgroundMouseButton.Left)) return;
                SetPhase(FishingPhase.Reeling,
                    $"上钩，立即收杆（气泡 {white:P1} / 基线 {baseline:P1}）");
                return;
            }

            if (now - _waitStartedAt > _biteTimeoutMs)
                Fail($"等待上钩超时（气泡峰值 {_bitePeakRatio:P1}）");
        }

        private void TickReeling(long now, Mat frame, FishingModeState mode)
        {
            // 识别器已确认正常 HUD 恢复 = 退出钓鱼模式；没有红杆的鱼也靠这个结束
            if (mode == FishingModeState.Normal)
            {
                Complete();
                return;
            }

            double red = StrongRedRatio(frame);
            bool changed = red > Math.Max(_rodRedBaseline + RedDelta, RedFloor);
            _redFrames = changed ? _redFrames + 1 : 0;

            if (now - _lastMetricLogAt >= 1000)
            {
                _lastMetricLogAt = now;
                _log.Detail("钓鱼", $"收杆指标：鱼竿红 {red:P1} / 基线 {_rodRedBaseline:P1}");
            }

            if (_redFrames >= RedConfirmFrames)
            {
                ReleaseButton(BackgroundMouseButton.Left);
                _slackStartedAt = now;
                _recoverFrames = 0;
                _lastMetricLogAt = 0;

                SetPhase(FishingPhase.Slack,
                    $"鱼竿变色（红色 {red:P1} / 基线 {_rodRedBaseline:P1}），松手等待恢复");
                return;
            }

            if (now - _reelStartedAt > _reelTimeoutMs)
                Fail("收杆超时");
        }

        private void TickSlack(long now, Mat frame, FishingModeState mode)
        {
            // 松手后最短等待，避免立刻重按
            if (now - _slackStartedAt < SlackMinMs) return;

            // 松手期间识别器已确认退出钓鱼模式：本轮完成
            if (mode == FishingModeState.Normal)
            {
                Complete();
                return;
            }

            double red = StrongRedRatio(frame);
            double recoverLimit = Math.Max(_rodRedBaseline + RedDelta * 0.25, RedFloor * 0.5);
            bool recovered = red <= recoverLimit;
            _recoverFrames = recovered ? _recoverFrames + 1 : 0;

            if (now - _lastMetricLogAt >= 1000)
            {
                _lastMetricLogAt = now;
                _log.Detail("钓鱼", $"松手恢复指标：鱼竿红 {red:P1} / 恢复阈值 {recoverLimit:P1}");
            }

            if (_recoverFrames >= 2 || now - _slackStartedAt > SlackTimeoutMs)
            {
                _reelStartedAt = now;
                _redFrames = 0;
                _lastMetricLogAt = 0;

                if (!PressOrFail(BackgroundMouseButton.Left)) return;
                SetPhase(FishingPhase.Reeling, "鱼竿恢复，继续收杆");
            }
        }

        /// <summary>
        /// 本轮结束 / 失败后的退出确认：只接受统一识别器的 Normal（内部已连续确认 500ms）。
        /// Unknown / Fishing 继续等待且不发任何输入；超过上限则安全停止，绝不把未知伪装成已退出。
        /// 自动模式确认后随机等 1000~3000ms 再抛下一竿；手动模式回到等待抛竿。
        /// </summary>
        private void TickExit(long now, Mat frame, FishingModeState mode)
        {
            if (mode != FishingModeState.Normal)
            {
                // 超过硬上限仍拿不到 Normal：保持安全状态并停止，不让退出确认长期卡住
                if (_exitWaitStartedAt != 0 && now - _exitWaitStartedAt > ExitWaitMaxMs)
                {
                    string? dir = _mode.SaveDebugCrops(frame, DebugDir);
                    _log.Warning("钓鱼",
                        $"退出识别超时（已等待 {(now - _exitWaitStartedAt) / 1000.0:F1}s）：{_mode.Describe()}"
                        + (dir == null ? "" : $"，识别区域已保存到 {dir}"));

                    ReleaseAllButtons();
                    SetPhase(FishingPhase.Failed, $"退出识别超时（{mode}），已停止");
                    return;
                }

                // 仅确认仍在钓鱼画面时才补左键取消；Unknown 不执行输入
                if (mode == FishingModeState.Fishing
                    && now - _phaseStartedAt > 3000
                    && now - _lastRetryCancelAt > 3000)
                {
                    _lastRetryCancelAt = now;
                    ClickCancel();
                }

                return;
            }

            if (!_autoCast)
            {
                ResetRoundState();
                SetPhase(FishingPhase.WaitingCast, "已确认退出钓鱼模式，等待手动抛竿");
                return;
            }

            // 最后一批次数完成：也要先确认退出，再宣布完成
            if (_completedCount >= _targetCount)
            {
                SetPhase(FishingPhase.Completed, $"已完成 {_completedCount}/{_targetCount} 次，已停止");
                return;
            }

            // 稳定退出后再抽随机间隔，避免“刚退出去就立刻右键”；重复调用不重新抽
            if (_nextCastAt == 0)
            {
                int delay = _random.Next(ExitSettleMinMs, ExitSettleMaxMs + 1);
                _nextCastAt = now + delay;

                _log.Detail("钓鱼", $"已确认退出钓鱼模式，随机等待 {delay}ms 后抛竿");
                SetPhase(FishingPhase.WaitingExit, $"已退出钓鱼，{delay}ms 后重抛");
                return;
            }

            if (now < _nextCastAt) return;

            _nextCastAt = 0;
            _exitWaitStartedAt = 0;
            _castStartedAt = 0;
            _castReleasedAt = 0;
            SetPhase(FishingPhase.Casting, "重新抛竿");
        }

        /// <summary>系统级单击左键：取消当前钓鱼 / 收杆状态（只在前台游戏窗口发送）。</summary>
        private void ClickCancel()
        {
            if (_hwnd == IntPtr.Zero) return;
            if (!_actions.SystemMouseDown(_hwnd, BackgroundMouseButton.Left)) return;

            Thread.Sleep(80);
            _actions.SystemMouseUp(_hwnd, BackgroundMouseButton.Left);
        }

        // ===== 结束 / 失败 =====

        /// <summary>
        /// 一轮钓鱼操作完成：只结束本轮，不修改视觉模式状态；
        /// 是否真正退出钓鱼画面统一交给 TickExit 等识别器确认。
        /// </summary>
        private void Complete()
        {
            ReleaseAllButtons();
            _failures = 0;

            if (_autoCast) _completedCount++;

            ResetRoundState();
            _exitWaitStartedAt = Environment.TickCount64;
            SetPhase(FishingPhase.WaitingExit,
                _autoCast
                    ? $"已完成 {_completedCount}/{_targetCount} 次，等待确认退出钓鱼模式"
                    : "本轮完成，等待确认退出钓鱼模式");
        }

        private void Fail(string reason)
        {
            ReleaseAllButtons();

            // 手动模式：失败后先等识别器确认退出钓鱼模式，再回到等待抛竿
            if (!_autoCast)
            {
                ResetRoundState();
                _exitWaitStartedAt = Environment.TickCount64;
                SetPhase(FishingPhase.Retrying, $"失败：{reason}，等待确认退出钓鱼模式");
                return;
            }

            _failures++;

            if (_failures >= MaxFailures)
            {
                SetPhase(FishingPhase.Failed, $"连续失败 {_failures} 次（{reason}），已停止");
                return;
            }

            // 只有仍确认在钓鱼画面才补一次左键取消，避免在正常世界误触
            if (_mode.State == FishingModeState.Fishing)
                ClickCancel();

            ResetRoundState();
            _exitWaitStartedAt = Environment.TickCount64;

            SetPhase(FishingPhase.Retrying,
                $"失败：{reason}，等待确认退出钓鱼模式（{_failures}/{MaxFailures}）");
        }

        /// <summary>清一轮的计时与颜色基线；不动左上角基准、识别器和自动/手动模式。</summary>
        private void ResetRoundState()
        {
            _castStartedAt = 0;
            _castReleasedAt = 0;
            _waitStartedAt = 0;
            _reelStartedAt = 0;
            _slackStartedAt = 0;
            _nextCastAt = 0;
            _exitWaitStartedAt = 0;
            _whiteFrames = 0;
            _redFrames = 0;
            _recoverFrames = 0;
            _biteWindow.Clear();
            _lastBiteSeq = 0;
            _rodRedSum = 0;
            _rodRedSamples = 0;
            _bitePeakRatio = 0;
            _lastMetricLogAt = 0;
            _lastRetryCancelAt = 0;
        }

        private void SetPhase(FishingPhase phase, string text)
        {
            _phase = phase;
            _phaseStartedAt = Environment.TickCount64;
            _statusText = text;

            if (phase == FishingPhase.Completed || phase == FishingPhase.Failed)
                _log.Info("钓鱼", text);
            else if (phase == FishingPhase.Retrying)
                _log.Warning("钓鱼", text);
            else
                _log.Info("钓鱼", text);

            StatusChanged?.Invoke();
        }

        // ===== 界面干扰 / 长按心跳 =====

        private bool ShouldCheckInterference(long now)
        {
            if (_interferenceProbes == null || _interferenceProbes.Count == 0) return false;
            if (now - _lastInterferenceAt < InterferenceIntervalMs) return false;

            _lastInterferenceAt = now;
            return true;
        }

        private string? CheckInterference(Mat frame)
        {
            if (_interferenceProbes == null) return null;

            foreach ((TemplateProbe probe, string name) in _interferenceProbes)
            {
                probe.Tick(frame, _matcher);
                if (probe.IsHit) return name;
            }

            return null;
        }

        private void AbortForInterference(string name)
        {
            ReleaseAllButtons();
            SetPhase(FishingPhase.Stopped, $"检测到其他界面（{name}），已停止");
        }

        // ===== 输入 =====

        /// <summary>
        /// 真实鼠标按下：游戏世界内的长按读系统按键状态，窗口消息只能触发一次，
        /// 所以这里走 SendInput（不移动光标、不抢焦点，仅前台窗口）。
        /// </summary>
        private bool PressButton(BackgroundMouseButton button)
        {
            lock (_inputGate)
            {
                if (button == BackgroundMouseButton.Left ? _leftDown : _rightDown) return true;
                if (_hwnd == IntPtr.Zero) return false;

                if (!_actions.SystemMouseDown(_hwnd, button))
                    return false;

                if (button == BackgroundMouseButton.Left) _leftDown = true;
                else _rightDown = true;

                return true;
            }
        }

        private bool PressOrFail(BackgroundMouseButton button)
        {
            if (PressButton(button)) return true;

            SetPhase(FishingPhase.Failed,
                "系统鼠标按下失败：请确认游戏在前台，或尝试以管理员身份运行");
            return false;
        }

        private void ReleaseButton(BackgroundMouseButton button)
        {
            lock (_inputGate)
            {
                if (button == BackgroundMouseButton.Left)
                {
                    if (!_leftDown) return;
                    _leftDown = false;
                }
                else
                {
                    if (!_rightDown) return;
                    _rightDown = false;
                }

                _actions.SystemMouseUp(_hwnd, button);
            }
        }

        private void ReleaseAllButtons()
        {
            ReleaseButton(BackgroundMouseButton.Left);
            ReleaseButton(BackgroundMouseButton.Right);
        }

        // ===== 视觉 =====

        private void CaptureModeBaseline(Mat frame)
        {
            Rect roi = ResolveRoi(frame, ModeRoi);
            using var region = new Mat(frame, roi);
            _modeBaseline = region.Clone();
            _modeDiff = 0;

            _log.Info("钓鱼",
                $"已捕获左上角诊断基准：{roi.Width}×{roi.Height}（仅用于排查日志，不参与模式判定）");
        }

        private double ModeDiff(Mat frame)
        {
            if (_modeBaseline == null) return 0;

            Rect roi = ResolveRoi(frame, ModeRoi);
            if (roi.Width <= 0 || roi.Height <= 0) return 0;
            if (_modeBaseline.Width != roi.Width || _modeBaseline.Height != roi.Height) return 0;

            using var region = new Mat(frame, roi);
            using var diff = new Mat();
            Cv2.Absdiff(region, _modeBaseline, diff);
            Scalar mean = Cv2.Mean(diff);
            _modeDiff = (mean.Val0 + mean.Val1 + mean.Val2) / 3.0;
            return _modeDiff;
        }

        private static double Median(Queue<(long At, double Ratio)> samples)
        {
            double[] values = samples.Select(s => s.Ratio).ToArray();
            Array.Sort(values);
            int mid = values.Length / 2;
            return (values.Length & 1) == 1 ? values[mid] : (values[mid - 1] + values[mid]) * 0.5;
        }

        private static double BubbleRatio(Mat frame)
        {
            Rect roi = ResolveRoi(frame, BiteRoi);
            if (roi.Width <= 0 || roi.Height <= 0) return 0;

            using var region = new Mat(frame, roi);
            using var white = new Mat();
            using var blue = new Mat();

            Cv2.InRange(region, BubbleWhiteLow, BubbleWhiteHigh, white);
            Cv2.InRange(region, BubbleBlueLow, BubbleBlueHigh, blue);

            int count = Cv2.CountNonZero(white) + Cv2.CountNonZero(blue);
            return (double)count / (roi.Width * roi.Height);
        }

        private static double StrongRedRatio(Mat frame) => RatioInRoi(frame, RodRoi, RedLow, RedHigh);

        private static double RatioInRoi(Mat frame, System.Drawing.RectangleF ratio, Scalar low, Scalar high)
        {
            Rect roi = ResolveRoi(frame, ratio);
            if (roi.Width <= 0 || roi.Height <= 0) return 0;

            using var region = new Mat(frame, roi);
            using var mask = new Mat();
            Cv2.InRange(region, low, high, mask);

            return (double)Cv2.CountNonZero(mask) / (roi.Width * roi.Height);
        }

        private static Rect ResolveRoi(Mat frame, System.Drawing.RectangleF ratio)
        {
            int x = Math.Clamp((int)(frame.Width * ratio.X), 0, Math.Max(0, frame.Width - 1));
            int y = Math.Clamp((int)(frame.Height * ratio.Y), 0, Math.Max(0, frame.Height - 1));
            int width = Math.Clamp((int)(frame.Width * ratio.Width), 1, frame.Width - x);
            int height = Math.Clamp((int)(frame.Height * ratio.Height), 1, frame.Height - y);

            return new Rect(x, y, width, height);
        }

        // ===== 暂停计时 =====

        private void ShiftTimers(long gap)
        {
            if (gap <= 0) return;

            if (_castStartedAt != 0) _castStartedAt += gap;
            if (_castReleasedAt != 0) _castReleasedAt += gap;
            if (_waitStartedAt != 0) _waitStartedAt += gap;
            if (_reelStartedAt != 0) _reelStartedAt += gap;
            if (_slackStartedAt != 0) _slackStartedAt += gap;
            if (_nextCastAt != 0) _nextCastAt += gap;
            if (_exitWaitStartedAt != 0) _exitWaitStartedAt += gap;
            if (_phaseStartedAt != 0) _phaseStartedAt += gap;
        }

        public void Dispose()
        {
            if (_disposed) return;

            Stop();
            _modeBaseline?.Dispose();
            _modeBaseline = null;
            _mode.Dispose();

            if (_interferenceProbes != null)
            {
                foreach ((TemplateProbe probe, _) in _interferenceProbes)
                    probe.Dispose();

                _interferenceProbes = null;
            }

            _disposed = true;
        }
    }
}
