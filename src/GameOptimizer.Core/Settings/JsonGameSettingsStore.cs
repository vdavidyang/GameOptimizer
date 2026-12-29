using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using GameOptimizer.Core.Backup;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.IO;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// 基于 games.json（带版本根对象格式，schemaVersion=1）的配置存储。
/// 解析失败/格式不受支持时回退内置默认并在结果中说明原因，不静默覆盖用户数据。
/// 旧数组格式在加载时自动迁移（P3）：备份原文件（*.Legacy-时间戳.bak）后原子写入新格式；
/// 解析失败时备份为 *.Invalid-时间戳.bak 并保持原文件不动，回退内置默认。
/// <para>写入是配置写入工作单元（SET-03）：跨进程文件锁串行（同目录 <c>games.json.lock</c>，有界等待）→
/// 写前备份（替换既有文件时默认执行，CFG-04：未指定原因记作 <c>Save</c>；锁内完成，失败即取消写回）→
/// 唯一临时文件（进程 ID + GUID，不再共用 <c>games.json.tmp</c>）→
/// 原子替换（只对共享 / 锁定冲突做有界重试）。失败时清理自己的临时文件，原文件与备份保持可恢复。
/// UTF-8 无 BOM；非 ASCII 字符不转义（与既有 games.json 一致，便于用户手编）。</para>
/// <para>锁只覆盖一次配置写入：从不与 WMI 的 <c>Global\GameOptimizer.SystemState</c> 或其他跨进程锁嵌套持有
/// （配置写入返回后，调用方才继续订阅 / 电源计划等系统写入），因此不存在反向锁序。</para>
/// 加载结果带结局分档（CFG-01）：读取失败做有限重试，仍失败时可用本进程内上次成功的配置（last-known-good）
/// 兜底展示，但只有"读取成功"与"文件不存在"两种结局允许调用方把结果写进系统。
/// <para>编解码（schemaVersion 读取 / 条目映射 / 序列化）单点在 <see cref="GameSettingsJsonCodec"/>（MAINT-08）；
/// 本类的同名静态成员只是转发，保持既有调用方（FEAT-03 导出 / 导入、FEAT-11 内嵌配置、FEAT-12 快照）的引用面不变。</para>
/// </summary>
public sealed class JsonGameSettingsStore : IGameSettingsStore
{
    /// <summary>读取尝试次数（瞬时共享冲突 / 杀软扫描窗口通常在一次重试内结束）。</summary>
    private const int ReadAttempts = 3;

    /// <summary>原子替换的重试次数（仅共享 / 锁定冲突；10 × 50 ms 覆盖一次扫描窗口）。</summary>
    private const int ReplaceAttempts = 10;

    /// <summary>备份目标名发生并发碰撞时重新取名的上限。</summary>
    private const int BackupNameAttempts = 10;

    /// <summary>旧数组迁移前备份的命名原因（<c>games.json.Legacy-&lt;yyyyMMdd-HHmmss-fff&gt;-&lt;GUID&gt;.bak</c>）。</summary>
    private const string LegacyBackupReason = SettingsBackupReasons.Legacy;

    /// <summary>普通保存（未显式指定原因）的写前备份原因（CFG-04：替换既有文件时默认备份）。</summary>
    private const string DefaultBackupReason = SettingsBackupReasons.Save;

    /// <summary>配置写入锁的默认等待上限（SET-03）：单次写入是毫秒级，等不到即如实失败，绝不无限等待。</summary>
    private static readonly TimeSpan DefaultWriteLockTimeout = TimeSpan.FromSeconds(5);

    private readonly string _filePath;
    private readonly TimeSpan _readRetryDelay;
    private readonly TimeSpan _writeLockTimeout;
    private readonly TimeSpan _writeRetryDelay;

    /// <summary>本进程内上一次成功读取的配置（只在读取失败时投递，不参与任何写盘）。</summary>
    private OptimizerSettings? _lastKnownGood;

    public JsonGameSettingsStore(string filePath)
        : this(filePath, TimeSpan.FromMilliseconds(40), DefaultWriteLockTimeout, TimeSpan.FromMilliseconds(50))
    {
    }

