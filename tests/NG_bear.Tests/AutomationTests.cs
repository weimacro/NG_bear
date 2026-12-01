using NG_bear.core.Automation;
using NG_bear.core.Automation.Steps;
using NG_bear.core.Capture;
using NG_bear.core.Logging;
using NG_bear.core.MultiInstance;
using NG_bear.core.Recognition;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Drawing;
using System.Linq;
using System.Threading;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 自动化三件套：动作不越界（只调输入接口）、校验能分辨文本/像素变化、配方按序执行且失败即停。
    /// </summary>
    public class AutomationTests
    {
        // ===== ActionKit =====

        [Fact]
        public void ActionKit_ClickAndType_GoThroughInputService()
        {
            var input = new FakeGameInput();
            var kit = new ActionKit(input, new NullLogService());

            kit.Click(new IntPtr(1), 10, 20, settleMs: 0);
            kit.ClearText(new IntPtr(1), count: 5, settleMs: 0);
            kit.TypeText(new IntPtr(1), "abc", charDelayMs: 45, asKeyEvents: false, settleMs: 0);

            Assert.Equal((10, 20), input.LastClick);
            Assert.Equal((5, ActionKit.BackspaceKey), input.LastKeyRepeat);
            Assert.Equal(("abc", 45, false), input.LastText);
        }

        [Fact]
        public void ActionKit_ZeroWindow_IsNoOp()
        {
            var input = new FakeGameInput();
            var kit = new ActionKit(input, new NullLogService());

            kit.Click(IntPtr.Zero, 10, 20, settleMs: 0);
            kit.ClearText(IntPtr.Zero, settleMs: 0);
            kit.TypeText(IntPtr.Zero, "abc", settleMs: 0);

            Assert.Equal(0, input.Calls);
        }

        // ===== Verifier =====

        [Fact]
        public void Verifier_ChangedPixels_DetectsDifference()
        {
            using var before = Solid(20, 20, 0);
            using var same = Solid(20, 20, 0);
            using var after = Solid(20, 20, 255);
            using var otherSize = Solid(10, 10, 255);

            Assert.Equal(0, Verifier.ChangedPixels(before, same));
            Assert.True(Verifier.ChangedPixels(before, after) > 0);
            Assert.Equal(int.MaxValue, Verifier.ChangedPixels(before, otherSize));
        }

        [Fact]
        public void Verifier_CaptureRegion_CropsRequestedRect()
        {
            var capture = new FakeCapture(40, 30);
            var verifier = new Verifier(capture, new EmptyOcr());

            using var roi = verifier.CaptureRegion(new IntPtr(1), new Rectangle(5, 6, 10, 8));

            Assert.NotNull(roi);
            Assert.Equal(10, roi!.Width);
            Assert.Equal(8, roi.Height);
        }

        [Fact]
        public void Verifier_OcrTextEquals_RequiresExactMatch()
        {
            var ocr = new EmptyOcr();
            ocr.TextToReturn = "abc";
            var verifier = new Verifier(new FakeCapture(20, 20), ocr);
            using var image = Solid(20, 20, 1);

            Assert.True(verifier.OcrTextEquals(image, "abc"));
            Assert.False(verifier.OcrTextEquals(image, "ab"));
        }

        [Fact]
        public void Verifier_WaitUntilVerified_StopsOnAbort()
        {
            var verifier = new Verifier(new FakeCapture(20, 20), new EmptyOcr());
            int calls = 0;

            bool ok = verifier.WaitUntilVerified(
                () => { calls++; return false; },
                timeoutMs: 2000,
                pollMs: 10,
                aborted: () => calls >= 2);

            Assert.False(ok);
            Assert.Equal(2, calls);
        }

        // ===== Recipe / StepRunner =====

        [Fact]
        public void StepRunner_RunsStepsInOrder()
        {
            var log = new NullLogService();
            var runner = new StepRunner(log);
            var executed = new List<string>();
            var context = NewContext(log);

            var recipe = new Recipe("测试",
                new FakeStep("1", StepOutcome.Success, executed),
                new FakeStep("2", StepOutcome.Success, executed));

            StepRunResult result = runner.Run(recipe, context);

            Assert.True(result.Succeeded);
            Assert.Equal(new[] { "1", "2" }, executed);
        }

        [Fact]
        public void StepRunner_StopsAtFirstFailure()
        {
            var log = new NullLogService();
            var runner = new StepRunner(log);
            var executed = new List<string>();
            var context = NewContext(log);

            var recipe = new Recipe("测试",
                new FakeStep("1", StepOutcome.Success, executed),
                new FakeStep("2", StepOutcome.Failed, executed),
                new FakeStep("3", StepOutcome.Success, executed));

            StepRunResult result = runner.Run(recipe, context);

            Assert.False(result.Succeeded);
            Assert.Equal(StepOutcome.Failed, result.Outcome);
            Assert.Equal("2", result.FailedStepName);
            Assert.Equal(new[] { "1", "2" }, executed);
        }

        [Fact]
        public void StepRunner_AbortsWhenContextAborted()
        {
            var log = new NullLogService();
            var runner = new StepRunner(log);
            var executed = new List<string>();
            var context = new AutomationContext(
                new IntPtr(1),
                new ActionKit(new FakeGameInput(), log),
                new Verifier(new FakeCapture(10, 10), new EmptyOcr()),
                log,
                () => true);

            var recipe = new Recipe("测试", new FakeStep("1", StepOutcome.Success, executed));

            StepRunResult result = runner.Run(recipe, context);

            Assert.Equal(StepOutcome.Aborted, result.Outcome);
            Assert.Empty(executed);
        }

        [Fact]
        public void StepRunner_WrapsStepExceptionAsFailure()
        {
            var log = new NullLogService();
            var runner = new StepRunner(log);
            var context = NewContext(log);

            StepRunResult result = runner.Run(
                new Recipe("测试", new ThrowingStep()), context);

            Assert.Equal(StepOutcome.Failed, result.Outcome);
            Assert.Equal("炸", result.FailedStepName);
        }

        private static AutomationContext NewContext(ILogService log)
            => new(
                new IntPtr(1),
                new ActionKit(new FakeGameInput(), log),
                new Verifier(new FakeCapture(10, 10), new EmptyOcr()),
                log);

        private static Mat Solid(int width, int height, byte value)
            => new(height, width, MatType.CV_8UC1, Scalar.All(value));

        private sealed class FakeStep : IAutomationStep
        {
            private readonly StepOutcome _outcome;
            private readonly List<string> _executed;

            public FakeStep(string name, StepOutcome outcome, List<string> executed)
            {
                Name = name;
                _outcome = outcome;
                _executed = executed;
            }

            public string Name { get; }

            public StepOutcome Execute(IAutomationContext context, CancellationToken token)
            {
                _executed.Add(Name);
                return _outcome;
            }
        }

        private sealed class ThrowingStep : IAutomationStep
        {
            public string Name => "炸";

            public StepOutcome Execute(IAutomationContext context, CancellationToken token)
                => throw new InvalidOperationException("步骤异常");
        }

        private sealed class FakeGameInput : IGameInputService
        {
            public int Calls { get; private set; }
            public (int X, int Y)? LastClick { get; private set; }
            public (int Count, uint Vk)? LastKeyRepeat { get; private set; }
            public (string Text, int Delay, bool AsKeyEvents)? LastText { get; private set; }

            public void SendForegroundKey(IntPtr hwnd, uint vk) => Calls++;
            public void SendForegroundText(IntPtr hwnd, string text) => Calls++;

            public void SendBackgroundKey(IntPtr hwnd, uint vk) => Calls++;

            public void SendBackgroundKeyHold(IntPtr hwnd, uint vk, int holdMs) => Calls++;

            public void SendBackgroundKeyRepeat(IntPtr hwnd, uint vk, int count)
            {
                Calls++;
                LastKeyRepeat = (count, vk);
            }

            public void SendBackgroundText(IntPtr hwnd, string text, int charDelayMs = 30,
                bool asKeyEvents = true)
            {
                Calls++;
                LastText = (text, charDelayMs, asKeyEvents);
            }

            public void SendBackgroundClick(IntPtr hwnd, int clientX, int clientY)
            {
                Calls++;
                LastClick = (clientX, clientY);
            }

            public void SendBackgroundMouseDown(IntPtr hwnd, BackgroundMouseButton button,
                int clientX, int clientY) => Calls++;

            public void SendBackgroundMouseUp(IntPtr hwnd, BackgroundMouseButton button,
                int clientX, int clientY) => Calls++;

            public void SendBackgroundMouseMove(IntPtr hwnd, BackgroundMouseButton button,
                int clientX, int clientY) => Calls++;

            public bool SendSystemMouseDown(IntPtr hwnd, BackgroundMouseButton button)
            {
                Calls++;
                return true;
            }

            public void SendSystemMouseUp(IntPtr hwnd, BackgroundMouseButton button) => Calls++;
        }

        private sealed class FakeCapture : IScreenCapture
        {
            private readonly int _width;
            private readonly int _height;

            public FakeCapture(int width, int height)
            {
                _width = width;
                _height = height;
            }

            public Mat Capture(IntPtr windowHandle)
                => new(_height, _width, MatType.CV_8UC3, Scalar.All(0));

            public Mat CaptureRegion(IntPtr windowHandle, Rectangle clientRect)
                => new(clientRect.Height, clientRect.Width, MatType.CV_8UC3, Scalar.All(0));
        }

        private sealed class EmptyOcr : IOcrEngine
        {
            public string TextToReturn { get; set; } = "";

            public OcrResult Recognize(Mat image)
            {
                var result = new OcrResult();
                if (!string.IsNullOrEmpty(TextToReturn))
                    result.Blocks.Add(new OcrTextBlock { Text = TextToReturn, Confidence = 0.99f });
                return result;
            }

            public OcrResult RecognizeLine(Mat image) => Recognize(image);

            public void WarmUpLine() { }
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
