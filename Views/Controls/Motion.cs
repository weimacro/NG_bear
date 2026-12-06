using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NG_bear.Views.Controls
{
    /// <summary>
    /// 主窗口动效工具箱：窗口出现、页面切换、折叠展开、卡片悬停、按钮反馈、开关滑动。
    /// 只负责装饰动画，不参与任何业务状态判断；动画被重复触发时从当前视觉状态继续。
    /// </summary>
    public static class Motion
    {
        private const double WindowInMs = 220;
        private const double PageInMs = 180;
        private const double ExpandMs = 220;
        private const double ButtonHoverMs = 110;

        // 已挂过反馈的元素，避免页面重复展示时叠加事件
        private static readonly HashSet<FrameworkElement> ButtonFeedbackAttached = new();

        // 折叠面板每次点击递增，用于忽略被中断动画的完成回调
        private static readonly Dictionary<FrameworkElement, int> ExpandTokens = new();

        // ===== 窗口出现 =====

        /// <summary>窗口 Loaded 之前调用：先把内容压到透明并下移，避免首帧闪出。</summary>
        public static void PrepareWindowIn(FrameworkElement root)
        {
            if (root == null) return;
            root.Opacity = 0;

            if (root.RenderTransform is TranslateTransform translate)
                translate.Y = 8;
        }

        /// <summary>窗口 Loaded 后调用：内容淡入并轻微上移。</summary>
        public static void WindowIn(FrameworkElement root)
        {
            if (root == null) return;

            root.Opacity = 1;
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(WindowInMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            root.BeginAnimation(UIElement.OpacityProperty, fade);

            if (root.RenderTransform is TranslateTransform translate)
            {
                translate.Y = 0;
                var slide = new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(WindowInMs + 40))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                };
                translate.BeginAnimation(TranslateTransform.YProperty, slide);
            }
        }

        // ===== 页面切换 =====

        /// <summary>页面进入：淡入 + 轻微上移。页面根元素需要已设置 TranslateTransform。</summary>
        public static void PageIn(FrameworkElement page, double offsetY = 8)
        {
            if (page == null) return;

            if (page.RenderTransform == null || page.RenderTransform.Value.IsIdentity)
                page.RenderTransform = new TranslateTransform();

            page.BeginAnimation(UIElement.OpacityProperty, null);
            page.Opacity = 1;
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(PageInMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            page.BeginAnimation(UIElement.OpacityProperty, fade);

            if (page.RenderTransform is TranslateTransform translate)
            {
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.Y = 0;
                var slide = new DoubleAnimation(offsetY, 0, TimeSpan.FromMilliseconds(PageInMs))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                };
                translate.BeginAnimation(TranslateTransform.YProperty, slide);
            }
        }

        // ===== 折叠面板 =====

        /// <summary>
        /// 展开 / 收起面板：高度动画 + 透明度过渡，动画结束后恢复自动高度。
        /// 重复点击时先读取当前实际高度，再朝相反方向继续，不跳回起点。
        /// </summary>
        public static void SetExpanded(FrameworkElement panel, bool expand, double durationMs = ExpandMs)
        {
            if (panel == null) return;

            int token = ExpandTokens.TryGetValue(panel, out int previous) ? previous + 1 : 1;
            ExpandTokens[panel] = token;

            panel.BeginAnimation(FrameworkElement.HeightProperty, null);
            panel.BeginAnimation(UIElement.OpacityProperty, null);

            bool wasVisible = panel.Visibility == Visibility.Visible;
            double current = wasVisible ? panel.ActualHeight : 0;

            // 先量一次自然高度：临时恢复自动高度，本轮 Dispatcher 内立即还原，不会渲染中间态
            panel.Visibility = Visibility.Visible;
            panel.Height = double.NaN;
            panel.Opacity = 1;
            panel.UpdateLayout();
            double natural = panel.ActualHeight;

            panel.ClipToBounds = true;

            if (!expand)
            {
                if (!wasVisible && current <= 0)
                {
                    panel.Visibility = Visibility.Collapsed;
                    return;
                }

                double from = current > 0 ? current : natural;
                panel.Height = from;

                var collapse = new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(durationMs))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
                };
                collapse.Completed += (_, _) =>
                {
                    if (ExpandTokens[panel] != token) return;

                    panel.Visibility = Visibility.Collapsed;
                    panel.BeginAnimation(FrameworkElement.HeightProperty, null);
                    panel.Height = double.NaN;
                    panel.BeginAnimation(UIElement.OpacityProperty, null);
                    panel.Opacity = 1;
                    panel.ClipToBounds = false;
                };
                panel.BeginAnimation(FrameworkElement.HeightProperty, collapse);

                var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(durationMs))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
                };
                panel.BeginAnimation(UIElement.OpacityProperty, fadeOut);
                return;
            }

            double start = wasVisible ? current : 0;
            panel.Height = start;
            panel.Opacity = start <= 0 ? 0 : 1;

            var grow = new DoubleAnimation(start, natural, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            grow.Completed += (_, _) =>
            {
                if (ExpandTokens[panel] != token) return;

                panel.BeginAnimation(FrameworkElement.HeightProperty, null);
                panel.Height = double.NaN;
                panel.BeginAnimation(UIElement.OpacityProperty, null);
                panel.Opacity = 1;
                panel.ClipToBounds = false;
            };
            panel.BeginAnimation(FrameworkElement.HeightProperty, grow);

            var fadeIn = new DoubleAnimation(panel.Opacity, 1, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            panel.BeginAnimation(UIElement.OpacityProperty, fadeIn);
        }

        /// <summary>折叠箭头旋转：展开 180°，收起 0°。</summary>
        public static void Rotate(RotateTransform? transform, bool expanded, double durationMs = ExpandMs)
        {
            if (transform == null) return;

            double to = expanded ? 180 : 0;
            double from = transform.Angle;

            transform.BeginAnimation(RotateTransform.AngleProperty, null);
            transform.Angle = to;

            var rotate = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            transform.BeginAnimation(RotateTransform.AngleProperty, rotate);
        }

        // ===== 对话框 =====

        /// <summary>对话框进入：淡入 + 轻微回弹放大。</summary>
        public static void DialogIn(FrameworkElement root, ScaleTransform? scale)
        {
            if (root == null) return;

            root.Opacity = 1;
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(PageInMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            root.BeginAnimation(UIElement.OpacityProperty, fade);

            if (scale == null) return;

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = 1;
            scale.ScaleY = 1;

            var growX = new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(WindowInMs))
            {
                EasingFunction = new BackEase { Amplitude = 0.12, EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            var growY = new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(WindowInMs))
            {
                EasingFunction = new BackEase { Amplitude = 0.12, EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, growX);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, growY);
        }

        // ===== 可见性过渡 =====

        /// <summary>元素由隐藏变为可见时淡入并轻微上移，用于 DataTrigger 控制的分组内容。</summary>
        public static readonly DependencyProperty VisibilityFadeProperty = DependencyProperty.RegisterAttached(
            "VisibilityFade", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnVisibilityFadeChanged));

        public static void SetVisibilityFade(DependencyObject element, bool value)
            => element.SetValue(VisibilityFadeProperty, value);

        public static bool GetVisibilityFade(DependencyObject element)
            => (bool)element.GetValue(VisibilityFadeProperty);

        private static void OnVisibilityFadeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement element || e.NewValue is not true) return;

            element.IsVisibleChanged += (_, _) =>
            {
                if (!element.IsVisible) return;

                if (element.RenderTransform == null || element.RenderTransform.Value.IsIdentity)
                    element.RenderTransform = new TranslateTransform();

                element.Opacity = 1;
                var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(PageInMs))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                };
                element.BeginAnimation(UIElement.OpacityProperty, fade);

                if (element.RenderTransform is TranslateTransform translate)
                {
                    translate.Y = 0;
                    var slide = new DoubleAnimation(4, 0, TimeSpan.FromMilliseconds(PageInMs))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    };
                    translate.BeginAnimation(TranslateTransform.YProperty, slide);
                }
            };
        }

        // ===== 开关 =====

        /// <summary>是否给按钮挂悬停 / 按下缩放；分组标题等整行按钮可关闭。</summary>
        public static readonly DependencyProperty ButtonFeedbackProperty = DependencyProperty.RegisterAttached(
            "ButtonFeedback", typeof(bool), typeof(Motion), new PropertyMetadata(true));

        public static void SetButtonFeedback(DependencyObject element, bool value)
            => element.SetValue(ButtonFeedbackProperty, value);

        public static bool GetButtonFeedback(DependencyObject element)
            => (bool)element.GetValue(ButtonFeedbackProperty);

        /// <summary>为子树里的按钮挂上悬停 / 按下缩放反馈（幂等）。</summary>
        public static void AttachButtonFeedback(DependencyObject root)
        {
            if (root == null) return;

            if (root is FrameworkElement element && IsFeedbackButton(element) && GetButtonFeedback(element))
                AttachButton(element);

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
                AttachButtonFeedback(VisualTreeHelper.GetChild(root, i));
        }

        private static bool IsFeedbackButton(FrameworkElement element)
            => element is ButtonBase
                and not ToggleButton
                and not RepeatButton
                and not CheckBox
                and not RadioButton;

        private static void AttachButton(FrameworkElement element)
        {
            if (!ButtonFeedbackAttached.Add(element)) return;

            if (element.RenderTransform == null || element.RenderTransform.Value.IsIdentity)
            {
                element.RenderTransform = new ScaleTransform(1, 1);
                element.RenderTransformOrigin = new Point(0.5, 0.5);
            }

            element.MouseEnter += (_, _) => AnimateScale(element, 1.02, ButtonHoverMs);
            element.MouseLeave += (_, _) => AnimateScale(element, 1, ButtonHoverMs);
            element.PreviewMouseLeftButtonDown += (_, _) => AnimateScale(element, 0.97, 80);
            element.PreviewMouseLeftButtonUp += (_, _) =>
                AnimateScale(element, element.IsMouseOver ? 1.02 : 1, ButtonHoverMs);
        }

        private static void AnimateScale(FrameworkElement element, double to, double durationMs)
        {
            if (element.RenderTransform is not ScaleTransform scale) return;

            double from = scale.ScaleX;

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = to;
            scale.ScaleY = to;

            var growX = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            var growY = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, growX);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, growY);
        }

        // ===== 开关 =====

        /// <summary>AppSwitchCheckBox 的滑块与轨道动画；由样式统一开启。</summary>
        public static readonly DependencyProperty SwitchFeedbackProperty = DependencyProperty.RegisterAttached(
            "SwitchFeedback", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnSwitchFeedbackChanged));

        public static void SetSwitchFeedback(DependencyObject element, bool value)
            => element.SetValue(SwitchFeedbackProperty, value);

        public static bool GetSwitchFeedback(DependencyObject element)
            => (bool)element.GetValue(SwitchFeedbackProperty);

        private static void OnSwitchFeedbackChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ToggleButton toggle || e.NewValue is not true) return;

            toggle.Loaded += (_, _) => PrepareSwitch(toggle, animate: false);
            toggle.Checked += (_, _) => PrepareSwitch(toggle, animate: true);
            toggle.Unchecked += (_, _) => PrepareSwitch(toggle, animate: true);
        }

        private static void PrepareSwitch(ToggleButton toggle, bool animate)
        {
            toggle.ApplyTemplate();

            var track = toggle.Template?.FindName("Track", toggle) as Border;
            var knob = toggle.Template?.FindName("Knob", toggle) as Border;
            if (track == null || knob == null) return;

            if (knob.RenderTransform is not TranslateTransform shift)
            {
                shift = new TranslateTransform();
                knob.RenderTransform = shift;
            }

            double knobTarget = toggle.IsChecked == true ? 20 : 0;
            Color trackTarget = BrushColor(toggle, toggle.IsChecked == true ? "AppAccentBrush" : "AppControlBackgroundBrush");
            Color knobTargetColor = BrushColor(toggle, toggle.IsChecked == true ? "AppSwitchKnobOnColor" : "AppTextSecondaryBrush");

            if (!animate)
            {
                shift.BeginAnimation(TranslateTransform.XProperty, null);
                shift.X = knobTarget;
                track.Background = new SolidColorBrush(trackTarget);
                knob.Background = new SolidColorBrush(knobTargetColor);
                return;
            }

            double shiftFrom = shift.X;
            shift.BeginAnimation(TranslateTransform.XProperty, null);
            shift.X = knobTarget;
            var move = new DoubleAnimation(shiftFrom, knobTarget, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            shift.BeginAnimation(TranslateTransform.XProperty, move);

            AnimateBrush(track, trackTarget);
            AnimateBrush(knob, knobTargetColor);
        }

        private static void AnimateBrush(Border border, Color target)
        {
            // 模板里的共享画刷是冻结的，先换成本地实例再动画；首次切换同样有过渡
            if (border.Background is not SolidColorBrush brush || brush.IsFrozen)
            {
                Color baseColor = border.Background is SolidColorBrush shared
                    ? shared.Color
                    : target;
                brush = new SolidColorBrush(baseColor);
                border.Background = brush;

                if (baseColor == target) return;
            }

            Color from = brush.Color;
            brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
            brush.Color = target;

            var fade = new ColorAnimation(from, target, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            brush.BeginAnimation(SolidColorBrush.ColorProperty, fade);
        }

        private static Color BrushColor(FrameworkElement owner, string key)
        {
            if (owner.TryFindResource(key) is SolidColorBrush brush)
                return brush.Color;

            return key switch
            {
                "AppAccentBrush" => Color.FromRgb(0x4C, 0xC2, 0xFF),
                "AppControlBackgroundBrush" => Color.FromRgb(0x2E, 0x2E, 0x2E),
                "AppSwitchKnobOnColor" => Color.FromRgb(0x1A, 0x1A, 0x1A),
                _ => Color.FromRgb(0xB8, 0xB8, 0xB8)
            };
        }
    }
}
