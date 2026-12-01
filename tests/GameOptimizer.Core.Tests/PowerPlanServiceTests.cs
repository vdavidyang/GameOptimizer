using GameOptimizer.Core.Domain;
using GameOptimizer.Core.PowerPlan;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 电源计划用例（P3-4 / PWR-01）：按固定 GUID 识别（改名 / 同名外部方案）、
/// 创建失败补偿、设置项 best-effort、原活动方案记录与恢复、退出码失败处理。
/// </summary>
public sealed class PowerPlanServiceTests
{
    private sealed class FakeAdapter : IPowerPlanAdapter
    {
        public List<PowerPlanScheme> Schemes { get; set; } = [];
        public string? ActiveGuid { get; set; }
        public bool FailOnSetActive { get; set; }
        public bool FailOnRename { get; set; }
        public bool FailOnDelete { get; set; }
        public bool ThrowOnRename { get; set; }
        public bool ThrowOnApply { get; set; }
        public bool ThrowOnSetActive { get; set; }
        public bool ThrowOnDelete { get; set; }
        public string? DuplicateGuidOverride { get; set; }
        public PowerPlanSettingsApplyResult ApplyResult { get; set; } = PowerPlanSettingsApplyResult.Ok;
        public List<string> Commands { get; } = [];
        public List<string> Deleted { get; } = [];

        public PowerPlanListResult ListSchemes() => new(true, schemes: Schemes);

        public PowerPlanGuidResult GetActiveScheme() => ActiveGuid is null
            ? new PowerPlanGuidResult(false, Error: "无法解析活动方案")
            : new PowerPlanGuidResult(true, Guid: ActiveGuid);

        public PowerPlanGuidResult DuplicateScheme(string templateGuid, string? newSchemeGuid = null)
        {
            Commands.Add("duplicatescheme");
            Assert.Equal(KnownIdentifiers.HighPerformancePlanTemplateGuid, templateGuid);
            Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, newSchemeGuid);
            var guid = DuplicateGuidOverride ?? newSchemeGuid ?? Guid.NewGuid().ToString();
            Schemes.Add(new PowerPlanScheme(guid, "高性能", false));
            return new PowerPlanGuidResult(true, Guid: guid);
        }

        public PowerPlanStepResult RenameScheme(string schemeGuid, string name)
        {
            Commands.Add("changename");
            if (ThrowOnRename)
            {
                throw new InvalidOperationException("changename 崩溃");
            }

            if (FailOnRename)
            {
                return PowerPlanStepResult.Fail("powercfg /changename", 5);
            }

            var index = Schemes.FindIndex(s => string.Equals(s.Guid, schemeGuid, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                Schemes[index] = Schemes[index] with { Name = name };
            }

            return PowerPlanStepResult.Ok;
        }

        public PowerPlanStepResult SetActiveScheme(string schemeGuid)
        {
            Commands.Add("setactive");
            if (ThrowOnSetActive)
            {
                throw new InvalidOperationException("setactive 崩溃");
            }

            if (FailOnSetActive)
            {
                return PowerPlanStepResult.Fail("powercfg /setactive", 1);
            }

            ActiveGuid = schemeGuid;
            return PowerPlanStepResult.Ok;
        }

        public PowerPlanStepResult DeleteScheme(string schemeGuid)
        {
            Commands.Add("delete");
            if (ThrowOnDelete)
            {
                throw new InvalidOperationException("delete 崩溃");
            }

            if (FailOnDelete)
            {
                return PowerPlanStepResult.Fail("powercfg /delete", 3);
            }

            Deleted.Add(schemeGuid);
            Schemes.RemoveAll(s => string.Equals(s.Guid, schemeGuid, StringComparison.OrdinalIgnoreCase));
            if (string.Equals(ActiveGuid, schemeGuid, StringComparison.OrdinalIgnoreCase))
            {
                ActiveGuid = null;
            }

            return PowerPlanStepResult.Ok;
        }

        public PowerPlanSettingsApplyResult ApplyOptimizationSettings(string schemeGuid)
        {
            Commands.Add("applysettings");
            return ThrowOnApply
                ? throw new InvalidOperationException("setacvalueindex 崩溃")
                : ApplyResult;
        }
    }

