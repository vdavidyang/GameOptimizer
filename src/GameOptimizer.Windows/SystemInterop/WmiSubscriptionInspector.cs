using System.Management;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// WMI 永久事件订阅检查器（root\subscription）。
/// 判定语义沿用旧版实现的完整组合判定（P1 定稿）：filter、consumer、
/// binding（binding 同时精确引用两者的 __RELPATH）三要素缺一不可。
/// </summary>
public sealed class WmiSubscriptionInspector : IWmiSubscriptionInspector
{
    public WmiSubscriptionState Inspect(string filterName, string consumerName)
    {
        try
        {
            return InspectCore(filterName, consumerName);
        }
        catch (Exception ex)
        {
            // WMI 服务不可用 / 访问被拒等场景必须折算为"查询失败"结果而不是异常逃逸：
            // 迁移用例按 QuerySucceeded=false 走"如实失败、旧订阅原样保留"分支并写入日志。
            return WmiSubscriptionState.Failed(filterName, consumerName, ex.Message);
        }
    }

    private static WmiSubscriptionState InspectCore(string filterName, string consumerName)
    {
        var scope = WmiNamespaces.OpenSubscription();

        var filter = GetSingleInstance(scope, WmiClasses.EventFilter, filterName);
        var consumer = GetSingleInstance(scope, WmiClasses.CommandLineEventConsumer, consumerName);
        try
        {
            if (filter is null || consumer is null)
            {
                return new WmiSubscriptionState
                {
                    FilterName = filterName,
                    ConsumerName = consumerName,
                    FilterExists = filter is not null,
                    ConsumerExists = consumer is not null,
                    BindingExists = false,
                    FilterQuery = filter is not null ? filter.GetPropertyValue("Query") as string : null,
                    ConsumerCommandLine = consumer is not null ? consumer.GetPropertyValue("CommandLineTemplate") as string : null,
                };
            }

            var bindingExists = BindingExists(scope, filter.GetPropertyValue("__RELPATH") as string, consumer.GetPropertyValue("__RELPATH") as string);

            return new WmiSubscriptionState
            {
                FilterName = filterName,
                ConsumerName = consumerName,
                FilterExists = true,
                ConsumerExists = true,
                BindingExists = bindingExists,
                FilterQuery = filter.GetPropertyValue("Query") as string,
                ConsumerCommandLine = consumer.GetPropertyValue("CommandLineTemplate") as string,
            };
        }
        finally
        {
            // GetSingleInstance 返回的实例归调用方释放（RES-01）。
            filter?.Dispose();
            consumer?.Dispose();
        }
    }

    /// <summary>返回首个命中实例（Name 唯一；多命中只取第一个，沿用旧版实现行为）。结果集合在此释放；返回的实例由调用方 Dispose。</summary>
    internal static ManagementBaseObject? GetSingleInstance(ManagementScope scope, string className, string name)
    {
        // 名称来自本工具常量，但仍按 P1 纪律做 WQL 单引号转义，防御性一致。
        var escaped = name.Replace("'", "''", StringComparison.Ordinal);
        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM {className} WHERE Name = '{escaped}'"));
        using var results = searcher.Get();
        foreach (var instance in results)
        {
            return instance;
        }

        return null;
    }

    internal static bool BindingExists(ManagementScope scope, string? filterRelPath, string? consumerRelPath)
    {
        if (string.IsNullOrEmpty(filterRelPath) || string.IsNullOrEmpty(consumerRelPath))
        {
            return false;
        }

        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM {WmiClasses.FilterToConsumerBinding}"));
        using var results = searcher.Get();
        foreach (var binding in results)
        {
            using (binding)
            {
                var filterRef = binding.GetPropertyValue("Filter") as string;
                var consumerRef = binding.GetPropertyValue("Consumer") as string;
                var filterMatch = filterRef is not null && filterRef.EndsWith(filterRelPath, StringComparison.OrdinalIgnoreCase);
                var consumerMatch = consumerRef is not null && consumerRef.EndsWith(consumerRelPath, StringComparison.OrdinalIgnoreCase);
                if (filterMatch && consumerMatch)
                {
                    return true;
                }
            }
        }

        return false;
    }
}

internal static class WmiNamespaces
{
    public const string Subscription = @"root\subscription";
    public const string CimV2 = @"root\cimv2";

    /// <summary>
    /// 单次 WMI 操作的等待上限（LIFECYCLE-01）：WMI 服务停止、提供程序挂起时不允许无限等待 ——
    /// 那会把启动核对与安装器命令一起卡死。超时由各调用点的既有异常处理如实报告。
    /// </summary>
    public static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(30);

    /// <summary>订阅命名空间的统一打开方式（所有 WMI 入口都必须带超时，不各自 new ManagementScope）。</summary>
    public static ManagementScope OpenSubscription()
    {
        var scope = new ManagementScope(Subscription);
        scope.Options.Timeout = OperationTimeout;
        return scope;
    }

    /// <summary>
    /// cimv2 命名空间的统一打开方式（RES-02）：与订阅命名空间共用同一操作超时。
    /// 逻辑核心数读取位于反作弊优化回调热路径，不得绕过本工厂自行打开无界 scope。
    /// </summary>
    public static ManagementScope OpenCimV2()
    {
        var scope = new ManagementScope(CimV2);
        scope.Options.Timeout = OperationTimeout;
        return scope;
    }
}

internal static class WmiClasses
{
    public const string EventFilter = "__EventFilter";
    public const string CommandLineEventConsumer = "CommandLineEventConsumer";
    public const string FilterToConsumerBinding = "__FilterToConsumerBinding";
}
