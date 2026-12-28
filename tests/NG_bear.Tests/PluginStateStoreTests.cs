using NG_bear.core.Logging;
using NG_bear.core.Plugins;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 每插件开关：默认启用、按文件名持久化、旧版总开关作为默认值、损坏文件回退。
    /// </summary>
    public class PluginStateStoreTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _path;
        private readonly FakeLogService _log = new();

        public PluginStateStoreTests()
        {
            _directory = Path.Combine(
                Path.GetTempPath(), "ng_bear_plugin_tests_" + Guid.NewGuid().ToString("N"));
            _path = Path.Combine(_directory, "plugin_states.json");
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_directory))
                    Directory.Delete(_directory, recursive: true);
            }
            catch
            {
                // 临时目录清理失败不影响测试结论
            }
        }

        [Fact]
        public void MissingFile_DefaultsToEnabled()
        {
            var store = new PluginStateStore(_path, _log);

            Assert.True(store.IsEnabled("compat.dll"));
        }

        [Fact]
        public void LegacyDisabledDefault_AppliesToPluginsWithoutRecord()
        {
            var store = new PluginStateStore(_path, _log, defaultEnabled: false);

            Assert.False(store.IsEnabled("compat.dll"));
        }

        [Fact]
        public void TrySetEnabled_PersistsByFileNameAcrossInstances()
        {
            var store = new PluginStateStore(_path, _log);
            Assert.True(store.TrySetEnabled("compat.dll", false));

            var reloaded = new PluginStateStore(_path, _log);

            Assert.False(reloaded.IsEnabled("compat.dll"));
            Assert.True(reloaded.IsEnabled("other.dll"));
            Assert.Contains("\"compat.dll\"", File.ReadAllText(_path));
        }

        [Fact]
        public void CorruptFile_FallsBackToDefaultAndQuarantines()
        {
            Directory.CreateDirectory(_directory);
            File.WriteAllText(_path, "{ this is not json");

            var store = new PluginStateStore(_path, _log);

            Assert.True(store.IsEnabled("compat.dll"));
            Assert.NotEmpty(Directory.GetFiles(_directory, "plugin_states.json.corrupt-*"));
            Assert.Contains(_log.Entries, e => e.Level == LogLevel.Warning);
        }

        private sealed class FakeLogService : ILogService
        {
            public ObservableCollection<LogEntry> Logs { get; } = new();

            public List<(LogLevel Level, string Module, string Message)> Entries { get; } = new();

            public event Action? LogAdded;

            public void Log(LogLevel level, string module, string message)
            {
                Entries.Add((level, module, message));
                LogAdded?.Invoke();
            }

            public void Info(string module, string message) => Log(LogLevel.Info, module, message);

            public void Action(string module, string message) => Log(LogLevel.Action, module, message);

            public void Warning(string module, string message) => Log(LogLevel.Warning, module, message);

            public void Error(string module, string message) => Log(LogLevel.Error, module, message);

            public void Detail(string module, string message) => Log(LogLevel.Detail, module, message);
        }
    }
}
