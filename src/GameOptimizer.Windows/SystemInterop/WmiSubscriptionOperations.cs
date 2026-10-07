using System.Management;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// WMI 订阅原始操作面（创建 / 查询 / 精确移除，自身无同步保护）。
/// 线程安全由 <see cref="WmiSubscriptionManager"/> 的单入口串行化保证（CONC-01）：
/// 本类型只应在该门闩内被调用，且实现不回环进入门闩（无重入路径）。
/// 创建/移除语义沿用旧版实现的所有权语义（P1 定稿）：
/// - 创建：先按精确名称清理本工具旧订阅 → 建 filter → 建 consumer（失败回滚 filter）→
///   建 binding（失败时仅当已存在精确引用本工具两者的绑定时视为幂等，否则重试一次，再失败回滚全部）→
///   三要素组合验证；
/// - 移除：只删除精确 Name 命中的对象及精确引用其 __RELPATH 的绑定（先绑定后对象），
///   不清理其他订阅或归属不可判定的悬空绑定；幂等（本就不存在也返回成功）。
/// 回调命令行与工作目录由调用方提供（P4 起为 Worker 绝对路径与其安装目录）。
/// </summary>
internal interface IWmiSubscriptionOperations
{
    WmiSubscriptionState Inspect(string filterName, string consumerName);

    WmiOperationResult Create(WmiSubscriptionRequest request);

    WmiOperationResult Remove(string filterName, string consumerName);
}

/// <summary><see cref="IWmiSubscriptionOperations"/> 的真实 WMI 实现（internal，测试经管理器接缝替换）。</summary>
internal sealed class WmiSubscriptionOperations : IWmiSubscriptionOperations
{
    private readonly WmiSubscriptionInspector _inspector = new();

    public WmiSubscriptionState Inspect(string filterName, string consumerName) =>
        _inspector.Inspect(filterName, consumerName);

    public WmiOperationResult Create(WmiSubscriptionRequest request)
    {
        var scope = new ManagementScope(WmiNamespaces.Subscription);

        // 先清理旧订阅（仅本工具精确名称的对象与引用），避免冲突。
        DeleteByName(scope, request.FilterName, request.ConsumerName);

        ManagementObject? filter = null;
        ManagementObject? consumer = null;
        try
        {
            filter = CreateFilter(scope, request);
        }
        catch (Exception ex)
        {
            return WmiOperationResult.Fail($"创建筛选器失败：{ex.Message}");
        }

        try
        {
            consumer = CreateConsumer(scope, request);
        }
        catch (Exception ex)
        {
            DeleteObject(scope, WmiClasses.EventFilter, request.FilterName);
            return WmiOperationResult.Fail($"创建消费者失败（已回滚筛选器）：{ex.Message}");
        }

        try
        {
            CreateBinding(scope, filter, consumer);
        }
        catch (Exception)
        {
            // 仅当已存在同时精确引用本工具 filter 与 consumer 的绑定时视为幂等成功；其余冲突不模糊清理。
            if (!_inspector.Inspect(request.FilterName, request.ConsumerName).BindingExists)
            {
                try
                {
                    CreateBinding(scope, filter, consumer);
                }
                catch (Exception retryEx)
                {
                    DeleteObject(scope, WmiClasses.EventFilter, request.FilterName);
                    DeleteObject(scope, WmiClasses.CommandLineEventConsumer, request.ConsumerName);
                    return WmiOperationResult.Fail($"创建绑定失败（已回滚筛选器和消费者）：{retryEx.Message}");
                }
            }
        }

        var verified = _inspector.Inspect(request.FilterName, request.ConsumerName);
        return verified.IsComplete
            ? WmiOperationResult.Ok
            : WmiOperationResult.Fail(
                $"订阅创建验证失败：filter={verified.FilterExists}，consumer={verified.ConsumerExists}，binding={verified.BindingExists}");
    }

    public WmiOperationResult Remove(string filterName, string consumerName)
    {
        try
        {
            var scope = new ManagementScope(WmiNamespaces.Subscription);
            DeleteByName(scope, filterName, consumerName);

            var left = _inspector.Inspect(filterName, consumerName);
            return !left.FilterExists && !left.ConsumerExists
                ? WmiOperationResult.Ok
                : WmiOperationResult.Fail($"移除后仍残留对象：filter={left.FilterExists}，consumer={left.ConsumerExists}");
        }
        catch (Exception ex)
        {
            return WmiOperationResult.Fail($"移除订阅失败：{ex.Message}");
        }
    }

