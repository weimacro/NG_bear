using NG_bear.core.Fishing;
using NG_bear.core.MultiInstance;
using NG_bear.core.Window;
using NG_bear.Views.Controls;
using NG_bear.Views.Dialogs;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Wpf.Ui.Controls;

namespace NG_bear.Views.Pages
{
    /// <summary>
    /// 独立任务页：全自动钓鱼。
    /// 卡片头点击展开参数，样式与启动页启动卡片一致；运行中按钮变为停止。
    /// </summary>
    public partial class IndependentTaskView : UserControl
    {
        private readonly FishingController _fishing;
        private readonly IWindowManager _windowManager;
        private readonly GameInstanceManager _instanceManager;
        private bool _settingsExpanded;

        public IndependentTaskView(
            FishingController fishing,
            IWindowManager windowManager,
            GameInstanceManager instanceManager)
        {
            InitializeComponent();

            _fishing = fishing;
            _windowManager = windowManager;
            _instanceManager = instanceManager;
            _fishing.StatusChanged += OnFishingStatusChanged;

            Loaded += (_, _) => SyncUi();
            IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is true) SyncUi();
            };

            SyncUi();
        }

        private void OnFishingStatusChanged()
        {
            Dispatcher.BeginInvoke(new Action(SyncUi));
        }

        private void SyncUi()
        {
            bool autoRunning = _fishing.IsRunning && !_fishing.IsManualMode;

            StartButton.Content = autoRunning ? "停止任务" : "启动任务";
            StartButton.IsEnabled = !_fishing.IsRunning || autoRunning;
        }

        /// <summary>卡片头点击：展开 / 收起参数，与启动页启动卡片一致</summary>
        private void OnHeaderClick(object sender, MouseButtonEventArgs e)
        {
            _settingsExpanded = !_settingsExpanded;
            Motion.SetExpanded(SettingsPanel, _settingsExpanded);
            Motion.Rotate(SettingsChevronRotate, _settingsExpanded);
        }

        private void OnStartClick(object sender, RoutedEventArgs e)
        {
            if (_fishing.IsRunning)
            {
                if (!_fishing.IsManualMode)
                {
                    _fishing.Stop();
                    SyncUi();
                }

                return;
            }

            // 先确定本次要操作的游戏窗口：多开时由用户选择，取消则不启动
            IntPtr target = ResolveTargetWindow();
            if (target == IntPtr.Zero) return;

            // 值在控件内部已经夹取到范围内，这里再写回一次以规范显示
            int count = CountSpinner.Value;
            int biteSeconds = BiteTimeoutSpinner.Value;
            int reelSeconds = ReelTimeoutSpinner.Value;

            CountSpinner.Value = count;
            BiteTimeoutSpinner.Value = biteSeconds;
            ReelTimeoutSpinner.Value = reelSeconds;

            _fishing.Start(
                autoCast: true,
                targetCount: count,
                options: new FishingOptions
                {
                    BiteTimeoutMs = biteSeconds * 1000,
                    ReelTimeoutMs = reelSeconds * 1000,
                });

            if (!_fishing.IsRunning)
            {
                MessageDialog.Show(
                    Window.GetWindow(this),
                    "无法启动任务",
                    _fishing.StatusText,
                    MessageDialogButtons.Ok,
                    MessageDialogIcon.Warning);

                SyncUi();
                return;
            }

            // 启动成功后回到游戏：激活选中的窗口，多开时同步前台实例，
            // 让 HUD 跟随、取帧与键鼠输入都落在同一个窗口上
            _windowManager.Activate(target);
            _instanceManager.SetActiveInstance(target);

            SyncUi();
        }

        /// <summary>
        /// 选择本次任务要操作的窗口：
        ///   - 没有游戏窗口：提示先进入游戏，返回 0；
        ///   - 只有一个：直接用它，不再打扰用户；
        ///   - 多个（多开）：弹窗让用户选择，取消返回 0。
        /// </summary>
        private IntPtr ResolveTargetWindow()
        {
            IReadOnlyList<IntPtr> windows = _windowManager.GetAllGameWindows();

            if (windows.Count == 0)
            {
                MessageDialog.Show(
                    Window.GetWindow(this),
                    "没有找到游戏窗口",
                    "请先通过官方启动器进入游戏，再启动独立任务。",
                    MessageDialogButtons.Ok,
                    MessageDialogIcon.Warning);
                return IntPtr.Zero;
            }

            if (!GameWindowSelector.RequiresChoice(windows.Count))
                return windows[0];

            var picker = new GameWindowPickerWindow(
                _windowManager, windows, _instanceManager.ActiveInstance?.Hwnd ?? IntPtr.Zero)
            {
                Owner = Window.GetWindow(this)
            };

            return picker.ShowDialog() == true ? picker.SelectedHwnd : IntPtr.Zero;
        }
    }
}
