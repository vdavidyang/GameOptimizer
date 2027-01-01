using System.Text.Encodings.Web;
using System.Text.Json;
using GameOptimizer.Core.IO;

namespace GameOptimizer.Core.Snapshot;

/// <summary>
/// 状态快照文件的持久化（FEAT-06）：默认写入机器级数据目录的 <c>snapshots</c> 子目录
/// （随目录的 (OI) 继承声明获得与数据目录一致的 ACL），也接受显式路径供换机导出。
/// 写入原子（唯一临时文件 + 替换）、UTF-8 无 BOM、非 ASCII 不转义（与 games.json 同一口径）；
/// 读取带结构闸：大小上限防压内存、schemaVersion 非当前版本整份拒绝（不"猜"未知格式的内容）。
/// FEAT-12 的 GUI 快照库在此之上增加托管目录内的列表 / 删除与保留策略（默认最近 <see cref="RetentionCount"/> 份）。
/// </summary>
public sealed class StateSnapshotFileStore
{
    /// <summary>数据目录下快照子目录名（依赖目录 ACL 的 (OI) 对子对象继承，与优化事件记录同一声明）。</summary>
    public const string DefaultDirectoryName = "snapshots";

    /// <summary>快照文件大小上限（5 MB；真实快照远小于此，超限按结构闸拒绝而非读入）。</summary>
    public const int MaxFileBytes = 5 * 1024 * 1024;

    /// <summary>托管目录内保留的最近快照份数（FEAT-12；更旧的快照在写入成功后删除并留痕）。</summary>
    public const int RetentionCount = 10;

    /// <summary>基线快照文件名前缀（FEAT-14）：<c>state-baseline-&lt;时间戳&gt;.json</c>，不参与保留淘汰。</summary>
    public const string BaselineFilePrefix = "state-baseline-";

    private const string SnapshotFilePattern = "state-*.json";

    private const string BaselineFilePattern = "state-baseline-*.json";

    /// <summary>原子替换的重试次数（与配置 / 档案 / 导出写入共用 MAINT-07 的有界语义）。</summary>
    private const int ReplaceAttempts = 10;

    /// <summary>原子替换的重试间隔；只等待共享 / 锁定冲突。</summary>
    private static readonly TimeSpan ReplaceRetryDelay = TimeSpan.FromMilliseconds(50);

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _defaultDirectory;

    public StateSnapshotFileStore(string defaultDirectory) => _defaultDirectory = defaultDirectory;

    /// <summary>托管快照目录（列表 / 删除只作用于该目录；显式导出路径不受保留策略约束）。</summary>
    public string DirectoryPath => _defaultDirectory;

    /// <summary>
    /// 默认快照路径（state-时间戳.json）。同一秒内已存在时追加序号，
    /// 避免 GUI 与 CLI 同秒创建时互相覆盖；文件名始终不含用户名 / PID。
    /// </summary>
    public string DefaultPath()
    {
        var baseName = $"state-{DateTime.Now:yyyyMMdd-HHmmss}";
        var path = Path.Combine(_defaultDirectory, baseName + ".json");
        for (var suffix = 2; File.Exists(path); suffix++)
        {
            path = Path.Combine(_defaultDirectory, $"{baseName}-{suffix}.json");
        }

        return path;
    }

    /// <summary>基线快照路径（FEAT-14，state-baseline-时间戳.json）；同秒冲突时与 <see cref="DefaultPath"/> 同一序号规则。</summary>
    public string BaselinePath()
    {
        var baseName = $"state-baseline-{DateTime.Now:yyyyMMdd-HHmmss}";
        var path = Path.Combine(_defaultDirectory, baseName + ".json");
        for (var suffix = 2; File.Exists(path); suffix++)
        {
            path = Path.Combine(_defaultDirectory, $"{baseName}-{suffix}.json");
        }

        return path;
    }