    private sealed class FakeStateStore : IPowerPlanStateStore
    {
        public string? Recorded { get; set; }
        public int ClearCalls { get; private set; }
        public bool ThrowOnSave { get; set; }
        public bool ThrowOnRead { get; set; }
        public bool ThrowOnClear { get; set; }

        public string? GetPreviousActiveSchemeGuid() =>
            ThrowOnRead ? throw new InvalidOperationException("读取记录崩溃") : Recorded;

        public void SavePreviousActiveSchemeGuid(string guid)
        {
            if (ThrowOnSave)
            {
                throw new InvalidOperationException("写注册表失败");
            }

            Recorded = guid;
        }

        public void ClearPreviousActiveSchemeGuid()
        {
            if (ThrowOnClear)
            {
                throw new InvalidOperationException("清除记录崩溃");
            }

            ClearCalls++;
        }
    }

    // ---- 创建 / 更新 ----

    [Fact]
    public void CreateOrUpdate_NotExisting_CreatesRenamesAppliesAndActivates()
    {
        var adapter = new FakeAdapter { ActiveGuid = "user-plan" };
        var state = new FakeStateStore();
        var service = new PowerPlanService(adapter, state);

        var result = service.CreateOrUpdate();

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["duplicatescheme", "changename", "applysettings", "setactive"], adapter.Commands);
        Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, adapter.ActiveGuid);
        // 激活前记录了用户的原活动方案。
        Assert.Equal("user-plan", state.Recorded);
        Assert.Empty(result.Warnings);
    }

    /// <summary>当前活动方案已是本工具方案时不覆盖记录（保留最初原方案）。</summary>
    [Fact]
    public void CreateOrUpdate_AlreadyActive_KeepsPreviousRecord()
    {
        var adapter = new FakeAdapter
        {
            Schemes = [new PowerPlanScheme(KnownIdentifiers.GamePowerPlanGuid, KnownIdentifiers.PowerPlanName, true)],
            ActiveGuid = KnownIdentifiers.GamePowerPlanGuid,
        };
        var state = new FakeStateStore { Recorded = "user-plan" };
        var service = new PowerPlanService(adapter, state);

        var result = service.CreateOrUpdate();

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("user-plan", state.Recorded);
        Assert.DoesNotContain("duplicatescheme", adapter.Commands);
    }

    /// <summary>已存在本工具方案（固定 GUID）：幂等更新（不再复制新方案），重新应用设置并激活。</summary>
    [Fact]
    public void CreateOrUpdate_ExistingPlanByGuid_UpdatesWithoutDuplicate()
    {
        var adapter = new FakeAdapter
        {
            Schemes = [new PowerPlanScheme(KnownIdentifiers.GamePowerPlanGuid, KnownIdentifiers.PowerPlanName, false)],
            ActiveGuid = "user-plan",
        };
        var state = new FakeStateStore();
        var service = new PowerPlanService(adapter, state);

        var result = service.CreateOrUpdate();

        Assert.True(result.Succeeded, result.Error);
        Assert.DoesNotContain("duplicatescheme", adapter.Commands);
        Assert.Contains("applysettings", adapter.Commands);
        Assert.Contains("setactive", adapter.Commands);
    }

    /// <summary>
    /// PWR-01 主用例：用户把方案改名后，仍按固定 GUID 认领（不再"找不到方案"），
    /// 并把显示名称改回标准名称。
    /// </summary>
    [Fact]
    public void CreateOrUpdate_RenamedPlan_ReusesByGuidAndRestoresCanonicalName()
    {
        var adapter = new FakeAdapter
        {
            Schemes = [new PowerPlanScheme(KnownIdentifiers.GamePowerPlanGuid, "我的游戏方案", false)],
            ActiveGuid = "user-plan",
        };
        var service = new PowerPlanService(adapter, new FakeStateStore());

        var result = service.CreateOrUpdate();

        Assert.True(result.Succeeded, result.Error);
        Assert.DoesNotContain("duplicatescheme", adapter.Commands);
        Assert.Contains("changename", adapter.Commands);
        Assert.Equal(KnownIdentifiers.PowerPlanName, adapter.Schemes.Single().Name);
        Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, adapter.ActiveGuid);
        Assert.Empty(result.Warnings);
    }

    /// <summary>改名回标准名称失败不阻断复用与激活，但必须作为警告报告。</summary>
    [Fact]
    public void CreateOrUpdate_RenamedPlanRenameFails_StillActivatesWithWarning()
    {
        var adapter = new FakeAdapter
        {
            Schemes = [new PowerPlanScheme(KnownIdentifiers.GamePowerPlanGuid, "我的游戏方案", false)],
            ActiveGuid = "user-plan",
            FailOnRename = true,
        };
        var service = new PowerPlanService(adapter, new FakeStateStore());

        var result = service.CreateOrUpdate();

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, adapter.ActiveGuid);
        Assert.Contains(result.Warnings, w => w.Contains("重命名回标准名称失败"));
        Assert.Contains("重命名回标准名称失败", result.Message);
        Assert.DoesNotContain("delete", adapter.Commands);
    }

    /// <summary>同名不同 GUID 的方案属于别的所有者：报冲突，且一次写入都不做。</summary>
    [Fact]
    public void CreateOrUpdate_SameNameDifferentGuid_ReportsConflictWithoutAnyWrite()
    {
        var adapter = new FakeAdapter
        {
            Schemes = [new PowerPlanScheme("foreign-guid", KnownIdentifiers.PowerPlanName, false)],
            ActiveGuid = "foreign-guid",
        };
        var service = new PowerPlanService(adapter, new FakeStateStore());

        var result = service.CreateOrUpdate();

        Assert.False(result.Succeeded);
        Assert.Contains("同名但 GUID 不同", result.Error);
        Assert.Contains("foreign-guid", result.Error);
        Assert.Empty(adapter.Commands);
        Assert.Equal("foreign-guid", adapter.ActiveGuid);
        Assert.Equal(KnownIdentifiers.PowerPlanName, adapter.Schemes.Single().Name);
    }

    /// <summary>改名失败 → 删除本次复制出的方案（不留半成品）。</summary>
    [Fact]
    public void CreateOrUpdate_RenameFails_DeletesDuplicatedPlan()
    {
        var adapter = new FakeAdapter { ActiveGuid = "user-plan", FailOnRename = true };
        var state = new FakeStateStore();
        var service = new PowerPlanService(adapter, state);

        var result = service.CreateOrUpdate();

        Assert.False(result.Succeeded);
        Assert.Contains("重命名电源方案失败", result.Error);
        Assert.Contains("已删除本次复制的方案", result.Error);
        Assert.Equal([KnownIdentifiers.GamePowerPlanGuid], adapter.Deleted);
        Assert.Empty(adapter.Schemes);
        // 改名在记录原方案之前失败：记录未被写入，也没有任何激活动作。
        Assert.Null(state.Recorded);
        Assert.DoesNotContain("setactive", adapter.Commands);
    }

    /// <summary>激活失败 → 删除本次复制出的方案（旧实现把计划留在系统里且未激活）。</summary>
    [Fact]
    public void CreateOrUpdate_SetActiveFails_DeletesDuplicatedPlan()
    {
        var adapter = new FakeAdapter { FailOnSetActive = true, ActiveGuid = "user-plan" };
        var service = new PowerPlanService(adapter, new FakeStateStore());

        var result = service.CreateOrUpdate();

        Assert.False(result.Succeeded);
        Assert.Contains("激活电源方案失败", result.Error);
        Assert.Contains("已删除本次复制的方案", result.Error);
        Assert.Equal([KnownIdentifiers.GamePowerPlanGuid], adapter.Deleted);
        Assert.Empty(adapter.Schemes);
    }

    /// <summary>补偿删除也失败时，失败文本必须指出可能残留的 GUID（不谎报"已清理"）。</summary>
    [Fact]
    public void CreateOrUpdate_CompensationDeleteFails_ReportsResidualGuid()
    {
        var adapter = new FakeAdapter { ActiveGuid = "user-plan", FailOnRename = true, FailOnDelete = true };
        var service = new PowerPlanService(adapter, new FakeStateStore());

        var result = service.CreateOrUpdate();

        Assert.False(result.Succeeded);
        Assert.Contains("补偿删除失败", result.Error);
        Assert.Contains($"可能残留方案 GUID：{KnownIdentifiers.GamePowerPlanGuid}", result.Error);
        Assert.Single(adapter.Schemes);
    }

    /// <summary>复制出的 GUID 不是固定 GUID → 这份方案无法被识别 / 删除，必须补偿掉并如实失败。</summary>
    [Fact]
    public void CreateOrUpdate_DuplicateReturnsUnexpectedGuid_DeletesItAndFails()
    {
        var adapter = new FakeAdapter { ActiveGuid = "user-plan", DuplicateGuidOverride = "other-guid" };
        var service = new PowerPlanService(adapter, new FakeStateStore());

        var result = service.CreateOrUpdate();

        Assert.False(result.Succeeded);
        Assert.Contains("GUID 与固定 GUID 不一致", result.Error);
        Assert.Equal(["other-guid"], adapter.Deleted);
        Assert.Empty(adapter.Schemes);
        Assert.DoesNotContain("setactive", adapter.Commands);
    }

    /// <summary>适配器中途抛异常也要补偿：不把半创建的计划留在系统里。</summary>
    [Fact]
    public void CreateOrUpdate_AdapterThrowsMidway_DeletesDuplicatedPlan()
    {
        var adapter = new FakeAdapter { ActiveGuid = "user-plan", ThrowOnRename = true };
        var service = new PowerPlanService(adapter, new FakeStateStore());

        var result = service.CreateOrUpdate();

        Assert.False(result.Succeeded);
        Assert.Contains("创建电源计划失败", result.Error);
        Assert.Contains("changename 崩溃", result.Error);
        Assert.Equal([KnownIdentifiers.GamePowerPlanGuid], adapter.Deleted);
        Assert.Empty(adapter.Schemes);
    }

    /// <summary>PWR-05：既有方案更新路径的契约外异常同样折算为结构化失败（不穿透用例层）。</summary>
    [Fact]
    public void CreateOrUpdate_ExistingPlanAdapterThrows_ReturnsStructuredFailure()
    {
        var adapter = new FakeAdapter
        {
            Schemes = [new PowerPlanScheme(KnownIdentifiers.GamePowerPlanGuid, "我的游戏方案", true)],
            ActiveGuid = KnownIdentifiers.GamePowerPlanGuid,
            ThrowOnRename = true,
        };
        var service = new PowerPlanService(adapter, new FakeStateStore());

        var result = service.CreateOrUpdate();

        Assert.False(result.Succeeded);
        Assert.Contains("更新游戏电源计划失败", result.Error);
        Assert.Contains("changename 崩溃", result.Error);
        Assert.Empty(adapter.Deleted);
    }

    /// <summary>缺失设置项降级为逐项警告（best-effort）：方案仍创建并激活。</summary>
    [Fact]
    public void CreateOrUpdate_SettingsPartiallyFail_StillActivatesAndWarns()
    {
        var adapter = new FakeAdapter
        {
            ActiveGuid = "user-plan",
            ApplyResult = new PowerPlanSettingsApplyResult(false, ["USB 选择性暂停（AC，退出码 1）"]),
        };
        var service = new PowerPlanService(adapter, new FakeStateStore());

        var result = service.CreateOrUpdate();

        Assert.True(result.Succeeded, result.Error);
        Assert.Contains(result.Warnings, w => w.Contains("部分电源设置未应用") && w.Contains("USB 选择性暂停"));
        Assert.Contains("部分电源设置未应用", result.Message);
        Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, adapter.ActiveGuid);
        Assert.Empty(adapter.Deleted);
    }

    /// <summary>设置项写入抛异常同样只降级为警告。</summary>
    [Fact]
    public void CreateOrUpdate_SettingsThrow_StillActivatesAndWarns()
    {
        var adapter = new FakeAdapter { ActiveGuid = "user-plan", ThrowOnApply = true };
        var service = new PowerPlanService(adapter, new FakeStateStore());

        var result = service.CreateOrUpdate();

        Assert.True(result.Succeeded, result.Error);
        Assert.Contains(result.Warnings, w => w.Contains("应用电源设置时发生异常"));
        Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, adapter.ActiveGuid);
    }

    /// <summary>读取原活动方案失败不再静默：创建仍成功，但明确警告"删除时将回退平衡"。</summary>
    [Fact]
    public void CreateOrUpdate_PreviousActiveUnreadable_WarnsButStillActivates()
    {
        var adapter = new FakeAdapter { ActiveGuid = null };
        var state = new FakeStateStore();
        var service = new PowerPlanService(adapter, state);

        var result = service.CreateOrUpdate();

        Assert.True(result.Succeeded, result.Error);
        Assert.Contains(result.Warnings, w => w.Contains("无法读取当前活动方案") && w.Contains("平衡"));
        Assert.Null(state.Recorded);
        Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, adapter.ActiveGuid);
    }

    /// <summary>状态存储写入抛异常被吞成警告（不阻断激活），不冒泡成未处理异常。</summary>
    [Fact]
    public void CreateOrUpdate_StateStoreThrows_WarnsButStillActivates()
    {
        var adapter = new FakeAdapter { ActiveGuid = "user-plan" };
        var state = new FakeStateStore { ThrowOnSave = true };
        var service = new PowerPlanService(adapter, state);

        var result = service.CreateOrUpdate();

        Assert.True(result.Succeeded, result.Error);
        Assert.Contains(result.Warnings, w => w.Contains("记录原活动方案失败") && w.Contains("写注册表失败"));
        Assert.Null(state.Recorded);
        Assert.Single(adapter.Schemes);
        Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, adapter.ActiveGuid);
    }

    // ---- 删除 ----

    [Fact]
    public void Remove_PlanMissing_IdempotentSuccess()
    {
        var adapter = new FakeAdapter();
        var service = new PowerPlanService(adapter, new FakeStateStore());

        var result = service.Remove();

        Assert.True(result.Succeeded, result.Error);
        Assert.Empty(adapter.Commands);
        Assert.Empty(result.Warnings);
    }

    /// <summary>方案被改名后仍能按 GUID 删除（旧实现按名称查找会报"无需删除"）。</summary>
    [Fact]
    public void Remove_RenamedPlan_DeletesByGuid()
    {
        var adapter = new FakeAdapter
        {
            Schemes = [new PowerPlanScheme(KnownIdentifiers.GamePowerPlanGuid, "我的游戏方案", false)],
            ActiveGuid = "user-plan",
        };
        var service = new PowerPlanService(adapter, new FakeStateStore());

        var result = service.Remove();

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal([KnownIdentifiers.GamePowerPlanGuid], adapter.Deleted);
        Assert.DoesNotContain("setactive", adapter.Commands);
    }

    /// <summary>PWR-05：删除路径的适配器契约外异常折算为结构化失败（不穿透用例层）。</summary>
    [Fact]
    public void Remove_AdapterThrows_ReturnsStructuredFailure()
    {
        var adapter = new FakeAdapter
        {
            Schemes = [new PowerPlanScheme(KnownIdentifiers.GamePowerPlanGuid, KnownIdentifiers.PowerPlanName, false)],
            ActiveGuid = "user-plan",
            ThrowOnDelete = true,
        };
        var service = new PowerPlanService(adapter, new FakeStateStore());

        var result = service.Remove();

        Assert.False(result.Succeeded);
        Assert.Contains("删除电源计划失败", result.Error);
        Assert.Contains("delete 崩溃", result.Error);
        Assert.Empty(adapter.Deleted);
    }

    /// <summary>同名不同 GUID 的方案不属于本工具：只提示，不删除。</summary>
    [Fact]
    public void Remove_SameNameDifferentGuid_KeepsForeignPlanAndWarns()
    {
        var adapter = new FakeAdapter
        {
            Schemes = [new PowerPlanScheme("foreign-guid", KnownIdentifiers.PowerPlanName, true)],
            ActiveGuid = "foreign-guid",
        };
        var service = new PowerPlanService(adapter, new FakeStateStore());

        var result = service.Remove();

        Assert.True(result.Succeeded, result.Error);
        Assert.Empty(adapter.Commands);
        Assert.Empty(adapter.Deleted);
        Assert.Contains(result.Warnings, w => w.Contains("不属于本工具") && w.Contains("foreign-guid"));
    }

    [Fact]
    public void Remove_PlanActive_RestoresRecordedPlanThenDeletes()
    {
        var adapter = new FakeAdapter
        {
            // 列表中须包含记录的原方案（服务仅在记录方案仍存在时恢复）。
            Schemes =
            [
                new PowerPlanScheme(KnownIdentifiers.GamePowerPlanGuid, KnownIdentifiers.PowerPlanName, true),
                new PowerPlanScheme("user-plan", "用户方案", false),
            ],
            ActiveGuid = KnownIdentifiers.GamePowerPlanGuid,
        };
        var state = new FakeStateStore { Recorded = "user-plan" };
        var service = new PowerPlanService(adapter, state);

        var result = service.Remove();

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("user-plan", result.RestoredSchemeGuid);
        Assert.Equal("user-plan", adapter.ActiveGuid);
        Assert.DoesNotContain(adapter.Schemes, s => s.Guid == KnownIdentifiers.GamePowerPlanGuid);
        Assert.Equal(1, state.ClearCalls);
    }

    /// <summary>记录的原方案已不存在 → 回退内置"平衡"。</summary>
    [Fact]
    public void Remove_RecordedPlanGone_FallsBackToBalanced()
    {
        var adapter = new FakeAdapter
        {
            Schemes = [new PowerPlanScheme(KnownIdentifiers.GamePowerPlanGuid, KnownIdentifiers.PowerPlanName, true)],
            ActiveGuid = KnownIdentifiers.GamePowerPlanGuid,
        };
        var state = new FakeStateStore { Recorded = "deleted-plan" };
        var service = new PowerPlanService(adapter, state);

        var result = service.Remove();

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(KnownIdentifiers.BalancedPowerPlanGuid, result.RestoredSchemeGuid);
        Assert.Equal(KnownIdentifiers.BalancedPowerPlanGuid, adapter.ActiveGuid);
    }

    /// <summary>读取记录抛异常 → 回退"平衡"并如实警告（不再静默）。</summary>
    [Fact]
    public void Remove_RecordReadThrows_FallsBackToBalancedWithWarning()
    {
        var adapter = new FakeAdapter
        {
            Schemes = [new PowerPlanScheme(KnownIdentifiers.GamePowerPlanGuid, KnownIdentifiers.PowerPlanName, true)],
            ActiveGuid = KnownIdentifiers.GamePowerPlanGuid,
        };
        var service = new PowerPlanService(adapter, new FakeStateStore { ThrowOnRead = true });

        var result = service.Remove();

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(KnownIdentifiers.BalancedPowerPlanGuid, result.RestoredSchemeGuid);
        Assert.Contains(result.Warnings, w => w.Contains("读取原活动方案记录失败"));
    }

    [Fact]
    public void Remove_CannotReadActiveScheme_CancelsDelete()
    {
        var adapter = new FakeAdapter
        {
            Schemes = [new PowerPlanScheme(KnownIdentifiers.GamePowerPlanGuid, KnownIdentifiers.PowerPlanName, true)],
            ActiveGuid = null,
        };
        var service = new PowerPlanService(adapter, new FakeStateStore());

        var result = service.Remove();

        Assert.False(result.Succeeded);
        Assert.Contains("无法确认当前活动方案", result.Error);
        Assert.NotEmpty(adapter.Schemes);
        Assert.DoesNotContain("delete", adapter.Commands);
    }

    /// <summary>删除已生效：清除记录失败只降级为警告，不把已完成的删除报成失败。</summary>
    [Fact]
    public void Remove_ClearRecordFails_StillSucceedsWithWarning()
    {
        var adapter = new FakeAdapter
        {
            Schemes = [new PowerPlanScheme(KnownIdentifiers.GamePowerPlanGuid, KnownIdentifiers.PowerPlanName, true)],
            ActiveGuid = KnownIdentifiers.GamePowerPlanGuid,
        };
        var service = new PowerPlanService(adapter, new FakeStateStore { ThrowOnClear = true });

        var result = service.Remove();

        Assert.True(result.Succeeded, result.Error);
        Assert.Contains(result.Warnings, w => w.Contains("清除原活动方案记录失败"));
        Assert.Contains("清除原活动方案记录失败", result.Message);
        Assert.Empty(adapter.Schemes);
    }
}
