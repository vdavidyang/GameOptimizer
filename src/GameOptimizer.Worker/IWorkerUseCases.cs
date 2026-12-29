using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Broker;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Worker;

/// <summary>
/// 命令路由的可替换接缝（WORKER-01）。真实实现 <see cref="WorkerUseCases"/> 负责装配 Core 用例与
/// Windows 适配器；接缝只返回结果对象，日志与退出码折算留在 <see cref="CommandRouter"/>，
/// 使命令 × 分支的退出码矩阵（含快照命令的参数形态）可在测试中用假接缝锁定。
/// </summary>
internal interface IWorkerUseCases
{
    /// <summary>Worker 可执行文件绝对路径（<see cref="Environment.ProcessPath"/>；空表示无法确定）。</summary>
    string? WorkerPath { get; }

    /// <summary>加载机器级配置（回退与逐项警告由路由方如实记录）。</summary>
    SettingsLoadResult LoadSettings();

    /// <summary>反作弊进程即时优化。</summary>
    RuntimeOptimizationResult OptimizeAntiCheat(IReadOnlyList<AntiCheatDefinition> targets);

    /// <summary>游戏进程 CPU 相关性即时优化。</summary>
    RuntimeOptimizationResult OptimizeGameAffinity(IReadOnlyList<GameDefinition> games);

    /// <summary>已配置游戏进程全部退出时还原游戏电源计划（FEAT-08；零写入跳过也走本接缝）。</summary>
    GameExitPowerPlanResult RestorePowerPlanOnGameExit(IReadOnlyList<GameDefinition> games);

    /// <summary>游戏进程启动时自动激活游戏电源计划（FEAT-13；零写入跳过也走本接缝）。</summary>
    GameLaunchPowerPlanResult ActivatePowerPlanOnGameLaunch();

    /// <summary>旧 PowerShell 订阅 → Worker 回调迁移。</summary>
    WmiMigrationResult MigrateWmi(string workerPath);

    /// <summary>卸载清理（订阅 / IFEO / 电源计划）。</summary>
    UninstallResult Uninstall();

    /// <summary>只读自检诊断报告（FEAT-04）：聚合 WMI 订阅 / IFEO 备份 / 电源计划 / Worker 可达性 / 数据目录 ACL / 配置来源。</summary>
    DiagnosticsReport SelfCheck();

    /// <summary>只读状态汇总（FEAT-43 JSON CLI）；不执行任何系统写入。</summary>
    OptimizerStatus GetStatus();

    /// <summary>只读状态汇总，不迁移或备份 games.json（用于 dry-run JSON CLI）。</summary>
    OptimizerStatus GetStatusReadOnly() => GetStatus();

    /// <summary>捕获系统状态快照并写入文件（FEAT-06；path 为空时写入数据目录 snapshots 下的默认路径）。</summary>
    StateSnapshotExportResult ExportState(string? path);

    /// <summary>按快照文件恢复系统状态（FEAT-06；dry-run 只产出计划不写系统）。</summary>
    StateSnapshotRestoreOutcome RestoreState(string path, StateRestoreOptions options);

    /// <summary>把现网状态与快照文件只读比对（FEAT-06）。</summary>
    StateSnapshotVerifyOutcome VerifyState(string path);

    /// <summary>Broker 代表 UI 应用一个 IFEO 优先级请求（FEAT-41）。</summary>
    BrokerResponse ApplyBrokerIfeoPriority(BrokerRequest request);
}
