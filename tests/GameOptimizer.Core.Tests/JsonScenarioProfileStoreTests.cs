using System.Text.Json;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Profiles;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// profiles.json 存储（FEAT-11）：原子写入、schemaVersion 版本化、逐项容错与"不可用即拒绝"的读取结局。
/// </summary>
public sealed class JsonScenarioProfileStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "GameOptimizerTests",
        "profiles-" + Guid.NewGuid().ToString("N"));

    public JsonScenarioProfileStoreTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响断言。
        }
    }

    private string FilePath => Path.Combine(_directory, "profiles.json");

    private JsonScenarioProfileStore Store => new(FilePath, TimeSpan.Zero);

    [Fact]
    public void Load_MissingFile_ReturnsMissingWithEmptyCatalog()
    {
        var result = Store.Load();

        Assert.Equal(SettingsLoadOutcome.Missing, result.Outcome);
        Assert.True(result.CanApplyToSystem);
        Assert.Empty(result.Catalog.Profiles);
        Assert.Null(result.Catalog.ActiveProfileId);
        Assert.Contains("profiles.json 不存在", result.FallbackReason);
    }

    [Fact]
    public void SaveThenLoad_RoundTripsSwitchesActiveProfileAndSettings()
    {
        var catalog = new ScenarioProfileCatalog
        {
            ActiveProfileId = "p-game",
            PendingProfileId = "p-game",
            Profiles =
            [
                new ScenarioProfile
                {
                    Id = "p-game",
                    Name = "游戏模式",
                    Switches = new ScenarioProfileSwitches
                    {
                        AntiCheatSubscription = true,
                        GameAffinitySubscription = true,
                        PowerPlan = true,
                    },
                    Settings = Settings(("League of Legends", "LeagueClient", CpuPriority.Normal, IoPriority.Normal)),
                },
                new ScenarioProfile
                {
                    Id = ScenarioProfile.PreviousProfileId,
                    Name = ScenarioProfile.PreviousProfileName,
                    Settings = new OptimizerSettings(),
                },
            ],
        };

        Assert.True(Store.Save(catalog).Succeeded);

        var loaded = Store.Load();

        Assert.Equal(SettingsLoadOutcome.Ok, loaded.Outcome);
        Assert.True(loaded.CanApplyToSystem);
        Assert.Equal("p-game", loaded.Catalog.ActiveProfileId);
        Assert.Equal("p-game", loaded.Catalog.PendingProfileId);
        Assert.Equal(2, loaded.Catalog.Profiles.Count);

        var game = loaded.Catalog.Find("p-game")!;
        Assert.Equal("游戏模式", game.Name);
        Assert.True(game.Switches.AntiCheatSubscription);
        Assert.True(game.Switches.GameAffinitySubscription);
        Assert.False(game.Switches.GameExitSubscription);
        Assert.True(game.Switches.PowerPlan);
        Assert.Equal("League of Legends", Assert.Single(game.Settings.Games).Name);
        Assert.Equal(AntiCheatPriority.Idle, Assert.Single(game.Settings.AntiCheat).Priority);
        Assert.Equal("p-game", loaded.Catalog.Active!.Id);
        Assert.True(loaded.Catalog.Find(ScenarioProfile.PreviousProfileId)!.IsPrevious);
    }

    /// <summary>内嵌配置必须与 games.json 同形（同一份写入器），不是另一套游戏列表 schema。</summary>
    [Fact]
    public void Save_WritesEmbeddedSettingsWithGamesJsonShape()
    {
        var catalog = new ScenarioProfileCatalog
        {
            Profiles =
            [
                new ScenarioProfile
                {
                    Id = "p-1",
                    Name = "日常模式",
                    Settings = Settings(("CS2", "cs2", CpuPriority.High, IoPriority.High)),
                },
            ],
        };

        Assert.True(Store.Save(catalog).Succeeded);

        using var document = JsonDocument.Parse(File.ReadAllText(FilePath));
        var profile = document.RootElement.GetProperty("profiles")[0];
        var settings = profile.GetProperty("settings");
        Assert.Equal(OptimizerSettings.CurrentSchemaVersion, settings.GetProperty("schemaVersion").GetInt32());

        var game = settings.GetProperty("games")[0];
        Assert.Equal("CS2", game.GetProperty("Name").GetString());
        Assert.Equal("cs2", game.GetProperty("Process").GetString());
        Assert.Equal((int)CpuPriority.High, game.GetProperty("Cpu").GetInt32());
        Assert.Equal((int)IoPriority.High, game.GetProperty("Io").GetInt32());

        var antiCheat = settings.GetProperty("antiCheat")[0];
        Assert.Equal("ACE", antiCheat.GetProperty("Name").GetString());
        Assert.Equal("Idle", antiCheat.GetProperty("Priority").GetString());
    }

    [Fact]
    public void Save_ReplacesAtomically_WithoutLeavingTempFile()
    {
        Assert.True(Store.Save(new ScenarioProfileCatalog
        {
            Profiles = [new ScenarioProfile { Id = "p-1", Name = "第一版" }],
        }).Succeeded);
        var first = File.ReadAllText(FilePath);

        Assert.True(Store.Save(new ScenarioProfileCatalog
        {
            Profiles = [new ScenarioProfile { Id = "p-2", Name = "第二版" }],
        }).Succeeded);

        Assert.NotEqual(first, File.ReadAllText(FilePath));
        Assert.False(File.Exists(FilePath + ".tmp"));
        Assert.Single(Store.Load().Catalog.Profiles);
    }

    /// <summary>
    /// SET-04 判别性用例（时钟无关，沿 SET-03 模板）：旧口径的固定临时名 <c>profiles.json.tmp</c>
    /// 被独占持有（旧版本残留 / 并发写者占用）也不影响本次写入 —— 唯一临时文件命名不再触碰该路径。
    /// </summary>
    [Fact]
    public void Save_DoesNotDependOnTheLegacySharedTempPath()
    {
        var legacyTemp = FilePath + ".tmp";
        File.WriteAllText(legacyTemp, "旧口径残留的临时文件");

        using (new FileStream(legacyTemp, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var result = Store.Save(new ScenarioProfileCatalog
            {
                Profiles = [new ScenarioProfile { Id = "p-1", Name = "游戏模式" }],
            });

            Assert.True(result.Succeeded);
        }

        // 固定旧名原样保留（不属于本次写入的所有物），本次写入经唯一临时名完成并已无自有残留。
        Assert.Equal("旧口径残留的临时文件", File.ReadAllText(legacyTemp));
        Assert.True(File.Exists(FilePath));
        Assert.Single(Store.Load().Catalog.Profiles);
        Assert.Equal([legacyTemp], Directory.GetFiles(_directory, "*.tmp"));
    }

    /// <summary>SET-04：目标被独占导致替换失败时，失败如实折算且本次自有临时文件无残留、原文件逐字节不变。</summary>
    [Fact]
    public void Save_TargetHeldExclusively_FailsWithoutResidue()
    {
        Assert.True(Store.Save(new ScenarioProfileCatalog
        {
            Profiles = [new ScenarioProfile { Id = "p-1", Name = "第一版" }],
        }).Succeeded);
        var before = File.ReadAllText(FilePath);

        using (new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var result = Store.Save(new ScenarioProfileCatalog
            {
                Profiles = [new ScenarioProfile { Id = "p-2", Name = "第二版" }],
            });

            Assert.False(result.Succeeded);
            Assert.Contains("保存 profiles.json 失败", result.Error);
        }

        Assert.Equal(before, File.ReadAllText(FilePath));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public void Load_CorruptJson_ReturnsCorruptWithoutOverwritingFile()
    {
        File.WriteAllText(FilePath, "{ this is not json");

        var result = Store.Load();

        Assert.Equal(SettingsLoadOutcome.Corrupt, result.Outcome);
        Assert.False(result.CanApplyToSystem);
        Assert.Empty(result.Catalog.Profiles);
        // 损坏文件必须保持原样：下一次用户手工修复仍有可能。
        Assert.Equal("{ this is not json", File.ReadAllText(FilePath));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"schemaVersion\":2,\"profiles\":[]}")]
    [InlineData("{\"schemaVersion\":\"1\",\"profiles\":[]}")]
    public void Load_UnsupportedOrMissingSchemaVersion_ReturnsCorrupt(string json)
    {
        File.WriteAllText(FilePath, json);

        var result = Store.Load();

        Assert.Equal(SettingsLoadOutcome.Corrupt, result.Outcome);
        Assert.False(result.CanApplyToSystem);
        Assert.Contains("schemaVersion", result.FallbackReason);
    }

    [Fact]
    public void Load_MissingProfilesArray_ReturnsCorrupt()
    {
        File.WriteAllText(FilePath, "{\"schemaVersion\":1,\"activeProfileId\":null}");

        var result = Store.Load();

        Assert.Equal(SettingsLoadOutcome.Corrupt, result.Outcome);
        Assert.Contains("profiles", result.FallbackReason);
    }

    [Fact]
    public void Load_InvalidProfileEntries_AreSkippedWithWarnings()
    {
        File.WriteAllText(FilePath, """
        {
          "schemaVersion": 1,
          "profiles": [
            { "name": "没有标识", "settings": { "schemaVersion": 1 } },
            { "id": "p-2", "name": "  ", "settings": { "schemaVersion": 1 } },
            { "id": "p-3", "name": "没有内嵌配置" },
            { "id": "p-4", "name": "内嵌版本过新", "settings": { "schemaVersion": 9 } },
            { "id": "p-5", "name": " 有效档案 ", "settings": { "schemaVersion": 1 } }
          ]
        }
        """);

        var result = Store.Load();

        Assert.Equal(SettingsLoadOutcome.Ok, result.Outcome);
        Assert.True(result.CanApplyToSystem);
        var profile = Assert.Single(result.Catalog.Profiles);
        Assert.Equal("p-5", profile.Id);
        Assert.Equal("有效档案", profile.Name);
        Assert.Empty(profile.Settings.Games);
        Assert.Equal(4, result.Warnings.Count);
    }

    [Fact]
    public void Load_InvalidEntriesInsideProfileSettings_AreSkippedWithWarning()
    {
        File.WriteAllText(FilePath, """
        {
          "schemaVersion": 1,
          "profiles": [
            {
              "id": "p-1",
              "name": "游戏模式",
              "settings": {
                "schemaVersion": 1,
                "games": [
                  { "Name": "好条目", "Process": "good", "Cpu": 3, "Io": 2 },
                  { "Name": "坏条目", "Process": "bad", "Cpu": 99, "Io": 2 }
                ],
                "antiCheat": [
                  { "Name": "坏反作弊", "Process": "ace", "Priority": "NotAPriority" }
                ]
              }
            }
          ]
        }
        """);

        var result = Store.Load();

        Assert.Equal(SettingsLoadOutcome.Ok, result.Outcome);
        var profile = Assert.Single(result.Catalog.Profiles);
        Assert.Equal("好条目", Assert.Single(profile.Settings.Games).Name);
        Assert.Empty(profile.Settings.AntiCheat);
        Assert.Equal(2, result.Warnings.Count);
    }

    [Fact]
    public void Load_DuplicateProfileIds_KeepsFirstWithWarning()
    {
        File.WriteAllText(FilePath, """
        {
          "schemaVersion": 1,
          "profiles": [
            { "id": "p-1", "name": "第一个", "settings": { "schemaVersion": 1 } },
            { "id": "p-1", "name": "重复的", "settings": { "schemaVersion": 1 } }
          ]
        }
        """);

        var result = Store.Load();

        var profile = Assert.Single(result.Catalog.Profiles);
        Assert.Equal("第一个", profile.Name);
        Assert.Contains(result.Warnings, warning => warning.Contains("重复"));
    }

    [Fact]
    public void Load_ActiveProfileIdPointingNowhere_IsIgnoredWithWarning()
    {
        File.WriteAllText(FilePath, """
        {
          "schemaVersion": 1,
          "activeProfileId": "p-deleted",
          "profiles": [ { "id": "p-1", "name": "游戏模式", "settings": { "schemaVersion": 1 } } ]
        }
        """);

        var result = Store.Load();

        Assert.Null(result.Catalog.ActiveProfileId);
        Assert.Null(result.Catalog.Active);
        Assert.Contains(result.Warnings, warning => warning.Contains("p-deleted"));
        // 不静默改写文件：警告之外一个字节都不动。
        Assert.Contains("\"p-deleted\"", File.ReadAllText(FilePath));
    }

    [Fact]
    public void Load_PendingProfileIdPointingNowhere_IsIgnoredWithWarning()
    {
        File.WriteAllText(FilePath, """
        {
          "schemaVersion": 1,
          "pendingProfileId": "p-deleted",
          "profiles": [ { "id": "p-1", "name": "游戏模式", "settings": { "schemaVersion": 1 } } ]
        }
        """);

        var result = Store.Load();

        Assert.Null(result.Catalog.PendingProfileId);
        Assert.Contains(result.Warnings, warning => warning.Contains("p-deleted"));
    }

    [Fact]
    public void Load_SwitchMissing_DefaultsToOff()
    {
        File.WriteAllText(FilePath, """
        {
          "schemaVersion": 1,
          "profiles": [
            { "id": "p-1", "name": "无开关", "switches": { "powerPlan": true }, "settings": { "schemaVersion": 1 } }
          ]
        }
        """);

        var switches = Store.Load().Catalog.Profiles[0].Switches;

        Assert.False(switches.AntiCheatSubscription);
        Assert.False(switches.GameAffinitySubscription);
        Assert.False(switches.GameExitSubscription);
        Assert.True(switches.PowerPlan);
    }

    /// <summary>文件被独占打开（模拟备份 / 杀软占用）：有限重试后按 Transient 上报，不抛异常。</summary>
    [Fact]
    public void Load_TransientReadFailure_ReturnsTransient()
    {
        Assert.True(Store.Save(new ScenarioProfileCatalog
        {
            Profiles = [new ScenarioProfile { Id = "p-1", Name = "游戏模式" }],
        }).Succeeded);

        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = Store.Load();

            Assert.Equal(SettingsLoadOutcome.Transient, result.Outcome);
            Assert.False(result.CanApplyToSystem);
            Assert.Empty(result.Catalog.Profiles);
            Assert.Contains("读取 profiles.json 失败", result.FallbackReason);
        }

        // 文件依旧可用：下一次读取恢复正常（不是永久损坏）。
        Assert.Equal(SettingsLoadOutcome.Ok, Store.Load().Outcome);
    }

    [Fact]
    public void Load_OversizeFile_ReturnsCorruptWithoutParsing()
    {
        File.WriteAllText(FilePath, new string(' ', (int)ScenarioProfileCatalog.MaxFileBytes + 1024));

        var result = Store.Load();

        Assert.Equal(SettingsLoadOutcome.Corrupt, result.Outcome);
        Assert.Contains("超过上限", result.FallbackReason);
    }

    [Fact]
    public void Save_WithExpectedRevision_RejectsStaleSnapshotWithoutClobbering()
    {
        var storeA = Store;
        var storeB = Store;
        Assert.True(storeA.Save(new ScenarioProfileCatalog
        {
            Profiles = [new ScenarioProfile { Id = "p-1", Name = "第一版" }],
        }).Succeeded);

        var observedByB = storeB.Load();
        Assert.Equal(SettingsLoadOutcome.Ok, observedByB.Outcome);
        Assert.False(string.IsNullOrEmpty(observedByB.Revision));

        // A 在 B 读取之后又写入一次 → B 拿旧 Revision 保存必须结构化冲突失败且不覆盖 A 的内容。
        Assert.True(storeA.Save(new ScenarioProfileCatalog
        {
            Profiles = [new ScenarioProfile { Id = "p-1", Name = "A 的新版本" }],
        }, observedByB.Revision).Succeeded);

        var staleSave = storeB.Save(new ScenarioProfileCatalog
        {
            Profiles = [new ScenarioProfile { Id = "p-2", Name = "B 的旧快照覆盖" }],
        }, observedByB.Revision);

        Assert.False(staleSave.Succeeded);
        Assert.True(staleSave.Conflict);
        Assert.False(staleSave.Error is null);
        Assert.Equal("A 的新版本", Assert.Single(storeB.Load().Catalog.Profiles).Name);

        // B 重新读取最新 Revision 后即可正常保存。
        var fresh = storeB.Load();
        Assert.True(storeB.Save(new ScenarioProfileCatalog
        {
            Profiles = [new ScenarioProfile { Id = "p-2", Name = "B 基于最新版的修改" }],
        }, fresh.Revision).Succeeded);
        Assert.Equal("B 基于最新版的修改", Assert.Single(storeA.Load().Catalog.Profiles).Name);
    }

    [Fact]
    public void Save_WithExpectedRevision_HandlesMissingFileExpectation()
    {
        var initial = Store.Load();
        Assert.Equal(SettingsLoadOutcome.Missing, initial.Outcome);
        Assert.False(string.IsNullOrEmpty(initial.Revision));

        // 期望文件仍不存在：当另一个实例已创建文件时不得覆盖。
        Assert.True(new JsonScenarioProfileStore(FilePath).Save(new ScenarioProfileCatalog
        {
            Profiles = [new ScenarioProfile { Id = "p-other", Name = "别的进程先建" }],
        }).Succeeded);

        var createAfterMissing = Store.Save(new ScenarioProfileCatalog
        {
            Profiles = [new ScenarioProfile { Id = "p-1", Name = "不应写入" }],
        }, initial.Revision);
        Assert.False(createAfterMissing.Succeeded);
        Assert.True(createAfterMissing.Conflict);
        Assert.Equal("p-other", Assert.Single(Store.Load().Catalog.Profiles).Id);
    }

    [Fact]
    public void Save_WhenCrossProcessWriteLockHeld_FailsBoundedWithoutTouchingFileAndRecoversAfterRelease()
    {
        Assert.True(Store.Save(new ScenarioProfileCatalog
        {
            Profiles = [new ScenarioProfile { Id = "p-1", Name = "原版" }],
        }).Succeeded);
        var before = File.ReadAllText(FilePath);

        var impatientStore = new JsonScenarioProfileStore(FilePath, TimeSpan.Zero, TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(10));
        using (new FileStream(FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var failedSave = impatientStore.Save(new ScenarioProfileCatalog
            {
                Profiles = [new ScenarioProfile { Id = "p-2", Name = "被锁阻塞" }],
            });
            Assert.False(failedSave.Succeeded);
            Assert.Contains("锁", failedSave.Error);

            var failedPatch = impatientStore.UpdateCatalog(latest =>
                latest.With(latest.Profiles, "p-2", null));
            Assert.False(failedPatch.Succeeded);

            // 短写锁被外部持有时，只读 Load 不依赖写锁且仍可读旧版本。
            Assert.Equal("原版", Assert.Single(impatientStore.Load().Catalog.Profiles).Name);
        }

        Assert.Equal(before, File.ReadAllText(FilePath));
        Assert.True(impatientStore.Save(new ScenarioProfileCatalog
        {
            Profiles = [new ScenarioProfile { Id = "p-2", Name = "解锁后正常" }],
        }).Succeeded);
    }

    [Fact]
    public void SwitchLock_SerializesSwitchToAcrossInstances_WithoutBlockingShortSave()
    {
        var storeA = new JsonScenarioProfileStore(FilePath, TimeSpan.Zero, TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(10));
        var storeB = new JsonScenarioProfileStore(FilePath, TimeSpan.Zero, TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(10));

        using (var held = storeA.TryAcquireSwitchLock(TimeSpan.FromMilliseconds(100), out var errorA))
        {
            Assert.NotNull(held);
            Assert.Null(errorA);

            var competing = storeB.TryAcquireSwitchLock(TimeSpan.FromMilliseconds(80), out var errorB);
            Assert.Null(competing);
            Assert.NotNull(errorB);

            // 持有 switch.lock 期间调用普通 Save 不会自死锁（Save 只取独立的 profiles.json.lock）。
            Assert.True(storeA.Save(new ScenarioProfileCatalog
            {
                Profiles = [new ScenarioProfile { Id = "p-in-switch", Name = "锁内保存" }],
            }).Succeeded);
        }

        using (var acquiredAfterRelease = storeB.TryAcquireSwitchLock(TimeSpan.FromMilliseconds(200), out var errorAfter))
        {
            Assert.NotNull(acquiredAfterRelease);
            Assert.Null(errorAfter);
        }
    }

    [Fact]
    public async Task UpdateCatalog_ConcurrentPatchesFromMultipleInstances_PreserveAllProfiles()
    {
        Assert.True(Store.Save(ScenarioProfileCatalog.Empty).Succeeded);

        var tasks = Enumerable.Range(0, 4).Select(worker => Task.Run(() =>
        {
            var store = new JsonScenarioProfileStore(FilePath);
            for (var i = 0; i < 5; i++)
            {
                var id = $"w{worker}-{i}";
                var saved = store.UpdateCatalog(latest =>
                    latest.With([.. latest.Profiles, new ScenarioProfile { Id = id, Name = id }], latest.ActiveProfileId));
                Assert.True(saved.Succeeded, saved.Error);
            }
        })).ToArray();
        await Task.WhenAll(tasks);

        var loaded = Store.Load();
        Assert.Equal(SettingsLoadOutcome.Ok, loaded.Outcome);
        Assert.Equal(20, loaded.Catalog.Profiles.Count);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    private static OptimizerSettings Settings(params (string Name, string Process, CpuPriority Cpu, IoPriority Io)[] games) => new()
    {
        Games = games.Select(g => new GameDefinition { Name = g.Name, Process = g.Process, Cpu = g.Cpu, Io = g.Io }).ToList(),
        AntiCheat = [new AntiCheatDefinition { Name = "ACE", Process = "ace", Priority = AntiCheatPriority.Idle }],
    };
}
