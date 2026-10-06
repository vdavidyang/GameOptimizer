using System.Management;
using GameOptimizer.Core.Optimization;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 系统信息适配器：逻辑核心数优先经 WMI Win32_ComputerSystem 读取物理机总数
/// （与 CIM 查询一致，$env:NUMBER_OF_PROCESSORS 上限 64 且不可靠）；
/// 查询失败回退进程可见核心数（回退进程可见核心数）。
/// </summary>
public sealed class WindowsSystemInformation : ISystemInformation
{
    public int GetLogicalProcessorCount()
    {
        try
        {
            var scope = new ManagementScope(@"root\cimv2");
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT NumberOfLogicalProcessors FROM Win32_ComputerSystem"));
            foreach (var instance in searcher.Get())
            {
                var value = instance.GetPropertyValue("NumberOfLogicalProcessors");
                if (value is uint count && count > 0)
                {
                    return (int)count;
                }
            }
        }
        catch (Exception)
        {
            // 查询失败回退进程可见核心数（回退进程可见核心数）。
        }

        return Environment.ProcessorCount;
    }
}
