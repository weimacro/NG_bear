using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace NG_bear.core.Window
{
    /// <summary>
    /// 给 WPF 窗口开启「逐像素透明」，用来做「半透明底 + 清晰文字」的 HUD。
    /// 刻意不走 WPF 的 AllowsTransparency：那条路是分层窗口（UpdateLayeredWindow），
    /// Windows 不允许子窗口用，一旦 SetParent 成游戏子窗口，整个窗口就没有像素了。
    /// 这里改成让 DWM 接管合成：WPF 渲染层的底色设成透明，再让窗口边缘扩展覆盖整个客户区。
    /// </summary>
    public static class DwmGlass
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS
        {
            public int cxLeftWidth;
            public int cxRightWidth;
            public int cyTopHeight;
            public int cyBottomHeight;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

        /// <summary>
        /// 在窗口的 SourceInitialized 之后调用（那时才拿得到 HWND）。
        /// 参数写成 System.Windows.Window：本文件的命名空间也叫 Window，直接用 Window 会撞名。
        /// </summary>
        public static void Enable(System.Windows.Window window)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            var hwndSource = HwndSource.FromHwnd(hwnd);
            if (hwndSource?.CompositionTarget == null) return;

            // 1. WPF 渲染层的底色改成透明：内容里的透明像素交给 DWM 合成，而不是被填成黑色
            ((HwndTarget)hwndSource.CompositionTarget).BackgroundColor = Colors.Transparent;

            // 2. 把窗口边缘扩展到整个客户区（-1 表示整窗），强制 DWM 对这块区域做透明合成
            var margins = new MARGINS { cxLeftWidth = -1 };
            int hr = DwmExtendFrameIntoClientArea(hwnd, ref margins);

            // 返回非 0 说明 DWM 没接受这次设置，透明不会生效
            if (hr != 0)
                System.Diagnostics.Debug.WriteLine(
                    $"[DwmGlass] DwmExtendFrameIntoClientArea 失败 HRESULT=0x{hr:X8}，透明不生效");
        }
    }
}
