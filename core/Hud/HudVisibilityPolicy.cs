using System;
using System.Threading;
using NG_bear.core.Recognition;

namespace NG_bear.core.Hud
{
    /// <summary>
    /// HUD 的纯显隐规则。
    ///
    /// 显隐由「该 HUD 对应的识别结果」决定：
    ///   - 账号 HUD：登录界面识别器是否可见（由 HudManager 直接用 AnchorRect 判断）；
    ///   - 日志 HUD：聊天识别器的实时结果（聊天打开就隐藏；钓鱼界面 HUD 被游戏隐藏时保持显示）；
    ///   - 地图 HUD：必须处于游戏主界面状态，且坐标新鲜（超时自动收起）。
    /// 状态机只用于判断「功能是否可用」（如自动化 / 坐标识别能否执行），
    /// 其中地图 HUD 额外要求主界面状态，避免登录界面残留旧坐标时仍然显示。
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
        /// 地图 HUD：只有游戏主界面状态（InWorld）才允许显示，且坐标新鲜；
        /// 布局编辑时也必须在主界面状态下才强制显示。
        /// </summary>
        public bool ShouldShowMap(bool inWorld, bool hasData, bool gameForeground, bool editMode)
            => inWorld && (editMode || (hasData && IsCoordinateFresh(gameForeground)));

        /// <summary>
        /// 日志 HUD：聊天窗口关闭（且总开关开启）时显示；聊天打开时隐藏；
        /// 布局编辑时强制显示。聊天识别器 50ms 出结果，显隐实时跟随。
        ///
        /// 钓鱼界面例外：钓鱼时游戏会把快捷栏/聊天按钮一起隐藏，聊天识别会变成 Unknown，
        /// 但这不是玩家打开了聊天。此时只要没检测到聊天打开，就继续显示日志 HUD；
        /// 真正打开聊天（Open）仍然隐藏，保持“跟随聊天窗口显隐”的语义。
        /// </summary>
        public bool ShouldShowLog(bool enabled, ChatWindowState chatState, bool editMode, bool fishing)
            => editMode
               || (enabled && (chatState == ChatWindowState.Closed
                               || (fishing && chatState == ChatWindowState.Unknown)));

        private bool IsCoordinateFresh(bool gameForeground)
            => !gameForeground
               || Environment.TickCount64 - Interlocked.Read(ref _lastCoordFoundAt) <= MapStaleMs;
    }
}
