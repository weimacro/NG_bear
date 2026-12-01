using NG_bear.core.Hud;
using NG_bear.core.Recognition;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// HUD 显隐规则：
    ///   - 日志 HUD 只跟随聊天识别结果：聊天打开就隐藏，关闭就显示；
    ///     钓鱼界面游戏会隐藏聊天按钮（识别为 Unknown），此时仍保持显示；
    ///   - 地图 HUD 必须处于游戏主界面状态，且跟随坐标识别新鲜度：有坐标就显示，超时收起；
    ///   - 布局编辑时强制显示（地图仍要求主界面状态）。
    /// </summary>
    public class HudVisibilityPolicyTests
    {
        [Theory]
        // 非钓鱼：聊天关闭才显示，聊天打开 / 状态未知都隐藏
        [InlineData(true, ChatWindowState.Closed, false, false, true)]
        [InlineData(true, ChatWindowState.Open, false, false, false)]
        [InlineData(true, ChatWindowState.Unknown, false, false, false)]
        // 钓鱼：游戏隐藏快捷栏导致聊天识别 Unknown，日志 HUD 仍显示；真正打开聊天仍隐藏
        [InlineData(true, ChatWindowState.Unknown, false, true, true)]
        [InlineData(true, ChatWindowState.Open, false, true, false)]
        [InlineData(true, ChatWindowState.Closed, false, true, true)]
        // 控制台总开关
        [InlineData(false, ChatWindowState.Closed, false, false, false)]
        [InlineData(false, ChatWindowState.Unknown, false, true, false)]
        // 布局编辑强制显示
        [InlineData(false, ChatWindowState.Open, true, false, true)]
        [InlineData(true, ChatWindowState.Unknown, true, false, true)]
        public void ShouldShowLog_FollowsChatRecognizer(
            bool enabled,
            ChatWindowState chatState,
            bool editMode,
            bool fishing,
            bool expected)
        {
            var policy = new HudVisibilityPolicy();

            Assert.Equal(expected, policy.ShouldShowLog(enabled, chatState, editMode, fishing));
        }

        [Theory]
        [InlineData(true, true, true, false, true)]     // 世界内 + 有数据 + 坐标新鲜
        [InlineData(true, false, true, false, false)]   // 世界内但没数据
        [InlineData(true, false, true, true, true)]     // 世界内布局编辑强制显示
        [InlineData(true, true, false, false, true)]    // 非前台时不算过期（整窗切走会隐藏）
        [InlineData(false, true, true, false, false)]   // 登录界面：有旧坐标也隐藏
        [InlineData(false, true, true, true, false)]    // 登录界面：布局编辑也不显示地图
        public void ShouldShowMap_RequiresInWorldAndCoordinateFreshness(
            bool inWorld,
            bool hasData,
            bool gameForeground,
            bool editMode,
            bool expected)
        {
            var policy = new HudVisibilityPolicy();
            policy.MarkCoordinateFound();   // 坐标刚识别到（新鲜）

            Assert.Equal(expected, policy.ShouldShowMap(inWorld, hasData, gameForeground, editMode));
        }

        [Fact]
        public void Map_HidesWhenCoordinateBecomesStale()
        {
            var policy = new HudVisibilityPolicy();

            // 世界内，但从没识别过坐标：过期
            Assert.False(policy.ShouldShowMap(true, true, true, false));
        }
    }
}
