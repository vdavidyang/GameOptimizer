using GameOptimizer.Core.Maintenance;
using GameOptimizer.Windows.SystemInterop;
using Xunit;

namespace GameOptimizer.Windows.Tests;

public sealed class ProcessTreeTerminationTests
{
    [Fact]
    public void Terminate_AlreadyExited_ReturnsExitedBeforeKill()
    {
        var result = ProcessTreeTermination.Terminate(
            () => true,
            () => throw new InvalidOperationException("must not kill"),
            _ => true,
            () => { });

        Assert.Equal(ProcessTerminationOutcome.ExitedBeforeKill, result);
    }

    [Fact]
    public void Terminate_KillSucceedsAndWaitConfirms_ReturnsTreeKilled()
    {
        var result = ProcessTreeTermination.Terminate(
            () => false,
            () => { },
            _ => true,
            () => { });

        Assert.Equal(ProcessTerminationOutcome.TreeKilled, result);
    }

    [Fact]
    public void Terminate_KillFailsWhileProcessRemains_ReturnsKillFailed()
    {
        var result = ProcessTreeTermination.Terminate(
            () => false,
            () => throw new InvalidOperationException("kill denied"),
            _ => false,
            () => { });

        Assert.Equal(ProcessTerminationOutcome.KillFailed, result);
    }

    [Fact]
    public void Terminate_KillFailsAfterProcessExits_ReturnsExitedBeforeKill()
    {
        var result = ProcessTreeTermination.Terminate(
            () => false,
            () => throw new InvalidOperationException("exited during kill"),
            _ => throw new InvalidOperationException("must not wait"),
            () => { });

        var probes = 0;
        // Re-run with a probe that reports the race explicitly: the initial check sees a live
        // process, while the post-kill-failure check observes that it exited.
        result = ProcessTreeTermination.Terminate(
            () => ++probes > 1,
            () => throw new InvalidOperationException("exited during kill"),
            _ => throw new InvalidOperationException("must not wait"),
            () => { });

        Assert.Equal(ProcessTerminationOutcome.ExitedBeforeKill, result);
    }

    [Fact]
    public void Terminate_KillFailsAndExitProbeThrows_ReturnsExitUnknown()
    {
        var probes = 0;
        var result = ProcessTreeTermination.Terminate(
            () =>
            {
                if (++probes == 1)
                {
                    return false;
                }

                throw new InvalidOperationException("handle invalid");
            },
            () => throw new InvalidOperationException("kill denied"),
            _ => throw new InvalidOperationException("must not wait"),
            () => { });

        Assert.Equal(ProcessTerminationOutcome.ExitUnknown, result);
    }

    [Fact]
    public void Terminate_WaitCannotConfirmExit_ReturnsExitUnknown()
    {
        var result = ProcessTreeTermination.Terminate(
            () => false,
            () => { },
            _ => false,
            () => { });

        Assert.Equal(ProcessTerminationOutcome.ExitUnknown, result);
    }

    [Fact]
    public void Terminate_DrainOutputFailure_ReturnsExitUnknown()
    {
        var result = ProcessTreeTermination.Terminate(
            () => false,
            () => { },
            _ => true,
            () => throw new InvalidOperationException("output handle invalid"));

        Assert.Equal(ProcessTerminationOutcome.ExitUnknown, result);
    }

    [Fact]
    public void Terminate_ExitProbeThrows_ReturnsExitUnknown()
    {
        var result = ProcessTreeTermination.Terminate(
            () => throw new InvalidOperationException("handle invalid"),
            () => { },
            _ => true,
            () => { });

        Assert.Equal(ProcessTerminationOutcome.ExitUnknown, result);
    }
}
