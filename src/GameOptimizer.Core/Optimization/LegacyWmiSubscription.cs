namespace GameOptimizer.Core.Optimization;

/// <summary>与旧订阅消费者绑定的筛选器信息（名称 + WQL 查询）。</summary>
public sealed record LegacyWmiFilterInfo(string Name, string? Query);

/// <summary>
/// 指向旧 PowerShell 脚本的订阅记录：CommandLineEventConsumer 的名称与命令行，
/// 以及通过绑定关联的筛选器。归属判定（P4）：消费者命令行引用
/// KnownIdentifiers.LegacyPowerShellScriptName 即视为本工具创建的旧订阅，名称不限。
/// </summary>
public sealed record LegacyWmiSubscriptionInfo(
    string ConsumerName,
    string ConsumerCommandLine,
    IReadOnlyList<LegacyWmiFilterInfo> Filters);

/// <summary>扫描 root\subscription 中引用旧脚本的订阅（只读）。实现位于 GameOptimizer.Windows。</summary>
public interface ILegacyWmiSubscriptionFinder
{
    /// <summary>
    /// 返回 CommandLineTemplate 引用指定脚本文件名的消费者及其关联筛选器
    /// （名称不限：同时覆盖稳定命名的旧订阅与非稳定命名的散落副本）。
    /// </summary>
    IReadOnlyList<LegacyWmiSubscriptionInfo> FindReferencing(string scriptFileName);
}

/// <summary>精确移除旧订阅记录（仅处理经命令行确认归属本工具的对象）。实现位于 GameOptimizer.Windows。</summary>
public interface ILegacyWmiSubscriptionRemover
{
    /// <summary>
    /// 按记录精确移除：先删引用该消费者 __RELPATH 的绑定，再删消费者本身；
    /// 记录中的筛选器仅在已无任何绑定引用时一并删除（不误删共享筛选器）。
    /// 幂等：消费者本就不存在视为成功。
    /// </summary>
    WmiOperationResult Remove(LegacyWmiSubscriptionInfo subscription);
}