    /// <summary>删除绑定 → filter → consumer；绑定仅按 __RELPATH 后缀精确引用匹配（P1 纪律）。</summary>
    private static void DeleteByName(ManagementScope scope, string filterName, string consumerName)
    {
        var filter = (ManagementObject?)WmiSubscriptionInspector.GetSingleInstance(scope, WmiClasses.EventFilter, filterName);
        var consumer = (ManagementObject?)WmiSubscriptionInspector.GetSingleInstance(scope, WmiClasses.CommandLineEventConsumer, consumerName);
        if (filter is null && consumer is null)
        {
            return;
        }

        var filterRelPath = filter?.GetPropertyValue("__RELPATH") as string;
        var consumerRelPath = consumer?.GetPropertyValue("__RELPATH") as string;
        DeleteReferencingBindings(scope, filterRelPath, consumerRelPath);

        if (filter is not null)
        {
            TryDelete(filter);
        }

        if (consumer is not null)
        {
            TryDelete(consumer);
        }
    }

    /// <summary>删除精确引用给定 filter/consumer __RELPATH 的绑定（供旧订阅清理复用；P1 纪律：不用子串通配）。</summary>
    internal static void DeleteReferencingBindings(ManagementScope scope, string? filterRelPath, string? consumerRelPath)
    {
        if (string.IsNullOrEmpty(filterRelPath) && string.IsNullOrEmpty(consumerRelPath))
        {
            return;
        }

        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM {WmiClasses.FilterToConsumerBinding}"));
        foreach (var binding in searcher.Get().Cast<ManagementObject>().ToList())
        {
            var filterRef = binding.GetPropertyValue("Filter") as string;
            var consumerRef = binding.GetPropertyValue("Consumer") as string;
            var filterMatch = filterRelPath is not null && filterRef is not null
                && filterRef.EndsWith(filterRelPath, StringComparison.OrdinalIgnoreCase);
            var consumerMatch = consumerRelPath is not null && consumerRef is not null
                && consumerRef.EndsWith(consumerRelPath, StringComparison.OrdinalIgnoreCase);
            if (filterMatch || consumerMatch)
            {
                TryDelete(binding);
            }
        }
    }

    private static ManagementObject CreateFilter(ManagementScope scope, WmiSubscriptionRequest request)
    {
        var filterClass = new ManagementClass(scope, new ManagementPath(WmiClasses.EventFilter), null);
        var filter = (ManagementObject)filterClass.CreateInstance();
        filter["Name"] = request.FilterName;
        filter["EventNamespace"] = @"root\cimv2";
        filter["QueryLanguage"] = "WQL";
        filter["Query"] = request.Query;
        filter.Put();
        return filter;
    }

    private static ManagementObject CreateConsumer(ManagementScope scope, WmiSubscriptionRequest request)
    {
        var consumerClass = new ManagementClass(scope, new ManagementPath(WmiClasses.CommandLineEventConsumer), null);
        var consumer = (ManagementObject)consumerClass.CreateInstance();
        consumer["Name"] = request.ConsumerName;
        consumer["CommandLineTemplate"] = request.ConsumerCommandLineTemplate;
        if (!string.IsNullOrEmpty(request.WorkingDirectory))
        {
            // 明确的工作目录（Worker 安装目录），回调不依赖 PATH 或用户环境变量（P4）。
            consumer["WorkingDirectory"] = request.WorkingDirectory;
        }

        consumer.Put();
        return consumer;
    }

    private static void CreateBinding(ManagementScope scope, ManagementObject filter, ManagementObject consumer)
    {
        var bindingClass = new ManagementClass(scope, new ManagementPath(WmiClasses.FilterToConsumerBinding), null);
        var binding = bindingClass.CreateInstance();
        binding["Filter"] = filter.Path;
        binding["Consumer"] = consumer.Path;
        binding.Put();
    }

    private static void DeleteObject(ManagementScope scope, string className, string name)
    {
        var instance = (ManagementObject?)WmiSubscriptionInspector.GetSingleInstance(scope, className, name);
        if (instance is not null)
        {
            TryDelete(instance);
        }
    }

    internal static void TryDelete(ManagementObject instance)
    {
        try
        {
            instance.Delete();
        }
        catch (Exception)
        {
            // 删除失败由最终验证兜底报告（验证不过则整体失败），不在逐对象删除处中断流程。
        }
    }
}
