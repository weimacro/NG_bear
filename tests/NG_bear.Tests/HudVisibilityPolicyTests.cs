using NG_bear.core.Hud;
using NG_bear.core.Recognition;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// HUD 显隐规则（不经过状态机）：
    ///   - 日志 HUD 只跟随聊天识别结果：聊天打开就隐藏，关闭就显示；
    ///   - 地图 HUD 只跟随坐标识别新鲜度：有坐标就显示，超时收起；
    ///   - 布局编辑时都强制显示。
    /// </summary>
    public class HudVisibilityPolicyTests
    {
        [Theory]
        // 聊天关闭才显示，聊天打开 / 状态未知都隐藏
        [InlineData(true, ChatWindowState.Closed, false, true)]
        [InlineData(true, ChatWindowState.Open, false, false)]
        [InlineData(true, ChatWindowState.Unknown, false, false)]
        // 控制台总开关
        [InlineData(false, ChatWindowState.Closed, false, false)]
        // 布局编辑强制显示
        [InlineData(false, ChatWindowState.Open, true, true)]
        [InlineData(true, ChatWindowState.Unknown, true, true)]
        public void ShouldShowLog_FollowsChatRecognizer(
            bool enabled,
            ChatWindowState chatState,
            bool editMode,
            bool expected)
        {
            var policy = new HudVisibilityPolicy();

            Assert.Equal(expected, policy.ShouldShowLog(enabled, chatState, editMode));
        }

        [Theory]
        [InlineData(true, true, false, true)]    // 有数据 + 坐标新鲜
        [InlineData(false, true, false, false)]  // 没数据
        [InlineData(false, true, true, true)]    // 布局编辑强制显示
        [InlineData(true, false, false, true)]   // 非前台时不算过期（整窗切走会隐藏）
        public void ShouldShowMap_FollowsCoordinateFreshness(
            bool hasData,
            bool gameForeground,
            bool editMode,
            bool expected)
        {
            var policy = new HudVisibilityPolicy();
            policy.MarkCoordinateFound();   // 坐标刚识别到（新鲜）

            Assert.Equal(expected, policy.ShouldShowMap(hasData, gameForeground, editMode));
        }

        [Fact]
        public void Map_HidesWhenCoordinateBecomesStale()
        {
            var policy = new HudVisibilityPolicy();

            // 从没识别过坐标：过期
            Assert.False(policy.ShouldShowMap(true, true, false));
        }
    }
}
