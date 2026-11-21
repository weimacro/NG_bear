using System.Drawing;

namespace NG_bear.core.Input
{
    public interface IInputSimulator
    {
        // 移动鼠标到屏幕坐标 (物理像素)
        void MoveMouseTo(int screenX, int screenY);

        // 在当前位置左键单击
        void LeftClick();

        // 在当前位置左键双击
        void LeftDoubleClick();

        // 模拟键盘输入一段文本（逐字符键入，段间停顿由 keyDelayMs 控制）
        void TypeText(string text, int keyDelayMs = 40);

        // 按下并释放一个功能键 (如 Backspace, Enter, Tab)
        void PressKey(uint virtualKeyCode);

        // 连续按同一个键 count 次（一次批量发送，用于清空输入框）
        void PressKeyRepeat(uint virtualKeyCode, int count);
    }
}
