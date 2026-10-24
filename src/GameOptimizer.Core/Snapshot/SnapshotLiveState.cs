using System.Diagnostics.CodeAnalysis;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Snapshot;

/// <summary>
/// 核对与恢复共用的现网只读读取（MAINT-05）：IFEO 事实、事实比对与电源方案枚举。
/// 两侧对"读不到"的呈现不同（核对记 <see cref="StateVerificationStatus.LiveQueryFailed"/>、
/// 恢复保守跳过），但读取本身的容错口径必须同源，故收敛在这一处。
/// </summary>
internal static class SnapshotLiveState
{
    /// <summary>读取现网 IFEO 事实；查询失败或抛出时返回 null（调用方按各自的保守语义处理）。</summary>
    public static GamePriorityStatus? ReadIfeo(IProcessPriorityStore ifeo, string process)
    {
        try
        {
            var status = ifeo.GetPriorityState(process);
            return status.QuerySucceeded ? status : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>现网事实与快照记录的两值存在性 / 实际值是否一致（配置值不参与比对）。</summary>
    public static bool SameFacts(GamePriorityStatus live, SnapshotIfeoEntry entry) =>
        live.CpuPresent == entry.CpuPresent
        && live.IoPresent == entry.IoPresent
        && Nullable.Equals(live.CpuValue, entry.CpuValue)
        && Nullable.Equals(live.IoValue, entry.IoValue);

    /// <summary>枚举现网电源方案；异常与结构化失败统一折算为"读不到 + 原因"。</summary>
    public static bool TryListSchemes(
        IPowerPlanAdapter adapter,
        [NotNullWhen(true)] out PowerPlanListResult? list,
        out string? error)
    {
        try
        {
            list = adapter.ListSchemes();
        }
        catch (Exception ex)
        {
            list = null;
            error = ex.Message;
            return false;
        }

        if (!list.Succeeded)
        {
            error = list.Error;
            return false;
        }

        error = null;
        return true;
    }
}
