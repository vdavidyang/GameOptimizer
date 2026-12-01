using System.Management;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// <c>__FilterToConsumerBinding</c> 的唯一查询面（WMI-03）：全量枚举、按 <c>__RELPATH</c> 精确引用匹配
/// 与逐条删除只在本类实现，检查器、适配器与旧订阅清理共用同一份匹配与释放纪律。
/// 匹配口径（P1）：引用串按 <c>__RELPATH</c> 后缀忽略大小写匹配，禁止子串通配 —— 任何"看起来像"的
/// 中段命中都不算引用。
/// 超时与释放：本类不自行创建 scope，调用方必须传入 <see cref="WmiNamespaces.OpenSubscription"/> 打开的
/// 30 秒操作超时 scope；结果集合与逐个绑定实例在返回 / 访问后释放（RES-01）。
/// </summary>
internal static class WmiSubscriptionBindings
{
    /// <summary>一条绑定的两端引用（属性缺失为 null）。</summary>
    internal readonly record struct Reference(string? Filter, string? Consumer);

    /// <summary>全量读出绑定的两端引用；返回纯数据快照，集合与实例均已释放。</summary>
    internal static IReadOnlyList<Reference> List(ManagementScope scope)
    {
        var references = new List<Reference>();
        Scan(scope, (reference, _) =>
        {
            references.Add(reference);
            return true;
        });
        return references;
    }

    /// <summary>是否存在同时精确引用 <paramref name="filterRelPath"/> 与 <paramref name="consumerRelPath"/> 的绑定（三要素组合判定）。</summary>
    internal static bool Exists(ManagementScope scope, string? filterRelPath, string? consumerRelPath)
    {
        if (string.IsNullOrEmpty(filterRelPath) || string.IsNullOrEmpty(consumerRelPath))
        {
            return false;
        }

        var found = false;
        Scan(scope, (binding, _) =>
        {
            found = MatchesPair(binding, filterRelPath, consumerRelPath);
            return !found;
        });
        return found;
    }

    /// <summary>是否存在精确引用给定对象（filter 或 consumer 任一）的绑定；用于"筛选器是否仍被引用"判定。</summary>
    internal static bool HasReference(ManagementScope scope, string? filterRelPath, string? consumerRelPath)
    {
        if (string.IsNullOrEmpty(filterRelPath) && string.IsNullOrEmpty(consumerRelPath))
        {
            return false;
        }

        var found = false;
        Scan(scope, (binding, _) =>
        {
            found = MatchesEither(binding, filterRelPath, consumerRelPath);
            return !found;
        });
        return found;
    }

    /// <summary>
    /// 删除精确引用给定对象（filter 或 consumer 任一）的全部绑定 —— "按对象删除全部引用"语义。
    /// 先全量取出再删除（删除与枚举同一类对象可能使枚举器失效）；单条失败被吞掉，
    /// 由调用方的最终验证兜底（WMI-01 的 Remove 重试后仍残留即报失败）。
    /// </summary>
    internal static void DeleteReferencing(ManagementScope scope, string? filterRelPath, string? consumerRelPath)
    {
        if (string.IsNullOrEmpty(filterRelPath) && string.IsNullOrEmpty(consumerRelPath))
        {
            return;
        }

        Scan(scope, (binding, instance) =>
        {
            if (MatchesEither(binding, filterRelPath, consumerRelPath))
            {
                TryDelete(instance);
            }

            return true;
        });
    }

    /// <summary>逐实例删除的容错包装：失败由调用方的最终验证兜底，不在这里中断清理序列。</summary>
    internal static void TryDelete(ManagementObject instance)
    {
        try
        {
            instance.Delete(WmiNamespaces.NewDeleteOptions());
        }
        catch (Exception)
        {
            // 删除失败不中断流程；是否仍残留由调用方重新读取现网判定。
        }
    }

    /// <summary>引用串是否以 <paramref name="relPath"/> 为后缀（忽略大小写）；两任一为空即不匹配。</summary>
    internal static bool References(string? reference, string? relPath) =>
        reference is not null
        && relPath is not null
        && reference.EndsWith(relPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>绑定是否同时精确引用两端（任一端缺失 / 未提供即 false）。</summary>
    internal static bool MatchesPair(Reference binding, string? filterRelPath, string? consumerRelPath) =>
        !string.IsNullOrEmpty(filterRelPath)
        && !string.IsNullOrEmpty(consumerRelPath)
        && References(binding.Filter, filterRelPath)
        && References(binding.Consumer, consumerRelPath);

    /// <summary>绑定是否精确引用给定对象中的任一（两个引用都未提供即 false；只提供一端时只匹配该端）。</summary>
    internal static bool MatchesEither(Reference binding, string? filterRelPath, string? consumerRelPath) =>
        (!string.IsNullOrEmpty(filterRelPath) || !string.IsNullOrEmpty(consumerRelPath))
        && (References(binding.Filter, filterRelPath) || References(binding.Consumer, consumerRelPath));

    /// <summary>
    /// 唯一的绑定枚举点：逐条读取两端引用并交给 <paramref name="visit"/>；返回 false 提前结束。
    /// 先 <c>ToList</c> 全量取出再访问（删除与枚举同一类 WMI 对象可能使枚举器失效，订阅数量极小）。
    /// </summary>
    private static void Scan(ManagementScope scope, Func<Reference, ManagementObject, bool> visit)
    {
        using var searcher = new ManagementObjectSearcher(
            scope,
            new ObjectQuery($"SELECT * FROM {WmiClasses.FilterToConsumerBinding}"),
            WmiNamespaces.NewEnumerationOptions());
        using var results = searcher.Get();
        foreach (var binding in results.Cast<ManagementObject>().ToList())
        {
            using (binding)
            {
                var reference = new Reference(
                    binding.GetPropertyValue("Filter") as string,
                    binding.GetPropertyValue("Consumer") as string);
                if (!visit(reference, binding))
                {
                    return;
                }
            }
        }
    }
}
