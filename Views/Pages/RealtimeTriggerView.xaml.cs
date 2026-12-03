using NG_bear.core.Fishing;
using System;
using System.Windows;
using System.Windows.Controls;

namespace NG_bear.Views.Pages
{
    /// <summary>
    /// 实时触发页：半自动钓鱼开关。
    /// 打开后玩家自己抛竿，FishingController 以手动模式常驻等待上钩并自动收杆。
    /// </summary>
    public partial class RealtimeTriggerView : UserControl
    {
        private readonly FishingController _fishing;

        // 同步开关状态时会触发 Checked / Unchecked，用它屏蔽掉
        private bool _syncing;

        public RealtimeTriggerView(FishingController fishing)
        {
            InitializeComponent();

            _fishing = fishing;
            _fishing.StatusChanged += OnFishingStatusChanged;

            Loaded += (_, _) => SyncState();
            IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is true) SyncState();
            };

            SyncState();
        }

        private void OnFishingStatusChanged()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                // 控制器自己停下（失败 / 完成）时同步关闭开关；运行中不反向覆盖用户操作
                if (!_fishing.IsRunning && SemiAutoSwitch.IsChecked == true)
                    SetChecked(false);

                UpdateStatus();
            }));
        }

        /// <summary>进入页面时按控制器当前状态同步开关</summary>
        private void SyncState()
        {
            SetChecked(_fishing.IsRunning && _fishing.IsManualMode);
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
            StatusText.Text = _fishing.StatusText;
        }

        /// <summary>即时开关：打开即启动半自动，关闭立即停止；不做禁用和强制回弹</summary>
        private void OnSwitchClick(object sender, RoutedEventArgs e)
        {
            if (_syncing) return;

            bool turnedOn = SemiAutoSwitch.IsChecked == true;

            if (turnedOn)
            {
                // 全自动任务在跑时先停掉，再切到半自动
                if (_fishing.IsRunning)
                    _fishing.Stop();

                _fishing.Start(autoCast: false);

                // 启动失败（例如辅助还没启动）时把开关复位
                if (!_fishing.IsRunning)
                    SetChecked(false);
            }
            else if (_fishing.IsRunning)
            {
                _fishing.Stop();
            }

            UpdateStatus();
        }
    }
}
