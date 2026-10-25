using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NG_bear.Views.Overlay
{
    /// <summary>HUD 相对游戏客户区的位置，决定显示 / 收起动画的方向</summary>
    public enum HudEdge
    {
        Top,
        Left,
        Right,
        Bottom,
        Center
    }

    /// <summary>
    /// HUD 元素的显示 / 收起动画（全流程 300ms 内完成）：
    ///   · 贴近某条边的面板：朝最近的那条边平移 + 淡出；显示时反向滑回原位
    ///   · 离四边都较远的面板：原地以面板中心缩放 + 淡入 / 淡出
    ///
    /// 统一窗口之后，每个 HUD 不再各占一个 Window，显隐改由 Visibility 控制：
    ///   · animationTarget —— 透明度 / 平移 / 缩放作用在它身上
    ///   · visibilityTarget —— Visibility 在这一层收尾（默认与 animationTarget 相同）
    /// 日志这种「动画作用在面板、显隐作用在整个浮层」的场景，传两个不同的元素即可。
    ///
    /// 窗口切换（Alt+Tab、切到别的窗口）时传 animated=false，直接隐藏，不播动画。
    /// 这个类只做 RenderTransform / Opacity 动画，不改变布局。
    /// </summary>
    public sealed class HudTransition
    {
        /// <summary>动画时长：需求要求 300ms 内完成，这里留 60ms 余量</summary>
        public const int DurationMs = 240;

        /// <summary>贴边面板朝边缘平移的距离（DIP）</summary>
        private const double SlideDistance = 28;

        /// <summary>中心缩放的起始比例</summary>
        private const double CenterScaleFrom = 0.92;

        /// <summary>判定「贴边」的阈值：距离边 ≤ 客户区尺寸的 12%</summary>
        private const double EdgeThresholdRatio = 0.12;

        private readonly FrameworkElement _animationTarget;
        private readonly FrameworkElement _visibilityTarget;
        private readonly ScaleTransform _scale = new(1, 1);
        private readonly TranslateTransform _translate = new(0, 0);

        private bool _hiding;

        public HudTransition(FrameworkElement animationTarget, FrameworkElement? visibilityTarget = null)
        {
            _animationTarget = animationTarget;
            _visibilityTarget = visibilityTarget ?? animationTarget;

            // 缩放围绕元素中心，平移用同一组变换，避免两套 RenderTransform 打架
            _animationTarget.RenderTransformOrigin = new Point(0.5, 0.5);
            _animationTarget.RenderTransform = new TransformGroup { Children = { _scale, _translate } };
        }

        /// <summary>是否正在播收起动画（元素此时还是可见的）</summary>
        public bool IsHiding => _hiding;

        /// <summary>是否已经可见（Visibility 层面）</summary>
        public bool IsVisible => _visibilityTarget.Visibility == Visibility.Visible;

        /// <summary>
        /// 按面板与游戏客户区的相对位置挑动画方向。
        /// 优先级：上 &gt; 左右（左右都贴边时取更近的一侧）&gt; 下 &gt; 中心。
        /// 参数都用物理像素，坐标系一致即可（这里是屏幕坐标）。
        /// </summary>
        public static HudEdge Resolve(System.Drawing.Rectangle panel, System.Drawing.Rectangle client)
        {
            double w = Math.Max(1, client.Width);
            double h = Math.Max(1, client.Height);

            double topGap = panel.Top - client.Top;
            double bottomGap = client.Bottom - panel.Bottom;
            double leftGap = panel.Left - client.Left;
            double rightGap = client.Right - panel.Right;

            bool nearTop = topGap <= h * EdgeThresholdRatio;
            bool nearBottom = bottomGap <= h * EdgeThresholdRatio;
            bool nearLeft = leftGap <= w * EdgeThresholdRatio;
            bool nearRight = rightGap <= w * EdgeThresholdRatio;

            if (nearTop) return HudEdge.Top;

            if (nearLeft || nearRight)
            {
                if (nearLeft && nearRight)
                    return leftGap <= rightGap ? HudEdge.Left : HudEdge.Right;
                return nearLeft ? HudEdge.Left : HudEdge.Right;
            }

            if (nearBottom) return HudEdge.Bottom;
            return HudEdge.Center;
        }

        /// <summary>
        /// 显示。元素已完整显示时什么都不做；
        /// 如果正在收起（比如游戏刚切走又切回来），从当前状态直接反向动画，不闪一下。
        /// </summary>
        public void Show(HudEdge edge)
        {
            bool visible = IsVisible;
            if (visible && !_hiding) return;

            // 取消正在跑的动画，但保留当前值（中途反向时不跳变）
            StopAnimations();

            if (!visible)
            {
                _visibilityTarget.Visibility = Visibility.Visible;
                ApplyStart(edge);
            }

            _hiding = false;
            AnimateVisible(edge);
        }

        /// <summary>
        /// 收起。animated=false 用于窗口切换（Alt+Tab / 切到别的窗口）：立即隐藏。
        /// animated=true 时才播「朝最近的边滑出 + 淡出」，结束后元素才真正 Collapsed。
        /// </summary>
        public void Hide(HudEdge edge, bool animated)
        {
            _hiding = false;
            StopAnimations();

            if (!IsVisible)
            {
                Reset();
                return;
            }

            if (!animated)
            {
                Reset();
                _visibilityTarget.Visibility = Visibility.Collapsed;
                return;
            }

            _hiding = true;
            AnimateHidden(edge, () =>
            {
                if (!_hiding) return;
                _hiding = false;
                Reset();
                _visibilityTarget.Visibility = Visibility.Collapsed;
            });
        }

        /// <summary>立即复位并隐藏（窗口初始化 / 关闭时用，不播动画）</summary>
        public void ResetToHidden()
        {
            _hiding = false;
            StopAnimations();
            Reset();
            _visibilityTarget.Visibility = Visibility.Collapsed;
        }

        /// <summary>关闭窗口前调用：中止动画并复位，避免回调落在已销毁的元素上</summary>
        public void Cancel()
        {
            _hiding = false;
            StopAnimations();
            Reset();
        }

        // ===== 内部实现 =====

        private void ApplyStart(HudEdge edge)
        {
            _animationTarget.Opacity = 0;

            if (edge == HudEdge.Center)
            {
                _scale.ScaleX = _scale.ScaleY = CenterScaleFrom;
                _translate.X = _translate.Y = 0;
                return;
            }

            _scale.ScaleX = _scale.ScaleY = 1;
            var (dx, dy) = OffsetFor(edge);
            _translate.X = dx;
            _translate.Y = dy;
        }

        private void AnimateVisible(HudEdge edge)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fade = new DoubleAnimation(1, Duration) { EasingFunction = ease };
            fade.Completed += (_, _) =>
            {
                // 反向 / 重启动画时不清理，避免把新动画一起停掉
                if (!IsVisible || _hiding) return;
                Reset();
            };
            _animationTarget.BeginAnimation(UIElement.OpacityProperty, fade);

            if (edge == HudEdge.Center)
            {
                _scale.BeginAnimation(ScaleTransform.ScaleXProperty, To(1, ease));
                _scale.BeginAnimation(ScaleTransform.ScaleYProperty, To(1, ease));
            }
            else
            {
                _translate.BeginAnimation(TranslateTransform.XProperty, To(0, ease));
                _translate.BeginAnimation(TranslateTransform.YProperty, To(0, ease));
            }
        }

        private void AnimateHidden(HudEdge edge, Action onCompleted)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };

            var fade = new DoubleAnimation(0, Duration) { EasingFunction = ease };
            fade.Completed += (_, _) => onCompleted();
            _animationTarget.BeginAnimation(UIElement.OpacityProperty, fade);

            if (edge == HudEdge.Center)
            {
                _scale.BeginAnimation(ScaleTransform.ScaleXProperty, To(CenterScaleFrom, ease));
                _scale.BeginAnimation(ScaleTransform.ScaleYProperty, To(CenterScaleFrom, ease));
            }
            else
            {
                var (dx, dy) = OffsetFor(edge);
                _translate.BeginAnimation(TranslateTransform.XProperty, To(dx, ease));
                _translate.BeginAnimation(TranslateTransform.YProperty, To(dy, ease));
            }
        }

        private static (double X, double Y) OffsetFor(HudEdge edge) => edge switch
        {
            HudEdge.Top => (0, -SlideDistance),
            HudEdge.Bottom => (0, SlideDistance),
            HudEdge.Left => (-SlideDistance, 0),
            HudEdge.Right => (SlideDistance, 0),
            _ => (0, 0)
        };

        private static DoubleAnimation To(double to, IEasingFunction ease)
            => new(to, Duration) { EasingFunction = ease };

        /// <summary>
        /// 停掉所有动画并保留当前值。
        /// BeginAnimation(null) 会把属性退回到基础值，中途反向时会看到一次跳变，
        /// 所以先把动画当前值读出来，再写回本地值。
        /// </summary>
        private void StopAnimations()
        {
            double opacity = _animationTarget.Opacity;
            double sx = _scale.ScaleX;
            double sy = _scale.ScaleY;
            double tx = _translate.X;
            double ty = _translate.Y;

            _animationTarget.BeginAnimation(UIElement.OpacityProperty, null);
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _translate.BeginAnimation(TranslateTransform.XProperty, null);
            _translate.BeginAnimation(TranslateTransform.YProperty, null);

            _animationTarget.Opacity = opacity;
            _scale.ScaleX = sx;
            _scale.ScaleY = sy;
            _translate.X = tx;
            _translate.Y = ty;
        }

        /// <summary>复位到「完全显示、无偏移、无缩放」</summary>
        private void Reset()
        {
            _animationTarget.BeginAnimation(UIElement.OpacityProperty, null);
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _translate.BeginAnimation(TranslateTransform.XProperty, null);
            _translate.BeginAnimation(TranslateTransform.YProperty, null);

            _animationTarget.Opacity = 1;
            _scale.ScaleX = _scale.ScaleY = 1;
            _translate.X = _translate.Y = 0;
        }

        private static TimeSpan Duration => TimeSpan.FromMilliseconds(DurationMs);
    }
}