    /// <summary>测试接缝：可把重试间隔压到零，避免用例为注入的读取失败等待。</summary>
    internal JsonGameSettingsStore(string filePath, TimeSpan readRetryDelay)
        : this(filePath, readRetryDelay, DefaultWriteLockTimeout, TimeSpan.FromMilliseconds(50))
    {
    }

    /// <summary>测试接缝：写锁等待与替换重试间隔可压到毫秒级，用例不必为"有界失败"等满默认窗口。</summary>
    internal JsonGameSettingsStore(string filePath, TimeSpan readRetryDelay, TimeSpan writeLockTimeout, TimeSpan writeRetryDelay)
    {
        _filePath = filePath;
        _readRetryDelay = readRetryDelay;
        _writeLockTimeout = writeLockTimeout;
        _writeRetryDelay = writeRetryDelay;
    }

    public SettingsLoadResult Load() => LoadCore(maintainFile: true);

    public SettingsLoadResult LoadReadOnly() => LoadCore(maintainFile: false);

    private SettingsLoadResult LoadCore(bool maintainFile)
    {
        var (raw, readError) = ReadWithRetry();
        var revision = FileRevision.FromRead(raw, readError);
        if (raw is null)
        {
            // 只有实际打开确认文件缺失才授权默认配置；路径不可达、目录占位及权限错误均不可写。
            if (readError is FileNotFoundException)
            {
                return Defaults("games.json 不存在（已回退内置默认列表）", SettingsLoadOutcome.Missing, code: SettingsLoadReasonCode.FileMissing) with { Revision = revision };
            }

            return Unreadable($"读取 games.json 失败：{readError?.Message}");
        }

        SettingsLoadResult result;
        try
        {
            using var document = JsonDocument.Parse(raw, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            result = document.RootElement.ValueKind switch
            {
                // 旧数组格式：解析并就地迁移（备份原文件后原子写入新格式）。
                JsonValueKind.Array => LoadLegacyArray(document.RootElement, revision, maintainFile),
                // 当前根对象格式。
                JsonValueKind.Object => ParseRootObject(document.RootElement),
                // 其它根节点不受支持：如实回退，不进入对象解析（对象读取 API 对非对象节点会抛异常）。
                _ => Defaults("games.json 根节点不是对象（已回退内置默认列表）", SettingsLoadOutcome.Corrupt, code: SettingsLoadReasonCode.InvalidShape),
            };
            result = result with { Revision = result.Revision ?? revision };
        }
        catch (JsonException ex)
        {
            return LoadCorruptFile(ex, revision, maintainFile) with { Revision = revision };
        }

        if (result.Outcome == SettingsLoadOutcome.Ok)
        {
            _lastKnownGood = result.Settings;
        }

        return result;
    }

    /// <summary>
    /// 读取文件并做有限重试（MAINT-07：共享实现见 <see cref="RetryableFile.ReadTextWithRetry"/>）：
    /// 杀软扫描、并发原子替换、临时锁都可能让一次读取瞬时失败，重试能跨过这些窗口而不必把结果
    /// 降级成"不可用"。文件在重试期间消失由调用方按缺失处理。
    /// </summary>
    private (string? Text, Exception? Error) ReadWithRetry() =>
        RetryableFile.ReadTextWithRetry(_filePath, ReadAttempts, _readRetryDelay);

    /// <summary>
    /// 根对象格式解析：低版本 / 缺失版本保留兼容性警告，高版本 fail-closed；然后对 games / antiCheat 两段逐条映射
    /// （无效条目跳过并警告）。高版本文件原样保留，不备份、不迁移、不作为系统写入依据。
    /// 两段都是显式空数组时是合法空配置（CFG-05：用户主动清空，订阅随之禁用）；
    /// 段缺失或"条目存在但全部无效"仍回退内置默认并记为"内容不可用"（文件在，但按它不是用户配置）。
    /// </summary>
    private SettingsLoadResult ParseRootObject(JsonElement root)
    {
        var warnings = new List<string>();

        var schemaVersion = GameSettingsJsonCodec.ReadSchemaVersion(root);
        if (schemaVersion > OptimizerSettings.CurrentSchemaVersion)
        {
            return Defaults(
                $"games.json 的 schemaVersion={schemaVersion} 高于当前支持版本 {OptimizerSettings.CurrentSchemaVersion}，"
                + "为避免丢失未知字段已拒绝读取（请使用生成该文件的版本处理）",
                SettingsLoadOutcome.Corrupt,
                code: SettingsLoadReasonCode.UnsupportedSchema);
        }

        if (schemaVersion != OptimizerSettings.CurrentSchemaVersion)
        {
            warnings.Add($"schemaVersion={schemaVersion} 非当前版本 {OptimizerSettings.CurrentSchemaVersion}，按当前规则解析");
        }

        if (!GameSettingsJsonCodec.HasRequiredSegments(root))
        {
            return Defaults(
                "games.json 缺少有效的 games / antiCheat 数组段（已回退内置默认列表）",
                SettingsLoadOutcome.Corrupt,
                warnings,
                SettingsLoadReasonCode.InvalidShape);
        }

        var games = GameSettingsJsonCodec.ReadGames(root, warnings);
        var antiCheat = GameSettingsJsonCodec.ReadAntiCheat(root, warnings);

        if (games.Count == 0 && antiCheat.Count == 0)
        {
            // CFG-05：两段都以显式空数组声明 = 用户主动清空列表，是合法配置（空列表意味着订阅应被禁用，
            // 而不是"配置不可用"）。"条目存在但全部无效"（数组非空、映射后为空）与段缺失仍按内容不可用处理。
            if (!IsExplicitlyEmptyArray(root, "games") || !IsExplicitlyEmptyArray(root, "antiCheat"))
            {
                return Defaults("games.json 解析后无有效条目（已回退内置默认列表）", SettingsLoadOutcome.Corrupt, warnings, SettingsLoadReasonCode.NoValidEntries);
            }
        }

        return new SettingsLoadResult
        {
            Settings = new OptimizerSettings
            {
                SchemaVersion = OptimizerSettings.CurrentSchemaVersion,
                Games = games,
                AntiCheat = antiCheat,
            },
            Source = SettingsSource.File,
            Outcome = SettingsLoadOutcome.Ok,
            ReasonCode = SettingsLoadReasonCode.None,
            Warnings = warnings,
        };
    }

    /// <summary>段存在、是数组且长度为 0（CFG-05 的"合法空配置"判定；段缺失不算——旧格式 / 手编对象仍按不可用处理）。</summary>
    private static bool IsExplicitlyEmptyArray(JsonElement root, string propertyName) =>
        root.TryGetProperty(propertyName, out var element)
        && element.ValueKind == JsonValueKind.Array
        && element.GetArrayLength() == 0;

    public SettingsSaveResult Save(OptimizerSettings settings) => Save(settings, SettingsWriteOptions.None);

    /// <summary>
    /// 配置写入工作单元（SET-03）：先取跨进程写锁，再在锁内完成"写前备份 → 唯一临时文件 → 原子替换"。
    /// 锁等不到 / 备份失败 / 替换失败都返回明确失败，且不修改原文件；自己的临时文件无论成败都会清理。
    /// </summary>
    public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(options);

        using var writeLock = TryAcquireWriteLock(out var lockError);
        return writeLock is null
            ? SettingsSaveResult.Fail(lockError!, SettingsSaveReasonCode.LockUnavailable)
            : WriteUnderLock(settings, options);
    }

