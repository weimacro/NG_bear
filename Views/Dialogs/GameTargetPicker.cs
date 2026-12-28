using NG_bear.core.MultiInstance;
using NG_bear.core.Window;
using System;
using System.Collections.Generic;
using System.Windows;

namespace NG_bear.Views.Dialogs
{
    /// <summary>
    /// 选择脚本运行的目标游戏窗口：只开一个直接用，多开才弹选择框。
    /// 主窗口脚本页和脚本编辑器窗口共用这一份逻辑。
    /// </summary>
    internal static class GameTargetPicker
    {
        public static IntPtr Resolve(Window? owner, IWindowManager windowManager, GameInstanceManager instances)
        {
            IReadOnlyList<IntPtr> windows = windowManager.GetAllGameWindows();
            if (windows.Count == 0) return IntPtr.Zero;

            if (!GameWindowSelector.RequiresChoice(windows.Count))
                return windows[0];

            var picker = new GameWindowPickerWindow(
                windowManager, windows, instances.ActiveInstance?.Hwnd ?? IntPtr.Zero);

            if (owner != null && owner.IsVisible)
                picker.Owner = owner;

            return picker.ShowDialog() == true ? picker.SelectedHwnd : IntPtr.Zero;
        }
    }
}
