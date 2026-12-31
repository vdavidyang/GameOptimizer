using GameOptimizer.App;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// ERR-03：UI 未处理异常的分类策略。这里只驱动纯逻辑 <see cref="UnhandledExceptionPolicy"/>，
/// 不实例化 XAML、不触碰系统：锁定“启动期 / 已知可恢复 / 未知”三条分支与重复检测，
/// 界面侧的可见错误对话框与重启 / 重载入口由人工验收（本机无可交互的提升会话）。
/// </summary>
public sealed class UnhandledExceptionPolicyTests
{
    [Fact]
    public void Classify_BeforeMainWindow_IsStartupFatalForEveryExceptionType()
    {
        var policy = new UnhandledExceptionPolicy();

        // 启动期不能把“用户取消”或任何类型当作可继续：主窗口不存在时没有对话框宿主，
        // 静默标记 Handled 会留下一个无窗口、无报错的空进程（1.0.0 的启动崩溃即此形态）。
        Assert.Equal(UiExceptionDisposition.StartupFatal,
            policy.Classify(new OperationCanceledException("启动期取消"), mainWindowCreated: false).Disposition);
        Assert.Equal(UiExceptionDisposition.StartupFatal,
            policy.Classify(new InvalidOperationException("启动期绑定失败"), mainWindowCreated: false).Disposition);
    }

