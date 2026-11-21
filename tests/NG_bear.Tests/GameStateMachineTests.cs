using NG_bear.core.Capture;
using NG_bear.core.Logging;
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
    /// <summary>
    /// 长 / 短线调度与能力门控。假匹配器按模板对象设置置信度并统计调用，
    /// 不依赖真实屏幕、窗口或图像内容。
    /// </summary>
    public class GameStateMachineTests
    {
        [Fact]
        public void Unknown_DeniesAllCapabilitiesAndNeverRunsShortLine()
        {
            StateTemplate loginAnchor = Template("login_anchor");
            StateTemplate loginDetail = Template("login_detail");
            var matcher = new FakeTemplateMatcher();
            using var machine = CreateMachine(matcher,
                new StateDefinition(
                    GameState.Login,
                    longLine: new[] { loginAnchor },
                    shortLine: new[] { loginDetail },
                    GameCapability.Coordinates));

            machine.Start();

            WaitFor(() => matcher.Calls(loginAnchor) >= 2);
            Assert.Equal(GameState.Unknown, machine.CurrentState);
            Assert.Null(machine.CurrentDetail);
            Assert.Equal(0, matcher.Calls(loginDetail));
            Assert.All(Enum.GetValues<GameCapability>(),
                capability => Assert.False(machine.CanExecute(capability)));
        }

        [Fact]
        public void InWorld_RunsOnlyCurrentShortLineWhileLongLineContinues()
        {
            StateTemplate loginAnchor = Template("login_anchor");
            StateTemplate loginDetail = Template("login_detail");
            StateTemplate worldAnchor = Template("world_anchor");
            StateTemplate worldDetail = Template("world_detail");
            var matcher = new FakeTemplateMatcher();
            matcher.SetConfidence(loginAnchor, 0.82);
            matcher.SetConfidence(worldAnchor, 0.93);
            matcher.SetConfidence(worldDetail, 0.96);

            using var machine = CreateMachine(matcher,
                new StateDefinition(
                    GameState.Login,
                    longLine: new[] { loginAnchor },
                    shortLine: new[] { loginDetail }),
                new StateDefinition(
                    GameState.InWorld,
                    longLine: new[] { worldAnchor },
                    shortLine: new[] { worldDetail },
                    GameCapability.Coordinates));

            machine.Start();

            WaitFor(() =>
                machine.CurrentState == GameState.InWorld
                && machine.CurrentDetail == "world_detail"
                && matcher.Calls(worldDetail) >= 2
                && matcher.Calls(worldAnchor) >= 2
                && matcher.Calls(loginAnchor) >= 2);

            Assert.Equal(0, matcher.Calls(loginDetail));
            Assert.All(Enum.GetValues<GameCapability>(),
                capability => Assert.True(machine.CanExecute(capability)));
        }

        [Fact]
        public void StateSwitch_StopsPreviousShortLineAndAppliesNewCapabilities()
        {
            StateTemplate loginAnchor = Template("login_anchor");
            StateTemplate loginDetail = Template("login_detail");
            StateTemplate worldAnchor = Template("world_anchor");
            StateTemplate worldDetail = Template("world_detail");
            var matcher = new FakeTemplateMatcher();
            matcher.SetConfidence(worldAnchor, 0.95);
            matcher.SetConfidence(worldDetail, 0.90);

            using var machine = CreateMachine(matcher,
                new StateDefinition(
                    GameState.Login,
                    longLine: new[] { loginAnchor },
                    shortLine: new[] { loginDetail }),
                new StateDefinition(
                    GameState.InWorld,
                    longLine: new[] { worldAnchor },
                    shortLine: new[] { worldDetail },
                    GameCapability.Coordinates));

            machine.Start();
            WaitFor(() => matcher.Calls(worldDetail) >= 1);

            matcher.SetConfidence(worldAnchor, 0);
            matcher.SetConfidence(loginAnchor, 0.96);
            matcher.SetConfidence(loginDetail, 0.91);

            WaitFor(() =>
                machine.CurrentState == GameState.Login
                && machine.CurrentDetail == "login_detail");

            int previousWorldDetailCalls = matcher.Calls(worldDetail);
            Thread.Sleep(120);

            Assert.Equal(previousWorldDetailCalls, matcher.Calls(worldDetail));
            Assert.All(Enum.GetValues<GameCapability>(),
                capability => Assert.False(machine.CanExecute(capability)));
        }

        [Fact]
        public void LongLineLoss_ClearsDetailStopsShortLineAndRevokesCapabilities()
        {
            StateTemplate worldAnchor = Template("world_anchor");
            StateTemplate worldDetail = Template("world_detail");
            var matcher = new FakeTemplateMatcher();
            matcher.SetConfidence(worldAnchor, 0.95);
            matcher.SetConfidence(worldDetail, 0.90);

            using var machine = CreateMachine(matcher,
                new StateDefinition(
                    GameState.InWorld,
                    longLine: new[] { worldAnchor },
                    shortLine: new[] { worldDetail },
                    GameCapability.Coordinates));

            machine.Start();
            WaitFor(() => machine.CurrentDetail == "world_detail");

            matcher.SetConfidence(worldAnchor, 0);

            WaitFor(() => machine.CurrentState == GameState.Unknown);
            int previousWorldDetailCalls = matcher.Calls(worldDetail);
            Thread.Sleep(120);

            Assert.Null(machine.CurrentDetail);
            Assert.Equal(previousWorldDetailCalls, matcher.Calls(worldDetail));
            Assert.All(Enum.GetValues<GameCapability>(),
                capability => Assert.False(machine.CanExecute(capability)));
        }

        private static StateTemplate Template(string id)
            => new(id, new Mat(4, 4, MatType.CV_8UC3, Scalar.All(0)));

        private static GameStateMachine CreateMachine(
            FakeTemplateMatcher matcher,
            params StateDefinition[] definitions)
            => new(
                definitions,
                new TestFrameProvider(),
                matcher,
                new NullLogService());

        private static void WaitFor(Func<bool> condition)
            => Assert.True(
                SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(4)),
                "等待调度器到达预期状态超时");

        private sealed class FakeTemplateMatcher : ITemplateMatcher
        {
            private readonly ConcurrentDictionary<Mat, double> _confidences =
                new(ReferenceEqualityComparer.Instance);
            private readonly ConcurrentDictionary<Mat, int> _calls =
                new(ReferenceEqualityComparer.Instance);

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
                _calls.AddOrUpdate(templateImage, 1, (_, count) => count + 1);
                double confidence = _confidences.TryGetValue(
                    templateImage, out double value) ? value : 0;
                return new MatchResult
                {
                    IsFound = confidence >= threshold,
                    Confidence = confidence,
                };
            }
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
