namespace GameOptimizer.Core.IO;

/// <summary>
/// 原子写临时文件的"写满并落盘"原语（SET-05）：四个写入者（<c>games.json</c> / <c>profiles.json</c> /
/// 状态快照 / 导出文本）共用的唯一实现。NTFS 默认只记录元数据日志，临时文件若只写缓存就替换，
/// 断电窗口可能出现"目录项已生效、内容零字节 / 截断"——写入目标从此变成打不开的机器级配置 /
/// 恢复用快照。原语把落盘收敛为两个动作：
/// <list type="bullet">
/// <item><see cref="CreateTempWriteStream"/> 以 <see cref="FileOptions.WriteThrough"/> 创建临时流，
/// 写入期间逐次写穿软件缓存；</item>
/// <item><see cref="FlushToDisk"/> 在句柄关闭前调用 <c>Flush(flushToDisk: true)</c>（FlushFileBuffers），
/// 把流缓冲与文件数据 / 元数据全部推到磁盘——失败立即上抛，本次写入视为未完成，调用方照旧
/// 不替换目标、清理临时文件。</item>
/// </list>
/// 只负责"写满并落盘"：锁 / 备份语义仍是 SET-03 配置写入工作单元的职责，重试 / 清理仍是
/// <see cref="RetryableFile"/> 的职责；替换时机的原子性（目标要么旧要么新）不变。
/// 断电行为本身无法在确定性测试中取证：这里只保证落盘调用存在于替换之前（开放风险登记表留条件项）。
/// </summary>
public static class DurableFile
{
    /// <summary>缓冲取 <see cref="File.Create"/> 的默认口径；临时文件只写不读。</summary>
    private const int DefaultBufferSize = 4096;

    /// <summary>
    /// 创建原子写的临时文件流：FileMode.Create + 独占句柄 + <see cref="FileOptions.WriteThrough"/>
    /// （与原 <c>File.Create(tempPath)</c> 的创建 / 覆盖语义一致，仅追加写穿与后续显式落盘）。
    /// </summary>
    public static FileStream CreateTempWriteStream(string tempPath) =>
        new(
            tempPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            DefaultBufferSize,
            FileOptions.WriteThrough);

    /// <summary>
    /// 把流缓冲与文件数据 / 元数据全部落盘；失败立即上抛（调用方按写入失败处理，不替换目标）。
    /// 必须在临时文件句柄关闭、原子替换之前调用。
    /// </summary>
    public static void FlushToDisk(FileStream stream) => stream.Flush(flushToDisk: true);
}
