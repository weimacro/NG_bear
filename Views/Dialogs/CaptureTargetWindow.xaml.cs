using NG_bear.core.Window;
using System.Collections.Generic;
using System.Windows.Controls;

using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace NG_bear.Views.Dialogs
{
    /// <summary>测试图像捕获：从可见顶层窗口里选择一个作为截图目标。</summary>
    public partial class CaptureTargetWindow : FluentWindow
    {
        public CaptureTargetWindow(IReadOnlyList<CaptureWindowEntry> windows)
        {
            InitializeComponent();

            WindowList.ItemsSource = windows;
            if (windows.Count > 0)
                WindowList.SelectedIndex = 0;
        }

        public CaptureWindowEntry? SelectedWindow => WindowList.SelectedItem as CaptureWindowEntry;

        private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
            => CaptureButton.IsEnabled = SelectedWindow != null;

        private void OnListDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (SelectedWindow == null) return;
            DialogResult = true;
        }

        private void OnConfirmClick(object sender, System.Windows.RoutedEventArgs e)
        {
            if (SelectedWindow == null) return;
            DialogResult = true;
        }

        private void OnCancelClick(object sender, System.Windows.RoutedEventArgs e)
            => DialogResult = false;
    }
}
