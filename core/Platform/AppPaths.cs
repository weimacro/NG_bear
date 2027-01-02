using System;
using System.Collections.Generic;
using System.IO;

namespace NG_bear.core.Platform
{
    /// <summary>
    /// 配置与数据目录的唯一入口（配置中心）。
    ///
    /// 目录分层（%AppData%\NG_bear）：
    ///   config\  用户可改的配置（热键、截图、布局、实时开关、提示时长、插件开关）
    ///   data\    业务数据（账号、标点路径）
    ///   logs\    按日期 × 分类的日志
    ///   debug\   识别失败 / 控制台截图
    ///   plugins\ 可选插件
    ///   icons\   用户上传的标点图标
    ///   scripts\ 用户脚本（一份脚本一个 JSON）
    ///   templates\ 脚本引用的自定义模板图
    ///
    /// 所有模块只从这里取路径，不再各自拼接 %AppData%；旧版散落在根目录的配置文件
    /// 由 <see cref="MigrateLegacyLayout"/> 在启动时无损迁移到 config\ / data\。
    /// </summary>
    public sealed class AppPaths
    {
        private const string FolderName = "NG_bear";
        private const string ConfigFolderName = "config";
        private const string DataFolderName = "data";
        private const string LogsFolderName = "logs";
        private const string DebugFolderName = "debug";
        private const string PluginsFolderName = "plugins";
        private const string IconsFolderName = "icons";
        private const string ScriptsFolderName = "scripts";
        private const string TemplatesFolderName = "templates";

        /// <summary>程序实际使用的目录配置（%AppData%\NG_bear）。</summary>
        public static AppPaths Current { get; } = new(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            FolderName));

        /// <summary>以指定根目录构造，测试可以指向临时目录。</summary>
        public AppPaths(string root)
        {
            if (string.IsNullOrWhiteSpace(root))
                throw new ArgumentException("配置根目录不能为空", nameof(root));

            Root = root;
        }

        public string Root { get; }

        public string ConfigDirectory => Path.Combine(Root, ConfigFolderName);
        public string DataDirectory => Path.Combine(Root, DataFolderName);
        public string LogsDirectory => Path.Combine(Root, LogsFolderName);
        public string DebugDirectory => Path.Combine(Root, DebugFolderName);
        public string PluginsDirectory => Path.Combine(Root, PluginsFolderName);
        public string IconsDirectory => Path.Combine(Root, IconsFolderName);

        /// <summary>用户脚本目录：一份脚本一个 JSON 文件。</summary>
        public string ScriptsDirectory => Path.Combine(Root, ScriptsFolderName);

        /// <summary>用户模板目录：脚本里引用的自定义模板图。</summary>
        public string TemplatesDirectory => Path.Combine(Root, TemplatesFolderName);

        // ===== config\ =====
        public string HotkeysFile => Path.Combine(ConfigDirectory, "hotkeys.json");
        public string CaptureSettingsFile => Path.Combine(ConfigDirectory, "capture_settings.json");
        /// <summary>启动页「同时启动游戏」设置：开关、游戏 exe 路径、自动关闭公告。</summary>
        public string GameLaunchFile => Path.Combine(ConfigDirectory, "game_launch.json");
        public string OverlayLayoutFile => Path.Combine(ConfigDirectory, "overlay_layout.json");
        public string RealtimeTasksFile => Path.Combine(ConfigDirectory, "realtime_tasks.json");

        /// <summary>半自动钓鱼的时序参数（上钩 / 收杆超时），与实时功能开关分开存放。</summary>
        public string SemiAutoFishingFile => Path.Combine(ConfigDirectory, "semi_auto_fishing.json");

        /// <summary>物品识别参数（识别速度 / 自动识别），实时触发页「物品识别」展开面板使用。</summary>
        public string InventoryRecognitionFile => Path.Combine(ConfigDirectory, "inventory_recognition.json");

