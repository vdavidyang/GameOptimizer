using System.Text.Json;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Snapshot;

/// <summary>
/// 快照内嵌配置内容（games.json 同形 JSON）的解析（MAINT-05）：条目映射与校验复用存储自己的
/// <c>MapGame</c> / <c>MapAntiCheat</c> —— 不新增第二份 schema 或第二份校验器。
/// 核对与恢复共用同一解析，避免"核对能读、恢复读不出"的分叉。
/// </summary>
internal static class SnapshotSettingsContent
{
    public static (OptimizerSettings? Settings, int InvalidCount, string? Error) Parse(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, 0, "根节点不是对象");
            }

            var invalidCount = 0;
            var games = new List<GameDefinition>();
            if (root.TryGetProperty("games", out var gamesElement) && gamesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in gamesElement.EnumerateArray())
                {
                    if (JsonGameSettingsStore.MapGame(item) is { } game)
                    {
                        games.Add(game);
                    }
                    else
                    {
                        invalidCount++;
                    }
                }
            }

            var antiCheat = new List<AntiCheatDefinition>();
            if (root.TryGetProperty("antiCheat", out var antiCheatElement) && antiCheatElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in antiCheatElement.EnumerateArray())
                {
                    if (JsonGameSettingsStore.MapAntiCheat(item) is { } entry)
                    {
                        antiCheat.Add(entry);
                    }
                    else
                    {
                        invalidCount++;
                    }
                }
            }

            if (games.Count == 0 && antiCheat.Count == 0)
            {
                return (null, invalidCount, "快照中的配置没有可用条目");
            }

            return (new OptimizerSettings
            {
                SchemaVersion = OptimizerSettings.CurrentSchemaVersion,
                Games = games,
                AntiCheat = antiCheat,
            }, invalidCount, null);
        }
        catch (JsonException ex)
        {
            return (null, 0, ex.Message);
        }
    }
}
