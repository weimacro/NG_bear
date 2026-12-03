using NG_bear.core.Fishing;
using NG_bear.Views.Dialogs;
using System;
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

        public IndependentTaskView(FishingController fishing)
        {
            InitializeComponent();

            _fishing = fishing;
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
            bool expand = SettingsPanel.Visibility != Visibility.Visible;

            SettingsPanel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            SettingsChevron.Symbol = expand
                ? SymbolRegular.ChevronUp24
                : SymbolRegular.ChevronDown24;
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
                biteTimeoutMs: biteSeconds * 1000,
                reelTimeoutMs: reelSeconds * 1000);

            if (!_fishing.IsRunning)
            {
                MessageDialog.Show(
                    Window.GetWindow(this),
                    "无法启动任务",
                    _fishing.StatusText,
                    MessageDialogButtons.Ok,
                    MessageDialogIcon.Warning);
            }

            SyncUi();
        }
    }
}
