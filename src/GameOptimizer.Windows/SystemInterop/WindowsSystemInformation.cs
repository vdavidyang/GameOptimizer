using System.Diagnostics;
using System.Management;
using GameOptimizer.Core.Optimization;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 系统信息适配器：逻辑核心数优先经 WMI Win32_ComputerSystem 读取物理机总数
/// （与 CIM 查询一致，$env:NUMBER_OF_PROCESSORS 上限 64 且不可靠）；
/// 查询失败 / 超时回退进程可见核心数。
/// WMI 入口统一经 <see cref="WmiNamespaces.OpenCimV2"/> 打开（30 秒操作超时，RES-02），
/// 且整次读取再有等待上限：本适配器位于反作弊优化回调热路径，WMI 服务挂起时
/// 不得让每个被触发优化的进程启动都留下一个无限期阻塞的 Worker。
/// </summary>
public sealed class WindowsSystemInformation : ISystemInformation
{
    private readonly Func<int?> _read;
    private readonly TimeSpan _readTimeout;

    public WindowsSystemInformation()
        : this(ReadLogicalProcessorCount, WmiNamespaces.OperationTimeout)
    {
    }

    /// <summary>测试接缝：注入 WMI 读取实现与等待上限，确定性验证"挂起的 WMI 按上限返回并回退"。</summary>
    internal WindowsSystemInformation(Func<int?> read, TimeSpan readTimeout)
    {
        _read = read;
        _readTimeout = readTimeout;
    }

    public int GetLogicalProcessorCount()
    {
        var count = ReadBounded(_read, _readTimeout);
        return count is > 0 ? count.Value : Environment.ProcessorCount;
    }

    /// <summary>经统一工厂打开 cimv2 并读取 Win32_ComputerSystem 的逻辑处理器总数；查询失败返回 null（回退语义）。</summary>
    private static int? ReadLogicalProcessorCount()
    {
        try
        {
            var scope = WmiNamespaces.OpenCimV2();
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT NumberOfLogicalProcessors FROM Win32_ComputerSystem"), WmiNamespaces.NewEnumerationOptions());
            using var results = searcher.Get();
            foreach (var instance in results)
            {
                using (instance)
                {
                    var value = instance.GetPropertyValue("NumberOfLogicalProcessors");
                    if (value is uint count && count > 0)
                    {
                        return (int)count;
                    }
                }
            }
        }
        catch (Exception)
        {
            // 查询失败回退进程可见核心数。
        }

        return null;
    }

    /// <summary>
    /// 在独立后台线程执行一次读取并最多等待 <paramref name="readTimeout"/>。
    /// scope 的 30 秒操作超时覆盖绝大多数 WMI 挂起，这里再给不受 scope 超时约束的挂起点一个上界：
    /// 超时后放弃等待并按回退语义返回；被放弃的线程是后台线程，进程退出即回收。
    /// </summary>
    private static int? ReadBounded(Func<int?> read, TimeSpan readTimeout)
    {
        int? result = null;
        var completed = false;
        var gate = new object();

        var thread = new Thread(() =>
        {
            int? value = null;
            try
            {
                value = read();
            }
            catch (Exception)
            {
                // 读取失败与 WMI 查询失败同义：交由调用方回退。
            }
            finally
            {
                lock (gate)
                {
                    result = value;
                    completed = true;
                    Monitor.Pulse(gate);
                }
            }
        })
        {
            IsBackground = true,
            Name = "GameOptimizer.CimV2Reader",
        };

        thread.Start();

        var stopwatch = Stopwatch.StartNew();
        lock (gate)
        {
            while (!completed)
            {
                // Monitor.Wait 允许虚假唤醒，按剩余额度重新等待，保证整体不超过上限。
                var remaining = readTimeout - stopwatch.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    return null;
                }

                Monitor.Wait(gate, remaining);
            }

            return result;
        }
    }
}
