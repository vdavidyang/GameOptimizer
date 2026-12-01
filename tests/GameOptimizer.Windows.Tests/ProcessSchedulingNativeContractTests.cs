using System.Diagnostics;
using System.Runtime.InteropServices;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Windows.SystemInterop;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>只操作本用例创建的等待输入进程；独立 Win32 读写验证，不使用产品常量。</summary>
[Trait("Category", "Process")]
public sealed class ProcessSchedulingNativeContractTests
{
    [Fact]
    public void MemoryPriority_NormalIsFive_ReadBackFromOwnedChild()
    {
        using var child = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
            Arguments = "/d /c set /p input=",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        try
        {
            // MEMORY_PRIORITY_INFORMATION = one ULONG; ProcessMemoryPriority = 0 (Win32 enum).
            uint priority = 1;
            Assert.True(SetProcessInformation(child.Handle, 0, ref priority, 4), $"Win32={Marshal.GetLastWin32Error()}");
            var controller = new WindowsProcessSchedulingController();
            Assert.Equal(ProcessMemoryPriorityOutcomeKind.Raised, controller.RaiseToNormal(child.Id).Kind);
            Assert.True(GetProcessInformation(child.Handle, 0, out priority, 4), $"Win32={Marshal.GetLastWin32Error()}");
            Assert.Equal(5u, priority);
            Assert.Equal(ProcessMemoryPriorityOutcomeKind.AlreadyNormal, controller.RaiseToNormal(child.Id).Kind);
        }
        finally
        {
            child.StandardInput.Close();
            if (!child.WaitForExit(5000))
            {
                child.Kill(entireProcessTree: true);
                Assert.True(child.WaitForExit(5000));
            }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(nint process, uint informationClass, ref uint value, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessInformation(nint process, uint informationClass, out uint value, uint size);
}
