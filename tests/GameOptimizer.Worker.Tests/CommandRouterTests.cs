using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Logging;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
using GameOptimizer.Windows.IO;
using GameOptimizer.Worker.Tests.TestInfrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace GameOptimizer.Worker.Tests;

/// <summary>
/// WORKER-01：Worker 命令路由与退出码矩阵（确定性，不触碰 WMI / 注册表 / powercfg / 真实进程）。
/// 锁定：① 0 / 1 / 2 / 3 的取值与参数约定（固定命令只接受命令本身；快照三命令按各自定义接受
/// 路径与开关，JSON CLI 使用独立参数形态）；② 固定命令与 JSON CLI 的关键分支折算；③ 四个 WMI 回调命令的对称语义（两个优化回调对
/// "结构性拒绝"同折算，两个电源计划回调按跳过 = 完成 / 失败 → 1）；
/// ④ 快照三命令（FEAT-06）的参数解析与退出码（verify-state 发现差异 → 1）。失败留痕的日志契约
/// 经 <see cref="CollectingLogger"/> 同批钉住。
/// </summary>
public sealed class CommandRouterTests
{
    // MAINT-19：数据目录按进程唯一（原固定名跨并行测试类共享；目录本身不被写入）。
    private static readonly string DataDirectory =
        Path.Combine(Path.GetTempPath(), "GameOptimizerWorkerTests", Guid.NewGuid().ToString("N"));

    // 命令名字节级冻结：WMI 消费者与 NSIS 安装器按这些字面量调用 Worker。
    private const string VersionCommand = "--version";
    private const string SelfCheckCommand = "selfcheck";
    private const string AntiCheatCommand = "optimize-anticheat";
    private const string GameAffinityCommand = "optimize-game-affinity";
    private const string RestorePowerPlanCommand = "restore-power-plan";
    private const string ActivatePowerPlanCommand = "activate-power-plan";
    private const string MigrateCommand = "migrate-wmi";
    private const string UninstallCommand = "uninstall";
    private const string ExportStateCommand = "export-state";
    private const string RestoreStateCommand = "restore-state";
    private const string VerifyStateCommand = "verify-state";

    private static int Run(FakeWorkerUseCases useCases, params string[] args) =>
        Run(new CollectingLogger(), useCases, args);

    private static int Run(CollectingLogger logger, FakeWorkerUseCases useCases, params string[] args) =>
        Run(logger, useCases, new FakeOptimizationEventLog(), args);

    /// <summary>带事件记录替身的入口：需要断言"回调结局 → 事件字段"的用例用它。</summary>
    private static int Run(
        CollectingLogger logger,
        FakeWorkerUseCases useCases,
        FakeOptimizationEventLog events,
        params string[] args) =>
        new CommandRouter(
            logger,
            new ProgramDataLocations(DataDirectory),
            useCases,
            events).Run(args);

    [Fact]
    public void ExitCodes_MatchTheDocumentedContract()
    {
        Assert.Equal(0, WorkerExitCodes.Success);
        Assert.Equal(1, WorkerExitCodes.Failure);
        Assert.Equal(2, WorkerExitCodes.Usage);
        Assert.Equal(3, WorkerExitCodes.ExternalDependencyUnavailable);
    }

    [Fact]
    public void CallbackCommandNames_MatchKnownIdentifiers()
    {
        Assert.Equal(KnownIdentifiers.WorkerCommandOptimizeAntiCheat, AntiCheatCommand);
        Assert.Equal(KnownIdentifiers.WorkerCommandOptimizeGameAffinity, GameAffinityCommand);
        Assert.Equal(KnownIdentifiers.WorkerCommandRestorePowerPlan, RestorePowerPlanCommand);
        Assert.Equal(KnownIdentifiers.WorkerCommandActivatePowerPlan, ActivatePowerPlanCommand);
        // FEAT-33：演练经独立进程以只读体检命令启动 Worker —— 两处字面值必须保持一致。
        Assert.Equal(KnownIdentifiers.WorkerCommandSelfCheck, SelfCheckCommand);
    }

    [Theory]
    [InlineData(VersionCommand)]
    [InlineData(SelfCheckCommand)]
    [InlineData(AntiCheatCommand)]
    [InlineData(GameAffinityCommand)]
    [InlineData(RestorePowerPlanCommand)]
    [InlineData(ActivatePowerPlanCommand)]
    [InlineData(MigrateCommand)]
    [InlineData(UninstallCommand)]
    public void Run_AllowedCommands_AreRouted(string command)
    {
        var exit = Run(new FakeWorkerUseCases(), command);

        Assert.Equal(WorkerExitCodes.Success, exit);
    }

    [Fact]
    public void Run_NoArguments_IsUsageError()
    {
        var useCases = new FakeWorkerUseCases();

        Assert.Equal(WorkerExitCodes.Usage, Run(useCases));
        Assert.Empty(useCases.Calls);
    }

    [Fact]
    public void Run_BrokerWithoutPrivatePipeArguments_IsUsageError()
    {
        var useCases = new FakeWorkerUseCases();

        var exit = Run(useCases, "broker");

        Assert.Equal(WorkerExitCodes.Usage, exit);
        Assert.Empty(useCases.Calls);
    }

    [Fact]
    public void Run_MoreThanOneArgument_IsUsageError()
    {
        var useCases = new FakeWorkerUseCases();

        Assert.Equal(WorkerExitCodes.Usage, Run(useCases, UninstallCommand, "--version"));
        Assert.Empty(useCases.Calls);
    }

    [Fact]
    public void Run_UnknownCommand_IsUsageError()
    {
        var useCases = new FakeWorkerUseCases();

        Assert.Equal(WorkerExitCodes.Usage, Run(useCases, "bogus-command"));
        Assert.Empty(useCases.Calls);
    }

