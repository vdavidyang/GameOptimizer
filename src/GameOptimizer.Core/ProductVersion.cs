using System.Reflection;

namespace GameOptimizer.Core;

/// <summary>
/// 产品版本解析的唯一实现（MAINT-07 收敛：原 <c>DiagnosticsService</c> 与
/// <c>StateSnapshotCapture</c> 各持一份逐字拷贝）：入口程序集版本（Worker / App 各自的版本），
/// 无法解析（如测试宿主没有产品入口程序集）时回退 Core 程序集版本，再不可得则 <c>"0.0.0"</c>。
/// MAINT-16：格式规则（三段 <c>ToString(3)</c> + 回退链）同时服务 <see cref="Resolve"/> 与
/// <see cref="ResolveFor"/> —— Worker <c>--version</c>、App 启动日志、关于页 / 工具页呈现、
/// 更新检查 User-Agent 各自锁定自身程序集语义时都经此一处，不再各持同形拷贝。
/// </summary>
public static class ProductVersion
{
    public static string Resolve() => ResolveFor(Assembly.GetEntryAssembly());

    /// <summary>显式指定入口程序集的解析（如 Worker 回调 / App 启动各自锁定自身程序集版本）。</summary>
    public static string ResolveFor(Assembly? entryAssembly) =>
        entryAssembly?.GetName().Version?.ToString(3)
        ?? typeof(ProductVersion).Assembly.GetName().Version?.ToString(3)
        ?? "0.0.0";
}
