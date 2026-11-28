using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Edamichi;

internal static class NativeMethods
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    /// <summary>最大化したウィンドウが画面外にはみ出す幅 (DIP)。リサイズ枠 + 余白。</summary>
    public static double MaximizedOverhang(Window w)
    {
        const int SM_CXSIZEFRAME = 32, SM_CXPADDEDBORDER = 92;
        var px = GetSystemMetrics(SM_CXSIZEFRAME) + GetSystemMetrics(SM_CXPADDEDBORDER);
        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(w).DpiScaleX;
        return px / (scale <= 0 ? 1 : scale);
    }

    /// <summary>Windows 10/11 のタイトルバーをダークにする。</summary>
    public static void UseDarkTitleBar(Window w)
    {
        void Apply()
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            int on = App.IsDark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));
        }
        if (new WindowInteropHelper(w).Handle != IntPtr.Zero) Apply();
        else w.SourceInitialized += (_, _) => Apply();
    }
}
