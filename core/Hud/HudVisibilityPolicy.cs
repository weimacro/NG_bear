using System;
using System.Drawing;
using System.Threading;
using System.Windows.Threading;

namespace NG_bear.core.Hud
{
    /// <summary>
    /// HUD 显示策略：只回答「该不该显示」，不碰窗口本身。
    /// 账号 HUD 的登录态 / 输入框锚点、登录界面消失的宽限、地图坐标的新鲜度都在这里；
    /// HudManager 负责把结论落实到窗口与动画。
    /// </summary>
    public class HudVisibilityPolicy : IDisposable
    {
        // 状态机说「登录界面消失」时再等一小段才收账号 HUD：
        // 识别偶尔会抖一帧 false，随后马上又 true，立刻隐藏就会闪一下；
        // 真正点登录的情况走 OnLoginButtonClicked，仍然是立即隐藏
        private const int LoginGoneGraceMs = 600;

        // 识别不到坐标超过 1 秒就把地图 HUD 收起来
        public const int MapStaleMs = 1000;

        private readonly Action _showAccountHud;
        private readonly Action<string> _hideAccountHud;
        private readonly Action _updateHud;

        // 状态机最近一次广播的登录态：只代表「登录界面在不在」，
        // 真正显不显示还要叠加窗口活跃度（前台切换优先级更高）
        private bool _isLogin;

        // 状态机最近一次给出的用户名输入框屏幕矩形（账号 HUD 的锚点来源）
        private Rectangle _loginInputRect = Rectangle.Empty;

        // 锚点相对游戏客户区左上角的偏移：窗口内部布局只认这个相对坐标，
        // 拖动游戏窗口时相对坐标不变，内部一个控件都不用重排
        private Point _loginInputOffset;
        private bool _hasInputOffset;

        private DispatcherTimer? _loginGoneTimer;

        // 最近一次成功识别到坐标的时间戳（Environment.TickCount64，识别线程写、UI 线程读）
        private long _lastCoordFoundAt;

        public HudVisibilityPolicy(
            Action showAccountHud,
            Action<string> hideAccountHud,
            Action updateHud)
        {
            _showAccountHud = showAccountHud;
            _hideAccountHud = hideAccountHud;
            _updateHud = updateHud;
        }

        public bool IsLogin => _isLogin;

        public bool HasAnchor => _loginInputRect.Width > 0 && _loginInputRect.Height > 0;

        public Rectangle InputRect => _loginInputRect;

        public Point InputOffset => _loginInputOffset;

        public bool HasInputOffset => _hasInputOffset;

        /// <summary>坐标识别成功：地图显隐按这个时间戳判断坐标是否新鲜</summary>
        public void MarkCoordinateFound()
            => Interlocked.Exchange(ref _lastCoordFoundAt, Environment.TickCount64);

        /// <summary>
        /// 地图 HUD 的显隐只看「有没有坐标」这一条业务规则：
        /// 有坐标就显示，没有（登录界面 / 还没进世界）就收起。
        /// 布局编辑时强制显示，否则没坐标时没法调地图面板的位置和大小。
        /// 游戏在前台时还要判断坐标是否新鲜：识别不到超过 1 秒就收起，
        /// 不再把上一帧的画面一直挂着；用户把焦点放到 HUD 时识别本来就会暂停，
        /// 这时候不能把地图收掉，所以只在前台时判。
        /// </summary>
        public bool ShouldShowMap(bool hasData, bool gameForeground, bool editMode)
            => (hasData && IsCoordinateFresh(gameForeground)) || editMode;

        /// <summary>账号 HUD：以用户名输入框为唯一锚点，还没拿到锚点时先不显示</summary>
        public bool ShouldShowAccountHud(bool gameForeground)
            => _isLogin && HasAnchor && gameForeground;

        private bool IsCoordinateFresh(bool gameForeground)
            => !gameForeground
               || Environment.TickCount64 - Interlocked.Read(ref _lastCoordFoundAt) <= MapStaleMs;

        /// <summary>状态机广播登录态：先记住，再决定显示 / 延迟隐藏，最后统一刷新一次</summary>
        public void ApplyLoginState(bool isLogin)
        {
            _isLogin = isLogin;

            if (isLogin)
            {
                CancelLoginGoneHide();
                _showAccountHud();
            }
            else
            {
                // 离开登录界面：锚点也一并作废，下次登录界面出现时等状态机重新给出位置。
                // 隐藏先等一小段：识别偶尔抖一帧 false，随后马上又 true，立刻隐藏就会闪一下
                ClearAnchor();
                ScheduleLoginGoneHide();
            }

            _updateHud();
        }

        /// <summary>用户点了登录按钮：不用再等状态机隐藏确认，立刻收账号 HUD</summary>
        public void OnLoginButtonClicked()
        {
            CancelLoginGoneHide();
            _hideAccountHud("点击登录按钮");
        }

        public void UpdateInputBounds(Rectangle bounds) => _loginInputRect = bounds;

        /// <summary>
        /// 记下锚点相对客户区的偏移：之后拖动游戏窗口只用这个偏移，
        /// 不用等状态机重新模板匹配（它只在登录界面出现 / 变化时才给新坐标）。
        /// </summary>
        public bool TryCaptureAnchorOffset(Rectangle bounds, Rectangle client)
        {
            if (client.Width <= 0 || client.Height <= 0)
            {
                _hasInputOffset = false;
                return false;
            }

            _loginInputOffset = new Point(bounds.X - client.X, bounds.Y - client.Y);
            _hasInputOffset = true;
            return true;
        }

        /// <summary>停止后旧锚点和登录态都作废：重新启动时等状态机重新识别、重新给位置</summary>
        public void Reset()
        {
            CancelLoginGoneHide();
            _isLogin = false;
            ClearAnchor();
        }

        private void ClearAnchor()
        {
            _loginInputRect = Rectangle.Empty;
            _hasInputOffset = false;
        }

        private void ScheduleLoginGoneHide()
        {
            if (_loginGoneTimer == null)
            {
                _loginGoneTimer = new DispatcherTimer(DispatcherPriority.Normal)
                {
                    Interval = TimeSpan.FromMilliseconds(LoginGoneGraceMs)
                };
                _loginGoneTimer.Tick += (s, e) =>
                {
                    _loginGoneTimer!.Stop();
                    if (!_isLogin) _hideAccountHud("登录界面消失");
                };
            }

            _loginGoneTimer.Stop();
            _loginGoneTimer.Start();
        }

        public void CancelLoginGoneHide() => _loginGoneTimer?.Stop();

        public void Dispose()
        {
            _loginGoneTimer?.Stop();
            _loginGoneTimer = null;
        }
    }
}
