using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.PowerPlan;

/// <summary>电源计划操作结果（成功/失败 + 供 UI 展示的说明与恢复到的方案）。</summary>
public sealed record PowerPlanOperationResult(bool Succeeded, string? Error = null, string? RestoredSchemeGuid = null, string? Message = null)
{
    public static PowerPlanOperationResult Ok(string message, string? restoredGuid = null) => new(true, Message: message, RestoredSchemeGuid: restoredGuid);

    public static PowerPlanOperationResult Fail(string error) => new(false, error);
}

/// <summary>
/// 游戏专用电源计划用例（P3-4，系统行为对齐 PS 版 New-/Remove-GamePowerPlan 的 P1 语义）：
/// 创建基于内置"高性能"模板（固定目标 GUID），幂等复用已有方案（重复创建不产生多个同名方案）；
/// 激活前把当前活动方案记录到状态存储（当前方案已是本工具方案时不覆盖）；
/// 删除时优先恢复记录的原活动方案（校验其仍存在），记录缺失/无效回退内置"平衡"；
/// 删除成功后清除记录。每条 powercfg 命令退出码均被检查，失败如实报告。
/// </summary>
public sealed class PowerPlanService
{
    private readonly IPowerPlanAdapter _adapter;
    private readonly IPowerPlanStateStore _stateStore;

    public PowerPlanService(IPowerPlanAdapter adapter, IPowerPlanStateStore stateStore)
    {
        _adapter = adapter;
        _stateStore = stateStore;
    }

    /// <summary>创建游戏电源计划；已存在则幂等更新设置并重新激活。</summary>
    public PowerPlanOperationResult CreateOrUpdate()
    {
        var list = _adapter.ListSchemes();
        if (!list.Succeeded)
        {
            return PowerPlanOperationResult.Fail($"枚举电源方案失败：{list.Error}");
        }

        var existing = list.FindByName(KnownIdentifiers.PowerPlanName);
        if (existing is not null)
        {
            return ActivateExisting(existing.Guid);
        }

        return CreateNew();
    }

    /// <summary>删除游戏电源计划；不存在视为成功（幂等）。激活中先恢复记录的原活动方案再删除。</summary>
    public PowerPlanOperationResult Remove()
    {
        var list = _adapter.ListSchemes();
        if (!list.Succeeded)
        {
            return PowerPlanOperationResult.Fail($"枚举电源方案失败：{list.Error}");
        }

        var plan = list.FindByName(KnownIdentifiers.PowerPlanName);
        if (plan is null)
        {
            return PowerPlanOperationResult.Ok("未找到游戏电源计划，无需删除");
        }

        var active = _adapter.GetActiveScheme();
        if (!active.Succeeded)
        {
            // 无法确认当前活动方案时拒绝删除：盲删可能把用户的当前方案一起带走且无法恢复。
            return PowerPlanOperationResult.Fail($"无法确认当前活动方案，已取消删除：{active.Error}");
        }

        string? restored = null;
        if (string.Equals(active.Guid, plan.Guid, StringComparison.OrdinalIgnoreCase))
        {
            var restore = RestorePreviousActive(plan.Guid, list);
            if (!restore.Succeeded)
            {
                return PowerPlanOperationResult.Fail($"恢复原活动方案失败，已取消删除：{restore.Error}");
            }

            restored = restore.RestoredSchemeGuid;
        }

        var delete = _adapter.DeleteScheme(plan.Guid);
        if (!delete.Succeeded)
        {
            return PowerPlanOperationResult.Fail($"删除电源方案失败：{delete.Error}");
        }

        _stateStore.ClearPreviousActiveSchemeGuid();
        return PowerPlanOperationResult.Ok("已删除游戏电源计划", restored);
    }

    private PowerPlanOperationResult ActivateExisting(string guid)
    {
        var apply = _adapter.ApplyOptimizationSettings(guid);
        if (!apply.Succeeded)
        {
            return PowerPlanOperationResult.Fail($"应用电源优化设置失败：{string.Join("；", apply.Errors)}");
        }

        SavePreviousActiveScheme(guid);

        var setActive = _adapter.SetActiveScheme(guid);
        if (!setActive.Succeeded)
        {
            return PowerPlanOperationResult.Fail($"激活电源方案失败：{setActive.Error}");
        }

        return PowerPlanOperationResult.Ok("电源方案已存在，已更新设置并激活");
    }

    private PowerPlanOperationResult CreateNew()
    {
        var duplicate = _adapter.DuplicateScheme(KnownIdentifiers.HighPerformancePlanTemplateGuid, KnownIdentifiers.GamePowerPlanGuid);
        if (!duplicate.Succeeded || duplicate.Guid is null)
        {
            return PowerPlanOperationResult.Fail($"复制高性能模板失败：{duplicate.Error ?? "无法从输出解析新方案 GUID"}");
        }

        var guid = duplicate.Guid;

        var rename = _adapter.RenameScheme(guid, KnownIdentifiers.PowerPlanName);
        if (!rename.Succeeded)
        {
            return PowerPlanOperationResult.Fail($"重命名电源方案失败：{rename.Error}");
        }

        var apply = _adapter.ApplyOptimizationSettings(guid);
        if (!apply.Succeeded)
        {
            return PowerPlanOperationResult.Fail($"应用电源优化设置失败：{string.Join("；", apply.Errors)}");
        }

        SavePreviousActiveScheme(guid);

        var setActive = _adapter.SetActiveScheme(guid);
        if (!setActive.Succeeded)
        {
            return PowerPlanOperationResult.Fail($"激活电源方案失败：{setActive.Error}");
        }

        return PowerPlanOperationResult.Ok("游戏电源计划已创建并激活");
    }

    private void SavePreviousActiveScheme(string gamePlanGuid)
    {
        var active = _adapter.GetActiveScheme();
        if (!active.Succeeded)
        {
            // 记录失败不阻断：删除时将回退内置"平衡"（与 PS 版告警语义一致）。
            return;
        }

        if (string.IsNullOrEmpty(active.Guid)
            || string.Equals(active.Guid, gamePlanGuid, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _stateStore.SavePreviousActiveSchemeGuid(active.Guid);
    }

    /// <summary>恢复记录的原活动方案；记录缺失/无效/切换失败时回退内置"平衡"。</summary>
    private PowerPlanOperationResult RestorePreviousActive(string gamePlanGuid, PowerPlanListResult schemes)
    {
        var recorded = _stateStore.GetPreviousActiveSchemeGuid();
        if (!string.IsNullOrEmpty(recorded)
            && !string.Equals(recorded, gamePlanGuid, StringComparison.OrdinalIgnoreCase)
            && schemes.ContainsGuid(recorded))
        {
            var setActive = _adapter.SetActiveScheme(recorded);
            if (setActive.Succeeded)
            {
                return PowerPlanOperationResult.Ok("已恢复原活动方案", recorded);
            }
        }

        var fallback = _adapter.SetActiveScheme(KnownIdentifiers.BalancedPowerPlanGuid);
        return fallback.Succeeded
            ? PowerPlanOperationResult.Ok("已回退内置“平衡”方案", KnownIdentifiers.BalancedPowerPlanGuid)
            : PowerPlanOperationResult.Fail($"切换内置“平衡”方案失败：{fallback.Error}");
    }
}
