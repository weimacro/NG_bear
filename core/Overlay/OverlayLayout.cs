using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace NG_bear.core.Overlay
{
    /// <summary>
    /// 悬浮面板的布局：4 个 0~1 的比例值，相对「它所在的画布」（也就是游戏客户区）。
    /// 存比例而不是像素：游戏窗口缩放、换分辨率时面板会跟着等比缩放，不会跑出画面。
    /// </summary>
    public readonly record struct OverlayLayout(double Left, double Top, double Width, double Height)
    {
        /// <summary>
        /// 默认位置：客户区左下角、约占宽度 1/5。
        /// 垂直方向刻意不贴底（底边留在 89%）：右下角缩放手柄只能向下/向右拉，
        /// 贴着底边时高度几乎没有可增加的空间，用户会觉得「拉不大」。
        /// </summary>
        public static OverlayLayout Default => new(0.006, 0.70, 0.20, 0.19);

        /// <summary>夹到 [0,1] 内，并保证面板不会越出画布</summary>
        public OverlayLayout Clamp()
        {
            double left = Math.Clamp(Left, 0, 0.95);
            double top = Math.Clamp(Top, 0, 0.95);
            // 下限放到 0.01：日志入口图标这类小控件需要远小于普通面板的尺寸。
            // 旧配置里的值都大于这个下限，读取时不会被改写。
            double width = Math.Clamp(Width, 0.01, 1 - left);
            double height = Math.Clamp(Height, 0.01, 1 - top);
            return new OverlayLayout(left, top, width, height);
        }
    }

    /// <summary>
    /// 悬浮布局的持久化：key → 比例，保存在 %AppData%\NG_bear\overlay_layout.json。
    /// 以后新增悬浮面板只要给一个 LayoutKey，不用再写读写代码。
    /// </summary>
    public class OverlayLayoutStore
    {
        private readonly string _path;
        private readonly Dictionary<string, OverlayLayout> _layouts = new();
        private readonly object _lock = new();

        public OverlayLayoutStore(string path)
        {
            _path = path;
            Load();
        }

        public OverlayLayout Get(string key, OverlayLayout fallback)
        {
            lock (_lock)
                return _layouts.TryGetValue(key, out var layout) ? layout : fallback;
        }

        public void Save(string key, OverlayLayout layout)
        {
            lock (_lock)
            {
                _layouts[key] = layout.Clamp();
                Persist();
            }
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(_path)) return;

                var json = File.ReadAllText(_path);
                var data = JsonSerializer.Deserialize<Dictionary<string, OverlayLayout>>(json);
                if (data == null) return;

                foreach (var pair in data)
                    _layouts[pair.Key] = pair.Value.Clamp();
            }
            catch (Exception ex)
            {
                // 布局文件坏了不能影响启动：退回默认位置，下次保存时会覆盖
                Debug.WriteLine($"[OverlayLayoutStore] 读取布局失败: {ex.Message}");
            }
        }

        private void Persist()
        {
            try
            {
                var directory = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                var json = JsonSerializer.Serialize(_layouts, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    // 中文原样写出，不转义成 \uXXXX
                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                });
                File.WriteAllText(_path, json);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[OverlayLayoutStore] 保存布局失败: {ex.Message}");
            }
        }
    }
}
