using System.Diagnostics;
using GameOptimizer.Core.Logging;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 日志追加器的跨进程临界区（LOG-02）："大小检查 → 轮转 → 追加"全过程由同目录锁文件
/// （<c>&lt;日志&gt;.lock</c>）的独占句柄串行 —— 轮转不再发生在追加句柄之外。
/// 锁等待有界：拿不到锁时明确失败并计入可见统计，不无限阻塞回调。
/// 多进程竞态用 <see cref="GameOptimizer.LogRaceHelper"/>（Core.Tests 经 ProjectReference 传递构建，
/// 从测试输出目录启动）驱动真实的 <see cref="ReliableFileAppender"/>：三个独立进程同时冲过轮转阈值，
/// 断言最终代际序列合法、每行完整、无丢行 / 重复轮转。
/// </summary>
[Trait("Category", "Process")]
public sealed class ReliableFileAppenderCrossProcessTests : IDisposable
{
    private readonly string _directory;
    private readonly string _filePath;

    public ReliableFileAppenderCrossProcessTests()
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
    [Trait("Category", "Concurrency")]
    public void Append_LockHeldByAnotherProcess_FailsWithinBudgetAndCountsTheFailure()
    {
        // 预算 = attempts × delay ≈ 20 ms：另一进程持有锁文件时明确失败，不无限等待。
        var appender = new ReliableFileAppender(_filePath, maxBytes: 100, maxBackups: 2, appendAttempts: 2, TimeSpan.FromMilliseconds(10));
        using (var externalLock = new FileStream($"{_filePath}.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var outcome = appender.Append(["这一行必须等到锁"]);

            Assert.False(outcome.Succeeded);
            Assert.Contains("等待日志写入锁超时", outcome.Error);
            // 没拿到锁就没发生任何写入：日志文件（和它的轮转代）都不存在。
            Assert.False(File.Exists(_filePath));
            Assert.False(File.Exists($"{_filePath}.1"));
        }

        // 释放锁后下一次写入恢复成功；失败计入可见统计（selfcheck[日志写入] 的数据源）。
        var recovery = appender.Append(["这一行必须等到锁"]);
        Assert.True(recovery.Succeeded);

        var statistics = appender.Statistics;
        Assert.Equal(1, statistics.FailedWrites);
        Assert.Equal(1, statistics.SucceededWrites);
        Assert.Contains("等待日志写入锁超时", statistics.LastFailureError);
    }

    [Fact]
    [Trait("Category", "Concurrency")]
    public void Append_LockFileIsLongLivedAndNeverRotated()
    {
        var appender = new ReliableFileAppender(_filePath, maxBytes: 100, maxBackups: 2);
        for (var i = 0; i < 30; i++)
        {
            Assert.True(appender.Append([$"line-{i}"]).Succeeded);
        }

        // 轮转照常发生（.1 / .2 存在），锁文件既不轮转也不被清理。
        Assert.True(File.Exists($"{_filePath}.1"));
        Assert.True(File.Exists($"{_filePath}.2"));
        Assert.True(File.Exists($"{_filePath}.lock"));
        Assert.False(File.Exists($"{_filePath}.lock.1"));
        Assert.Equal(0, appender.Statistics.RotationFailures);
    }

    [Fact]
    [Trait("Category", "Concurrency")]
    public void Append_ThreeProcessesRacingPastRotationThreshold_KeepEveryLineExactlyOnce()
    {
        // LOG-02 验收：至少一个真实多进程测试同时制造轮转阈值。阈值 200 字节（每行约 8 字节，
        // 120 行 ≈ 5 次轮转），三个独立进程并发追加 —— 无跨进程临界区时会发生重复轮转 / 代际覆盖。
        // 备份份数给足（40），全部代际都被保留：重复轮转的后果不会被保留策略的正常剪枝掩盖，
        // 表现为丢行或跨代际重复，被唯一性 + 总数断言抓住。
        const int childCount = 3;
        const int linesPerChild = 40;
        const int maxBackups = 40;
        var helperPath = Path.Combine(AppContext.BaseDirectory, "GameOptimizer.LogRaceHelper.exe");
        Assert.True(File.Exists(helperPath), $"竞态辅助 exe 未随测试输出：{helperPath}");

        var children = Enumerable.Range(0, childCount).Select(index =>
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = helperPath,
                // REL-02 远端 runner 取证：轮转链（40 次改名）在 Defender 扫描下可能拖过
                // 默认 500 ms 等待上限（20 × 25 ms）—— 传入加宽预算（40 × 150 = 6 s），
                // 产品默认值不变（有界等待由 Append_LockHeldByAnotherProcess 用例锁定）。
                Arguments = $"{_filePath} {linesPerChild} 200 {index} {maxBackups} 40 150",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardError = true,
            };
            return Process.Start(startInfo)!;
        }).ToList();

        try
        {
            foreach (var child in children)
            {
                Assert.True(child.WaitForExit(60_000), $"子进程 {child.Id} 未在时限内退出");
                Assert.True(child.ExitCode == 0,
                    $"子进程 {child.Id} 退出码 {child.ExitCode}，stderr：{child.StandardError.ReadToEnd()}");
            }
        }
        finally
        {
            foreach (var child in children)
            {
                child.Dispose();
            }
        }

        // 全部代际（main + .1..40）逐行读取：每行完整、格式合法；120 行恰好各出现一次
        // —— 丢行 / 重复轮转造成的代际覆盖都会破坏该计数或唯一性。
        var lines = new List<string>();
        foreach (var path in new[] { _filePath }.Concat(Enumerable.Range(1, maxBackups).Select(i => $"{_filePath}.{i}")))
        {
            if (File.Exists(path))
            {
                lines.AddRange(File.ReadLines(path));
            }
        }

        Assert.Equal(childCount * linesPerChild, lines.Count);
        Assert.All(lines, line => Assert.Matches(@"^\d+-l\d+$", line));
        Assert.Equal(childCount * linesPerChild, lines.Distinct().Count());
        Assert.All(Enumerable.Range(0, childCount), index =>
            Assert.Equal(linesPerChild, lines.Count(line => line.StartsWith($"{index}-l", StringComparison.Ordinal))));
    }
}
