using NG_bear.core.Hud;
using System;
using System.Windows.Controls;
using System.Windows.Input;

namespace NG_bear.Views.Pages
{
    /// <summary>
    /// 设置页：目前只包含「功能运行提示」的显示时长。
    ///
    /// 时长以文字输入方式修改（回车或离开输入框生效），
    /// 直接写回 NotificationService（1~30 秒自动夹取并持久化），
    /// 主 HUD 上正在显示的提示会立即按新时长计时。
    /// </summary>
    public partial class SettingsView : UserControl
    {
        private readonly NotificationService _notificationService;

        public SettingsView(NotificationService notificationService)
        {
            InitializeComponent();

            _notificationService = notificationService;
            DurationInput.Text = notificationService.DurationSeconds.ToString();
        }

        private void OnDurationInputKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;

            e.Handled = true;
            CommitDuration();
        }

        private void OnDurationInputLostFocus(object sender, System.Windows.RoutedEventArgs e)
            => CommitDuration();

        /// <summary>把输入框文字写回服务；非法内容恢复为当前生效值</summary>
        private void CommitDuration()
        {
            if (!int.TryParse(DurationInput.Text.Trim(), out int seconds))
            {
                DurationInput.Text = _notificationService.DurationSeconds.ToString();
                return;
            }

            seconds = Math.Clamp(seconds,
                NotificationService.MinDurationSeconds, NotificationService.MaxDurationSeconds);
            _notificationService.DurationSeconds = seconds;
            DurationInput.Text = seconds.ToString();
        }
    }
}
