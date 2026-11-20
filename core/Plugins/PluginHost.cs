using System;
using System.IO;
using System.Reflection;

namespace NG_bear.core.Plugins
{
    /// <summary>
    /// 从 plugins 目录按需加载可选插件。
    ///
    /// 主程序自身不注入、不接触游戏进程；这里只做普通的托管程序集加载。
    /// 搜索顺序：
    ///   1. 程序目录旁的 plugins（便携部署 / 开发构建，便于覆盖调试）
    ///   2. %AppData%\NG_bear\plugins（用户安装位置，Debug 与 Release 共用一份）
    /// 插件 DLL 直接放在 plugins 目录下即可，不再套子文件夹。
    /// 两处都没有可用程序集时 InputCompat 为 null，界面上的后台兼容入口自动隐藏。
    /// </summary>
    public sealed class PluginHost
    {
        public IInputCompatPlugin? InputCompat { get; }
        public string Status { get; }

        /// <summary>已加载插件的 DLL 路径；未加载时为 null。</summary>
        public string? PluginFile { get; }

        /// <summary>
        /// 推荐给用户的插件安装目录。插件包解压到这里即可，不随构建输出目录变动。
        /// </summary>
        public string InstallDirectory { get; }

        public PluginHost()
        {
            InstallDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "NG_bear",
                "plugins");

            string[] roots =
            {
                Path.Combine(AppContext.BaseDirectory, "plugins"),
                InstallDirectory,
            };

            string? lastError = null;

            foreach (string root in roots)
            {
                if (!Directory.Exists(root))
                    continue;

                foreach (string file in Directory.GetFiles(root, "*.dll", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        Assembly assembly = Assembly.LoadFrom(file);
                        foreach (Type type in assembly.GetTypes())
                        {
                            if (type.IsAbstract || !typeof(IInputCompatPlugin).IsAssignableFrom(type))
                                continue;

                            InputCompat = (IInputCompatPlugin)Activator.CreateInstance(type)!;
                            PluginFile = file;
                            Status = $"已加载插件：{InputCompat.DisplayName}";
                            return;
                        }
                    }
                    catch (BadImageFormatException)
                    {
                        // 插件目录里可能同时放着 native DLL，直接跳过
                    }
                    catch (Exception ex)
                    {
                        lastError = $"插件加载失败：{ex.Message}";
                    }
                }
            }

            Status = lastError ?? "未安装可选插件";
        }
    }
}
