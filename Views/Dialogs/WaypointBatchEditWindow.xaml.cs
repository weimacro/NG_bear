using NG_bear.core.Map;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace NG_bear.Views.Dialogs
{
    /// <summary>
    /// 批量修改弹窗：只改世界 / 编号 / 图标，坐标保持原样。
    /// 世界和图标各有一个开关，不需要改的部分可以关掉。
    /// </summary>
    public partial class WaypointBatchEditWindow : FluentWindow
    {
        public WaypointBatchEditWindow(int count, string worldName, int worldNumber)
        {
            InitializeComponent();

            // 在代码里挂开关事件：XAML 里的 IsChecked="True" 会在控件还没创建完时先触发一次
            WorldCheckBox.Checked += OnWorldCheckChanged;
            WorldCheckBox.Unchecked += OnWorldCheckChanged;
            IconCheckBox.Checked += OnIconCheckChanged;
            IconCheckBox.Unchecked += OnIconCheckChanged;
            WorldPanel.IsEnabled = UpdateWorld;
            IconPicker.IsEnabled = UpdateIcon;

            SummaryText.Text = $"将修改选中的 {count} 个标点";

            WorldNameCombo.ItemsSource = MapWorlds.Names;
            WorldNameCombo.SelectedItem = MapWorlds.Names.Contains(worldName)
                ? worldName
                : MapWorlds.MainWorldName;

            RebuildWorldNumbers(worldNumber);
        }

        public bool UpdateWorld => WorldCheckBox.IsChecked == true;

        public bool UpdateIcon => IconCheckBox.IsChecked == true;

        public string WorldName => WorldNameCombo.SelectedItem as string ?? MapWorlds.MainWorldName;

        public int WorldNumber => (WorldNumCombo.SelectedItem as MapWorlds.NumberOption)?.Value
                                 ?? MapWorlds.DefaultNumber(WorldName);

        public string SelectedIcon => IconPicker.SelectedIcon;

        /// <summary>世界名变化时重建编号选项：主世界 1-60；其他世界「不限制」+ 1-5</summary>
        private void RebuildWorldNumbers(int preferred)
        {
            var worldName = WorldNameCombo.SelectedItem as string ?? MapWorlds.MainWorldName;
            List<MapWorlds.NumberOption> options = MapWorlds.CreateNumberOptions(worldName);

            WorldNumCombo.ItemsSource = options;
            WorldNumCombo.SelectedItem =
                options.FirstOrDefault(o => o.Value == preferred)
                ?? options.First(o => o.Value == MapWorlds.DefaultNumber(worldName));
        }

        private void OnWorldChanged(object sender, SelectionChangedEventArgs e)
        {
            var worldName = WorldNameCombo.SelectedItem as string ?? MapWorlds.MainWorldName;
            RebuildWorldNumbers(MapWorlds.DefaultNumber(worldName));
        }

        private void OnWorldCheckChanged(object sender, RoutedEventArgs e)
        {
            WorldPanel.IsEnabled = UpdateWorld;
        }

        private void OnIconCheckChanged(object sender, RoutedEventArgs e)
        {
            IconPicker.IsEnabled = UpdateIcon;
        }

        private void OnApplyClick(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
