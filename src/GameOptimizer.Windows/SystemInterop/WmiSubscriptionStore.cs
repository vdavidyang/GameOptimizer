using System.Management;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>__EventFilter 的属性快照（恢复旧订阅时按原值重建，不假设旧值与本次请求一致）。</summary>
internal sealed record WmiFilterDefinition(string Name, string EventNamespace, string QueryLanguage, string Query);

/// <summary>CommandLineEventConsumer 的属性快照（含工作目录：恢复时原样写回，不丢既有语义）。</summary>
internal sealed record WmiConsumerDefinition(string Name, string CommandLineTemplate, string? WorkingDirectory);

/// <summary>
/// 订阅三要素的现网快照。对象不存在时对应属性为 null；<see cref="BindingExists"/> 只描述
/// "存在同时精确引用这两者的绑定"，任一对象缺失时其值不可用于判定。
/// </summary>
internal sealed record WmiSubscriptionSnapshot
{
    public WmiFilterDefinition? Filter { get; init; }

    public WmiConsumerDefinition? Consumer { get; init; }

    public bool BindingExists { get; init; }

    /// <summary>三要素都不存在（无订阅可快照 / 无可恢复内容）。</summary>
    public bool IsEmpty => Filter is null && Consumer is null && !BindingExists;
}

/// <summary>
/// root\subscription 的原始对象操作面（单订阅视角、无编排、无同步保护）。
/// 事务语义（快照 → 预创建校验 → 替换 → 失败恢复）由 <see cref="WmiSubscriptionTransaction"/> 负责，
/// 本接口只回答"现网是什么"与"把要求的对象写下去"，不决定顺序也不回滚。约定：
/// - 读取失败抛异常，由事务折算为结构化失败并保持系统原样 —— 绝不吞成"订阅不存在"；
/// - <see cref="CreateFilter"/> / <see cref="CreateConsumer"/> 按 Name 幂等写入（同名即更新），
///   与 WMI 对键属性相同的实例执行 Put 的语义一致，因此恢复快照可以直接重写而不必先删；
/// - 删除只针对精确名称与精确引用，对象本就不存在时视为成功（幂等）。
/// </summary>
internal interface IWmiSubscriptionStore
{
    WmiSubscriptionSnapshot Read(string filterName, string consumerName);

    void CreateFilter(WmiFilterDefinition filter);

    void CreateConsumer(WmiConsumerDefinition consumer);

    void CreateBinding(string filterName, string consumerName);

    /// <summary>
    /// 按对象删除全部引用：删除精确引用给定 filter / consumer 的 <c>__RELPATH</c> 的全部绑定
    /// （任一对象不存在时按存在的一端匹配；两端都不存在时零操作）。不是"只删这一对"的精确配对删除
    /// —— 配对存在性判定见 <see cref="WmiSubscriptionBindings.Exists"/>（WMI-03 语义命名）。
    /// </summary>
    void DeleteBindingsReferencing(string filterName, string consumerName);

    void DeleteFilter(string filterName);

    void DeleteConsumer(string consumerName);
}

/// <summary>本工具写 WMI 订阅对象时使用的固定属性值（事件命名空间与查询语言不随配置变化）。</summary>
internal static class WmiSubscriptionDefaults
{
    public const string EventNamespace = @"root\cimv2";
    public const string QueryLanguage = "WQL";
}

/// <summary>真实 WMI 实现（internal；事务用例经 <see cref="IWmiSubscriptionStore"/> 接缝替换，不触真实 WMI）。</summary>
internal sealed class WmiSubscriptionStore : IWmiSubscriptionStore
{
    private readonly ManagementScope _scope = WmiNamespaces.OpenSubscription();

