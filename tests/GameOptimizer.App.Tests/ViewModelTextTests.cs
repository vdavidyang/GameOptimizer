using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Backup;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 页面与诊断报告共享呈现文本回归（MAINT-02）：WMI 订阅详情、设置来源汇总与批量失败摘要各只有一份实现，
/// 用例逐字锁定诊断报告分节、状态页汇总与批量结局的既有文案。
/// </summary>
public sealed class ViewModelTextTests
{
    private static WmiSubscriptionState Wmi(
        bool querySucceeded = true,
        bool filter = true,
        bool consumer = true,
        bool binding = true,
        string? error = null,
        string? query = null,
        string? commandLine = null) => new()
    {
        FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
        ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
        FilterExists = filter,
        ConsumerExists = consumer,
        BindingExists = binding,
        QuerySucceeded = querySucceeded,
        Error = error,
        FilterQuery = query,
        ConsumerCommandLine = commandLine,
    };

    private static OptimizerStatus Status(
        SettingsSource source = SettingsSource.File,
        int gameCount = 2,
        string? fallbackReason = null,
        params string[] warnings) => Status(source, SettingsLoadOutcome.Ok, gameCount, fallbackReason, warnings);

    private static OptimizerStatus Status(
        SettingsSource source,
        SettingsLoadOutcome outcome,
        int gameCount,
        string? fallbackReason,
        string[] warnings) => new()
    {
        AntiCheatWmi = Wmi(),
        GameAffinityWmi = Wmi(querySucceeded: false, filter: false, consumer: false, binding: false),
        GameExitWmi = Wmi(),
        GameLaunchWmi = Wmi(),
        PowerPlan = new PowerPlanStatus(),
        PowerSupply = new PowerSupplyStatus(),
        Topology = new ProcessorTopology(),
        SettingsSource = source,
        SettingsOutcome = outcome,
        GameListCount = gameCount,
        SettingsFallbackReason = fallbackReason,
        SettingsWarnings = warnings,
    };

    [Fact]
    public void WmiSubscriptionDetail_CompleteSubscription_ListsTheThreeParts() =>
        Assert.Equal("filter / consumer / binding 三要素齐全", ViewModelText.WmiSubscriptionDetail(Wmi()));

