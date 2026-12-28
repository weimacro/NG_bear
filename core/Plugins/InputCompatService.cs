using NG_bear.core.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using static NG_bear.core.Platform.NativeMethods;

namespace NG_bear.core.Plugins
{
    /// <summary>
    /// 插件运行入口：每个插件单独开关，启动辅助时逐个注入，停止辅助时全部关闭。
    ///
    /// 不做常驻轮询：只在「挂载辅助」时，针对当前已进入游戏的窗口注入一次；
    /// 停止辅助或退出程序时关闭拦截。主程序自身仍然不含任何注入代码。
    /// 开关状态由 PluginStateStore 按插件 DLL 文件名保存。
    /// </summary>
    public sealed class InputCompatService
    {
        private readonly PluginHost _pluginHost;
        private readonly PluginStateStore _states;
        private readonly ILogService _logService;

        // 每个插件最近一次状态文案，插件页用 ToolTip 展示失败原因
        private readonly Dictionary<string, string> _messages = new(StringComparer.OrdinalIgnoreCase);

        public InputCompatService(
            PluginHost pluginHost,
            ILogService logService,
            string statePath,
            string legacyStatePath)
        {
            _pluginHost = pluginHost;
            _logService = logService;

            // 旧版总开关只作为默认值：没有 plugin_states.json 时沿用它的开关意图
            _states = new PluginStateStore(statePath, logService, ReadLegacyDefault(legacyStatePath));
        }

        /// <summary>任一插件状态变化（开关、注入结果）时触发，插件页刷新用。</summary>
        public event Action? Changed;

        /// <summary>某个插件是否由用户启用；没有配置时按旧版总开关的默认值。</summary>
        public bool IsEnabled(string fileName) => _states.IsEnabled(fileName);

        /// <summary>某个插件最近一次状态文案；插件页用 ToolTip 展示。</summary>
        public string GetMessage(string fileName)
            => _messages.TryGetValue(fileName, out string? message) ? message : "";

        /// <summary>
        /// 插件页的行内开关：保存该插件自己的状态。
        /// 关闭时立即停掉已经注入的拦截；开启只影响下次启动辅助。
        /// </summary>
        public bool TrySetEnabled(string fileName, bool enabled)
        {
            if (!_states.TrySetEnabled(fileName, enabled)) return false;

            LoadedPlugin? plugin = Find(fileName);
            if (!enabled && plugin?.Instance.IsInjected == true)
                plugin.Instance.SetEnabled(false);

            SetMessage(fileName, enabled ? "已启用：下次启动辅助时注入" : "已停用");
            Changed?.Invoke();
            return true;
        }

        /// <summary>
        /// 功能启动时调用一次：逐个处理启用的插件，只针对传入的那一个游戏窗口。
        /// </summary>
        public void InjectForGame(IntPtr gameHwnd)
        {
            if (_pluginHost.Plugins.Count == 0) return;

            foreach (LoadedPlugin plugin in _pluginHost.Plugins)
            {
                if (!IsEnabled(plugin.FileName))
                {
                    SetMessage(plugin.FileName, "插件已停用");
                    continue;
                }

                InjectOne(plugin, gameHwnd);
            }

            Changed?.Invoke();
        }

        /// <summary>停止辅助 / 退出程序时关闭全部拦截，游戏立即恢复原生行为。</summary>
        public void Disable()
        {
            bool changed = false;

            foreach (LoadedPlugin plugin in _pluginHost.Plugins)
            {
                if (!plugin.Instance.IsInjected) continue;

                plugin.Instance.SetEnabled(false);
                SetMessage(plugin.FileName, "已停用");
                changed = true;
            }

            if (changed) Changed?.Invoke();
        }

        private void InjectOne(LoadedPlugin plugin, IntPtr gameHwnd)
        {
            IInputCompatPlugin instance = plugin.Instance;

            if (gameHwnd == IntPtr.Zero)
            {
                SetMessage(plugin.FileName, "未找到游戏窗口，后台兼容未启用");
                return;
            }

            GetWindowThreadProcessId(gameHwnd, out uint pid);
            if (pid == 0)
            {
                SetMessage(plugin.FileName, "无法获取游戏进程 ID");
                return;
            }

            // 同一进程已注入过就不再重复注入，避免重设开关事件
            if (instance.IsInjected && instance.ProcessId == (int)pid)
            {
                if (!instance.IsEnabled)
                    instance.SetEnabled(true);
                SetMessage(plugin.FileName, $"已注入并启用 · pid {pid}");
                return;
            }

            if (!instance.Inject(gameHwnd))
            {
                SetMessage(plugin.FileName, instance.LastMessage);
                return;
            }

            if (!instance.SetEnabled(true))
            {
                SetMessage(plugin.FileName, instance.LastMessage);
                return;
            }

            _logService.Info("后台兼容", $"{plugin.DisplayName} 已注入并启用：pid {pid}");
            SetMessage(plugin.FileName, $"已注入并启用 · pid {pid}");
        }

        private LoadedPlugin? Find(string fileName)
            => _pluginHost.Plugins.FirstOrDefault(plugin =>
                string.Equals(plugin.FileName, fileName, StringComparison.OrdinalIgnoreCase));

        private void SetMessage(string fileName, string message)
        {
            string text = string.IsNullOrWhiteSpace(message) ? "操作失败" : message.Trim();
            if (_messages.TryGetValue(fileName, out string? previous) && previous == text) return;

            _messages[fileName] = text;
        }

        /// <summary>旧版 plugin_enabled.txt：不存在或不是 0 都按启用处理，保持原有默认行为。</summary>
        private static bool ReadLegacyDefault(string path)
        {
            try
            {
                return !File.Exists(path) || File.ReadAllText(path).Trim() != "0";
            }
            catch
            {
                return true;
            }
        }
    }
}
