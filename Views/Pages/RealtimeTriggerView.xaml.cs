using NG_bear.core.Automation;
using NG_bear.core.Fishing;
using NG_bear.core.Inventory;
using NG_bear.Views.Controls;
using NG_bear.Views.Dialogs;
using NG_bear.Views.Windows;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NG_bear.Views.Pages
{
    /// <summary>
    /// 实时触发页：半自动钓鱼开关与监测参数、物品识别开关与参数（打开物品录入清单 / 识别速度 / 自动识别）。
    /// 开关与参数都独立持久化；辅助启动 / 停止时由 RealtimeTaskCoordinator 自动启停对应任务。
    /// </summary>
    public partial class RealtimeTriggerView : UserControl
    {
        private readonly RealtimeTaskCoordinator _coordinator;

        // 同步开关状态时会触发 Checked / Unchecked，用它屏蔽掉
        private bool _syncing;

        // 程序回填参数时也会触发 ValueChanged，用它屏蔽掉
        private bool _syncingOptions;

        // 物品识别参数回填时同样屏蔽 ValueChanged / Click
        private bool _syncingInventoryOptions;

        private bool _settingsExpanded;
        private bool _inventoryExpanded;

        // 物品清单窗口单实例；关闭后清空引用，下次点击重新创建
        private InventoryListWindow? _inventoryListWindow;

        public RealtimeTriggerView(RealtimeTaskCoordinator coordinator)
        {
            InitializeComponent();

            _coordinator = coordinator;
            _coordinator.StateChanged += OnRealtimeStateChanged;

            BiteTimeoutSpinner.ValueChanged += OnOptionValueChanged;
            ReelTimeoutSpinner.ValueChanged += OnOptionValueChanged;
            InventoryIntervalSpinner.ValueChanged += OnInventoryOptionValueChanged;

            Loaded += (_, _) => SyncState();
            IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is true) SyncState();
            };

            LoadOptions();
            LoadInventoryOptions();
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
            SetInventoryChecked(_coordinator.IsEnabled(RealtimeTaskSettings.ItemRecognition));
            UpdateStatus();
            UpdateInventoryStatus();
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

        private void SetInventoryChecked(bool value)
        {
            _syncing = true;
            InventorySwitch.IsChecked = value;
            _syncing = false;
        }

        private void UpdateInventoryStatus()
        {
            InventoryStatusText.Text = _coordinator.GetInventoryStatusText();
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

        // ===== 物品识别 =====

        /// <summary>把持久化的识别参数（识别速度 / 自动识别）回填到界面。</summary>
        private void LoadInventoryOptions()
        {
            InventoryOptions options = _coordinator.Inventory.Options;

            _syncingInventoryOptions = true;
            InventoryIntervalSpinner.Value = options.ScanIntervalMs;
            InventoryAutoSwitch.IsChecked = options.AutoRecognize;
            InventoryDebugSwitch.IsChecked = options.DebugMode;
            _syncingInventoryOptions = false;
        }

        /// <summary>物品识别卡片头点击：展开 / 收起参数区。</summary>
        private void OnInventoryHeaderClick(object sender, MouseButtonEventArgs e)
        {
            _inventoryExpanded = !_inventoryExpanded;
            Motion.SetExpanded(InventoryPanel, _inventoryExpanded);
            Motion.Rotate(InventoryChevronRotate, _inventoryExpanded);
        }

        /// <summary>开启 / 关闭物品识别功能（辅助运行时立即开始或停止界面检测）。</summary>
        private void OnInventorySwitchClick(object sender, RoutedEventArgs e)
        {
            if (_syncing) return;

            bool turnedOn = InventorySwitch.IsChecked == true;

            if (_coordinator.SetEnabled(RealtimeTaskSettings.ItemRecognition, turnedOn))
            {
                UpdateInventoryStatus();
                return;
            }

            SetInventoryChecked(!turnedOn);
            UpdateInventoryStatus();
            MessageDialog.Show(
                Window.GetWindow(this),
                "设置保存失败",
                "无法保存物品识别开关，请检查磁盘权限后重试。",
                MessageDialogButtons.Ok,
                MessageDialogIcon.Warning);
        }

        private void OnInventoryAutoSwitchClick(object sender, RoutedEventArgs e)
        {
            SaveInventoryOptions();
        }

        private void OnInventoryDebugSwitchClick(object sender, RoutedEventArgs e)
        {
            SaveInventoryOptions();
        }

        private void OnInventoryOptionValueChanged(object? sender, EventArgs e)
        {
            SaveInventoryOptions();
        }

        /// <summary>
        /// 保存识别速度 / 自动识别；失败时回滚到磁盘旧值并提示，不能假装已经生效。
        /// </summary>
        private void SaveInventoryOptions()
        {
            if (_syncingInventoryOptions) return;

            var options = new InventoryOptions
            {
                ScanIntervalMs = InventoryIntervalSpinner.Value,
                AutoRecognize = InventoryAutoSwitch.IsChecked == true,
                DebugMode = InventoryDebugSwitch.IsChecked == true,
            };

            if (_coordinator.Inventory.TrySaveOptions(options))
            {
                UpdateInventoryStatus();
                return;
            }

            LoadInventoryOptions();
            UpdateInventoryStatus();
            MessageDialog.Show(
                Window.GetWindow(this),
                "设置保存失败",
                "无法保存物品识别参数，请检查磁盘权限后重试。",
                MessageDialogButtons.Ok,
                MessageDialogIcon.Warning);
        }

        /// <summary>打开「物品清单」窗口（单实例，已打开时激活到前台）。</summary>
        private void OnOpenInventoryListClick(object sender, RoutedEventArgs e)
        {
            if (_inventoryListWindow != null && _inventoryListWindow.IsLoaded)
            {
                if (_inventoryListWindow.WindowState == WindowState.Minimized)
                    _inventoryListWindow.WindowState = WindowState.Normal;
                _inventoryListWindow.Activate();
                return;
            }

            _inventoryListWindow = new InventoryListWindow(_coordinator.Inventory)
            {
                Owner = Window.GetWindow(this),
            };
            _inventoryListWindow.Closed += (_, _) => _inventoryListWindow = null;
            _inventoryListWindow.Show();
        }
    }
}
