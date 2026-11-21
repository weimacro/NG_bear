using NG_bear.core.Capture;
using NG_bear.core.Hud;
using NG_bear.core.Logging;
using NG_bear.core.Platform;
using NG_bear.core.Recognition;
using NG_bear.core.StateMachine;
using NG_bear.core.Window;
using OpenCvSharp;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Drawing;
using Xunit;

namespace NG_bear.Tests
{
    public class ChatWindowMonitorTests
    {
        [Theory]
        [InlineData(true, 0.91, false, 0.20, ChatWindowState.Open)]
        [InlineData(false, 0.20, true, 0.92, ChatWindowState.Closed)]
        [InlineData(false, 0.20, false, 0.30, ChatWindowState.Unknown)]
        [InlineData(true, 0.91, true, 0.92, ChatWindowState.Closed)]
        [InlineData(true, 0.93, true, 0.92, ChatWindowState.Open)]
        [InlineData(true, 0.90, true, 0.90, ChatWindowState.Unknown)]
        public void ResolveState_UsesBothTemplatesFromTheSameFrame(
            bool openFound,
            double openConfidence,
            bool closedFound,
            double closedConfidence,
            ChatWindowState expected)
        {
            var open = new MatchResult { IsFound = openFound, Confidence = openConfidence };
            var closed = new MatchResult { IsFound = closedFound, Confidence = closedConfidence };

            Assert.Equal(expected, ChatWindowMonitor.ResolveState(open, closed));
        }

        [Fact]
        public void UnknownFrame_KeepsLastEffectiveStateUntilAConfidentChange()
        {
            using var fixture = new Fixture();
            fixture.Matcher.SetConfidence(fixture.OpenTemplate, 0.95);
            fixture.Monitor.Start();
            WaitFor(() => fixture.Monitor.CurrentState == ChatWindowState.Open);

            fixture.Matcher.SetConfidence(fixture.OpenTemplate, 0);
            int callsBefore = fixture.Matcher.Calls(fixture.OpenTemplate);
            WaitFor(() => fixture.Matcher.Calls(fixture.OpenTemplate) >= callsBefore + 2);

            Assert.Equal(ChatWindowState.Open, fixture.Monitor.CurrentState);

            fixture.Matcher.SetConfidence(fixture.ClosedTemplate, 0.93);
            WaitFor(() => fixture.Monitor.CurrentState == ChatWindowState.Closed);
        }

        [Fact]
        public void NonWorldState_StopsMatchingAndResetsToUnknown()
        {
            using var fixture = new Fixture();
            fixture.Matcher.SetConfidence(fixture.OpenTemplate, 0.95);
            fixture.Monitor.Start();
            WaitFor(() => fixture.Monitor.CurrentState == ChatWindowState.Open);

            fixture.GameState = GameState.Login;
            WaitFor(() => fixture.Monitor.CurrentState == ChatWindowState.Unknown);
            int callsBefore = fixture.Matcher.Calls(fixture.OpenTemplate);
            Thread.Sleep(140);

            Assert.Equal(callsBefore, fixture.Matcher.Calls(fixture.OpenTemplate));
        }

        [Fact]
        public void NonForeground_KeepsStateAndStopsProducingFrames()
        {
            using var fixture = new Fixture();
            fixture.Matcher.SetConfidence(fixture.OpenTemplate, 0.95);
            fixture.Monitor.Start();
            WaitFor(() => fixture.Monitor.CurrentState == ChatWindowState.Open);

            fixture.WindowManager.Foreground = false;
            Thread.Sleep(250);   // 让在途帧过期
            int capturesBefore = fixture.Capture.Calls;
            Thread.Sleep(140);

            Assert.Equal(capturesBefore, fixture.Capture.Calls);
            Assert.Equal(ChatWindowState.Open, fixture.Monitor.CurrentState);
        }

        [Fact]
        public void PrimaryMiss_RunsMultiScaleFallbackAfterInterval()
        {
            using var fixture = new Fixture();
            fixture.Monitor.Start();
            WaitFor(() => fixture.Matcher.Calls(fixture.OpenTemplate) >= 1);
            Assert.Equal(0, fixture.Matcher.ScaledCalls);

            fixture.TimeProvider.Advance(TimeSpan.FromMilliseconds(1500));

            WaitFor(() => fixture.Matcher.ScaledCalls >= 2);
        }

