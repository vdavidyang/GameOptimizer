using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using GameOptimizer.Core.Optimization;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// FEAT-42 的单组亲和性适配器。Windows 没有一个可安全地把多组进程压成单个 mask 的
/// Process API，因此按线程读取 / 写入 GROUP_AFFINITY，并在任一线程跨组或掩码不一致时
/// fail-closed。默认优化路径不会解析或调用此适配器。
/// </summary>
public sealed partial class WindowsProcessorGroupAffinityController : IProcessorGroupAffinityController
{
    private const uint ThreadQueryLimitedInformation = 0x0800;
    private const uint ThreadSetInformation = 0x0020;

    public ProcessorGroupAffinityResult Read(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            var observations = ReadThreads(process);
            if (observations.Count == 0)
            {
                return ProcessorGroupAffinityResult.Failed(
                    ProcessorGroupAffinityFailureCode.ProcessUnavailable,
                    "进程没有可读取的线程");
            }

            var first = observations[0];
            if (observations.Any(item => item.Group != first.Group))
            {
                return ProcessorGroupAffinityResult.Failed(
                    ProcessorGroupAffinityFailureCode.MultipleGroups,
                    "进程线程属于多个处理器组");
            }

            if (observations.Any(item => item.Mask != first.Mask))
            {
                return ProcessorGroupAffinityResult.Failed(
                    ProcessorGroupAffinityFailureCode.MultipleGroups,
                    "进程线程的处理器组掩码不一致");
            }

            return new ProcessorGroupAffinityResult(true, first.Group, first.Mask);
        }
        catch (Win32Exception ex)
        {
            return ProcessorGroupAffinityResult.Failed(ProcessorGroupAffinityFailureCode.AccessDenied, ex.Message);
        }
        catch (Exception ex)
        {
            return ProcessorGroupAffinityResult.Failed(ProcessorGroupAffinityFailureCode.ProcessUnavailable, ex.Message);
        }
    }

    public ProcessorGroupAffinityResult Write(int processId, ushort group, long mask)
    {
        if (mask == 0)
        {
            return ProcessorGroupAffinityResult.Failed(
                ProcessorGroupAffinityFailureCode.EmptyMask,
                "不能写入空处理器组掩码");
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            var threads = process.Threads.Cast<ProcessThread>().ToArray();
            if (threads.Length == 0)
            {
                return ProcessorGroupAffinityResult.Failed(
                    ProcessorGroupAffinityFailureCode.ProcessUnavailable,
                    "进程没有可写入的线程");
            }

            foreach (var thread in threads)
            {
                var handle = OpenThread(ThreadQueryLimitedInformation | ThreadSetInformation, false, (uint)thread.Id);
                if (handle == nint.Zero)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenThread 失败");
                }

                try
                {
                    var requested = new GroupAffinity { Mask = unchecked((nuint)mask), Group = group };
                    if (!SetThreadGroupAffinity(handle, in requested, out _))
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "SetThreadGroupAffinity 失败");
                    }
                }
                finally
                {
                    CloseHandle(handle);
                }
            }

            return new ProcessorGroupAffinityResult(true, group, mask);
        }
        catch (Win32Exception ex)
        {
            return ProcessorGroupAffinityResult.Failed(ProcessorGroupAffinityFailureCode.AccessDenied, ex.Message);
        }
        catch (Exception ex)
        {
            return ProcessorGroupAffinityResult.Failed(ProcessorGroupAffinityFailureCode.ProcessUnavailable, ex.Message);
        }
    }

    private static List<(ushort Group, long Mask)> ReadThreads(Process process)
    {
        var result = new List<(ushort Group, long Mask)>();
        foreach (ProcessThread thread in process.Threads)
        {
            var handle = OpenThread(ThreadQueryLimitedInformation, false, (uint)thread.Id);
            if (handle == nint.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenThread 失败");
            }

            try
            {
                if (!GetThreadGroupAffinity(handle, out var affinity))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "GetThreadGroupAffinity 失败");
                }

                result.Add((affinity.Group, unchecked((long)affinity.Mask)));
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GroupAffinity
    {
        public nuint Mask;
        public ushort Group;
        private readonly ushort Reserved0;
        private readonly ushort Reserved1;
        private readonly ushort Reserved2;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint OpenThread(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint threadId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetThreadGroupAffinity(nint thread, out GroupAffinity affinity);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetThreadGroupAffinity(nint thread, in GroupAffinity affinity, out GroupAffinity previous);
}
