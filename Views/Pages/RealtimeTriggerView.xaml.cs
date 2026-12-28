using NG_bear.core.Automation;
using NG_bear.core.Fishing;
using NG_bear.Views.Controls;
using NG_bear.Views.Dialogs;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NG_bear.Views.Pages
{
    /// <summary>
    /// 实时触发页：半自动钓鱼开关与监测参数。
    /// 开关与参数都独立持久化；辅助启动 / 停止时由 RealtimeTaskCoordinator 自动启停对应任务。
    /// </summary>
    public partial class RealtimeTriggerView : UserControl
    {
        private readonly RealtimeTaskCoordinator _coordinator;

        // 同步开关状态时会触发 Checked / Unchecked，用它屏蔽掉
        private bool _syncing;

        // 程序回填参数时也会触发 ValueChanged，用它屏蔽掉
        private bool _syncingOptions;

        private bool _settingsExpanded;

        public RealtimeTriggerView(RealtimeTaskCoordinator coordinator)
        {
            InitializeComponent();

            _coordinator = coordinator;
            _coordinator.StateChanged += OnRealtimeStateChanged;

            BiteTimeoutSpinner.ValueChanged += OnOptionValueChanged;
            ReelTimeoutSpinner.ValueChanged += OnOptionValueChanged;

            Loaded += (_, _) => SyncState();
            IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is true) SyncState();
            };

            LoadOptions();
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

        /// <summary>把持久化的时序参数回填到微调框（秒）。</summary>
        private void LoadOptions()
        {
            FishingOptions options = _coordinator.GetSemiAutoOptions();

            _syncingOptions = true;
            BiteTimeoutSpinner.Value = options.BiteTimeoutMs / 1000;
            ReelTimeoutSpinner.Value = options.ReelTimeoutMs / 1000;
            _syncingOptions = false;
        }

        /// <summary>卡片头点击：展开 / 收起参数，与独立任务页一致</summary>
        private void OnHeaderClick(object sender, MouseButtonEventArgs e)
        {
            _settingsExpanded = !_settingsExpanded;
            Motion.SetExpanded(SettingsPanel, _settingsExpanded);
            Motion.Rotate(SettingsChevronRotate, _settingsExpanded);
        }

        /// <summary>
        /// 修改时序参数：立即保存；半自动监测运行中由协调器即时更新，不打断当前一轮。
        /// 保存失败时回滚到磁盘上的旧值，不能假装已经生效。
        /// </summary>
        private void OnOptionValueChanged(object? sender, EventArgs e)
        {
            if (_syncingOptions) return;

            var options = new FishingOptions
            {
                BiteTimeoutMs = BiteTimeoutSpinner.Value * 1000,
                ReelTimeoutMs = ReelTimeoutSpinner.Value * 1000,
            };

            if (_coordinator.TrySaveSemiAutoOptions(options))
            {
                UpdateStatus();
                return;
            }

            LoadOptions();
            UpdateStatus();
            MessageDialog.Show(
                Window.GetWindow(this),
                "设置保存失败",
                "无法保存半自动钓鱼参数，请检查磁盘权限后重试。",
                MessageDialogButtons.Ok,
                MessageDialogIcon.Warning);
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
