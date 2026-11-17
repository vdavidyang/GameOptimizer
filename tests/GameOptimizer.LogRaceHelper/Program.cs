using GameOptimizer.Core.Logging;

// 用法（LOG-02 多进程轮转竞态测试）：
//   GameOptimizer.LogRaceHelper <日志路径> <追加行数> <轮转阈值字节> <子进程序号> <备份份数>
// 以真实的 ReliableFileAppender 逐行追加 "<序号>-l<行号>"，全部成功退出 0；
// 任一失败把错误写到 stderr 并退出 1（测试端断言零失败）。
// 备份份数由测试传入且足够大（保留全部代际），使"重复轮转 / 代际覆盖"表现为丢行或重复，而不是被保留策略掩盖。
if (args.Length != 5
    || !long.TryParse(args[2], out var maxBytes)
    || !int.TryParse(args[1], out var lineCount)
    || !int.TryParse(args[4], out var maxBackups))
{
    Console.Error.WriteLine("用法：GameOptimizer.LogRaceHelper <日志路径> <追加行数> <轮转阈值字节> <子进程序号> <备份份数>");
    return 2;
}

var appender = new ReliableFileAppender(args[0], maxBytes, maxBackups);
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
