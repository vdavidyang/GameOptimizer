using System.Text;
using System.Text.Json;
using GameOptimizer.Core.Backup;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Optimization;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// 导出内容（预览后写入）：与 games.json 同 schema 的完整文本 + 条目计数 + 内容来源。
/// 预览与写盘共用同一份文本，因此"用户确认时看到的内容"与"落盘的内容"逐字节相同。
/// <see cref="Source"/>（UI-06）只用于预览时的来源提示：<see cref="SettingsSource.Defaults"/>
/// 表示当前没有机器级配置文件，导出的是内置默认列表而不是用户保存的配置；它不进入导出文本。
/// </summary>
public sealed record SettingsExportContent(
    string Text,
    int GamesExported,
    int AntiCheatExported,
    SettingsSource Source = SettingsSource.File);

/// <summary>
/// 导入候选文件的读取与逐条校验结果（FEAT-03 确认前的差异预览）。语义：
/// <list type="bullet">
/// <item><see cref="Items"/> 复用 <see cref="OperationStatus"/> 既有三态词汇，对应预览的三类结局：
/// <c>Succeeded</c> = 将新增、<c>Skipped</c> = 与现有条目同名（按备注区分"无需改动"与"按导入文件覆盖"）、
/// <c>Failed</c> = 无效条目（校验不通过或文件内重复进程名）。</item>
/// <item><see cref="Candidate"/> 只含**需要写入的条目**（新增 + 同名但配置不同的）；同名同值的条目
/// 与无效条目都不在内——确认后写入的正是这份候选，未确认时它不落盘。</item>
/// <item><see cref="Error"/> 非空表示预览不可用（候选文件不存在 / 不可读 / 超出大小或单段条目上限 /
/// schemaVersion 非当前版本 / 非当前 schema 的对象格式，或当前配置 <c>CanApplyToSystem</c> 为 false），
/// 此时没有任何可确认的内容。</item>
/// </list>
/// </summary>
public sealed record SettingsImportPreview
{
    public required string SourcePath { get; init; }

    /// <summary>预览不可用的原因（候选文件不可用或当前配置不可作为差异基准）；非空表示预览失败（<see cref="Succeeded"/> 为 false）。</summary>
    public string? Error { get; init; }

    /// <summary>确认后写入的条目（新增 + 同名覆盖），按导入文件顺序，已按进程名去重。</summary>
    public OptimizerSettings Candidate { get; init; } = new();

    /// <summary>逐条差异（复用 <see cref="OperationStatus"/> 三态与 Notes 式备注，不新建分类类型）。</summary>
    public BatchOperationResult Items { get; init; } = new([]);

    /// <summary>同名同值、确认后无需改动的条目数（三态里同样记为 <c>Skipped</c>）。</summary>
    public int UnchangedCount { get; init; }

    /// <summary>同名但配置不同、确认后会覆盖的条目数（与 <see cref="UnchangedCount"/> 共同构成 <see cref="ConflictCount"/>）。</summary>
    public int OverwriteCount { get; init; }

    public bool Succeeded => Error is null;

    public int AddedCount => Items.SucceededCount;

    /// <summary>同名条目总数（"覆盖"与"同值无需改动"两种，本条数与原因在 <see cref="Items"/> 里逐条给出）。</summary>
    public int ConflictCount => Items.SkippedCount;

    public int InvalidCount => Items.FailedCount;

    /// <summary>确认后实际会发生的写入条目数（新增 + 同名覆盖）。</summary>
    public int WritableCount => Candidate.Games.Count + Candidate.AntiCheat.Count;
}

/// <summary>
/// 导入应用结果（用户在差异预览上确认之后）。<see cref="Performed"/> 为 false 时
/// <see cref="Reason"/> 说明原因且机器级配置未被修改；<see cref="AddedCount"/> / <see cref="OverwrittenCount"/>
/// 是**本次导入**实际写入的条目数（新增 / 同名覆盖，与差异预览确认的同一口径——不是合并后的机器配置总数，
/// SET-02）；<see cref="BackupPath"/> 是覆盖前对现文件的备份（现文件不存在时为 null）；
/// <see cref="Notes"/> 承载"导入已写入但后续步骤未完成"这类备注。
/// </summary>
public sealed record SettingsImportResult(
    bool Performed,
    string? Reason,
    int AddedCount,
    int OverwrittenCount,
    string? BackupPath,
    IReadOnlyList<string> Notes)
{
    public static SettingsImportResult Skipped(string reason) => new(false, reason, 0, 0, null, []);
}

