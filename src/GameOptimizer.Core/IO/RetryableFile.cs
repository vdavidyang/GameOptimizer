using System.Security.Cryptography;
using System.Text;

namespace GameOptimizer.Core.IO;

/// <summary>Revision of observed JSON text, including an explicitly missing file.</summary>
internal sealed record FileRevision(string? ContentHash)
{
    internal static FileRevision? FromRead(string? text, Exception? error) =>
        text is not null
            ? new FileRevision(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))))
            : error is FileNotFoundException ? new FileRevision((string?)null) : null;
}

/// <summary>
/// 有界重试读 / 原子替换 / 共享冲突判定 / 自有临时文件清理的共享管道（MAINT-07）。
/// 配置存储（<c>games.json</c> / <c>profiles.json</c>）、外部文本原子写入（导出 / 报告）与
/// 日志追加器对"跨过杀软扫描 / 并发原子替换 / 临时占用窗口"的重试语义原本各持一份逐字拷贝，
/// 本类是它们的唯一实现——重试窗口、共享冲突判定与失败语义与既有实现逐字节一致
/// （SET-03 / FILE-01 / LOG-01 / LOG-02 的契约矩阵零修改锁定该等价性）。
/// 刻意不做成"文件事务框架"：这里只有被 ≥2 个写入者复用的原语，不合并 <c>games.json.lock</c>
/// 与其他锁、不改变任何轮转 / 备份 / <c>.Invalid</c> 命名契约（AGENTS.md 约束 8）。
/// </summary>
public static class RetryableFile
{
    /// <summary>
    /// 读取文件的有限重试：可重试异常（共享冲突 / 文件系统抖动 / 瞬时权限）跨过等待窗口再试，
    /// 其余异常立即定性为读取失败（不再等待）。文件在重试期间消失由调用方按缺失处理。
    /// </summary>
    /// <returns>成功时 <c>(内容, null)</c>；失败保留最后一次异常类型，供调用方区分缺失与不可读。</returns>
    public static (string? Text, Exception? Error) ReadTextWithRetry(string path, int attempts, TimeSpan delay)
    {
        // File.ReadAllText reports an existing directory as UnauthorizedAccessException,
        // which is otherwise classified as transient by this shared primitive.  A directory
        // at the requested file path is a stable path-level outcome and must not consume the
        // retry window (the same contract as the other explicit path failures below).
        if (Directory.Exists(path))
        {
            return (null, new UnauthorizedAccessException($"The path is a directory: {path}"));
        }

        Exception? lastError = null;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                return (File.ReadAllText(path), null);
            }
            catch (UnauthorizedAccessException ex) when (Directory.Exists(path))
            {
                // The directory may have appeared after the initial path probe.  Keep this
                // stable path outcome out of the transient-permission retry bucket as well.
                lastError = ex;
                break;
            }
            catch (Exception ex) when (IsRetryable(ex))
            {
                lastError = ex;
                if (attempt < attempts && delay > TimeSpan.Zero)
                {
                    Thread.Sleep(delay);
                }
            }
            catch (Exception ex)
            {
                lastError = ex;
                break;
            }
        }

        return (null, lastError);
    }

    /// <summary>
    /// 可重试的读取异常：共享冲突 / 文件系统抖动 / 瞬时权限。
    /// 明确的路径结局（文件、目录或驱动器不存在，以及路径过长）不重试；
    /// 调用方需要据此立即把真正的 FileNotFoundException 定性为 Missing。
    /// </summary>
    public static bool IsRetryable(Exception ex)
    {
        if (ex is FileNotFoundException
            or DirectoryNotFoundException
            or DriveNotFoundException
            or PathTooLongException)
        {
            return false;
        }

        return ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;
    }

    /// <summary>
    /// 共享冲突（ERROR_SHARING_VIOLATION = 32）/ 锁定冲突（ERROR_LOCK_VIOLATION = 33）：
    /// 只有这两种失败值得重试（"另一个进程正在写"，等一会儿就轮到我们）；
    /// 其余失败（路径不可写、磁盘满、文件不存在）重试也无用。
    /// </summary>
    public static bool IsSharingConflict(Exception ex) =>
        ex is IOException && (ex.HResult & 0xFFFF) is 32 or 33;

    /// <summary>
    /// 原子替换：只对共享 / 锁定冲突做有界重试（目标正被读者打开时替换会被拒，瞬时窗口通常
    /// 在一次重试内结束）；磁盘满、权限拒绝等确定性失败立即向上抛出，不反复等待。
    /// </summary>
    public static void MoveWithRetry(string sourcePath, string targetPath, int attempts, TimeSpan delay)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(sourcePath, targetPath, overwrite: true);
                return;
            }
            catch (IOException ex) when (IsSharingConflict(ex) && attempt < attempts)
            {
                if (delay > TimeSpan.Zero)
                {
                    Thread.Sleep(delay);
                }
            }
        }
    }

    /// <summary>
    /// 清理本次写入自己的临时文件；唯一命名（进程 ID + GUID）不会阻塞下一次写入，
    /// 清理失败只留下一个唯一命名文件，不覆盖主流程结果。
    /// </summary>
    public static void DeleteOwnTempFile(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch (Exception)
        {
            // 唯一命名（进程 ID + GUID）不会阻塞下一次写入；清理失败不改变本次写入的结局
            // （被占用的自有临时文件原样留下，等下一次写入用新名字，正确性不受影响）。
        }
    }
}
