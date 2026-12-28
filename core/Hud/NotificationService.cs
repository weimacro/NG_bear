using System;
using System.IO;

namespace NG_bear.core.Hud
{
    /// <summary>
    /// 顶部「功能运行提示」HUD 的统一入口。
    ///
    /// 各功能模块（切号、标点到达、后续的钓鱼 / 找怪 / 脚本等）只调用 <see cref="Show"/>，
    /// 不关心 HUD 具体怎么画、显示多久。显示时长在主界面「设置」里可调，
    /// 写入时自动夹到 1~30 秒并持久化到 %AppData%\NG_bear\config\notification_duration.txt。
    ///
    /// 设计约束：
    ///   · 不保存历史，只负责「当下这一条」的展示；
    ///   · 线程安全：识别线程 / 后台线程都能直接调 Show，订阅者自己切 UI 线程；
    ///   · HUD 未启动时 Show 是无操作（没有订阅者），不会抛异常。
    /// </summary>
    public sealed class NotificationService
    {
        public const int MinDurationSeconds = 1;
        public const int MaxDurationSeconds = 30;
        public const int DefaultDurationSeconds = 3;

        private readonly string _settingsPath;
        private int _durationSeconds = DefaultDurationSeconds;

        public NotificationService(string settingsPath)
        {
            _settingsPath = settingsPath;
            Load();
        }

        /// <summary>提示显示时长（秒）；写入时夹到 [1, 30] 并持久化</summary>
        public int DurationSeconds
        {
            get => _durationSeconds;
            set
            {
                int clamped = Math.Clamp(value, MinDurationSeconds, MaxDurationSeconds);
                if (clamped == _durationSeconds) return;

                _durationSeconds = clamped;
                Save();
                DurationChanged?.Invoke(clamped);
            }
        }

        /// <summary>设置里改了时长后触发，HUD 计时器和预览即时生效</summary>
        public event Action<int>? DurationChanged;

        /// <summary>有新提示要展示（参数是提示文字）；订阅者是主 HUD 上的 NotificationHudView</summary>
        public event Action<string>? Shown;

        /// <summary>推送一条功能运行提示；空白字符串忽略。任何线程都能调</summary>
        public void Show(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            Shown?.Invoke(text);
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(_settingsPath)) return;
                string raw = File.ReadAllText(_settingsPath).Trim();
                if (int.TryParse(raw, out int seconds))
                    _durationSeconds = Math.Clamp(seconds, MinDurationSeconds, MaxDurationSeconds);
            }
            catch
            {
                // 文件损坏时保持默认值，不影响主流程
            }
        }

        private void Save()
        {
            try
            {
                string? dir = Path.GetDirectoryName(_settingsPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(_settingsPath, _durationSeconds.ToString());
            }
            catch
            {
                // 保存失败只影响下次启动的默认值，不打断当前操作
            }
        }
    }
}
