using System.Reflection;

namespace GameOptimizer.Core;

/// <summary>
/// 产品版本解析的唯一实现（MAINT-07 收敛：原 <c>DiagnosticsService</c> 与
/// <c>StateSnapshotCapture</c> 各持一份逐字拷贝）：入口程序集版本（Worker / App 各自的版本），
/// 无法解析（如测试宿主没有产品入口程序集）时回退 Core 程序集版本，再不可得则 <c>"0.0.0"</c>。
/// </summary>
public static class ProductVersion
{
    public static string Resolve() =>
        Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3)
        ?? typeof(ProductVersion).Assembly.GetName().Version?.ToString(3)
        ?? "0.0.0";
}
