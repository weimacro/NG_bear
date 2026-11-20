using System;

namespace NG_bear.core.Plugins
{
    /// <summary>
    /// 可选「后台输入兼容层」插件的契约。
    ///
    /// 主程序遵守项目规则：不注入、不 hook、不读写游戏进程内存。
    /// 需要后台导航的用户可以自行安装插件（%AppData%\NG_bear\plugins）：
    /// 注入与 API 拦截全部由插件负责，主程序只通过本接口调用；
    /// 插件不存在时，所有后台兼容入口保持不可用。
    /// </summary>
    public interface IInputCompatPlugin
    {
        string DisplayName { get; }

        /// <summary>实现能力说明，显示在插件页的副文本里。</summary>
        string Description { get; }

        bool IsInjected { get; }

        bool IsEnabled { get; }

        int ProcessId { get; }

        string LastMessage { get; }

        /// <summary>把兼容层装进目标游戏进程（插件自己决定怎么做）。</summary>
        bool Inject(IntPtr gameHwnd);

        /// <summary>开关兼容层；关闭后目标进程应立即恢复原生行为。</summary>
        bool SetEnabled(bool enabled);
    }
}
