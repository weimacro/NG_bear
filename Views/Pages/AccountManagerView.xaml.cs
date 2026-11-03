using NG_bear.ViewModels;
using System.Windows;
using System.Windows.Controls;

namespace NG_bear.Views.Pages
{
    /// <summary>
    /// 账号管理页：左侧账号列表，右侧编辑 / 切换。
    /// 数据与操作全部交给 AccountManagerViewModel，本页只做命令转发和删除确认。
    /// </summary>
    public partial class AccountManagerView : UserControl
    {
        private readonly AccountManagerViewModel _viewModel;

        public AccountManagerView(AccountManagerViewModel viewModel)
        {
            InitializeComponent();
            _viewModel = viewModel;
            DataContext = viewModel;

            // 删除确认走系统对话框：主窗口是普通前台窗口，不存在 HUD 被抢焦点的问题
            viewModel.DeleteConfirmationRequested = message =>
                MessageBox.Show(message, "删除账号",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
        }

        private void OnAddClick(object sender, RoutedEventArgs e)
            => _viewModel.BeginAddCommand.Execute(null);

        private void OnSaveClick(object sender, RoutedEventArgs e)
            => _viewModel.SaveCommand.Execute(null);

        private void OnCancelClick(object sender, RoutedEventArgs e)
            => _viewModel.CancelEditCommand.Execute(null);

        private void OnDeleteClick(object sender, RoutedEventArgs e)
            => _viewModel.DeleteCommand.Execute(null);

        private void OnSwitchClick(object sender, RoutedEventArgs e)
            => _viewModel.SwitchCommand.Execute(null);
    }
}
