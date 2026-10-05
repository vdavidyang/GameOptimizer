using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace GameOptimizer.GuiHost;

/// <summary>
/// games.json 读写（UTF-8 无 BOM）。GUI 仅修改文件并触发重载，所有 IFEO / WMI 行为由核心模块完成。
/// </summary>
public sealed class GameListManager
{
    private readonly string _jsonPath;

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

    public List<GameListItem> Load()
    {
        var list = new List<GameListItem>();
        if (!File.Exists(_jsonPath)) return list;
        var text = File.ReadAllText(_jsonPath, new UTF8Encoding(false));
        if (string.IsNullOrWhiteSpace(text)) return list;

        // 轻量解析：避免引入第三方 JSON 库，仅支持本项目约定结构
        var name = "";
        var proc = "";
        int cpu = 3, io = 3;
        foreach (var rawLine in text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("{", StringComparison.Ordinal))
            {
                name = proc = ""; cpu = 3; io = 3;
            }
            else if (line.StartsWith("}", StringComparison.Ordinal))
            {
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(proc))
                    list.Add(new GameListItem { Name = name, Process = proc, Cpu = cpu, Io = io });
            }
            else
            {
                var kv = SplitField(line);
                if (kv == null) continue;
                switch (kv.Value.Key)
                {
                    case "Name": name = kv.Value.Value; break;
                    case "Process": proc = kv.Value.Value; break;
                    case "Cpu": int.TryParse(kv.Value.Value, out cpu); break;
                    case "Io": int.TryParse(kv.Value.Value, out io); break;
                }
            }
        }
        return list;
    }

    public void Save(IEnumerable<GameListItem> items)
    {
        var sb = new StringBuilder();
        sb.AppendLine("[");
        var first = true;
        foreach (var it in items)
        {
            if (!first) sb.AppendLine(",");
            first = false;
            sb.AppendLine("  {");
            sb.AppendLine($"    \"Name\": \"{Escape(it.Name)}\",");
            sb.AppendLine($"    \"Process\": \"{Escape(it.Process)}\",");
            sb.AppendLine($"    \"Cpu\": {it.Cpu},");
            sb.AppendLine($"    \"Io\": {it.Io}");
            sb.Append("  }");
        }
        sb.AppendLine();
        sb.AppendLine("]");
        File.WriteAllText(_jsonPath, sb.ToString(), new UTF8Encoding(false));
    }

    private static (string Key, string Value)? SplitField(string line)
    {
        var idx = line.IndexOf(':');
        if (idx < 0) return null;
        var key = line.Substring(0, idx).Trim().Trim('"');
        var val = line.Substring(idx + 1).Trim().TrimEnd(',').Trim('"');
        return (key, val);
    }

    private static string Escape(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
}

/// <summary>
/// 游戏列表项视图模型（含开关状态，状态由 GUI 查询注册表后填充）。
/// </summary>
public sealed class GameListItem
{
    public string Name { get; set; } = "";
    public string Process { get; set; } = "";
    public int Cpu { get; set; } = 3;
    public int Io { get; set; } = 3;
    public bool Enabled { get; set; }
}