    [Theory]
    [InlineData(true, true, false, "三要素缺失：filter=True，consumer=True，binding=False")]
    [InlineData(false, false, false, "三要素缺失：filter=False，consumer=False，binding=False")]
    public void WmiSubscriptionDetail_Incomplete_EnumeratesMissingParts(
        bool filter, bool consumer, bool binding, string expected) =>
        Assert.Equal(expected, ViewModelText.WmiSubscriptionDetail(new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
            ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
            FilterExists = filter,
            ConsumerExists = consumer,
            BindingExists = binding,
        }));

    [Fact]
    public void WmiSubscriptionDetail_QueryFailure_ReportsTheReasonAndFallsBackToTheCardLabel()
    {
        Assert.Equal("注入的 WMI 查询失败",
            ViewModelText.WmiSubscriptionDetail(Wmi(querySucceeded: false, filter: false, consumer: false, binding: false, error: "注入的 WMI 查询失败")));

        // 状态契约保证查询失败时 Error 非空；回退文本与状态页该卡片的"查询失败"标签同字。
        Assert.Equal("查询失败", ViewModelText.WmiSubscriptionDetail(Wmi(querySucceeded: false, error: null)));
    }

    /// <summary>
    /// FEAT-07 冲突检测：报告分节携带内容归类结论时按它呈现 —— Foreign 说明"内容不是当前配置写入的"，
    /// 归类一致明示"内容与当前配置一致"；未归类（状态页等）保持原结构口径。
    /// </summary>
    [Fact]
    public void WmiSubscriptionDetail_ClassifiedContent_PrefersTheClassificationOverStructure()
    {
        var foreign = Wmi(query: "别人的 WQL", commandLine: @"D:\Old\Worker.exe optimize-anticheat")
            .WithContentClassification("期望 WQL", "期望回调");
        Assert.Equal(
            "三要素齐全，但内容不是当前配置写入的（可能为同名订阅、旧版本残留或回调指向其他程序）",
            ViewModelText.WmiSubscriptionDetail(foreign));

        var matching = Wmi(query: "期望 WQL", commandLine: "期望回调")
            .WithContentClassification("期望 WQL", "期望回调");
        Assert.Equal(
            "filter / consumer / binding 三要素齐全，内容与当前配置一致",
            ViewModelText.WmiSubscriptionDetail(matching));

        // 未归类（ContentCompleteness=null）：状态页口径不变。
        Assert.Equal("filter / consumer / binding 三要素齐全", ViewModelText.WmiSubscriptionDetail(Wmi()));
    }

    [Theory]
    [InlineData(SettingsSource.File, "来源：games.json · 2 项")]
    [InlineData(SettingsSource.Defaults, "来源：内置默认 · 2 项")]
    public void SettingsSummary_KeepsEachPageOwnPrefix(SettingsSource source, string expected) =>
        Assert.Equal(expected, ViewModelText.SettingsSummary(Status(source: source), "来源"));

    [Fact]
    public void SettingsSummary_AppendsFallbackReasonAndParseWarningCount() =>
        Assert.Equal("配置来源：内置默认 · 2 项；配置文件缺失；1 条解析警告",
            ViewModelText.SettingsSummary(
                Status(source: SettingsSource.Defaults, fallbackReason: "配置文件缺失", warnings: ["第 3 项无效，已跳过"]),
                "配置来源"));

    /// <summary>
    /// CFG-01：配置存在但读不到 / 损坏时，列表只是兜底展示值 —— 汇总必须写明来源与"自动优化已暂停"，
    /// 否则"来源：内置默认"会被用户读成"我没有配置过游戏"。
    /// </summary>
    [Fact]
    public void SettingsSummary_UnreadableConfig_ReportsLastKnownGoodAndPausedAutomation() =>
        Assert.Equal("来源：上次读取成功的配置 · 2 项；配置不可读，自动优化已暂停；读取 games.json 失败",
            ViewModelText.SettingsSummary(
                Status(SettingsSource.LastKnownGood, SettingsLoadOutcome.Transient, 2, "读取 games.json 失败", []),
                "来源"));

    /// <summary>文件不存在（Missing）仍按既有口径显示"内置默认"，不额外提示暂停；回退原因不重复解释。</summary>
    [Fact]
    public void SettingsSummary_MissingConfig_KeepsDefaultsWording() =>
        Assert.Equal("来源：内置默认 · 2 项",
            ViewModelText.SettingsSummary(
                Status(SettingsSource.Defaults, SettingsLoadOutcome.Missing, 2, "games.json 不存在（已回退内置默认列表）", []),
                "来源"));

    /// <summary>PWR-01：本工具方案（固定 GUID）存在时没有附加说明；被改名时说明当前名称。</summary>
    [Fact]
    public void PowerPlanNotes_OwnPlanWithCanonicalName_IsEmpty() =>
        Assert.Empty(ViewModelText.PowerPlanNotes(new PowerPlanStatus
        {
            Exists = true,
            Guid = KnownIdentifiers.GamePowerPlanGuid,
            Name = KnownIdentifiers.PowerPlanName,
            IsActive = true,
        }));

    [Fact]
    public void PowerPlanNotes_RenamedOwnPlan_ReportsCurrentName() =>
        Assert.Equal(
            $"当前显示名称：我的游戏方案（标准名称：{KnownIdentifiers.PowerPlanName}）",
            ViewModelText.PowerPlanNotes(new PowerPlanStatus
            {
                Exists = true,
                Guid = KnownIdentifiers.GamePowerPlanGuid,
                Name = "我的游戏方案",
                IsActive = false,
            }));

    /// <summary>同名不同 GUID 的方案不是本工具方案：说明归属，避免被读成"未创建的方案不见了"。</summary>
    [Fact]
    public void PowerPlanNotes_ForeignSameNamePlan_ReportsNotOwned() =>
        Assert.Equal(
            "存在同名但 GUID 不同的方案（foreign-guid），不属于本工具",
            ViewModelText.PowerPlanNotes(new PowerPlanStatus { Exists = false, ForeignSameNameGuid = "foreign-guid" }));

    [Fact]
    public void PowerPlanNotes_QueryFailed_StaysSilent() =>
        Assert.Empty(ViewModelText.PowerPlanNotes(PowerPlanStatus.Failed("注入的电源查询失败")));

    [Fact]
    public void FailureDetails_JoinsFailedTargetsWithTheirMessageAndSkipsTheRest()
    {
        var items = new[]
        {
            new OperationItemResult("game1.exe", OperationStatus.Succeeded, "已写入"),
            new OperationItemResult("游戏一", OperationStatus.Failed, "注入的写入失败"),
            new OperationItemResult("sguard.exe", OperationStatus.EnumerationFailed, "进程枚举失败：拒绝访问。"),
            new OperationItemResult("游戏二", OperationStatus.Skipped, "未运行"),
        };

        Assert.Equal("游戏一：注入的写入失败；sguard.exe：进程枚举失败：拒绝访问。", ViewModelText.FailureDetails(items));
        Assert.Empty(ViewModelText.FailureDetails([new OperationItemResult("game1.exe", OperationStatus.Succeeded, "已写入")]));
    }

    // ---- FEAT-35：配置备份的呈现文本 ----

    [Fact]
    public void DescribeBackupReason_MapsKnownReasonsAndUnknownNames()
    {
        Assert.Equal("普通保存前备份", ViewModelText.DescribeBackupReason(SettingsBackupReasons.Save, recognized: true));
        Assert.Equal("配置导入前备份", ViewModelText.DescribeBackupReason(SettingsBackupReasons.Import, recognized: true));
        Assert.Equal("配置档切换前备份", ViewModelText.DescribeBackupReason(SettingsBackupReasons.Profile, recognized: true));
        Assert.Equal("快照恢复前备份", ViewModelText.DescribeBackupReason(SettingsBackupReasons.Restore, recognized: true));
        Assert.Equal("旧格式迁移前备份", ViewModelText.DescribeBackupReason(SettingsBackupReasons.Legacy, recognized: true));
        Assert.Equal("损坏文件副本", ViewModelText.DescribeBackupReason(SettingsBackupReasons.Invalid, recognized: true));
        Assert.Equal("配置急救恢复前备份", ViewModelText.DescribeBackupReason(SettingsBackupReasons.FirstAid, recognized: true));
        // 符合命名但原因未知：原文呈现，不猜来源；不符合命名：如实标注手工复制。
        Assert.Equal("备份（WeirdReason）", ViewModelText.DescribeBackupReason("WeirdReason", recognized: true));
        Assert.Equal("未识别的备份命名（可能是手工复制）", ViewModelText.DescribeBackupReason(string.Empty, recognized: false));
    }

    [Fact]
    public void DescribeBackupPreview_RendersDiffCountsAndWarnings()
    {
        var preview = new SettingsBackupPreview
        {
            Path = "C:\\ignored",
            FileName = "games.json.Save-20261201-100000.bak",
            Outcome = SettingsBackupPreviewOutcome.Ok,
            GamesInBackup = 2,
            AntiCheatInBackup = 1,
            CurrentReadable = true,
            Games = new SettingsBackupDiff(1, 2, 3, 4),
            AntiCheat = new SettingsBackupDiff(0, 0, 1, 0),
            Warnings = ["第 3 条无效已跳过"],
        };

        var text = ViewModelText.DescribeBackupPreview(preview);

        Assert.Contains("备份 games.json.Save-20261201-100000.bak：游戏 2 项，反作弊 1 项", text);
        Assert.Contains("游戏：恢复后新增 1 项、移除 2 项、变化 3 项、不变 4 项", text);
        Assert.Contains("反作弊：恢复后新增 0 项、移除 0 项、变化 1 项、不变 0 项", text);
        Assert.Contains("解析警告 1 条", text);
        Assert.DoesNotContain("C:\\ignored", text);
    }

    [Fact]
    public void DescribeBackupPreview_UnreadableCurrentConfig_ExplainsReplacementAndRollback()
    {
        var preview = new SettingsBackupPreview
        {
            Path = "C:\\ignored",
            FileName = "games.json.Save-20261201-100000.bak",
            Outcome = SettingsBackupPreviewOutcome.Ok,
            CurrentReadable = false,
        };

        var text = ViewModelText.DescribeBackupPreview(preview);

        Assert.Contains("当前配置不可读", text);
        Assert.Contains("恢复将以备份内容整份替换", text);
        Assert.Contains("可回退", text);
    }

    [Fact]
    public void DescribeBackupRestore_RendersSuccessBackupPathAndNotes()
    {
        var result = new SettingsBackupRestoreResult(
            true, null, "C:\\Data\\games.json.FirstAid-20261202-120000.bak", GamesWritten: 2, AntiCheatWritten: 1)
        {
            Notes = ["恢复后反作弊自动优化订阅列表为空，已禁用订阅"],
        };

        var text = ViewModelText.DescribeBackupRestore(result);

        Assert.Contains("恢复完成：写入游戏 2 项、反作弊 1 项", text);
        Assert.Contains("恢复前的配置已备份：games.json.FirstAid-20261202-120000.bak", text);
        Assert.Contains("备注：恢复后反作弊自动优化订阅列表为空，已禁用订阅", text);
        Assert.DoesNotContain("C:\\Data", text);
    }

    [Fact]
    public void DescribeBackupRestore_FailureReportsReasonWithoutBackupLine()
    {
        var text = ViewModelText.DescribeBackupRestore(
            new SettingsBackupRestoreResult(false, "注入的写入失败"));

        Assert.Contains("恢复失败（当前配置未修改）：注入的写入失败", text);
        Assert.DoesNotContain("恢复前的配置已备份", text);
    }
}
