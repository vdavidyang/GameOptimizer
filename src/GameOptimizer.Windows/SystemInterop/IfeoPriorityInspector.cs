using GameOptimizer.Core.Status;
using Microsoft.Win32;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// IFEO 优先级只读检查器：读取 HKLM\...\Image File Execution Options\&lt;进程&gt;\PerfOptions 下的
/// CpuPriorityClass / IoPriority 任一值是否存在（语义对齐 PS 版 Get-GamePriorityState）。
/// </summary>
public sealed class IfeoPriorityInspector : IProcessPriorityInspector
{
    private const string IfeoRoot = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    private const string CpuPriorityValueName = "CpuPriorityClass";
    private const string IoPriorityValueName = "IoPriority";

    public GamePriorityStatus GetPriorityState(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return new GamePriorityStatus { Process = processName, On = false };
        }

        // 进程名将被用作注册表子键名：拒绝包含路径分隔符等非法字符的输入（P1 键名清洗纪律）。
        if (processName.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0)
        {
            return new GamePriorityStatus
            {
                Process = processName,
                QuerySucceeded = false,
                Error = "进程名包含注册表键非法字符，已拒绝查询",
            };
        }

        var perfOptionsPath = $@"{IfeoRoot}\{processName}\PerfOptions";
        using var key = Registry.LocalMachine.OpenSubKey(perfOptionsPath);
        if (key is null)
        {
            return new GamePriorityStatus { Process = processName, On = false };
        }

        var on = key.GetValue(CpuPriorityValueName) is not null || key.GetValue(IoPriorityValueName) is not null;
        return new GamePriorityStatus { Process = processName, On = on };
    }
}
