using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Snapshot;

namespace GameOptimizer.Core.PowerPlan;

/// <summary>
/// 电源计划操作结果（成功 / 失败 + 供 UI 展示的说明与恢复到的方案）。
/// <see cref="Warnings"/> 收集"未阻断成功"的降级事实（个别设置项在当前 Windows 版本不存在、
/// 原活动方案读取 / 记录失败、被改名的方案改不回标准名称等）：它们不翻转 <see cref="Succeeded"/>，
/// 但已并入 <see cref="Message"/> / <see cref="Error"/> 一起呈现 —— 不允许静默吞掉。
/// </summary>
public sealed record PowerPlanOperationResult
{
    public bool Succeeded { get; init; }

    /// <summary>失败原因（Succeeded=false 时非空，警告文本已并入）。</summary>
    public string? Error { get; init; }

    /// <summary>成功摘要（Succeeded=true 时非空，警告文本已并入）。</summary>
    public string? Message { get; init; }

    /// <summary>删除游戏方案时恢复到的原活动方案 GUID（未发生恢复时为 null）。</summary>
    public string? RestoredSchemeGuid { get; init; }

    /// <summary>FEAT-14：本次写入前自动基线快照的结局（枚举失败 / 同名冲突等零写入路径为 null；未接线基线闸时同样为 null）。</summary>
    public BaselineSnapshotEnsureResult? Baseline { get; init; }

    /// <summary>未阻断成功的逐项警告（顺序即发生顺序，供 UI 呈现与测试逐条核对）。</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public static PowerPlanOperationResult Ok(string message, string? restoredGuid = null, IReadOnlyList<string>? warnings = null) =>
        new()
        {
            Succeeded = true,
            Message = Compose(message, warnings),
            RestoredSchemeGuid = restoredGuid,
            Warnings = warnings ?? [],
        };

    public static PowerPlanOperationResult Fail(string error, IReadOnlyList<string>? warnings = null) =>
        new()
        {
            Succeeded = false,
            Error = Compose(error, warnings),
            Warnings = warnings ?? [],
        };

    /// <summary>把警告并入展示文本：调用方只读 Error / Message，警告不能被漏掉。</summary>
    private static string Compose(string text, IReadOnlyList<string>? warnings) =>
        warnings is { Count: > 0 }
            ? $"{text}（警告：{string.Join("；", warnings)}）"
            : text;
}

/// <summary>方案存在性的结构化查询结果（枚举失败时 <see cref="Succeeded"/> 为 false、<see cref="Error"/> 非空）。</summary>
public sealed record PowerPlanExistenceResult(bool Succeeded, bool Exists, string? Error = null);

/// <summary>
/// 游戏专用电源计划用例（P3-4 / PWR-01，系统行为对齐旧版实现 New-/Remove-GamePowerPlan 的 P1 语义）：
/// 方案**按固定 GUID 识别**（<see cref="KnownIdentifiers.GamePowerPlanGuid"/>），显示名称只用于创建 / 改名与同名冲突提示 ——
/// 用户把方案改名不影响复用与删除，其他工具创建的同名方案不会被误改 / 误删；
/// 同名但 GUID 不同的方案如实报冲突且不做任何写入；
/// 创建是"复制模板 → 改名 → 应用设置 → 记录原活动方案 → 激活"的多步写入，任一步失败都删除本次复制出的方案；
/// 个别设置项在当前 Windows 版本不存在时降级为逐项警告（best-effort），不放弃整份方案；
/// 原活动方案读取 / 记录失败同样以警告报告，删除时如实回退内置“平衡”。
/// 删除前无法确认当前活动方案时取消删除（盲删会把用户当前方案一起带走且无法恢复）。
/// </summary>
public sealed class PowerPlanService
{
    private readonly IPowerPlanAdapter _adapter;
    private readonly IPowerPlanStateStore _stateStore;
    private readonly BaselineSnapshotGuard? _baselineGuard;

    public PowerPlanService(IPowerPlanAdapter adapter, IPowerPlanStateStore stateStore, BaselineSnapshotGuard? baselineGuard = null)
    {
        _adapter = adapter;
        _stateStore = stateStore;
        _baselineGuard = baselineGuard;
    }