        /// <summary>物品追踪需求清单（需要的材料 + 数量），HUD 控制台追踪页维护。</summary>
        public string ItemTrackingFile => Path.Combine(ConfigDirectory, "item_tracking.json");

        public string NotificationDurationFile => Path.Combine(ConfigDirectory, "notification_duration.txt");

        /// <summary>每个插件各自的启用状态，键是插件 DLL 文件名。</summary>
        public string PluginStatesFile => Path.Combine(ConfigDirectory, "plugin_states.json");

        /// <summary>旧版插件总开关，只用于新配置不存在时的默认值迁移。</summary>
        public string PluginEnabledFile => Path.Combine(ConfigDirectory, "plugin_enabled.txt");

        // ===== data\ =====
        public string AccountsFile => Path.Combine(DataDirectory, "accounts.json");
        public string WaypointPathsFile => Path.Combine(DataDirectory, "waypoint_paths.json");

        /// <summary>物品账本：背包 / 储物箱最近一次识别结果汇总后的物品清单。</summary>
        public string InventoryLedgerFile => Path.Combine(DataDirectory, "inventory_ledger.json");

        /// <summary>建齐所有目录；可在任意阶段重复调用。</summary>
        public void EnsureDirectories()
        {
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(ConfigDirectory);
            Directory.CreateDirectory(DataDirectory);
            Directory.CreateDirectory(LogsDirectory);
            Directory.CreateDirectory(DebugDirectory);
            Directory.CreateDirectory(PluginsDirectory);
            Directory.CreateDirectory(IconsDirectory);
            Directory.CreateDirectory(ScriptsDirectory);
            Directory.CreateDirectory(TemplatesDirectory);
        }

        /// <summary>
        /// 把旧版直接放在 %AppData%\NG_bear 根目录的配置文件搬进 config\ / data\。
        /// 规则：
        ///   · 只搬文件，不删除、不覆盖任何已有数据；
        ///   · 新位置已有同名文件时保留新文件，旧文件原地不动并返回提示；
        ///   · 单个文件失败只记录提示，不影响其它文件，也不影响程序启动。
        /// 必须在任何仓储 / 服务读取配置之前调用（见 App 构造函数）。
        /// </summary>
        public IReadOnlyList<string> MigrateLegacyLayout()
        {
            EnsureDirectories();

            var notes = new List<string>();

            MigrateLegacyFile(notes, "accounts.json", AccountsFile);
            MigrateLegacyFile(notes, "waypoint_paths.json", WaypointPathsFile);
            MigrateLegacyFile(notes, "hotkeys.json", HotkeysFile);
            MigrateLegacyFile(notes, "capture_settings.json", CaptureSettingsFile);
            MigrateLegacyFile(notes, "overlay_layout.json", OverlayLayoutFile);
            MigrateLegacyFile(notes, "realtime_tasks.json", RealtimeTasksFile);
            MigrateLegacyFile(notes, "notification_duration.txt", NotificationDurationFile);
            MigrateLegacyFile(notes, "plugin_enabled.txt", PluginEnabledFile);

            return notes;
        }

        private void MigrateLegacyFile(List<string> notes, string fileName, string targetPath)
        {
            string legacyPath = Path.Combine(Root, fileName);

            try
            {
                if (!File.Exists(legacyPath)) return;

                if (File.Exists(targetPath))
                {
                    notes.Add($"新旧配置同时存在，保留 {RelativeToRoot(targetPath)}，旧文件未动：{fileName}");
                    return;
                }

                File.Move(legacyPath, targetPath);
                notes.Add($"已迁移旧配置 {fileName} → {RelativeToRoot(targetPath)}");
            }
            catch (Exception ex)
            {
                notes.Add($"迁移旧配置 {fileName} 失败：{ex.Message}");
            }
        }

        private string RelativeToRoot(string path)
            => Path.GetRelativePath(Root, path);
    }
}
