using System.Diagnostics;
using GameOptimizer.Core.Optimization;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 基于 System.Diagnostics.Process 的运行时进程操作适配器。
/// 失败以异常表达（进程退出 → ArgumentException/InvalidOperationException、权限拒绝 → Win32Exception），
/// 由用例层逐进程捕获报告；亲和性语义与 .NET Process.ProcessorAffinity 语义一致（主处理器组）。
/// </summary>
public sealed class WindowsProcessController : IProcessController
{
    public IReadOnlyList<RunningProcess> FindByName(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        try
        {
            var result = new List<RunningProcess>(processes.Length);
            foreach (var process in processes)
            {
                result.Add(new RunningProcess(process.Id, process.ProcessName));
            }

            return result;
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    public void SetPriority(int processId, ProcessPriorityClass priority)
    {
        using var process = Process.GetProcessById(processId);
        process.PriorityClass = priority;
    }

    public long GetAffinityMask(int processId)
    {
        using var process = Process.GetProcessById(processId);
        return process.ProcessorAffinity.ToInt64();
    }

    public void SetAffinityMask(int processId, long mask)
    {
        using var process = Process.GetProcessById(processId);
        process.ProcessorAffinity = (IntPtr)mask;
    }
}
