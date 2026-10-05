using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Encodings.Web;

namespace GameOptimizer.GuiHost;

/// <summary>
/// 优先级具名映射（领域模型的唯一权威定义，与 PowerShell core/Config.ps1 的
/// CpuPriorityNames / IoPriorityNames 及 Windows IFEO 语义严格一致）：
///   Cpu: 1=Idle, 2=Normal, 3=High, 4=Realtime, 5=BelowNormal, 6=AboveNormal
///   Io:  0=VeryLow, 1=Low, 2=Normal, 3=High
/// </summary>
public enum GameCpuPriority
{
    Idle = 1,
    Normal = 2,
    High = 3,
    Realtime = 4,
    BelowNormal = 5,
    AboveNormal = 6
}

public enum GameIoPriority
{
    VeryLow = 0,
    Low = 1,
    Normal = 2,
    High = 3
}

public static class PriorityNames
{
    public static string CpuName(int value) => value switch
    {
        (int)GameCpuPriority.Idle => "Idle",
        (int)GameCpuPriority.Normal => "Normal",
        (int)GameCpuPriority.High => "High",
        (int)GameCpuPriority.Realtime => "Realtime",
        (int)GameCpuPriority.BelowNormal => "BelowNormal",
        (int)GameCpuPriority.AboveNormal => "AboveNormal",
        _ => value.ToString()
    };

    public static string IoName(int value) => value switch
    {
        (int)GameIoPriority.VeryLow => "VeryLow",
        (int)GameIoPriority.Low => "Low",
        (int)GameIoPriority.Normal => "Normal",
        (int)GameIoPriority.High => "High",
        _ => value.ToString()
    };
}

/// <summary>反作弊配置项（games.json 的 antiCheat 段；GUI 不编辑但保存时必须原样保留）。</summary>
public sealed class AntiCheatItem
{
    public string Name { get; set; } = "";
    public string Process { get; set; } = "";
    public string Priority { get; set; } = "Idle";
}

