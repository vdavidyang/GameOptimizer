using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Windows.SystemInterop;
using Microsoft.Win32;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// IFEO-03 判别用例（真实注册表，GAMEOPTIMIZER_ITEST=1 门控；与只读的
/// <see cref="SystemIntegrationTests"/> 分开 —— 本类**执行真实的接管 / 还原写入**）：
/// 外部 REG_EXPAND_SZ 值（含 %...% 环境变量引用）被本工具接管后，还原必须把
/// **未展开原文**与原始注册表类型逐字写回（约束 2 "precise restore"）。
/// 修复点在 <see cref="IfeoRegistryAccess"/> 的真实句柄（GetValue 传
/// <see cref="RegistryValueOptions.DoNotExpandEnvironmentNames"/>）—— 内存假件按"所见即所得"
/// 建模、本就无法暴露展开丢失，故判别只能在真实注册表上取证。
/// 全程使用专用测试进程名（不对应真实可执行文件），finally 确定性清理。
/// </summary>
[Trait("Category", "Integration")]
public sealed class IfeoExpandSzRestoreIntegrationTests : IDisposable
{
    private const string IfeoRoot = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    private const string BackupRoot = @"SOFTWARE\GameOptimizer\PerfOptionsBackup";
    private const string TestProcess = "go-itest-expand.exe";
    private const string PerfPath = $@"{IfeoRoot}\{TestProcess}\PerfOptions";
    private const string ForeignExpandValue = "%SystemRoot%\\priority-template";

    [IntegrationFact]
    public void ForeignExpandString_TakeoverThenRestore_WritesUnexpandedOriginalBack()
    {
        var store = new IfeoPriorityStore();
        Cleanup();

        try
        {
            // 预置外部 REG_EXPAND_SZ（无备份 → IFEO-01 归类 Foreign）：事实读取只见存在性，
            // 非整数值不影响分类语义（修复前后一致）。
            using (var perf = Registry.LocalMachine.CreateSubKey(PerfPath, writable: true))
            {
                perf.SetValue("CpuPriorityClass", ForeignExpandValue, RegistryValueKind.ExpandString);
            }

            var before = store.GetPriorityState(TestProcess);
            Assert.True(before.QuerySucceeded, before.Error);
            Assert.True(before.CpuPresent);
            Assert.Null(before.CpuValue);
            Assert.False(before.OwnedBackup);

            // 接管：快照记录（value + kind + existence）→ 写入 DWORD。
            var set = store.SetPriority(TestProcess, CpuPriority.High, IoPriority.Normal);
            Assert.True(set.Succeeded, set.Error);
            var takenOver = store.GetPriorityState(TestProcess);
            Assert.True(takenOver.On);
            Assert.Equal((int)CpuPriority.High, takenOver.CpuValue);

            // 还原：未展开原文逐字回来 + kind 保持 ExpandString。
            var remove = store.RemovePriority(TestProcess);
            Assert.Equal(PriorityRemovalStatus.Removed, remove.Status);
            Assert.Null(remove.Error);

            using (var perf = Registry.LocalMachine.OpenSubKey(PerfPath))
            {
                Assert.NotNull(perf);
                Assert.Equal(RegistryValueKind.ExpandString, perf.GetValueKind("CpuPriorityClass"));
                Assert.Equal(
                    ForeignExpandValue,
                    perf.GetValue("CpuPriorityClass", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
            }

            // 备份键在还原后按既有语义删除。
            Assert.Null(Registry.LocalMachine.OpenSubKey($@"{BackupRoot}\{TestProcess}"));
        }
        finally
        {
            Cleanup();
        }
    }

    public void Dispose() => Cleanup();

    /// <summary>按精确路径清理测试残留（进程键 / 备份键；幂等，不存在即静默）。</summary>
    private static void Cleanup()
    {
        _ = new IfeoPriorityStore().RemovePriority(TestProcess);
        TryDeleteKeyRecursive($@"{IfeoRoot}\{TestProcess}");
        TryDeleteKeyRecursive($@"{BackupRoot}\{TestProcess}");
    }

    private static void TryDeleteKeyRecursive(string path)
    {
        try
        {
            Registry.LocalMachine.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        }
        catch (System.ArgumentException)
        {
            // 键不存在：清理目标本就是"恢复到不存在"。
        }
    }
}
