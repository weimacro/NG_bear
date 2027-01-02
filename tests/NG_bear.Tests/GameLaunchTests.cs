using NG_bear.core.Launch;
using System;
using System.IO;
using Xunit;

namespace NG_bear.Tests
{
    public class GameLaunchTests : IDisposable
    {
        private readonly string _dir;

        public GameLaunchTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "ng_bear_launch_tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch { /* 忽略 */ }
        }

        [Fact]
        public void NormalizeCandidate_AcceptsExeOrInstallDirectory()
        {
            string binDir = Path.Combine(_dir, "netcraft", "bin");
            Directory.CreateDirectory(binDir);
            string exe = Path.Combine(binDir, "netcraft.exe");
            File.WriteAllBytes(exe, Array.Empty<byte>());

            Assert.Equal(Path.GetFullPath(exe), GameLocator.NormalizeCandidate(exe));
            Assert.Equal(Path.GetFullPath(exe), GameLocator.NormalizeCandidate(Path.Combine(_dir, "netcraft")));
            Assert.Equal(Path.GetFullPath(exe), GameLocator.NormalizeCandidate(binDir));
            Assert.Equal(Path.GetFullPath(exe), GameLocator.Detect(exe));
            Assert.Null(GameLocator.NormalizeCandidate(Path.Combine(_dir, "missing")));
            Assert.Null(GameLocator.NormalizeCandidate(""));
        }

        [Fact]
        public void Settings_PersistLaunchSwitchPathAndAutoClose()
        {
            string binDir = Path.Combine(_dir, "Games", "netcraft", "bin");
            Directory.CreateDirectory(binDir);
            string exe = Path.Combine(binDir, "netcraft.exe");
            File.WriteAllBytes(exe, Array.Empty<byte>());
            string settingsPath = Path.Combine(_dir, "game_launch.json");

            var settings = new GameLaunchSettings(settingsPath);
            settings.SetGameExePath(exe);
            settings.SetLaunchWithGame(true);
            settings.SetAutoCloseAnnouncement(true);

            var reloaded = new GameLaunchSettings(settingsPath);
            Assert.True(reloaded.LaunchWithGame);
            Assert.True(reloaded.AutoCloseAnnouncement);
            Assert.Equal(Path.GetFullPath(exe), reloaded.GameExePath);
            Assert.Equal(Path.GetFullPath(exe), reloaded.ResolveGameExePath());
        }
    }
}
