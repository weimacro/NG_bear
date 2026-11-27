using NG_bear.core.Hud;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace NG_bear.Views.Hud
{
    /// <summary>
    /// 顶部「功能运行提示」HUD：主 HUD Canvas 上的一个 UserControl，默认位置顶部居中。
    ///
    /// 它是被动信息层：
    ///   · IsHitTestVisible=False，不参与命中测试，整窗穿透时也不挡游戏点击；
    ///   · 宽度随文字自适应，固定内边距，超过 MaxWidth 自动换行；
    ///   · 显示时长由 NotificationService 决定（默认 3 秒，设置可调 1~30 秒）；
    ///   · 新提示直接覆盖旧提示并重新计时，不做队列（避免越积越多）。
    ///
    /// 后续新增的 HUD 都按同样方式挂在主 HUD Canvas 上：在这里 new 出来、Add 进 HudCanvas，
    /// 再给一个默认位置即可，显隐统一跟随主 HUD（Opacity=0 一起消失）。
    /// </summary>
    public partial class NotificationHudView : UserControl
    {
        // 显示位置：距主 HUD 顶部为画布高度的 14%，避免贴边并与游戏顶部 UI 留出距离
        private const double TopRatio = 0.14;

        private readonly NotificationService _service;
        private readonly DispatcherTimer _hideTimer;

        public NotificationHudView(NotificationService service)
        {
            InitializeComponent();
            _service = service;

            _hideTimer = new DispatcherTimer();
            _hideTimer.Tick += (_, _) =>
            {
                _hideTimer.Stop();
                Visibility = Visibility.Collapsed;
            };

            // 设置里改了时长：当前正在显示的提示也跟着用新时长（不重置倒计时，只改间隔）
            _service.DurationChanged += _ =>
            {
                if (_hideTimer.IsEnabled)
                    _hideTimer.Interval = TimeSpan.FromSeconds(_service.DurationSeconds);
            };

            // 父 Canvas 尺寸变化（游戏窗口缩放 / 分辨率变化）时重新居中
            Loaded += (_, _) =>
            {
                if (Parent is Canvas canvas)
                    canvas.SizeChanged += (_, _) => Center();
            };
        }

        /// <summary>显示一条提示；非 UI 线程调用会自动切回 UI 线程</summary>
        public void Show(string text)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<string>(Show), text);
                return;
            }

            Message.Text = text;
            Visibility = Visibility.Visible;

            // 文字变了尺寸可能变，先完成布局再读 ActualWidth 居中
            UpdateLayout();
            Center();

            _hideTimer.Stop();
            _hideTimer.Interval = TimeSpan.FromSeconds(_service.DurationSeconds);
            _hideTimer.Start();
        }

        /// <summary>在主 HUD 顶部居中（窗口尺寸变化 / 每次显示后由外部调用），纵向位于画布高度的 14% 处</summary>
        public void Center()
        {
            if (Parent is not Canvas canvas) return;

            double canvasWidth = canvas.ActualWidth;
            double selfWidth = ActualWidth;
            if (canvasWidth > 0 && selfWidth > 0)
                Canvas.SetLeft(this, Math.Max(0, (canvasWidth - selfWidth) / 2));

            double canvasHeight = canvas.ActualHeight;
            if (canvasHeight > 0)
                Canvas.SetTop(this, canvasHeight * TopRatio);
        }
    }
}