    /// <summary>创建游戏电源计划；已存在（按固定 GUID）则幂等更新设置并重新激活。</summary>
    public PowerPlanOperationResult CreateOrUpdate()
    {
        var list = _adapter.ListSchemes();
        if (!list.Succeeded)
        {
            return PowerPlanOperationResult.Fail($"枚举电源方案失败：{list.Error}");
        }

        // 1) 先按固定 GUID 认领：改名 / 本地化显示名称都不影响复用。
        var existing = list.FindByGuid(KnownIdentifiers.GamePowerPlanGuid);
        if (existing is null)
        {
            // 2) 本工具方案不存在，但同名方案存在 → 冲突：不重命名、不覆盖、更不删除别人的方案。
            var conflict = list.FindByName(KnownIdentifiers.PowerPlanName);
            if (conflict is not null)
            {
                return PowerPlanOperationResult.Fail(
                    $"存在同名但 GUID 不同的电源方案“{KnownIdentifiers.PowerPlanName}”（GUID：{conflict.Guid}），未做任何修改；"
                    + "请先重命名或删除该方案，或确认它是否由其他工具创建");
            }
        }

        // FEAT-14：确认要写入（按 GUID 认领的更新或新建）才确保基线快照；枚举失败 / 同名冲突是零写入路径，不触发。
        var baseline = _baselineGuard?.Ensure();
        var result = existing is not null ? ActivateExisting(existing) : CreateNew();
        return result with { Baseline = baseline };
    }

    /// <summary>
    /// 查询游戏电源计划现网是否存在（按固定 GUID；一键全开用它判定"一键前是否已存在"，OC-01）。
    /// 枚举失败按"已存在"保守处理：无法证明计划是本次创建的，撤销不得删除它。
    /// </summary>
    public bool GamePlanExists()
    {
        var existence = InspectExistence();
        return !existence.Succeeded || existence.Exists;
    }

    /// <summary>
    /// 结构化的存在性查询（FEAT-11 场景配置档捕获"上一档"用）：枚举失败必须能被调用方看见 ——
    /// 捕获必须是可信的快照，不能按 <see cref="GamePlanExists"/> 的保守口径猜一个值。
    /// </summary>
    public PowerPlanExistenceResult InspectExistence()
    {
        var list = _adapter.ListSchemes();
        return list.Succeeded
            ? new PowerPlanExistenceResult(true, list.FindByGuid(KnownIdentifiers.GamePowerPlanGuid) is not null)
            : new PowerPlanExistenceResult(false, false, $"枚举电源方案失败：{list.Error}");
    }

    /// <summary>删除游戏电源计划；不存在视为成功（幂等）。激活中先恢复记录的原活动方案再删除。</summary>
    public PowerPlanOperationResult Remove()
    {
        try
        {
            return RemoveCore();
        }
        catch (Exception ex)
        {
            // PWR-05：适配器 / 状态存储的契约外异常同样折算为结构化失败（本用例不抛异常），
            // 删除本身尚未开始时零写入；若异常发生在删除之后，如实报错并保留可能残留的提示由调用方处置。
            return PowerPlanOperationResult.Fail($"删除电源计划失败：{ex.Message}");
        }
    }

    private PowerPlanOperationResult RemoveCore()
    {
        var list = _adapter.ListSchemes();
        if (!list.Succeeded)
        {
            return PowerPlanOperationResult.Fail($"枚举电源方案失败：{list.Error}");
        }

        var warnings = new List<string>();
        var plan = list.FindByGuid(KnownIdentifiers.GamePowerPlanGuid);
        if (plan is null)
        {
            // 同名不同 GUID 的方案不属于本工具：只提示，不删除。
            var foreign = list.FindByName(KnownIdentifiers.PowerPlanName);
            if (foreign is not null)
            {
                warnings.Add($"存在同名但 GUID 不同的电源方案（GUID：{foreign.Guid}），不属于本工具，未删除");
            }

            return PowerPlanOperationResult.Ok("未找到游戏电源计划，无需删除", warnings: warnings);
        }

        var active = _adapter.GetActiveScheme();
        if (!active.Succeeded)
        {
            // 无法确认当前活动方案时拒绝删除：盲删可能把用户的当前方案一起带走且无法恢复。
            return PowerPlanOperationResult.Fail($"无法确认当前活动方案，已取消删除：{active.Error}", warnings);
        }

        string? restored = null;
        if (string.Equals(active.Guid, plan.Guid, StringComparison.OrdinalIgnoreCase))
        {
            var restore = RestorePreviousActive(plan.Guid, list, warnings);
            if (!restore.Succeeded)
            {
                return PowerPlanOperationResult.Fail($"恢复原活动方案失败，已取消删除：{restore.Error}", warnings);
            }

            restored = restore.Guid;
        }

        var delete = _adapter.DeleteScheme(plan.Guid);
        if (!delete.Succeeded)
        {
            return PowerPlanOperationResult.Fail($"删除电源方案失败：{delete.Error}", warnings);
        }

        try
        {
            _stateStore.ClearPreviousActiveSchemeGuid();
        }
        catch (Exception ex)
        {
            // 删除已经生效：清除记录失败只降级为警告（下次删除时记录指向的方案已不存在，会走兜底）。
            warnings.Add($"清除原活动方案记录失败：{ex.Message}");
        }

        return PowerPlanOperationResult.Ok("已删除游戏电源计划", restored, warnings);
    }

