using System.Management;
using GameOptimizer.Core.Optimization;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 旧 PowerShell 订阅的扫描与精确移除（root\subscription，P4）。
/// 归属判定：CommandLineEventConsumer 的 CommandLineTemplate 包含旧脚本文件名（忽略大小写）——
/// 引用本工具旧脚本的订阅即为本工具创建，名称不限（覆盖同名稳定订阅与非同名散落副本）。
/// 全量取出后在内存过滤：命令行含反斜杠路径，WQL LIKE 转义不可靠，且订阅数量极小。
/// 移除纪律（P1）：仅删除精确命中的消费者与精确引用其 __RELPATH 的绑定；
/// 筛选器只在删除后不再被任何绑定引用时才删除（共享筛选器不误删）。
/// </summary>
public sealed class LegacyWmiSubscriptionFinder : ILegacyWmiSubscriptionFinder, ILegacyWmiSubscriptionRemover
{
    public IReadOnlyList<LegacyWmiSubscriptionInfo> FindReferencing(string scriptFileName)
    {
        var scope = new ManagementScope(WmiNamespaces.Subscription);
        var results = new List<LegacyWmiSubscriptionInfo>();

        using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM {WmiClasses.CommandLineEventConsumer}")))
        {
            foreach (var consumer in searcher.Get().Cast<ManagementObject>().ToList())
            {
                var commandLine = consumer.GetPropertyValue("CommandLineTemplate") as string;
                if (commandLine is null || !commandLine.Contains(scriptFileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var relPath = consumer.GetPropertyValue("__RELPATH") as string;
                results.Add(new LegacyWmiSubscriptionInfo(
                    ConsumerName: consumer.GetPropertyValue("Name") as string ?? string.Empty,
                    ConsumerCommandLine: commandLine,
                    Filters: FindBoundFilters(scope, relPath)));
            }
        }

        return results;
    }

    public WmiOperationResult Remove(LegacyWmiSubscriptionInfo subscription)
    {
        try
        {
            var scope = new ManagementScope(WmiNamespaces.Subscription);
            var consumer = (ManagementObject?)WmiSubscriptionInspector.GetSingleInstance(
                scope, WmiClasses.CommandLineEventConsumer, subscription.ConsumerName);
            if (consumer is null)
            {
                return WmiOperationResult.Ok; // 幂等：本就不存在。
            }

            var consumerRelPath = consumer.GetPropertyValue("__RELPATH") as string;
            WmiSubscriptionOperations.DeleteReferencingBindings(scope, null, consumerRelPath);
            WmiSubscriptionOperations.TryDelete(consumer);

            // 与该消费者绑定的筛选器：已无任何绑定引用才删除（保守保留共享筛选器）。
            foreach (var filter in subscription.Filters)
            {
                DeleteFilterIfUnbound(scope, filter.Name);
            }

            var left = (ManagementObject?)WmiSubscriptionInspector.GetSingleInstance(
                scope, WmiClasses.CommandLineEventConsumer, subscription.ConsumerName);
            return left is null
                ? WmiOperationResult.Ok
                : WmiOperationResult.Fail($"移除后仍残留消费者 {subscription.ConsumerName}");
        }
        catch (Exception ex)
        {
            return WmiOperationResult.Fail($"移除旧订阅消费者 {subscription.ConsumerName} 失败：{ex.Message}");
        }
    }

    /// <summary>经绑定关系解析旧消费者关联的筛选器（名称 + WQL），供移除时判断共享与迁移快照使用。</summary>
    private static IReadOnlyList<LegacyWmiFilterInfo> FindBoundFilters(ManagementScope scope, string? consumerRelPath)
    {
        var filters = new List<LegacyWmiFilterInfo>();
        if (string.IsNullOrEmpty(consumerRelPath))
        {
            return filters;
        }

        var allFilters = ListFilters(scope);
        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM {WmiClasses.FilterToConsumerBinding}"));
        foreach (var binding in searcher.Get().Cast<ManagementObject>().ToList())
        {
            var consumerRef = binding.GetPropertyValue("Consumer") as string;
            if (consumerRef is null || !consumerRef.EndsWith(consumerRelPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var filterRef = binding.GetPropertyValue("Filter") as string;
            if (filterRef is null)
            {
                continue;
            }

            var filter = allFilters.FirstOrDefault(f =>
                filterRef.EndsWith(f.RelPath, StringComparison.OrdinalIgnoreCase));
            if (filter is not null)
            {
                filters.Add(new LegacyWmiFilterInfo(filter.Name, filter.Query));
            }
        }

        return filters;
    }

    private static void DeleteFilterIfUnbound(ManagementScope scope, string filterName)
    {
        var filter = (ManagementObject?)WmiSubscriptionInspector.GetSingleInstance(scope, WmiClasses.EventFilter, filterName);
        if (filter is null)
        {
            return;
        }

        var filterRelPath = filter.GetPropertyValue("__RELPATH") as string;
        if (HasBindingReferencing(scope, filterRelPath))
        {
            return; // 仍被其他订阅引用（可能是共享筛选器），保守保留。
        }

        WmiSubscriptionOperations.TryDelete(filter);
    }

    private static bool HasBindingReferencing(ManagementScope scope, string? filterRelPath)
    {
        if (string.IsNullOrEmpty(filterRelPath))
        {
            return false;
        }

        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM {WmiClasses.FilterToConsumerBinding}"));
        foreach (var binding in searcher.Get().Cast<ManagementObject>())
        {
            var filterRef = binding.GetPropertyValue("Filter") as string;
            if (filterRef is not null && filterRef.EndsWith(filterRelPath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private sealed record FilterInstance(string RelPath, string Name, string? Query);

    private static IReadOnlyList<FilterInstance> ListFilters(ManagementScope scope)
    {
        var list = new List<FilterInstance>();
        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM {WmiClasses.EventFilter}"));
        foreach (var instance in searcher.Get().Cast<ManagementObject>().ToList())
        {
            list.Add(new FilterInstance(
                RelPath: instance.GetPropertyValue("__RELPATH") as string ?? string.Empty,
                Name: instance.GetPropertyValue("Name") as string ?? string.Empty,
                Query: instance.GetPropertyValue("Query") as string));
        }

        return list;
    }
}
