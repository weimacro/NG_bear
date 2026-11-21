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
        /// 地图 HUD 只在「世界内 + 有坐标 + 坐标新鲜」时显示；布局编辑时强制显示。
        /// 登录界面、加载中（Unknown）一律不显示地图。
        /// </summary>
        public bool ShouldShowMap(
            bool hasData,
            GameState gameState,
            bool gameForeground,
            bool editMode)
            => editMode
               || (gameState == GameState.InWorld && hasData && IsCoordinateFresh(gameForeground));

        /// <summary>
        /// 日志 HUD 只在世界内显示；聊天窗口打开时隐藏；布局编辑时强制显示。
        /// 登录界面 / 加载中不显示（它不是世界内的信息层）。
        /// </summary>
        public bool ShouldShowLog(
            bool enabled,
            GameState gameState,
            ChatWindowState chatState,
            bool editMode)
            => editMode
               || (enabled
                   && gameState == GameState.InWorld
                   && chatState == ChatWindowState.Closed);

        private bool IsCoordinateFresh(bool gameForeground)
            => !gameForeground
               || Environment.TickCount64 - Interlocked.Read(ref _lastCoordFoundAt) <= MapStaleMs;
    }
}
