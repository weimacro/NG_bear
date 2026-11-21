using NG_bear.core.Hud;
using NG_bear.core.Recognition;
using NG_bear.core.StateMachine;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// HUD 显隐规则：世界内才显示日志/地图；日志在聊天打开时隐藏；登录/加载中一律不显示。
    /// </summary>
    public class HudVisibilityPolicyTests
    {
        [Theory]
        // 世界内：聊天关闭才显示，聊天打开 / 聊天状态未知都隐藏
        [InlineData(true, GameState.InWorld, ChatWindowState.Closed, false, true)]
        [InlineData(true, GameState.InWorld, ChatWindowState.Open, false, false)]
        [InlineData(true, GameState.InWorld, ChatWindowState.Unknown, false, false)]
        // 登录界面 / 加载中：不显示
        [InlineData(true, GameState.Login, ChatWindowState.Unknown, false, false)]
        [InlineData(true, GameState.Unknown, ChatWindowState.Unknown, false, false)]
        // 控制台总开关
        [InlineData(false, GameState.InWorld, ChatWindowState.Closed, false, false)]
        [InlineData(false, GameState.Login, ChatWindowState.Unknown, false, false)]
        // 布局编辑强制显示
        [InlineData(false, GameState.InWorld, ChatWindowState.Open, true, true)]
        [InlineData(true, GameState.Login, ChatWindowState.Unknown, true, true)]
        public void ShouldShowLog_OnlyInWorldAndChatClosed(
            bool enabled,
            GameState gameState,
            ChatWindowState chatState,
            bool editMode,
            bool expected)
        {
            var policy = new HudVisibilityPolicy();

            Assert.Equal(expected, policy.ShouldShowLog(enabled, gameState, chatState, editMode));
        }

        [Theory]
        // 世界内 + 有数据 + 前台（坐标新鲜由时间戳保证，这里只测状态维度）
        [InlineData(true, GameState.InWorld, true, false, true)]
        [InlineData(true, GameState.InWorld, false, false, true)]   // 非前台时不算过期（切窗后会隐藏整窗）
        [InlineData(false, GameState.InWorld, true, false, false)]  // 没数据
        // 登录 / 加载中：即使有旧数据也不显示
        [InlineData(true, GameState.Login, true, false, false)]
        [InlineData(true, GameState.Unknown, true, false, false)]
        // 布局编辑强制显示
        [InlineData(false, GameState.Login, true, true, true)]
        public void ShouldShowMap_OnlyInWorldWithData(
            bool hasData,
            GameState gameState,
            bool gameForeground,
            bool editMode,
            bool expected)
        {
            var policy = new HudVisibilityPolicy();
            policy.MarkCoordinateFound();   // 坐标刚识别到（新鲜），本测试只验证状态维度

            Assert.Equal(expected, policy.ShouldShowMap(hasData, gameState, gameForeground, editMode));
        }

        [Fact]
        public void Map_HidesWhenCoordinateBecomesStale()
        {
            var policy = new HudVisibilityPolicy();

            // 从没识别过坐标：过期
            Assert.False(policy.ShouldShowMap(true, GameState.InWorld, true, false));
        }
    }
}