    [Fact]
    public void Run_JsonOnlyCommandWithoutJsonFlag_ReportsTheJsonInvocationShape()
    {
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Usage, Run(logger, new FakeWorkerUseCases(), WorkerCommands.Status));
        Assert.True(logger.Has(LogLevel.Error, "JSON CLI：status --json"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Error, "普通命令："), string.Join(" | ", logger.Entries));
    }

    /// <summary>
    /// ERR-05：命令处理函数抛出的契约外异常折算为失败退出码 1 并以 Critical 留痕；
    /// 日志明确区分"未处理异常"与处理函数内部已折算的用例失败。
    /// </summary>
    [Fact]
    public void Run_HandlerThrows_FoldsToFailureAndLogsTheUnhandledException()
    {
        var logger = new CollectingLogger();
        var useCases = new FakeWorkerUseCases
        {
            SelfCheckFailure = new InvalidOperationException("注入的契约外异常"),
        };

        var exit = Run(logger, useCases, SelfCheckCommand);

        Assert.Equal(WorkerExitCodes.Failure, exit);
        Assert.True(logger.Has(LogLevel.Critical, "未处理异常"));
        Assert.True(logger.Has(LogLevel.Critical, "非用例失败"));
        Assert.True(logger.Has(LogLevel.Critical, "注入的契约外异常"));
    }

    /// <summary>ERR-05 顶层兜底：未处理异常折算为 1 并调用留痕动作；正常退出码不被改写。</summary>
    [Fact]
    public void TopLevelGuard_FoldsUnhandledExceptionToFailureAndInvokesTheLogAction()
    {
        Exception? logged = null;

        var exit = Program.GuardedRun(
            () => throw new InvalidOperationException("顶层异常"),
            exception => logged = exception);

        Assert.Equal(WorkerExitCodes.Failure, exit);
        var captured = Assert.IsType<InvalidOperationException>(logged);
        Assert.Equal("顶层异常", captured.Message);
    }

    [Fact]
    public void TopLevelGuard_PreservesTheNormalExitCode()
    {
        var logged = false;

        var exit = Program.GuardedRun(() => WorkerExitCodes.Usage, _ => logged = true);

        Assert.Equal(WorkerExitCodes.Usage, exit);
        Assert.False(logged);
    }

    [Fact]
    public void Run_Version_DoesNotTouchSystemState()
    {
        var useCases = new FakeWorkerUseCases();

        Assert.Equal(WorkerExitCodes.Success, Run(useCases, VersionCommand));
        Assert.Empty(useCases.Calls);
    }

    [Fact]
    public void Run_Version_WritesAssemblyVersionToStdout()
    {
        // REL-01：--version 的机器可读出口 —— 发布链一致性断言
        // （scripts/verify-release-version.ps1）以标准输出比对发布版本，
        // 该输出读取的正是关于页 / 更新检查 / 诊断报告呈现的程序集版本。
        var useCases = new FakeWorkerUseCases();
        var original = Console.Out;
        using var stdout = new StringWriter();
        try
        {
            Console.SetOut(stdout);

            var exit = Run(useCases, VersionCommand);

            Assert.Equal(WorkerExitCodes.Success, exit);
            // MAINT-16：--version 输出必须等于 ProductVersion 单源对 Worker 程序集的解析
            // （格式规则与 App / 更新检查 / 关于页共用一份实现）。
            Assert.Equal(
                GameOptimizer.Core.ProductVersion.ResolveFor(typeof(CommandRouter).Assembly),
                stdout.ToString().TrimEnd('\r', '\n'));
            Assert.Empty(useCases.Calls);
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    [Theory]
    [InlineData("optimize-anticheat", "--json")]
    [InlineData("optimize-game-affinity", "--json")]
    [InlineData("selfcheck", "--json")]
    [InlineData("migrate-wmi", "--json")]
    public void Run_FixedCommandWithJsonFlag_IsNotHijackedByJsonRouter(string command, string flag)
    {
        var logger = new CollectingLogger();
        var useCases = new FakeWorkerUseCases();
        var original = Console.Out;
        using var stdout = new StringWriter();
        try
        {
            Console.SetOut(stdout);

            var exit = Run(logger, useCases, command, flag);

            Assert.Equal(WorkerExitCodes.Usage, exit);
            Assert.Equal(string.Empty, stdout.ToString());
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    [Fact]
    public void Run_UnknownCommandWithJsonFlag_ReturnsPlainUsageErrorWithoutJsonEnvelope()
    {
        var logger = new CollectingLogger();
        var useCases = new FakeWorkerUseCases();
        var original = Console.Out;
        using var stdout = new StringWriter();
        try
        {
            Console.SetOut(stdout);

            var exit = Run(logger, useCases, "not-a-command", "--json");

            Assert.Equal(WorkerExitCodes.Usage, exit);
            Assert.Equal(string.Empty, stdout.ToString());
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    [Fact]
    public void Run_KnownJsonCommandWithMalformedJsonArguments_StillEmitsJsonUsageEnvelope()
    {
        var useCases = new FakeWorkerUseCases();
        var original = Console.Out;
        using var stdout = new StringWriter();
        try
        {
            Console.SetOut(stdout);

            var exit = Run(useCases, WorkerCommands.Status, WorkerCommands.JsonFlag, "extra");

            Assert.Equal(WorkerExitCodes.Usage, exit);
            using var document = System.Text.Json.JsonDocument.Parse(stdout.ToString());
            Assert.Equal("invalid-arguments", document.RootElement.GetProperty("outcomeCode").GetString());
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    [Fact]
    public void Run_StatusJson_EmitsSingleStableJsonEnvelope()
    {
        var useCases = new FakeWorkerUseCases();
        var original = Console.Out;
        using var stdout = new StringWriter();
        try
        {
            Console.SetOut(stdout);

            var exit = Run(useCases, WorkerCommands.Status, WorkerCommands.JsonFlag);

            Assert.Equal(WorkerExitCodes.Success, exit);
            using var document = System.Text.Json.JsonDocument.Parse(stdout.ToString());
            Assert.Equal(1, document.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("status", document.RootElement.GetProperty("command").GetString());
            Assert.Equal("ok", document.RootElement.GetProperty("outcomeCode").GetString());
            Assert.Equal("Succeeded", document.RootElement.GetProperty("outcomeStatus").GetString());
            Assert.Single(stdout.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
            Assert.Contains(nameof(FakeWorkerUseCases.GetStatus), useCases.Calls);
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    [Fact]
    public void Run_StatusJson_ReportsDegradedWhenSomeFactsAreUnavailable()
    {
        var status = FakeWorkerUseCases.HealthyStatus(
            powerPlan: new PowerPlanStatus { QuerySucceeded = false, Error = "query failed" });
        var useCases = new FakeWorkerUseCases { StatusResult = status };
        var original = Console.Out;
        using var stdout = new StringWriter();
        try
        {
            Console.SetOut(stdout);

            var exit = Run(useCases, WorkerCommands.Status, WorkerCommands.JsonFlag);

            Assert.Equal(WorkerExitCodes.Failure, exit);
            using var document = System.Text.Json.JsonDocument.Parse(stdout.ToString());
            Assert.Equal("partial", document.RootElement.GetProperty("outcomeCode").GetString());
            Assert.Equal("Degraded", document.RootElement.GetProperty("outcomeStatus").GetString());
            Assert.Single(stdout.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    [Fact]
    public void Run_ReconcileJsonRequiresDryRunAndDoesNotWrite()
    {
        var useCases = new FakeWorkerUseCases();
        var original = Console.Out;
        using var stdout = new StringWriter();
        try
        {
            Console.SetOut(stdout);

            var exit = Run(useCases, WorkerCommands.Reconcile, WorkerCommands.FlagDryRun, WorkerCommands.JsonFlag);

            Assert.Equal(WorkerExitCodes.Success, exit);
            using var document = System.Text.Json.JsonDocument.Parse(stdout.ToString());
            Assert.False(document.RootElement.GetProperty("details").GetProperty("writePerformed").GetBoolean());
            Assert.DoesNotContain("Optimize", useCases.Calls);
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    [Fact]
    public void Run_ReconcileJson_GameExitQueryFailureIsUnavailable()
    {
        var useCases = new FakeWorkerUseCases
        {
            StatusResult = FakeWorkerUseCases.HealthyStatus(
                gameExitWmi: WmiSubscriptionState.Failed(
                    KnownIdentifiers.GameExitWmiFilterName,
                    KnownIdentifiers.GameExitWmiConsumerName,
                    "注入的查询失败")),
        };
        var original = Console.Out;
        using var stdout = new StringWriter();
        try
        {
            Console.SetOut(stdout);

            var exit = Run(useCases, WorkerCommands.Reconcile, WorkerCommands.FlagDryRun, WorkerCommands.JsonFlag);

            Assert.Equal(WorkerExitCodes.ExternalDependencyUnavailable, exit);
            using var document = System.Text.Json.JsonDocument.Parse(stdout.ToString());
            Assert.Equal("unavailable", document.RootElement.GetProperty("outcomeCode").GetString());
            Assert.Contains(
                "game-exit subscription query failed",
                document.RootElement.GetProperty("warnings").EnumerateArray().Select(item => item.GetString()));
            var gameExit = document.RootElement.GetProperty("details").GetProperty("subscriptions")
                .EnumerateArray().Single(item => item.GetProperty("name").GetString() == "game-exit");
            Assert.Equal("Unknown", gameExit.GetProperty("current").GetString());
            Assert.Equal("unknown", gameExit.GetProperty("action").GetString());
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    [Fact]
    public void Run_ReconcileJson_ForeignContentPlansReconciliation()
    {
        var useCases = new FakeWorkerUseCases
        {
            StatusResult = FakeWorkerUseCases.HealthyStatus(
                gameExitWmi: new WmiSubscriptionState
                {
                    FilterName = KnownIdentifiers.GameExitWmiFilterName,
                    ConsumerName = KnownIdentifiers.GameExitWmiConsumerName,
                    FilterExists = true,
                    ConsumerExists = true,
                    BindingExists = true,
                    ContentCompleteness = WmiSubscriptionCompleteness.Foreign,
                }),
        };
        var original = Console.Out;
        using var stdout = new StringWriter();
        try
        {
            Console.SetOut(stdout);

            var exit = Run(useCases, WorkerCommands.Reconcile, WorkerCommands.FlagDryRun, WorkerCommands.JsonFlag);

            Assert.Equal(WorkerExitCodes.Success, exit);
            using var document = System.Text.Json.JsonDocument.Parse(stdout.ToString());
            var gameExit = document.RootElement.GetProperty("details").GetProperty("subscriptions")
                .EnumerateArray().Single(item => item.GetProperty("name").GetString() == "game-exit");
            Assert.Equal("Foreign", gameExit.GetProperty("current").GetString());
            Assert.Equal("would-reconcile", gameExit.GetProperty("action").GetString());
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    [Fact]
    public void Run_SelfCheck_ProducesReportThroughTheUseCaseSeam()
    {
        // FEAT-04：selfcheck 经 IWorkerUseCases.SelfCheck 取报告并逐节留痕；
        // 仍然不触碰回调 / 迁移 / 卸载等任何写面。
        var useCases = new FakeWorkerUseCases();
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, SelfCheckCommand));
        Assert.Equal([nameof(FakeWorkerUseCases.SelfCheck)], useCases.Calls);
        Assert.True(logger.Has(LogLevel.Information, "selfcheck[版本]：1.0.0"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "selfcheck[系统能力]：逻辑处理器 8，反作弊末核绑定 支持"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "selfcheck[反作弊订阅]：filter / consumer / binding 三要素齐全"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "selfcheck[相关性订阅]：filter / consumer / binding 三要素齐全"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "selfcheck[电源计划]：已创建并激活"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "selfcheck[IFEO 备份]：1 个进程（testgame.exe）"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, $"selfcheck[Worker]：存在（{FakeWorkerUseCases.DefaultWorkerPath}）"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "selfcheck[数据目录 ACL]：已加固（SYSTEM / Administrators 完全控制，Users 只读，继承已关闭）"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "selfcheck[配置]：来源 games.json（游戏 1 项，反作弊 1 项）"), string.Join(" | ", logger.Entries));
    }

    /// <summary>
    /// ACL-01：基线外的授权与关键文件漂移必须单独留痕 —— 只报四个布尔看不出
    /// "后来加的 Everyone 写 ACE"或"games.json 被设了独立 ACL"。
    /// </summary>
    [Fact]
    public void Run_SelfCheck_AclDrift_IsLoggedWithGrantsAndFileStatus()
    {
        var useCases = new FakeWorkerUseCases
        {
            SelfCheckResult = FakeWorkerUseCases.HealthySelfCheck(acl: new DataDirectoryAclStatus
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
            }),
        };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, SelfCheckCommand));

        Assert.True(logger.Has(LogLevel.Warning, "selfcheck[数据目录 ACL]：基线之外的授权：S-1-1-0:FullControl"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Warning, "selfcheck[数据目录 ACL]：games.json 文件 ACL 漂移：显式授权：S-1-1-0:Write"), string.Join(" | ", logger.Entries));
        // 目录四项布尔都达标：不再有误导性的"未加固"行，但也不能报"已加固"。
        Assert.DoesNotContain(logger.Entries, entry => entry.Message.Contains("已加固（SYSTEM / Administrators", StringComparison.Ordinal));
    }

    /// <summary>
    /// FEAT-07 冲突检测：回调指向非当前 Worker（内容归类 Foreign）按 Warning 留痕并原样记录
    /// 现网 WQL 与回调命令行，便于定位是同名订阅、旧版本残留还是旧安装路径。
    /// </summary>
    [Fact]
    public void Run_SelfCheck_ForeignWmiContent_IsLoggedWithTheLiveContent()
    {
        var useCases = new FakeWorkerUseCases
        {
            SelfCheckResult = FakeWorkerUseCases.HealthySelfCheck(antiCheatWmi: new WmiSubscriptionState
            {
                FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
                ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
                FilterExists = true,
                ConsumerExists = true,
                BindingExists = true,
                FilterQuery = "SELECT * FROM Win32_ProcessStartTrace WHERE OldTool = true",
                ConsumerCommandLine = @"D:\OldInstall\Worker\GameOptimizer.Worker.exe"" optimize-anticheat",
            }.WithContentClassification("期望 WQL", "期望回调")),
        };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, SelfCheckCommand));

        Assert.True(logger.Has(LogLevel.Warning,
            "selfcheck[反作弊订阅]：三要素齐全，但内容不是当前配置写入的（同名订阅 / 旧版本残留 / 回调指向其他程序）："
            + "WQL=SELECT * FROM Win32_ProcessStartTrace WHERE OldTool = true，"
            + @"回调=D:\OldInstall\Worker\GameOptimizer.Worker.exe"" optimize-anticheat"), string.Join(" | ", logger.Entries));
        // 结构口径的分节与其余订阅不受影响。
        Assert.True(logger.Has(LogLevel.Information, "selfcheck[相关性订阅]：filter / consumer / binding 三要素齐全"), string.Join(" | ", logger.Entries));
    }

    /// <summary>实机观察到的形态：WQL 是多行文本，留痕时拍平换行保证日志单行可检索。</summary>
    [Fact]
    public void Run_SelfCheck_ForeignWmiContent_FlattensMultilineQueries()
    {
        var useCases = new FakeWorkerUseCases
        {
            SelfCheckResult = FakeWorkerUseCases.HealthySelfCheck(gameAffinityWmi: new WmiSubscriptionState
            {
                FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
                ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
                FilterExists = true,
                ConsumerExists = true,
                BindingExists = true,
                FilterQuery = "SELECT * FROM __InstanceCreationEvent WITHIN 5\r\nWHERE TargetInstance ISA 'Win32_Process'",
                ConsumerCommandLine = @"D:\OldInstall\Worker\GameOptimizer.Worker.exe"" optimize-game-affinity",
            }.WithContentClassification("期望 WQL", "期望回调")),
        };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, SelfCheckCommand));

        Assert.True(logger.Has(LogLevel.Warning,
            "selfcheck[相关性订阅]：三要素齐全，但内容不是当前配置写入的（同名订阅 / 旧版本残留 / 回调指向其他程序）："
            + "WQL=SELECT * FROM __InstanceCreationEvent WITHIN 5 WHERE TargetInstance ISA 'Win32_Process'，"
            + @"回调=D:\OldInstall\Worker\GameOptimizer.Worker.exe"" optimize-game-affinity"), string.Join(" | ", logger.Entries));
    }

    /// <summary>FEAT-07：IFEO 归属分节 —— 外部值 / 漂移 / 逐条查询失败按 Warning 留痕，健康项只进聚合计数。</summary>
    [Fact]
    public void Run_SelfCheck_IfeoOwnershipConflicts_AreLoggedPerProcess()
    {
        var useCases = new FakeWorkerUseCases
        {
            SelfCheckResult = FakeWorkerUseCases.HealthySelfCheck(ifeoOwnership: DiagnosticsSection<IfeoOwnershipDiagnostics>.Ok(
                new IfeoOwnershipDiagnostics
                {
                    ConfigUsable = true,
                    Priorities =
                    [
                        new GamePriorityStatus { Process = "testgame.exe", CpuPresent = true, IoPresent = true, CpuValue = 3, IoValue = 3, OwnedBackup = true, Ownership = IfeoPriorityOwnership.Owned },
                        new GamePriorityStatus { Process = "other.exe", Ownership = IfeoPriorityOwnership.Foreign },
                        new GamePriorityStatus { Process = "drifted.exe", Ownership = IfeoPriorityOwnership.Drift },
                        new GamePriorityStatus { Process = "broken.exe", QuerySucceeded = false, Error = "注入的查询失败" },
                    ],
                })),
        };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, SelfCheckCommand));

        Assert.True(logger.Has(LogLevel.Information, "selfcheck[IFEO 归属]：已按当前配置归类 4 项：已写入 1 项，未写入 0 项"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Warning, "selfcheck[IFEO 归属]：other.exe：外部写入（非本工具）"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Warning, "selfcheck[IFEO 归属]：drifted.exe：已写入 IFEO（与当前配置不一致）"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Warning, "selfcheck[IFEO 归属]：broken.exe：查询失败：注入的查询失败"), string.Join(" | ", logger.Entries));
    }

    /// <summary>PWR-01 / FEAT-07：同名不同 GUID 的外部电源方案按 Warning 留痕（只报告，不接管）。</summary>
    [Fact]
    public void Run_SelfCheck_ForeignSameNamePowerPlan_IsLogged()
    {
        var useCases = new FakeWorkerUseCases
        {
            SelfCheckResult = FakeWorkerUseCases.HealthySelfCheck(
                powerPlan: new PowerPlanStatus { Exists = false, ForeignSameNameGuid = "11111111-2222-3333-4444-555555555555" }),
        };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, SelfCheckCommand));

        Assert.True(logger.Has(LogLevel.Information, "selfcheck[电源计划]：未创建"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Warning,
            "selfcheck[电源计划]：存在同名但 GUID 不同的外部方案（11111111-2222-3333-4444-555555555555），不属于本工具"),
            string.Join(" | ", logger.Entries));
    }

    [Fact]
    public void Run_SelfCheck_FailedSectionsAreLoggedButExitStaysZero()
    {
        // selfcheck 是诊断不是修复：报告产出即 0；分节失败按级别如实留痕（Error / Warning）。
        var useCases = new FakeWorkerUseCases
        {
            SelfCheckResult = FakeWorkerUseCases.HealthySelfCheck(
                system: DiagnosticsSection<SystemCapabilities>.Fail("注入的查询失败"),
                antiCheatWmi: WmiSubscriptionState.Failed(
                    KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName, "注入的 WMI 查询失败"),
                ifeoBackups: DiagnosticsSection<IReadOnlyList<string>>.Fail("注入的备份枚举失败")),
        };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, SelfCheckCommand));

        Assert.True(logger.Has(LogLevel.Error, "selfcheck[系统能力]：查询失败：注入的查询失败"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Error, "selfcheck[反作弊订阅]：查询失败：注入的 WMI 查询失败"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Error, "selfcheck[IFEO 备份]：查询失败：注入的备份枚举失败"), string.Join(" | ", logger.Entries));
        // 其余分节照常留痕，报告完整。
        Assert.True(logger.Has(LogLevel.Information, "selfcheck[相关性订阅]：filter / consumer / binding 三要素齐全"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "selfcheck[配置]：来源 games.json（游戏 1 项，反作弊 1 项）"), string.Join(" | ", logger.Entries));
    }

    [Fact]
    public void Run_AntiCheat_OptimizesTheAntiCheatListFromMachineSettings()
    {
        var useCases = new FakeWorkerUseCases();

        Assert.Equal(WorkerExitCodes.Success, Run(useCases, AntiCheatCommand));
        Assert.Equal(
            new[] { nameof(FakeWorkerUseCases.LoadSettings), nameof(FakeWorkerUseCases.OptimizeAntiCheat) },
            useCases.Calls);
        var target = Assert.Single(useCases.ReceivedAntiCheatTargets!);
        Assert.Equal("测试反作弊", target.Name);
        Assert.Null(useCases.ReceivedGames);
    }

    [Fact]
    public void Run_GameAffinity_OptimizesTheGameListFromMachineSettings()
    {
        var useCases = new FakeWorkerUseCases();

        Assert.Equal(WorkerExitCodes.Success, Run(useCases, GameAffinityCommand));
        Assert.Equal(
            new[] { nameof(FakeWorkerUseCases.LoadSettings), nameof(FakeWorkerUseCases.OptimizeGameAffinity) },
            useCases.Calls);
        var game = Assert.Single(useCases.ReceivedGames!);
        Assert.Equal("测试游戏", game.Name);
        Assert.Null(useCases.ReceivedAntiCheatTargets);
    }

    [Theory]
    [InlineData(AntiCheatCommand)]
    [InlineData(GameAffinityCommand)]
    public void CallbackCommand_StructuralRefusal_IsExecutionFailure(string command)
    {
        // 对称化：两分支都把"环境结构性拒绝、本次未触碰任何进程"折算为退出码 1（原相关性分支恒 0）。
        var refused = FakeWorkerUseCases.StructurallyRefused();
        var useCases = command == AntiCheatCommand
            ? new FakeWorkerUseCases { AntiCheatResult = refused }
            : new FakeWorkerUseCases { GameAffinityResult = refused };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Failure, Run(logger, useCases, command));

        // 拒绝必须留痕：汇总行报告环境不支持，且结构性拒绝原因写入 Error（原实现只记录布尔值）。
        Assert.True(logger.Has(LogLevel.Information, "环境支持=False"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Error, refused.UnsupportedReason!));
    }

    [Theory]
    [InlineData(AntiCheatCommand)]
    [InlineData(GameAffinityCommand)]
    public void CallbackCommand_PerProcessFailures_AreRecordedNotFatal(string command)
    {
        // 边界语义保持：WMI 回调与进程启动天然竞态，单进程失败逐条记录即流程完成 → 退出码 0。
        var items = new[]
        {
            FakeWorkerUseCases.Item("已退出的进程", OperationStatus.Failed),
            FakeWorkerUseCases.Item("未运行的进程", OperationStatus.Skipped),
            FakeWorkerUseCases.Item("优化的进程", OperationStatus.Succeeded),
        };
        var completed = FakeWorkerUseCases.OptimizationCompleted(items);
        var useCases = command == AntiCheatCommand
            ? new FakeWorkerUseCases { AntiCheatResult = completed }
            : new FakeWorkerUseCases { GameAffinityResult = completed };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, command));

        // 逐条结局仍按级别留痕：失败 Warning、跳过 / 成功 Information。
        var label = command == AntiCheatCommand ? "反作弊优化" : "游戏相关性";
        Assert.True(logger.Has(LogLevel.Warning, $"{label}失败：已退出的进程（PID 1234）"));
        Assert.True(logger.Has(LogLevel.Information, $"{label}[Skipped]：未运行的进程（PID 1234）"));
        Assert.True(logger.Has(LogLevel.Information, $"{label}[Succeeded]：优化的进程（PID 1234）"));
        Assert.False(logger.Has(LogLevel.Error, label));
    }

    [Theory]
    [InlineData(AntiCheatCommand)]
    [InlineData(GameAffinityCommand)]
    public void CallbackCommand_EnumerationFailure_IsRecordedAsFailureNotSkipped(string command)
    {
        // ERR-01：进程枚举失败按失败留痕（"未找到"文案不可信），但仍是逐条记录、流程完成 → 退出码 0。
        var completed = FakeWorkerUseCases.OptimizationCompleted(
            FakeWorkerUseCases.Item("测试反作弊", OperationStatus.EnumerationFailed, "进程枚举失败：拒绝访问。"));
        var useCases = command == AntiCheatCommand
            ? new FakeWorkerUseCases { AntiCheatResult = completed }
            : new FakeWorkerUseCases { GameAffinityResult = completed };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, command));

        var label = command == AntiCheatCommand ? "反作弊优化" : "游戏相关性";
        Assert.True(
            logger.Has(LogLevel.Warning, $"{label}失败：测试反作弊（PID 1234）：进程枚举失败：拒绝访问。"),
            string.Join(" | ", logger.Entries));
        // 汇总里它不进"跳过"：跳过只剩"确认未运行"的项。
        Assert.True(
            logger.Has(LogLevel.Information, $"{label}完成[Unavailable]：环境支持=True，成功 0，跳过 0，失败 1"),
            string.Join(" | ", logger.Entries));
    }

    // ---- FEAT-08：游戏退出还原电源计划 ----

    [Fact]
    public void Run_RestorePowerPlan_PassesGameListThroughTheSeam()
    {
        var useCases = new FakeWorkerUseCases();

        Assert.Equal(WorkerExitCodes.Success, Run(useCases, RestorePowerPlanCommand));

        Assert.Equal(
            [nameof(FakeWorkerUseCases.LoadSettings), nameof(FakeWorkerUseCases.RestorePowerPlanOnGameExit)],
            useCases.Calls);
        var game = Assert.Single(useCases.ReceivedRestoreGames!);
        Assert.Equal("测试游戏", game.Name);
        Assert.Null(useCases.ReceivedGames);
    }

    /// <summary>
    /// 退出还原只有"已还原 / 确认无需处理"是成功；安全检查失败与写入失败 → 1
    /// （否则脚本与安装器会把"没还原"当成完成）。
    /// </summary>
    [Theory]
    [InlineData(GameExitPowerPlanOutcome.Restored, 0, OperationStatus.Succeeded)]
    [InlineData(GameExitPowerPlanOutcome.RestoredBalanced, 0, OperationStatus.Succeeded)]
    [InlineData(GameExitPowerPlanOutcome.SkippedGameStillRunning, 0, OperationStatus.Skipped)]
    [InlineData(GameExitPowerPlanOutcome.SkippedPlanNotActive, 0, OperationStatus.Skipped)]
    [InlineData(GameExitPowerPlanOutcome.SkippedNoConfiguredGames, 0, OperationStatus.Skipped)]
    [InlineData(GameExitPowerPlanOutcome.Failed, 1, OperationStatus.Failed)]
    public void RestorePowerPlan_OutcomeMapsToExitCodeAndEvent(
        GameExitPowerPlanOutcome outcome, int expectedExit, OperationStatus expectedStatus)
    {
        var useCases = new FakeWorkerUseCases
        {
            RestorePowerPlanResult = new GameExitPowerPlanResult(outcome, "注入的结局"),
        };
        var events = new FakeOptimizationEventLog();

        Assert.Equal(expectedExit, Run(new CollectingLogger(), useCases, events, RestorePowerPlanCommand));

        var entry = Assert.Single(events.Appended);
        Assert.Equal(RestorePowerPlanCommand, entry.Operation);
        Assert.Equal(string.Empty, entry.Target);
        Assert.Equal(0, entry.ProcessId);
        Assert.Equal(expectedStatus, entry.Status);
    }

    [Fact]
    public void RestorePowerPlan_FailureIsLoggedAsError()
    {
        var useCases = new FakeWorkerUseCases
        {
            RestorePowerPlanResult = new(
                GameExitPowerPlanOutcome.Failed,
                "无法确认游戏进程 game.exe 是否已退出：拒绝访问；保持当前电源方案，未做任何写入"),
        };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Failure, Run(logger, useCases, RestorePowerPlanCommand));

        Assert.True(logger.Has(LogLevel.Error,
            "游戏退出还原失败[Failed/Failed]：无法确认游戏进程 game.exe 是否已退出：拒绝访问；保持当前电源方案，未做任何写入"),
            string.Join(" | ", logger.Entries));
    }

    [Fact]
    public void RestorePowerPlan_WarningsAreLoggedWithoutChangingOutcome()
    {
        var useCases = new FakeWorkerUseCases
        {
            RestorePowerPlanResult = new(
                GameExitPowerPlanOutcome.RestoredBalanced,
                "原活动方案记录不可用，已回退内置“平衡”方案",
                KnownIdentifiers.BalancedPowerPlanGuid,
                ["读取原活动方案记录失败：注入失败（将回退内置“平衡”方案）"]),
        };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, RestorePowerPlanCommand));

        Assert.True(logger.Has(LogLevel.Warning,
            "游戏退出还原警告：读取原活动方案记录失败：注入失败（将回退内置“平衡”方案）"),
            string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information,
            "游戏退出还原完成[Degraded/RestoredBalanced]：原活动方案记录不可用，已回退内置“平衡”方案"),
            string.Join(" | ", logger.Entries));
    }

    /// <summary>CFG-01：配置不可用时退出还原不调用用例、不触碰电源方案，如实失败并记一条回调整体失败事件。</summary>
    [Fact]
    public void RestorePowerPlan_UnusableSettings_FailsWithoutTouchingPowerPlan()
    {
        var useCases = new FakeWorkerUseCases
        {
            SettingsResult = new SettingsLoadResult
            {
                Settings = FakeWorkerUseCases.SampleSettings,
                Source = SettingsSource.Defaults,
                Outcome = SettingsLoadOutcome.Corrupt,
                FallbackReason = "注入的配置损坏",
            },
        };
        var events = new FakeOptimizationEventLog();
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Failure, Run(logger, useCases, events, RestorePowerPlanCommand));

        Assert.Equal([nameof(FakeWorkerUseCases.LoadSettings)], useCases.Calls);
        Assert.Null(useCases.ReceivedRestoreGames);
        Assert.True(
            logger.Has(LogLevel.Error, "游戏退出还原未执行：配置不可作为系统写入依据（配置损坏：注入的配置损坏）"),
            string.Join(" | ", logger.Entries));

        var entry = Assert.Single(events.Appended);
        Assert.Equal(RestorePowerPlanCommand, entry.Operation);
        Assert.Equal(OperationStatus.Failed, entry.Status);
    }

    // ---- FEAT-13：游戏启动自动激活电源计划 ----

    /// <summary>启动激活回调不需要游戏列表：订阅 WQL 已限定触发进程，用例按固定 GUID 判定方案。</summary>
    [Fact]
    public void Run_ActivatePowerPlan_DoesNotConsumeGameList()
    {
        var useCases = new FakeWorkerUseCases();

        Assert.Equal(WorkerExitCodes.Success, Run(useCases, ActivatePowerPlanCommand));

        Assert.Equal(
            [nameof(FakeWorkerUseCases.LoadSettings), nameof(FakeWorkerUseCases.ActivatePowerPlanOnGameLaunch)],
            useCases.Calls);
        Assert.Null(useCases.ReceivedGames);
        Assert.Null(useCases.ReceivedRestoreGames);
    }

    /// <summary>
    /// 启动激活只有"已激活 / 确认无需处理"是成功；查询失败与激活失败 → 1
    /// （跳过 = 确认无事可做：方案不存在、已是活动方案都是零写入常态）。
    /// </summary>
    [Theory]
    [InlineData(GameLaunchPowerPlanOutcome.Activated, 0, OperationStatus.Succeeded)]
    [InlineData(GameLaunchPowerPlanOutcome.SkippedPlanMissing, 0, OperationStatus.Skipped)]
    [InlineData(GameLaunchPowerPlanOutcome.SkippedPlanAlreadyActive, 0, OperationStatus.Skipped)]
    [InlineData(GameLaunchPowerPlanOutcome.Failed, 1, OperationStatus.Failed)]
    public void ActivatePowerPlan_OutcomeMapsToExitCodeAndEvent(
        GameLaunchPowerPlanOutcome outcome, int expectedExit, OperationStatus expectedStatus)
    {
        var useCases = new FakeWorkerUseCases
        {
            ActivatePowerPlanResult = new GameLaunchPowerPlanResult(outcome, "注入的结局"),
        };
        var events = new FakeOptimizationEventLog();

        Assert.Equal(expectedExit, Run(new CollectingLogger(), useCases, events, ActivatePowerPlanCommand));

        var entry = Assert.Single(events.Appended);
        Assert.Equal(ActivatePowerPlanCommand, entry.Operation);
        Assert.Equal(string.Empty, entry.Target);
        Assert.Equal(0, entry.ProcessId);
        Assert.Equal(expectedStatus, entry.Status);
    }

    [Fact]
    public void ActivatePowerPlan_FailureIsLoggedAsError()
    {
        var useCases = new FakeWorkerUseCases
        {
            ActivatePowerPlanResult = new(
                GameLaunchPowerPlanOutcome.Failed,
                "激活游戏电源计划失败：注入的 setactive 失败；保持现状"),
        };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Failure, Run(logger, useCases, ActivatePowerPlanCommand));

        Assert.True(logger.Has(LogLevel.Error,
            "游戏启动激活失败[Failed/Failed]：激活游戏电源计划失败：注入的 setactive 失败；保持现状"),
            string.Join(" | ", logger.Entries));
    }

    [Fact]
    public void ActivatePowerPlan_WarningsAreLoggedWithoutChangingOutcome()
    {
        var useCases = new FakeWorkerUseCases
        {
            ActivatePowerPlanResult = new(
                GameLaunchPowerPlanOutcome.Activated,
                "已激活游戏专用电源计划（原方案 11111111-2222-3333-4444-555555555555 已记录）",
                KnownIdentifiers.GamePowerPlanGuid,
                ["记录原活动方案失败：注入失败（游戏退出还原将回退内置“平衡”方案）"]),
        };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, ActivatePowerPlanCommand));

        Assert.True(logger.Has(LogLevel.Warning,
            "游戏启动激活警告：记录原活动方案失败：注入失败（游戏退出还原将回退内置“平衡”方案）"),
            string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information,
            "游戏启动激活完成[Degraded/Activated]：已激活游戏专用电源计划（原方案 11111111-2222-3333-4444-555555555555 已记录）"),
            string.Join(" | ", logger.Entries));
    }

    /// <summary>CFG-01：配置不可用时启动激活同样不调用用例、不触碰电源方案，如实失败并记一条回调整体失败事件。</summary>
    [Fact]
    public void ActivatePowerPlan_UnusableSettings_FailsWithoutTouchingPowerPlan()
    {
        var useCases = new FakeWorkerUseCases
        {
            SettingsResult = new SettingsLoadResult
            {
                Settings = FakeWorkerUseCases.SampleSettings,
                Source = SettingsSource.Defaults,
                Outcome = SettingsLoadOutcome.Corrupt,
                FallbackReason = "注入的配置损坏",
            },
        };
        var events = new FakeOptimizationEventLog();
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Failure, Run(logger, useCases, events, ActivatePowerPlanCommand));

        Assert.Equal([nameof(FakeWorkerUseCases.LoadSettings)], useCases.Calls);
        Assert.True(
            logger.Has(LogLevel.Error, "游戏启动激活未执行：配置不可作为系统写入依据（配置损坏：注入的配置损坏）"),
            string.Join(" | ", logger.Entries));

        var entry = Assert.Single(events.Appended);
        Assert.Equal(ActivatePowerPlanCommand, entry.Operation);
        Assert.Equal(OperationStatus.Failed, entry.Status);
    }

    [Fact]
    public void CallbackCommand_SettingsFallbackToDefaults_StillRunsOptimization()
    {
        // CFG-01：文件不存在（Missing）时内置默认就是本机基线，优化照旧执行。
        var useCases = new FakeWorkerUseCases
        {
            SettingsResult = new SettingsLoadResult
            {
                Settings = FakeWorkerUseCases.SampleSettings,
                Source = SettingsSource.Defaults,
                Outcome = SettingsLoadOutcome.Missing,
                FallbackReason = "games.json 不存在",
                Warnings = ["条目校验跳过：缺少进程名"],
            },
        };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, AntiCheatCommand));
        Assert.Contains(nameof(FakeWorkerUseCases.OptimizeAntiCheat), useCases.Calls);

        // 回退与逐项警告不得静默。
        Assert.True(logger.Has(LogLevel.Warning, "设置加载回退内置默认：games.json 不存在"));
        Assert.True(logger.Has(LogLevel.Warning, "设置警告：条目校验跳过：缺少进程名"));
    }

    /// <summary>
    /// CFG-01：配置存在但读不到 / 损坏时回调不触碰任何进程 —— 否则一次瞬时读取失败就会让
    /// 用户已删除的条目按内置默认重新被优化。如实失败（退出码 1）并留一条"回调整体"失败事件。
    /// </summary>
    [Theory]
    [InlineData(AntiCheatCommand, SettingsLoadOutcome.Corrupt, "配置损坏")]
    [InlineData(AntiCheatCommand, SettingsLoadOutcome.Transient, "配置读取失败")]
    [InlineData(GameAffinityCommand, SettingsLoadOutcome.Corrupt, "配置损坏")]
    [InlineData(GameAffinityCommand, SettingsLoadOutcome.Transient, "配置读取失败")]
    [InlineData(RestorePowerPlanCommand, SettingsLoadOutcome.Corrupt, "配置损坏")]
    [InlineData(RestorePowerPlanCommand, SettingsLoadOutcome.Transient, "配置读取失败")]
    [InlineData(ActivatePowerPlanCommand, SettingsLoadOutcome.Corrupt, "配置损坏")]
    [InlineData(ActivatePowerPlanCommand, SettingsLoadOutcome.Transient, "配置读取失败")]
    public void CallbackCommand_UnusableSettings_SkipsOptimizationAndFails(
        string command, SettingsLoadOutcome outcome, string outcomeText)
    {
        var useCases = new FakeWorkerUseCases
        {
            SettingsResult = new SettingsLoadResult
            {
                Settings = FakeWorkerUseCases.SampleSettings,
                Source = SettingsSource.Defaults,
                Outcome = outcome,
                FallbackReason = "注入的配置读取失败",
            },
        };
        var events = new FakeOptimizationEventLog();
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Failure, Run(logger, useCases, events, command));

        // 只加载过配置：两条回调路径都没有进入优化用例，即没有触碰任何进程。
        Assert.Equal([nameof(FakeWorkerUseCases.LoadSettings)], useCases.Calls);
        Assert.Null(useCases.ReceivedAntiCheatTargets);
        Assert.Null(useCases.ReceivedGames);

        var label = command switch
        {
            AntiCheatCommand => "反作弊优化",
            GameAffinityCommand => "游戏相关性",
            RestorePowerPlanCommand => "游戏退出还原",
            _ => "游戏启动激活",
        };
        Assert.True(
            logger.Has(LogLevel.Error, $"{label}未执行：配置不可作为系统写入依据（{outcomeText}：注入的配置读取失败）"),
            string.Join(" | ", logger.Entries));

        var entry = Assert.Single(events.Appended);
        Assert.Equal(OptimizationReason.ConfigUnavailable, entry.Explanation?.Reason);
        Assert.Equal(OptimizationEventSource.Worker, entry.Source);
        Assert.NotNull(entry.CorrelationId);
        Assert.Equal(command, entry.Operation);
        Assert.Equal(string.Empty, entry.Target);
        Assert.Equal(0, entry.ProcessId);
        Assert.Equal(OperationStatus.Failed, entry.Status);
    }

    /// <summary>
    /// FEAT-15：请求的混合架构感知策略回退现行规则时，回退说明必须在 worker.log 留一条警告
    /// （生效策略本身在逐条目消息里）；事件记录字段口径不变（不含中文文案）。
    /// </summary>
    [Fact]
    public void CallbackCommand_HybridPolicyFallback_LogsPolicyNote()
    {
        var policyNote = "已请求混合架构感知策略，但当前处理器为非混合架构，已回退现行冻结规则。";
        var useCases = new FakeWorkerUseCases
        {
            AntiCheatResult = new RuntimeOptimizationResult(
                EnvironmentSupported: true,
                UnsupportedReason: null,
                Items: [FakeWorkerUseCases.Item("反作弊A", OperationStatus.Succeeded)],
                AppliedPolicy: AffinityPolicy.Standard,
                PolicyNote: policyNote),
        };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, AntiCheatCommand));
        Assert.True(logger.Has(LogLevel.Warning, $"反作弊优化亲和性策略：{policyNote}"), string.Join(" | ", logger.Entries));
    }

    /// <summary>FEAT-31：调度提示结局只逐条留痕 —— 不改退出码、不进事件记录（事件行仍等于优化条目数）。</summary>
    [Fact]
    public void CallbackCommand_SchedulingHints_AreLoggedAsActionsWithoutChangingExitCode()
    {
        var useCases = new FakeWorkerUseCases
        {
            AntiCheatResult = FakeWorkerUseCases.OptimizationCompleted(
                    FakeWorkerUseCases.Item("反作弊A", OperationStatus.Succeeded))
                with
                {
                    SchedulingHints =
                    [
                        new ProcessSchedulingHintItem(100, ProcessSchedulingHintKind.PowerThrottling, ProcessSchedulingHintOutcomeKind.Applied),
                        new ProcessSchedulingHintItem(100, ProcessSchedulingHintKind.MemoryPriority, ProcessSchedulingHintOutcomeKind.SkippedAlreadyNormal),
                        new ProcessSchedulingHintItem(200, ProcessSchedulingHintKind.PowerThrottling, ProcessSchedulingHintOutcomeKind.SkippedUnsupported),
                        new ProcessSchedulingHintItem(300, ProcessSchedulingHintKind.MemoryPriority, ProcessSchedulingHintOutcomeKind.Failed, "OpenProcess(300) 失败（Win32 错误码 87）"),
                    ],
                },
        };
        var logger = new CollectingLogger();
        var events = new FakeOptimizationEventLog();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, events, AntiCheatCommand));

        Assert.True(logger.Has(LogLevel.Information, "反作弊优化调度提示[已应用]：电源节流关断（PID 100）"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "反作弊优化调度提示[已是默认（零写入）]：内存优先级提升（PID 100）"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "反作弊优化调度提示[不支持（跳过）]：电源节流关断（PID 200）"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Warning, "反作弊优化调度提示[失败]：内存优先级提升（PID 300）：OpenProcess(300) 失败（Win32 错误码 87）"), string.Join(" | ", logger.Entries));
        // 事件记录不承载调度提示（仍每优化条目一行）。
        var entry = events.Appended[0];
        Assert.Equal(5, events.Appended.Count);
        Assert.Equal([OptimizationReason.Applied, OptimizationReason.AlreadyTarget, OptimizationReason.Unsupported, OptimizationReason.AccessFailed],
            events.Appended.Skip(1).Select(e => e.Explanation?.Reason));
        Assert.Single(events.Appended.Select(e => e.CorrelationId).Distinct());
        Assert.Equal("反作弊A", entry.Target);
    }

    [Fact]
    public void Run_Migrate_PassesWorkerPathAndSucceeds()
    {
        var useCases = new FakeWorkerUseCases();
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, MigrateCommand));
        Assert.Equal([nameof(FakeWorkerUseCases.MigrateWmi)], useCases.Calls);
        Assert.Equal(FakeWorkerUseCases.DefaultWorkerPath, useCases.ReceivedMigrateWorkerPath);
        Assert.True(logger.Has(LogLevel.Information, "旧 WMI 订阅迁移完成"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Run_Migrate_WithoutResolvableWorkerPath_AbortsBeforeTouchingWmi(string? workerPath)
    {
        var useCases = new FakeWorkerUseCases { WorkerPath = workerPath };

        Assert.Equal(WorkerExitCodes.Failure, Run(useCases, MigrateCommand));
        Assert.Empty(useCases.Calls);
    }

    [Fact]
    public void Run_Migrate_ReportedFailure_IsExecutionFailure()
    {
        var useCases = new FakeWorkerUseCases { MigrateResult = FakeWorkerUseCases.MigrationFailed() };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Failure, Run(logger, useCases, MigrateCommand));

        // 迁移的备注 / 条目 / 散落清理与失败原因都必须在 worker.log 里可追（安装器据此决定是否删旧入口）。
        Assert.True(logger.Has(LogLevel.Warning, "迁移备注：设置加载回退内置默认"));
        Assert.True(logger.Has(LogLevel.Information, "迁移[反作弊自动优化]：Failed —— 创建筛选器失败"));
        Assert.True(logger.Has(LogLevel.Information, "已精确清理散落旧订阅 1 条"));
        Assert.True(logger.Has(LogLevel.Error, "旧 WMI 订阅迁移失败：终验失败：仍有消费者引用旧脚本"));
    }

    [Fact]
    public void Run_Uninstall_AllStepsSucceeded_IsSuccess()
    {
        var useCases = new FakeWorkerUseCases
        {
            UninstallResult = new UninstallResult(
                true,
                [
                    new UninstallStepResult("移除反作弊自动优化 WMI 订阅", true),
                    new UninstallStepResult("还原本工具写入的 IFEO 优先级", true, "恢复 2 个进程"),
                ]),
        };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, UninstallCommand));
        Assert.True(logger.Has(LogLevel.Information, "卸载清理[还原本工具写入的 IFEO 优先级]：完成 —— 恢复 2 个进程"));
    }

    [Fact]
    public void Run_Uninstall_AnyStepFailed_IsExecutionFailure()
    {
        var useCases = new FakeWorkerUseCases { UninstallResult = FakeWorkerUseCases.UninstallFailed() };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Failure, Run(logger, useCases, UninstallCommand));
        Assert.True(logger.Has(LogLevel.Error, "卸载清理[删除游戏电源计划并恢复原活动方案]：失败 —— powercfg 失败（退出码 1）"));
    }

    [Fact]
    public void Run_Uninstall_UsesCleanupServiceOnce()
    {
        var useCases = new FakeWorkerUseCases();

        Assert.Equal(WorkerExitCodes.Success, Run(useCases, UninstallCommand));
        Assert.Equal([nameof(FakeWorkerUseCases.Uninstall)], useCases.Calls);
    }

    // ---- FEAT-01：回调结局 → 机器级优化事件记录 ----

    [Fact]
    public void CallbackCommand_PerTargetOutcome_BecomesOneStructuredEvent()
    {
        var completed = FakeWorkerUseCases.OptimizationCompleted(
            new ProcessOptimizationResult("成功的进程", 101, OperationStatus.Succeeded, "优先级=低 (Idle)，CPU 相关性：最后一个核心"),
            new ProcessOptimizationResult("未运行的进程", 0, OperationStatus.Skipped, "未找到进程 testac"),
            new ProcessOptimizationResult("拒绝访问的进程", 202, OperationStatus.Failed, "拒绝访问。"),
            new ProcessOptimizationResult("查不到的进程", 0, OperationStatus.EnumerationFailed, "进程枚举失败：拒绝访问。"));
        var useCases = new FakeWorkerUseCases { AntiCheatResult = completed };
        var events = new FakeOptimizationEventLog();
        var before = DateTimeOffset.Now.AddSeconds(-5);

        Assert.Equal(WorkerExitCodes.Success, Run(new CollectingLogger(), useCases, events, AntiCheatCommand));

        // 逐目标一条，字段取命令名 / 目标名 / PID / OperationStatus —— 中文消息不落进事件文件（呈现文案留在界面侧）。
        Assert.Equal(
            [
                ("成功的进程", 101, OperationStatus.Succeeded),
                ("未运行的进程", 0, OperationStatus.Skipped),
                ("拒绝访问的进程", 202, OperationStatus.Failed),
                ("查不到的进程", 0, OperationStatus.EnumerationFailed),
            ],
            events.Appended.Select(e => (e.Target, e.ProcessId, e.Status)));
        Assert.All(events.Appended, e => Assert.Equal(AntiCheatCommand, e.Operation));
        Assert.All(events.Appended, e => Assert.InRange(e.Timestamp, before, DateTimeOffset.Now.AddSeconds(5)));
    }

    [Theory]
    [InlineData(AntiCheatCommand)]
    [InlineData(GameAffinityCommand)]
    public void CallbackCommand_EventCarriesItsOwnCommandName(string command)
    {
        var useCases = command == AntiCheatCommand
            ? new FakeWorkerUseCases { AntiCheatResult = FakeWorkerUseCases.OptimizationCompleted(FakeWorkerUseCases.Item("测试反作弊", OperationStatus.Succeeded)) }
            : new FakeWorkerUseCases { GameAffinityResult = FakeWorkerUseCases.OptimizationCompleted(FakeWorkerUseCases.Item("测试游戏", OperationStatus.Succeeded)) };
        var events = new FakeOptimizationEventLog();

        Assert.Equal(WorkerExitCodes.Success, Run(new CollectingLogger(), useCases, events, command));

        // 两条回调命令各写自己的命令名，面板才分得清是哪条订阅触发的优化。
        Assert.Equal([command], events.Appended.Select(e => e.Operation));
    }

    [Theory]
    [InlineData(AntiCheatCommand)]
    [InlineData(GameAffinityCommand)]
    public void CallbackCommand_StructuralRefusal_RecordsOneCallbackWideEvent(string command)
    {
        // 结构性拒绝没有任何逐目标条目；若什么都不记，面板就无法把"回调没跑"与"回调跑了但被环境拒绝"分开。
        var refused = FakeWorkerUseCases.StructurallyRefused();
        var useCases = command == AntiCheatCommand
            ? new FakeWorkerUseCases { AntiCheatResult = refused }
            : new FakeWorkerUseCases { GameAffinityResult = refused };
        var events = new FakeOptimizationEventLog();

        Assert.Equal(WorkerExitCodes.Failure, Run(new CollectingLogger(), useCases, events, command));

        var entry = Assert.Single(events.Appended);
        Assert.Equal(command, entry.Operation);
        Assert.Equal(string.Empty, entry.Target);
        Assert.Equal(0, entry.ProcessId);
        Assert.Equal(OperationStatus.Failed, entry.Status);
    }

    [Theory]
    [InlineData(VersionCommand)]
    [InlineData(SelfCheckCommand)]
    [InlineData(MigrateCommand)]
    [InlineData(UninstallCommand)]
    public void NonCallbackCommands_WriteNoEvents(string command)
    {
        var events = new FakeOptimizationEventLog();

        Run(new CollectingLogger(), new FakeWorkerUseCases(), events, command);

        Assert.Empty(events.Batches);
    }

    [Fact]
    public void CallbackCommand_EventWriteFailure_LeavesExitCodeAndLogAlone()
    {
        // 事件文件只是 worker.log 的镜像：写失败必须留痕，但不得改变本次回调的结局（退出码仍 0）。
        var useCases = new FakeWorkerUseCases();
        var events = new FakeOptimizationEventLog { NextResult = new OptimizationEventAppendResult(false, "磁盘不可用") };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, events, AntiCheatCommand));

        Assert.True(logger.Has(LogLevel.Warning, "优化事件记录写入失败（不影响本次回调结局）：磁盘不可用"), string.Join(" | ", logger.Entries));
    }

    // ---- FEAT-06：状态快照导出 / 恢复 / 核对 ----

    [Fact]
    public void Run_ExportState_DefaultPath_PassesNullThroughTheSeam()
    {
        var useCases = new FakeWorkerUseCases();
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, ExportStateCommand));

        Assert.Equal([nameof(FakeWorkerUseCases.ExportState)], useCases.Calls);
        Assert.Null(useCases.ReceivedExportPath);
        Assert.True(logger.Has(LogLevel.Information, "状态快照导出开始：目标 默认路径（数据目录 snapshots）"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, $"状态快照导出完成：{FakeWorkerUseCases.ExportSucceeded().Path}"), string.Join(" | ", logger.Entries));
    }

    [Fact]
    public void Run_ExportState_WithExplicitPath_PassesItThroughAndLogsCaptureSummary()
    {
        var useCases = new FakeWorkerUseCases();
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, ExportStateCommand, @"D:\backup\state.json"));

        Assert.Equal(@"D:\backup\state.json", useCases.ReceivedExportPath);
        Assert.True(logger.Has(LogLevel.Information, "快照[配置]：已捕获（games.json 内容内嵌）"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "快照[IFEO]：1 个进程"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, $"快照[订阅 {KnownIdentifiers.AntiCheatWmiFilterName}]：Absent"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "快照[电源计划]：已创建"), string.Join(" | ", logger.Entries));
    }

    [Fact]
    public void Run_ExportState_RetentionDeletionsAndFailures_AreLogged()
    {
        var useCases = new FakeWorkerUseCases
        {
            ExportStateResult = FakeWorkerUseCases.ExportSucceeded() with
            {
                PrunedPaths = [@"C:\ProgramData\GameOptimizer\snapshots\state-20260101-000000.json"],
                RetentionFailures = [@"C:\ProgramData\GameOptimizer\snapshots\state-20260101-000001.json：被占用"],
            },
        };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, ExportStateCommand));

        Assert.True(logger.Has(
            LogLevel.Information,
            @"快照保留策略：已删除最旧快照 C:\ProgramData\GameOptimizer\snapshots\state-20260101-000000.json"),
            string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(
            LogLevel.Warning,
            @"快照保留策略：删除最旧快照失败 C:\ProgramData\GameOptimizer\snapshots\state-20260101-000001.json：被占用"),
            string.Join(" | ", logger.Entries));
    }

    [Fact]
    public void Run_ExportState_WriteFailure_IsExecutionFailure()
    {
        var useCases = new FakeWorkerUseCases
        {
            ExportStateResult = new StateSnapshotExportResult(false, @"D:\backup\state.json", "写入状态快照失败：注入失败"),
        };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Failure, Run(logger, useCases, ExportStateCommand, @"D:\backup\state.json"));
        Assert.True(logger.Has(LogLevel.Error, "状态快照导出失败：写入状态快照失败：注入失败"), string.Join(" | ", logger.Entries));
    }

    [Theory]
    [InlineData(ExportStateCommand, "a", "b")]
    [InlineData(VerifyStateCommand)]
    [InlineData(VerifyStateCommand, "a", "b")]
    [InlineData(RestoreStateCommand)]
    public void Run_SnapshotCommands_WithWrongArgumentShape_AreUsageErrors(params string[] args)
    {
        var useCases = new FakeWorkerUseCases();

        Assert.Equal(WorkerExitCodes.Usage, Run(useCases, args));
        Assert.Empty(useCases.Calls);
    }

    [Fact]
    public void Run_RestoreState_PassesPathAndFlagsThroughTheSeam()
    {
        var useCases = new FakeWorkerUseCases();
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, RestoreStateCommand, @"C:\snap\state.json", "--dry-run", "--include-foreign"));

        Assert.Equal(@"C:\snap\state.json", useCases.ReceivedRestorePath);
        Assert.Equal(new StateRestoreOptions(DryRun: true, IncludeForeign: true), useCases.ReceivedRestoreOptions);
    }

    [Fact]
    public void Run_RestoreState_FlagsInAnyOrder_AreAccepted()
    {
        var useCases = new FakeWorkerUseCases();

        Assert.Equal(WorkerExitCodes.Success, Run(useCases, RestoreStateCommand, @"C:\snap\state.json", "--include-foreign", "--dry-run"));

        Assert.Equal(new StateRestoreOptions(DryRun: true, IncludeForeign: true), useCases.ReceivedRestoreOptions);
    }

    [Theory]
    [InlineData("--bogus")]
    [InlineData("--dry-run", "--dry-run")]
    [InlineData("--dry-run", "--include-foreign", "--include-foreign")]
    public void Run_RestoreState_UnknownOrDuplicateFlags_AreUsageErrors(params string[] flags)
    {
        var useCases = new FakeWorkerUseCases();

        Assert.Equal(WorkerExitCodes.Usage, Run(useCases, [RestoreStateCommand, @"C:\snap\state.json", .. flags]));
        Assert.Empty(useCases.Calls);
    }

    [Fact]
    public void Run_RestoreState_LoadFailure_IsExecutionFailure()
    {
        var useCases = new FakeWorkerUseCases { RestoreStateOutcome = FakeWorkerUseCases.RestoreLoadFailed() };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Failure, Run(logger, useCases, RestoreStateCommand, @"C:\snap\missing.json"));

        Assert.True(logger.Has(LogLevel.Error, "读取状态快照失败：C:\\snap\\missing.json：状态快照文件不存在：注入路径"), string.Join(" | ", logger.Entries));
    }

    [Fact]
    public void Run_RestoreState_ItemsAreLoggedPerTargetAndSummarized()
    {
        var useCases = new FakeWorkerUseCases();
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, RestoreStateCommand, @"C:\snap\state.json"));

        Assert.True(logger.Has(LogLevel.Information, "状态快照恢复开始：C:\\snap\\state.json（dry-run=False，含外部对象=False）"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "恢复[games.json]：完成 —— 已按快照写回配置"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "恢复[testgame.exe]：跳过 —— 现网已与快照一致，零写入"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "状态快照恢复完成：执行 1 项，跳过 1 项，失败 0 项"), string.Join(" | ", logger.Entries));
    }

    [Fact]
    public void Run_RestoreState_FailedItem_IsExecutionFailure()
    {
        var useCases = new FakeWorkerUseCases { RestoreStateOutcome = FakeWorkerUseCases.RestoreFailed() };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Failure, Run(logger, useCases, RestoreStateCommand, @"C:\snap\state.json"));

        Assert.True(logger.Has(LogLevel.Error, "恢复[testgame.exe]：失败 —— 按快照写入 IFEO 优先级失败（现网值保持原样）：注入失败"), string.Join(" | ", logger.Entries));
    }

    [Fact]
    public void Run_RestoreState_DryRun_LogsPreviewWithoutExecutionSummary()
    {
        var useCases = new FakeWorkerUseCases { RestoreStateOutcome = FakeWorkerUseCases.RestorePreview() };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, RestoreStateCommand, @"C:\snap\state.json", "--dry-run"));

        Assert.True(logger.Has(LogLevel.Information, "状态快照恢复开始：C:\\snap\\state.json（dry-run=True，含外部对象=False）"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "恢复[games.json]：计划 —— 将按快照内容写回 games.json（现有文件先备份）"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "状态快照恢复预览完成：2 项待执行（dry-run 未写系统）"), string.Join(" | ", logger.Entries));
        Assert.DoesNotContain(logger.Entries, entry => entry.Message.Contains("状态快照恢复完成", StringComparison.Ordinal));
    }

    [Fact]
    public void Run_VerifyState_Consistent_IsSuccess()
    {
        var useCases = new FakeWorkerUseCases();
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Success, Run(logger, useCases, VerifyStateCommand, @"C:\snap\state.json"));

        Assert.Equal(@"C:\snap\state.json", useCases.ReceivedVerifyPath);
        Assert.True(logger.Has(LogLevel.Information, "状态核对[配置]：一致"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "状态核对[IFEO testgame.exe]：一致"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "状态核对[电源计划]：一致"), string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "状态快照核对完成：现网与快照一致"), string.Join(" | ", logger.Entries));
    }

    [Fact]
    public void Run_VerifyState_Diverged_IsExecutionFailureForScripting()
    {
        // verify-state 是核对不是修复：差异退出 1（与"执行失败"共用取值，供脚本判定），用法错误仍是 2。
        var useCases = new FakeWorkerUseCases { VerifyStateOutcome = FakeWorkerUseCases.VerifyDiverged() };
        var logger = new CollectingLogger();

        Assert.Equal(WorkerExitCodes.Failure, Run(logger, useCases, VerifyStateCommand, @"C:\snap\state.json"));

        Assert.True(logger.Has(LogLevel.Information, "状态核对[IFEO testgame.exe]：不一致"), string.Join(" | ", logger.Entries));
        Assert.True(
            logger.Has(LogLevel.Information, $"状态核对[订阅 {KnownIdentifiers.AntiCheatWmiFilterName}]：现网查询失败（无法核对）"),
            string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Warning, "状态快照核对完成：发现 1 处差异，1 处无法核对"), string.Join(" | ", logger.Entries));
    }

    [Fact]
    public void Run_VerifyState_LoadFailure_IsExecutionFailure()
    {
        var useCases = new FakeWorkerUseCases { VerifyStateOutcome = StateSnapshotVerifyOutcome.LoadFailed("状态快照文件不存在：注入路径") };

        Assert.Equal(WorkerExitCodes.Failure, Run(new CollectingLogger(), useCases, VerifyStateCommand, @"C:\snap\missing.json"));
    }

    [Fact]
    public void Run_SelfCheck_ReportsLogWriteStatistics()
    {
        // LOG-01：日志写入失败不再只存在于被吞掉的 catch 里 —— selfcheck 必须把本进程的
        // worker.log 写入统计（失败 / 轮转失败 / 最近原因）写进诊断输出。
        var directory = Path.Combine(DataDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var logPath = Path.Combine(directory, "worker.log");

        try
        {
            var provider = new FileLoggerProvider(new FileLoggerOptions { FilePath = logPath });
            provider.CreateLogger("Test").LogInformation("基线行");

            // 竞争者按"不配合的旧写者"打开写权，本次日志写入必然在有限重试后失败。
            using (var competitor = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
            {
                provider.CreateLogger("Test").LogWarning("被挡住的一行");
            }

            var logger = new CollectingLogger();
            var exitCode = new CommandRouter(
                logger,
                new ProgramDataLocations(directory),
                new FakeWorkerUseCases(),
                new FakeOptimizationEventLog(),
                provider).Run([SelfCheckCommand]);

            Assert.Equal(WorkerExitCodes.Success, exitCode);
            Assert.True(
                logger.Has(LogLevel.Warning, "selfcheck[日志写入]"),
                string.Join(" | ", logger.Entries));
            Assert.True(
                logger.Has(LogLevel.Warning, "失败 1 次"),
                string.Join(" | ", logger.Entries));
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Theory]
    [InlineData(VersionCommand, "--extra")]
    [InlineData(SelfCheckCommand, "--dry-run")]
    [InlineData(MigrateCommand, "--include-foreign")]
    [InlineData(AntiCheatCommand, "path.json")]
    [InlineData(RestorePowerPlanCommand, "--dry-run")]
    public void Run_FixedCommands_StillRejectAnyExtraArgument(params string[] args)
    {
        var useCases = new FakeWorkerUseCases();

        Assert.Equal(WorkerExitCodes.Usage, Run(useCases, args));
        Assert.Empty(useCases.Calls);
    }
}