    private PowerPlanOperationResult ActivateExisting(PowerPlanScheme plan)
    {
        try
        {
            return ActivateExistingCore(plan);
        }
        catch (Exception ex)
        {
            // PWR-05：与 Remove 同一信封约定 —— 适配器的契约外异常折算为结构化失败，不穿透用例层。
            return PowerPlanOperationResult.Fail($"更新游戏电源计划失败：{ex.Message}");
        }
    }

    private PowerPlanOperationResult ActivateExistingCore(PowerPlanScheme plan)
    {
        var warnings = new List<string>();

        // 被改名的方案按 GUID 认领后改回标准名称；改名失败不阻断激活（下次启用会再试）。
        if (!string.Equals(plan.Name, KnownIdentifiers.PowerPlanName, StringComparison.Ordinal))
        {
            var rename = _adapter.RenameScheme(plan.Guid, KnownIdentifiers.PowerPlanName);
            if (!rename.Succeeded)
            {
                warnings.Add($"重命名回标准名称失败：{rename.Error}（方案仍按 GUID 复用）");
            }
        }

        warnings.AddRange(ApplyOptimizationSettingsBestEffort(plan.Guid));
        warnings.AddRange(RecordPreviousActiveScheme(plan.Guid));

        var setActive = _adapter.SetActiveScheme(plan.Guid);
        if (!setActive.Succeeded)
        {
            return PowerPlanOperationResult.Fail($"激活电源方案失败：{setActive.Error}", warnings);
        }

        return PowerPlanOperationResult.Ok("电源方案已存在，已更新设置并激活", warnings: warnings);
    }

    private PowerPlanOperationResult CreateNew()
    {
        var duplicate = _adapter.DuplicateScheme(KnownIdentifiers.HighPerformancePlanTemplateGuid, KnownIdentifiers.GamePowerPlanGuid);
        if (!duplicate.Succeeded || duplicate.Guid is null)
        {
            return PowerPlanOperationResult.Fail($"复制高性能模板失败：{duplicate.Error ?? "无法从输出解析新方案 GUID"}");
        }

        var guid = duplicate.Guid;
        try
        {
            if (!string.Equals(guid, KnownIdentifiers.GamePowerPlanGuid, StringComparison.OrdinalIgnoreCase))
            {
                // 复制出的 GUID 不是本工具的固定 GUID：这份方案无法被后续识别 / 删除，直接补偿掉。
                return Rollback(guid, $"复制出的方案 GUID 与固定 GUID 不一致（实际 {guid}）");
            }

            var rename = _adapter.RenameScheme(guid, KnownIdentifiers.PowerPlanName);
            if (!rename.Succeeded)
            {
                return Rollback(guid, $"重命名电源方案失败：{rename.Error}");
            }

            var warnings = ApplyOptimizationSettingsBestEffort(guid);
            warnings.AddRange(RecordPreviousActiveScheme(guid));

            var setActive = _adapter.SetActiveScheme(guid);
            if (!setActive.Succeeded)
            {
                return Rollback(guid, $"激活电源方案失败：{setActive.Error}", warnings);
            }

            return PowerPlanOperationResult.Ok("游戏电源计划已创建并激活", warnings: warnings);
        }
        catch (Exception ex)
        {
            // 适配器 / 状态存储抛出的异常同样要补偿：不把半创建的计划留在系统里。
            return Rollback(guid, $"创建电源计划失败：{ex.Message}");
        }
    }

