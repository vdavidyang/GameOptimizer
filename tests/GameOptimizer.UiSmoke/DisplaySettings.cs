using Microsoft.Win32;

namespace GameOptimizer.UiSmoke;

internal static class DisplaySettings
{
    private const string AccessibilityKeyPath = @"Software\Microsoft\Accessibility";
    private const string TextScaleValueName = "TextScaleFactor";

    public static int? ReadTextScaleValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(AccessibilityKeyPath);
        return key?.GetValue(TextScaleValueName) is int value ? value : null;
    }

    public static void SetTextScaleValue(int? percent)
    {
        using var key = Registry.CurrentUser.CreateSubKey(AccessibilityKeyPath, writable: true)
            ?? throw new InvalidOperationException("无法打开文本缩放设置注册表键。");

        if (percent is { } value)
        {
            key.SetValue(TextScaleValueName, value, RegistryValueKind.DWord);
        }
        else
        {
            key.DeleteValue(TextScaleValueName, throwOnMissingValue: false);
        }

        NativeMethods.BroadcastAccessibilitySettingChange();
    }

    public static int ReadTextScalePercent() => ReadTextScaleValue() ?? 100;

    public static bool ReadHighContrast() => NativeMethods.GetHighContrast();

    public static void SetHighContrast(bool enabled) => NativeMethods.SetHighContrast(enabled);
}
