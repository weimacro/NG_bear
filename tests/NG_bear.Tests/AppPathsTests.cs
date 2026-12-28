using NG_bear.core.Platform;
using System;
using System.IO;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 配置中心：目录分层与旧版根目录配置的迁移规则。
    /// 迁移直接搬用户的真实数据，必须锁住「不覆盖、不删除、失败不阻断启动」。
    /// </summary>
    public class AppPathsTests : IDisposable
    {
        private readonly string _root = Path.Combine(
            Path.GetTempPath(), "ngbear_paths_" + Guid.NewGuid().ToString("N"));

        public AppPathsTests() => Directory.CreateDirectory(_root);

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); }
            catch { /* 测试清理失败不影响断言 */ }
        }

        private string Legacy(string name) => Path.Combine(_root, name);

        [Fact]
        public void EnsureDirectories_CreatesLayeredFolders()
        {
            var paths = new AppPaths(_root);
            paths.EnsureDirectories();

            Assert.True(Directory.Exists(paths.ConfigDirectory));
            Assert.True(Directory.Exists(paths.DataDirectory));
            Assert.True(Directory.Exists(paths.LogsDirectory));
            Assert.True(Directory.Exists(paths.DebugDirectory));
            Assert.True(Directory.Exists(paths.PluginsDirectory));
            Assert.True(Directory.Exists(paths.IconsDirectory));
        }

        [Fact]
        public void MigrateLegacyLayout_MovesConfigAndDataFiles()
        {
            // 旧版：配置文件全部堆在根目录
            var legacyFiles = new[]
            {
                "accounts.json",
                "waypoint_paths.json",
                "hotkeys.json",
                "capture_settings.json",
                "overlay_layout.json",
                "realtime_tasks.json",
                "notification_duration.txt",
                "plugin_enabled.txt",
            };

            foreach (string name in legacyFiles)
                File.WriteAllText(Legacy(name), name);

            var paths = new AppPaths(_root);
            var notes = paths.MigrateLegacyLayout();

            Assert.Equal(legacyFiles.Length, notes.Count);

            // 两个业务数据 → data\，其余配置 → config\
            Assert.Equal("accounts.json", File.ReadAllText(paths.AccountsFile));
            Assert.Equal("waypoint_paths.json", File.ReadAllText(paths.WaypointPathsFile));
            Assert.Equal("hotkeys.json", File.ReadAllText(paths.HotkeysFile));
            Assert.Equal("capture_settings.json", File.ReadAllText(paths.CaptureSettingsFile));
            Assert.Equal("overlay_layout.json", File.ReadAllText(paths.OverlayLayoutFile));
            Assert.Equal("realtime_tasks.json", File.ReadAllText(paths.RealtimeTasksFile));
            Assert.Equal("notification_duration.txt", File.ReadAllText(paths.NotificationDurationFile));
            Assert.Equal("plugin_enabled.txt", File.ReadAllText(paths.PluginEnabledFile));

            // 根目录不再残留旧文件
            foreach (string name in legacyFiles)
                Assert.False(File.Exists(Legacy(name)), name);
        }

        [Fact]
        public void MigrateLegacyLayout_KeepsBothWhenTargetExists()
        {
            // 新旧同时存在：新位置是当前数据，旧文件保留，避免任何一边被覆盖
            File.WriteAllText(Legacy("hotkeys.json"), "legacy");
            var paths = new AppPaths(_root);
            paths.EnsureDirectories();
            File.WriteAllText(paths.HotkeysFile, "current");

            var notes = paths.MigrateLegacyLayout();

            Assert.Contains(notes, note => note.Contains("保留"));
            Assert.Equal("current", File.ReadAllText(paths.HotkeysFile));
            Assert.Equal("legacy", File.ReadAllText(Legacy("hotkeys.json")));
        }

        [Fact]
        public void MigrateLegacyLayout_IsNoOpWhenNothingToMigrate()
        {
            var paths = new AppPaths(_root);

            Assert.Empty(paths.MigrateLegacyLayout());
            Assert.True(Directory.Exists(paths.ConfigDirectory));
            Assert.True(Directory.Exists(paths.DataDirectory));
        }
    }
}
