using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using GameOptimizer.Worker.Tests.TestInfrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace GameOptimizer.Worker.Tests;

/// <summary>
/// MAINT-04：诊断报告渲染器的直接用例 —— 注入纯结构化 <see cref="DiagnosticsReport"/> 断言日志行与级别，
/// 不经过命令路由。锁定命令路由用例未覆盖的分支：四项布尔部分未达标、`games.json` 文件 ACL 查询失败、
/// IFEO 归属不可归类 / 无条目、配置不可用与回退原因 / 逐项警告。
/// </summary>
public sealed class SelfCheckReportLoggerTests
{
    private static CollectingLogger Log(DiagnosticsReport report)
    {
        var logger = new CollectingLogger();
        new SelfCheckReportLogger(logger).Log(report);
        return logger;
    }

    [Fact]
    public void Log_AclPartiallyHardened_ReportsWarningWithoutHardenedClaim()
    {
        var logger = Log(FakeWorkerUseCases.HealthySelfCheck(acl: new DataDirectoryAclStatus
        {
            DirectoryExists = true,
            InheritanceDisabled = true,
            SystemFullControl = true,
            AdministratorsFullControl = false,
            UsersReadOnly = true,
            GamesJson = new DataFileAclStatus { Exists = false },
        }));

        Assert.True(logger.Has(LogLevel.Warning,
            "selfcheck[数据目录 ACL]：未加固：继承已关闭，SYSTEM 完全控制=True，Administrators 完全控制=False，Users 只读=True"),
            string.Join(" | ", logger.Entries));
        // 未达标时不能输出互相矛盾的"已加固"行；文件未生成也不算文件漂移。
        Assert.DoesNotContain(logger.Entries, entry => entry.Message.Contains("已加固（SYSTEM / Administrators", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Entries, entry => entry.Message.Contains("文件 ACL 漂移", StringComparison.Ordinal));
    }

    [Fact]
    public void Log_UnreadableGamesJsonAcl_ReportsError()
    {
        var logger = Log(FakeWorkerUseCases.HealthySelfCheck(acl: new DataDirectoryAclStatus
        {
            DirectoryExists = true,
            InheritanceDisabled = true,
            SystemFullControl = true,
            AdministratorsFullControl = true,
            UsersReadOnly = true,
            GamesJson = DataFileAclStatus.Failed("注入的文件 ACL 查询失败"),
        }));

        Assert.True(logger.Has(LogLevel.Error,
            "selfcheck[数据目录 ACL]：games.json 查询失败：注入的文件 ACL 查询失败"),
            string.Join(" | ", logger.Entries));
    }

    [Fact]
    public void Log_IfeoOwnershipUnclassifiableOrEmpty_IsReportedAsSuch()
    {
        var unusable = Log(FakeWorkerUseCases.HealthySelfCheck(ifeoOwnership:
            DiagnosticsSection<IfeoOwnershipDiagnostics>.Ok(new IfeoOwnershipDiagnostics { ConfigUsable = false })));

        Assert.True(unusable.Has(LogLevel.Warning, "selfcheck[IFEO 归属]：配置不可读，未按当前配置逐项归类"),
            string.Join(" | ", unusable.Entries));
        Assert.DoesNotContain(unusable.Entries, entry => entry.Message.Contains("配置中没有游戏条目", StringComparison.Ordinal));

        var empty = Log(FakeWorkerUseCases.HealthySelfCheck(ifeoOwnership:
            DiagnosticsSection<IfeoOwnershipDiagnostics>.Ok(new IfeoOwnershipDiagnostics { ConfigUsable = true })));

        Assert.True(empty.Has(LogLevel.Information, "selfcheck[IFEO 归属]：配置中没有游戏条目"),
            string.Join(" | ", empty.Entries));
    }

    [Fact]
    public void Log_UnusableSettings_ReportsPausedSourceAndFallbackDetails()
    {
        var logger = Log(FakeWorkerUseCases.HealthySelfCheck(settings:
            DiagnosticsSection<SettingsDiagnostics>.Ok(
                new SettingsDiagnostics(SettingsSource.LastKnownGood, "注入的回退原因", ["注入的逐项警告"], 0, 0)
                {
                    Outcome = SettingsLoadOutcome.Transient,
                })));

        Assert.True(logger.Has(LogLevel.Information, "selfcheck[配置]：来源 上次读取成功的配置（游戏 0 项，反作弊 0 项）"),
            string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Warning, "selfcheck[配置]：配置读取失败，自动优化已暂停（未按配置执行任何系统写入）"),
            string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Warning, "selfcheck[配置]：回退原因：注入的回退原因"),
            string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Warning, "selfcheck[配置]：警告：注入的逐项警告"),
            string.Join(" | ", logger.Entries));
    }
}
