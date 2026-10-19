using NG_bear.core.Logging;
using System.Windows;

namespace NG_bear.Views
{
    public partial class LogHudWindow : Window
    {
        private readonly ILogService _logService;

        public LogHudWindow(ILogService logService)
        {
            InitializeComponent();
            _logService = logService;
            DataContext = logService;

            // 新日志进来就滚到底部（LogService 已在 UI 线程回调，这里可以直接操作控件）
            _logService.LogAdded += OnLogAdded;

            // 关闭时退订：服务是单例，不能让它一直持有已关闭窗口的引用
            Closed += (s, e) => _logService.LogAdded -= OnLogAdded;
        }

        private void OnLogAdded() => LogScrollViewer.ScrollToEnd();
    }
}