        [Fact]
        public void ConfidentMatch_RestartsMultiScaleFallbackInterval()
        {
            using var fixture = new Fixture();
            fixture.Matcher.SetConfidence(fixture.OpenTemplate, 0.95);
            fixture.Monitor.Start();
            WaitFor(() => fixture.Monitor.CurrentState == ChatWindowState.Open);

            fixture.TimeProvider.Advance(TimeSpan.FromMilliseconds(1500));
            int callsBefore = fixture.Matcher.Calls(fixture.OpenTemplate);
            WaitFor(() => fixture.Matcher.Calls(fixture.OpenTemplate) >= callsBefore + 2);

            fixture.Matcher.SetConfidence(fixture.OpenTemplate, 0);
            callsBefore = fixture.Matcher.Calls(fixture.OpenTemplate);
            WaitFor(() => fixture.Matcher.Calls(fixture.OpenTemplate) >= callsBefore + 2);
            Assert.Equal(0, fixture.Matcher.ScaledCalls);

            fixture.TimeProvider.Advance(TimeSpan.FromMilliseconds(1499));
            callsBefore = fixture.Matcher.Calls(fixture.OpenTemplate);
            WaitFor(() => fixture.Matcher.Calls(fixture.OpenTemplate) >= callsBefore + 2);
            Assert.Equal(0, fixture.Matcher.ScaledCalls);

            fixture.TimeProvider.Advance(TimeSpan.FromMilliseconds(1));
            WaitFor(() => fixture.Matcher.ScaledCalls >= 2);
        }

        [Fact]
        public void CaptureException_DoesNotKillTheRecognitionLoop()
        {
            using var fixture = new Fixture();
            fixture.Monitor.Start();

            // 截图异常由 FrameHub 吞掉并记日志，识别器恢复后应继续工作
            fixture.Capture.ThrowOnCapture = true;
            WaitFor(() => fixture.LogService.ErrorCount >= 1);
            fixture.Capture.ThrowOnCapture = false;
            fixture.Matcher.SetConfidence(fixture.ClosedTemplate, 0.93);

            WaitFor(() => fixture.Monitor.CurrentState == ChatWindowState.Closed);
        }

        [Fact]
        public void Stop_IsIdempotentAndResetsStateWithoutDisposingTemplates()
        {
            using var fixture = new Fixture();
            fixture.Matcher.SetConfidence(fixture.OpenTemplate, 0.95);
            fixture.Monitor.Start();
            WaitFor(() => fixture.Monitor.CurrentState == ChatWindowState.Open);

            fixture.Monitor.Stop();
            fixture.Monitor.Stop();

            Assert.Equal(ChatWindowState.Unknown, fixture.Monitor.CurrentState);
            Assert.False(fixture.OpenTemplate.Image.IsDisposed);
            Assert.False(fixture.ClosedTemplate.Image.IsDisposed);
        }

        private static void WaitFor(Func<bool> condition)
            => Assert.True(
                SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(4)),
                "等待聊天识别器到达预期状态超时");

        private sealed class Fixture : IDisposable
        {
            public Fixture()
            {
                OpenTemplate = new StateTemplate("chat_open", new Mat(4, 4, MatType.CV_8UC3, Scalar.All(0)));
                ClosedTemplate = new StateTemplate("chat_closed", new Mat(4, 4, MatType.CV_8UC3, Scalar.All(0)));
                Matcher = new FakeTemplateMatcher(OpenTemplate, ClosedTemplate);

                Hub = new FrameHub(new FakeWindowTarget(), WindowManager, Capture, LogService);
                Hub.Start();

                Gate = new FakeGate();
                Monitor = new ChatWindowMonitor(
                    OpenTemplate,
                    ClosedTemplate,
                    Gate,
                    Hub,
                    Matcher,
                    LogService,
                    TimeProvider);
            }

