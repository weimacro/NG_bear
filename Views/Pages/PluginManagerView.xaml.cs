using NG_bear.core.Plugins;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

using NG_bear.Views.Dialogs;

namespace NG_bear.Views.Pages
{
    /// <summary>
    /// 插件页：把 plugins 目录里的 DLL 列成清单，每行一个插件、行尾独立开关。
    /// 页面只在插件目录存在时才会被导航栏暴露，主程序本身仍然零注入。
    /// </summary>
    public partial class PluginManagerView : UserControl
    {
        private readonly PluginHost _pluginHost;
        private readonly InputCompatService _compatService;

        // 重建列表 / 回填开关时屏蔽 Checked / Unchecked，避免把初始化当成用户操作
        private bool _syncing;

        public PluginManagerView(PluginHost pluginHost, InputCompatService compatService)
        {
            _pluginHost = pluginHost;
            _compatService = compatService;

            InitializeComponent();

            _compatService.Changed += OnStatusChanged;
            LoadPlugins();
        }

        /// <summary>插件状态可能来自后台线程（注入结果），统一切回 UI 线程重建清单。</summary>
        private void OnStatusChanged()
        {
            // 开关事件里直接换 ItemsSource 会把正在处理的 ToggleSwitch 一起换掉，
            // 这里延迟到当前事件结束再刷新
            Dispatcher.BeginInvoke(new Action(LoadPlugins));
        }

        private void LoadPlugins()
        {
            _syncing = true;
            try
            {
                List<PluginRow> rows = BuildRows();
                PluginList.ItemsSource = rows;
                EmptyHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            finally
            {
                _syncing = false;
            }
        }

        /// <summary>
        /// 已加载插件在前（显示自述信息），目录里未识别的 DLL 在后（显示未加载）。
        /// 同名 DLL 只列一次，与 PluginHost 的加载顺序保持一致。
        /// </summary>
        private List<PluginRow> BuildRows()
        {
            var rows = new List<PluginRow>();
            var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (LoadedPlugin plugin in _pluginHost.Plugins)
            {
                listed.Add(plugin.FileName);
                rows.Add(new PluginRow
                {
                    Loaded = true,
                    FileName = plugin.FileName,
                    Title = plugin.DisplayName,
                    Description = plugin.Description,
                    UserEnabled = _compatService.IsEnabled(plugin.FileName),
                    CanToggle = !_compatService.IsRunning,
                    State = BuildState(plugin),
                    Message = _compatService.GetMessage(plugin.FileName)
                });
            }

            foreach (string directory in _pluginHost.SearchDirectories)
            {
                if (!Directory.Exists(directory)) continue;

                foreach (string file in Directory.GetFiles(directory, "*.dll", SearchOption.TopDirectoryOnly)
                             .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    string fileName = Path.GetFileName(file);
                    if (!listed.Add(fileName)) continue;

                    rows.Add(new PluginRow
                    {
                        Loaded = false,
                        FileName = fileName,
                        Title = Path.GetFileNameWithoutExtension(fileName),
                        Description = "重启助手后才会尝试加载；若重启后仍未加载，说明插件与当前版本不匹配。",
                        UserEnabled = false,
                        CanToggle = false,
                        State = "未加载"
                    });
                }
            }

            return rows;
        }

        private string BuildState(LoadedPlugin plugin)
        {
            if (!_compatService.IsEnabled(plugin.FileName)) return "已停用";

            if (!_compatService.IsRunning || !plugin.Instance.IsInjected) return "等待启动辅助";

            return plugin.Instance.IsEnabled
                ? $"运行中 · pid {plugin.Instance.ProcessId}"
                : "已注入 · 未启用";
        }

        private void OnPluginChecked(object sender, RoutedEventArgs e) => SetPluginEnabled(sender, true);

        private void OnPluginUnchecked(object sender, RoutedEventArgs e) => SetPluginEnabled(sender, false);

        /// <summary>行内开关：只改这一个插件；保存失败时把开关退回去。</summary>
        private void SetPluginEnabled(object sender, bool enabled)
        {
            if (_syncing) return;
            if (_compatService.IsRunning) return;
            if ((sender as FrameworkElement)?.DataContext is not PluginRow row || !row.Loaded) return;

            // 绑定回填也会触发 Checked，状态一致时不再重复保存
            if (_compatService.IsEnabled(row.FileName) == enabled) return;

            if (!_compatService.TrySetEnabled(row.FileName, enabled))
            {
                row.UserEnabled = !enabled;
                MessageDialog.Show(
                    Window.GetWindow(this),
                    "插件",
                    "保存插件开关失败，请检查配置文件是否可写。");
                return;
            }

            if (FindPlugin(row.FileName) is { } plugin)
                row.State = BuildState(plugin);

            row.Message = _compatService.GetMessage(row.FileName);
        }

        private LoadedPlugin? FindPlugin(string fileName)
            => _pluginHost.Plugins.FirstOrDefault(plugin =>
                string.Equals(plugin.FileName, fileName, StringComparison.OrdinalIgnoreCase));

        /// <summary>表格的一行：插件可以是已加载实例，也可以只是目录里的一个 DLL。</summary>
        private sealed class PluginRow : INotifyPropertyChanged
        {
            private bool _userEnabled;
            private string _state = "";
            private string _message = "";

            public bool Loaded { get; init; }

            /// <summary>辅助运行中锁定开关，停止辅助后才允许调整。</summary>
            public bool CanToggle { get; init; }

            public string FileName { get; init; } = "";
            public string Title { get; init; } = "";
            public string Description { get; init; } = "";

            /// <summary>未加载的 DLL 用更淡的图标，避免和可用插件混在一起。</summary>
            public double IconOpacity => Loaded ? 1.0 : 0.45;

            public bool UserEnabled
            {
                get => _userEnabled;
                set
                {
                    if (_userEnabled == value) return;
                    _userEnabled = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UserEnabled)));
                }
            }

            public string State
            {
                get => _state;
                set
                {
                    if (_state == value) return;
                    _state = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(State)));
                }
            }

            public string Message
            {
                get => _message;
                set
                {
                    if (_message == value) return;
                    _message = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Message)));
                }
            }

            public event PropertyChangedEventHandler? PropertyChanged;
        }
    }
}
