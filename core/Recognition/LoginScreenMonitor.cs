using NG_bear.core.Capture;
using NG_bear.core.Logging;
using NG_bear.core.StateMachine;
using NG_bear.core.Window;
using OpenCvSharp;
using System.Drawing;
using Rect = OpenCvSharp.Rect;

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
    /// 与状态机的分工：
    ///   - 状态机用 300ms 长线判定登录 / 世界内，只决定本识别器能否运行；
    ///   - 本识别器 50ms 刷新，在自己的节奏里实时给出显隐结论。
    ///
    /// 搜索范围自适应：
    ///   - 没有已知位置时全图扫描，命中那一帧同时确定搜索窗口，并直接计入确认帧数；
    ///   - 之后只在命中位置附近的局部窗口里匹配，窗口取模板尺寸的 3 倍；
    ///   - 局部窗口连续 3 次匹配不到，作废窗口，下一轮重新全图定位。
    ///
    /// 同时匹配全部登录界面模板（用户名 / 密码 / 登录按钮 / 左上锚点 / 选服务器 / 选角色），
    /// 任意一张命中就认为登录界面还在，避免单张模板被遮挡或改字时按钮闪没。
    /// </summary>
    public sealed class LoginScreenMonitor : IDisposable
    {
        public const int PollIntervalMs = 50;

        // 50ms 一轮：3 帧确认约 150ms，4 帧撤销约 200ms
        private const int ShowConfirmTicks = 3;
        private const int HideConfirmTicks = 4;

        // 局部窗口连续这么多次匹配不到，就回到全图重新定位
        private const int RoiResetTicks = 3;

        // 局部窗口相对模板尺寸的倍数，留出窗口轻微移动 / 界面微调的空间
        private const int SearchRectScale = 3;
        private const int MinSearchRectSize = 32;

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
            IEnumerable<LoginScreenTemplate> templates)
        {
            _windowManager = windowManager;
            _capture = capture;
            _matcher = matcher;
            _logService = logService;
            _stateMachine = stateMachine;

            _templates = templates.Select(Load).ToList();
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

            // 只 Cancel 不 Dispose：循环里的 Task.Delay 可能正拿着 token，
            // 由 LoopAsync 的 finally 负责释放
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
                MatchResult match = Find(frame, entry, out Rectangle hitRect);
                if (!match.IsFound)
                {
                    OnRoiMiss(entry);
                    continue;
                }

                found = true;

                // 命中同时确定搜索窗口，这一帧直接计入确认，不等下一轮
                entry.RoiMissTicks = 0;
                entry.SearchRect = BuildSearchRect(frame, entry, hitRect);

                // 只有用户名 / 密码 / 登录按钮能当锚点，按优先级取最合适的一个
                int rank = RankOf(entry.Id);
                if (rank < 0 || rank >= bestRank) continue;

                bestRank = rank;
                anchor = hitRect;
            }

            Apply(found, anchor);
        }

        private void OnRoiMiss(Entry entry)
        {
            if (!entry.SearchRect.HasValue) return;

            entry.RoiMissTicks++;
            if (entry.RoiMissTicks < RoiResetTicks) return;

            // 局部窗口彻底找不到：作废，下一轮重新全图定位
            entry.SearchRect = null;
            entry.RoiMissTicks = 0;
        }

        private static int RankOf(string id) => Array.IndexOf(AnchorPriority, id);

        /// <summary>
        /// 有搜索窗口就只在窗口内匹配，没有就全图扫描。
        /// 返回的 hitRect 已经换算回客户区坐标。
        /// </summary>
        private MatchResult Find(Mat frame, Entry entry, out Rectangle hitRect)
        {
            hitRect = Rectangle.Empty;

            Rectangle search = entry.SearchRect.HasValue
                ? ClampToFrame(frame, entry.SearchRect.Value, entry)
                : new Rectangle(0, 0, frame.Width, frame.Height);

            if (search.Width < entry.Image.Width || search.Height < entry.Image.Height)
                return new MatchResult { IsFound = false };

            using var roi = new Mat(frame, new Rect(
                search.X, search.Y, search.Width, search.Height));

            MatchResult match = _matcher.Find(roi, entry.Image, entry.Threshold);
            if (!match.IsFound) return match;

            hitRect = new Rectangle(
                search.X + match.X,
                search.Y + match.Y,
                entry.Image.Width,
                entry.Image.Height);
            return match;
        }

        /// <summary>命中位置四周取模板尺寸的 3 倍作为下一轮的局部搜索窗口。</summary>
        private static Rectangle BuildSearchRect(Mat frame, Entry entry, Rectangle hit)
        {
            int width = Math.Max(hit.Width * SearchRectScale, MinSearchRectSize);
            int height = Math.Max(hit.Height * SearchRectScale, MinSearchRectSize);

            int x = hit.X + hit.Width / 2 - width / 2;
            int y = hit.Y + hit.Height / 2 - height / 2;

            return ClampToFrame(frame, new Rectangle(x, y, width, height), entry);
        }

        private static Rectangle ClampToFrame(Mat frame, Rectangle rect, Entry entry)
        {
            int width = Math.Clamp(rect.Width, entry.Image.Width, frame.Width);
            int height = Math.Clamp(rect.Height, entry.Image.Height, frame.Height);
            int x = Math.Clamp(rect.X, 0, Math.Max(0, frame.Width - width));
            int y = Math.Clamp(rect.Y, 0, Math.Max(0, frame.Height - height));

            return new Rectangle(x, y, width, height);
        }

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
            {
                entry.SearchRect = null;
                entry.RoiMissTicks = 0;
            }

            if (changed) Changed?.Invoke();
        }

        private Entry Load(LoginScreenTemplate template)
        {
            Mat image = Cv2.ImRead(template.Path);
            if (image.Empty())
            {
                image.Dispose();
                throw new InvalidOperationException(
                    $"登录界面模板加载失败：{template.Id} {template.Path}");
            }

            return new Entry(template.Id, image, template.Threshold);
        }

        public void Dispose()
        {
            if (_disposed) return;
            Stop();
            _disposed = true;

            foreach (Entry entry in _templates)
                entry.Image.Dispose();
        }

        private sealed class Entry
        {
            public Entry(string id, Mat image, double threshold)
            {
                Id = id;
                Image = image;
                Threshold = threshold;
            }

            public string Id { get; }

            public Mat Image { get; }

            public double Threshold { get; }

            /// <summary>命中后收敛出的局部搜索窗口（客户区坐标）；为空表示需要全图扫描</summary>
            public Rectangle? SearchRect { get; set; }

            /// <summary>局部窗口内连续未命中的次数</summary>
            public int RoiMissTicks { get; set; }
        }
    }
}