            public FakeGate Gate { get; }
            public GameState GameState
            {
                get => Gate.CurrentState;
                set => Gate.CurrentState = value;
            }
            public StateTemplate OpenTemplate { get; }
            public StateTemplate ClosedTemplate { get; }
            public ChatWindowMonitor Monitor { get; }
            public FrameHub Hub { get; }
            public FakeTemplateMatcher Matcher { get; }
            public FakeScreenCapture Capture { get; } = new();
            public FakeWindowManager WindowManager { get; } = new();
            public NullLogService LogService { get; } = new();
            public ManualTimeProvider TimeProvider { get; } = new();

            public void Dispose()
            {
                Monitor.Dispose();
                Hub.Dispose();
            }
        }

        private sealed class FakeGate : IGameStateGate
        {
            public GameState CurrentState { get; set; } = GameState.InWorld;
        }

        private sealed class FakeWindowTarget : IWindowTarget
        {
            private readonly IntPtr _hwnd = new(1);

            public IntPtr Tracked => _hwnd;
            public IntPtr Current => _hwnd;
            public IntPtr Active => _hwnd;
            public void SetTracked(IntPtr hwnd) { }
            public void SetActive(IntPtr hwnd) { }
        }

        private sealed class ManualTimeProvider : TimeProvider
        {
            private long _timestamp;

            public override long TimestampFrequency => TimeSpan.TicksPerSecond;
            public override long GetTimestamp() => Interlocked.Read(ref _timestamp);
            public void Advance(TimeSpan interval)
                => Interlocked.Add(ref _timestamp, interval.Ticks);
        }

        private sealed class FakeTemplateMatcher : ITemplateMatcher
        {
            private readonly ConcurrentDictionary<Mat, double> _confidences = new(ReferenceEqualityComparer.Instance);
            private readonly ConcurrentDictionary<Mat, int> _calls = new(ReferenceEqualityComparer.Instance);
            private readonly HashSet<Mat> _originalTemplates;
            private int _scaledCalls;

            public FakeTemplateMatcher(params StateTemplate[] templates)
                => _originalTemplates = new HashSet<Mat>(
                    templates.Select(t => t.Image),
                    ReferenceEqualityComparer.Instance);

            public int ScaledCalls => Volatile.Read(ref _scaledCalls);

            public void SetConfidence(StateTemplate template, double confidence)
                => _confidences[template.Image] = confidence;

            public int Calls(StateTemplate template)
                => _calls.TryGetValue(template.Image, out int count) ? count : 0;

            public MatchResult Find(
                Mat bigImage,
                Mat templateImage,
                double threshold = 0.8,
                TemplateMatchModes mode = TemplateMatchModes.CCoeffNormed)
            {
                if (!_originalTemplates.Contains(templateImage))
                {
                    Interlocked.Increment(ref _scaledCalls);
                    return new MatchResult();
                }

                _calls.AddOrUpdate(templateImage, 1, (_, count) => count + 1);
                double confidence = _confidences.TryGetValue(templateImage, out double value) ? value : 0;
                return new MatchResult
                {
                    IsFound = confidence >= threshold,
                    Confidence = confidence,
                };
            }
        }

        private sealed class FakeScreenCapture : IScreenCapture
        {
            private int _calls;

            public bool ThrowOnCapture { get; set; }
            public int Calls => Volatile.Read(ref _calls);

            public Mat Capture(IntPtr windowHandle)
            {
                Interlocked.Increment(ref _calls);
                if (ThrowOnCapture)
                    throw new InvalidOperationException("测试截图失败");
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
            private int _errorCount;

            public ObservableCollection<LogEntry> Logs { get; } = new();
            public event Action? LogAdded { add { } remove { } }
            public int ErrorCount => Volatile.Read(ref _errorCount);
            public void Log(NG_bear.core.Logging.LogLevel level, string module, string message) { }
            public void Info(string module, string message) { }
            public void Action(string module, string message) { }
            public void Warning(string module, string message) { }
            public void Error(string module, string message) => Interlocked.Increment(ref _errorCount);
            public void Detail(string module, string message) { }
        }
    }
}
