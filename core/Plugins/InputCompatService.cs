using NG_bear.core.Logging;
using System;
using System.IO;
using System.Runtime.InteropServices;
using static NG_bear.core.Platform.NativeMethods;

namespace NG_bear.core.Plugins
{
    /// <summary>
    /// 插件已安装时的后台兼容入口。
    ///
    /// 不做常驻轮询：只在「启动游戏并挂载辅助」时，针对本次启动的那一个游戏窗口注入一次；
    /// 停止辅助或退出程序时关闭拦截。主程序自身仍然不含任何注入代码。
    ///
    /// 用户可以在插件页里总开关这个能力；开关状态存到 %AppData%\NG_bear\plugin_enabled.txt。
    /// </summary>
    public sealed class InputCompatService
    {
        private readonly IInputCompatPlugin? _plugin;
        private readonly ILogService _logService;
        private readonly string _statePath;

        private string _lastStatus = "";

        public InputCompatService(PluginHost pluginHost, ILogService logService, string statePath)
        {
            _plugin = pluginHost.InputCompat;
            _logService = logService;
            _statePath = statePath;

            // 默认开启：没有状态文件的老用户保持原有行为
            UserEnabled = true;
            try
            {
                if (File.Exists(_statePath))
                    UserEnabled = File.ReadAllText(_statePath).Trim() != "0";
            }
            catch
            {
                // 状态文件损坏时按默认开启处理，不影响界面
            }
        }


        /// <summary>用户在插件页里的总开关。</summary>
        public bool UserEnabled { get; private set; }

        /// <summary>当前状态文案，插件页打开时用来回填。</summary>
        public string LastStatus => _lastStatus;

        /// <summary>状态变化回调，用于更新插件页的状态行。</summary>
        public event Action<string>? StatusChanged;

        /// <summary>插件页的总开关：关闭后不再注入，并立即停止已有的拦截。</summary>
        public void SetUserEnabled(bool enabled)
        {
            UserEnabled = enabled;
            try
            {
                File.WriteAllText(_statePath, enabled ? "1" : "0");
            }
            catch
            {
                // 写状态失败只影响下次启动的默认值，不打断当前操作
            }

            if (!enabled)
            {
                // 开关不负责运行中注入 / 卸载：已注入的立即关闭拦截，其余情况只影响下次启动
                if (_plugin != null && _plugin.IsInjected)
                    Disable();
                else
                    Report("已关闭：下次启动辅助时不再注入");
            }
            else
            {
                Report("已开启：下次启动辅助时注入");
            }
        }

        /// <summary>
        /// 功能启动时调用一次：只处理传入的那一个游戏窗口，注入后立即启用 Hook。
        /// </summary>
        public void InjectForGame(IntPtr gameHwnd)
        {
            if (_plugin == null) return;

            if (!UserEnabled)
            {
                Report("插件已停用");
                return;
            }

            if (gameHwnd == IntPtr.Zero)
            {
                Report("未找到游戏窗口，后台兼容未启用");
                return;
            }

            GetWindowThreadProcessId(gameHwnd, out uint pid);
            if (pid == 0)
            {
                Report("无法获取游戏进程 ID");
                return;
            }

            // 同一进程已注入过就不再重复注入，避免重设开关事件
            if (_plugin.IsInjected && _plugin.ProcessId == (int)pid)
            {
                if (!_plugin.IsEnabled)
                    _plugin.SetEnabled(true);
                Report($"已注入并启用 · pid {pid}");
                return;
            }

            if (!_plugin.Inject(gameHwnd))
            {
                Report(_plugin.LastMessage);
                return;
            }

            if (!_plugin.SetEnabled(true))
            {
                Report(_plugin.LastMessage);
                return;
            }

            _logService.Info("后台兼容", $"已注入并启用：pid {pid}");
            Report($"已注入并启用 · pid {pid}");
        }

        /// <summary>停止辅助 / 退出程序时关闭拦截，游戏立即恢复原生行为。</summary>
        public void Disable()
        {
            if (_plugin == null || !_plugin.IsInjected) return;
            _plugin.SetEnabled(false);
            Report("已停用");
        }

        private void Report(string status)
        {
            if (status == _lastStatus) return;
            _lastStatus = status;
            StatusChanged?.Invoke(status);
        }
    }
}