    [Fact]
    public void Classify_CancellationAfterMainWindow_IsRecoverableAndNeverEscalates()
    {
        var policy = new UnhandledExceptionPolicy();

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        foreach (var exception in new Exception[]
                 {
                     new OperationCanceledException("用户取消"),
                     new OperationCanceledException("用户取消", cts.Token),
                     new TaskCanceledException("用户取消任务", null, cts.Token),
                     new AggregateException(new TaskCanceledException("包装的取消", null, cts.Token)),
                 })
        {
            var decision = policy.Classify(exception, mainWindowCreated: true);
            Assert.Equal(UiExceptionDisposition.Recoverable, decision.Disposition);
            Assert.Equal(1, decision.RepeatCount);
        }

        // 即便反复出现也保持可恢复：取消不是故障循环，重复检测只针对未知异常。
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(UiExceptionDisposition.Recoverable,
                policy.Classify(new OperationCanceledException("反复取消"), mainWindowCreated: true).Disposition);
        }
    }

    [Fact]
    public void Classify_TimeoutAndUncancelledTaskCancellation_AreNotRecoverable()
    {
        var policy = new UnhandledExceptionPolicy();

        Assert.False(UnhandledExceptionPolicy.IsKnownRecoverable(
            new OperationCanceledException("请求超时", new TimeoutException(), CancellationToken.None)));
        Assert.False(UnhandledExceptionPolicy.IsKnownRecoverable(new TaskCanceledException("未请求取消的任务")));
        Assert.False(UnhandledExceptionPolicy.IsKnownRecoverable(new TaskCanceledException("超时任务", new TimeoutException())));

        var decision = policy.Classify(new TaskCanceledException("等待超时后取消"), mainWindowCreated: true);
        Assert.Equal(UiExceptionDisposition.Unknown, decision.Disposition);
        Assert.Equal(UiExceptionDisposition.Unknown,
            policy.Classify(new OperationCanceledException("超时", new TimeoutException(), CancellationToken.None), mainWindowCreated: true).Disposition);
    }

    [Fact]
    public void ShouldMarkHandled_OnlyKeepsProcessAliveForSafePaths()
    {
        Assert.True(UnhandledExceptionPolicy.ShouldMarkHandled(UiExceptionDisposition.Recoverable, recoveryContinued: false));
        Assert.True(UnhandledExceptionPolicy.ShouldMarkHandled(UiExceptionDisposition.StartupFatal, recoveryContinued: false));
        Assert.True(UnhandledExceptionPolicy.ShouldMarkHandled(UiExceptionDisposition.Unknown, recoveryContinued: true));
        Assert.False(UnhandledExceptionPolicy.ShouldMarkHandled(UiExceptionDisposition.Unknown, recoveryContinued: false));
        Assert.False(UnhandledExceptionPolicy.ShouldMarkHandled(UiExceptionDisposition.ExitRequired, recoveryContinued: true));
    }

    [Fact]
    public void Classify_UnknownExceptionAfterMainWindow_RequiresAVisibleUserDecision()
    {
        var policy = new UnhandledExceptionPolicy();

        var decision = policy.Classify(new InvalidOperationException("页面状态损坏"), mainWindowCreated: true);

        Assert.Equal(UiExceptionDisposition.Unknown, decision.Disposition);
        Assert.Equal(1, decision.RepeatCount);
        Assert.Contains("页面状态损坏", decision.Signature, StringComparison.Ordinal);
    }

    [Fact]
    public void Classify_SameUnknownExceptionRepeated_EventuallyRequiresExit()
    {
        var policy = new UnhandledExceptionPolicy();

        // 异常对象每次都是新的（真实抛出即是如此）：签名相同才应被计入同一故障。
        var first = policy.Classify(new InvalidOperationException("同一处绑定异常"), mainWindowCreated: true);
        var second = policy.Classify(new InvalidOperationException("同一处绑定异常"), mainWindowCreated: true);
        var third = policy.Classify(new InvalidOperationException("同一处绑定异常"), mainWindowCreated: true);
        var fourth = policy.Classify(new InvalidOperationException("同一处绑定异常"), mainWindowCreated: true);

        Assert.Equal(UiExceptionDisposition.Unknown, first.Disposition);
        Assert.Equal(UiExceptionDisposition.Unknown, second.Disposition);
        Assert.Equal(UiExceptionDisposition.ExitRequired, third.Disposition);
        Assert.Equal(UiExceptionDisposition.ExitRequired, fourth.Disposition);
        Assert.Equal(1, first.RepeatCount);
        Assert.Equal(2, second.RepeatCount);
        Assert.Equal(3, third.RepeatCount);
        Assert.Equal(4, fourth.RepeatCount);
    }

    [Fact]
    public void Classify_DifferentSignatures_AreCountedIndependently()
    {
        var policy = new UnhandledExceptionPolicy();

        var alpha = policy.Classify(new InvalidOperationException("异常 A"), mainWindowCreated: true);
        var beta = policy.Classify(new InvalidOperationException("异常 B"), mainWindowCreated: true);
        var alphaAgain = policy.Classify(new InvalidOperationException("异常 A"), mainWindowCreated: true);

        Assert.Equal(1, beta.RepeatCount);
        Assert.Equal(2, alphaAgain.RepeatCount);
        Assert.Equal(UiExceptionDisposition.Unknown, alphaAgain.Disposition);
        Assert.Equal(UiExceptionDisposition.Unknown, alpha.Disposition);
        Assert.Equal(UiExceptionDisposition.Unknown, beta.Disposition);
    }

    [Fact]
    public void Classify_AggregateWrapperSharesTheBaseExceptionSignature()
    {
        var policy = new UnhandledExceptionPolicy();

        var wrapped = policy.Classify(new AggregateException(new InvalidOperationException("被包装的异常")), mainWindowCreated: true);
        var direct = policy.Classify(new InvalidOperationException("被包装的异常"), mainWindowCreated: true);

        Assert.Equal(2, direct.RepeatCount);
        Assert.Equal(UiExceptionDisposition.Unknown, wrapped.Disposition);
    }

    [Fact]
    public void Classify_RepeatWindowExpiry_ResetsTheCount()
    {
        var now = new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
        var policy = new UnhandledExceptionPolicy(() => now);

        policy.Classify(new InvalidOperationException("窗口内的异常"), mainWindowCreated: true);
        policy.Classify(new InvalidOperationException("窗口内的异常"), mainWindowCreated: true);

        // 距首次出现超过重复窗口：旧记录不再计入，不会因为历史积累把新故障直接判为退出。
        now = now.AddMinutes(5);
        var decision = policy.Classify(new InvalidOperationException("窗口内的异常"), mainWindowCreated: true);

        Assert.Equal(UiExceptionDisposition.Unknown, decision.Disposition);
        Assert.Equal(1, decision.RepeatCount);
    }

    [Fact]
    public void Constructor_RejectsNonPositiveThreshold()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new UnhandledExceptionPolicy(repeatThreshold: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new UnhandledExceptionPolicy(repeatWindow: TimeSpan.FromSeconds(-1)));
    }
}