    /// <summary>删除本次复制出的方案（失败补偿）；补偿失败时如实指出可能残留的 GUID。</summary>
    private PowerPlanOperationResult Rollback(string guid, string error, IReadOnlyList<string>? warnings = null)
    {
        try
        {
            var delete = _adapter.DeleteScheme(guid);
            return delete.Succeeded
                ? PowerPlanOperationResult.Fail($"{error}（已删除本次复制的方案）", warnings)
                : PowerPlanOperationResult.Fail(
                    $"{error}（补偿删除失败：{delete.Error}；可能残留方案 GUID：{guid}，请手工删除）",
                    warnings);
        }
        catch (Exception ex)
        {
            return PowerPlanOperationResult.Fail(
                $"{error}（补偿删除时发生异常：{ex.Message}；可能残留方案 GUID：{guid}，请手工删除）",
                warnings);
        }
    }

    /// <summary>
    /// 应用设置是 best-effort：个别设置项在当前 Windows 版本不存在时逐项降级为警告，
    /// 不放弃整份方案（旧实现一条失败即整体失败，把"复制了却没设置好"的计划留在系统里）。
    /// </summary>
    private List<string> ApplyOptimizationSettingsBestEffort(string guid)
    {
        var warnings = new List<string>();
        try
        {
            var apply = _adapter.ApplyOptimizationSettings(guid);
            if (!apply.Succeeded)
            {
                warnings.Add($"部分电源设置未应用（{apply.Errors.Count} 项）：{string.Join("；", apply.Errors)}");
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"应用电源设置时发生异常：{ex.Message}");
        }

        return warnings;
    }

    /// <summary>
    /// 激活前记录当前活动方案（删除时恢复）。记录失败不阻断激活，但必须作为警告报告：
    /// 旧实现在读取失败时静默返回，用户删除方案时才发现原方案没有被记住。
    /// </summary>
    private List<string> RecordPreviousActiveScheme(string gamePlanGuid)
    {
        var warnings = new List<string>();
        try
        {
            var active = _adapter.GetActiveScheme();
            if (!active.Succeeded || string.IsNullOrEmpty(active.Guid))
            {
                warnings.Add($"无法读取当前活动方案，未能记录原方案：{active.Error ?? "输出中没有方案 GUID"}（删除时将回退内置“平衡”方案）");
                return warnings;
            }

            if (string.Equals(active.Guid, gamePlanGuid, StringComparison.OrdinalIgnoreCase))
            {
                // 已经是本工具方案：保留最初记录的原方案，不用本工具方案覆盖它。
                return warnings;
            }

            try
            {
                _stateStore.SavePreviousActiveSchemeGuid(active.Guid);
            }
            catch (Exception ex)
            {
                warnings.Add($"记录原活动方案失败：{ex.Message}（删除时将回退内置“平衡”方案）");
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"读取当前活动方案时发生异常：{ex.Message}（删除时将回退内置“平衡”方案）");
        }

        return warnings;
    }

    /// <summary>恢复记录的原活动方案；记录缺失 / 无效 / 切换失败时回退内置“平衡”。</summary>
    private RestoreOutcome RestorePreviousActive(string gamePlanGuid, PowerPlanListResult schemes, List<string> warnings)
    {
        string? recorded = null;
        try
        {
            recorded = _stateStore.GetPreviousActiveSchemeGuid();
        }
        catch (Exception ex)
        {
            warnings.Add($"读取原活动方案记录失败：{ex.Message}（将回退内置“平衡”方案）");
        }

        if (!string.IsNullOrEmpty(recorded)
            && !string.Equals(recorded, gamePlanGuid, StringComparison.OrdinalIgnoreCase)
            && schemes.ContainsGuid(recorded))
        {
            var setActive = _adapter.SetActiveScheme(recorded);
            if (setActive.Succeeded)
            {
                return new RestoreOutcome(true, recorded, null);
            }

            warnings.Add($"恢复原活动方案 {recorded} 失败：{setActive.Error}（将回退内置“平衡”方案）");
        }

        var fallback = _adapter.SetActiveScheme(KnownIdentifiers.BalancedPowerPlanGuid);
        return fallback.Succeeded
            ? new RestoreOutcome(true, KnownIdentifiers.BalancedPowerPlanGuid, null)
            : new RestoreOutcome(false, null, $"切换内置“平衡”方案失败：{fallback.Error}");
    }

    private sealed record RestoreOutcome(bool Succeeded, string? Guid, string? Error);
}
