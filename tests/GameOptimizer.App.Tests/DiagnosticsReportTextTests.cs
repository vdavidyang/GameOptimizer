using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 诊断报告呈现文本回归（FEAT-04）：结构化报告 → 可复制纯文本的映射、
/// 逐分节失败标注、>64 判定文案与脱敏开关（隐藏用户名与路径）。全部输入为内存构造，不触碰系统。
/// </summary>
public sealed class DiagnosticsReportTextTests
{
    [Fact]
    public void Build_HealthyReport_ContainsEverySectionLine()
    {
        var text = DiagnosticsReportText.Build(DiagnosticsReportFixtures.HealthyReport(), mask: false);

        Assert.Contains("GameOptimizer 自检诊断报告", text);
        Assert.Contains("版本：1.0.0", text);
        Assert.Contains($"运行用户：{DiagnosticsReportFixtures.TesterName}（已提升：是）", text);
        Assert.Contains($"数据目录：{DiagnosticsReportFixtures.TesterDataDirectory}", text);
        Assert.Contains("逻辑处理器：8（反作弊末核绑定：支持）", text);
        Assert.Contains("反作弊订阅：filter / consumer / binding 三要素齐全", text);
        Assert.Contains("相关性订阅：filter / consumer / binding 三要素齐全", text);
        Assert.Contains("已创建并激活", text);
        Assert.Contains("备份进程：2 个（game1.exe、game2.exe）", text);
        Assert.Contains($"缺失：{AppTestHarness.WorkerExePath}", text);
        Assert.Contains("已加固：SYSTEM / Administrators 完全控制，Users 只读，继承已关闭", text);
        Assert.Contains("来源：games.json（游戏 2 项，反作弊 1 项）", text);
    }

    [Fact]
    public void Build_MaskHidesUserNameAndPathsOnly()
    {
        var text = DiagnosticsReportText.Build(DiagnosticsReportFixtures.HealthyReport(), mask: true);

        Assert.Contains("运行用户：（已隐藏）（已提升：是）", text);
        Assert.Contains("数据目录：（已隐藏）", text);
        Assert.Contains("缺失：（已隐藏）", text);
        Assert.DoesNotContain(DiagnosticsReportFixtures.TesterName, text);
        Assert.DoesNotContain(DiagnosticsReportFixtures.TesterDataDirectory, text);
        Assert.DoesNotContain(AppTestHarness.WorkerExePath, text);
        // 非敏感事实不脱敏。
        Assert.Contains("逻辑处理器：8（反作弊末核绑定：支持）", text);
        Assert.Contains("来源：games.json（游戏 2 项，反作弊 1 项）", text);
    }

    [Fact]
    public void Build_SectionFailures_AreMarkedPerSectionAndReportStaysComplete()
    {
        var report = DiagnosticsReportFixtures.Report(
            antiCheatWmi: WmiSubscriptionState.Failed(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName, "注入的 WMI 查询失败"),
            gameAffinityWmi: new WmiSubscriptionState
            {
                FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
                ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
                FilterExists = true,
                ConsumerExists = true,
                BindingExists = false,
            },
            powerPlan: PowerPlanStatus.Failed("注入的电源查询失败"),
            ifeoBackups: DiagnosticsSection<IReadOnlyList<string>>.Fail("注入的备份枚举失败"),
            worker: DiagnosticsSection<WorkerDiagnostics>.Fail("注入的 Worker 检查失败"),
            acl: DataDirectoryAclStatus.Failed("注入的 ACL 查询失败"),
            settings: DiagnosticsSection<SettingsDiagnostics>.Fail("注入的配置读取失败"));

        var text = DiagnosticsReportText.Build(report, mask: false);

        // 失败分节各自标注原因。
        Assert.Contains("反作弊订阅：注入的 WMI 查询失败", text);
        Assert.Contains("相关性订阅：三要素缺失：filter=True，consumer=True，binding=False", text);
        Assert.Contains("查询失败：注入的电源查询失败", text);
        Assert.Contains("查询失败：注入的备份枚举失败", text);
        Assert.Contains("查询失败：注入的 Worker 检查失败", text);
        Assert.Contains("查询失败：注入的 ACL 查询失败", text);
        Assert.Contains("查询失败：注入的配置读取失败", text);
        // 报告仍完整产出：未失败的分节照常呈现（健康默认）。
        Assert.Contains("逻辑处理器：8（反作弊末核绑定：支持）", text);
        Assert.Contains("[数据目录 ACL]", text);
        Assert.Contains("[配置]", text);
    }

    [Fact]
    public void Build_Exceeds64LogicalProcessors_IsReportedStructurally()
    {
        var over = DiagnosticsReportText.Build(DiagnosticsReportFixtures.HealthyReport(logicalProcessors: 128), mask: false);
        Assert.Contains("逻辑处理器：128（反作弊末核绑定：不支持，超过 64 逻辑处理器）", over);

        var atLimit = DiagnosticsReportText.Build(DiagnosticsReportFixtures.HealthyReport(logicalProcessors: 64), mask: false);
        Assert.Contains("逻辑处理器：64（反作弊末核绑定：支持）", atLimit);
    }

