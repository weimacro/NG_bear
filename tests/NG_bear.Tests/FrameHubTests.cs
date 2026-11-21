using NG_bear.core.Capture;
using NG_bear.core.Logging;
using NG_bear.core.Platform;
using NG_bear.core.Window;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Drawing;
using System.Threading;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 单帧总线：只在窗口可见且前台时截图、帧租约期间不释放画面、Stop 后不再给帧。
    /// 识别器已经全部改成从这里取帧，这些行为必须有测试兜住。
    /// </summary>
    public class FrameHubTests
    {
        [Fact]
        public void Start_PublishesFrameFromTrackedWindow()
        {
            using var fixture = new Fixture();
            fixture.Hub.Start();

            Assert.True(fixture.WaitForValidFrame(), "等待首帧超时");
            using FrameLease lease = fixture.Hub.Acquire(1000);
            Assert.True(lease.IsValid);
            Assert.Equal(new IntPtr(1), lease.Hwnd);
            Assert.Equal(8, lease.Image.Width);

            fixture.Hub.Stop();
        }

        [Fact]
        public void NoForeground_DoesNotCapture()
        {
            using var fixture = new Fixture();
            fixture.WindowManager.Foreground = false;
            fixture.Hub.Start();

            Thread.Sleep(150);

            using FrameLease lease = fixture.Hub.Acquire(1000);
            Assert.False(lease.IsValid);
            Assert.Equal(0, fixture.Capture.Calls);

            fixture.Hub.Stop();
        }

        [Fact]
        public void Stop_InvalidatesLatestFrame()
        {
            using var fixture = new Fixture();
            fixture.Hub.Start();
            Assert.True(fixture.WaitForValidFrame());

            fixture.Hub.Stop();

            using FrameLease lease = fixture.Hub.Acquire(1000);
            Assert.False(lease.IsValid);
        }

        [Fact]
        public void Lease_KeepsFrameAliveWhileNewFramesArePublished()
        {
            using var fixture = new Fixture();
            fixture.Hub.Start();
            Assert.True(fixture.WaitForValidFrame());

            using FrameLease lease = fixture.Hub.Acquire(1000);
            Assert.True(lease.IsValid);

            // 等 hub 再产几帧：旧帧会被退役，但租约还拿着，不能释放
            Thread.Sleep(180);
            Assert.False(lease.Image.IsDisposed);
            Assert.Equal(8, lease.Image.Width);

            fixture.Hub.Stop();
        }

        [Fact]
        public void Acquire_ExpiredFrame_ReturnsInvalid()
        {
            using var fixture = new Fixture();
            fixture.Hub.Start();
            Assert.True(fixture.WaitForValidFrame());

            fixture.WindowManager.Foreground = false;
            Thread.Sleep(80);   // 让最新一帧变旧

            using FrameLease lease = fixture.Hub.Acquire(maxAgeMs: 0);
            Assert.False(lease.IsValid);

            fixture.Hub.Stop();
        }

        private sealed class Fixture : IDisposable
        {
            public Fixture()
            {
                Target = new FakeWindowTarget();
                Hub = new FrameHub(Target, WindowManager, Capture, LogService);
            }

            public FakeWindowTarget Target { get; }
            public FrameHub Hub { get; }
            public FakeScreenCapture Capture { get; } = new();
            public FakeWindowManager WindowManager { get; } = new();
            public NullLogService LogService { get; } = new();

            public bool WaitForValidFrame()
                => SpinWait.SpinUntil(
                    () =>
                    {
                        using FrameLease lease = Hub.Acquire(1000);
                        return lease.IsValid;
                    },
                    TimeSpan.FromSeconds(4));

            public void Dispose()
            {
                Hub.Dispose();
                Target.Dispose();
            }
        }

        private sealed class FakeWindowTarget : IWindowTarget, IDisposable
        {
            private readonly IntPtr _hwnd = new(1);

            public IntPtr Tracked => _hwnd;
            public IntPtr Current => _hwnd;
            public IntPtr Active => _hwnd;
            public void SetTracked(IntPtr hwnd) { }
            public void SetActive(IntPtr hwnd) { }
            public void Dispose() { }
        }

        private sealed class FakeScreenCapture : IScreenCapture
        {
            private int _calls;

            public int Calls => Volatile.Read(ref _calls);

            public Mat Capture(IntPtr windowHandle)
            {
                Interlocked.Increment(ref _calls);
                return new Mat(8, 8, MatType.CV_8UC3, Scalar.All(0));
            }

            public Mat CaptureRegion(IntPtr windowHandle, Rectangle clientRect)
                => new(8, 8, MatType.CV_8UC3, Scalar.All(0));
        }

        private sealed class FakeWindowManager : IWindowManager
        {
            public event Action? GameWindowMoveStarted { add { } remove { } }
            public event Action? GameWindowMoveEnded { add { } remove { } }

            public bool Foreground { get; set; } = true;
            public IntPtr FindWindow(string processName) => new(1);
            public IReadOnlyList<IntPtr> GetAllGameWindows() => new[] { new IntPtr(1) };
            public bool IsForeground(IntPtr hwnd) => Foreground;
            public bool Activate(IntPtr hwnd) => true;
            public Rectangle GetWindowRect(IntPtr hwnd) => new(0, 0, 800, 600);
            public Rectangle GetClientScreenRect(IntPtr hwnd) => new(0, 0, 800, 600);
            public void SetHudStyles(IntPtr hwnd) { }
            public void SetNoActivate(IntPtr hwnd, bool enabled) { }
            public void SetClickThrough(IntPtr hwnd, bool enabled) { }
            public void ResizeWindow(IntPtr hwnd, int width, int height) { }
            public void MoveWindow(IntPtr hwnd, int x, int y) { }
            public void ForceFocusToWindow(IntPtr hwnd) { }
            public void StartWindowTracking(IntPtr hwnd, Action onMoved, Action? onForegroundChanged = null) { }
            public void StopWindowTracking() { }
            public bool IsWindowMinimized(IntPtr hwnd) => false;
            public void RegisterForegroundExempt(IntPtr hwnd) { }
            public void UnregisterForegroundExempt(IntPtr hwnd) { }
            public bool IsForegroundExempt() => false;
        }

        private sealed class NullLogService : ILogService
        {
            public ObservableCollection<LogEntry> Logs { get; } = new();
            public event Action? LogAdded { add { } remove { } }
            public void Log(NG_bear.core.Logging.LogLevel level, string module, string message) { }
            public void Info(string module, string message) { }
            public void Action(string module, string message) { }
            public void Warning(string module, string message) { }
            public void Error(string module, string message) { }
            public void Detail(string module, string message) { }
        }
    }
}
