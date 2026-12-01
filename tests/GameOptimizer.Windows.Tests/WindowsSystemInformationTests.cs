using System.Diagnostics;
using GameOptimizer.Windows.SystemInterop;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// RES-02：cimv2 读取的等待上限与回退语义（确定性，不触真实 WMI）。
/// 生产构造经 <see cref="WmiNamespaces.OpenCimV2"/> 打开带 30 秒操作超时的 scope；
/// 本套件以注入的读取替身锁定"挂起 / 抛异常 / 非法值 / 正常读数"四种结局。
/// </summary>
public sealed class WindowsSystemInformationTests
{
    /// <summary>适配器如实返回 WMI 读数（&gt;64 的保守拒绝由 Core 的 SYS-01 判定，口径不变）。</summary>
    [Fact]
    public void GetLogicalProcessorCount_WmiValue_ReturnsItUnchanged()
    {
        var information = new WindowsSystemInformation(() => 128, TimeSpan.FromSeconds(5));

        Assert.Equal(128, information.GetLogicalProcessorCount());
    }

    /// <summary>
    /// 挂起的 WMI 替身不得把回调进程无限期拖住：按注入上限返回并回退进程可见核心数。
    /// </summary>
    [Fact]
    public void GetLogicalProcessorCount_HangingWmi_ReturnsFallbackWithinTimeoutBound()
    {
        using var release = new ManualResetEventSlim(false);
        try
        {
            var information = new WindowsSystemInformation(
                () =>
                {
                    release.Wait(TimeSpan.FromSeconds(30));
                    return 16;
                },
                TimeSpan.FromMilliseconds(200));

            var stopwatch = Stopwatch.StartNew();
            var count = information.GetLogicalProcessorCount();
            stopwatch.Stop();

            Assert.Equal(Environment.ProcessorCount, count);
            Assert.True(
                stopwatch.Elapsed < TimeSpan.FromSeconds(10),
                $"挂起的 WMI 必须按上限返回而不是跟随挂起（实际耗时 {stopwatch.Elapsed}）");
        }
        finally
        {
            release.Set();
        }
    }

    /// <summary>读取抛出（WMI 服务不可用 / 访问被拒）沿用既有回退语义，不向调用方逃逸。</summary>
    [Fact]
    public void GetLogicalProcessorCount_WmiThrows_ReturnsFallback()
    {
        var information = new WindowsSystemInformation(
            () => throw new InvalidOperationException("WMI 服务不可用"),
            TimeSpan.FromSeconds(5));

        Assert.Equal(Environment.ProcessorCount, information.GetLogicalProcessorCount());
    }

    /// <summary>读数非正数（提供程序异常值）按查询失败处理，避免把 0 交给亲和性掩码计算。</summary>
    [Fact]
    public void GetLogicalProcessorCount_NonPositiveValue_ReturnsFallback()
    {
        var information = new WindowsSystemInformation(() => 0, TimeSpan.FromSeconds(5));

        Assert.Equal(Environment.ProcessorCount, information.GetLogicalProcessorCount());
    }

    /// <summary>cimv2 与订阅命名空间共用同一操作超时（不各自打开无界 scope）。</summary>
    [Fact]
    public void WmiNamespaces_OpenCimV2_AppliesSharedOperationTimeout()
    {
        var scope = WmiNamespaces.OpenCimV2();

        Assert.Equal(WmiNamespaces.CimV2, scope.Path.NamespacePath, ignoreCase: true);
        Assert.Equal(WmiNamespaces.OperationTimeout, scope.Options.Timeout);
    }

    [Fact]
    public void WmiNamespaces_OpenSubscription_AppliesSharedOperationTimeout()
    {
        var scope = WmiNamespaces.OpenSubscription();

        Assert.Equal(WmiNamespaces.Subscription, scope.Path.NamespacePath, ignoreCase: true);
        Assert.Equal(WmiNamespaces.OperationTimeout, scope.Options.Timeout);
    }

    /// <summary>
    /// WMI-06：连接之外的枚举 / 写入 / 删除三类操作也显式带同一 30 秒上限 ——
    /// <see cref="System.Management.ConnectionOptions.Timeout"/> 不覆盖 <c>searcher.Get()</c> 的枚举过程。
    /// </summary>
    [Fact]
    public void WmiNamespaces_OperationOptions_AllCarrySharedTimeout()
    {
        Assert.Equal(WmiNamespaces.OperationTimeout, WmiNamespaces.NewEnumerationOptions().Timeout);
        Assert.Equal(WmiNamespaces.OperationTimeout, WmiNamespaces.NewPutOptions().Timeout);
        Assert.Equal(WmiNamespaces.OperationTimeout, WmiNamespaces.NewDeleteOptions().Timeout);
    }

    /// <summary>每个调用点拿到独立选项实例：调用方修改一个不会污染后续操作。</summary>
    [Fact]
    public void WmiNamespaces_OperationOptions_AreNotSharedInstances()
    {
        var first = WmiNamespaces.NewEnumerationOptions();
        var second = WmiNamespaces.NewEnumerationOptions();

        first.Timeout = TimeSpan.FromSeconds(1);

        Assert.NotSame(first, second);
        Assert.Equal(WmiNamespaces.OperationTimeout, second.Timeout);
    }
}