    /// <summary>写锁文件路径（与 games.json 同目录；文件本身长期保留，持有句柄即持有锁）。</summary>
    private string WriteLockPath => _filePath + ".lock";

    /// <summary>
    /// 打开（或创建）写锁文件并独占持有：<see cref="FileShare.None"/> 让 App 与 Worker（Session 0）的
    /// 独立存储实例在同一临界区串行。仅共享冲突走有界重试，等不到即返回带原因的失败（调用方放弃写入）。
    /// </summary>
    private FileStream? TryAcquireWriteLock(out string? error)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            try
            {
                Directory.CreateDirectory(directory);
            }
            catch (Exception ex)
            {
                error = $"保存 games.json 失败：无法创建数据目录 {directory}：{ex.Message}";
                return null;
            }
        }

        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                error = null;
                return new FileStream(WriteLockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex)
            {
                var remaining = _writeLockTimeout - elapsed.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    error = $"等待配置写入锁超时（{_writeLockTimeout.TotalSeconds:0.#} 秒）：另一进程正在写入 games.json，"
                        + $"本次未做任何修改（{ex.Message}）";
                    return null;
                }

                Thread.Sleep(_writeRetryDelay > TimeSpan.Zero && _writeRetryDelay < remaining ? _writeRetryDelay : remaining);
            }
            catch (Exception ex)
            {
                error = $"无法打开配置写入锁 {WriteLockPath}：{ex.Message}（本次未修改 games.json）";
                return null;
            }
        }
    }

    /// <summary>
    /// 锁内的写入本体：备份（替换既有文件时默认执行，CFG-04）→ 唯一临时文件 → 原子替换；
    /// 失败清理自己的临时文件。
    /// </summary>
    private SettingsSaveResult WriteUnderLock(OptimizerSettings settings, SettingsWriteOptions options)
    {
        if (options.ExpectedRevision is { } expected)
        {
            var (current, error) = ReadWithRetry();
            if (expected != FileRevision.FromRead(current, error))
            {
                return SettingsSaveResult.Fail(
                    "games.json 在读取后发生变化或无法复核，请重新读取或预览后重试",
                    SettingsSaveReasonCode.ConfigurationChanged);
            }
        }

        string? backupPath = null;
        if (File.Exists(_filePath))
        {
            // CFG-04：写前备份从"可选"改为默认 —— 每次替换既有配置前都留一份可回退副本
            // （普通保存记作 Save；导入 / 配置档 / 快照恢复 / 旧格式迁移各用自己的原因）。
            var reason = string.IsNullOrEmpty(options.BackupReason) ? DefaultBackupReason : options.BackupReason;
            try
            {
                backupPath = CopyToUniqueBackup(reason);
            }
            catch (Exception ex)
            {
                return SettingsSaveResult.Fail($"备份 games.json 失败：{ex.Message}", SettingsSaveReasonCode.BackupFailed) with { BackupFailed = true };
            }
        }

        var tempPath = $"{_filePath}.{Environment.ProcessId}-{Guid.NewGuid():N}.tmp";
        try
        {
            // SET-05：临时文件以 WriteThrough 创建、替换前显式落盘（writer.Dispose 把缓冲推入流，
            // FlushToDisk 再把流缓冲与文件数据推到磁盘）——断电不再留下零字节 / 截断的"新配置"。
            using (var stream = DurableFile.CreateTempWriteStream(tempPath))
            {
                using (var writer = new Utf8JsonWriter(stream, GameSettingsJsonCodec.WriterOptions))
                {
                    GameSettingsJsonCodec.WriteJson(writer, settings);
                }

                DurableFile.FlushToDisk(stream);
            }

            ReplaceWithRetry(tempPath);
            // 保存成功后，这个实例的展示兜底也必须代表刚写入的版本；后续瞬时读取失败不能回显编辑前配置。
            _lastKnownGood = settings;
            return SettingsSaveResult.Ok with { BackupPath = backupPath };
        }
        catch (Exception ex)
        {
            // 替换失败时备份可能已写成：如实返回备份路径，供调用方提示"原配置仍可回退"。
            return SettingsSaveResult.Fail($"保存 games.json 失败：{ex.Message}", SettingsSaveReasonCode.WriteFailed) with { BackupPath = backupPath };
        }
        finally
        {
            RetryableFile.DeleteOwnTempFile(tempPath);
        }
    }

    /// <summary>
    /// 原子替换：只对共享 / 锁定冲突做有界重试（MAINT-07：共享实现见
    /// <see cref="RetryableFile.MoveWithRetry"/>；读者以 FileShare.Read 打开目标时替换会被拒，
    /// 瞬时窗口通常在一次重试内结束）；磁盘满、权限拒绝等确定性失败立即向上抛出，不反复等待。
    /// </summary>
    private void ReplaceWithRetry(string tempPath) =>
        RetryableFile.MoveWithRetry(tempPath, _filePath, ReplaceAttempts, _writeRetryDelay);

    /// <summary>旧数组格式的迁移路径：解析 → 无有效条目回退默认；否则备份原文件并原子写入新根对象格式（写入失败仅警告，本次内存生效）。</summary>
    private SettingsLoadResult LoadLegacyArray(JsonElement root, FileRevision? revision, bool maintainFile)
    {
        var warnings = new List<string> { "games.json 为旧数组格式，已按兼容格式读取" };
        var (games, antiCheat) = GameSettingsJsonCodec.ReadLegacyArrayEntries(root, warnings);

        if (games.Count == 0 && antiCheat.Count == 0)
        {
            return Defaults("games.json 为旧数组格式且解析后无有效条目（已回退内置默认列表）", SettingsLoadOutcome.Corrupt, warnings);
        }

        // 迁移：经配置写入工作单元（锁内备份 + 唯一临时文件 + 原子替换）写新格式；
        // 备份失败即取消迁移写入（旧格式原文件保持不动，下次加载重试），写入失败仅警告、本次解析结果仍生效。
        var migrated = new OptimizerSettings
        {
            SchemaVersion = OptimizerSettings.CurrentSchemaVersion,
            Games = games,
            AntiCheat = antiCheat,
        };
        // Explicit legacy-format migration: the parsed legacy document is the admitted source;
        // this write remains inside the same lock / backup / durable replace unit.
        if (maintainFile)
        {
            var save = Save(migrated, new SettingsWriteOptions
            {
                BackupReason = LegacyBackupReason,
                ExpectedRevision = revision,
            });
            if (save.Succeeded)
            {
                revision = FileRevision.FromRead(Serialize(migrated), null);
                warnings[0] = "games.json 为旧数组格式，已自动迁移为新格式（原文件已备份）";
            }
            else
            {
                warnings.Add($"迁移后的 games.json 写入失败（本次仅内存生效）：{save.Error}");
            }
        }

        return new SettingsLoadResult
        {
            Settings = migrated,
            Revision = revision,
            Source = SettingsSource.File,
            Outcome = SettingsLoadOutcome.Ok,
            ReasonCode = SettingsLoadReasonCode.None,
            Warnings = warnings,
        };
    }

    /// <summary>
    /// 解析失败：备份为 .Invalid 并保持原文件逐字节不动，回退内置默认（不静默覆盖）。
    /// SET-02：备份走"同一份损坏内容只写一次"，Worker 回调以秒级频率反复触发 Load 时不再按秒累积 .bak。
    /// </summary>
    private SettingsLoadResult LoadCorruptFile(JsonException ex, FileRevision? revision, bool maintainFile)
    {
        var warnings = new List<string>();
        if (maintainFile && !BackupCorruptFileOnce(revision))
        {
            warnings.Add("备份损坏的 games.json 失败");
        }

        return Defaults(
            $"games.json 解析失败：{ex.Message}（已回退内置默认列表）",
            SettingsLoadOutcome.Corrupt,
            warnings,
            SettingsLoadReasonCode.ParseFailed);
    }

    /// <summary>
    /// 损坏文件的"只备份一次"（SET-02）：已有内容相同的 <c>.Invalid-*.bak</c> 时不再复制——同一份损坏内容
    /// 在反复 Load 下不产生新备份；内容不同（新一轮损坏）时清掉旧备份，目录里始终只保留当前这份损坏内容的
    /// 备份。返回 false 表示备份未写成（调用方照旧记警告，不影响主流程）。
    /// </summary>
    private bool BackupCorruptFileOnce(FileRevision? revision)
    {
        using var writeLock = TryAcquireWriteLock(out _);
        if (writeLock is null)
        {
            return false;
        }

        var (current, error) = ReadWithRetry();
        if (current is null || revision != FileRevision.FromRead(current, error))
        {
            return false;
        }

        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                var existing = Directory.GetFiles(directory, $"{Path.GetFileName(_filePath)}.Invalid-*.bak");
                if (existing.Any(HasSameContentAsCurrent))
                {
                    return true;
                }

                foreach (var stale in existing)
                {
                    File.Delete(stale);
                }
            }
        }
        catch (Exception)
        {
            // 枚举 / 清理旧备份失败不阻断本次备份：下面仍会尝试写一份新备份。
        }

        return BackupFile("Invalid") is not null;
    }

    /// <summary>损坏文件与既有备份逐字节一致（长度不同即不等）；任一文件读不到时按"不同"处理（走重新备份）。</summary>
    private bool HasSameContentAsCurrent(string backupPath)
    {
        try
        {
            return File.ReadAllBytes(_filePath).AsSpan().SequenceEqual(File.ReadAllBytes(backupPath));
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 文件存在但本次读不到（CFG-01）：优先用本进程内上次成功读取的配置兜底展示，
    /// 没有缓存时回退内置默认；两种情形都标记为 <see cref="SettingsLoadOutcome.Transient"/>，
    /// 调用方据此跳过一切系统写入。
    /// </summary>
    private SettingsLoadResult Unreadable(string reason)
    {
        var lastKnownGood = _lastKnownGood;
        if (lastKnownGood is not null)
        {
            return new SettingsLoadResult
            {
                Settings = lastKnownGood,
                Source = SettingsSource.LastKnownGood,
                Outcome = SettingsLoadOutcome.Transient,
                ReasonCode = SettingsLoadReasonCode.ReadFailed,
                FallbackReason = $"{reason}（本次使用本进程内上次读取成功的配置；未按配置执行任何系统写入）",
            };
        }

        return Defaults(
            $"{reason}（未按配置执行任何系统写入）",
            SettingsLoadOutcome.Transient,
            code: SettingsLoadReasonCode.ReadFailed);
    }

    /// <summary>
    /// 备份原文件为 games.json.&lt;reason&gt;-时间戳-唯一标识.bak；创建始终不覆盖既有文件，
    /// 失败返回 null（不影响损坏文件的主加载流程）。
    /// </summary>
    private string? BackupFile(string reason)
    {
        try
        {
            return CopyToUniqueBackup(reason);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 在同目录创建不会覆盖旧文件的备份。毫秒时间戳便于人工排序，GUID 处理同一毫秒内的
    /// 连续保存；即使极端并发真的撞名，也只重新生成新名字，不覆盖任何既有恢复点。
    /// </summary>
    private string CopyToUniqueBackup(string reason)
    {
        for (var attempt = 0; attempt < BackupNameAttempts; attempt++)
        {
            var timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            var backupPath = $"{_filePath}.{reason}-{timestamp}-{Guid.NewGuid():N}.bak";
            try
            {
                File.Copy(_filePath, backupPath, overwrite: false);
                return backupPath;
            }
            catch (IOException) when (File.Exists(backupPath) || Directory.Exists(backupPath))
            {
                // 仅把目标名碰撞视为可重试；共享冲突、权限和磁盘错误继续向调用方报告。
            }
        }

        throw new IOException($"无法为 games.json 生成唯一备份文件名（已尝试 {BackupNameAttempts} 次）");
    }

    /// <summary>
    /// 按当前 games.json 格式序列化（编解码单点在 <see cref="GameSettingsJsonCodec"/>，MAINT-08）。
    /// <paramref name="indented"/> 只影响排版；字段名与取值不受影响。
    /// </summary>
    internal static string Serialize(OptimizerSettings settings, bool indented = true) =>
        GameSettingsJsonCodec.Serialize(settings, indented);

    /// <summary>读取 schemaVersion（编解码单点在 <see cref="GameSettingsJsonCodec.ReadSchemaVersion"/>）。</summary>
    internal static int ReadSchemaVersion(JsonElement root) => GameSettingsJsonCodec.ReadSchemaVersion(root);

    /// <summary>
    /// 单条游戏条目映射 + 校验（编解码单点在 <see cref="GameSettingsJsonCodec.MapGame"/>）；
    /// "导入时的条目校验"与"Load 时的条目校验"仍是同一份实现。
    /// </summary>
    internal static GameDefinition? MapGame(JsonElement item) => GameSettingsJsonCodec.MapGame(item);

    /// <summary>单条反作弊条目映射 + 校验（编解码单点在 <see cref="GameSettingsJsonCodec.MapAntiCheat"/>）。</summary>
    internal static AntiCheatDefinition? MapAntiCheat(JsonElement item) => GameSettingsJsonCodec.MapAntiCheat(item);

    private static SettingsLoadResult Defaults(
        string reason,
        SettingsLoadOutcome outcome,
        IReadOnlyList<string>? warnings = null,
        SettingsLoadReasonCode? code = null) => new()
    {
        Settings = DefaultSettings.Create(),
        Source = SettingsSource.Defaults,
        Outcome = outcome,
        ReasonCode = code ?? SettingsResultCodeDefaults.For(outcome),
        FallbackReason = reason,
        Warnings = warnings ?? [],
    };
}
