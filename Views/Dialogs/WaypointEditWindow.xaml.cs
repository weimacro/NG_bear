using NG_bear.core.Map;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using NumberBox = Wpf.Ui.Controls.NumberBox;

namespace NG_bear.Views.Dialogs
{
    /// <summary>
    /// 标点编辑弹窗：既用于新建也用于编辑。
    /// 打开时克隆一份数据在窗口里改，点「保存」才写回 WaypointService，
    /// 点「重置」可以回到打开时的值（新建时就是默认值）。
    /// </summary>
    public partial class WaypointEditWindow : FluentWindow
    {
        private readonly WaypointService _service;

        // 打开弹窗时的快照：保存时才把字段写回，重置也靠它
        private readonly Waypoint _source;

        public WaypointEditWindow(
            WaypointService service,
            Waypoint? waypoint,
            string defaultWorldName,
            int defaultWorldNumber)
        {
            InitializeComponent();

            // 最大化时不铺满整屏：靠左贴顶、高度铺满工作区、宽度保持原样
            StateChanged += OnWindowStateChanged;

            _service = service;
            _source = waypoint == null
                ? new Waypoint
                {
                    WorldName = defaultWorldName,
                    // 非主世界新建时默认「不限制」；主世界沿用主界面选中的编号
                    WorldNumber = defaultWorldName == MapWorlds.MainWorldName
                        ? defaultWorldNumber
                        : MapWorlds.NoNumberLimit
                }
                : Clone(waypoint);

            WindowTitleBar.Title = waypoint == null ? "新增标点" : "编辑标点";

            WorldNameCombo.ItemsSource = MapWorlds.Names;

            LoadFields(_source);
        }

        private static Waypoint Clone(Waypoint source)
        {
            return new Waypoint
            {
                Id = source.Id,
                Name = source.Name,
                WorldName = source.WorldName,
                WorldNumber = source.WorldNumber,
                X = source.X,
                Y = source.Y,
                Z = source.Z,
                Icon = source.Icon
            };
        }

        private void LoadFields(Waypoint source)
        {
            NameBox.Text = source.Name;

            WorldNameCombo.SelectedItem = MapWorlds.Names.Contains(source.WorldName)
                ? source.WorldName
                : MapWorlds.MainWorldName;

            // 世界名变更会重建编号列表，这里再按标点自己的编号选一次
            RebuildWorldNumbers(source.WorldNumber);

            IconPicker.SelectedIcon = source.Icon;

            XBox.Value = source.X;
            ZBox.Value = source.Z;
            YBox.Value = source.Y;
        }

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

        /// <summary>
        /// 拦截最大化：WPF 默认会撑满整屏，这里改成靠左贴顶、高度铺满工作区、宽度不变，
        /// 方便对照地图一边看一边录标点。
        /// </summary>
        private void OnWindowStateChanged(object? sender, EventArgs e)
        {
            if (WindowState != WindowState.Maximized) return;

            // 先退回 Normal，否则系统还会按整屏尺寸继续摆放
            WindowState = WindowState.Normal;

            Rect workArea = SystemParameters.WorkArea;
            Left = workArea.Left;
            Top = workArea.Top;
            Height = workArea.Height;
        }

        private void OnWorldChanged(object sender, SelectionChangedEventArgs e)
        {
            // 换世界时回到该世界的默认编号：主世界 1，其他世界「不限制」
            var worldName = WorldNameCombo.SelectedItem as string ?? MapWorlds.MainWorldName;
            RebuildWorldNumbers(MapWorlds.DefaultNumber(worldName));
        }

        private void OnResetClick(object sender, RoutedEventArgs e)
        {
            LoadFields(_source);
        }

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            string name = NameBox.Text?.Trim() ?? "";
            if (name.Length == 0)
            {
                MessageDialog.Show(this, "标点", "请填写标点名称。",
                    MessageDialogButtons.Ok, MessageDialogIcon.Warning);
                NameBox.Focus();
                return;
            }

            if (!(WorldNameCombo.SelectedItem is string worldName) ||
                !(WorldNumCombo.SelectedItem is MapWorlds.NumberOption numberOption))
            {
                return;
            }

            if (!TryReadCoordinate(XBox, "X", out int x) ||
                !TryReadCoordinate(ZBox, "Z", out int z) ||
                !TryReadCoordinate(YBox, "Y", out int y))
            {
                return;
            }

            _source.Name = name;
            _source.WorldName = worldName;
            _source.WorldNumber = numberOption.Value;
            _source.Icon = string.IsNullOrEmpty(IconPicker.SelectedIcon) ? "📍" : IconPicker.SelectedIcon;
            _source.X = x;
            _source.Y = y;
            _source.Z = z;

            _service.AddOrUpdate(_source);
            DialogResult = true;
        }

        // NumberBox 已经按 Minimum / Maximum 钳制并禁止小数，这里只要保证不是空值
        private bool TryReadCoordinate(NumberBox box, string label, out int value)
        {
            if (box.Value is not double number)
            {
                value = 0;
                MessageDialog.Show(this, "标点", $"{label} 坐标不能为空。",
                    MessageDialogButtons.Ok, MessageDialogIcon.Warning);
                box.Focus();
                return false;
            }

            value = (int)Math.Round(number);
            return true;
        }
    }
}
