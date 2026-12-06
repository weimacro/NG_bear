using System.Windows;
using NG_bear.Views.Controls;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace NG_bear.Views.Dialogs
{
    /// <summary>自定义对话框按钮组合。</summary>
    public enum MessageDialogButtons
    {
        /// <summary>只有「确定」。</summary>
        Ok,
        /// <summary>「取消 / 确定」，用于确认类操作。</summary>
        Confirm,
        /// <summary>「取消 / 保存」，用于存在未保存修改的场景。</summary>
        Save
    }

    /// <summary>自定义对话框图标类型。</summary>
    public enum MessageDialogIcon
    {
        Info,
        Warning
    }

    /// <summary>
    /// 全程序统一的消息对话框：替代系统 MessageBox，外观与主界面一致。
    /// 警告、提示、确认（含未保存修改的保存 / 取消）都走这里。
    /// </summary>
    public partial class MessageDialog : FluentWindow
    {
        private MessageDialog(string title, string message,
            MessageDialogButtons buttons, MessageDialogIcon icon, string? primaryText)
        {
            InitializeComponent();

            Loaded += (_, _) =>
            {
                Motion.DialogIn(DialogRoot, DialogScale);
                Motion.AttachButtonFeedback(DialogRoot);
            };

            Title = title;
            WindowTitleBar.Title = title;
            MessageText.Text = message;

            DialogIcon.Symbol = icon == MessageDialogIcon.Warning
                ? SymbolRegular.Warning24
                : SymbolRegular.Info24;
            DialogIcon.Foreground = icon == MessageDialogIcon.Warning
                ? (System.Windows.Media.Brush)FindResource("AppWarningBrush")
                : (System.Windows.Media.Brush)FindResource("AppAccentBrush");

            bool needSecondary = buttons != MessageDialogButtons.Ok;
            SecondaryButton.Visibility = needSecondary ? Visibility.Visible : Visibility.Collapsed;

            PrimaryButton.Content = primaryText ?? (buttons == MessageDialogButtons.Save ? "保存" : "确定");
        }

        /// <summary>
        /// 弹出对话框并阻塞等待结果。
        /// Ok 模式始终返回 true；Confirm / Save 模式返回主按钮是否被点击。
        /// </summary>
        public static bool Show(Window? owner, string title, string message,
            MessageDialogButtons buttons = MessageDialogButtons.Ok,
            MessageDialogIcon icon = MessageDialogIcon.Info,
            string? primaryText = null)
        {
            var dialog = new MessageDialog(title, message, buttons, icon, primaryText);

            if (owner != null && owner.IsLoaded)
            {
                dialog.Owner = owner;
            }
            else
            {
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            return dialog.ShowDialog() == true;
        }

        private void OnPrimaryClick(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }

        private void OnSecondaryClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
