using System;
using System.Threading;
using NG_bear.core.Recognition;

namespace NG_bear.core.Hud
{
    /// <summary>
    /// HUD 的纯显隐规则。
    ///
    /// 显隐只由「该 HUD 对应的识别结果」决定，不经过状态机：
    ///   - 账号 HUD：登录界面识别器是否可见（由 HudManager 直接用 AnchorRect 判断）；
    ///   - 日志 HUD：聊天识别器的实时结果（聊天打开就隐藏）；
    ///   - 地图 HUD：坐标识别的新鲜度（坐标超时自动收起）。
    /// 状态机只用于判断「功能是否可用」（如自动化/坐标识别能否执行），不参与 HUD 显隐。
    /// </summary>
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
        /// 地图 HUD：有坐标且坐标新鲜就显示（超时收起），布局编辑时强制显示。
        /// 不依赖状态机——坐标识别器自己在登录界面不产出坐标，地图自然不显示。
        /// </summary>
        public bool ShouldShowMap(bool hasData, bool gameForeground, bool editMode)
            => editMode || (hasData && IsCoordinateFresh(gameForeground));

        /// <summary>
        /// 日志 HUD：聊天窗口关闭（且总开关开启）时显示；聊天打开/未知时隐藏；
        /// 布局编辑时强制显示。聊天识别器 50ms 出结果，显隐实时跟随。
        /// </summary>
        public bool ShouldShowLog(bool enabled, ChatWindowState chatState, bool editMode)
            => editMode || (enabled && chatState == ChatWindowState.Closed);

        private bool IsCoordinateFresh(bool gameForeground)
            => !gameForeground
               || Environment.TickCount64 - Interlocked.Read(ref _lastCoordFoundAt) <= MapStaleMs;
    }
}
