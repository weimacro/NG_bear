using NG_bear.core.Automation;
using NG_bear.Views.Dialogs;
using System;
using System.Windows;
using System.Windows.Controls;

namespace NG_bear.Views.Pages
{
    /// <summary>
    /// 实时触发页：半自动钓鱼开关。
    /// 开关只表示「用户是否启用」，启用状态独立持久化；
    /// 辅助启动 / 停止时由 RealtimeTaskCoordinator 自动启停对应任务。
    /// </summary>
    public partial class RealtimeTriggerView : UserControl
    {
        private readonly RealtimeTaskCoordinator _coordinator;

        // 同步开关状态时会触发 Checked / Unchecked，用它屏蔽掉
        private bool _syncing;

        public RealtimeTriggerView(RealtimeTaskCoordinator coordinator)
        {
            InitializeComponent();

            _coordinator = coordinator;
            _coordinator.StateChanged += OnRealtimeStateChanged;

            Loaded += (_, _) => SyncState();
            IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is true) SyncState();
            };

            SyncState();
        }

        private void OnRealtimeStateChanged()
        {
            Dispatcher.BeginInvoke(new Action(SyncState));
        }

        /// <summary>开关状态只来自持久化配置，不再参考 FishingController 的运行状态。</summary>
        private void SyncState()
        {
            SetChecked(_coordinator.IsEnabled(RealtimeTaskSettings.SemiAutoFishing));
            UpdateStatus();
        }

        private void SetChecked(bool value)
        {
            _syncing = true;
            SemiAutoSwitch.IsChecked = value;
            _syncing = false;
        }

        private void UpdateStatus()
        {
            StatusText.Text = _coordinator.GetSemiAutoStatusText();
        }

        /// <summary>
        /// 即时开关：只修改启用配置。
        /// 辅助未启动时仅保存；辅助运行中由协调器启停半自动任务。
        /// </summary>
        private void OnSwitchClick(object sender, RoutedEventArgs e)
        {
            if (_syncing) return;

            bool turnedOn = SemiAutoSwitch.IsChecked == true;

            if (_coordinator.SetEnabled(RealtimeTaskSettings.SemiAutoFishing, turnedOn))
            {
                UpdateStatus();
                return;
            }

            // 保存失败：回滚开关，不能假装已经生效
            SetChecked(!turnedOn);
            UpdateStatus();
            MessageDialog.Show(
                Window.GetWindow(this),
                "设置保存失败",
                "无法保存实时功能开关，请检查磁盘权限后重试。",
                MessageDialogButtons.Ok,
                MessageDialogIcon.Warning);
        }
    }
}
