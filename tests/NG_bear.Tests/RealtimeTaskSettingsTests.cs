using NG_bear.core.Automation;
using NG_bear.core.Logging;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 实时功能启用配置：默认关闭、立即持久化、损坏文件回退、保存失败回滚。
    /// 这些行为保证「用户开关」不会因为辅助停止或任务结束被改写。
    /// </summary>
    public class RealtimeTaskSettingsTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _path;
        private readonly FakeLogService _log = new();

        public RealtimeTaskSettingsTests()
        {
            _directory = Path.Combine(
                Path.GetTempPath(), "ng_bear_tests_" + Guid.NewGuid().ToString("N"));
            _path = Path.Combine(_directory, "realtime_tasks.json");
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
        public void MissingFile_DefaultsToDisabled()
        {
            var settings = new RealtimeTaskSettings(_path, _log);

            Assert.False(settings.IsEnabled(RealtimeTaskSettings.SemiAutoFishing));
        }

        [Fact]
        public void TrySetEnabled_PersistsAcrossInstances()
        {
            var settings = new RealtimeTaskSettings(_path, _log);
            Assert.True(settings.TrySetEnabled(RealtimeTaskSettings.SemiAutoFishing, true));

            var reloaded = new RealtimeTaskSettings(_path, _log);

            Assert.True(reloaded.IsEnabled(RealtimeTaskSettings.SemiAutoFishing));
            Assert.Contains("\"semi_auto_fishing\"", File.ReadAllText(_path));
        }

        [Fact]
        public void DisableAfterEnable_PersistsFalse()
        {
            var settings = new RealtimeTaskSettings(_path, _log);
            settings.TrySetEnabled(RealtimeTaskSettings.SemiAutoFishing, true);
            settings.TrySetEnabled(RealtimeTaskSettings.SemiAutoFishing, false);

            var reloaded = new RealtimeTaskSettings(_path, _log);

            Assert.False(reloaded.IsEnabled(RealtimeTaskSettings.SemiAutoFishing));
        }

        [Fact]
        public void CorruptFile_FallsBackToDefaultsAndQuarantines()
        {
            Directory.CreateDirectory(_directory);
            File.WriteAllText(_path, "{ this is not json");

            var settings = new RealtimeTaskSettings(_path, _log);

            Assert.False(settings.IsEnabled(RealtimeTaskSettings.SemiAutoFishing));
            Assert.NotEmpty(Directory.GetFiles(_directory, "realtime_tasks.json.corrupt-*"));
            Assert.Contains(_log.Entries, e => e.Level == LogLevel.Warning);
        }

        [Fact]
        public void SaveFailure_RollsBackAndReturnsFalse()
        {
            Directory.CreateDirectory(_directory);
            string blocker = Path.Combine(_directory, "blocker");
            File.WriteAllText(blocker, "x");

            var settings = new RealtimeTaskSettings(
                Path.Combine(blocker, "realtime_tasks.json"), _log);

            bool saved = settings.TrySetEnabled(RealtimeTaskSettings.SemiAutoFishing, true);

            Assert.False(saved);
            Assert.False(settings.IsEnabled(RealtimeTaskSettings.SemiAutoFishing));
            Assert.Contains(_log.Entries, e => e.Level == LogLevel.Error);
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
