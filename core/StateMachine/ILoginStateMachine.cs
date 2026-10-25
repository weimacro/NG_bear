using System;

namespace NG_bear.core.StateMachine
{
    public interface ILoginStateMachine
    {
        // true = 进入登录界面，false = 离开登录界面
        event Action<bool>? LoginStateChanged;

        // 检测到用户点了登录按钮（登录界面必然切走）：HUD 可以立刻收掉，
        // 不用等 LoginStateChanged 的隐藏确认
        event Action? LoginButtonClicked;

        // 登录界面「用户名输入框」的屏幕矩形（物理像素），识别到登录界面时更新。
        // 账号 HUD 用它把按钮贴到输入框右端、面板挂在输入框正下方。
        event Action<System.Drawing.Rectangle>? LoginInputBoundsChanged;

        // 启动后台识别循环
        void Start();

        // 停止后台识别循环
        void Stop();
    }
}
