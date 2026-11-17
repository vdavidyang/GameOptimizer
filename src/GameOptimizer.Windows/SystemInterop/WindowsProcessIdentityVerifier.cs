using System.Runtime.InteropServices;
using System.Text;
using GameOptimizer.Core.Optimization;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 进程映像路径查询适配器（FEAT-18，实现 <see cref="IProcessIdentityVerifier"/> 端口）：
/// 经 <c>OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)</c> + <c>QueryFullProcessImageNameW</c>
/// 读取目标进程的映像全路径 —— 低权限查询（不要求句柄读写），进程退出 / 权限拒绝按结构化失败返回。
/// 查询失败是常态（回调与进程启动天然竞态），不抛出；调用方按"约束不满足"保守跳过该进程并留痕。
/// 声明经源生成封送（<see cref="LibraryImportAttribute"/>）并只从 System32 解析依赖（SEC-04）。
/// </summary>
public sealed partial class WindowsProcessIdentityVerifier : IProcessIdentityVerifier
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    public ProcessIdentityQueryResult GetImagePath(int processId)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, inheritHandle: false, processId);
        if (handle == nint.Zero)
        {
            return ProcessIdentityQueryResult.Failed($"OpenProcess({processId}) 失败（Win32 错误码 {Marshal.GetLastWin32Error()}）");
        }

        try
        {
            // 程序集禁用运行时封送（SEC-04）：缓冲区用 blittable 的 byte[]，UTF-16 手工解码。
            const int maxChars = 1024;
            var buffer = new byte[maxChars * 2];
            var length = (uint)maxChars;
            if (!QueryFullProcessImageNameW(handle, 0, buffer, ref length))
            {
                return ProcessIdentityQueryResult.Failed($"QueryFullProcessImageName({processId}) 失败（Win32 错误码 {Marshal.GetLastWin32Error()}）");
            }

            return ProcessIdentityQueryResult.Ok(Encoding.Unicode.GetString(buffer, 0, (int)length * 2));
        }
        finally
        {
            _ = CloseHandle(handle);
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageNameW(
        nint processHandle,
        uint flags,
        [Out] byte[] executableImageName,
        ref uint lpdwSize);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
