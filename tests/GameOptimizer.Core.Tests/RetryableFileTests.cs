using System.Diagnostics;
using GameOptimizer.Core.IO;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 共享文件 I/O 重试管道（MAINT-07）的直接用例：重试窗口边界（attempts 次尝试之间恰好
/// attempts-1 次等待）、非共享冲突不重试（确定性失败立即上抛 / 立即定性）、共享冲突矩阵
/// （32 / 33 经 HResult 低 16 位掩码判定）、自有临时文件清理（存在 / 缺失 / 被占用均不抛出）。
/// 失败注入用真实句柄并经 Win32 探针取证：**源**被 FileShare.Read 占用 → 替换报
/// ERROR_SHARING_VIOLATION（32，可重试）；**目标**被占用 → ERROR_ACCESS_DENIED（5，确定性失败）。
/// </summary>
public sealed class RetryableFileTests : IDisposable
{
    private readonly string _directory;

    public RetryableFileTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "go-core-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // ---- ReadTextWithRetry ----

    [Fact]
    public void ReadTextWithRetry_Success_ReturnsContentWithoutError()
    {
        var path = Path.Combine(_directory, "settings.json");
        File.WriteAllText(path, "内容");

        var (text, error) = RetryableFile.ReadTextWithRetry(path, attempts: 3, TimeSpan.Zero);

        Assert.Equal("内容", text);
        Assert.Null(error);
    }