/// <summary>
/// 配置导出 / 导入用例（FEAT-03）：把机器级游戏列表导出为与 <c>games.json</c> 同 schema 的文件，
/// 或把候选文件合并回机器级配置。语义要点：
/// <list type="bullet">
/// <item><b>导出</b>先用与存储同一写入器序列化（<see cref="JsonGameSettingsStore.Serialize"/>）供用户预览，
/// 确认后才写盘（UTF-8 无 BOM）。预览步骤不产生任何文件。</item>
/// <item><b>导入</b>先读取候选文件并按与 <c>Load</c> 同一份映射逐条校验（
/// <see cref="JsonGameSettingsStore.MapGame"/> / <see cref="JsonGameSettingsStore.MapAntiCheat"/>），
/// 产出差异预览；用户确认后才写盘，且写盘前**先备份**现文件（<c>games.json.Import-&lt;yyyyMMdd-HHmmss-fff&gt;-&lt;GUID&gt;.bak</c>，
/// 与既有备份命名同一形态）；备份失败即取消导入，不留下无法回退的覆盖。</item>
/// <item><b>导入边界（SET-02）</b>：候选文件在读取前按大小上限（<see cref="MaxImportFileBytes"/>）拒绝，
/// 解析后按 schemaVersion 必须为当前版本、单段条目数上限（<see cref="MaxImportEntriesPerSegment"/>）整份拒绝；
/// 游戏与反作弊两段的"文件内重复"各按各的进程名判定（机器级配置本就允许跨种类同名）；
/// 导入结果携带本次新增 / 覆盖的条目计数，不是合并后的配置总数。</item>
/// <item><b>合并语义</b>是按进程名（大小写不敏感）合并，不是整体替换：导入文件里没有的现有条目保持不变；
/// 同名条目以导入文件的值为准（预览里如实标注为"覆盖"）；同名同值的条目不动；无效条目跳过并逐条回显原因。</item>
/// <item><b>导入成功后</b>按新配置核对各条订阅（与页面保存同一条收敛路径：订阅开启且漂移才重建，
/// 未开启时只读无操作）。核对失败只记备注，不回滚已写入的配置。</item>
/// <item>文件读写落在本类（与 <see cref="JsonGameSettingsStore"/>、<see cref="LegacyUserSettingsImporter"/>
/// 同形：Core 掌握配置格式与文件读写）；**文件选择**（用户选定路径）属呈现层的 WinUI 选择器。</item>
/// </list>
/// </summary>
public sealed class SettingsTransferService
{
    /// <summary>导入前备份的命名原因（<c>games.json.Import-&lt;yyyyMMdd-HHmmss-fff&gt;-&lt;GUID&gt;.bak</c>）。</summary>
    public const string ImportBackupReason = SettingsBackupReasons.Import;

    /// <summary>导入候选文件的大小上限：预览要把整个文件读进内存，超过即在读取前拒绝（SET-02）。</summary>
    public const long MaxImportFileBytes = 5 * 1024 * 1024;

    /// <summary>
    /// 导入候选文件单段（games / antiCheat）的条目数上限：差异预览逐条回显，超过即整份拒绝（SET-02）。
    /// 内置列表与预设库都是几十项的量级，任何真实配置都远在该上限之内。
    /// </summary>
    public const int MaxImportEntriesPerSegment = 1000;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly IGameSettingsStore _store;
    private readonly SubscriptionReconciliationCoordinator _reconciler;
    private readonly AtomicTextFileWriter _exportWriter;

    public SettingsTransferService(
        IGameSettingsStore store,
        SubscriptionReconciliationCoordinator reconciler)
        : this(store, reconciler, new AtomicTextFileWriter())
    {
    }

    /// <summary>测试接缝：可注入压短重试间隔的写入单元，失败注入用例不必等待默认窗口。</summary>
    internal SettingsTransferService(
        IGameSettingsStore store,
        SubscriptionReconciliationCoordinator reconciler,
        AtomicTextFileWriter exportWriter) =>
        (_store, _reconciler, _exportWriter) = (store, reconciler, exportWriter);

