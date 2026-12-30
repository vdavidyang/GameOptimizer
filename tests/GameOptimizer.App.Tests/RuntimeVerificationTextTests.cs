using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Optimization;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>运行态核对报告的呈现文本（FEAT-36）：空态与门禁说明分开、PID 可按开关隐藏、结局词表稳定。</summary>
public sealed class RuntimeVerificationTextTests
{
    [Fact]
    public void Build_GateNoteWithNoItems_DoesNotClaimEmptyConfiguration()
    {
        var report = new RuntimeVerificationReport([], "配置不可读（配置损坏），自动优化已暂停；未执行运行态核对。");

        var text = RuntimeVerificationText.Build(report, maskPids: false);

        Assert.Equal("配置不可读（配置损坏），自动优化已暂停；未执行运行态核对。", text);
        Assert.DoesNotContain("当前配置为空", text);
    }

    [Fact]
    public void Build_EmptyConfigurationWithoutNote_ShowsEmptyState()
    {
        var text = RuntimeVerificationText.Build(new RuntimeVerificationReport([]), maskPids: false);

        Assert.Equal("当前配置为空：没有可核对的游戏 / 反作弊进程。", text);
    }

    [Fact]
    public void Build_ItemWithChecks_RendersSummaryDetailAndRows()
    {
        var item = new RuntimeVerificationItem(
            RuntimeVerificationKind.AntiCheat, "反作弊", "sguard.exe", 300,
            RuntimeVerificationOutcome.NotApplied, "未生效：亲和性")
        {
            Checks =
            [
                new RuntimeCheckRow("优先级", "低（Idle）", "Idle", RuntimeCheckOutcome.Applied),
                new RuntimeCheckRow("亲和性", "末核掩码 0x80", "0x40（主处理器组）", RuntimeCheckOutcome.NotApplied),
            ],
        };
        var report = new RuntimeVerificationReport([item]);

        var text = RuntimeVerificationText.Build(report, maskPids: false);

        Assert.Contains("汇总：已生效 0，未生效 1，未运行 0，读取失败 0，不支持 0，跳过 0", text);
        Assert.Contains("[未生效] 反作弊 反作弊（sguard.exe，进程 ID 300）：未生效：亲和性", text);
        Assert.Contains("优先级：期望 低（Idle）｜实际 Idle → 已生效", text);
        Assert.Contains("亲和性：期望 末核掩码 0x80｜实际 0x40（主处理器组） → 未生效", text);
    }

    [Fact]
    public void Build_MaskPids_HidesOnlyThePid()
    {
        var item = new RuntimeVerificationItem(
            RuntimeVerificationKind.Game, "游戏一", "game1.exe", 100,
            RuntimeVerificationOutcome.NotRunning, "未找到运行中的进程 game1");
        var report = new RuntimeVerificationReport([item]);

        var visible = RuntimeVerificationText.Build(report, maskPids: false);
        var masked = RuntimeVerificationText.Build(report, maskPids: true);

        Assert.Contains("进程 ID 100", visible);
        Assert.DoesNotContain("进程 ID 100", masked);
        Assert.Contains("进程 ID 已隐藏", masked);
        Assert.Contains("game1", masked);
    }

    [Fact]
    public void Build_ItemWithoutProcessId_OmitsPidSegment()
    {
        var item = new RuntimeVerificationItem(
            RuntimeVerificationKind.Game, "游戏一", @"C:\bad\game.exe", 0,
            RuntimeVerificationOutcome.Unsupported, "进程名不合法");

        var text = RuntimeVerificationText.Build(new RuntimeVerificationReport([item]), maskPids: false);

        Assert.Contains("（C:\\bad\\game.exe）", text);
        Assert.DoesNotContain("PID", text);
    }

    [Fact]
    public void Build_ItemWithoutDetail_OmitsDetailSeparator()
    {
        var item = new RuntimeVerificationItem(
            RuntimeVerificationKind.Game, "游戏一", "game1.exe", 100,
            RuntimeVerificationOutcome.Applied, string.Empty);

        var text = RuntimeVerificationText.Build(new RuntimeVerificationReport([item]), maskPids: false);

        Assert.Contains("[已生效] 游戏 游戏一（game1.exe，进程 ID 100）", text);
        Assert.DoesNotContain("）：", text);
    }

    [Theory]
    [InlineData(RuntimeVerificationOutcome.Applied, "已生效")]
    [InlineData(RuntimeVerificationOutcome.NotApplied, "未生效")]
    [InlineData(RuntimeVerificationOutcome.NotRunning, "未运行")]
    [InlineData(RuntimeVerificationOutcome.ReadFailed, "读取失败")]
    [InlineData(RuntimeVerificationOutcome.Unsupported, "不支持")]
    [InlineData(RuntimeVerificationOutcome.Skipped, "跳过")]
    public void DescribeVerificationOutcome_IsStable(RuntimeVerificationOutcome outcome, string expected) =>
        Assert.Equal(expected, RuntimeVerificationText.Describe(outcome));

    [Theory]
    [InlineData(RuntimeCheckOutcome.Applied, "已生效")]
    [InlineData(RuntimeCheckOutcome.NotApplied, "未生效")]
    [InlineData(RuntimeCheckOutcome.Unknown, "无法读取")]
    [InlineData(RuntimeCheckOutcome.Unsupported, "不支持")]
    [InlineData(RuntimeCheckOutcome.Skipped, "跳过")]
    [InlineData(RuntimeCheckOutcome.NotRequested, "未请求")]
    public void DescribeCheckOutcome_IsStable(RuntimeCheckOutcome outcome, string expected) =>
        Assert.Equal(expected, RuntimeVerificationText.Describe(outcome));

    [Fact]
    public void Describe_UnknownEnumValue_FallsBackToNumber()
    {
        Assert.Equal("99", RuntimeVerificationText.Describe((RuntimeVerificationOutcome)99));
        Assert.Equal("99", RuntimeVerificationText.Describe((RuntimeCheckOutcome)99));
    }
}