    /// <summary>
    /// 现存基线快照的路径（取最新一份；FEAT-14 的"已存在不重复"判定依据），没有时为 null。
    /// 目录不存在视为没有基线；枚举失败同样返回 null（随后一次写入尝试自会如实给出失败结局）。
    /// </summary>
    public string? FindBaselinePath()
    {
        try
        {
            if (!Directory.Exists(_defaultDirectory))
            {
                return null;
            }

            return new DirectoryInfo(_defaultDirectory)
                .EnumerateFiles(BaselineFilePattern, SearchOption.TopDirectoryOnly)
                .OrderByDescending(file => file.LastWriteTime)
                .ThenByDescending(file => file.Name, StringComparer.Ordinal)
                .FirstOrDefault()?.FullName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public StateSnapshotWriteResult Write(StateSnapshot snapshot, string path)
    {
        string? tempPath = null;
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // 唯一临时文件（SET-03 同一取向）：GUI 与 CLI 同时写入同一路径时不共用临时文件，
            // 也不留下固定的 .tmp 供下一次写入误覆盖。
            tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
            // SET-05：临时文件以 WriteThrough 创建、替换前显式落盘（writer.Dispose 把缓冲推入流，
            // FlushToDisk 再把流缓冲与文件数据推到磁盘）——断电不再留下零字节 / 截断的"新快照"。
            using (var stream = DurableFile.CreateTempWriteStream(tempPath))
            {
                using (var writer = new Utf8JsonWriter(stream, WriterOptions))
                {
                    StateSnapshotJson.Write(writer, snapshot);
                }

                DurableFile.FlushToDisk(stream);
            }

            // SET-03 / MAINT-07：替换只对共享 / 锁定冲突做有界重试；确定性失败立即返回。
            RetryableFile.MoveWithRetry(tempPath, path, ReplaceAttempts, ReplaceRetryDelay);
            tempPath = null;

            var (pruned, failures) = PruneOldSnapshots(path);
            return new StateSnapshotWriteResult(true, path, null, pruned, failures);
        }
        catch (Exception ex)
        {
            if (tempPath is not null)
            {
                RetryableFile.DeleteOwnTempFile(tempPath);
            }
            return new StateSnapshotWriteResult(false, path, $"写入状态快照失败：{ex.Message}");
        }
    }

    /// <summary>列出托管目录内的快照（只读元数据，按写入时间倒序；目录不存在视为空列表）。</summary>
    public StateSnapshotListResult List()
    {
        try
        {
            if (!Directory.Exists(_defaultDirectory))
            {
                return StateSnapshotListResult.Ok([]);
            }

            var files = new DirectoryInfo(_defaultDirectory)
                .EnumerateFiles(SnapshotFilePattern, SearchOption.TopDirectoryOnly)
                .Select(file => new StateSnapshotFileInfo(
                    file.FullName,
                    file.Name,
                    new DateTimeOffset(file.LastWriteTime),
                    file.Length))
                .OrderByDescending(file => file.LastWriteTime)
                .ThenByDescending(file => file.FileName, StringComparer.Ordinal)
                .ToList();
            return StateSnapshotListResult.Ok(files);
        }
        catch (Exception ex)
        {
            return StateSnapshotListResult.Fail($"读取快照目录失败：{ex.Message}");
        }
    }

    /// <summary>删除托管目录内的快照；目录之外的路径一律拒绝（列表之外的路径没有删除入口）。</summary>
    public StateSnapshotDeleteResult DeleteManaged(string path)
    {
        if (!IsManagedPath(path))
        {
            return StateSnapshotDeleteResult.Fail(path, "只能删除数据目录 snapshots 文件夹中的快照");
        }

        var fullPath = Path.GetFullPath(path);
        try
        {
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }

            return new StateSnapshotDeleteResult(true, fullPath);
        }
        catch (Exception ex)
        {
            return StateSnapshotDeleteResult.Fail(fullPath, $"删除状态快照失败：{ex.Message}");
        }
    }