    /// <summary>按 games.json 格式生成导出内容（不写盘；预览与写入共用此文本）。
    /// 身份约束字段（FEAT-18 <c>InstallRoot</c>）在导出前剥离 —— 见 <see cref="StripIdentityFields"/>。
    /// <paramref name="source"/>（UI-06）只随内容携带、用于预览的来源提示，不影响导出文本。</summary>
    public SettingsExportContent BuildExportContent(OptimizerSettings settings, SettingsSource source = SettingsSource.File) => new(
        JsonGameSettingsStore.Serialize(StripIdentityFields(settings)),
        settings.Games.Count,
        settings.AntiCheat.Count,
        source);

    /// <summary>
    /// 导出前的身份约束剥离（FEAT-18 隐私定案）：<c>InstallRoot</c> 是本机绝对路径，而导出文件以
    /// "可直接分享"为设计目标 —— 约束不随导出离开本机（条目照常导出，导入方得到"仅按进程名匹配"的
    /// 等价条目）。剥离只影响导出文本，不修改传入的配置；条目计数不受影响。
    /// FEAT-19 的策略覆盖字段**原样保留**：它们不携带机器本地信息，导入方按自己的全局开关解读继承语义。
    /// </summary>
    private static OptimizerSettings StripIdentityFields(OptimizerSettings settings) => new()
    {
        SchemaVersion = settings.SchemaVersion,
        Games = settings.Games
            .Select(game => new GameDefinition
            {
                Name = game.Name,
                Process = game.Process,
                Cpu = game.Cpu,
                Io = game.Io,
                AffinityPolicyOverride = game.AffinityPolicyOverride,
                ExitRestoreParticipation = game.ExitRestoreParticipation,
                LaunchActivationParticipation = game.LaunchActivationParticipation,
                ScenarioProfileId = game.ScenarioProfileId,
            })
            .ToList(),
        AntiCheat = settings.AntiCheat
            .Select(entry => new AntiCheatDefinition { Name = entry.Name, Process = entry.Process, Priority = entry.Priority })
            .ToList(),
    };

