using System;

namespace NG_bear.core.StateMachine
{
    public interface ILoginStateMachine
    {
        // true = 进入登录界面，false = 离开登录界面
        event Action<bool>? LoginStateChanged;

        // 启动后台识别循环
        void Start();

        // 停止后台识别循环
        void Stop();
    }
}
