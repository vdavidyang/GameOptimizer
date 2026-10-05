using System.Diagnostics;
using GameOptimizer.Core.CrossClean;

namespace GameOptimizer.Windows.CrossClean;

/// <summary>运行中进程扫描（Process.GetProcessesByName 按名匹配，不含扩展名）。</summary>
public sealed class RunningProcessScanner : IRunningProcessScanner
{
    public IReadOnlyList<string> FindRunning(IEnumerable<string> processNames)
    {
        var running = new List<string>();
        foreach (var name in processNames)
        {
            var processes = Process.GetProcessesByName(name);
            foreach (var process in processes)
            {
                process.Dispose();
            }

            if (processes.Length > 0)
            {
                running.Add(name);
            }
        }

        return running;
    }
}
