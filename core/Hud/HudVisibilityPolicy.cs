using System;
using System.Threading;
using NG_bear.core.Recognition;
using NG_bear.core.StateMachine;

namespace NG_bear.core.Hud
{
    /// HUD 的纯显隐规则；识别状态由各识别器持有，不在此保存聊天或登录状态。
    public class HudVisibilityPolicy
    {
        // 识别不到坐标超过 1 秒就把地图 HUD 收起来
        public const int MapStaleMs = 1000;

        // 最近一次成功识别到坐标的时间戳（Environment.TickCount64，识别线程写、UI 线程读）
        private long _lastCoordFoundAt;

        /// <summary>坐标识别成功：地图显隐按这个时间戳判断坐标是否新鲜</summary>
        public void MarkCoordinateFound()
            => Interlocked.Exchange(ref _lastCoordFoundAt, Environment.TickCount64);

        /// <summary>
        /// 地图 HUD 的显隐只看「有没有坐标」这一条业务规则。
        /// 布局编辑时强制显示；游戏在前台时坐标超过 1 秒未更新就收起。
        /// </summary>
        public bool ShouldShowMap(bool hasData, bool gameForeground, bool editMode)
            => (hasData && IsCoordinateFresh(gameForeground)) || editMode;

        /// <summary>
        /// 日志 HUD：世界内跟随聊天窗口，非世界内默认显示；控制台总开关始终生效。
        /// </summary>
        public bool ShouldShowLog(
            bool enabled,
            GameState gameState,
            ChatWindowState chatState,
            bool editMode)
            => editMode || (enabled
                && (gameState != GameState.InWorld || chatState == ChatWindowState.Closed));

        private bool IsCoordinateFresh(bool gameForeground)
            => !gameForeground
               || Environment.TickCount64 - Interlocked.Read(ref _lastCoordFoundAt) <= MapStaleMs;
    }
}