    [Fact]
    public void ReadTextWithRetry_MissingFile_ReturnsImmediatelyWithLastError()
    {
        // 缺失文件是稳定结局，不应把 CFG-03 的 Missing 判定拖过重试窗口。
        var path = Path.Combine(_directory, "missing.json");
        var watch = Stopwatch.StartNew();

        var (text, error) = RetryableFile.ReadTextWithRetry(path, attempts: 3, TimeSpan.FromMilliseconds(30));

        Assert.Null(text);
        Assert.IsType<FileNotFoundException>(error);
        Assert.True(watch.ElapsedMilliseconds < 30, $"稳定缺失不应进入重试等待：实测 {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void ReadTextWithRetry_DirectoryAtPath_ReturnsImmediatelyWithDirectoryError()
    {
        var path = Path.Combine(_directory, "directory.json");
        Directory.CreateDirectory(path);
        var watch = Stopwatch.StartNew();

        var (text, error) = RetryableFile.ReadTextWithRetry(path, attempts: 3, TimeSpan.FromMilliseconds(30));

        Assert.Null(text);
        Assert.IsType<UnauthorizedAccessException>(error);
        Assert.True(watch.ElapsedMilliseconds < 30, $"目录占位不应进入重试等待：实测 {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void ReadTextWithRetry_SingleAttempt_DoesNotSleep()
    {
        // 边界：attempts = 1 时最后一次失败后不再等待（等待只发生在尝试之间）。
        var path = Path.Combine(_directory, "missing.json");
        var watch = Stopwatch.StartNew();

        RetryableFile.ReadTextWithRetry(path, attempts: 1, TimeSpan.FromMilliseconds(500));

        Assert.True(watch.ElapsedMilliseconds < 500, $"单次尝试不应进入等待：实测 {watch.ElapsedMilliseconds} ms");
    }

    // ---- IsRetryable / IsSharingConflict ----

    [Fact]
    public void IsRetryable_ClassifiesTransientIoFailuresOnly()
    {
        Assert.True(RetryableFile.IsRetryable(new IOException("共享冲突")));
        Assert.True(RetryableFile.IsRetryable(new UnauthorizedAccessException("拒绝访问")));
        Assert.True(RetryableFile.IsRetryable(new System.Security.SecurityException()));
        Assert.False(RetryableFile.IsRetryable(new ArgumentException("路径非法")));
        Assert.False(RetryableFile.IsRetryable(new InvalidOperationException()));
    }

    [Fact]
    public void IsSharingConflict_MatchesWin32SharingAndLockViolationsOnly()
    {
        // ERROR_SHARING_VIOLATION = 32 / ERROR_LOCK_VIOLATION = 33（含经 HRESULT 高位掩码后的低 16 位）。
        Assert.True(RetryableFile.IsSharingConflict(new IOException("m", 32)));
        Assert.True(RetryableFile.IsSharingConflict(new IOException("m", 33)));
        Assert.True(RetryableFile.IsSharingConflict(new IOException("m", unchecked((int)0x80070020))));
        Assert.False(RetryableFile.IsSharingConflict(new IOException("m", 5)));
        Assert.False(RetryableFile.IsSharingConflict(new FileNotFoundException("缺失")));
        Assert.False(RetryableFile.IsSharingConflict(new UnauthorizedAccessException()));
        Assert.False(RetryableFile.IsSharingConflict(new ArgumentException("m")));
    }

    // ---- MoveWithRetry ----

    [Fact]
    public void MoveWithRetry_ReplacesTargetAndRemovesSource()
    {
        var source = Path.Combine(_directory, "a.tmp");
        var target = Path.Combine(_directory, "target.json");
        File.WriteAllText(source, "新内容");
        File.WriteAllText(target, "旧内容");

        RetryableFile.MoveWithRetry(source, target, attempts: 3, TimeSpan.Zero);

        Assert.Equal("新内容", File.ReadAllText(target));
        Assert.False(File.Exists(source));
    }

    [Fact]
    public void MoveWithRetry_NonConflictFailure_ThrowsImmediatelyWithoutRetrying()
    {
        // 源文件缺失（FileNotFoundException，HRESULT 低 16 位 = 2）不是共享冲突：
        // 等待也无用，第一次尝试立即上抛（不被吞、不反复等待）。
        var watch = Stopwatch.StartNew();

        Assert.ThrowsAny<Exception>(() =>
            RetryableFile.MoveWithRetry("missing-source.tmp", Path.Combine(_directory, "t.json"), attempts: 3, TimeSpan.FromMilliseconds(150)));

        Assert.True(watch.ElapsedMilliseconds < 150, $"非共享冲突不应重试：实测 {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void MoveWithRetry_TargetHeldByReader_ThrowsImmediatelyAsDenied()
    {
        // Windows 语义（经 ctypes 探针取证）：目标被读者以 FileShare.Read 占用时 MoveFileEx
        // 报 ERROR_ACCESS_DENIED（5）→ UnauthorizedAccessException，是确定性失败，不进入重试。
        var source = Path.Combine(_directory, "a.tmp");
        var target = Path.Combine(_directory, "target.json");
        File.WriteAllText(source, "新内容");
        File.WriteAllText(target, "旧内容");

        var watch = Stopwatch.StartNew();
        using (var reader = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<Exception>(() =>
                RetryableFile.MoveWithRetry(source, target, attempts: 3, TimeSpan.FromMilliseconds(150)));
        }

        Assert.True(watch.ElapsedMilliseconds < 150, $"确定性失败不应重试：实测 {watch.ElapsedMilliseconds} ms");
        Assert.Equal("旧内容", File.ReadAllText(target));
    }

    [Fact]
    public void MoveWithRetry_ConflictBeyondWindow_ThrowsAfterLastAttempt()
    {
        // 源文件被读者以 FileShare.Read 占用（同口径探针取证）：替换报 ERROR_SHARING_VIOLATION（32）
        // → IOException，进入重试判定；attempts = 1 意味着无预算，第一次冲突直接上抛（不被吞）。
        var source = Path.Combine(_directory, "a.tmp");
        var target = Path.Combine(_directory, "target.json");
        File.WriteAllText(source, "新内容");
        File.WriteAllText(target, "旧内容");

        using var reader = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);

        Assert.ThrowsAny<IOException>(() =>
            RetryableFile.MoveWithRetry(source, target, attempts: 1, TimeSpan.Zero));
    }

    [Fact]
    [Trait("Category", "Concurrency")]
    public void MoveWithRetry_ConflictClearsWithinWindow_SucceedsOnRetry()
    {
        // 冲突（源被占用）在窗口内解除（80 ms 后释放）→ 后续尝试成功。
        // 释放经专用线程执行（REL-02 远端 runner 取证：并行套件占满线程池时，Task.Delay 的
        // 续体会被饿到重试预算之外才释放 —— 540 ms 预算在 CI runner 上翻车一次；专用线程不依赖
        // 池线程调度），预算加宽到 10 × 150 = 1500 ms（释放时刻约 19 倍裕量）。
        // 语义不变：窗口内解除冲突 → 同一次调用重试成功。
        var source = Path.Combine(_directory, "a.tmp");
        var target = Path.Combine(_directory, "target.json");
        File.WriteAllText(source, "新内容");
        File.WriteAllText(target, "旧内容");

        var reader = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var releaser = new Thread(() =>
            {
                Thread.Sleep(80); // TEST-06：模拟外部阻塞（读者短占源文件后释放），不是等待结果——
                                  // 结果由替换重试窗口与释放的实际时序自然决定。
                reader.Dispose();
            })
            {
                IsBackground = true,
            };
            releaser.Start();

            RetryableFile.MoveWithRetry(source, target, attempts: 10, TimeSpan.FromMilliseconds(150));
        }
        finally
        {
            reader.Dispose();
        }

        Assert.Equal("新内容", File.ReadAllText(target));
        Assert.False(File.Exists(source));
    }

    // ---- DeleteOwnTempFile ----

    [Fact]
    public void DeleteOwnTempFile_ExistingFile_IsDeleted()
    {
        var tempPath = Path.Combine(_directory, "settings.json.1-abc.tmp");
        File.WriteAllText(tempPath, "半成品");

        RetryableFile.DeleteOwnTempFile(tempPath);

        Assert.False(File.Exists(tempPath));
    }

    [Fact]
    public void DeleteOwnTempFile_MissingPath_DoesNotThrow()
    {
        RetryableFile.DeleteOwnTempFile(Path.Combine(_directory, "never-created.tmp"));
    }

    [Fact]
    public void DeleteOwnTempFile_LockedByOtherProcess_DoesNotThrowAndKeepsResidue()
    {
        // 清理失败（句柄占用）是文档化降级：唯一命名残留不阻塞下一次写入，绝不掩盖主流程结果。
        var tempPath = Path.Combine(_directory, "settings.json.2-def.tmp");
        File.WriteAllText(tempPath, "半成品");
        using (var holder = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            RetryableFile.DeleteOwnTempFile(tempPath);
            Assert.True(File.Exists(tempPath));
        }

        File.Delete(tempPath);
    }
}