    [Fact]
    public void Build_UnhardenedOrMissingAcl_ShowsTheFlags()
    {
        var unhardened = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(
            acl: new DataDirectoryAclStatus
            {
                DirectoryExists = true,
                InheritanceDisabled = false,
                SystemFullControl = false,
                AdministratorsFullControl = true,
                UsersReadOnly = false,
            }), mask: false);
        Assert.Contains("未加固：继承未关闭，SYSTEM 完全控制=否，Administrators 完全控制=是，Users 只读=否", unhardened);

        var missing = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(
            acl: new DataDirectoryAclStatus { DirectoryExists = false }), mask: false);
        Assert.Contains("目录不存在", missing);
    }

    /// <summary>
    /// ACL-01：只报"四个布尔"会漏掉真正的问题形态 —— 后来添加的 Everyone 写 ACE 与
    /// games.json 的独立 ACL。报告必须把这两项单独列出来，否则用户看到"已加固"却仍有写权限。
    /// </summary>
    [Fact]
    public void Build_AclDrift_ShowsForeignGrantsAndGamesJsonAcl()
    {
        var text = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(
            acl: new DataDirectoryAclStatus
            {
                DirectoryExists = true,
                InheritanceDisabled = true,
                SystemFullControl = true,
                AdministratorsFullControl = true,
                UsersReadOnly = true,
                UnexpectedGrants = ["S-1-1-0:FullControl"],
                GamesJson = new DataFileAclStatus
                {
                    Exists = true,
                    InheritsFromDirectory = true,
                    UnexpectedGrants = ["S-1-1-0:Write"],
                },
            }), mask: false);

        Assert.Contains("基线之外的授权：S-1-1-0:FullControl", text);
        Assert.Contains("games.json：漂移：显式授权 S-1-1-0:Write", text);
        Assert.DoesNotContain("已加固：SYSTEM / Administrators 完全控制，Users 只读，继承已关闭", text);

        var hardened = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(
            acl: new DataDirectoryAclStatus
            {
                DirectoryExists = true,
                InheritanceDisabled = true,
                SystemFullControl = true,
                AdministratorsFullControl = true,
                UsersReadOnly = true,
                GamesJson = new DataFileAclStatus { Exists = true, InheritsFromDirectory = true },
            }), mask: false);

        Assert.Contains("已加固：SYSTEM / Administrators 完全控制，Users 只读，继承已关闭", hardened);
        Assert.Contains("games.json：继承数据目录（已加固）", hardened);
    }

    [Fact]
    public void Build_SettingsFallbackAndWarnings_ListedVerbatim()
    {
        var report = DiagnosticsReportFixtures.Report(settings: DiagnosticsSection<SettingsDiagnostics>.Ok(new SettingsDiagnostics(
            SettingsSource.Defaults,
            "games.json 不存在（已回退内置默认列表）",
            ["第 3 项无效，已跳过"],
            12,
            3)));

        var text = DiagnosticsReportText.Build(report, mask: false);

        Assert.Contains("来源：内置默认（游戏 12 项，反作弊 3 项）", text);
        Assert.Contains("回退原因：games.json 不存在（已回退内置默认列表）", text);
        Assert.Contains("警告：第 3 项无效，已跳过", text);
    }

    /// <summary>
    /// CFG-01：配置存在但读不到 / 损坏时报告必须写明自动优化已暂停，
    /// 否则"来源：内置默认"会被读成"用户没有配置"。
    /// </summary>
    [Fact]
    public void Build_UnreadableSettings_StatesThatAutomationIsPaused()
    {
        var report = DiagnosticsReportFixtures.Report(settings: DiagnosticsSection<SettingsDiagnostics>.Ok(
            new SettingsDiagnostics(
                SettingsSource.Defaults,
                "games.json 解析失败：注入的损坏内容",
                [],
                12,
                3)
            {
                Outcome = SettingsLoadOutcome.Corrupt,
            }));

        var text = DiagnosticsReportText.Build(report, mask: false);

        Assert.Contains("读取结果：配置文件损坏，自动优化已暂停（未执行任何系统写入）", text);
        Assert.Contains("回退原因：games.json 解析失败：注入的损坏内容", text);
    }

    [Fact]
    public void Build_WorkerStates_CoverExistsMissingAndUnresolved()
    {
        var exists = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(
            worker: DiagnosticsSection<WorkerDiagnostics>.Ok(new WorkerDiagnostics(@"C:\Worker\GameOptimizer.Worker.exe", Exists: true))), mask: false);
        Assert.Contains("存在：C:\\Worker\\GameOptimizer.Worker.exe", exists);

        var missing = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(
            worker: DiagnosticsSection<WorkerDiagnostics>.Ok(new WorkerDiagnostics(@"C:\Worker\GameOptimizer.Worker.exe", Exists: false))), mask: false);
        Assert.Contains("缺失：C:\\Worker\\GameOptimizer.Worker.exe", missing);

        var unresolved = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(
            worker: DiagnosticsSection<WorkerDiagnostics>.Ok(new WorkerDiagnostics(null, Exists: false))), mask: false);
        Assert.Contains("缺失：（无法确定路径）", unresolved);
    }

    [Fact]
    public void Build_EmptyIfeoBackups_ReportsNoRecords()
    {
        var text = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(
            ifeoBackups: DiagnosticsSection<IReadOnlyList<string>>.Ok([])), mask: false);

        Assert.Contains("无备份记录", text);
    }
}
