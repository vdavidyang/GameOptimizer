namespace GameOptimizer.Core.CrossClean;

/// <summary>
/// Cross 目录的文件系统访问面（枚举 / 属性 / 长度 / 删除）。
/// 抽成接缝的理由：reparse point 判别、属性读取失败与"确认前零删除"必须在确定性测试里
/// 注入，而真实符号链接 / junction 的创建需要特权，开发机与 CI 不保证；
/// BCL 实现见 <see cref="PhysicalCrossFileSystem"/>（Core 仍零 Windows 依赖）。
/// </summary>
internal interface ICrossFileSystem
{
    /// <summary>枚举目录的直接子项（完整路径）；目录不可读时抛出。</summary>
    IReadOnlyList<string> EnumerateEntries(string directoryPath);

    /// <summary>读取项属性（只看链接本身，不跟随目标）；项不存在或无权限时抛出。</summary>
    FileAttributes GetAttributes(string path);

    /// <summary>文件字节数；不可读时抛出。</summary>
    long GetFileLength(string path);

    /// <summary>递归删除目录（实现不得跟随 reparse point）。</summary>
    void DeleteDirectory(string path);

    /// <summary>删除单个文件。</summary>
    void DeleteFile(string path);
}

/// <summary>BCL 实现：逐项直白转发，不做目标校验（校验与计划在 <see cref="CrossCacheService"/>）。</summary>
internal sealed class PhysicalCrossFileSystem : ICrossFileSystem
{
    public static PhysicalCrossFileSystem Instance { get; } = new();

    public IReadOnlyList<string> EnumerateEntries(string directoryPath) =>
        Directory.GetFileSystemEntries(directoryPath);

    public FileAttributes GetAttributes(string path) => File.GetAttributes(path);

    public long GetFileLength(string path) => new FileInfo(path).Length;

    public void DeleteDirectory(string path) => Directory.Delete(path, recursive: true);

    public void DeleteFile(string path) => File.Delete(path);
}
