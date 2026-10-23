using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// WMI-02 定案的完整度模型：把"三要素一个个布尔值"折成 Absent / Partial / Complete / Foreign / Unknown，
/// 并区分"结构完整"与"内容属于当前配置"两件事 —— 旧实现只看 <see cref="WmiSubscriptionState.IsComplete"/>，
/// 部分存在与未开启都落到同一个分支。
/// </summary>
public sealed class WmiSubscriptionCompletenessTests
{
    private const string Query = "SELECT * FROM __InstanceCreationEvent WITHIN 5";
    private const string CommandLine = "\"C:\\Worker.exe\" optimize-game-affinity";

    [Fact]
    public void Completeness_NoPartExists_IsAbsent()
    {
        Assert.Equal(WmiSubscriptionCompleteness.Absent, State().Completeness);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public void Completeness_OnlySomePartsExist_IsPartial(bool filter, bool consumer, bool binding)
    {
        Assert.Equal(
            WmiSubscriptionCompleteness.Partial,
            State(filter, consumer, binding).Completeness);
    }

    [Fact]
    public void Completeness_AllPartsExist_IsComplete()
    {
        Assert.Equal(
            WmiSubscriptionCompleteness.Complete,
            State(true, true, true, Query, CommandLine).Completeness);
    }

    /// <summary>查询失败时各项 Exists 不可信：既不能当未开启，也不能当完整。</summary>
    [Fact]
    public void Completeness_QueryFailed_IsUnknown()
    {
        var state = WmiSubscriptionState.Failed("f", "c", "WMI 不可用");

        Assert.Equal(WmiSubscriptionCompleteness.Unknown, state.Completeness);
        Assert.Equal(WmiSubscriptionCompleteness.Unknown, state.Classify(Query, CommandLine));
    }

    [Fact]
    public void Classify_ContentMatchesCurrentConfiguration_IsComplete()
    {
        var state = State(true, true, true, Query, CommandLine);

        Assert.Equal(WmiSubscriptionCompleteness.Complete, state.Classify(Query, CommandLine));
    }

    /// <summary>齐全但 WQL 是旧列表（或旧版本 / 其他工具写的）→ Foreign，需要按当前配置重建。</summary>
    [Fact]
    public void Classify_QueryDiffers_IsForeign()
    {
        var state = State(true, true, true, "OLD-QUERY", CommandLine);

        Assert.Equal(WmiSubscriptionCompleteness.Foreign, state.Classify(Query, CommandLine));
    }

    /// <summary>齐全但回调仍指向旧 Worker 位置 → Foreign（否则回调会断链）。</summary>
    [Fact]
    public void Classify_CommandLineDiffers_IsForeign()
    {
        var state = State(true, true, true, Query, "\"C:\\Old\\Worker.exe\" optimize-game-affinity");

        Assert.Equal(WmiSubscriptionCompleteness.Foreign, state.Classify(Query, CommandLine));
    }

    /// <summary>结构不完整时不进入内容比对：先说链路不完整（补齐即可，不必判定归属）。</summary>
    [Fact]
    public void Classify_PartialStaysPartial_RegardlessOfContent()
    {
        var state = State(filter: true, consumer: true, binding: false, query: Query, commandLine: CommandLine);

        Assert.Equal(WmiSubscriptionCompleteness.Partial, state.Classify(Query, CommandLine));
    }

    [Fact]
    public void DescribeParts_ReportsExistenceFlags()
    {
        Assert.Equal("filter=True，consumer=False，binding=True", State(true, false, true).DescribeParts());
    }

    private static WmiSubscriptionState State(
        bool filter = false,
        bool consumer = false,
        bool binding = false,
        string? query = null,
        string? commandLine = null) => new()
        {
            FilterName = "f",
            ConsumerName = "c",
            FilterExists = filter,
            ConsumerExists = consumer,
            BindingExists = binding,
            FilterQuery = query,
            ConsumerCommandLine = commandLine,
        };
}
