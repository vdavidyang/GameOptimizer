using System.Text;
using GameOptimizer.Core.Logging;
using Microsoft.Extensions.Logging;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 统一文件日志的写入可靠性（LOG-01）：共享冲突有界重试、整批写入、轮转与追加同一临界区、
/// 轮转失败继续追加且留下可见记录、失败计数可被 selfcheck 读取。
/// 全部走用例自建的临时目录，不触碰 %ProgramData%。
/// </summary>
public sealed class FileLoggerProviderTests : IDisposable
{
    private readonly string _directory;
    private readonly string _filePath;

    public FileLoggerProviderTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "go-core-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _filePath = Path.Combine(_directory, "worker.log");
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

    [Fact]
    public void Log_WritesOneUtf8NoBomLineWithPrefixAndAppendsWithoutTruncating()
    {
        File.WriteAllText(_filePath, "[existing] 旧行" + Environment.NewLine, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        var provider = CreateProvider();
        ILogger logger = provider.CreateLogger("Test");

        logger.LogInformation("第一条中文日志 {Value}", 42);

        var bytes = File.ReadAllBytes(_filePath);
        Assert.False(bytes is [0xEF, 0xBB, 0xBF, ..], "统一日志必须是 UTF-8 无 BOM");
        var lines = File.ReadAllLines(_filePath);
        Assert.Equal(2, lines.Length);
        Assert.Equal("[existing] 旧行", lines[0]);
        Assert.StartsWith("[", lines[1]);
        Assert.Contains("[INFO] [Test] 第一条中文日志 42", lines[1]);
    }

    [Fact]
    public void Log_BelowMinimumLevel_WritesNothing()
    {
        var provider = new FileLoggerProvider(new FileLoggerOptions { FilePath = _filePath, MinimumLevel = LogLevel.Warning });
        var logger = provider.CreateLogger("Test");

        logger.LogInformation("被过滤的信息级日志");

        Assert.False(File.Exists(_filePath));
        Assert.Equal(0, provider.GetWriteStatistics().SucceededWrites);
    }

    [Fact]
    public void Log_WhileAnotherWriterHoldsTheFile_FailsWithinBoundedRetriesAndIsReportedOnTheNextWrite()
    {
        var provider = CreateProvider(appendAttempts: 3, retryDelay: TimeSpan.FromMilliseconds(10));
        var logger = provider.CreateLogger("Test");
        logger.LogInformation("基线行");
        var before = File.ReadAllText(_filePath);

        // 竞争者按"不配合的旧写者"打开（FileShare.ReadWrite）：我们自己的 FileShare.Read 必须挡住它。
        using (var competitor = new FileStream(_filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        {
            logger.LogInformation("被挡住的这一行");
        }

        // 未写入任何内容：既没有半行也没有截断。
        Assert.Equal(before, File.ReadAllText(_filePath));
        var statistics = provider.GetWriteStatistics();
        Assert.True(statistics.FailedWrites >= 1);
        Assert.False(string.IsNullOrWhiteSpace(statistics.LastFailureError));

        // 共享冲突只是暂时状态：竞争者退出后的下一次成功写入必须在日志里留下失败记录，不再静默。
        logger.LogInformation("恢复后的这一行");

        var lines = File.ReadAllLines(_filePath);
        Assert.Contains(lines, line => line.Contains("[WARN] [GameOptimizer.Log] 日志写入失败", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("[INFO] [Test] 恢复后的这一行", StringComparison.Ordinal));
        Assert.Equal(1, provider.GetWriteStatistics().FailedWrites);
    }

    [Fact]
    public async Task Log_TwoProvidersConcurrently_KeepEveryLineComplete()
    {
        // Worker 每次回调都是独立进程：两条回调同时追加同一个 worker.log 时既不能丢行，也不能交错出半行。
        var first = CreateProvider(appendAttempts: 200, retryDelay: TimeSpan.FromMilliseconds(10));
        var second = CreateProvider(appendAttempts: 200, retryDelay: TimeSpan.FromMilliseconds(10));
        var firstLogger = first.CreateLogger("Test");
        var secondLogger = second.CreateLogger("Test");

        var a = Task.Run(() => WriteRange(firstLogger, "a"));
        var b = Task.Run(() => WriteRange(secondLogger, "b"));

        await Task.WhenAll(a, b).WaitAsync(TimeSpan.FromSeconds(30));

        var lines = File.ReadAllLines(_filePath);
        Assert.Equal(80, lines.Length);
        Assert.All(lines, line => Assert.Matches(@"^\[\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}\] \[INFO\] \[Test\] (a|b)-\d{2}$", line));
        Assert.Equal(80, lines.Select(line => line[(line.LastIndexOf(' ') + 1)..]).Distinct().Count());
    }

    [Fact]
    public void Log_PastSizeCap_RotatesIntoOneAndTwoBackups()
    {
        // 与既有口径一致：5 MB 上限在测试接缝里缩小为 400 字节，仍是 2 份备份，文件名仍是 .1 / .2。
        var provider = CreateProvider(maxBytes: 400, maxBackups: 2);
        var logger = provider.CreateLogger("Test");

        WriteFiller(logger, "f", 1, 4); // 4 行约 420 字节，已超过上限
        Assert.True(new FileInfo(_filePath).Length > 400);

        logger.LogInformation("newer"); // 写入前触发轮转：原文件 → .1
        Assert.Equal(4, File.ReadLines($"{_filePath}.1").Count());
        Assert.Contains("f1", File.ReadAllText($"{_filePath}.1"));
        Assert.Contains("newer", File.ReadAllText(_filePath));

        WriteFiller(logger, "g", 1, 4); // 当前文件再次超过上限
        logger.LogInformation("latest"); // 第二次轮转：.1 → .2，当前 → .1

        Assert.Contains("f1", File.ReadAllText($"{_filePath}.2"));
        Assert.Contains("newer", File.ReadAllText($"{_filePath}.1"));
        Assert.DoesNotContain("f1", File.ReadAllText($"{_filePath}.1"));
        Assert.Contains("latest", File.ReadAllText(_filePath));
        Assert.Equal(0, provider.GetWriteStatistics().RotationFailures);
    }

    [Fact]
    public void Log_RotationBlocked_StillAppendsAndLeavesAVisibleFailureRecord()
    {
        // .1 被占成目录：File.Move 必然失败。政策不变 —— 继续追加原文件，宁可暂时超出上限；
        // 与旧实现的差别是轮转失败不再静默，下一次成功写入会留下 WARN 记录。
        var provider = CreateProvider(maxBytes: 400, maxBackups: 2);
        var logger = provider.CreateLogger("Test");
        WriteFiller(logger, "f", 1, 4);
        Directory.CreateDirectory($"{_filePath}.1");

        logger.LogInformation("轮转被挡住后仍要写入");

        Assert.True(new FileInfo(_filePath).Length > 400);
        Assert.Contains("轮转被挡住后仍要写入", File.ReadAllText(_filePath));
        Assert.True(provider.GetWriteStatistics().RotationFailures >= 1);

        logger.LogInformation("恢复记录");

        var lines = File.ReadAllLines(_filePath);
        Assert.Contains(lines, line => line.Contains("日志轮转失败", StringComparison.Ordinal) && line.Contains("[WARN] [GameOptimizer.Log]", StringComparison.Ordinal));
    }

    [Fact]
    public void Log_RotationRetriesWhenReaderReleasesWithinWindow()
    {
        var provider = CreateProvider(maxBytes: 400, maxBackups: 2, appendAttempts: 10, retryDelay: TimeSpan.FromMilliseconds(25));
        var logger = provider.CreateLogger("Test");
        WriteFiller(logger, "f", 1, 4);

        // Deliberately omit FileShare.Delete: this models a reader that can share bytes but still
        // blocks Windows rename. Rotate must use the bounded sharing-conflict retry window.
        var reader = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        try
        {
            var releaser = new Thread(() =>
            {
                Thread.Sleep(80);
                reader.Dispose();
            })
            {
                IsBackground = true,
            };
            releaser.Start();

            logger.LogInformation("读者释放后应完成轮转");
            releaser.Join();
        }
        finally
        {
            reader.Dispose();
        }

        Assert.Contains("f1", File.ReadAllText($"{_filePath}.1"));
        Assert.Contains("读者释放后应完成轮转", File.ReadAllText(_filePath));
        Assert.Equal(0, provider.GetWriteStatistics().RotationFailures);
    }

    [Fact]
    public void Log_RotationReaderHeldPastWindow_ContinuesAppendAndRecordsFailure()
    {
        var provider = CreateProvider(maxBytes: 400, maxBackups: 2, appendAttempts: 3, retryDelay: TimeSpan.FromMilliseconds(10));
        var logger = provider.CreateLogger("Test");
        WriteFiller(logger, "f", 1, 4);

        // A reader without FILE_SHARE_DELETE keeps the generation open for the whole retry
        // budget. Rotation must degrade to RotationError while the current batch is preserved.
        using (var reader = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            logger.LogInformation("读者持续占用时仍要追加");
        }

        Assert.Contains("读者持续占用时仍要追加", File.ReadAllText(_filePath));
        Assert.False(File.Exists($"{_filePath}.1"));
        Assert.True(provider.GetWriteStatistics().RotationFailures >= 1);
    }

    [Fact]
    public void Log_UnwritablePath_NeverThrowsAndCountsEveryFailure()
    {
        // 把目录当文件路径用：每次追加都必然失败。日志写失败不影响主流程，但计数必须如实累加。
        var provider = new FileLoggerProvider(
            new FileLoggerOptions { FilePath = _directory },
            appendAttempts: 2,
            appendRetryDelay: TimeSpan.FromMilliseconds(10));
        var logger = provider.CreateLogger("Test");

        logger.LogInformation("第一次失败");
        logger.LogInformation("第二次失败");

        var statistics = provider.GetWriteStatistics();
        Assert.Equal(2, statistics.FailedWrites);
        Assert.True(statistics.HasFailures);
        Assert.NotNull(statistics.LastFailureAtUtc);
    }

    private FileLoggerProvider CreateProvider(
        long maxBytes = ReliableFileAppender.DefaultMaxBytes,
        int maxBackups = ReliableFileAppender.DefaultMaxBackups,
        int appendAttempts = ReliableFileAppender.DefaultAppendAttempts,
        TimeSpan? retryDelay = null) =>
        new(
            new FileLoggerOptions { FilePath = _filePath, MaxBytes = maxBytes, MaxBackups = maxBackups },
            appendAttempts,
            retryDelay ?? ReliableFileAppender.DefaultAppendRetryDelay);

    /// <summary>每行主日志再配一段填充，凑出可预期的轮转边界（前缀约 25 字节 + 填充 60 字节）。</summary>
    private static void WriteFiller(ILogger logger, string prefix, int from, int count)
    {
        for (var i = from; i < from + count; i++)
        {
            logger.LogInformation("{Name}{Index} {Filler}", prefix, i, new string('x', 60));
        }
    }

    private static void WriteRange(ILogger logger, string prefix)
    {
        for (var i = 0; i < 40; i++)
        {
            logger.LogInformation("{Name}-{Index:00}", prefix, i);
        }
    }
}
