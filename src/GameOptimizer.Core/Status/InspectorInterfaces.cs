using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Status;

/// <summary>检查 WMI 永久事件订阅的完整组合（filter + consumer + binding）。实现位于 GameOptimizer.Windows。</summary>
public interface IWmiSubscriptionInspector
{
    WmiSubscriptionState Inspect(string filterName, string consumerName);
}

/// <summary>查询本工具电源计划的存在性与活动状态。实现位于 GameOptimizer.Windows。</summary>
public interface IPowerPlanInspector
{
    PowerPlanStatus GetStatus();
}

/// <summary>查询进程的 IFEO 优先级现网事实（两值存在性 / 实际值 / 本工具备份存在性）。实现位于 GameOptimizer.Windows；所有权归类（Owned / Drift / Foreign / Missing）由 Core 用例按当前配置比对（IFEO-01）。</summary>
public interface IProcessPriorityInspector
{
    GamePriorityStatus GetPriorityState(string processName);
}
