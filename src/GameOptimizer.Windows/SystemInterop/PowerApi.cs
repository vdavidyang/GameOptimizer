using System.Runtime.InteropServices;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// Power API（powrprof.dll）的进程内封装接缝（PWR-02）：设置写入（PowerWriteACValueIndex /
/// PowerWriteDCValueIndex）与方案激活（PowerSetActiveScheme）不再经 powercfg 子进程 ——
/// 应用一次优化设置不再启动 24 个进程。所有方法返回 Win32 错误码（0 = ERROR_SUCCESS），
/// 错误如实上抛给调用方折算为逐项警告 / 失败，绝不吞掉。
/// 语义对齐被替代的 powercfg 子命令：PowerWrite* 的改动在方案**重新激活**时生效，
/// 调用方（PowerPlanService 的两条启用路径）都在设置写入之后调用 <see cref="SetActiveScheme"/>，时序不变。
/// </summary>
public interface IPowerApi
{
    /// <summary>写入方案指定设置的交流（AC / 插电）供电值；返回 Win32 错误码（0 = 成功）。</summary>
    int WriteAcValueIndex(Guid schemeGuid, Guid subGroupGuid, Guid settingGuid, uint value);

    /// <summary>写入方案指定设置的直流（DC / 电池）供电值；返回 Win32 错误码（0 = 成功）。</summary>
    int WriteDcValueIndex(Guid schemeGuid, Guid subGroupGuid, Guid settingGuid, uint value);

    /// <summary>激活指定方案；返回 Win32 错误码（0 = 成功）。</summary>
    int SetActiveScheme(Guid schemeGuid);
}

/// <summary>
/// IPowerApi 的真实实现（P/Invoke powrprof.dll；RootPowerKey / UserPowerKey 按平台文档传 NULL）。
/// 声明经源生成封送（<see cref="LibraryImportAttribute"/>）并只从 System32 解析依赖（SEC-04）：
/// Worker 以 SYSTEM 完整性运行，默认 DLL 搜索顺序（含当前工作目录等）构成搜索劫持面。
/// </summary>
public sealed partial class PowerApi : IPowerApi
{
    public static PowerApi Default { get; } = new();

    public int WriteAcValueIndex(Guid schemeGuid, Guid subGroupGuid, Guid settingGuid, uint value) =>
        (int)PowerWriteACValueIndex(nint.Zero, schemeGuid, subGroupGuid, settingGuid, value);

    public int WriteDcValueIndex(Guid schemeGuid, Guid subGroupGuid, Guid settingGuid, uint value) =>
        (int)PowerWriteDCValueIndex(nint.Zero, schemeGuid, subGroupGuid, settingGuid, value);

    public int SetActiveScheme(Guid schemeGuid) =>
        (int)PowerSetActiveScheme(nint.Zero, schemeGuid);

    [LibraryImport("powrprof.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint PowerWriteACValueIndex(
        nint rootPowerKey, in Guid schemeGuid, in Guid subGroupGuid, in Guid powerSettingGuid, uint acValueIndex);

    [LibraryImport("powrprof.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint PowerWriteDCValueIndex(
        nint rootPowerKey, in Guid schemeGuid, in Guid subGroupGuid, in Guid powerSettingGuid, uint dcValueIndex);

    [LibraryImport("powrprof.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint PowerSetActiveScheme(nint userPowerKey, in Guid schemeGuid);
}
