namespace GameOptimizer.Worker;

/// <summary>
/// Worker 命令名与开关的字面量（字节级冻结）：WMI 消费者与 NSIS 安装器按这些字面量调用 Worker，
/// 命令路由与快照命令处理器共用同一来源，避免两处各写一份字符串。
/// </summary>
internal static class WorkerCommands
{
    public const string Version = "--version";
    public const string SelfCheck = "selfcheck";
    public const string MigrateWmi = "migrate-wmi";
    public const string Uninstall = "uninstall";
    public const string ExportState = "export-state";
    public const string RestoreState = "restore-state";
    public const string VerifyState = "verify-state";
    public const string Broker = "broker";
    public const string Status = "status";
    public const string Diagnose = "diagnose";
    public const string Reconcile = "reconcile";
    public const string JsonFlag = "--json";
    public const string FlagDryRun = "--dry-run";
    public const string FlagIncludeForeign = "--include-foreign";
}
