using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Wpf.Ui.Controls;

namespace NG_bear.Views.Controls
{
    /// <summary>
    /// 左侧导航选中指示条：单独的覆盖层，跟随选中项移动。
    /// 同层切换：先纵向拉伸覆盖起终点，再移动并恢复短条；
    /// 跨层切换（菜单 / 底部设置）：不拉长条，用轻微回弹直接移动。
    /// 原生 NavigationViewItem 自带的 ActiveRectangle 会被隐藏。
    /// </summary>
    public sealed class NavSelectionIndicator
    {
        private const double BarWidth = 3;
        private const double BarHeight = 16;
        private const double DurationMs = 280;
        private const double SameLevelKeyTime = 0.52;

        private readonly Canvas _host;
        private readonly Border _bar;
        private readonly ScaleTransform _scale;
        private readonly FrameworkElement _footerItem;
        private readonly FrameworkElement[] _items;

        private FrameworkElement? _current;
        private bool _initialized;

        public NavSelectionIndicator(
            Canvas host,
            Border bar,
            ScaleTransform scale,
            FrameworkElement footerItem,
            params FrameworkElement[] items)
        {
            _host = host;
            _bar = bar;
            _scale = scale;
            _footerItem = footerItem;
            _items = items;
        }

        /// <summary>窗口 Loaded 后调用：隐藏原生指示条，并把指示条放到当前选中项。</summary>
        public void Initialize()
        {
            foreach (FrameworkElement item in _items)
                HideNativeIndicator(item);

            _initialized = true;
            Select(_current ?? (_items.Length > 0 ? _items[0] : null), animate: false);
        }

        /// <summary>切换到指定导航项；item 为 null 时隐藏指示条。</summary>
        public void Select(FrameworkElement? item, bool animate)
        {
            if (!_initialized)
            {
                _current = item;
                return;
            }

            if (item == null || !TryGetGeometry(item, out Point origin, out double height))
            {
                _bar.Visibility = Visibility.Collapsed;
                _current = null;
                return;
            }

            HideNativeIndicator(item);
            _bar.Visibility = Visibility.Visible;
            _bar.Width = BarWidth;
            _bar.Height = BarHeight;
            Canvas.SetLeft(_bar, origin.X);

            double targetTop = origin.Y + height / 2 - BarHeight / 2;

            if (!animate || _current == null || ReferenceEquals(_current, item))
            {
                Place(targetTop);
                _current = item;
                return;
            }

            double currentTop = (double)_bar.GetValue(Canvas.TopProperty);
            double currentScale = _scale.ScaleY;
            bool sameLevel = IsFooter(_current) == IsFooter(item);

            if (sameLevel)
                AnimateSameLevel(currentTop, currentScale, targetTop);
            else
                AnimateCrossLevel(currentTop, targetTop);

            _current = item;
        }

        /// <summary>窗口尺寸或导航栏展开状态变化后，无动画地重新对齐当前项。</summary>
        public void Reposition()
        {
            if (!_initialized || _current == null) return;

            if (!TryGetGeometry(_current, out Point origin, out double height))
            {
                _bar.Visibility = Visibility.Collapsed;
                return;
            }

            _bar.Visibility = Visibility.Visible;
            Canvas.SetLeft(_bar, origin.X);
            Place(origin.Y + height / 2 - BarHeight / 2);
        }

        private void AnimateSameLevel(double currentTop, double currentScale, double targetTop)
        {
            double startCenter = currentTop + BarHeight / 2;
            double endCenter = targetTop + BarHeight / 2;
            double distance = Math.Abs(endCenter - startCenter);
            if (distance < 1)
            {
                Place(targetTop);
                return;
            }

            double middleTop = (startCenter + endCenter) / 2 - BarHeight / 2;
            double stretch = (distance + BarHeight) / BarHeight;

            var topAnimation = new DoubleAnimationUsingKeyFrames
            {
                Duration = TimeSpan.FromMilliseconds(DurationMs),
                FillBehavior = FillBehavior.Stop
            };
            topAnimation.KeyFrames.Add(new EasingDoubleKeyFrame(currentTop, KeyTime.FromPercent(0)));
            topAnimation.KeyFrames.Add(new EasingDoubleKeyFrame(
                middleTop,
                KeyTime.FromPercent(SameLevelKeyTime),
                new QuadraticEase { EasingMode = EasingMode.EaseInOut }));
            topAnimation.KeyFrames.Add(new EasingDoubleKeyFrame(
                targetTop,
                KeyTime.FromPercent(1),
                new QuadraticEase { EasingMode = EasingMode.EaseInOut }));

            var scaleAnimation = new DoubleAnimationUsingKeyFrames
            {
                Duration = TimeSpan.FromMilliseconds(DurationMs),
                FillBehavior = FillBehavior.Stop
            };
            scaleAnimation.KeyFrames.Add(new EasingDoubleKeyFrame(currentScale, KeyTime.FromPercent(0)));
            scaleAnimation.KeyFrames.Add(new EasingDoubleKeyFrame(
                stretch,
                KeyTime.FromPercent(SameLevelKeyTime),
                new QuadraticEase { EasingMode = EasingMode.EaseInOut }));
            scaleAnimation.KeyFrames.Add(new EasingDoubleKeyFrame(
                1,
                KeyTime.FromPercent(1),
                new QuadraticEase { EasingMode = EasingMode.EaseInOut }));

            PlayAnimations(topAnimation, scaleAnimation, targetTop);
        }