    /// <summary>
    /// 把已预览的导出内容写入用户选定路径（UTF-8 无 BOM，非 ASCII 不转义）。
    /// 写入经共享的原子文本写入单元（FILE-01）：目标已存在时经同目录唯一临时文件整体替换，
    /// 失败时已有目标逐字节不动、不留本次半成品；目录不可写在创建临时文件阶段立即失败。
    /// </summary>
    public OperationResult WriteExport(string targetPath, SettingsExportContent content)
    {
        try
        {
            _exportWriter.Write(targetPath, content.Text, Utf8NoBom);
            return OperationResult.Ok;
        }
        catch (Exception ex)
        {
            return OperationResult.Fail($"写入导出文件失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 读取候选文件并与当前配置计算差异（不写盘）。候选文件必须是当前根对象格式；
    /// 当前配置不可作为写入基准（<c>CanApplyToSystem == false</c>）时直接返回失败预览，
    /// 不以回退默认列表计算差异（CFG-04）。
    /// </summary>
    public SettingsImportPreview PreviewImport(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return new SettingsImportPreview { SourcePath = sourcePath ?? string.Empty, Error = "导入文件路径为空" };
        }

        if (!File.Exists(sourcePath))
        {
            return new SettingsImportPreview { SourcePath = sourcePath, Error = $"导入文件不存在：{sourcePath}" };
        }

        string raw;
        try
        {
            // SET-02：大小在存在性检查之后、整读进内存之前判定（文件在这一瞬间消失按读取失败处理，与既有语义一致）。
            if (new FileInfo(sourcePath).Length > MaxImportFileBytes)
            {
                return new SettingsImportPreview
                {
                    SourcePath = sourcePath,
                    Error = $"导入文件大小超过上限（{MaxImportFileBytes / (1024 * 1024)} MB），已拒绝读取",
                };
            }

            raw = File.ReadAllText(sourcePath);
        }
        catch (Exception ex)
        {
            return new SettingsImportPreview { SourcePath = sourcePath, Error = $"读取导入文件失败：{ex.Message}" };
        }

        try
        {
            using var document = JsonDocument.Parse(raw, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new SettingsImportPreview
                {
                    SourcePath = sourcePath,
                    Error = "导入文件不是当前 games.json 格式（根节点必须是对象；旧数组格式请交由升级导入处理）",
                };
            }

            // SET-02：schemaVersion 与单段条目数在逐条映射之前判定，不按当前规则"猜"非当前 schema 的内容。
            var structuralProblem = DescribeStructuralProblem(document.RootElement);
            if (structuralProblem is not null)
            {
                return new SettingsImportPreview { SourcePath = sourcePath, Error = structuralProblem };
            }

            return BuildPreview(sourcePath, document.RootElement);
        }
        catch (JsonException ex)
        {
            return new SettingsImportPreview { SourcePath = sourcePath, Error = $"导入文件解析失败：{ex.Message}" };
        }
    }

    /// <summary>
    /// 应用已确认的导入：复核候选条目准入 / 数值范围 / 单段上限与当前配置可读性 → 备份现文件 →
    /// 按进程名合并写回 → 按新配置核对三类订阅。预览失败、候选复核不通过或当前配置不可用时均零写入。
    /// </summary>
    public SettingsImportResult ApplyImport(SettingsImportPreview preview)
    {
        if (!preview.Succeeded)
        {
            return SettingsImportResult.Skipped(preview.Error ?? "导入预览不可用，未修改任何数据");
        }

        if (SettingsCandidateValidator.DescribeImportCandidateRejection(preview.Candidate) is { } candidateRejection)
        {
            return SettingsImportResult.Skipped($"{candidateRejection}，未修改任何数据");
        }

        if (preview.Candidate.Games.Count == 0 && preview.Candidate.AntiCheat.Count == 0)
        {
            return SettingsImportResult.Skipped(preview.Items.SkippedCount > 0
                ? "导入文件与当前配置没有差异，未修改任何数据"
                : "导入文件没有可用的有效条目，未修改任何数据");
        }

        var loaded = _store.Load();
        if (!loaded.CanApplyToSystem)
        {
            return SettingsImportResult.Skipped(
                $"当前配置不可作为导入基准，未修改任何数据：{loaded.DescribeUnavailable()}");
        }

        var (merged, addedCount, overwrittenCount) = Merge(loaded.Settings, preview.Candidate);

        // SET-03：写前备份在配置写入工作单元的锁内完成（备份与写回之间没有其他写者可插入）；
        // 备份失败即取消写回，宁可本次不导入，也不留下无法回退的覆盖。
        var save = SettingsWriteGate.SaveAfterLoad(
            _store,
            loaded,
            merged,
            new SettingsWriteOptions { BackupReason = ImportBackupReason });
        if (!save.Succeeded)
        {
            if (save.BackupFailed)
            {
                return SettingsImportResult.Skipped($"写入前备份当前配置失败，已取消导入（当前配置未修改）：{save.Error}");
            }

            var backupDetail = save.BackupPath is null ? string.Empty : $"，备份保留在 {save.BackupPath}";
            return new SettingsImportResult(
                false,
                $"写入机器级配置失败（当前配置未修改{backupDetail}）：{save.Error}",
                0,
                0,
                save.BackupPath,
                []);
        }

        var notes = new List<string>();
        // RECON-01：按本次导入实际写入的分节选择核对对象（候选里有哪段就核对消费它的订阅）。
        var sections = SettingsChangeSections.None;
        if (preview.Candidate.Games.Count > 0)
        {
            sections |= SettingsChangeSections.Games;
        }

        if (preview.Candidate.AntiCheat.Count > 0)
        {
            sections |= SettingsChangeSections.AntiCheat;
        }

        ReconcileSubscriptions(merged, sections, notes);
        return new SettingsImportResult(true, null, addedCount, overwrittenCount, save.BackupPath, notes);
    }

    /// <summary>
    /// 导入候选文件的结构闸（SET-02）：schemaVersion 必须是当前版本（缺失 / 非整数同视为不合格），
    /// games / antiCheat 任一段条目数超上限即整份拒绝；返回 null 表示通过。
    /// </summary>
    private static string? DescribeStructuralProblem(JsonElement root)
    {
        var version = JsonGameSettingsStore.ReadSchemaVersion(root);
        if (version != OptimizerSettings.CurrentSchemaVersion)
        {
            return version == 0
                ? $"导入文件缺少有效的 schemaVersion（当前支持版本 {OptimizerSettings.CurrentSchemaVersion}），已拒绝导入"
                : $"导入文件的 schemaVersion={version} 不是当前支持的版本 {OptimizerSettings.CurrentSchemaVersion}，已拒绝导入";
        }

        foreach (var segment in (ReadOnlySpan<string>)["games", "antiCheat"])
        {
            if (!root.TryGetProperty(segment, out var array) || array.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var count = array.GetArrayLength();
            if (count > MaxImportEntriesPerSegment)
            {
                return $"导入文件 {segment} 段条目数（{count}）超过上限 {MaxImportEntriesPerSegment}，已拒绝导入";
            }
        }

        return null;
    }

    private SettingsImportPreview BuildPreview(string sourcePath, JsonElement root)
    {
        var loaded = _store.Load();
        if (!loaded.CanApplyToSystem)
        {
            // CFG-04：Transient / Corrupt 下的 Settings 只是展示兜底（内置默认或 last-known-good），
            // 据此算出的差异会漏掉与默认值同值的导入项，不能把这样的预览交给确认环节。
            return new SettingsImportPreview
            {
                SourcePath = sourcePath,
                Error = $"当前配置不可作为导入基准，未修改任何数据：{loaded.DescribeUnavailable()}",
            };
        }

        var current = loaded.Settings;
        var candidate = new OptimizerSettings();
        var items = new List<OperationItemResult>();
        // SET-02：两段的"文件内重复"各按各的进程名判定——机器级配置本就允许游戏与反作弊同名共存
        // （AddGame 只查游戏列表、AddAntiCheat 只查反作弊列表），共用 seen 会把跨种类同名误报为重复。
        var seenGames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenAntiCheat = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var counts = new DifferenceCounts();

        Classify(
            root,
            "games",
            "游戏",
            JsonGameSettingsStore.MapGame,
            current.Games,
            game => game.Process,
            candidate.Games.Add,
            items,
            seenGames,
            counts,
            GameSettingsSemantics.SameGame);
        Classify(
            root,
            "antiCheat",
            "反作弊",
            JsonGameSettingsStore.MapAntiCheat,
            current.AntiCheat,
            entry => entry.Process,
            candidate.AntiCheat.Add,
            items,
            seenAntiCheat,
            counts,
            GameSettingsSemantics.SameAntiCheat);

        return new SettingsImportPreview
        {
            SourcePath = sourcePath,
            Candidate = candidate,
            Items = new BatchOperationResult(items),
            UnchangedCount = counts.Unchanged,
            OverwriteCount = counts.Overwrite,
        };
    }

    /// <summary>
    /// 逐条归类候选条目（复用 Load 的映射与校验）：无效 → Failed、文件内重复 → 失败、
    /// 当前配置里没有 → 新增（进候选）、同名同值 → 跳过（不进候选）、同名不同值 → 冲突并覆盖（进候选）。
    /// </summary>
    private static void Classify<T>(
        JsonElement root,
        string propertyName,
        string kind,
        Func<JsonElement, T?> map,
        IReadOnlyList<T> currentEntries,
        Func<T, string> processOf,
        Action<T> keepForWrite,
        List<OperationItemResult> items,
        HashSet<string> seen,
        DifferenceCounts counts,
        Func<T, T, bool> sameValues)
        where T : class
    {
        if (!root.TryGetProperty(propertyName, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var index = 0;
        foreach (var element in array.EnumerateArray())
        {
            index++;
            var target = IdentifyEntry(element, kind, index);
            if (map(element) is not { } entry)
            {
                items.Add(OperationItemResult.Failure(target, "无效条目（Name/Process 为空或优先级越界）"));
                continue;
            }

            var process = processOf(entry);

            // SEC-05：与新增 / 编辑同一套准入 —— 受保护进程与路径形态进程名不得通过导入进入机器级配置。
            if (ProcessTargetPolicy.DescribeRejection(process) is { } rejection)
            {
                items.Add(OperationItemResult.Failure(target, rejection));
                continue;
            }

            if (!seen.Add(GameSettingsSemantics.ProcessKey(process)))
            {
                items.Add(OperationItemResult.Failure(target, $"文件内重复进程名：{process}（保留首次出现的条目）"));
                continue;
            }

            var existing = currentEntries.FirstOrDefault(e =>
                GameSettingsSemantics.SameProcess(processOf(e), process));
            if (existing is null)
            {
                keepForWrite(entry);
                items.Add(OperationItemResult.Success(target, $"将新增 {process}"));
            }
            else if (sameValues(existing, entry))
            {
                counts.Unchanged++;
                items.Add(OperationItemResult.Skipped(target, $"已存在完全相同配置（无需改动）：{process}"));
            }
            else
            {
                counts.Overwrite++;
                keepForWrite(entry);
                items.Add(OperationItemResult.Skipped(target, $"与现有条目同名且配置不同，确认后按导入文件覆盖：{process}"));
            }
        }
    }

    /// <summary>同名条目的两种结局计数（同值无需改动 / 覆盖）；两者都记为三态里的 <c>Skipped</c>。</summary>
    private sealed class DifferenceCounts
    {
        public int Unchanged { get; set; }

        public int Overwrite { get; set; }
    }

    /// <summary>条目定位文本：优先 Name，其次 Process，都缺时按"游戏 / 反作弊第 N 项"（无效条目也要能被回显定位）。</summary>
    private static string IdentifyEntry(JsonElement item, string kind, int index)
    {
        if (item.ValueKind == JsonValueKind.Object)
        {
            foreach (var propertyName in new[] { "Name", "Process" })
            {
                if (item.TryGetProperty(propertyName, out var value)
                    && value.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(value.GetString()))
                {
                    return value.GetString()!;
                }
            }
        }

        return $"{kind}第 {index} 项";
    }

    /// <summary>
    /// 按归一化进程名（缺省 .exe，大小写不敏感）合并：导入文件的条目覆盖同名项、追加新项，其余现有条目保持原位
    /// （SET-07：与新增 / 编辑去重、WQL 目标同一份 <see cref="GameSettingsSemantics.ProcessKey"/> 口径）。
    /// 同时给出本次导入的写入计数（SET-02）：追加的新条目计入 Added、覆盖的同名条目计入 Overwritten
    /// —— 按合并时的实际落点计数，结果与用户确认过的差异预览同口径，但不再可能是"合并后的配置总数"。
    /// </summary>
    private static (OptimizerSettings Merged, int AddedCount, int OverwrittenCount) Merge(
        OptimizerSettings current, OptimizerSettings candidate)
    {
        var merged = new OptimizerSettings { SchemaVersion = OptimizerSettings.CurrentSchemaVersion };
        merged.Games.AddRange(current.Games);
        merged.AntiCheat.AddRange(current.AntiCheat);

        var added = 0;
        var overwritten = 0;
        foreach (var game in candidate.Games)
        {
            var index = merged.Games.FindIndex(g => GameSettingsSemantics.SameProcess(g.Process, game.Process));
            if (index < 0)
            {
                merged.Games.Add(game);
                added++;
            }
            else
            {
                merged.Games[index] = game;
                overwritten++;
            }
        }

        foreach (var entry in candidate.AntiCheat)
        {
            var index = merged.AntiCheat.FindIndex(a => GameSettingsSemantics.SameProcess(a.Process, entry.Process));
            if (index < 0)
            {
                merged.AntiCheat.Add(entry);
                added++;
            }
            else
            {
                merged.AntiCheat[index] = entry;
                overwritten++;
            }
        }

        return (merged, added, overwritten);
    }

    /// <summary>
    /// 导入写入成功后按变更分节核对订阅（RECON-01 协调器；订阅未开启时只读无操作，漂移才幂等重建）；
    /// 核对失败或异常只记备注——配置已写入且不回滚，订阅由下次启动的既有核对继续收敛。
    /// 与页面保存同一条协调路径（同一协调器、同一收敛语义），只是备注保留导入自己的语境前缀，
    /// 且修复 / 重建（正常收敛）不写备注，与"导入成功不产生噪音"的既有语义一致。
    /// </summary>
    private void ReconcileSubscriptions(OptimizerSettings settings, SettingsChangeSections sections, List<string> notes)
    {
        try
        {
            var reconciliation = _reconciler.ReconcileAfterSettingsChange(settings, sections);
            foreach (var note in reconciliation.FailureNotes())
            {
                notes.Add($"导入后{note}");
            }

            foreach (var item in reconciliation.Items)
            {
                if (item.Result.Outcome == WmiSubscriptionRefreshOutcome.Disabled)
                {
                    // 导入后列表为空 → 对应订阅被禁用（自动优化不再运行）：这是用户需要知道的结果（WMI-02）。
                    notes.Add($"导入后{item.Result.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            notes.Add($"导入后订阅核对未执行：{ex.Message}（下次启动会再次核对）");
        }
    }
}
