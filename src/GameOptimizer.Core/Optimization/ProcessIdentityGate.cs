using System.Diagnostics;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 运行时优化的身份约束闸（FEAT-18）：两个运行时用例（反作弊 / 游戏相关性）共用同一份核对与
/// 留痕实现。约束语义（fail-closed）：
/// <list type="bullet">
/// <item>无约束（null / 空白）= 与 FEAT-18 之前的行为逐字节一致（零额外查询）。</item>
/// <item>有约束但无核验端口（环境未装配适配器）→ 保守跳过 —— 绝不静默退化为按进程名优化。</item>
/// <item>映像路径查询失败（进程退出 / 权限拒绝）→ 保守跳过并携带原因。</item>
/// <item>路径不匹配 → 跳过；说明文案不含完整路径（不给日志 / 事件记录新增路径泄露面，
/// 诊断报告的默认脱敏口径因此天然覆盖新增字段）。</item>
/// </list>
/// 单个目标的约束失败不影响其余目标，也不阻断回调整体完成（事件记录保留 Skipped 语义）。
/// </summary>
internal static class ProcessIdentityGate
{
    /// <summary>
    /// 核对单个已找到的进程是否满足条目的安装目录约束。允许优化返回 true；
    /// 否则向 <paramref name="items"/> 追加一条 Skipped 结局（原因用户可读）并返回 false。
    /// </summary>
    public static bool AllowsOptimization(
        IProcessIdentityVerifier? verifier,
        string? installRoot,
        int processId,
        string displayName,
        List<ProcessOptimizationResult> items)
    {
        if (string.IsNullOrWhiteSpace(installRoot))
        {
            return true;
        }

        var started = Stopwatch.GetTimestamp();
        if (verifier is null)
        {
            items.Add(new ProcessOptimizationResult(
                displayName, processId, OperationStatus.Skipped,
                "已配置安装目录约束，但当前环境无法核验进程映像路径；按约束保守跳过（不按进程名优化）")
                .Explain(OptimizationAction.VerifyIdentity, OptimizationReason.IdentityUnavailable, started));
            return false;
        }

        var query = verifier.GetImagePath(processId);
        if (!query.Succeeded)
        {
            items.Add(new ProcessOptimizationResult(
                displayName, processId, OperationStatus.Skipped,
                $"无法读取进程映像路径（{query.Error}）；按安装目录约束保守跳过（不按进程名优化）")
                .Explain(OptimizationAction.VerifyIdentity, OptimizationReason.AccessFailed, started));
            return false;
        }

        if (ProcessIdentityPolicy.MatchesInstallRoot(installRoot, query.ImagePath))
        {
            return true;
        }

        items.Add(new ProcessOptimizationResult(
            displayName, processId, OperationStatus.Skipped,
            "进程映像路径不在配置的安装目录内（身份约束不匹配），未做优化")
            .Explain(OptimizationAction.VerifyIdentity, OptimizationReason.IdentityRejected, started));
        return false;
    }
}
