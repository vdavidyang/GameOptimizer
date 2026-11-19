using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 游戏相关性订阅与当前配置的核对用例（P5；MIG-01 定案核对语义）：订阅开启时把实际 WQL 和
/// 回调命令行同当前游戏列表生成的期望值比对 —— 一致则不做任何写入，漂移才幂等重建。
/// 供 GUI 在保存游戏列表后调用，也可在 App 启动时按最终配置核对收敛
/// （安装期 migrate-wmi 是安全门迁移，查询或基于内置默认）。
/// 未开启时不做任何修改。与 <see cref="AntiCheatSubscriptionRefresher"/> 对称。
/// <para>WMI-02 定案：现网状态按 Absent / Partial / Complete / Foreign 分派 —— 结构不完整按当前配置补齐
/// 并报告，内容漂移按当前配置重建，游戏列表为空时禁用订阅（不再留下监控已删除条目的陈旧 WQL）。</para>
/// MAINT-06：两处 <c>RefreshIfEnabled</c> 的实现单点在
/// <see cref="DescriptorSubscriptionRefresher{TTarget}"/>，本类只承载公共签名与描述符接线。
/// </summary>
public sealed class GameAffinitySubscriptionRefresher
{
    private readonly DescriptorSubscriptionRefresher<Domain.GameDefinition> _core;

    public GameAffinitySubscriptionRefresher(
        IWmiSubscriptionManager manager,
        BaselineSnapshotGuard? baselineGuard = null,
        IWmiForeignSubscriptionPreferences? foreignPolicy = null) =>
        _core = new(manager, baselineGuard, GameAffinitySubscriptionService.Descriptor, foreignPolicy);

    /// <summary>
    /// 以加载结果驱动核对（CFG-01）：只有 <see cref="SettingsLoadResult.CanApplyToSystem"/> 为真时才按列表比对；
    /// 配置存在但读不到 / 损坏时如实失败并保持现网订阅原样 —— 改用内置默认列表重建会静默改写 WQL。
    /// <paramref name="respectForeignPolicy"/>（FEAT-21，默认真）：核对尊重"Foreign 只报告"策略；
    /// 手工修复（FEAT-05）显式传 false 旁路。
    /// </summary>
    public WmiSubscriptionRefreshResult RefreshIfEnabled(
        SettingsLoadResult load, WorkerCallbackCommand callback, bool respectForeignPolicy = true) =>
        _core.RefreshIfEnabled(load, callback, respectForeignPolicy);

    /// <summary>
    /// 订阅开启时与当前游戏列表核对：一致零写入、结构不完整补齐、内容漂移重建、列表为空禁用；
    /// 未开启时保持现状（没有订阅可刷新）；查询失败时如实报告失败。
    /// 调用方传入的列表必须是权威配置（保存 / 导入后的内存列表，或可应用的系统配置读取结果）。
    /// </summary>
    public WmiSubscriptionRefreshResult RefreshIfEnabled(
        IReadOnlyList<Domain.GameDefinition> games, WorkerCallbackCommand callback, bool respectForeignPolicy = true) =>
        _core.RefreshIfEnabled(games, callback, respectForeignPolicy);
}
