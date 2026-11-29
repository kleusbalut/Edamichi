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

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    /// <summary>ダブルクリックとみなす間隔 (Windows の設定)。</summary>
    public static TimeSpan DoubleClickTime => TimeSpan.FromMilliseconds(GetDoubleClickTime());

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);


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

    /// <summary>
    /// 指定した位置を含む画面の作業領域 (タスクバーなどを除いた範囲) を DIP で返す。
    /// 位置を指定しない (NaN) ときはメインの画面を返す。
    /// </summary>
    public static Rect WorkAreaAt(double dipX, double dipY)
    {
        const uint MONITOR_DEFAULTTOPRIMARY = 1, MONITOR_DEFAULTTONEAREST = 2;
        // Window.Left/Top と同じ座標系 (メインの画面の拡大率を基準にした DIP) で扱う
        var scale = PrimaryScale();
        var hasPos = !double.IsNaN(dipX) && !double.IsNaN(dipY);
        var pt = hasPos
            ? new POINT { X = (int)Math.Round(dipX * scale), Y = (int)Math.Round(dipY * scale) }
            : default;
        var mon = MonitorFromPoint(pt, hasPos ? MONITOR_DEFAULTTONEAREST : MONITOR_DEFAULTTOPRIMARY);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref mi)) return SystemParameters.WorkArea;
        var w = mi.rcWork;
        return new Rect(w.Left / scale, w.Top / scale, (w.Right - w.Left) / scale, (w.Bottom - w.Top) / scale);
    }

    /// <summary>メインの画面の拡大率。</summary>
    private static double PrimaryScale()
    {
        const int SM_CXSCREEN = 0;
        var px = GetSystemMetrics(SM_CXSCREEN);
        var dip = SystemParameters.PrimaryScreenWidth;
        return px <= 0 || dip <= 0 ? 1 : px / dip;
    }

    /// <summary>
    /// ウィンドウの位置とサイズを、表示される画面の作業領域に収める。
    /// (画面より大きい既定のサイズや、別の環境で保存した位置で、タブバーが画面の外に出ないように)
    /// </summary>
    public static void FitToWorkArea(Window w, double left, double top)
    {
        var a = WorkAreaAt(left, top);
        if (a.Width <= 0 || a.Height <= 0) return;

        var width = Math.Min(w.Width, a.Width);
        var height = Math.Min(w.Height, a.Height);
        if (!double.IsNaN(w.MinWidth)) width = Math.Max(width, Math.Min(w.MinWidth, a.Width));
        if (!double.IsNaN(w.MinHeight)) height = Math.Max(height, Math.Min(w.MinHeight, a.Height));

        // 位置の指定がなければ、その画面の中央に置く
        if (double.IsNaN(left) || double.IsNaN(top))
        {
            left = a.Left + (a.Width - width) / 2;
            top = a.Top + (a.Height - height) / 2;
        }

        w.Width = width;
        w.Height = height;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = Math.Max(a.Left, Math.Min(left, a.Right - width));
        w.Top = Math.Max(a.Top, Math.Min(top, a.Bottom - height));
    }
}
