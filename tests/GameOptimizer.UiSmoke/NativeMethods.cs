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
        string? lParam,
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

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, System.Text.StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint relationship);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    private const uint GwOwner = 4;
    private const uint WmClose = 0x0010;
    private const uint WmSetText = 0x000C;
    private const uint WmGetText = 0x000D;
    private const uint WmGetTextLength = 0x000E;
    private const uint WmCommand = 0x0111;
    private const int IdOk = 1;

    private delegate bool EnumChildProc(IntPtr child, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumChildProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetDlgCtrlID(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr window);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessageWithText(IntPtr window, uint message, IntPtr wParam, string text);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessageWithTextOut(IntPtr window, uint message, IntPtr wParam, System.Text.StringBuilder text);

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessageRaw(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    /// <summary>
    /// 在经典 Win32 公共对话框（文件选择器 #32770）里找文件名编辑框：Edit 类、
    /// 其父 ComboBox 的控件 ID 为 1148（“文件名”组合框；1152 为旧模板的回退 ID）。
    /// UIA 侧同 AutomationId 命中的是 ComboBox 包装，其 ValuePattern 读回恒为空
    /// （2026-11-08 探针实测），真正接收文本的是这个子 Edit 的 HWND。
    /// </summary>
    public static IntPtr? FindFileNameEditHandle(IntPtr dialogHandle)
    {
        IntPtr? found = null;
        EnumChildWindows(
            dialogHandle,
            (child, _) =>
            {
                if (GetWindowClassName(child) != "Edit")
                {
                    return true;
                }

                var parentId = GetDlgCtrlID(GetParent(child));
                if (parentId is 1148 or 1152)
                {
                    found = child;
                    return false;
                }

                return true;
            },
            IntPtr.Zero);
        return found;
    }

    /// <summary>在经典 Win32 公共对话框里按控件 ID 找 Button（1 = IDOK“打开”，2 = IDCANCEL“取消”）。</summary>
    public static IntPtr? FindDialogButtonHandle(IntPtr dialogHandle, int controlId)
    {
        IntPtr? found = null;
        EnumChildWindows(
            dialogHandle,
            (child, _) =>
            {
                if (GetWindowClassName(child) == "Button" && GetDlgCtrlID(child) == controlId)
                {
                    found = child;
                    return false;
                }

                return true;
            },
            IntPtr.Zero);
        return found;
    }

    /// <summary>WM_SETTEXT 直写窗口文本（文件名编辑框的确定性写入通道）。</summary>
    public static bool SetText(IntPtr window, string text)
    {
        return SendMessageWithText(window, WmSetText, IntPtr.Zero, text) != IntPtr.Zero;
    }

    /// <summary>WM_GETTEXT 读取窗口文本（编辑框内容的 Win32 事实来源，绕开 UIA 值提供程序）。</summary>
    public static string GetText(IntPtr window)
    {
        var length = SendMessageRaw(window, WmGetTextLength, IntPtr.Zero, IntPtr.Zero).ToInt64();
        if (length <= 0)
        {
            return string.Empty;
        }

        var buffer = new System.Text.StringBuilder((int)length + 1);
        SendMessageWithTextOut(window, WmGetText, (IntPtr)(length + 1), buffer);
        return buffer.ToString();

    }

    /// <summary>向对话框发送 WM_COMMAND（等价用户点击按钮：IDOK = 确认“打开”）。</summary>
    public static void SendDialogButtonCommand(IntPtr dialogHandle, IntPtr buttonHandle, int controlId)
    {
        SendMessageRaw(dialogHandle, WmCommand, (IntPtr)controlId, buttonHandle);
    }

    /// <summary>经典对话框的“打开”确认（控件 ID 1）：写入文件名后发送 WM_COMMAND IDOK。</summary>
    public static bool TryConfirmOpenDialog(IntPtr dialogHandle, string fileName)
    {
        if (FindFileNameEditHandle(dialogHandle) is not IntPtr editHandle)
        {
            return false;
        }

        if (!SetText(editHandle, fileName)
            || !string.Equals(GetText(editHandle), fileName, StringComparison.Ordinal))
        {
            return false;
        }

        if (FindDialogButtonHandle(dialogHandle, IdOk) is not IntPtr openHandle)
        {
            return false;
        }

        SendDialogButtonCommand(dialogHandle, openHandle, IdOk);
        return true;
    }

    private static string GetWindowClassName(IntPtr window)
    {
        var buffer = new System.Text.StringBuilder(256);
        GetClassName(window, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    /// <summary>
    /// 在指定进程（或其属主窗口为 <paramref name="ownerHandle"/> 的弹窗）的可见顶层窗口里，
    /// 按 Win32 窗口类名精确找一个 HWND。文件选择器等模态对话框在 UIA 控制视图里的挂载位置
    /// 不稳定（属主子节点 / 桌面子节点都可能出现），用 EnumWindows 枚举不依赖 UIA 树形。
    /// </summary>
    public static IntPtr? FindVisibleWindowByClass(int processId, string className, IntPtr ownerHandle)
    {
        IntPtr? found = null;
        EnumWindows(
            (window, _) =>
            {
                if (!IsWindowVisible(window))
                {
                    return true;
                }

                var buffer = new System.Text.StringBuilder(256);
                GetClassName(window, buffer, buffer.Capacity);
                if (!string.Equals(buffer.ToString(), className, StringComparison.Ordinal))
                {
                    return true;
                }

                GetWindowThreadProcessId(window, out var windowProcessId);
                var ownedByApp = (processId > 0 && windowProcessId == (uint)processId)
                    || (ownerHandle != IntPtr.Zero && GetWindow(window, GwOwner) == ownerHandle);
                if (ownedByApp)
                {
                    found = window;
                    return false;
                }

                return true;
            },
            IntPtr.Zero);
        return found;
    }

    /// <summary>向窗口投递 WM_CLOSE（用于取消卡住的模态文件选择器；等价于用户点取消）。</summary>
    public static void PostCloseMessage(IntPtr window)
    {
        PostMessage(window, WmClose, IntPtr.Zero, IntPtr.Zero);
    }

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
        BroadcastSettingChange("Accessibility");
    }

    /// <summary>广播一条 WM_SETTINGCHANGE（lParam 为设置类别；null 表示空参数）。</summary>
    public static void BroadcastSettingChange(string? parameter)
    {
        SendMessageTimeout(
            new IntPtr(0xFFFF),
            WmSettingChange,
            IntPtr.Zero,
            parameter,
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
