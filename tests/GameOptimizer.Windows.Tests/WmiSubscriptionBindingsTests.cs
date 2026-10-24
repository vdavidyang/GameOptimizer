using GameOptimizer.Windows.SystemInterop;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 绑定引用匹配的纯逻辑测试（WMI-03）：锁定"按 <c>__RELPATH</c> 后缀忽略大小写匹配、禁止子串通配"
/// 与"配对判定需两端同时命中 / 按对象判定需至少一端命中"的口径，不访问真实 WMI。
/// </summary>
public sealed class WmiSubscriptionBindingsTests
{
    private const string FilterRelPath = "__EventFilter.Name=\"GameProcessCreated\"";
    private const string ConsumerRelPath = "CommandLineEventConsumer.Name=\"GameOptimizer\"";

    [Fact]
    public void References_MatchesRelPathSuffixIgnoringCase()
    {
        Assert.True(WmiSubscriptionBindings.References(
            $@"\\MACHINE\root\subscription:{FilterRelPath}", FilterRelPath));
        Assert.True(WmiSubscriptionBindings.References(
            $@"\\MACHINE\root\subscription:{FilterRelPath.ToUpperInvariant()}", FilterRelPath));
        Assert.False(WmiSubscriptionBindings.References(null, FilterRelPath));
        Assert.False(WmiSubscriptionBindings.References(
            $@"\\MACHINE\root\subscription:{FilterRelPath}", null));
    }

    [Fact]
    public void References_RejectsMiddleSubstringAndLongerSuffix()
    {
        Assert.False(WmiSubscriptionBindings.References(
            $@"\\MACHINE\root\subscription:{FilterRelPath}\Other", FilterRelPath));
        Assert.False(WmiSubscriptionBindings.References(
            $@"\\MACHINE\root\subscription:{FilterRelPath}2", FilterRelPath));
        Assert.False(WmiSubscriptionBindings.References(
            @"\\MACHINE\root\subscription:__EventFilter.Name=""Other""", FilterRelPath));
    }

    [Fact]
    public void MatchesPair_RequiresBothReferences()
    {
        var binding = new WmiSubscriptionBindings.Reference(
            $@"\\MACHINE\root\subscription:{FilterRelPath}",
            $@"\\MACHINE\root\subscription:{ConsumerRelPath}");

        Assert.True(WmiSubscriptionBindings.MatchesPair(binding, FilterRelPath, ConsumerRelPath));
        Assert.False(WmiSubscriptionBindings.MatchesPair(binding, FilterRelPath, null));
        Assert.False(WmiSubscriptionBindings.MatchesPair(binding, null, ConsumerRelPath));
        Assert.False(WmiSubscriptionBindings.MatchesPair(
            new WmiSubscriptionBindings.Reference(binding.Filter, null), FilterRelPath, ConsumerRelPath));
        Assert.False(WmiSubscriptionBindings.MatchesPair(
            new WmiSubscriptionBindings.Reference(binding.Filter, @"\\MACHINE\root\subscription:CommandLineEventConsumer.Name=""Other"""),
            FilterRelPath,
            ConsumerRelPath));
    }

    [Fact]
    public void MatchesEither_RequiresAtLeastOneReference()
    {
        var binding = new WmiSubscriptionBindings.Reference(
            $@"\\MACHINE\root\subscription:{FilterRelPath}",
            $@"\\MACHINE\root\subscription:{ConsumerRelPath}");

        Assert.True(WmiSubscriptionBindings.MatchesEither(binding, FilterRelPath, null));
        Assert.True(WmiSubscriptionBindings.MatchesEither(binding, null, ConsumerRelPath));
        Assert.False(WmiSubscriptionBindings.MatchesEither(binding, null, null));
        Assert.False(WmiSubscriptionBindings.MatchesEither(
            binding,
            "__EventFilter.Name=Other",
            "CommandLineEventConsumer.Name=Other"));
    }
}
