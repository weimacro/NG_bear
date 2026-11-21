using NG_bear.core.Capture;
using NG_bear.core.Logging;
using NG_bear.core.StateMachine;
using NG_bear.core.Vision;
using NG_bear.core.Window;
using OpenCvSharp;
using System.Drawing;

namespace NG_bear.core.Recognition
{
    /// <summary>
    /// 一张登录界面模板。不配置固定 ROI：首次全图定位，命中后自动收敛成局部窗口。
    /// </summary>
    public sealed record LoginScreenTemplate(
        string Id,
        string Path,
        double Threshold = 0.8);

    /// <summary>
    /// 登录界面识别器：独立于状态机与 HUD，只负责回答「现在是不是登录界面」和「按钮贴哪里」。
    ///
    /// 判定全部交给 <see cref="TemplateProbe"/>：多模板任一命中、首帧全图、命中后局部跟踪、
    /// 连续 3 帧确认显示 / 4 帧确认隐藏。本类只保留「聚合 + 锚点优先级 + 对外事件」。
    /// </summary>
    public sealed class LoginScreenMonitor : IDisposable
    {
        public const int PollIntervalMs = 50;

        // 50ms 一轮：3 帧确认约 150ms，4 帧撤销约 200ms
        private const int ShowConfirmTicks = 3;
        private const int HideConfirmTicks = 4;

        // 局部窗口相对模板尺寸的倍数，留出窗口轻微移动 / 界面微调的空间
        private const int SearchRectScale = 3;
        private const int RoiResetTicks = 3;

        // 账号按钮锚点优先级：用户名框 → 密码框 → 登录按钮
        private static readonly string[] AnchorPriority =
        {
            "username", "password", "login_button",
        };

        private readonly IWindowManager _windowManager;
        private readonly IScreenCapture _capture;
        private readonly ITemplateMatcher _matcher;
        private readonly ILogService _logService;
        private readonly GameStateMachine _stateMachine;
        private readonly List<Entry> _templates;

        private readonly object _sync = new();
        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private bool _disposed;

        private bool _visible;
        private Rectangle _anchorRect = Rectangle.Empty;
        private int _hitTicks;
        private int _missTicks;

        public LoginScreenMonitor(
            IWindowManager windowManager,
            IScreenCapture capture,
            ITemplateMatcher matcher,
            ILogService logService,
            GameStateMachine stateMachine,
            TemplateStore templateStore,
            IEnumerable<LoginScreenTemplate> templates)
        {
            _windowManager = windowManager;
            _capture = capture;
            _matcher = matcher;
            _logService = logService;
            _stateMachine = stateMachine;

            _templates = templates.Select(t => new Entry(t, templateStore)).ToList();
            if (_templates.Count == 0)
                throw new ArgumentException("至少需要一张登录界面模板", nameof(templates));
            if (!_templates.Any(t => AnchorPriority.Contains(t.Id)))
                throw new ArgumentException("登录界面模板里至少需要一个可用作按钮锚点的模板", nameof(templates));
        }

        /// <summary>识别目标窗口。多开时由 HudManager 指定为当前跟踪的游戏窗口。</summary>
        public Func<IntPtr>? WindowProvider { get; set; }

        /// <summary>登录界面当前是否可见（线程安全快照）</summary>
        public bool IsVisible
        {
            get { lock (_sync) return _visible; }
        }

        /// <summary>
        /// 按钮锚点：优先取用户名框的位置（客户区物理像素）。
        /// 登录界面内切到没有输入框的页面时沿用上一次锚点，按钮不会跳。
        /// </summary>
        public Rectangle AnchorRect
        {
            get { lock (_sync) return _anchorRect; }
        }

        /// <summary>可见性或锚点变化的通知，在识别线程上触发</summary>
        public event Action? Changed;

        public void Start()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_cts != null) return;

            var cts = new CancellationTokenSource();
            _cts = cts;
            _loopTask = Task.Run(() => LoopAsync(cts));
            _logService.Info("登录识别", $"登录界面识别已启动：{PollIntervalMs}ms");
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
            try { task?.Wait(1000); } catch { /* 超时后循环会自行退出 */ }

