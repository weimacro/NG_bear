using NG_bear.core.Platform;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

namespace NG_bear.core.Plugins
{
    /// <summary>从插件目录加载的一个兼容插件。</summary>
    public sealed class LoadedPlugin
    {
        public LoadedPlugin(string filePath, IInputCompatPlugin instance)
        {
            FilePath = filePath;
            Instance = instance;
        }

        /// <summary>插件 DLL 的完整路径。</summary>
        public string FilePath { get; }

        /// <summary>插件 DLL 的文件名（含扩展名），插件开关按它持久化。</summary>
        public string FileName => Path.GetFileName(FilePath);

        public IInputCompatPlugin Instance { get; }

        /// <summary>界面显示名：插件未提供时退回文件名。</summary>
        public string DisplayName => string.IsNullOrWhiteSpace(Instance.DisplayName)
            ? Path.GetFileNameWithoutExtension(FileName)
            : Instance.DisplayName;

        /// <summary>插件自述的能力说明。</summary>
        public string Description => Instance.Description;
    }

    /// <summary>
    /// 从 plugins 目录批量加载可选插件。
    ///
    /// 主程序自身不注入、不接触游戏进程；这里只做普通的托管程序集加载。
    /// 搜索顺序：
    ///   1. 程序目录旁的 plugins（便携部署 / 开发构建，便于覆盖调试）
    ///   2. %AppData%\NG_bear\plugins（用户安装位置，Debug 与 Release 共用一份）
    /// 插件 DLL 直接放在 plugins 目录下即可，不再套子文件夹。
    /// 同名 DLL 以先搜到的为准，避免同一个插件被加载两次。
    /// </summary>
    public sealed class PluginHost
    {
        private readonly List<string> _searchDirectories = new();

        static PluginHost()
        {
            // 插件编译时引用的是某个版本的 NG_bear；主程序升级版本号后，
            // 旧插件仍按程序集名解析到当前宿主，避免因版本号不一致导致整个插件加载失败。
            AssemblyLoadContext.Default.Resolving += ResolveHostAssembly;
        }

        private static Assembly? ResolveHostAssembly(AssemblyLoadContext context, AssemblyName name)
        {
            Assembly host = typeof(PluginHost).Assembly;
            return string.Equals(name.Name, host.GetName().Name, StringComparison.OrdinalIgnoreCase)
                ? host
                : null;
        }

        public PluginHost()
        {
            InstallDirectory = AppPaths.Current.PluginsDirectory;
            _searchDirectories.Add(Path.Combine(AppContext.BaseDirectory, "plugins"));
            _searchDirectories.Add(InstallDirectory);

            Plugins = Load();
        }

        /// <summary>已成功实例化的全部插件，按搜索目录与文件名顺序排列。</summary>
        public IReadOnlyList<LoadedPlugin> Plugins { get; }

        /// <summary>实际扫描过的插件目录（可能尚不存在）。</summary>
        public IReadOnlyList<string> SearchDirectories => _searchDirectories;

        /// <summary>是否存在任一插件目录；插件页是否出现在导航里由它决定。</summary>
        public bool HasPluginDirectory => _searchDirectories.Any(Directory.Exists);

        /// <summary>
        /// 推荐给用户的插件安装目录。插件包解压到这里即可，不随构建输出目录变动。
        /// </summary>
        public string InstallDirectory { get; }

        private List<LoadedPlugin> Load()
        {
            var plugins = new List<LoadedPlugin>();

            // 同名 DLL 只认第一份：程序目录优先，便于开发时覆盖调试
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string root in _searchDirectories)
            {
                if (!Directory.Exists(root)) continue;

                foreach (string file in Directory.GetFiles(root, "*.dll", SearchOption.TopDirectoryOnly))
                {
                    if (!seen.Add(Path.GetFileName(file))) continue;

                    try
                    {
                        Assembly assembly = Assembly.LoadFrom(file);

                        foreach (Type type in GetLoadableTypes(assembly))
                        {
                            if (type.IsAbstract || type.IsInterface ||
                                !typeof(IInputCompatPlugin).IsAssignableFrom(type))
                            {
                                continue;
                            }

                            if (Activator.CreateInstance(type) is IInputCompatPlugin plugin)
                            {
                                plugins.Add(new LoadedPlugin(file, plugin));
                                break;
                            }
                        }
                    }
                    catch (BadImageFormatException)
                    {
                        // 插件目录里可能同时放着 native DLL，直接跳过
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[PluginHost] 插件加载失败（{file}）：{ex.Message}");
                    }
                }
            }

            return plugins;
        }

        /// <summary>程序集里只要有一个类型加载失败，也不影响其余插件继续识别。</summary>
        private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                return ex.Types.Where(type => type != null).Select(type => type!);
            }
        }
    }
}
