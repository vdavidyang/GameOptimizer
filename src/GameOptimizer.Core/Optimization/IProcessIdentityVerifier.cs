namespace GameOptimizer.Core.Optimization;

/// <summary>一次进程映像路径查询的结构化结局：查询失败如实返回原因，绝不猜测。</summary>
public sealed record ProcessIdentityQueryResult(bool Succeeded, string? ImagePath, string? Error)
{
    public static ProcessIdentityQueryResult Ok(string imagePath) => new(true, imagePath, null);

    public static ProcessIdentityQueryResult Failed(string error) => new(false, null, error);
}

/// <summary>
/// 进程映像路径查询端口（FEAT-18）：身份约束的运行时核对依据。实现位于 Windows 适配器
/// （<c>QueryFullProcessImageName</c> 属系统 API，Core 保持零 Windows 依赖）。
/// 失败（进程退出、权限拒绝）是常态而非异常，必须结构化返回 —— 调用方按"约束不满足"跳过
/// 该进程并留痕，绝不退化为按进程名优化。
/// </summary>
public interface IProcessIdentityVerifier
{
    /// <summary>读取目标进程的映像全路径；失败时 <see cref="ProcessIdentityQueryResult.Succeeded"/> 为 false。</summary>
    ProcessIdentityQueryResult GetImagePath(int processId);
}
