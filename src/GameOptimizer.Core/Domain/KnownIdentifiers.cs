namespace GameOptimizer.Core.Domain;

/// <summary>
/// 本工具拥有的系统对象标识（WMI 订阅的 filter/consumer 名称与游戏电源计划名称）。
/// WMI 名称与旧版 PowerShell 实现保持字面一致，升级迁移靠它们定位既有对象；
/// 电源方案按固定 GUID 识别，显示名称只用于创建 / 改回名称 / 同名冲突提示。
/// </summary>
public static class KnownIdentifiers
{
    /// <summary>反作弊进程自动优化：__EventFilter 名称。</summary>
    public const string AntiCheatWmiFilterName = "SGuardProcessCreated";

    /// <summary>反作弊进程自动优化：CommandLineEventConsumer 名称。</summary>
    public const string AntiCheatWmiConsumerName = "SGuardOptimizerConsumer";

    /// <summary>游戏进程 CPU 相关性：__EventFilter 名称。</summary>
    public const string GameAffinityWmiFilterName = "GameProcessCreated";

    /// <summary>游戏进程 CPU 相关性：CommandLineEventConsumer 名称。</summary>
    public const string GameAffinityWmiConsumerName = "GameAffinityOptimizerConsumer";

    /// <summary>游戏退出还原电源计划（FEAT-08）：__EventFilter 名称。</summary>
    public const string GameExitWmiFilterName = "GameProcessExited";

    /// <summary>游戏退出还原电源计划（FEAT-08）：CommandLineEventConsumer 名称。</summary>
    public const string GameExitWmiConsumerName = "GameExitPowerPlanRestoreConsumer";

    /// <summary>游戏启动自动激活电源计划（FEAT-13）：__EventFilter 名称。</summary>
    public const string GameLaunchWmiFilterName = "GameProcessLaunched";

    /// <summary>游戏启动自动激活电源计划（FEAT-13）：CommandLineEventConsumer 名称。</summary>
    public const string GameLaunchWmiConsumerName = "GameLaunchPowerPlanConsumer";

    /// <summary>
    /// 游戏专用电源计划的标准显示名称：**只用于创建 / 改回标准名称 / 同名冲突提示**。
    /// 方案识别一律按 <see cref="GamePowerPlanGuid"/>（PWR-01）—— 用户改名或系统语言变化不能让本工具方案"消失"。
    /// </summary>
    public const string PowerPlanName = "鱼腥味的游戏专用电源计划";

    /// <summary>Windows 内置"高性能"电源方案固定 GUID（跨语言环境可用的复制模板）。</summary>
    public const string HighPerformancePlanTemplateGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    /// <summary>
    /// 游戏专用电源计划的固定 GUID（duplicatescheme 的目标，沿用旧版实现）：方案所有权与识别判据。
    /// 创建后 <c>/duplicatescheme</c> 若未返回该 GUID，说明这份方案无法被后续识别 / 删除，需要补偿删除。
    /// </summary>
    public const string GamePowerPlanGuid = "af527407-532b-4391-90c8-5e943dd66c90";

    /// <summary>Windows 内置"平衡"方案固定 GUID（记录的原活动方案不可恢复时的兜底）。</summary>
    public const string BalancedPowerPlanGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";

    /// <summary>旧 旧版实现入口脚本文件名（P4 迁移识别依据：订阅消费者命令行引用此脚本即视为旧订阅）。</summary>
    public const string LegacyPowerShellScriptName = "SetAntiCheatOptimizer.ps1";

    /// <summary>Worker 回调命令：反作弊进程即时优化（对齐旧版 -Silent 回调）。</summary>
    public const string WorkerCommandOptimizeAntiCheat = "optimize-anticheat";

    /// <summary>Worker 回调命令：游戏进程 CPU 相关性优化（对齐旧版 -GameAffinity -Silent 回调）。</summary>
    public const string WorkerCommandOptimizeGameAffinity = "optimize-game-affinity";

    /// <summary>Worker 回调命令：已配置游戏进程全部退出时还原游戏电源计划（FEAT-08）。</summary>
    public const string WorkerCommandRestorePowerPlan = "restore-power-plan";

    /// <summary>Worker 回调命令：游戏进程启动时自动激活游戏电源计划（FEAT-13）。</summary>
    public const string WorkerCommandActivatePowerPlan = "activate-power-plan";

    /// <summary>
    /// Worker 维护命令：只读系统体检（FEAT-29）。Worker 工程 <c>WorkerCommands.SelfCheck</c> 是
    /// 同一字面值 —— 演练（FEAT-33）经独立进程启动 Worker 时引用本常量，Worker.Tests 锁定两者相等。
    /// </summary>
    public const string WorkerCommandSelfCheck = "selfcheck";

    /// <summary>
    /// 优化事件记录里的操作名：IFEO 漂移自愈（FEAT-32）。**不是 Worker 回调命令** ——
    /// 它由 App 的启动维护写入（Worker 无此入口，避免回调写放大），借用同一份记录与字段格式；
    /// 两条电源计划回调同样不是进程优化，记录的"操作"位因此比回调命令集更宽。
    /// </summary>
    public const string OptimizationEventOperationIfeoDriftRepair = "ifeo-drift-repair";

    /// <summary>
    /// 部署体检自检演练（FEAT-33）：临时订阅的 <c>__EventFilter</c> 名称。演练专用 —— 创建后即验证、
    /// 结束按精确名删除并核实零残留，从不作为生产订阅使用。
    /// </summary>
    public const string DeploymentDrillWmiFilterName = "GameOptimizerDeploymentDrillFilter";

    /// <summary>部署体检自检演练（FEAT-33）：临时 <c>CommandLineEventConsumer</c> 名称（同上，演练结束精确删除）。</summary>
    public const string DeploymentDrillWmiConsumerName = "GameOptimizerDeploymentDrillConsumer";

    /// <summary>
    /// 部署体检自检演练（FEAT-33）的合成进程名：没有任何真实进程会叫这个名字，演练订阅的
    /// WQL 因此**永不触发**（演练是"WMI 接受 + Worker 可执行 + 清理零残留"的受控验收，
    /// 不等待真实事件，也不优化任何真实进程）。
    /// </summary>
    public const string DeploymentDrillTargetProcessName = "GameOptimizerDrillTarget.exe";

    /// <summary>
    /// App 单实例互斥量（LIFECYCLE-01）：<c>Global\</c> 命名空间，同一台机器上只允许一个交互式实例。
    /// 两个实例会各自保存同一份 <c>games.json</c>、各跑一次启动核对并并发写同一批 WMI 订阅，
    /// 因此互斥在进程入口处就要建立（UI 侧不做"第二个实例"的降级形态）。
    /// </summary>
    public const string AppSingleInstanceMutexName = @"Global\GameOptimizer.App";

    /// <summary>
    /// 机器级系统状态写入的跨进程互斥量（LIFECYCLE-01）：App、Worker（Session 0 回调与安装器调用的
    /// <c>migrate-wmi</c> / <c>uninstall</c>）共用同一个名字，串行化 WMI 订阅这类多步写入。
    /// 名字含 <c>Global\</c> 而非 <c>Local\</c>：Session 0 的 Worker 与交互式会话不在同一个命名空间。
    /// </summary>
    public const string SystemStateMutexName = @"Global\GameOptimizer.SystemState";
}
