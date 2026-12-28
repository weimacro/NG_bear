using NG_bear.core.Automation;
using NG_bear.core.Fishing;
using NG_bear.core.Logging;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 钓鱼时序参数模型与半自动参数存储：
    /// 默认值、范围夹取、立即持久化、损坏文件回退、保存失败回滚。
    /// </summary>
    public class FishingOptionsTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _path;
        private readonly FakeLogService _log = new();

        public FishingOptionsTests()
        {
            _directory = Path.Combine(
                Path.GetTempPath(), "ng_bear_fishing_" + Guid.NewGuid().ToString("N"));
            _path = Path.Combine(_directory, "semi_auto_fishing.json");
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
        public void Defaults_AreThirtyAndTwentySeconds()
        {
            FishingOptions options = new FishingOptions().Normalized();

            Assert.Equal(30_000, options.BiteTimeoutMs);
            Assert.Equal(20_000, options.ReelTimeoutMs);
        }

        [Fact]
        public void Normalized_ClampsToAllowedRange()
        {
            FishingOptions options = new FishingOptions
            {
                BiteTimeoutMs = 100,
                ReelTimeoutMs = 999_999,
            }.Normalized();

            Assert.Equal(FishingOptions.MinTimeoutMs, options.BiteTimeoutMs);
            Assert.Equal(FishingOptions.MaxTimeoutMs, options.ReelTimeoutMs);
        }

        [Fact]
        public void MissingFile_UsesDefaults()
        {
            var store = new RealtimeFishingOptions(_path, _log);

            Assert.Equal(30_000, store.Current.BiteTimeoutMs);
            Assert.Equal(20_000, store.Current.ReelTimeoutMs);
        }

        [Fact]
        public void TrySave_PersistsAcrossInstances()
        {
            var store = new RealtimeFishingOptions(_path, _log);
            Assert.True(store.TrySave(new FishingOptions
            {
                BiteTimeoutMs = 45_000,
                ReelTimeoutMs = 25_000,
            }));

            var reloaded = new RealtimeFishingOptions(_path, _log);

            Assert.Equal(45_000, reloaded.Current.BiteTimeoutMs);
            Assert.Equal(25_000, reloaded.Current.ReelTimeoutMs);
            Assert.Contains("\"BiteTimeoutMs\"", File.ReadAllText(_path));
        }

        [Fact]
        public void TrySave_NormalizesBeforeWriting()
        {
            var store = new RealtimeFishingOptions(_path, _log);
            Assert.True(store.TrySave(new FishingOptions
            {
                BiteTimeoutMs = 1_000,
                ReelTimeoutMs = 900_000,
            }));

            var reloaded = new RealtimeFishingOptions(_path, _log);

            Assert.Equal(FishingOptions.MinTimeoutMs, reloaded.Current.BiteTimeoutMs);
            Assert.Equal(FishingOptions.MaxTimeoutMs, reloaded.Current.ReelTimeoutMs);
        }

        [Fact]
        public void CorruptFile_FallsBackToDefaultsAndQuarantines()
        {
            Directory.CreateDirectory(_directory);
            File.WriteAllText(_path, "{ this is not json");

            var store = new RealtimeFishingOptions(_path, _log);

            Assert.Equal(30_000, store.Current.BiteTimeoutMs);
            Assert.NotEmpty(Directory.GetFiles(_directory, "semi_auto_fishing.json.corrupt-*"));
            Assert.Contains(_log.Entries, e => e.Level == LogLevel.Warning);
        }

        [Fact]
        public void SaveFailure_RollsBackAndReturnsFalse()
        {
            Directory.CreateDirectory(_directory);
            string blocker = Path.Combine(_directory, "blocker");
            File.WriteAllText(blocker, "x");

            var store = new RealtimeFishingOptions(
                Path.Combine(blocker, "semi_auto_fishing.json"), _log);

            bool saved = store.TrySave(new FishingOptions
            {
                BiteTimeoutMs = 45_000,
                ReelTimeoutMs = 25_000,
            });

            Assert.False(saved);
            Assert.Equal(30_000, store.Current.BiteTimeoutMs);
            Assert.Equal(20_000, store.Current.ReelTimeoutMs);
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