    public WmiSubscriptionSnapshot Read(string filterName, string consumerName)
    {
        using var filter = GetInstance(WmiClasses.EventFilter, filterName);
        using var consumer = GetInstance(WmiClasses.CommandLineEventConsumer, consumerName);

        return new WmiSubscriptionSnapshot
        {
            Filter = filter is null
                ? null
                : new WmiFilterDefinition(
                    filterName,
                    ReadProperty(filter, "EventNamespace") ?? string.Empty,
                    ReadProperty(filter, "QueryLanguage") ?? "WQL",
                    ReadProperty(filter, "Query") ?? string.Empty),
            Consumer = consumer is null
                ? null
                : new WmiConsumerDefinition(
                    consumerName,
                    ReadProperty(consumer, "CommandLineTemplate") ?? string.Empty,
                    ReadProperty(consumer, "WorkingDirectory")),
            BindingExists = filter is not null && consumer is not null
                && WmiSubscriptionBindings.Exists(
                    _scope,
                    ReadProperty(filter, "__RELPATH"),
                    ReadProperty(consumer, "__RELPATH")),
        };
    }

    public void CreateFilter(WmiFilterDefinition filter)
    {
        using var filterClass = new ManagementClass(_scope, new ManagementPath(WmiClasses.EventFilter), null);
        using var instance = filterClass.CreateInstance();
        instance["Name"] = filter.Name;
        instance["EventNamespace"] = filter.EventNamespace;
        instance["QueryLanguage"] = filter.QueryLanguage;
        instance["Query"] = filter.Query;
        instance.Put(WmiNamespaces.NewPutOptions());
    }

    public void CreateConsumer(WmiConsumerDefinition consumer)
    {
        using var consumerClass = new ManagementClass(_scope, new ManagementPath(WmiClasses.CommandLineEventConsumer), null);
        using var instance = consumerClass.CreateInstance();
        instance["Name"] = consumer.Name;
        instance["CommandLineTemplate"] = consumer.CommandLineTemplate;
        if (!string.IsNullOrEmpty(consumer.WorkingDirectory))
        {
            // 明确的工作目录（Worker 安装目录），回调不依赖 PATH 或用户环境变量（P4）。
            instance["WorkingDirectory"] = consumer.WorkingDirectory;
        }

        instance.Put(WmiNamespaces.NewPutOptions());
    }

    public void CreateBinding(string filterName, string consumerName)
    {
        using var filter = GetInstance(WmiClasses.EventFilter, filterName)
            ?? throw new InvalidOperationException($"筛选器 {filterName} 不存在，无法建立绑定");
        using var consumer = GetInstance(WmiClasses.CommandLineEventConsumer, consumerName)
            ?? throw new InvalidOperationException($"消费者 {consumerName} 不存在，无法建立绑定");

        using var bindingClass = new ManagementClass(_scope, new ManagementPath(WmiClasses.FilterToConsumerBinding), null);
        using var binding = bindingClass.CreateInstance();
        binding["Filter"] = filter.Path;
        binding["Consumer"] = consumer.Path;
        binding.Put(WmiNamespaces.NewPutOptions());
    }

    public void DeleteBindingsReferencing(string filterName, string consumerName)
    {
        using var filter = GetInstance(WmiClasses.EventFilter, filterName);
        using var consumer = GetInstance(WmiClasses.CommandLineEventConsumer, consumerName);
        WmiSubscriptionBindings.DeleteReferencing(
            _scope,
            ReadProperty(filter, "__RELPATH"),
            ReadProperty(consumer, "__RELPATH"));
    }

    public void DeleteFilter(string filterName) => DeleteInstance(WmiClasses.EventFilter, filterName);

    public void DeleteConsumer(string consumerName) => DeleteInstance(WmiClasses.CommandLineEventConsumer, consumerName);

    private ManagementObject? GetInstance(string className, string name) =>
        (ManagementObject?)WmiSubscriptionInspector.GetSingleInstance(_scope, className, name);

    private void DeleteInstance(string className, string name)
    {
        using var instance = GetInstance(className, name);
        instance?.Delete(WmiNamespaces.NewDeleteOptions());
    }

    private static string? ReadProperty(ManagementBaseObject? instance, string property) =>
        instance?.GetPropertyValue(property) as string;
}
