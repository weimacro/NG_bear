using NG_bear.core.Logging;
using NG_bear.core.Overlay;

using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace NG_bear.Views.Hud
{
    /// <summary>
    /// 日志 HUD 的一行。同一模块的连续消息会合并成一组：
    /// Module 只显示一次，MessageText 里按行追加消息。
    /// </summary>
    public sealed class LogHudLine
    {
        public LogLevel Level { get; init; }
        public string Module { get; init; } = "";
        public string TimeText { get; init; } = "";
        public string MessageText { get; init; } = "";
        /// <summary>本组最后一条消息的时间，用于判断后续消息是否还能并入本组</summary>
        public DateTime LastTimestamp { get; init; }
        /// <summary>本组已合并的消息条数</summary>
        public int MessageCount { get; init; }
    }

    /// <summary>
    /// 日志悬浮层的界面部分（UserControl）。只负责：把技术日志整理成适合游戏内阅读的短行、
    /// 绑定日志集合、自动滚动、布局编辑态的开关。
    /// 尺寸 / 位置 / 显隐 / 跟随由 HudManager 通过统一窗口管理。
    /// </summary>
    public partial class LogHudView : UserControl
    {
        private const string LayoutKey = "LogPanel";

        // 常规 HUD 同时最多保留的消息组数：更早的内容仍完整保留在本地日志文件里
        private const int MaxVisibleLines = 8;

        // 同一条消息最多合并三行，避免刷屏时一组无限变高
        private const int MaxMessagesPerGroup = 3;

        // 同一模块连续消息的合并时间窗
        private static readonly TimeSpan GroupWindow = TimeSpan.FromSeconds(4);

        private readonly ILogService _logService;
        private readonly OverlayLayoutStore _layoutStore;
        private readonly ObservableCollection<LogHudLine> _lines = new();

        // 布局编辑时暂停日志自动滚动，让画面保持静止，方便对准位置
        private bool _autoScroll = true;

        /// <summary>默认布局（重置位置时回到这里）</summary>
        public static OverlayLayout DefaultLayout => OverlayLayout.Default;

        /// <summary>用户在编辑模式里右键，请求退出编辑（由 HudManager 收口处理）</summary>
        public event Action? EditModeExitRequested;

        /// <summary>
        /// 显示 / 收起动画：透明度 / 平移 / 缩放作用在日志面板上，
        /// Visibility 收在整个 UserControl 上（整层隐藏后才真正不参与渲染）
        /// </summary>
        public HudTransition Transition { get; }

        public LogHudView(ILogService logService, OverlayLayoutStore layoutStore)
        {
            InitializeComponent();

            // 初始隐藏：由 HudManager 按游戏前台状态决定何时显示
            Visibility = Visibility.Collapsed;

            _logService = logService;
            _layoutStore = layoutStore;

            LogItems.ItemsSource = _lines;
            Transition = new HudTransition(LogPanel, this);

            // 读上次保存的比例；没有就用默认值（左下角）
            LogPanel.SetLayout(_layoutStore.Get(LayoutKey, OverlayLayout.Default));
            LogPanel.LayoutCommitted += layout => _layoutStore.Save(LayoutKey, layout);

            // HUD 可能晚于日志服务创建：先把已有的最近几条补进面板
            foreach (LogEntry entry in _logService.Logs
                         .TakeLast(MaxVisibleLines * MaxMessagesPerGroup))
            {
                AddLine(entry);
            }

            _logService.LogAdded += OnLogAdded;
            Unloaded += (s, e) => _logService.LogAdded -= OnLogAdded;
        }

        /// <summary>当前面板相对客户区的位置（HudManager 用它判断该往哪条边滑）</summary>
        public OverlayLayout GetPanelLayout()
            => new(LogPanel.LeftRatio, LogPanel.TopRatio, LogPanel.WidthRatio, LogPanel.HeightRatio);

        /// <summary>切换布局编辑：开启后面板可拖动 / 缩放，并提示退出方式</summary>
        public void SetEditMode(bool enabled)
        {
            LogPanel.IsEditEnabled = enabled;
            EditHint.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;

            // 编辑时冻结自动滚动，避免拖动时内容一直往下跑
            _autoScroll = !enabled;
        }

        /// <summary>是否调整过布局（决定主界面「重置位置」按钮是否出现）</summary>
        public bool HasCustomLayout
            => _layoutStore.Get(LayoutKey, DefaultLayout) != DefaultLayout;

        /// <summary>恢复默认位置并写回布局文件（不带走其它设置）</summary>
        public void ResetLayout()
        {
            LogPanel.SetLayout(DefaultLayout);
            _layoutStore.Save(LayoutKey, DefaultLayout);
        }

        private void OnLogAdded()
        {
            // LogService 保证在 UI 线程回调，集合里最后一条就是刚产生的日志
            if (_logService.Logs.Count > 0)
                AddLine(_logService.Logs[^1]);

            if (!_autoScroll) return;

            LogScrollViewer.ScrollToEnd();
        }

        /// <summary>
        /// 把一条技术日志转成 HUD 行：隐藏毫秒，合并同一模块的连续消息。
        /// 文件日志不受影响，仍是完整的时间戳 + 模块 + 内容。
        /// </summary>
        private void AddLine(LogEntry entry)
        {
            if (_lines.Count > 0)
            {
                LogHudLine last = _lines[^1];
                if (last.Level == entry.Level
                    && last.Module == entry.Module
                    && last.MessageCount < MaxMessagesPerGroup
                    && entry.Timestamp - last.LastTimestamp <= GroupWindow)
                {
                    _lines[^1] = new LogHudLine
                    {
                        Level = last.Level,
                        Module = last.Module,
                        TimeText = FormatTime(entry),
                        MessageText = last.MessageText + Environment.NewLine + entry.Message,
                        LastTimestamp = entry.Timestamp,
                        MessageCount = last.MessageCount + 1,
                    };
                    return;
                }
            }

            _lines.Add(new LogHudLine
            {
                Level = entry.Level,
                Module = entry.Module,
                TimeText = FormatTime(entry),
                MessageText = entry.Message,
                LastTimestamp = entry.Timestamp,
                MessageCount = 1,
            });

            while (_lines.Count > MaxVisibleLines)
                _lines.RemoveAt(0);
        }

        /// <summary>普通消息只到分钟；警告 / 错误保留到秒，方便事后对照文件日志</summary>
        private static string FormatTime(LogEntry entry)
            => entry.Level is LogLevel.Warning or LogLevel.Error
                ? entry.Timestamp.ToString("HH:mm:ss")
                : entry.Timestamp.ToString("HH:mm");

        private void OnMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            // 只有编辑模式才会走到这里（平时整块不参与命中测试）
            if (!LogPanel.IsEditEnabled) return;

            e.Handled = true;
            ShowEditMenu();
        }

        /// <summary>编辑模式右键菜单：退出编辑</summary>
        private void ShowEditMenu()
        {
            var menu = new ContextMenu
            {
                PlacementTarget = this,
                Placement = PlacementMode.MousePoint
            };

            var complete = new MenuItem { Header = "完成布局调整" };
            complete.Click += (_, _) =>
            {
                menu.IsOpen = false;
                EditModeExitRequested?.Invoke();
            };

            menu.Items.Add(complete);
            menu.IsOpen = true;
        }
    }
}