        private void AnimateCrossLevel(double currentTop, double targetTop)
        {
            var topAnimation = new DoubleAnimation(currentTop, targetTop, TimeSpan.FromMilliseconds(DurationMs))
            {
                EasingFunction = new BackEase { Amplitude = 0.12, EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };

            var scaleAnimation = new DoubleAnimationUsingKeyFrames
            {
                Duration = TimeSpan.FromMilliseconds(DurationMs),
                FillBehavior = FillBehavior.Stop
            };
            scaleAnimation.KeyFrames.Add(new EasingDoubleKeyFrame(_scale.ScaleY, KeyTime.FromPercent(0)));
            scaleAnimation.KeyFrames.Add(new EasingDoubleKeyFrame(
                0.78,
                KeyTime.FromPercent(0.32),
                new QuadraticEase { EasingMode = EasingMode.EaseInOut }));
            scaleAnimation.KeyFrames.Add(new EasingDoubleKeyFrame(
                1.08,
                KeyTime.FromPercent(0.72),
                new QuadraticEase { EasingMode = EasingMode.EaseInOut }));
            scaleAnimation.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1)));

            PlayAnimations(topAnimation, scaleAnimation, targetTop);
        }

        private void PlayAnimations(AnimationTimeline topAnimation, AnimationTimeline scaleAnimation, double targetTop)
        {
            _bar.BeginAnimation(Canvas.TopProperty, null);
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

            Canvas.SetTop(_bar, targetTop);
            _scale.ScaleY = 1;

            _bar.BeginAnimation(Canvas.TopProperty, topAnimation);
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnimation);
        }

        private void Place(double top)
        {
            _bar.BeginAnimation(Canvas.TopProperty, null);
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _scale.ScaleY = 1;
            Canvas.SetTop(_bar, top);
        }

        private bool TryGetGeometry(FrameworkElement item, out Point origin, out double height)
        {
            origin = default;
            height = 0;

            if (!item.IsVisible || item.ActualHeight <= 0) return false;

            // 指示条 Canvas 与 NavigationView 是兄弟节点，必须先转换到共同父级，再减去 Canvas 自身偏移
            if (_host.Parent is not Visual commonAncestor) return false;

            try
            {
                Point itemOrigin = item.TransformToAncestor(commonAncestor).Transform(new Point(0, 0));
                Point hostOrigin = _host.TransformToAncestor(commonAncestor).Transform(new Point(0, 0));

                origin = new Point(itemOrigin.X - hostOrigin.X, itemOrigin.Y - hostOrigin.Y);
                height = item.ActualHeight;
                return true;
            }
            catch (InvalidOperationException)
            {
                // 元素不在可视树（例如插件项被隐藏）时直接忽略
                return false;
            }
        }

        private bool IsFooter(FrameworkElement item) => ReferenceEquals(item, _footerItem);

        /// <summary>隐藏 WPF-UI 自带的短指示条，动画完全由覆盖层负责。</summary>
        private static void HideNativeIndicator(FrameworkElement item)
        {
            if (item is not NavigationViewItem navItem) return;

            navItem.ApplyTemplate();
            if (navItem.Template?.FindName("ActiveRectangle", navItem) is System.Windows.Shapes.Rectangle rectangle)
            {
                rectangle.Width = 0;
                rectangle.Opacity = 0;
            }
        }
    }
}
