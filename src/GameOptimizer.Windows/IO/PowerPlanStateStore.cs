using GameOptimizer.Core.PowerPlan;
using Microsoft.Win32;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// "原活动电源方案"记录（HKLM\SOFTWARE\GameOptimizer\PowerPlan\PreviousActiveSchemeGuid），
/// 与 旧版实现 P1 语义一致：激活游戏方案前记录当前方案；删除后清除。
/// </summary>
/// <remarks>
/// 读取 / 清除失败不在这里吞（ERR-04 审计定案）：吞掉会把"读取失败"静默当作"无记录"，
/// Core 用例里本应产生警告的 catch 分支变成死代码（回退"平衡"方案无任何留痕）。
/// 异常交给 Core 用例的既有 catch 折算为警告（PWR-01 / FEAT-08），随操作结果进入 App / Worker 日志。
/// </remarks>
public sealed class PowerPlanStateStore : IPowerPlanStateStore
{
    private const string StatePath = @"SOFTWARE\GameOptimizer\PowerPlan";
    private const string ValueName = "PreviousActiveSchemeGuid";

    /// <summary>注册表打开面（测试接缝的注入点）。</summary>
    internal delegate RegistryKey? OpenSubKeyDelegate(string path, bool writable);

    private readonly OpenSubKeyDelegate _openSubKey;

    public PowerPlanStateStore()
        : this((path, writable) => Registry.LocalMachine.OpenSubKey(path, writable))
    {
    }

    /// <summary>测试接缝：注册表打开可替换（失败注入验证"读取 / 清除失败不吞"）。</summary>
    internal PowerPlanStateStore(OpenSubKeyDelegate openSubKey) => _openSubKey = openSubKey;

    public string? GetPreviousActiveSchemeGuid()
    {
        using var key = _openSubKey(StatePath, writable: false);
        return key?.GetValue(ValueName) as string;
    }

    public void SavePreviousActiveSchemeGuid(string guid)
    {
        using var key = Registry.LocalMachine.CreateSubKey(StatePath);
        key.SetValue(ValueName, guid, RegistryValueKind.String);
    }

    public void ClearPreviousActiveSchemeGuid()
    {
        using var key = _openSubKey(StatePath, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