/// <summary>
/// games.json 读写（UTF-8 无 BOM，System.Text.Json 标准序列化）。
/// 当前格式为带 schemaVersion 的根对象：
///   { "schemaVersion": 1, "games": [...], "antiCheat": [...] }
/// 兼容读取旧混合数组格式（游戏项 + 任意位置的 AntiCheat 元素），加载即在内存迁移，
/// 下次保存写入新格式。所有入口（GUI / PowerShell）共享同一校验规则：
///   Name / Process 非空；Cpu ∈ 1..6；Io ∈ 0..3；非法项跳过不阻断。
/// GUI 仅修改文件并触发重载，所有 IFEO / WMI 行为由核心模块完成。
/// </summary>
public sealed class GameListManager
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private const int CurrentSchemaVersion = 1;

    private readonly string _jsonPath;
    private readonly List<AntiCheatItem> _antiCheat = new();

    public GameListManager(PowerShellLauncher launcher)
    {
        // 与 PowerShell 核心模块保持一致：优先使用可写数据目录（LocalAppData\GameOptimizer），
        // 该目录由 PowerShellLauncher 在首次运行时从包内复制 games.json 初始化。
        var dir = launcher?.DataDir;
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            dir = AppContext.BaseDirectory;
        _jsonPath = Path.Combine(dir, "games.json");
        if (!File.Exists(_jsonPath))
        {
            var fallback = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\scripts\games.json"));
            if (File.Exists(fallback)) _jsonPath = fallback;
        }
    }

    public string JsonPath => _jsonPath;

    /// <summary>最近一次 Load 读到的反作弊配置数量（0 表示文件中无有效反作弊配置）。</summary>
    public int AntiCheatCount => _antiCheat.Count;

    /// <summary>最近一次 Load 是否识别到旧数组格式（迁移在下次 Save 时写入新格式）。</summary>
    public bool LastLoadWasLegacyFormat { get; private set; }

    public List<GameListItem> Load()
    {
        var list = new List<GameListItem>();
        _antiCheat.Clear();
        LastLoadWasLegacyFormat = false;
        if (!File.Exists(_jsonPath)) return list;
        var text = File.ReadAllText(_jsonPath, new UTF8Encoding(false));
        if (string.IsNullOrWhiteSpace(text)) return list;

        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });
        var root = doc.RootElement;

        if (root.ValueKind == JsonValueKind.Array)
        {
            // 旧混合数组格式：游戏项 + 任意位置的 AntiCheat 元素
            // （修复：此前手写解析器只认首项，AntiCheat 在末尾时被丢弃）
            LastLoadWasLegacyFormat = true;
            foreach (var element in root.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object) continue;
                if (element.TryGetProperty("AntiCheat", out var ac))
                {
                    ParseAntiCheat(ac, _antiCheat);
                }
                else
                {
                    TryParseGame(element, list);
                }
            }
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("games", out var games) && games.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in games.EnumerateArray())
                    TryParseGame(element, list);
            }
            if (root.TryGetProperty("antiCheat", out var antiCheat) && antiCheat.ValueKind == JsonValueKind.Array)
            {
                ParseAntiCheat(antiCheat, _antiCheat);
            }
        }
        return list;
    }

    public void Save(IEnumerable<GameListItem> items)
    {
        // 若磁盘上现有文件已损坏（无法解析），先备份原文件再覆盖，避免静默丢弃
        BackupCorruptOriginalIfNeeded();

        var model = new GameListFileModel
        {
            SchemaVersion = CurrentSchemaVersion,
            Games = new List<GameListItem>(items),
            AntiCheat = new List<AntiCheatItem>(_antiCheat)
        };
        var json = JsonSerializer.Serialize(model, WriteOptions);

        // 原子写入：先写同目录临时文件，再原子替换目标，避免写一半被读到损坏内容
        var tmp = _jsonPath + ".tmp";
        File.WriteAllText(tmp, json, new UTF8Encoding(false));
        try
        {
            File.Move(tmp, _jsonPath, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { /* 清理失败不影响主流程 */ }
            throw;
        }
    }

    private void TryParseGame(JsonElement element, List<GameListItem> list)
    {
        var name = element.TryGetProperty("Name", out var n) ? n.GetString() : null;
        var process = element.TryGetProperty("Process", out var p) ? p.GetString() : null;
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(process)) return;
        var cpu = TryGetInt(element, "Cpu");
        var io = TryGetInt(element, "Io");
        if (!cpu.HasValue || cpu.Value < (int)GameCpuPriority.Idle || cpu.Value > (int)GameCpuPriority.AboveNormal) return;
        if (!io.HasValue || io.Value < (int)GameIoPriority.VeryLow || io.Value > (int)GameIoPriority.High) return;
        list.Add(new GameListItem { Name = name, Process = process, Cpu = cpu.Value, Io = io.Value });
    }

    private static void ParseAntiCheat(JsonElement array, List<AntiCheatItem> target)
    {
        foreach (var element in array.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object) continue;
            var name = element.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "";
            var process = element.TryGetProperty("Process", out var p) ? p.GetString() : null;
            var priority = element.TryGetProperty("Priority", out var pri) ? pri.GetString() : null;
            if (string.IsNullOrWhiteSpace(process) || string.IsNullOrWhiteSpace(priority)) continue;
            target.Add(new AntiCheatItem { Name = name, Process = process, Priority = priority });
        }
    }

    private static int? TryGetInt(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var i)) return i;
        return null;
    }

    private void BackupCorruptOriginalIfNeeded()
    {
        try
        {
            if (!File.Exists(_jsonPath)) return;
            var text = File.ReadAllText(_jsonPath, new UTF8Encoding(false));
            if (string.IsNullOrWhiteSpace(text)) return;
            try
            {
                using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                });
                // 现有文件可解析（含旧数组格式）→ 无需备份
                return;
            }
            catch (JsonException)
            {
                // 解析失败 → 备份，不静默覆盖
            }
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            File.Copy(_jsonPath, _jsonPath + $".Invalid-{stamp}.bak", false);
        }
        catch
        {
            // 备份失败不阻断保存
        }
    }
}

/// <summary>games.json 根对象模型（写入格式）。</summary>
internal sealed class GameListFileModel
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("games")]
    public List<GameListItem> Games { get; set; } = new();

    [JsonPropertyName("antiCheat")]
    public List<AntiCheatItem> AntiCheat { get; set; } = new();
}

/// <summary>
/// 游戏列表项视图模型（含开关状态，状态由 GUI 查询注册表后填充）。
/// Cpu/Io 的数值语义见 GameCpuPriority / GameIoPriority。
/// </summary>
public sealed class GameListItem
{
    public string Name { get; set; } = "";
    public string Process { get; set; } = "";
    public int Cpu { get; set; } = (int)GameCpuPriority.High;
    public int Io { get; set; } = (int)GameIoPriority.High;
    public bool Enabled { get; set; }

    [JsonIgnore] public string CpuName => PriorityNames.CpuName(Cpu);
    [JsonIgnore] public string IoName => PriorityNames.IoName(Io);
}
