using NG_bear.core;
using NG_bear.core.Hud;
using NG_bear.core.Platform;
using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NG_bear.Views.Pages
{
    /// <summary>
    /// 设置页：功能提示显示时长 + HUD 布局调整入口 + 数据目录入口。
    ///
    /// 时长以文字输入方式修改（回车或离开输入框生效），
    /// 直接写回 NotificationService（1~30 秒自动夹取并持久化），
    /// 主 HUD 上正在显示的提示会立即按新时长计时。
    /// </summary>
    public partial class SettingsView : UserControl
    {
        private readonly NotificationService _notificationService;
        private readonly HudManager _hudManager;

        public SettingsView(NotificationService notificationService, HudManager hudManager)
        {
            InitializeComponent();

            _notificationService = notificationService;
            _hudManager = hudManager;
            DurationInput.Text = notificationService.DurationSeconds.ToString();
            DataRootText.Text = AppPaths.Current.Root;

            // HUD 可能从右键菜单退出编辑态，按钮文案与「重置位置」可见性跟着同步
            _hudManager.LogEditModeChanged += OnLogEditModeChanged;
            UpdateResetLayoutVisibility();
        }

        private void OnDurationInputKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;

            e.Handled = true;
            CommitDuration();
        }

        private void OnDurationInputLostFocus(object sender, RoutedEventArgs e)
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

        // ===== 数据目录 =====

        /// <summary>在资源管理器里打开配置中心根目录（目录不存在时补建）。</summary>
        private void OnOpenDataFolderClick(object sender, RoutedEventArgs e)
        {
            AppPaths.Current.EnsureDirectories();
            Process.Start(new ProcessStartInfo(AppPaths.Current.Root) { UseShellExecute = true });
        }

        // ===== HUD 布局 =====

        private void OnEditLogLayoutClick(object sender, RoutedEventArgs e)
        {
            if (!_hudManager.IsRunning)
            {
                // HUD 相关提示统一走页面内提示，不弹窗
                HudLayoutHint.Text = "请先在启动页启动辅助，HUD 悬浮层才会出现。";
                HudLayoutHint.Visibility = Visibility.Visible;
                return;
            }

            HudLayoutHint.Visibility = Visibility.Collapsed;
            _hudManager.SetLogEditMode(!_hudManager.IsLogEditMode);
        }

        private void OnLogEditModeChanged(bool editing)
        {
            EditLogLayoutButton.Content = editing ? "完成 HUD 布局调整" : "调整 HUD 布局";
            UpdateResetLayoutVisibility();
        }

        private void OnResetHudLayoutClick(object sender, RoutedEventArgs e)
        {
            _hudManager.ResetLayout();
            UpdateResetLayoutVisibility();
        }

        /// <summary>只有调整过布局才显示「重置位置」</summary>
        private void UpdateResetLayoutVisibility()
        {
            ResetHudLayoutButton.Visibility = _hudManager.HasCustomLayout()
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }
}
