using Microsoft.Win32;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// 机器级 DWORD 偏好的读写原语（MAINT-18）：八个 Registry*Preferences 适配器原各自一份
/// "打开 HKLM → GetValue is int → 关闭 / CreateSubKey → SetValue(DWord)" 的 try/catch 样板。
/// 读取失败按"值缺失"折算（返回 null），由调用方保留自己的保守默认与注释（ERR-04 口径：
/// 偏好读取失败绝不改写系统状态，降级方向是关闭 / 现行规则，无正确性影响）；写入失败如实上抛
/// （调用方折算为界面提示）。键名、默认值与"开启"的取值语义仍由各适配器定义，本原语不感知语义。
/// </summary>
internal static class RegistryDwordPreference
{
    /// <summary>读取 DWORD：键 / 值缺失、值不是 DWORD 或读取失败都返回 null。</summary>
    public static int? Read(string path, string valueName, Func<string, RegistryKey?>? openKey = null)
    {
        try
        {
            using var key = (openKey ?? OpenHklm)(path);
            return key?.GetValue(valueName) is int value ? value : null;
        }
        catch (Exception)
        {
            // 读取失败按值缺失折算（保守方向，ERR-04 口径）：调用方对 null 的默认值即其安全回退。
            return null;
        }
    }

    /// <summary>写入 DWORD：键不存在时创建；失败如实上抛。</summary>
    public static void Write(string path, string valueName, int value, Func<string, RegistryKey>? createKey = null)
    {
        using var key = (createKey ?? CreateHklm)(path);
        key.SetValue(valueName, value, RegistryValueKind.DWord);
    }

    private static RegistryKey? OpenHklm(string path) => Registry.LocalMachine.OpenSubKey(path);

    private static RegistryKey CreateHklm(string path) => Registry.LocalMachine.CreateSubKey(path);
}
