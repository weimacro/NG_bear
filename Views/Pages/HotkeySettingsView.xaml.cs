using NG_bear.core.Platform;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NG_bear.Views.Pages
{
    /// <summary>
    /// 快捷键页：布局参考 BGI，按分组列出功能 / 快捷键类型 / 配置快捷键。
    /// 点击配置框进入录入，按下新组合即生效；修改写入 HotkeySettings 后各窗口立即重新注册。
    /// </summary>
    public partial class HotkeySettingsView : UserControl
    {
        private readonly List<HotkeyRow> _allRows;
        private readonly HotkeyService _hotkeyService;

        // 当前处于录入状态的行；为空表示没有在改键
        private HotkeyRow? _capturingRow;

        public HotkeySettingsView(HotkeyService hotkeyService)
        {
            InitializeComponent();

            _hotkeyService = hotkeyService;

            var console = new HotkeyRow { Action = HotkeyAction.Console, Title = "主控台：唤出 / 收起多开主控台" };
            var hudConsole = new HotkeyRow { Action = HotkeyAction.HudConsole, Title = "HUD 控制台：唤出 / 收起游戏内控制台" };
            var waypointHud = new HotkeyRow { Action = HotkeyAction.WaypointHud, Title = "标点 HUD：唤出 / 收起地图标点悬浮窗" };
            var catalog = new HotkeyRow { Action = HotkeyAction.Catalog, Title = "样式目录：打开开发用样式目录" };
            var stopTask = new HotkeyRow { Action = HotkeyAction.StopTask, Title = "停止任务：立即停止钓鱼等当前任务" };

            _allRows = new List<HotkeyRow> { console, hudConsole, waypointHud, catalog, stopTask };
            foreach (HotkeyRow row in _allRows)
                row.DisplayText = FormatText(row);

            HotkeyGroups.ItemsSource = new List<HotkeyGroup>
            {
                new()
                {
                    Name = "系统控制",
                    Rows = new List<HotkeyRow> { console, hudConsole, waypointHud, catalog },
                },
                new()
                {
                    Name = "实时任务",
                    Rows = new List<HotkeyRow> { stopTask },
                },
            };

            HotkeySettings.Changed += OnSettingsChanged;
        }

        private static string FormatText(HotkeyRow row)
            => $"< {HotkeySettings.Describe(row.Action)} >";

        private void OnSettingsChanged()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_capturingRow != null) return;
                foreach (HotkeyRow row in _allRows)
                    row.DisplayText = FormatText(row);
            }));
        }

        // ===== 分组折叠 =====

        private void OnGroupHeaderClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: HotkeyGroup group })
                group.IsExpanded = !group.IsExpanded;
        }

        // ===== 改键录入 =====

        private void OnHotkeyButtonClick(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { DataContext: HotkeyRow row } button) return;

            CancelCapture();

            _capturingRow = row;
            row.DisplayText = "按下组合键…";
            button.Focus();
        }

        private void OnHotkeyKeyDown(object sender, KeyEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: HotkeyRow row }) return;
            if (!ReferenceEquals(row, _capturingRow)) return;

            e.Handled = true;

            Key key = e.Key == Key.System ? e.SystemKey : e.Key;

            // Esc 放弃本次录入，修饰键 / Tab 不写入
            if (key == Key.Escape)
            {
                CancelCapture();
                return;
            }

            if (key is Key.None or Key.Tab
                or Key.LeftCtrl or Key.RightCtrl
                or Key.LeftShift or Key.RightShift
                or Key.LeftAlt or Key.RightAlt
                or Key.LWin or Key.RWin)
            {
                return;
            }

            int vk = KeyInterop.VirtualKeyFromKey(key);
            if (vk == 0) return;

            var keys = new List<int>();

            ModifierKeys modifiers = Keyboard.Modifiers;
            if ((modifiers & ModifierKeys.Control) != 0) keys.Add(VirtualKeys.Control);
            if ((modifiers & ModifierKeys.Shift) != 0) keys.Add(VirtualKeys.Shift);
            if ((modifiers & ModifierKeys.Alt) != 0) keys.Add(VirtualKeys.Menu);
            if ((modifiers & ModifierKeys.Windows) != 0) keys.Add(VirtualKeys.LWin);

            keys.Add(vk);

            // 录入期间旧热键还在轮询：先把这次按键压掉，避免改键同时触发原功能
            foreach (int captured in keys)
                _hotkeyService.SuppressUntilRelease(captured);

            HotkeySettings.Set(row.Action, keys);
            CancelCapture();
        }

        private void OnHotkeyButtonLostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: HotkeyRow row }
                && ReferenceEquals(row, _capturingRow))
            {
                CancelCapture();
            }
        }

        /// <summary>退出录入态并把所有行恢复成当前热键文本</summary>
        private void CancelCapture()
        {
            _capturingRow = null;

            foreach (HotkeyRow row in _allRows)
                row.DisplayText = FormatText(row);
        }

        /// <summary>配置行：功能名 + 当前按键文本。</summary>
        public sealed class HotkeyRow : INotifyPropertyChanged
        {
            private string _displayText = "";

            public HotkeyAction Action { get; init; }
            public string Title { get; init; } = "";

            public string DisplayText
            {
                get => _displayText;
                set
                {
                    if (_displayText == value) return;
                    _displayText = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayText)));
                }
            }

            public event PropertyChangedEventHandler? PropertyChanged;
        }

        /// <summary>分组：标题 + 行集合，支持折叠。</summary>
        public sealed class HotkeyGroup : INotifyPropertyChanged
        {
            private bool _isExpanded = true;

            public string Name { get; init; } = "";
            public List<HotkeyRow> Rows { get; init; } = new();

            public bool IsExpanded
            {
                get => _isExpanded;
                set
                {
                    if (_isExpanded == value) return;
                    _isExpanded = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
                }
            }

            public event PropertyChangedEventHandler? PropertyChanged;
        }
    }
}
