using GameOptimizer.Core.PowerPlan;
using Microsoft.Win32;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// "原活动电源方案"记录（HKLM\SOFTWARE\GameOptimizer\PowerPlan\PreviousActiveSchemeGuid），
/// 与 PS 版 P1 语义一致：激活游戏方案前记录当前方案；删除后清除。
/// </summary>
public sealed class PowerPlanStateStore : IPowerPlanStateStore
{
    private const string StatePath = @"SOFTWARE\GameOptimizer\PowerPlan";
    private const string ValueName = "PreviousActiveSchemeGuid";

    public string? GetPreviousActiveSchemeGuid()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(StatePath);
            return key?.GetValue(ValueName) as string;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void SavePreviousActiveSchemeGuid(string guid)
    {
        using var key = Registry.LocalMachine.CreateSubKey(StatePath);
        key.SetValue(ValueName, guid, RegistryValueKind.String);
    }

    public void ClearPreviousActiveSchemeGuid()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(StatePath, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception)
        {
            // 清除失败不影响删除结果（下次删除时记录指向的方案已不存在，会走兜底）。
        }
    }
}
