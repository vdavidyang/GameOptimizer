using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Profiles;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// FEAT-45 的小型机器级状态文件（可重建的参与计数与恢复目标）。
/// 写入经同目录 <c>scenario-state.json.lock</c>（<see cref="FileShare.None"/>，有界等待）串行 →
/// 唯一临时文件 WriteThrough + <see cref="DurableFile"/> 落盘 → 原子替换；Clear 在同一锁内直接删除（幂等、无 Exists 预检 TOCTOU）。
/// 读取容错分两类：文件确实不存在 → 返回空状态；内容为空 / 非法 JSON / 根值非对象 → 尽力隔离重命名为
/// <c>.corrupt-&lt;时间戳&gt;-&lt;GUID&gt;</c> 并返回安全空状态（不让 0 字节或损坏 JSON 卡死回调）；
/// 读取本身失败（共享占用 / ACL 拒绝等瞬时或权限 IO 错误）→ 有界重试后仍抛出异常，由 Core 调用方折算为零系统写入失败。
/// </summary>
public sealed class JsonGameScenarioStateStore : IGameScenarioStateStore
{
    private const int ReadAttempts = 3;
    private const int ReplaceAttempts = 10;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly TimeSpan DefaultLockTimeout = TimeSpan.FromSeconds(5);

    private readonly string _path;
    private readonly TimeSpan _lockTimeout;
    private readonly TimeSpan _retryDelay;

    public JsonGameScenarioStateStore(string path)
        : this(path, DefaultLockTimeout, TimeSpan.FromMilliseconds(40))
    {
    }

    /// <summary>测试接缝：缩短锁等待与重试间隔。</summary>
    internal JsonGameScenarioStateStore(string path, TimeSpan lockTimeout, TimeSpan retryDelay)
    {
        _path = path;
        _lockTimeout = lockTimeout;
        _retryDelay = retryDelay;
    }

    public GameScenarioState Load()
    {
        using var readLock = AcquireLockOrThrow("读取");
        var (raw, error) = RetryableFile.ReadTextWithRetry(_path, ReadAttempts, _retryDelay);
        if (raw is null)
        {
            if (error is FileNotFoundException)
            {
                return new();
            }

            if (error is not null)
            {
                ExceptionDispatchInfo.Capture(error).Throw();
            }

            throw new IOException($"读取 scenario-state.json 失败：{_path}");
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            QuarantineCorrupt();
            return new();
        }

        try
        {
            var state = JsonSerializer.Deserialize<GameScenarioState>(raw, JsonOptions);
            if (state is null)
            {
                QuarantineCorrupt();
                return new();
            }

            return state.ParticipatingProcesses is null
                ? state with { ParticipatingProcesses = [] }
                : state;
        }
        catch (JsonException)
        {
            QuarantineCorrupt();
            return new();
        }
    }

    public void Save(GameScenarioState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        using var writeLock = AcquireLockOrThrow("写入");
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = $"{_path}.{Environment.ProcessId}-{Guid.NewGuid():N}.tmp";
        try
        {
            var payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(state, JsonOptions));
            using (var stream = DurableFile.CreateTempWriteStream(temp))
            {
                stream.Write(payload);
                DurableFile.FlushToDisk(stream);
            }

            RetryableFile.MoveWithRetry(temp, _path, ReplaceAttempts, _retryDelay);
        }
        finally
        {
            RetryableFile.DeleteOwnTempFile(temp);
        }
    }

    public void Clear()
    {
        using var clearLock = AcquireLockOrThrow("清理");

        // 不做 File.Exists 预检（避免检查后文件已消失的 TOCTOU 竞态）；File.Delete 对不存在路径本身即幂等。
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Delete(_path);
                return;
            }
            catch (FileNotFoundException)
            {
                return;
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }
            catch (IOException ex) when (RetryableFile.IsSharingConflict(ex) && attempt < ReplaceAttempts)
            {
                if (_retryDelay > TimeSpan.Zero)
                {
                    Thread.Sleep(_retryDelay);
                }
            }
        }
    }

    private void QuarantineCorrupt()
    {
        var timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
        var quarantinePath = $"{_path}.corrupt-{timestamp}-{Guid.NewGuid():N}";
        try
        {
            RetryableFile.MoveWithRetry(_path, quarantinePath, ReplaceAttempts, _retryDelay);
        }
        catch (Exception)
        {
            // 隔离是尽力而为：即便源文件此刻被外部句柄占用无法改名，本次仍返回安全空状态；
            // 下一次 Save 会用原子替换覆盖该路径，不会把损坏内容当有效状态使用。
        }
    }

    private FileStream AcquireLockOrThrow(string operation)
    {
        var lockPath = _path + ".lock";
        var directory = Path.GetDirectoryName(lockPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex)
            {
                var remaining = _lockTimeout - elapsed.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    throw new IOException($"等待场景状态锁超时（{_lockTimeout.TotalSeconds:0.#} 秒），{operation}已取消：{lockPath}", ex);
                }

                Thread.Sleep(_retryDelay > TimeSpan.Zero && _retryDelay < remaining ? _retryDelay : remaining);
            }
        }
    }
}
