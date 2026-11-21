using GameOptimizer.Core.Logging;

// 用法（LOG-02 多进程轮转竞态测试）：
//   GameOptimizer.LogRaceHelper <日志路径> <追加行数> <轮转阈值字节> <子进程序号> <备份份数> [重试次数 等待毫秒]
// 以真实的 ReliableFileAppender 逐行追加 "<序号>-l<行号>"，全部成功退出 0；
// 任一失败把错误写到 stderr 并退出 1（测试端断言零失败）。
// 备份份数由测试传入且足够大（保留全部代际），使"重复轮转 / 代际覆盖"表现为丢行或重复，而不是被保留策略掩盖。
// 可选第 6/7 参为追加重试次数与每次等待毫秒：CI runner 上轮转链（40 次改名）可能被
// Defender 扫描拖过默认 500 ms 等待上限（REL-02 演练取证），测试端传入加宽预算 ——
// 产品默认值不变（有界等待、明确失败是 LOG-02 的既有契约，由单进程预算用例锁定）。
if (args.Length is not (5 or 7)
    || !long.TryParse(args[2], out var maxBytes)
    || !int.TryParse(args[1], out var lineCount)
    || !int.TryParse(args[4], out var maxBackups))
{
    Console.Error.WriteLine("用法：GameOptimizer.LogRaceHelper <日志路径> <追加行数> <轮转阈值字节> <子进程序号> <备份份数> [重试次数 等待毫秒]");
    return 2;
}

int attempts = ReliableFileAppender.DefaultAppendAttempts;
var retryDelay = ReliableFileAppender.DefaultAppendRetryDelay;
if (args.Length == 7)
{
    if (!int.TryParse(args[5], out attempts) || !int.TryParse(args[6], out var delayMs))
    {
        Console.Error.WriteLine("用法：GameOptimizer.LogRaceHelper <日志路径> <追加行数> <轮转阈值字节> <子进程序号> <备份份数> [重试次数 等待毫秒]");
        return 2;
    }

    retryDelay = TimeSpan.FromMilliseconds(delayMs);
}

var appender = new ReliableFileAppender(args[0], maxBytes, maxBackups, attempts, retryDelay);
for (var i = 0; i < lineCount; i++)
{
    var outcome = appender.Append([$"{args[3]}-l{i}"]);
    if (!outcome.Succeeded)
    {
        Console.Error.WriteLine($"append 失败（行 {i}）：{outcome.Error}");
        return 1;
    }
}

return 0;
