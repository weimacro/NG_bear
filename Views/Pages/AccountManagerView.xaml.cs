using NG_bear.ViewModels;
using NG_bear.Views.Dialogs;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace NG_bear.Views.Pages
{
    /// <summary>
    /// 账号管理页（表格模式）：双击行编辑、勾选批量删除、底部内联新增。
    /// 业务读写全部交给 AccountManagerViewModel / AccountStore。
    /// </summary>
    public partial class AccountManagerView : UserControl
    {
        private readonly AccountManagerViewModel _viewModel;

        public AccountManagerView(AccountManagerViewModel viewModel)
        {
            InitializeComponent();

            _viewModel = viewModel;
            DataContext = viewModel;
            _viewModel.DeleteConfirmationRequested = message =>
                MessageDialog.Show(
                    Window.GetWindow(this),
                    "确认删除",
                    message,
                    MessageDialogButtons.Confirm,
                    MessageDialogIcon.Warning,
                    "删除");
            _viewModel.MultiLaunchConfirmationRequested = count =>
                MessageDialog.Show(
                    Window.GetWindow(this),
                    "多开启动",
                    $"将为勾选的 {count} 个账号各启动一个游戏窗口，\n" +
                    "窗口出现后会依次切到前台并尝试自动填写账号。\n\n" +
                    "启动路径取自当前运行中的游戏客户端。继续？",
                    MessageDialogButtons.Confirm,
                    MessageDialogIcon.Info,
                    "继续");
        }

        private async void OnMultiLaunchClick(object sender, RoutedEventArgs e)
            => await _viewModel.MultiLaunchSelectedAsync();

        // ===== 批量 / 新增 =====

        private void OnDeleteSelectedClick(object sender, RoutedEventArgs e)
            => _viewModel.DeleteSelected();

        private void OnAddAccountClick(object sender, RoutedEventArgs e)
            => _viewModel.BeginAdd();

        private void OnCancelNewClick(object sender, RoutedEventArgs e)
            => _viewModel.CancelAdd();

        private void OnSaveNewClick(object sender, RoutedEventArgs e)
            => _viewModel.SaveNew();

        // ===== 行编辑 =====

        /// <summary>点击编辑行以外的位置：有未保存修改时询问保存 / 取消，否则直接退出编辑。</summary>
        private void OnPagePreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            AccountRowViewModel? editing = _viewModel.Rows.FirstOrDefault(r => r.IsEditing);
            if (editing == null) return;

            // 点击落在编辑行内部（输入框、保存 / 取消按钮等）交给行自己处理
            if (ReferenceEquals(FindRow(e.OriginalSource), editing)) return;

            if (!editing.HasUnsavedChanges)
            {
                _viewModel.CancelEdit(editing);
                return;
            }

            // 有修改：先弹窗确认，当前这次点击不再传给下面的控件
            e.Handled = true;
            bool save = MessageDialog.Show(
                Window.GetWindow(this),
                "未保存的修改",
                "当前行有未保存的修改，是否保存？",
                MessageDialogButtons.Save,
                MessageDialogIcon.Info);

            if (save)
                _viewModel.SaveEdit(editing);
            else
                _viewModel.CancelEdit(editing);
        }

        /// <summary>双击行进入编辑；按钮 / 复选框 / 输入框上的点击不触发。</summary>
        private void OnRowMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2) return;
            if (IsInteractiveSource(e.OriginalSource)) return;
            if (RowOf(sender) is not AccountRowViewModel row) return;

            _viewModel.BeginEdit(row);
            e.Handled = true;
        }

        private async void OnSwitchClick(object sender, RoutedEventArgs e)
        {
            if (RowOf(sender) is not AccountRowViewModel row) return;
            await _viewModel.SwitchAsync(row);
        }

        private void OnSaveRowClick(object sender, RoutedEventArgs e)
        {
            if (RowOf(sender) is not AccountRowViewModel row) return;
            _viewModel.SaveEdit(row);
        }

        private void OnCancelRowClick(object sender, RoutedEventArgs e)
        {
            if (RowOf(sender) is not AccountRowViewModel row) return;
            _viewModel.CancelEdit(row);
        }

        // ===== 密码列 =====

        private void OnClearPasswordClick(object sender, RoutedEventArgs e)
        {
            if (RowOf(sender) is not AccountRowViewModel row) return;
            RequestClearPassword(row);
        }

        private void RequestClearPassword(AccountRowViewModel row)
        {
            if (row.PasswordCleared) return;

            bool cleared = MessageDialog.Show(
                Window.GetWindow(this),
                "修改密码",
                "修改密码需要清空已存储密码，清空操作不可逆。\n\n是否清空当前密码？",
                MessageDialogButtons.Confirm,
                MessageDialogIcon.Warning,
                "清空");

            if (cleared)
                _viewModel.ClearPasswordForEdit(row);
        }

        // ===== 辅助 =====

        private static AccountRowViewModel? RowOf(object sender)
            => (sender as FrameworkElement)?.DataContext as AccountRowViewModel;

        /// <summary>从点击命中的元素向上找到它所属的账号行</summary>
        private static AccountRowViewModel? FindRow(object? source)
        {
            var current = source as DependencyObject;
            while (current != null)
            {
                if (current is FrameworkElement { DataContext: AccountRowViewModel row })
                    return row;

                current = VisualTreeHelper.GetParent(current);
            }

            return null;
        }

        /// <summary>判断点击是否落在可交互控件上，避免双击按钮时误进入编辑。</summary>
        private static bool IsInteractiveSource(object? source)
        {
            var current = source as DependencyObject;
            while (current != null)
            {
                if (current is ButtonBase
                    || current is CheckBox
                    || current is TextBox
                    || current is PasswordBox
                    || current is ComboBox)
                {
                    return true;
                }

                current = VisualTreeHelper.GetParent(current);
            }

            return false;
        }
    }
}
