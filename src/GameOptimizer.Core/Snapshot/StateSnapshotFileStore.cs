using System.Text.Encodings.Web;
using System.Text.Json;

namespace GameOptimizer.Core.Snapshot;

/// <summary>
/// 状态快照文件的持久化（FEAT-06）：默认写入机器级数据目录的 <c>snapshots</c> 子目录
/// （随目录的 (OI) 继承声明获得与数据目录一致的 ACL），也接受显式路径供换机导出。
/// 写入原子（临时文件 + 替换）、UTF-8 无 BOM、非 ASCII 不转义（与 games.json 同一口径）；
/// 读取带结构闸：大小上限防压内存、schemaVersion 非当前版本整份拒绝（不"猜"未知格式的内容）。
/// </summary>
public sealed class StateSnapshotFileStore
{
    /// <summary>数据目录下快照子目录名（依赖目录 ACL 的 (OI) 对子对象继承，与优化事件记录同一声明）。</summary>
    public const string DefaultDirectoryName = "snapshots";

    /// <summary>快照文件大小上限（5 MB；真实快照远小于此，超限按结构闸拒绝而非读入）。</summary>
    public const int MaxFileBytes = 5 * 1024 * 1024;

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _defaultDirectory;

    public StateSnapshotFileStore(string defaultDirectory) => _defaultDirectory = defaultDirectory;

    /// <summary>默认快照路径（state-时间戳.json，秒级时间戳避免同秒覆盖时仍可读）。</summary>
    public string DefaultPath() => Path.Combine(_defaultDirectory, $"state-{DateTime.Now:yyyyMMdd-HHmmss}.json");

    public StateSnapshotWriteResult Write(StateSnapshot snapshot, string path)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = path + ".tmp";
            using (var stream = File.Create(tempPath))
            using (var writer = new Utf8JsonWriter(stream, WriterOptions))
            {
                StateSnapshotJson.Write(writer, snapshot);
            }

            File.Move(tempPath, path, overwrite: true);
            return new StateSnapshotWriteResult(true, path);
        }
        catch (Exception ex)
        {
            return new StateSnapshotWriteResult(false, path, $"写入状态快照失败：{ex.Message}");
        }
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

            return StateSnapshotReadResult.Ok(StateSnapshotJson.Parse(root));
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
