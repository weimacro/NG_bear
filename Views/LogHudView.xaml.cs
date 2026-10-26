using NG_bear.core.Logging;
using NG_bear.core.Overlay;
using NG_bear.Views.Overlay;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace NG_bear.Views
{
    /// <summary>
    /// 日志悬浮层的界面部分（UserControl）。只负责：绑定日志集合、自动滚动、布局编辑态的开关。
    /// 尺寸 / 位置 / 显隐 / 跟随由 HudManager 通过统一窗口管理。
    /// </summary>
    public partial class LogHudView : UserControl
    {
        private const string LayoutKey = "LogPanel";

        private readonly ILogService _logService;
        private readonly OverlayLayoutStore _layoutStore;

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
            DataContext = logService;

            Transition = new HudTransition(LogPanel, this);

            // 读上次保存的比例；没有就用默认值（左下角）
            LogPanel.SetLayout(_layoutStore.Get(LayoutKey, OverlayLayout.Default));
            LogPanel.LayoutCommitted += layout => _layoutStore.Save(LayoutKey, layout);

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
        }

        private void OnLogAdded()
        {
            // LogService 保证在 UI 线程回调，这里可以直接操作控件
            LogScrollViewer.ScrollToEnd();
        }

        private void OnMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            // 只有编辑模式才会走到这里（平时整块不参与命中测试）
            if (!LogPanel.IsEditEnabled) return;

            e.Handled = true;
            ShowEditMenu();
        }

        /// <summary>编辑模式右键菜单：完成保存 / 取消恢复进入编辑前的布局</summary>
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

            var cancel = new MenuItem { Header = "取消本次调整" };
            cancel.Click += (_, _) =>
            {
                menu.IsOpen = false;

                // 恢复进入编辑时的快照，并同步写回布局文件，
                // 否则下一次启动仍会读到拖动过程中已经保存的新布局
                var snapshot = LogPanel.EditStartLayout;
                LogPanel.RevertToEditStart();
                _layoutStore.Save(LayoutKey, snapshot);

                EditModeExitRequested?.Invoke();
            };

            menu.Items.Add(complete);
            menu.Items.Add(cancel);
            menu.IsOpen = true;
        }
    }
}
