using NG_bear.core.Window;
using System;
using System.Collections.Generic;
using System.Text;
using System.Windows.Input;
using Wpf.Ui.Controls;
using static NG_bear.core.Platform.NativeMethods;

namespace NG_bear.Views.Dialogs
{
    /// <summary>选择弹窗里的一行：一个游戏窗口。</summary>
    public sealed class GameWindowChoice
    {
        public GameWindowChoice(IntPtr hwnd, int index, string title, bool foreground)
        {
            Hwnd = hwnd;
            Title = title;
            Detail = foreground
                ? $"0x{hwnd.ToInt64():X} · 第 {index} 个窗口 · 前台"
                : $"0x{hwnd.ToInt64():X} · 第 {index} 个窗口";
        }

        public IntPtr Hwnd { get; }

        public string Title { get; }

        public string Detail { get; }
    }

    /// <summary>
    /// 多开时启动独立任务：让用户选择本次要操作的游戏窗口。
    /// 默认选中当前前台实例，避免用户每次都要重新点。
    /// </summary>
    public partial class GameWindowPickerWindow : FluentWindow
    {
        public GameWindowPickerWindow(
            IWindowManager windowManager,
            IReadOnlyList<IntPtr> windows,
            IntPtr preferred)
        {
            InitializeComponent();

            var choices = new List<GameWindowChoice>(windows.Count);
            for (int i = 0; i < windows.Count; i++)
            {
                IntPtr hwnd = windows[i];
                choices.Add(new GameWindowChoice(
                    hwnd, i + 1, ReadTitle(hwnd), windowManager.IsForeground(hwnd)));
            }

            WindowList.ItemsSource = choices;

            int index = GameWindowSelector.PickDefaultIndex(windows, preferred);
            if (index >= 0)
                WindowList.SelectedIndex = index;

            ConfirmButton.IsEnabled = SelectedHwnd != IntPtr.Zero;
        }

        /// <summary>用户选中的窗口句柄；取消或未选时为 0。</summary>
        public IntPtr SelectedHwnd => (WindowList.SelectedItem as GameWindowChoice)?.Hwnd ?? IntPtr.Zero;

        private void OnSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
            => ConfirmButton.IsEnabled = SelectedHwnd != IntPtr.Zero;

        private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (SelectedHwnd == IntPtr.Zero) return;
            DialogResult = true;
        }

        private void OnConfirmClick(object sender, System.Windows.RoutedEventArgs e)
        {
            if (SelectedHwnd == IntPtr.Zero) return;
            DialogResult = true;
        }

        private void OnCancelClick(object sender, System.Windows.RoutedEventArgs e)
            => DialogResult = false;

        /// <summary>读窗口标题；标题为空（部分游戏窗口）时退化为句柄，避免列表出现空行。</summary>
        private static string ReadTitle(IntPtr hwnd)
        {
            int length = GetWindowTextLengthW(hwnd);
            if (length > 0)
            {
                var title = new StringBuilder(length + 1);
                GetWindowTextW(hwnd, title, title.Capacity);
                if (title.Length > 0) return title.ToString();
            }

            return $"游戏窗口 0x{hwnd.ToInt64():X}";
        }
    }
}
