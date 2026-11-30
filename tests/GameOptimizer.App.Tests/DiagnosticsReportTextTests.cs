using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Health;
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
        Assert.Contains("[供电状态]", text);
        Assert.Contains("交流电供电；电池 80%。游戏电源计划按交流列生效", text);
        Assert.Contains("电池（DC）列：10 项降级为 Windows 平衡（Balanced）的电池默认值：USB 选择性暂停、", text);
        Assert.Contains("交流 / 电池相同：最大处理器状态、异类线程调度策略", text);
        Assert.Contains("[核心拓扑]", text);
        Assert.Contains("非混合架构，能效等级 0，物理核心 8，逻辑处理器 16", text);
        Assert.Contains("反作弊订阅：filter / consumer / binding 三要素齐全", text);
        Assert.Contains("相关性订阅：filter / consumer / binding 三要素齐全", text);
        Assert.Contains("已创建并激活", text);
        Assert.Contains("备份进程：2 个（game1.exe、game2.exe）", text);
        Assert.Contains("配置中没有游戏条目", text);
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

    /// <summary>PWR-04：电池供电说明当前生效列与降级项；供电 / 拓扑查询失败只标注各自分节。</summary>
    [Fact]
    public void Build_PowerSupplyAndTopology_ReportStateAndFailures()
    {
        var battery = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(
            powerSupply: DiagnosticsSection<PowerSupplyStatus>.Ok(new PowerSupplyStatus
            {
                State = PowerSupplyState.Battery,
                HasBattery = true,
                BatteryPercent = 33,
            })), mask: false);
        Assert.Contains("电池供电；电池 33%。游戏电源计划按电池列生效", battery);
        Assert.Contains("10 项处理器 / USB 设置降级为 Windows 平衡（Balanced）的电池默认值", battery);

        var unknown = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(
            powerSupply: DiagnosticsSection<PowerSupplyStatus>.Ok(new PowerSupplyStatus { State = PowerSupplyState.Unknown })), mask: false);
        Assert.Contains("供电方式未知", unknown);
        Assert.Contains("无法确认当前生效的电源列", unknown);
        Assert.DoesNotContain("交流电供电", unknown);

        var failed = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(
            powerSupply: DiagnosticsSection<PowerSupplyStatus>.Fail("注入的供电查询失败"),
            processorTopology: DiagnosticsSection<ProcessorTopology>.Fail("注入的拓扑查询失败")), mask: false);
        Assert.Contains("查询失败：注入的供电查询失败", failed);
        Assert.Contains("查询失败：注入的拓扑查询失败", failed);
        Assert.Contains("[核心拓扑]", failed);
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
    /// DIAG-01：回退原因 / 解析警告不是本工具生成的文案，可能携带异常消息里的绝对路径
    /// 与运行用户名 —— 开启脱敏后报告中不得出现；关闭脱敏仍逐字保留可诊断信息。
    /// </summary>
    [Fact]
    public void Build_MaskRemovesPathsAndUserNamesFromFallbackReasonAndWarnings()
    {
        var report = DiagnosticsReportFixtures.Report(settings: DiagnosticsSection<SettingsDiagnostics>.Ok(new SettingsDiagnostics(
            SettingsSource.Defaults,
            $"games.json 读取失败（拒绝访问）：{DiagnosticsReportFixtures.TesterDataDirectory}\\games.json（未按配置执行任何系统写入）",
            [$"第 3 项进程名无效：C:\\Users\\{DiagnosticsReportFixtures.TesterName}\\evil.exe（已跳过）",
             $"当前用户 {DiagnosticsReportFixtures.TesterName} 无读取权限"],
            12,
            3)));

        var masked = DiagnosticsReportText.Build(report, mask: true);

        Assert.DoesNotContain(DiagnosticsReportFixtures.TesterDataDirectory, masked);
        Assert.DoesNotContain(@"C:\Users\", masked);
        Assert.DoesNotContain(DiagnosticsReportFixtures.TesterName, masked);
        // 已知数据目录路径保留"哪个文件出错"的尾部，其余路径与用户名整体替换。
        Assert.Contains("回退原因：games.json 读取失败（拒绝访问）：（已隐藏）\\games.json（未按配置执行任何系统写入）", masked);
        Assert.Contains("警告：第 3 项进程名无效：（已隐藏）（已跳过）", masked);
        Assert.Contains("警告：当前用户 （已隐藏） 无读取权限", masked);

        var plain = DiagnosticsReportText.Build(report, mask: false);
        Assert.Contains($"games.json 读取失败（拒绝访问）：{DiagnosticsReportFixtures.TesterDataDirectory}\\games.json", plain);
        Assert.Contains(@"C:\Users\tester\evil.exe", plain);
        Assert.Contains("当前用户 tester 无读取权限", plain);
    }

    /// <summary>DIAG-01：分节查询失败的原因是原始异常消息，同样可能携带路径 —— 每条错误通道都要过脱敏。</summary>
    [Fact]
    public void Build_MaskRemovesPathsFromSectionErrors()
    {
        const string leak = @"C:\Users\other\leak.exe";
        var report = DiagnosticsReportFixtures.Report(
            system: DiagnosticsSection<SystemCapabilities>.Fail($"枚举逻辑处理器失败：{leak}"),
            antiCheatWmi: WmiSubscriptionState.Failed(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName, $"WMI 查询失败：{leak}"),
            powerPlan: PowerPlanStatus.Failed($"电源计划查询失败：{leak}"),
            ifeoBackups: DiagnosticsSection<IReadOnlyList<string>>.Fail($"IFEO 备份枚举失败：{leak}"),
            worker: DiagnosticsSection<WorkerDiagnostics>.Fail($"Worker 检查失败：{leak}"),
            acl: DataDirectoryAclStatus.Failed($"ACL 查询失败：{leak}"),
            settings: DiagnosticsSection<SettingsDiagnostics>.Fail($"配置读取失败：{leak}"));

        var masked = DiagnosticsReportText.Build(report, mask: true);

        Assert.DoesNotContain(@"C:\Users\other", masked);
        // 分节失败标注保留，只有路径被替换。
        Assert.Contains("查询失败：（已隐藏）", masked);
        Assert.Contains("反作弊订阅：WMI 查询失败：（已隐藏）", masked);

        var plain = DiagnosticsReportText.Build(report, mask: false);
        Assert.Contains(leak, plain);
        Assert.Contains("反作弊订阅：WMI 查询失败：C:\\Users\\other\\leak.exe", plain);
    }

    /// <summary>DIAG-01：games.json 文件 ACL 查询失败的原因同样经过脱敏（文件级独立通道）。</summary>
    [Fact]
    public void Build_MaskRemovesPathFromFileAclError()
    {
        var text = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(
            acl: new DataDirectoryAclStatus
            {
                DirectoryExists = true,
                InheritanceDisabled = true,
                SystemFullControl = true,
                AdministratorsFullControl = true,
                UsersReadOnly = true,
                GamesJson = DataFileAclStatus.Failed(@"拒绝访问：C:\Users\other\games.json"),
            }), mask: true);

        Assert.Contains("games.json：查询失败：拒绝访问：（已隐藏）", text);
        Assert.DoesNotContain(@"C:\Users\other", text);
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

    // ---- FEAT-07 冲突检测：报告呈现 ----

    [Fact]
    public void Build_ForeignWmiContent_ShowsTheConflictInsteadOfStructure()
    {
        // 现网回调指向旧安装路径、WQL 也不是当前配置生成的 → 归类 Foreign。
        var foreign = new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
            ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
            FilterExists = true,
            ConsumerExists = true,
            BindingExists = true,
            FilterQuery = "别人的 WQL",
            ConsumerCommandLine = @"D:\Old\Worker\GameOptimizer.Worker.exe"" optimize-anticheat",
        }.WithContentClassification("期望 WQL", "期望回调");

        var text = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(antiCheatWmi: foreign), mask: false);

        Assert.Contains("反作弊订阅：三要素齐全，但内容不是当前配置写入的（可能为同名订阅、旧版本残留或回调指向其他程序）", text);
    }

    /// <summary>
    /// FEAT-07：IFEO 归属分节区分已写入 / 未写入聚合计数与冲突明细（外部值 / 漂移 / 逐条查询失败）；
    /// 配置不可用时明示未归类（CFG-01）。冲突行的异常消息属于自由文本，脱敏后不得携带路径。
    /// </summary>
    [Fact]
    public void Build_IfeoOwnership_ListsConflictsAndMasksTheirErrors()
    {
        var ownership = DiagnosticsSection<IfeoOwnershipDiagnostics>.Ok(new IfeoOwnershipDiagnostics
        {
            ConfigUsable = true,
            Priorities =
            [
                new GamePriorityStatus { Process = "game1.exe", CpuPresent = true, IoPresent = true, CpuValue = 3, IoValue = 3, OwnedBackup = true, Ownership = IfeoPriorityOwnership.Owned },
                new GamePriorityStatus { Process = "game2.exe", Ownership = IfeoPriorityOwnership.Missing },
                new GamePriorityStatus { Process = "sguard.exe", Ownership = IfeoPriorityOwnership.Foreign },
                new GamePriorityStatus { Process = "game3.exe", Ownership = IfeoPriorityOwnership.Drift },
                new GamePriorityStatus { Process = "game4.exe", QuerySucceeded = false, Error = $"注册表访问被拒绝：C:\\Users\\other\\leak" },
            ],
        });

        var text = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(ifeoOwnership: ownership), mask: false);
        Assert.Contains("已按当前配置归类 5 项：已写入 1 项，未写入 1 项；冲突 3 项：", text);
        Assert.Contains("sguard.exe：外部写入（非本工具），本工具不会接管或删除", text);
        Assert.Contains("game3.exe：已写入 IFEO（与当前配置不一致）", text);
        Assert.Contains("game4.exe：查询失败：注册表访问被拒绝：C:\\Users\\other\\leak", text);

        var masked = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(ifeoOwnership: ownership), mask: true);
        Assert.DoesNotContain(@"C:\Users\other", masked);
        Assert.Contains("game4.exe：查询失败：注册表访问被拒绝：（已隐藏）", masked);
    }

    [Fact]
    public void Build_IfeoOwnershipWithoutConflicts_ReportsCountsOnly()
    {
        var ownership = DiagnosticsSection<IfeoOwnershipDiagnostics>.Ok(new IfeoOwnershipDiagnostics
        {
            ConfigUsable = true,
            Priorities =
            [
                new GamePriorityStatus { Process = "game1.exe", CpuPresent = true, IoPresent = true, CpuValue = 3, IoValue = 3, OwnedBackup = true, Ownership = IfeoPriorityOwnership.Owned },
                new GamePriorityStatus { Process = "game2.exe", Ownership = IfeoPriorityOwnership.Missing },
            ],
        });

        var text = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(ifeoOwnership: ownership), mask: false);

        Assert.Contains("已按当前配置归类 2 项：已写入 1 项，未写入 1 项，无冲突", text);
    }

    /// <summary>FEAT-32：最近一次自愈行独立于归类结果呈现（配置不可用时也追加；无自愈行时不出现）。</summary>
    [Fact]
    public void Build_IfeoOwnership_AppendsLastRepairNoteIndependently()
    {
        var ownership = DiagnosticsSection<IfeoOwnershipDiagnostics>.Ok(new IfeoOwnershipDiagnostics
        {
            ConfigUsable = true,
            Priorities =
            [
                new GamePriorityStatus { Process = "game1.exe", CpuPresent = true, IoPresent = true, CpuValue = 3, IoValue = 3, OwnedBackup = true, Ownership = IfeoPriorityOwnership.Owned },
            ],
            LastRepairNote = "最近一次 IFEO 自愈：2026-11-28 10:00:00（重写 2 项, 失败 0 项）",
        });

        var text = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(ifeoOwnership: ownership), mask: false);
        Assert.Contains("最近一次 IFEO 自愈：2026-11-28 10:00:00（重写 2 项, 失败 0 项）", text);

        var unusable = DiagnosticsSection<IfeoOwnershipDiagnostics>.Ok(new IfeoOwnershipDiagnostics
        {
            ConfigUsable = false,
            LastRepairNote = "最近一次 IFEO 自愈：2026-11-28 10:00:00（重写 2 项, 失败 0 项）",
        });
        var unusableText = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(ifeoOwnership: unusable), mask: false);
        Assert.Contains("配置不可读，未按当前配置逐项归类（自动优化已暂停）", unusableText);
        Assert.Contains("最近一次 IFEO 自愈", unusableText);

        var withoutNote = DiagnosticsSection<IfeoOwnershipDiagnostics>.Ok(new IfeoOwnershipDiagnostics
        {
            ConfigUsable = true,
            Priorities =
            [
                new GamePriorityStatus { Process = "game1.exe", CpuPresent = true, IoPresent = true, CpuValue = 3, IoValue = 3, OwnedBackup = true, Ownership = IfeoPriorityOwnership.Owned },
            ],
        });
        var plainText = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(ifeoOwnership: withoutNote), mask: false);
        Assert.DoesNotContain("最近一次 IFEO 自愈", plainText);
    }

    [Fact]
    public void Build_UnusableConfigOwnership_StatesTheSkipExplicitly()
    {
        var text = DiagnosticsReportText.Build(DiagnosticsReportFixtures.Report(
            ifeoOwnership: DiagnosticsSection<IfeoOwnershipDiagnostics>.Ok(new IfeoOwnershipDiagnostics { ConfigUsable = false })), mask: false);

        Assert.Contains("配置不可读，未按当前配置逐项归类（自动优化已暂停）", text);
    }

    /// <summary>FEAT-29：系统体检分节逐项紧凑行（与工具页卡片共用名称 / 状态文案）。</summary>
    [Fact]
    public void Build_SystemHealthSection_RendersCompactItemLines()
    {
        var report = DiagnosticsReportFixtures.Report(systemHealth: DiagnosticsSection<SystemHealthReport>.Ok(new SystemHealthReport(
        [
            new(SystemHealthCheckIds.GameMode, SystemHealthCheckState.Ok, "已显式启用"),
            new(SystemHealthCheckIds.DefenderRealTimeProtection, SystemHealthCheckState.Attention, "已关闭"),
            new(SystemHealthCheckIds.HybridTopology, SystemHealthCheckState.Unknown, "探针不可用"),
        ])));

        var text = DiagnosticsReportText.Build(report, mask: false);

        Assert.Contains("[系统体检]", text);
        Assert.Contains("游戏模式：正常（已显式启用）", text);
        Assert.Contains("Defender 实时防护：建议关注（已关闭）", text);
        Assert.Contains("处理器拓扑：无法确认（探针不可用）", text);
    }

    [Fact]
    public void Build_SystemHealthSectionFailure_IsMarkedAndReportStaysComplete()
    {
        var report = DiagnosticsReportFixtures.Report(
            systemHealth: DiagnosticsSection<SystemHealthReport>.Fail("注入的体检查询失败"));

        var text = DiagnosticsReportText.Build(report, mask: false);

        Assert.Contains("[系统体检]", text);
        Assert.Contains("查询失败：注入的体检查询失败", text);
        Assert.Contains("[配置]", text);
    }

    [Fact]
    public void Build_SystemHealthDetail_IsMaskedLikeOtherFreeText()
    {
        var report = DiagnosticsReportFixtures.Report(systemHealth: DiagnosticsSection<SystemHealthReport>.Ok(new SystemHealthReport(
        [
            new(SystemHealthCheckIds.GameMode, SystemHealthCheckState.Unknown,
                @"读取 C:\ProgramData\GameOptimizer 相关注册表项失败"),
        ])));

        var masked = DiagnosticsReportText.Build(report, mask: true);
        Assert.DoesNotContain(@"C:\ProgramData\GameOptimizer", masked);
        Assert.Contains("游戏模式：无法确认（读取 （已隐藏） 相关注册表项失败）", masked);

        var unmasked = DiagnosticsReportText.Build(report, mask: false);
        Assert.Contains(@"C:\ProgramData\GameOptimizer", unmasked);
    }
}
