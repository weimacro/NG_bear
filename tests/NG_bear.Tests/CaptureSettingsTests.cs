using NG_bear.core.Capture;
using System;
using System.IO;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 截图设置：默认值、间隔夹取与持久化。
    /// 这些值直接决定 FrameHub 的取帧节奏，写盘失败也不能让内存值越界。
    /// </summary>
    public class CaptureSettingsTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _path;

        public CaptureSettingsTests()
        {
            _directory = Path.Combine(
                Path.GetTempPath(), "ng_bear_tests_" + Guid.NewGuid().ToString("N"));
            _path = Path.Combine(_directory, "capture_settings.json");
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
        public void MissingFile_UsesDefaults()
        {
            var settings = new CaptureSettings(_path);

            Assert.Equal(CaptureMode.PrintWindow, settings.Mode);
            Assert.Equal(CaptureSettings.DefaultIntervalMs, settings.IntervalMs);
        }

        [Theory]
        [InlineData(5, CaptureSettings.MinIntervalMs)]
        [InlineData(5000, CaptureSettings.MaxIntervalMs)]
        [InlineData(120, 120)]
        public void SetInterval_ClampsToRange(int input, int expected)
        {
            var settings = new CaptureSettings(_path);

            settings.SetIntervalMs(input);

            Assert.Equal(expected, settings.IntervalMs);
        }

        [Fact]
        public void SetValues_PersistsAcrossInstances()
        {
            var settings = new CaptureSettings(_path);
            settings.SetMode(CaptureMode.BitBlt);
            settings.SetIntervalMs(120);

            var reloaded = new CaptureSettings(_path);

            Assert.Equal(CaptureMode.BitBlt, reloaded.Mode);
            Assert.Equal(120, reloaded.IntervalMs);
        }

        [Fact]
        public void SetValues_RaisesChangedOnce()
        {
            var settings = new CaptureSettings(_path);
            int changes = 0;
            settings.Changed += () => changes++;

            settings.SetMode(CaptureMode.CopyFromScreen);
            settings.SetMode(CaptureMode.CopyFromScreen); // 相同值不重复通知

            Assert.Equal(1, changes);
        }
    }
}
