using NG_bear.core.Platform;

namespace NG_bear.core.Capture
{
    /// <summary>截图后端。默认 PrintWindow，兼容性最好；BitBlt 更快但对部分渲染方式可能黑屏。</summary>
    public enum CaptureMode
    {
        BitBlt,
        PrintWindow,
        CopyFromScreen,
    }

    /// <summary>
    /// 截图运行参数：后续所有取帧（FrameHub / 测试捕获 / 多开预览）共享同一份设置。
    /// 持久化到 %AppData%\NG_bear\config\capture_settings.json，修改后立即对下一次截图生效。
    /// </summary>
    public sealed class CaptureSettings
    {
        public const int DefaultIntervalMs = 50;
        public const int MinIntervalMs = 50;
        public const int MaxIntervalMs = 1000;

        private readonly string _settingsPath;
        private CaptureMode _mode = CaptureMode.PrintWindow;
        private int _intervalMs = DefaultIntervalMs;

        public CaptureSettings(string settingsPath)
        {
            _settingsPath = settingsPath;
            Load();
        }

        /// <summary>截图后端。</summary>
        public CaptureMode Mode => _mode;

        /// <summary>截图间隔（毫秒），夹到 [50, 1000]。</summary>
        public int IntervalMs => _intervalMs;

        /// <summary>设置变化后触发，FrameHub 下一轮循环自动使用新值。</summary>
        public event Action? Changed;

        public void SetMode(CaptureMode mode)
        {
            if (_mode == mode) return;

            _mode = mode;
            Save();
            Changed?.Invoke();
        }

        public void SetIntervalMs(int milliseconds)
        {
            int clamped = System.Math.Clamp(milliseconds, MinIntervalMs, MaxIntervalMs);
            if (clamped == _intervalMs) return;

            _intervalMs = clamped;
            Save();
            Changed?.Invoke();
        }

        private void Load()
        {
            CaptureSettingsData? data = JsonFile.Load<CaptureSettingsData>(
                _settingsPath, out _, out _);
            if (data == null) return;

            if (System.Enum.IsDefined(typeof(CaptureMode), data.Mode))
                _mode = data.Mode;

            _intervalMs = System.Math.Clamp(
                data.IntervalMs, MinIntervalMs, MaxIntervalMs);
        }

        private void Save()
        {
            JsonFile.Save(_settingsPath, new CaptureSettingsData
            {
                Mode = _mode,
                IntervalMs = _intervalMs,
            }, out _, out _);
        }

        private sealed class CaptureSettingsData
        {
            public CaptureMode Mode { get; set; } = CaptureMode.PrintWindow;
            public int IntervalMs { get; set; } = DefaultIntervalMs;
        }
    }
}
