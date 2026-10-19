using System;
using System.Drawing;

namespace NG_bear.core.Input
{
    public interface IInputSimulator
    {
        // 移动鼠标到屏幕坐标 (物理像素)
        void MoveMouseTo(int screenX, int screenY);

        // 在当前位置左键单击
        void LeftClick();

        // 在当前位置左键双击 (用于全选输入框内容)
        void LeftDoubleClick();

        // 模拟键盘输入一段文本 (逐字符键入)
        void TypeText(string text);

        // 按下并释放一个功能键 (如 Backspace, Enter, Tab)
        void PressKey(uint virtualKeyCode);
    }
}