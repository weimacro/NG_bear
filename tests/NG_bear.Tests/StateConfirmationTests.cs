using NG_bear.core.StateMachine;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 状态确认/迟滞：只允许「连续多轮同一结论」改变状态，防止单帧抖动导致能力门控反复开关。
    /// </summary>
    public class StateConfirmationTests
    {
        [Fact]
        public void SingleNewObservation_DoesNotSwitch()
        {
            var confirmation = new StateConfirmation(enterFrames: 2);

            Assert.Null(confirmation.Observe(GameState.Login));
            Assert.Equal(GameState.Unknown, confirmation.Current);
        }

        [Fact]
        public void TwoConsecutiveObservations_SwitchOnce()
        {
            var confirmation = new StateConfirmation(enterFrames: 2);

            Assert.Null(confirmation.Observe(GameState.Login));
            Assert.Equal(GameState.Login, confirmation.Observe(GameState.Login));
            Assert.Equal(GameState.Login, confirmation.Current);

            // 已稳定后不再重复发布
            Assert.Null(confirmation.Observe(GameState.Login));
        }

        [Fact]
        public void FlappingObservations_NeverSwitch()
        {
            var confirmation = new StateConfirmation(enterFrames: 2);

            for (int i = 0; i < 5; i++)
            {
                Assert.Null(confirmation.Observe(GameState.Login));
                Assert.Null(confirmation.Observe(GameState.Unknown));
            }

            Assert.Equal(GameState.Unknown, confirmation.Current);
        }

        [Fact]
        public void InterleavedCandidates_RestartCounting()
        {
            var confirmation = new StateConfirmation(enterFrames: 2);

            Assert.Null(confirmation.Observe(GameState.Login));     // 候选 Login(1)
            Assert.Null(confirmation.Observe(GameState.InWorld));   // 换候选 InWorld(1)
            Assert.Null(confirmation.Observe(GameState.Login));     // 换回 Login(1)
            Assert.Equal(GameState.Login, confirmation.Observe(GameState.Login)); // Login(2) → 切换

            Assert.Equal(GameState.Login, confirmation.Current);
        }

        [Fact]
        public void LosingEvidence_AlsoRequiresConfirmation()
        {
            var confirmation = new StateConfirmation(enterFrames: 2);
            confirmation.Observe(GameState.InWorld);
            confirmation.Observe(GameState.InWorld);

            Assert.Null(confirmation.Observe(GameState.Unknown));
            Assert.Equal(GameState.Unknown, confirmation.Observe(GameState.Unknown));
            Assert.Equal(GameState.Unknown, confirmation.Current);
        }

        [Fact]
        public void Reset_DoesNotEmitSwitch()
        {
            var confirmation = new StateConfirmation(enterFrames: 2);
            confirmation.Observe(GameState.InWorld);
            confirmation.Observe(GameState.InWorld);

            confirmation.Reset(GameState.Unknown);

            Assert.Equal(GameState.Unknown, confirmation.Current);
            Assert.Null(confirmation.Observe(GameState.InWorld));
        }
    }
}
