using System.Diagnostics;
using System.Text;

namespace GameOptimizer.Core.IO;

/// <summary>
/// 外部文本文件的原子写入单元（FILE-01）：诊断报告导出（FEAT-17）与配置导出（FEAT-03）共用的
/// 唯一"覆盖用户自选路径"实现。目标文件已存在时（保存选择器已向用户确认覆盖），写入不再直接
/// <c>File.WriteAllText</c> —— 那会先截断原文件，再因磁盘满 / 设备错误 / 中途 I/O 失败留下不完整内容。
/// <list type="bullet">
/// <item>同目录创建唯一临时文件（<c>&lt;目标&gt;.&lt;进程 ID&gt;-&lt;GUID&gt;.tmp</c>），完整写入并关闭后
/// 原子替换目标 —— 替换失败时已有目标保持逐字节不动；目标目录不可写时在创建临时文件阶段立即失败，
/// 原文件同样不受影响。</item>
/// <item>失败时清理本次临时文件（唯一命名不会阻塞下一次写入）；目标不存在且写入失败时不留空文件。</item>
/// <item>原子替换只对共享 / 锁定冲突做有界重试（目标正被读者打开的瞬时窗口），磁盘满等确定性失败立即上抛。</item>
/// </list>
/// 编码由调用方传入（两个调用方都是 UTF-8 无 BOM）。异常原样上抛，由调用方折算为用户提示；
/// "取消操作不进入本单元"的既有语义由调用方保证。不与 <c>games.json</c> 的 SET-03 配置写入工作单元
/// 共享代码路径（那是机器级配置的锁 + 备份语义），也不与任何系统状态锁嵌套；仅重试 / 清理原语
/// （<see cref="RetryableFile"/>）与各文件写入者共用一份实现（MAINT-07）。
/// </summary>
public sealed class AtomicTextFileWriter
{
    /// <summary>原子替换的重试次数（仅共享 / 锁定冲突；与配置写入工作单元同一量级：10 × 50 ms）。</summary>
    private const int ReplaceAttempts = 10;

    /// <summary>测试接缝：把替换重试间隔压到零，失败注入用例不必等待默认窗口。</summary>
    internal AtomicTextFileWriter(TimeSpan replaceRetryDelay)
    {
        _replaceRetryDelay = replaceRetryDelay;
    }

    /// <summary>默认构造：共享冲突重试间隔与配置写入工作单元一致。</summary>
    public AtomicTextFileWriter() : this(TimeSpan.FromMilliseconds(50))
    {
    }

    private readonly TimeSpan _replaceRetryDelay;

    /// <summary>
    /// 把文本原子写入目标路径；已存在的文件被整体替换（保存选择器已向用户确认覆盖）。
    /// 失败时已有目标保持原样、不留本次半成品；异常原样上抛。
    /// </summary>
    public void Write(string targetPath, string content, Encoding encoding)
    {
        var tempPath = $"{targetPath}.{Environment.ProcessId}-{Guid.NewGuid():N}.tmp";
        try
        {
            // SET-05：临时文件以 WriteThrough 创建；句柄关闭前显式落盘（writer 缓冲 → 流 → 磁盘），
            // 替换目标之前临时内容已在盘上，断电不再留下零字节 / 截断的"新目标"。
            using (var stream = DurableFile.CreateTempWriteStream(tempPath))
            using (var writer = new StreamWriter(stream, encoding, bufferSize: 1024, leaveOpen: true))
            {
                writer.Write(content);
                writer.Flush();
                DurableFile.FlushToDisk(stream);
            }

            RetryableFile.MoveWithRetry(tempPath, targetPath, ReplaceAttempts, _replaceRetryDelay);
        }
        finally
        {
            RetryableFile.DeleteOwnTempFile(tempPath);
        }
    }

}
