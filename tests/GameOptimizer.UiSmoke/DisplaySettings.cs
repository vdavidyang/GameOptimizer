using Microsoft.Win32;

namespace GameOptimizer.UiSmoke;

internal static class DisplaySettings
{
    private const string AccessibilityKeyPath = @"Software\Microsoft\Accessibility";
    private const string TextScaleValueName = "TextScaleFactor";
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValue = "AppsUseLightTheme";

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

    /// <summary>读取应用主题偏好（null = 该值不存在，系统按默认浅色处理）。</summary>
    public static bool? ReadAppsUseLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath);
        return key?.GetValue(AppsUseLightThemeValue) is int value ? value != 0 : null;
    }

    /// <summary>写入应用主题偏好（null = 删除该值），并广播配色变更使后续启动的应用跟随。</summary>
    public static void SetAppsUseLightTheme(bool? light)
    {
        using var key = Registry.CurrentUser.CreateSubKey(PersonalizeKeyPath, writable: true)
            ?? throw new InvalidOperationException("无法打开主题个性化注册表键。");

        if (light is { } value)
        {
            key.SetValue(AppsUseLightThemeValue, value ? 1 : 0, RegistryValueKind.DWord);
        }
        else
        {
            key.DeleteValue(AppsUseLightThemeValue, throwOnMissingValue: false);
        }

        NativeMethods.BroadcastSettingChange("ImmersiveColorSet");
    }
}