    /// <summary>路径是否为托管目录的直接子文件（只接受列表里出现过的形态）。</summary>
    public bool IsManagedPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_defaultDirectory));
            var fullPath = Path.GetFullPath(path);
            return string.Equals(
                Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(fullPath)),
                directory,
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 托管目录写入成功后收敛保留份数：删除最旧快照。删除失败不推翻本次写入，
    /// 原因随结果返回，由调用方写入日志（留痕）。
    /// </summary>
    private (IReadOnlyList<string> Pruned, IReadOnlyList<string> Failures) PruneOldSnapshots(string writtenPath)
    {
        var pruned = new List<string>();
        var failures = new List<string>();
        if (!IsManagedPath(writtenPath))
        {
            return (pruned, failures);
        }

        var listed = List();
        if (!listed.Succeeded)
        {
            failures.Add(listed.Error ?? "读取快照目录失败");
            return (pruned, failures);
        }

        foreach (var file in listed.Files.Skip(RetentionCount))
        {
            // FEAT-14：基线快照不参与"保留最近 N 份"淘汰，始终保留（非基线快照仍收敛到 RetentionCount 份）。
            if (file.FileName.StartsWith(BaselineFilePrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // 时间戳相同（粗粒度文件系统 / 时钟回拨）时排序可能把刚写入的文件排到末尾：
            // 保留策略永远不删除本次刚写成的快照。
            if (string.Equals(file.Path, writtenPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                File.Delete(file.Path);
                pruned.Add(file.Path);
            }
            catch (Exception ex)
            {
                failures.Add($"{file.Path}：{ex.Message}");
            }
        }

        return (pruned, failures);
    }

    public StateSnapshotReadResult Read(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return StateSnapshotReadResult.Fail(StateSnapshotReadOutcome.NotFound, $"状态快照文件不存在：{path}");
        }

        string raw;
        try
        {
            if (new FileInfo(path).Length > MaxFileBytes)
            {
                return StateSnapshotReadResult.Fail(
                    StateSnapshotReadOutcome.TooLarge,
                    $"状态快照文件超过大小上限（{MaxFileBytes / (1024 * 1024)} MB），已拒绝读取");
            }

            raw = File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            return StateSnapshotReadResult.Fail(StateSnapshotReadOutcome.ReadFailed, $"读取状态快照失败：{ex.Message}");
        }

        try
        {
            using var document = JsonDocument.Parse(raw, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return StateSnapshotReadResult.Fail(StateSnapshotReadOutcome.Corrupt, "状态快照根节点不是对象");
            }

            if (!root.TryGetProperty("schemaVersion", out var versionElement) || !versionElement.TryGetInt32(out var version))
            {
                return StateSnapshotReadResult.Fail(StateSnapshotReadOutcome.Corrupt, "状态快照缺少 schemaVersion（或不是整数）");
            }

            if (version != StateSnapshot.CurrentSchemaVersion)
            {
                return StateSnapshotReadResult.Fail(
                    StateSnapshotReadOutcome.UnsupportedVersion,
                    $"状态快照 schemaVersion={version} 不受支持（当前 {StateSnapshot.CurrentSchemaVersion}）；请使用生成该快照的版本恢复");
            }

            return StateSnapshotReadResult.Ok(StateSnapshotJson.Parse(root)) with { Revision = FileRevision.FromRead(raw, null) };
        }
        catch (JsonException ex)
        {
            return StateSnapshotReadResult.Fail(StateSnapshotReadOutcome.Corrupt, $"状态快照解析失败：{ex.Message}");
        }
        catch (StateSnapshotFormatException ex)
        {
            return StateSnapshotReadResult.Fail(StateSnapshotReadOutcome.Corrupt, $"状态快照结构不符合 v1 格式：{ex.Message}");
        }
    }
}
