using NG_bear.core.Hud;
using NG_bear.core.Logging;
using NG_bear.core.MultiInstance;
using NG_bear.core.StateMachine;
using NG_bear.core.Window;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace NG_bear.core.Map
{
    /// <summary>
    /// 坐标识别轮询服务：只做「能力门控 → 识别前台实例坐标 → 去重/传送判定 → 通知」，
    /// 不碰任何 UI。以前这段循环与去重字段都塞在 HudManager（1294 行）里，现在独立成服务。
    /// </summary>
    public sealed class CoordinatePollingService : IDisposable
    {
        public const int DefaultIntervalMs = 150;

        // 登录界面不识别坐标（那里没有坐标条）：放慢轮询，等进世界后的第一帧坐标
        private const int LoginRetryIntervalMs = 1000;

        // 被门控挡住时每 5 秒写一条日志：以前完全静默，用户只能感觉「坐标识别没启用」
        private const int GateLogIntervalMs = 5000;

        private readonly CoordinateRecognizer _recognizer;
        private readonly GameInstanceManager _instanceManager;
        private readonly GameStateMachine _stateMachine;
        private readonly HudVisibilityPolicy _visibility;
        private readonly ILogService _logService;
        private readonly Func<bool> _isPaused;
        private readonly CoordinateChangeTracker _tracker = new();

        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private bool _disposed;

        private long _lastGateLogTick;
        private bool _firstSuccessLogged;

        /// <param name="isPaused">布局编辑等需要暂停识别的状态。</param>
        public CoordinatePollingService(
            CoordinateRecognizer recognizer,
            GameInstanceManager instanceManager,
            GameStateMachine stateMachine,
            HudVisibilityPolicy visibility,
            ILogService logService,
            Func<bool> isPaused)
        {
            _recognizer = recognizer;
            _instanceManager = instanceManager;
            _stateMachine = stateMachine;
            _visibility = visibility;
            _logService = logService;
            _isPaused = isPaused;
        }

        /// <summary>识别间隔（ms）：OCR 单帧 20~35ms，150ms 在「跟得上移动」与 CPU 之间取平衡。</summary>
        public int IntervalMs { get; set; } = DefaultIntervalMs;

        /// <summary>
        /// 坐标变化时触发（在识别线程上）。参数：变化的游戏实例 + 新坐标。
        /// 调用方负责切回 UI 线程更新 ViewModel。
        /// </summary>
        public event Action<GameInstance, CoordinateResult>? CoordinateUpdated;

        public void Start()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_cts != null) return;

            var cts = new CancellationTokenSource();
            _cts = cts;
            _firstSuccessLogged = false;
            _lastGateLogTick = 0;
            _logService.Info("坐标", $"识别已启动：间隔 {IntervalMs}ms，登录界面暂停，其余状态都会尝试");
            _loopTask = Task.Run(() => LoopAsync(cts));
        }

        public void Stop()
        {
            CancellationTokenSource? cts = _cts;
            if (cts == null) return;

            _cts = null;
            Task? task = _loopTask;
            _loopTask = null;

            // 只 Cancel 不 Dispose：循环里的 Task.Delay 可能正拿着 token，由 LoopAsync 的 finally 负责释放
            try { cts.Cancel(); } catch { /* 取消失败不影响停止 */ }
            try { task?.Wait(1000); } catch { /* 超时后循环自行退出 */ }

            _tracker.Reset();
        }

        /// <summary>换窗口 / 重新启动后清空去重状态，让第一帧坐标能推给地图。</summary>
        public void ResetDedupe() => _tracker.Reset();

        private async Task LoopAsync(CancellationTokenSource cts)
        {
            CancellationToken token = cts.Token;

            try
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        // 能力门控从「必须 InWorld」降级为「排除登录界面」：
                        // 状态机模板一旦失效（历史 bug：聊天按钮 ROI 配错）坐标也不会被彻底关掉，
                        // 不会再出现「状态永远 Unknown → 坐标识别静默不工作」。
                        bool atLogin = _stateMachine.CurrentState == GameState.Login;
                        if (atLogin || _isPaused())
                        {
                            long gateNow = Environment.TickCount64;
                            if (gateNow - _lastGateLogTick >= GateLogIntervalMs)
                            {
                                _lastGateLogTick = gateNow;
                                _logService.Info("坐标", atLogin
                                    ? "坐标识别暂停：当前在登录界面，等待进入世界"
                                    : "坐标识别暂停：布局编辑中");
                            }

                            await Task.Delay(atLogin ? LoginRetryIntervalMs : IntervalMs, token)
                                .ConfigureAwait(false);
                            continue;
                        }

                        GameInstance? instance = _instanceManager.ActiveInstance;
                        if (instance == null)
                        {
                            await Task.Delay(IntervalMs, token).ConfigureAwait(false);
                            continue;
                        }

                        CoordinateResult coordinate = _recognizer.Recognize(instance.Hwnd);
                        if (!coordinate.IsFound) continue;

                        // 记录识别成功时间：地图显隐按它判断坐标是否新鲜
                        _visibility.MarkCoordinateFound();

                        if (!_firstSuccessLogged)
                        {
                            _firstSuccessLogged = true;
                            _logService.Info("坐标",
                                $"首次识别到坐标：({coordinate.X},{coordinate.Y},{coordinate.Z}) {coordinate.WorldName}-{coordinate.WorldNumber}");
                        }

                        _logService.Detail("坐标",
                            $"hwnd=0x{instance.Hwnd.ToInt64():X} X:{coordinate.X} Y:{coordinate.Y} Z:{coordinate.Z} | {coordinate.WorldName}-{coordinate.WorldNumber} | conf:{coordinate.Confidence:F2}");

                        if (!_tracker.TryRecord(coordinate, out bool teleport)) continue;

                        if (teleport)
                        {
                            CoordinateResult? previous = _tracker.Previous;
                            _logService.Detail("坐标", previous == null
                                ? $"传送: ({coordinate.X},{coordinate.Y},{coordinate.Z})，轨迹断开"
                                : $"传送: ({previous.X},{previous.Y},{previous.Z}) -> " +
                                  $"({coordinate.X},{coordinate.Y},{coordinate.Z})，轨迹断开");
                        }

                        CoordinateUpdated?.Invoke(instance, coordinate);
                    }
                    catch (Exception ex)
                    {
                        // 截图 / OCR 异常不能把循环带死，下一轮继续
                        _logService.Detail("坐标", $"识别异常: {ex.Message}");
                    }

                    try
                    {
                        await Task.Delay(IntervalMs, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
            finally
            {
                cts.Dispose();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            Stop();
            _disposed = true;
        }
    }
}
