using CommunityToolkit.Mvvm.ComponentModel;
using NG_bear.core.Capture;
using NG_bear.core.Logging;
using NG_bear.core.Window;
using NG_bear.ViewModels;
using OpenCvSharp;
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NG_bear.core.MultiInstance
{
    /// <summary>
    /// 一个游戏窗口对应的全部独立状态。
    ///
    /// 数据隔离边界：
    ///   - MapData：本窗口自己的坐标 / 轨迹 / 移动方向，不与其它窗口共享；
    ///   - FlowTracker：本窗口自己的相对旋转跟踪器；
    ///   - PreviewImage：仅主控台打开时按低帧率抓取的缩略图，关闭即释放。
    ///
    /// 线程约定：本类属性会驱动 WPF 绑定，创建与 SetPreviewActive / Dispose
    /// 必须在 UI 线程调用；预览循环自己负责把位图切回 UI 线程并 Freeze。
    /// </summary>
    public partial class GameInstance : ObservableObject, IDisposable
    {
        private const int MinPreviewFps = 1;
        private const int MaxPreviewFps = 30;

        private readonly IScreenCapture _capture;
        private readonly IWindowManager _windowManager;
        private readonly ILogService _logService;

        private int _previewFps = 5;
        private CancellationTokenSource? _previewCts;
        private Task? _previewTask;
        private long _lastPreviewErrorMs;
        private bool _trackingEnabled = true;

        public GameInstance(
            IntPtr hwnd,
            IGameInputService input,
            OpticalFlowTracker flowTracker,
            IScreenCapture capture,
            IWindowManager windowManager,
            ILogService logService)
        {
            Hwnd = hwnd;
            Input = input;
            FlowTracker = flowTracker;
            _capture = capture;
            _windowManager = windowManager;
            _logService = logService;
        }

        public IntPtr Hwnd { get; }

        public IGameInputService Input { get; }

        /// <summary>本窗口独立的地图数据（坐标、轨迹、移动方向）</summary>
        public MapViewModel MapData { get; } = new();

        /// <summary>本窗口独立的相对旋转跟踪器</summary>
        public OpticalFlowTracker FlowTracker { get; }

        /// <summary>用于主控台卡片标题，避免直接显示十进制句柄</summary>
        public string DisplayName => $"0x{Hwnd.ToInt64():X}";

        /// <summary>是否是当前前台实例。变化会联动光流的启停</summary>
        [ObservableProperty] private bool isForeground;

        /// <summary>后台预览帧（已 Freeze，可跨线程安全绑定）</summary>
        [ObservableProperty] private BitmapSource? previewImage;

        /// <summary>预览循环是否在跑</summary>
        [ObservableProperty] private bool isPreviewActive;

        partial void OnIsForegroundChanged(bool value)
        {
            // 前台开始采样，后台立即停止并重置：切窗口前后的画面不能接成一次转动。
            // 任务开关只决定是否请求采样，实际执行前还会由光流循环查询状态能力。
            FlowTracker.SetForeground(value && _trackingEnabled);
        }

        /// <summary>
        /// 任务采样开关：关闭会立刻停止并重置光流；
        /// 开启后仍由光流执行循环根据当前状态能力决定是否真正截图计算。
        /// </summary>
        public void SetTrackingEnabled(bool enabled)
        {
            if (_trackingEnabled == enabled)
                return;

            _trackingEnabled = enabled;
            FlowTracker.SetForeground(IsForeground && enabled);
        }

        /// <summary>
        /// 开关后台预览。active=true 时按 fps 抓取本窗口画面；false 时取消循环并释放最后一帧。
        /// 必须在 UI 线程调用（会取消/创建 CTS 并清空绑定属性）。
        /// </summary>
        public void SetPreviewActive(bool active, int fps = 5)
        {
            if (active)
            {
                _previewFps = Math.Clamp(fps, MinPreviewFps, MaxPreviewFps);
                if (_previewCts != null) return;

                _previewCts = new CancellationTokenSource();
                CancellationToken token = _previewCts.Token;
                IsPreviewActive = true;
                _previewTask = Task.Run(() => PreviewLoopAsync(token));
                return;
            }

            CancellationTokenSource? cts = _previewCts;
            if (cts == null) return;

            _previewCts = null;
            IsPreviewActive = false;
            PreviewImage = null;

            try { cts.Cancel(); } catch { /* 取消失败不影响释放 */ }
            cts.Dispose();
            _previewTask = null;
        }

        private async Task PreviewLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    // 最小化的窗口 PrintWindow 拿不到有效画面，直接跳过这一轮
                    if (!_windowManager.IsWindowMinimized(Hwnd))
                    {
                        using Mat frame = _capture.Capture(Hwnd);
                        if (!frame.Empty())
                            PublishPreview(frame);
                    }
                }
                catch (Exception ex)
                {
                    // 预览失败不能把循环带死；日志 5 秒最多一条
                    long now = Environment.TickCount64;
                    if (now - _lastPreviewErrorMs > 5000)
                    {
                        _lastPreviewErrorMs = now;
                        _logService.Detail("多开",
                            $"预览异常 hwnd={Hwnd}: {ex.GetType().Name} {ex.Message}");
                    }
                }

                try
                {
                    await Task.Delay(1000 / _previewFps, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        /// <summary>
        /// 把 OpenCV 帧转成冻结的 BitmapSource 并切回 UI 线程赋值。
        /// BitmapSource.Create 会复制像素，之后 Mat 释放不会影响已经发出的图。
        /// </summary>
        private void PublishPreview(Mat frame)
        {
            BitmapSource bitmap = ToFrozenBitmap(frame);

            Dispatcher? dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            if (dispatcher.CheckAccess())
            {
                PreviewImage = bitmap;
                return;
            }

            // Background 优先级：UI 忙时宁可丢帧，也不给消息队列堆积图片
            dispatcher.BeginInvoke(
                new Action(() => PreviewImage = bitmap),
                DispatcherPriority.Background);
        }

        private static BitmapSource ToFrozenBitmap(Mat frame)
        {
            Mat source = frame;
            Mat? clone = null;

            if (!frame.IsContinuous())
            {
                clone = frame.Clone();
                source = clone;
            }

            try
            {
                int stride = (int)source.Step();
                BitmapSource bitmap = BitmapSource.Create(
                    source.Width, source.Height,
                    96, 96,
                    PixelFormats.Bgr24, null,
                    source.Data, stride * source.Height, stride);

                bitmap.Freeze();
                return bitmap;
            }
            finally
            {
                clone?.Dispose();
            }
        }

        public void Dispose()
        {
            SetPreviewActive(false);
            FlowTracker.Dispose();
        }
    }
}
