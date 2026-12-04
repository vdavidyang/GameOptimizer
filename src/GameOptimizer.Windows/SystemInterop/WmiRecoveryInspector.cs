using System.Management;
using GameOptimizer.Core.Optimization;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// WMI / Worker 恢复中心的只读证据适配器（FEAT-38）。枚举事务临时对象和所有绑定，
/// 用精确 __RELPATH 判定悬空端点；不删除对象、不修改订阅。
/// </summary>
public sealed class WmiRecoveryInspector : IWmiRecoveryInspector
{
    public WmiRecoveryEvidence Inspect()
    {
        try
        {
            var scope = WmiNamespaces.OpenSubscription();
            var filters = ReadObjects(scope, WmiClasses.EventFilter);
            var consumers = ReadObjects(scope, WmiClasses.CommandLineEventConsumer);
            var filterPaths = filters.Select(item => item.RelPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var consumerPaths = consumers.Select(item => item.RelPath).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var staging = filters
                .Where(item => item.Name.EndsWith(WmiSubscriptionTransaction.StagingSuffix, StringComparison.Ordinal))
                .Select(item => new WmiRecoveryResidue("filter", item.Name))
                .Concat(consumers
                    .Where(item => item.Name.EndsWith(WmiSubscriptionTransaction.StagingSuffix, StringComparison.Ordinal))
                    .Select(item => new WmiRecoveryResidue("consumer", item.Name)))
                .OrderBy(item => item.Kind, StringComparer.Ordinal)
                .ThenBy(item => item.Name, StringComparer.Ordinal)
                .ToList();

            var dangling = new List<WmiDanglingBinding>();
            foreach (var binding in WmiSubscriptionBindings.List(scope))
            {
                var filterExists = filterPaths.Any(path => WmiSubscriptionBindings.References(binding.Filter, path));
                var consumerExists = consumerPaths.Any(path => WmiSubscriptionBindings.References(binding.Consumer, path));
                if (!filterExists || !consumerExists)
                {
                    dangling.Add(new WmiDanglingBinding(
                        binding.Filter ?? "（缺少 Filter 引用）",
                        binding.Consumer ?? "（缺少 Consumer 引用）"));
                }
            }

            return new WmiRecoveryEvidence(true, staging, dangling);
        }
        catch (Exception ex)
        {
            return WmiRecoveryEvidence.Failed(ex.Message);
        }
    }

    private static IReadOnlyList<WmiObjectReference> ReadObjects(ManagementScope scope, string className)
    {
        using var searcher = new ManagementObjectSearcher(
            scope,
            new ObjectQuery($"SELECT Name, __RELPATH FROM {className}"),
            WmiNamespaces.NewEnumerationOptions());
        using var results = searcher.Get();
        var objects = new List<WmiObjectReference>();
        foreach (var item in results.Cast<ManagementBaseObject>())
        {
            using (item)
            {
                var name = item.GetPropertyValue("Name") as string;
                var relPath = item.GetPropertyValue("__RELPATH") as string;
                if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(relPath))
                {
                    objects.Add(new WmiObjectReference(name, relPath));
                }
            }
        }

        return objects;
    }

    private sealed record WmiObjectReference(string Name, string RelPath);
}