            Reset();
            _logService.Info("登录识别", "登录界面识别已停止");
        }

        private async Task LoopAsync(CancellationTokenSource cts)
        {
            CancellationToken token = cts.Token;

            try
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        Tick();
                    }
                    catch (Exception ex)
                    {
                        _logService.Detail("登录识别", $"识别异常：{ex.Message}");
                    }

                    try
                    {
                        await Task.Delay(PollIntervalMs, token).ConfigureAwait(false);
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

        private void Tick()
        {
            // 状态机已确定不处于登录状态：本识别器完全不跑，不截图不匹配
            if (_stateMachine.CurrentState != GameState.Login)
            {
                Apply(found: false, Rectangle.Empty);
                return;
            }

            IntPtr hwnd = WindowProvider?.Invoke() ?? IntPtr.Zero;
            if (hwnd == IntPtr.Zero
                || _windowManager.IsWindowMinimized(hwnd)
                || !_windowManager.IsForeground(hwnd))
            {
                // 看不到画面时不产生新结论，回到游戏后重新识别即可
                return;
            }

            using Mat frame = _capture.Capture(hwnd);
            if (frame.Empty()) return;

            bool found = false;
            Rectangle anchor = Rectangle.Empty;
            int bestRank = int.MaxValue;

            foreach (Entry entry in _templates)
            {
                entry.Probe.Tick(frame, _matcher);
                if (!entry.Probe.IsHit) continue;

                found = true;

                // 只有用户名 / 密码 / 登录按钮能当锚点，按优先级取最合适的一个
                int rank = RankOf(entry.Id);
                if (rank < 0 || rank >= bestRank) continue;

                bestRank = rank;
                anchor = entry.Probe.LastBounds;
            }

            Apply(found, anchor);
        }

        private static int RankOf(string id) => Array.IndexOf(AnchorPriority, id);

        private void Apply(bool found, Rectangle anchor)
        {
            bool changed = false;
            bool visible;
            Rectangle rect;

            lock (_sync)
            {
                if (found)
                {
                    _hitTicks++;
                    _missTicks = 0;
                }
                else
                {
                    _missTicks++;
                    _hitTicks = 0;
                }

                if (!_visible && _hitTicks >= ShowConfirmTicks)
                {
                    _visible = true;
                    changed = true;
                }
                else if (_visible && _missTicks >= HideConfirmTicks)
                {
                    _visible = false;
                    _anchorRect = Rectangle.Empty;
                    changed = true;
                }

                if (_visible && anchor != Rectangle.Empty && AnchorMoved(_anchorRect, anchor))
                {
                    _anchorRect = anchor;
                    changed = true;
                }

                visible = _visible;
                rect = _anchorRect;
            }

            if (!changed) return;

            _logService.Detail("登录识别", visible
                ? $"登录界面可见，锚点 ({rect.Left},{rect.Top}) {rect.Width}x{rect.Height}"
                : "登录界面不可见");

            Changed?.Invoke();
        }

        /// <summary>
        /// 锚点位移超过 2px 才认为变了：模板匹配本身有 1~2px 抖动，
        /// 每帧都通知会让 HUD 按钮持续微跳。
        /// </summary>
        private static bool AnchorMoved(Rectangle current, Rectangle next)
        {
            return Math.Abs(current.X - next.X) > 2
                || Math.Abs(current.Y - next.Y) > 2
                || Math.Abs(current.Width - next.Width) > 2
                || Math.Abs(current.Height - next.Height) > 2;
        }

        private void Reset()
        {
            bool changed;

            lock (_sync)
            {
                changed = _visible;
                _visible = false;
                _anchorRect = Rectangle.Empty;
                _hitTicks = 0;
                _missTicks = 0;
            }

            foreach (Entry entry in _templates)
                entry.Probe.Reset();

            if (changed) Changed?.Invoke();
        }

        public void Dispose()
        {
            if (_disposed) return;
            Stop();
            _disposed = true;

            // 模板图归 TemplateStore 所有，这里只释放探测器自己缓存的缩放图
            foreach (Entry entry in _templates)
                entry.Probe.Dispose();
        }

        private sealed class Entry
        {
            public Entry(LoginScreenTemplate template, TemplateStore store)
            {
                Id = template.Id;
                Probe = new TemplateProbe(new TemplateProbeConfig
                {
                    Image = store.Get(template.Path),
                    Threshold = template.Threshold,
                    AdaptiveSearchScale = SearchRectScale,
                    AdaptiveResetMisses = RoiResetTicks,
                    ConfirmHitFrames = 1,
                    ConfirmMissFrames = 1,
                });
            }

            public string Id { get; }

            public TemplateProbe Probe { get; }
        }
    }
}
