using System.Windows;
using System.Windows.Input;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace NG_bear.Views.Dialogs
{
    /// <summary>文件夹命名弹窗：新建和重命名共用。</summary>
    public partial class WaypointFolderWindow : FluentWindow
    {
        public WaypointFolderWindow(string title, string initialName)
        {
            InitializeComponent();

            WindowTitleBar.Title = title;
            NameBox.Text = initialName;
            NameBox.SelectAll();
            NameBox.Focus();
        }

        public string FolderName => NameBox.Text?.Trim() ?? "";

        private void OnOkClick(object sender, RoutedEventArgs e)
        {
            // 名称不能为空，留空直接不关窗
            if (FolderName.Length == 0) return;

            DialogResult = true;
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private void OnNameKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) OnOkClick(sender, e);
        }
    }
}
