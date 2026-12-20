using System.Text.Json;
using GameOptimizer.Core.Profiles;

namespace GameOptimizer.Windows.IO;

/// <summary>FEAT-45 的小型机器级状态文件。写入采用唯一临时文件后替换，失败向 Core 抛出以阻断系统写入。</summary>
public sealed class JsonGameScenarioStateStore : IGameScenarioStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path;

    public JsonGameScenarioStateStore(string path) => _path = path;

    public GameScenarioState Load()
    {
        if (!File.Exists(_path))
        {
            return new();
        }

        var json = File.ReadAllText(_path);
        return JsonSerializer.Deserialize<GameScenarioState>(json, JsonOptions) ?? new();
    }

    public void Save(GameScenarioState state)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = $"{_path}.{Environment.ProcessId}-{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(state, JsonOptions));
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    public void Clear()
    {
        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // The primary write outcome already reached the caller. A leftover unique temp file
            // cannot be mistaken for the authoritative state path.
        }
    }
}
