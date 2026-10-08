using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 页面共享呈现文本回归（MAINT-02）：WMI 订阅详情、设置来源汇总与批量失败摘要各只有一份实现，
/// 用例逐字锁定收敛前三处调用点的既有文案（自动优化页开关说明 / 状态页卡片 / 两页汇总 / 批量结局）。
/// </summary>
public sealed class ViewModelTextTests
{
    private static WmiSubscriptionState Wmi(
        bool querySucceeded = true,
        bool filter = true,
        bool consumer = true,
        bool binding = true,
        string? error = null) => new()
    {
        FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
        ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
        FilterExists = filter,
        ConsumerExists = consumer,
        BindingExists = binding,
        QuerySucceeded = querySucceeded,
        Error = error,
    };

    private static OptimizerStatus Status(
        SettingsSource source = SettingsSource.File,
        int gameCount = 2,
        string? fallbackReason = null,
        params string[] warnings) => new()
    {
        AntiCheatWmi = Wmi(),
        GameAffinityWmi = Wmi(querySucceeded: false, filter: false, consumer: false, binding: false),
        PowerPlan = new PowerPlanStatus(),
        SettingsSource = source,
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

    [Theory]
    [InlineData(SettingsSource.File, "来源：games.json（2 项）")]
    [InlineData(SettingsSource.Defaults, "来源：内置默认（2 项）")]
    public void SettingsSummary_KeepsEachPageOwnPrefix(SettingsSource source, string expected) =>
        Assert.Equal(expected, ViewModelText.SettingsSummary(Status(source: source), "来源"));

    [Fact]
    public void SettingsSummary_AppendsFallbackReasonAndParseWarningCount() =>
        Assert.Equal("配置来源：内置默认（2 项）；配置文件缺失；1 条解析警告",
            ViewModelText.SettingsSummary(
                Status(source: SettingsSource.Defaults, fallbackReason: "配置文件缺失", warnings: ["第 3 项无效，已跳过"]),
                "配置来源"));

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
}
