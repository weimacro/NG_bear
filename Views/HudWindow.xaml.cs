using NG_bear.ViewModels;
using NG_bear.core.Window;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace NG_bear.Views
{
    public partial class HudWindow : Window
    {
        private readonly HudViewModel _viewModel;
        private readonly IWindowManager _windowManager;

        // ===== 列表拖拽排序状态 =====
        private Point? _dragStartPoint;
        private AccountViewModel? _draggedItem;
        private ListBoxItem? _draggedContainer;
        private bool _isDragging;
        private Popup? _dragPopup;

        // ===== 确认框状态 =====
        private TaskCompletionSource<ConfirmChoice>? _confirmTcs;

        private static readonly Brush DangerBrush =
            new SolidColorBrush(Color.FromRgb(0xE8, 0x11, 0x23));

        public HudWindow(HudViewModel viewModel, IWindowManager windowManager)
        {
            InitializeComponent();
            _viewModel = viewModel;
            _windowManager = windowManager;
            DataContext = viewModel;

            // 确认框交给 HUD 内部的遮罩层，不用系统 MessageBox（系统弹框会抢走前台焦点）
            _viewModel.ConfirmRequested += ShowConfirmAsync;

            // 窗口被隐藏或关闭时，若还有确认框在等结果，立刻按「取消」返回；
            // 否则等待中的命令会永远 await 下去（AsyncRelayCommand 一直处于执行中）
            IsVisibleChanged += (s, e) =>
            {
                if (!IsVisible) FinishConfirm(ConfirmChoice.Cancel);
            };

            // 关闭时必须退订：HudManager 之后会新建 HudWindow，
            // 旧的（已关闭）窗口若还挂着订阅，弹出的遮罩层永远点不到，await 就卡死了
            Closed += (s, e) =>
            {
                _viewModel.ConfirmRequested -= ShowConfirmAsync;
                FinishConfirm(ConfirmChoice.Cancel);
            };

            // 用户输入密码 → 同步到 ViewModel
            PasswordInput.PasswordChanged += (s, e) =>
            {
                _viewModel.EditPassword = PasswordInput.Password;
            };

            // ViewModel 要求清空密码 → 清空 PasswordBox
            _viewModel.PasswordShouldClear += () =>
            {
                PasswordInput.Password = "";
                _viewModel.EditPassword = "";
            };

            // 尺寸变化时通知：HUD 的位置和尺寸统一走 Win32（物理像素），
            // 这里把 HWND 尺寸也钉到同一套坐标上，避免 WPF 的 DIP 与物理像素对不上
            _viewModel.SizeRequested += (w, h) =>
            {
                var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (handle != IntPtr.Zero)
                    _windowManager.ResizeWindow(handle, (int)w, (int)h);
            };

            // WPF 窗口要加载完才有 HWND，这里等 Loaded 之后再把句柄交给 ViewModel
            Loaded += (s, e) =>
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                _viewModel.AttachHudHandle(hwnd);
            };
        }

        private async void OnAccountListPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            // 双击不管，交给 MouseDoubleClick
            if (e.ClickCount != 1) return;

            var container = FindAncestor<ListBoxItem>((DependencyObject)e.OriginalSource);
            if (container == null) return;

            var clicked = (AccountViewModel)container.DataContext;

            // 拖拽起点要在 await 之前取好，之后 MouseEventArgs 不再可靠
            var pos = e.GetPosition(AccountList);

            if (clicked != _viewModel.SelectedAccount)
            {
                // 确认框是异步的：这里先同步接管选中，阻止 ListBox 的默认选中行为，
                // 等结果出来后再由代码决定选中谁
                e.Handled = true;
                if (!await _viewModel.TrySelectAccountAsync(clicked)) return;
                AccountList.SelectedItem = clicked;
            }

            // 记录拖拽起点（只在编辑模式下启用拖拽排序）
            if (_viewModel.IsEditMode)
            {
                _dragStartPoint = pos;
                _draggedItem = clicked;
                _draggedContainer = container;
            }
        }

        private void OnAccountListPreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            if (!_viewModel.IsEditMode) return;
            if (_dragStartPoint == null || _draggedItem == null || _draggedContainer == null) return;

            var pos = e.GetPosition(AccountList);

            // 还没进入拖拽状态：超过 5 像素阈值才真正开始拖
            if (!_isDragging)
            {
                if (Math.Abs(pos.Y - _dragStartPoint.Value.Y) < 5) return;

                _isDragging = true;

                // 先把被拖拽项渲染成一次性快照（此刻它还是可见的），再把它隐藏。
                // 不能用 VisualBrush 这类实时刷子：源一旦 Opacity=0，刷子内容也跟着变透明，
                // 幻影就只剩一个空框（看起来就是全黑）。
                var ghost = Snapshot(_draggedContainer);
                _draggedContainer.Opacity = 0;

                // 半透明副本跟随鼠标：深色底 + 描边，避免捕获不到内容时显示成大黑块
                _dragPopup = new Popup
                {
                    Child = new Border
                    {
                        Width = _draggedContainer.ActualWidth,
                        Height = _draggedContainer.ActualHeight,
                        Background = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A)),
                        BorderBrush = new SolidColorBrush(Color.FromRgb(0x3C, 0x3C, 0x3C)),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(4),
                        IsHitTestVisible = false,
                        Child = new Rectangle
                        {
                            Width = _draggedContainer.ActualWidth,
                            Height = _draggedContainer.ActualHeight,
                            Fill = new ImageBrush(ghost) { Opacity = 0.8 }
                        }
                    },
                    IsOpen = true,
                    AllowsTransparency = true,
                    Placement = PlacementMode.Absolute,
                    StaysOpen = true
                };

                AccountList.CaptureMouse();
            }

            // Popup 位置跟手
            if (_dragPopup != null)
            {
                var posInWindow = AccountList.TranslatePoint(pos, this);
                var screenPos = PointToScreen(posInWindow);
                _dragPopup.HorizontalOffset = screenPos.X - 20;
                _dragPopup.VerticalOffset = screenPos.Y - 15;
            }

            // 计算目标索引，实时调整集合顺序（其他项让位）
            int targetIndex = GetTargetIndex(pos.Y);
            int currentIndex = _viewModel.Accounts.IndexOf(_draggedItem);
            if (targetIndex != -1 && targetIndex != currentIndex)
            {
                _viewModel.MoveAccount(currentIndex, targetIndex);

                // Move 后 WPF 会重建 ListBoxItem，重新把被拖拽项隐藏
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    var c = (ListBoxItem)AccountList.ItemContainerGenerator.ContainerFromItem(_draggedItem);
                    if (c != null) c.Opacity = 0;
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }

        private void OnAccountListPreviewMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isDragging)
            {
                _dragStartPoint = null;
                _draggedItem = null;
                _draggedContainer = null;
                return;
            }
            EndDrag();
        }

        private void EndDrag()
        {
            _isDragging = false;

            // 恢复被拖拽项的不透明度。
            // Move 过程中容器可能被重建，_draggedContainer 可能已失效，
            // 所以按当前数据项再取一次容器，确保不会残留一个 Opacity=0 的项。
            if (_draggedContainer != null) _draggedContainer.Opacity = 1;
            if (_draggedItem != null)
            {
                var current = (ListBoxItem?)AccountList.ItemContainerGenerator.ContainerFromItem(_draggedItem);
                if (current != null) current.Opacity = 1;
            }

            // 关闭 Popup
            if (_dragPopup != null)
            {
                _dragPopup.IsOpen = false;
                _dragPopup = null;
            }

            if (AccountList.IsMouseCaptured) AccountList.ReleaseMouseCapture();

            // 保存新的 Order
            _viewModel.SaveOrder();

            _dragStartPoint = null;
            _draggedItem = null;
            _draggedContainer = null;
        }

        private int GetTargetIndex(double mouseY)
        {
            // 鼠标在列表外 → 返回 -1，不调整顺序
            if (mouseY < 0 || mouseY > AccountList.ActualHeight)
                return -1;

            for (int i = 0; i < _viewModel.Accounts.Count; i++)
            {
                var container = (ListBoxItem)AccountList.ItemContainerGenerator.ContainerFromIndex(i);
                if (container == null) continue;

                var top = container.TranslatePoint(new Point(0, 0), AccountList).Y;
                if (mouseY < top + container.ActualHeight / 2)
                    return i;
            }
            return _viewModel.Accounts.Count - 1;
        }

        // 双击列表项触发切换账号
        private void OnAccountListDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // 编辑模式下不响应双击切换，避免误触
            if (_viewModel.IsEditMode) return;

            if (e.OriginalSource is FrameworkElement fe && fe.DataContext is AccountViewModel vm)
            {
                if (vm.SwitchCommand.CanExecute(null))
                    vm.SwitchCommand.Execute(null);
            }
        }

        // ===== 确认框 =====

        /// <summary>
        /// 显示 HUD 内部的确认遮罩层，等用户点按钮后返回结果。
        /// 全程不创建新窗口，所以不会改变前台窗口、不会让状态机隐藏 HUD。
        /// </summary>
        private Task<ConfirmChoice> ShowConfirmAsync(string message, ConfirmButtons buttons, bool danger)
        {
            // 上一个确认框还挂着（理论上不该发生）：按取消返回，避免覆盖 TCS 让等待者永久挂起
            if (_confirmTcs != null) return Task.FromResult(ConfirmChoice.Cancel);

            _confirmTcs = new TaskCompletionSource<ConfirmChoice>();

            ConfirmMessage.Text = message;

            bool threeWay = buttons == ConfirmButtons.YesNoCancel;
            ConfirmYesButton.Content = threeWay ? "保存" : "确定";
            ConfirmNoButton.Visibility = threeWay ? Visibility.Visible : Visibility.Collapsed;
            ConfirmCancelButton.Visibility = buttons == ConfirmButtons.Ok
                ? Visibility.Collapsed
                : Visibility.Visible;

            if (danger)
            {
                ConfirmYesButton.Background = DangerBrush;
                ConfirmYesButton.Foreground = Brushes.White;
            }
            else
            {
                // 清掉本地值，恢复按钮默认外观
                ConfirmYesButton.ClearValue(Control.BackgroundProperty);
                ConfirmYesButton.ClearValue(Control.ForegroundProperty);
            }

            ConfirmOverlay.Visibility = Visibility.Visible;
            ConfirmYesButton.Focus();

            return _confirmTcs.Task;
        }

        private void OnConfirmYesClick(object sender, RoutedEventArgs e) => FinishConfirm(ConfirmChoice.Yes);
        private void OnConfirmNoClick(object sender, RoutedEventArgs e) => FinishConfirm(ConfirmChoice.No);
        private void OnConfirmCancelClick(object sender, RoutedEventArgs e) => FinishConfirm(ConfirmChoice.Cancel);

        private void FinishConfirm(ConfirmChoice choice)
        {
            if (_confirmTcs == null) return;

            ConfirmOverlay.Visibility = Visibility.Collapsed;

            var tcs = _confirmTcs;
            _confirmTcs = null;
            tcs.TrySetResult(choice);
        }

        /// <summary>
        /// 把元素当前画面渲染成一次性位图（快照），供拖拽幻影使用
        /// </summary>
        private static ImageSource Snapshot(FrameworkElement element)
        {
            var dpi = VisualTreeHelper.GetDpi(element);
            var bmp = new RenderTargetBitmap(
                (int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX),
                (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY),
                dpi.PixelsPerInchX,
                dpi.PixelsPerInchY,
                PixelFormats.Pbgra32);
            bmp.Render(element);
            bmp.Freeze();
            return bmp;
        }

        private static T? FindAncestor<T>(DependencyObject? obj) where T : DependencyObject
        {
            while (obj != null)
            {
                if (obj is T t) return t;
                obj = VisualTreeHelper.GetParent(obj);
            }
            return null;
        }
    }
}
