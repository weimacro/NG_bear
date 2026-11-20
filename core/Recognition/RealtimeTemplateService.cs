using NG_bear.core.Capture;
using NG_bear.core.Logging;
using NG_bear.core.Window;
using OpenCvSharp;
using System.Drawing;
using Rect = OpenCvSharp.Rect;

namespace NG_bear.core.Recognition
{
    /// <summary>
    /// 独立于状态机的实时模板识别服务：固定 50ms 一轮，只识别前台游戏客户区。
    /// 各组件按需注册自己的模板；命中状态翻转时才收到回调。
    /// 没有注册项时后台循环停止，不截图、不占用识别资源。
    /// </summary>
    public sealed class RealtimeTemplateService : IDisposable
    {
        private const int PollIntervalMs = 50;

        private readonly object _sync = new();
        private readonly Dictionary<string, Registration> _registrations = new();
        private readonly IWindowManager _windowManager;
        private readonly IScreenCapture _capture;
        private readonly ITemplateMatcher _matcher;
        private readonly ILogService _logService;

        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private bool _disposed;

        public RealtimeTemplateService(
            IWindowManager windowManager,
            IScreenCapture capture,
            ITemplateMatcher matcher,
            ILogService logService)
        {
            _windowManager = windowManager;
            _capture = capture;
            _matcher = matcher;
            _logService = logService;
        }

        /// <summary>
        /// 注册一个实时模板。ROI 使用相对客户区的比例坐标，null 表示全帧。
        /// 返回的句柄 Dispose 后注销；同一个 id 同时只能注册一次。
        /// </summary>
        public IDisposable Register(
            string id,
            string templatePath,
            RectangleF? roi,
            double threshold,
            Action<bool, double> onChanged)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
            ArgumentException.ThrowIfNullOrWhiteSpace(templatePath);
            ArgumentNullException.ThrowIfNull(onChanged);

            Mat template = Cv2.ImRead(templatePath);
            if (template.Empty())
            {
                template.Dispose();
                throw new InvalidOperationException($"实时识别模板加载失败：{templatePath}");
            }

            var registration = new Registration(id, template, roi, threshold, onChanged);
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_registrations.ContainsKey(id))
                {
                    template.Dispose();
                    throw new ArgumentException($"实时识别 id 已注册：{id}", nameof(id));
                }

                _registrations.Add(id, registration);
                StartLoopLocked();
            }

            return new RegistrationHandle(this, registration);
        }

        private void StartLoopLocked()
        {
            if (_loopTask != null && !_loopTask.IsCompleted) return;

            var cts = new CancellationTokenSource();
            _cts = cts;
            _loopTask = Task.Run(() => LoopAsync(cts));
        }

        private async Task LoopAsync(CancellationTokenSource cts)
        {
            var token = cts.Token;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    Tick();
                    await Task.Delay(PollIntervalMs, token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // 最后一个注册项注销或服务释放时正常退出
            }
            catch (Exception ex)
            {
                _logService.Error("实时识别", $"识别循环异常退出：{ex.Message}");
            }
            finally
            {
                cts.Dispose();
            }
        }

        private void Tick()
        {
            IntPtr hwnd = _windowManager.FindWindow(GameProfile.ProcessName);
            if (hwnd == IntPtr.Zero
                || _windowManager.IsWindowMinimized(hwnd)
                || !_windowManager.IsForeground(hwnd))
            {
                return;
            }

            using Mat frame = _capture.Capture(hwnd);
            if (frame.Empty()) return;

            var callbacks = new List<(Action<bool, double> Callback, bool Found, double Confidence)>();
            lock (_sync)
            {
                foreach (var registration in _registrations.Values)
                {
                    MatchResult match = Find(frame, registration);
                    if (match.IsFound == registration.IsFound) continue;

                    registration.IsFound = match.IsFound;
                    callbacks.Add((registration.OnChanged, match.IsFound, match.Confidence));
                }
            }

            // 消费者回调放在锁外，避免回调里注销自身造成死锁；
            // 单个消费者异常不能拖垮其它模板的实时识别。
            foreach (var callback in callbacks)
            {
                try
                {
                    callback.Callback(callback.Found, callback.Confidence);
                }
                catch (Exception ex)
                {
                    _logService.Error("实时识别", $"识别回调异常：{ex.Message}");
                }
            }
        }

        private MatchResult Find(Mat frame, Registration registration)
        {
            RectangleF? roi = registration.Roi;
            if (roi == null)
                return _matcher.Find(frame, registration.Template, registration.Threshold);

            RectangleF r = roi.Value;
            int x = Math.Clamp((int)(frame.Width * r.X), 0, frame.Width);
            int y = Math.Clamp((int)(frame.Height * r.Y), 0, frame.Height);
            int w = Math.Clamp((int)(frame.Width * r.Width), 0, frame.Width - x);
            int h = Math.Clamp((int)(frame.Height * r.Height), 0, frame.Height - y);
            if (w <= 0 || h <= 0)
                return new MatchResult { IsFound = false };

            using var sub = new Mat(frame, new Rect(x, y, w, h));
            return _matcher.Find(sub, registration.Template, registration.Threshold);
        }

        private void Unregister(Registration registration)
        {
            CancellationTokenSource? cts = null;
            lock (_sync)
            {
                if (!_registrations.TryGetValue(registration.Id, out Registration? current)
                    || !ReferenceEquals(current, registration))
                {
                    return;
                }

                _registrations.Remove(registration.Id);
                registration.Template.Dispose();
                if (_registrations.Count == 0)
                {
                    cts = _cts;
                    _cts = null;
                    _loopTask = null;
                }
            }

            cts?.Cancel();
        }

        public void Dispose()
        {
            CancellationTokenSource? cts;
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;

                foreach (var registration in _registrations.Values)
                    registration.Template.Dispose();
                _registrations.Clear();

                cts = _cts;
                _cts = null;
                _loopTask = null;
            }

            cts?.Cancel();
        }

        private sealed class Registration
        {
            public Registration(
                string id,
                Mat template,
                RectangleF? roi,
                double threshold,
                Action<bool, double> onChanged)
            {
                Id = id;
                Template = template;
                Roi = roi;
                Threshold = threshold;
                OnChanged = onChanged;
            }

            public string Id { get; }
            public Mat Template { get; }
            public RectangleF? Roi { get; }
            public double Threshold { get; }
            public Action<bool, double> OnChanged { get; }
            public bool IsFound { get; set; }
        }

        private sealed class RegistrationHandle : IDisposable
        {
            private RealtimeTemplateService? _service;
            private readonly Registration _registration;

            public RegistrationHandle(RealtimeTemplateService service, Registration registration)
            {
                _service = service;
                _registration = registration;
            }

            public void Dispose()
                => Interlocked.Exchange(ref _service, null)?.Unregister(_registration);
        }
    }
}
