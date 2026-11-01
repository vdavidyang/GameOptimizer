using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;

namespace GameOptimizer.UiSmoke;

internal static class NativeMethods
{
    private const uint SpiGetHighContrast = 0x0042;
    private const uint SpiSetHighContrast = 0x0043;
    private const uint HcfHighContrastOn = 0x00000001;
    private const uint SpifUpdateIniFile = 0x01;
    private const uint SpifSendChange = 0x02;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint WmSettingChange = 0x001A;
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrast
    {
        public int Size;
        public uint Flags;
        public IntPtr DefaultScheme;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, ref HighContrast value, uint winIni);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr window,
        uint message,
        IntPtr wParam,
        string lParam,
        uint flags,
        uint timeoutMilliseconds,
        out IntPtr result);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetClientRect(IntPtr window, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ClientToScreen(IntPtr window, ref Point point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AdjustWindowRectExForDpi(ref Rect rect, uint style, bool menu, uint exStyle, uint dpi);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr window,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    public static bool GetHighContrast()
    {
        var value = new HighContrast { Size = Marshal.SizeOf<HighContrast>() };
        if (!SystemParametersInfo(SpiGetHighContrast, (uint)value.Size, ref value, 0))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "读取高对比度设置失败。");
        }

        return (value.Flags & HcfHighContrastOn) != 0;
    }

    public static void SetHighContrast(bool enabled)
    {
        var value = new HighContrast
        {
            Size = Marshal.SizeOf<HighContrast>(),
            Flags = enabled ? HcfHighContrastOn : 0,
            DefaultScheme = IntPtr.Zero,
        };
        if (!SystemParametersInfo(
                SpiSetHighContrast,
                (uint)value.Size,
                ref value,
                SpifUpdateIniFile | SpifSendChange))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "切换高对比度失败。");
        }
    }

    public static void BroadcastAccessibilitySettingChange()
    {
        SendMessageTimeout(
            new IntPtr(0xFFFF),
            WmSettingChange,
            IntPtr.Zero,
            "Accessibility",
            SmtoAbortIfHung,
            5000,
            out _);
    }

    public static Rectangle GetClientRectangle(IntPtr window)
    {
        if (!GetClientRect(window, out var rect))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "读取窗口客户区失败。");
        }

        var origin = default(Point);
        if (!ClientToScreen(window, ref origin))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "窗口客户区坐标转换失败。");
        }

        return new Rectangle(origin.X, origin.Y, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    public static void ResizeClient(IntPtr window, int clientWidth, int clientHeight)
    {
        var dpi = GetDpiForWindow(window);
        var rect = new Rect { Right = clientWidth, Bottom = clientHeight };
        var style = (uint)GetWindowLongPtr(window, GwlStyle).ToInt64();
        var exStyle = (uint)GetWindowLongPtr(window, GwlExStyle).ToInt64();
        if (!AdjustWindowRectExForDpi(ref rect, style, false, exStyle, dpi))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "计算窗口外框尺寸失败。");
        }

        if (!SetWindowPos(
                window,
                IntPtr.Zero,
                0,
                0,
                rect.Right - rect.Left,
                rect.Bottom - rect.Top,
                SwpNoMove | SwpNoZOrder | SwpNoActivate))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "调整窗口尺寸失败。");
        }
    }
}
