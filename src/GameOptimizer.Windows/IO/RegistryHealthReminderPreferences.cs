using GameOptimizer.Core.Status;
using Microsoft.Win32;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// 健康提醒卡关闭标记的注册表偏好（FEAT-24）：<c>HKLM\SOFTWARE\GameOptimizer\HealthReminder</c> 下的
/// <c>Dismissed</c>（DWORD）与 <c>DismissedSubjects</c>（REG_SZ）。与 FEAT-15 / FEAT-21 / FEAT-10 偏好适配器
/// 同形态：读取失败静默降级为默认值并留痕注释（保守方向 = 未关闭，提醒宁多勿漏），
/// 写入失败如实抛出（需要管理员权限；呈现层折算为卡片提示）。卸载器整体删除
/// <c>Software\GameOptimizer</c>，无需单独清理。
/// </summary>
public sealed class RegistryHealthReminderPreferences : IHealthReminderPreferences
{
    private const string PreferencePath = @"SOFTWARE\GameOptimizer\HealthReminder";
    private const string DismissedValueName = "Dismissed";
    private const string DismissedSubjectsValueName = "DismissedSubjects";

    public bool GetDismissed()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(PreferencePath);
            return key?.GetValue(DismissedValueName) is int dismissed && dismissed != 0;
        }
        catch (Exception)
        {
            // 读取失败按保守方向折算（未关闭）：提醒卡的判定宁多勿漏，绝不把"读不到"猜成"已关闭"
            //（ERR-04 口径：静默降级有注释、无正确性影响 —— 提醒卡只是呈现面）。
            return false;
        }
    }

    public string GetDismissedSubjects()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(PreferencePath);
            return key?.GetValue(DismissedSubjectsValueName) as string ?? string.Empty;
        }
        catch (Exception)
        {
            // 同上：读不到按"没有关闭记录"折算（提醒回归）。
            return string.Empty;
        }
    }

    public void SaveDismissal(bool dismissed, string dismissedSubjects)
    {
        using var key = Registry.LocalMachine.CreateSubKey(PreferencePath, writable: true);
        key.SetValue(DismissedValueName, dismissed ? 1 : 0, RegistryValueKind.DWord);
        key.SetValue(DismissedSubjectsValueName, dismissedSubjects, RegistryValueKind.String);
    }
}
