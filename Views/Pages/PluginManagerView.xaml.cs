using NG_bear.core.Plugins;
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace NG_bear.Views.Pages
{
    /// <summary>
    /// 插件页：管理是否启用可选插件，并列出 %AppData%\NG_bear\plugins 里已加入的 DLL。
    /// 页面只在插件目录存在时才会被导航栏暴露，主程序本身仍然零注入。
    /// </summary>
    public partial class PluginManagerView : UserControl
    {
        private readonly PluginHost _pluginHost;
        private readonly InputCompatService _compatService;
        private bool _initializing;

        public PluginManagerView(PluginHost pluginHost, InputCompatService compatService)
        {
            _pluginHost = pluginHost;
            _compatService = compatService;

            InitializeComponent();

            _initializing = true;
            EnableToggle.IsChecked = compatService.UserEnabled;
            _initializing = false;

            StatusText.Text = string.IsNullOrWhiteSpace(compatService.LastStatus)
                ? (compatService.UserEnabled ? "已开启：下次启动辅助时注入" : "已关闭：下次启动辅助时不再注入")
                : compatService.LastStatus;

            compatService.StatusChanged += OnStatusChanged;
            LoadPluginList();
        }

        private void OnStatusChanged(string status)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => StatusText.Text = status));
                return;
            }

            StatusText.Text = status;
        }

        private void OnEnableChecked(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            _compatService.SetUserEnabled(true);
            LoadPluginList();
        }

        private void OnEnableUnchecked(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            _compatService.SetUserEnabled(false);
            LoadPluginList();
        }

        /// <summary>列出插件目录里的所有 DLL；能加载的那一个显示插件自述的能力。</summary>
        private void LoadPluginList()
        {
            string dir = _pluginHost.InstallDirectory;
            List<PluginItem> items = new();

            if (Directory.Exists(dir))
            {
                foreach (string file in Directory.GetFiles(dir, "*.dll", SearchOption.TopDirectoryOnly))
                {
                    bool loaded = _pluginHost.PluginFile != null
                        && string.Equals(_pluginHost.PluginFile, file, StringComparison.OrdinalIgnoreCase);

                    items.Add(new PluginItem
                    {
                        Title = loaded
                            ? _pluginHost.InputCompat!.DisplayName
                            : Path.GetFileNameWithoutExtension(file),
                        Subtitle = loaded
                            ? _pluginHost.InputCompat!.Description
                            : "重启助手后才会尝试加载；若重启后仍显示未识别，说明插件与当前版本不匹配",
                        FileName = Path.GetFileName(file),
                        State = loaded
                            ? (_compatService.UserEnabled ? "已启用" : "已停用")
                            : "未加载"
                    });
                }
            }

            PluginList.ItemsSource = items;
            EmptyHint.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private sealed class PluginItem
        {
            public string Title { get; set; } = "";
            public string Subtitle { get; set; } = "";
            public string FileName { get; set; } = "";
            public string State { get; set; } = "";
        }
    }
}
