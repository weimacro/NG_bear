using NG_bear.core.Hud;
using NG_bear.core.Recognition;
using NG_bear.core.StateMachine;
using Xunit;

namespace NG_bear.Tests
{
    public class HudVisibilityPolicyTests
    {
        [Theory]
        [InlineData(true, GameState.InWorld, ChatWindowState.Closed, false, true)]
        [InlineData(true, GameState.InWorld, ChatWindowState.Open, false, false)]
        [InlineData(true, GameState.InWorld, ChatWindowState.Unknown, false, false)]
        [InlineData(true, GameState.Login, ChatWindowState.Unknown, false, true)]
        [InlineData(true, GameState.Unknown, ChatWindowState.Unknown, false, true)]
        [InlineData(false, GameState.InWorld, ChatWindowState.Closed, false, false)]
        [InlineData(false, GameState.Login, ChatWindowState.Unknown, false, false)]
        [InlineData(false, GameState.InWorld, ChatWindowState.Open, true, true)]
        public void ShouldShowLog_CombinesMasterSwitchGameStateAndChatState(
            bool enabled,
            GameState gameState,
            ChatWindowState chatState,
            bool editMode,
            bool expected)
        {
            var policy = new HudVisibilityPolicy();

            Assert.Equal(expected, policy.ShouldShowLog(enabled, gameState, chatState, editMode));
        }
    }
}
