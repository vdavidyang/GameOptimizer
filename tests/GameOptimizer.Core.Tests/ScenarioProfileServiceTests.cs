using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Profiles;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 场景配置档用例（FEAT-11）：切换前的上一档捕获与写前备份、经既有收敛路径的应用、
/// 半切换的如实上报与重试收敛，以及"档案文件不可用 / 读不到当前状态时绝不开始切换"。
/// </summary>
public sealed class ScenarioProfileServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "GameOptimizerTests",
        "profile-switch-" + Guid.NewGuid().ToString("N"));

    private readonly FakeProfileStore _profiles = new();
    private readonly FakeSettingsStore _settings = new();
    private readonly FakeWmiManager _wmi = new();
    private readonly FakePowerPlanAdapter _powerPlans = new();

    public ScenarioProfileServiceTests()
    {
        Directory.CreateDirectory(_directory);
        _settingsFilePath = Path.Combine(_directory, "games.json");
        // SET-03：写前备份由设置存储的写入工作单元完成，替身按同一路径模拟（真实文件仍由用例自行布景）。
        _settings.FilePath = _settingsFilePath;
    }

    private readonly string _settingsFilePath;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // 忽略临时目录清理失败。
        }
    }

    private ScenarioProfileService CreateService() => new(
        _profiles,
        _settings,
        new AntiCheatSubscriptionService(_wmi),
        new GameAffinitySubscriptionService(_wmi),
        new GameExitSubscriptionService(_wmi),
        new GameLaunchSubscriptionService(_wmi),
        new PowerPlanService(_powerPlans, new FakeStateStore()),
        new WorkerInstallation(@"C:\Program Files\GameOptimizer\Worker\GameOptimizer.Worker.exe"));

    // ---------- 保存 ----------

    [Fact]
    public void SaveCurrent_CapturesLiveSettingsSwitchesAndMarksActive()
    {
        _settings.Current = SettingsWith(("League of Legends", "LeagueClient"));
        MarkSubscriptions(antiCheat: true, affinity: true, gameExit: false, gameLaunch: true);
        _powerPlans.AddGamePlan(active: true);

        var result = CreateService().SaveCurrent("  游戏模式  ");

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("游戏模式", result.Profile!.Name);
        var saved = Assert.Single(_profiles.Catalog.Profiles);
        Assert.Equal("游戏模式", saved.Name);
        Assert.True(saved.Switches.AntiCheatSubscription);
        Assert.True(saved.Switches.GameAffinitySubscription);
        Assert.False(saved.Switches.GameExitSubscription);
        Assert.True(saved.Switches.GameLaunchSubscription);
        Assert.True(saved.Switches.PowerPlan);
        Assert.Equal("League of Legends", Assert.Single(saved.Settings.Games).Name);
        Assert.Equal(saved.Id, _profiles.Catalog.ActiveProfileId);
        Assert.Contains("1 个游戏", result.Message);
    }

    [Fact]
    public void SaveCurrent_DoesNotHoldTheStoreInstance()
    {
        _settings.Current = SettingsWith(("CS2", "cs2"));

        var service = CreateService();
        Assert.True(service.SaveCurrent("游戏模式").Succeeded);

        // 捕获的必须是副本：之后对存储里配置的修改不能改写档案快照。
        _settings.Current.Games.Add(new GameDefinition
        {
            Name = "后加的",
            Process = "later",
            Cpu = CpuPriority.Normal,
            Io = IoPriority.Normal,
        });

        Assert.Single(_profiles.Catalog.Profiles[0].Settings.Games);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void SaveCurrent_EmptyName_IsRejectedWithoutWriting(string name)
    {
        var result = CreateService().SaveCurrent(name);

        Assert.False(result.Succeeded);
        Assert.Contains("名称不得为空", result.Error);
        Assert.Equal(0, _profiles.SaveCalls);
    }

    [Fact]
    public void SaveCurrent_ReservedPreviousName_IsRejected()
    {
        var result = CreateService().SaveCurrent(ScenarioProfile.PreviousProfileName);

        Assert.False(result.Succeeded);
        Assert.Contains("保留名称", result.Error);
        Assert.Equal(0, _profiles.SaveCalls);
    }

    [Fact]
    public void SaveCurrent_TooLongName_IsRejected()
    {
        var result = CreateService().SaveCurrent(new string('档', ScenarioProfile.MaxNameLength + 1));

        Assert.False(result.Succeeded);
        Assert.Contains("不得超过", result.Error);
    }

    [Fact]
    public void SaveCurrent_DuplicateName_IsRejected()
    {
        _profiles.Catalog = new ScenarioProfileCatalog
        {
            Profiles = [new ScenarioProfile { Id = "p-1", Name = "游戏模式" }],
        };

        var result = CreateService().SaveCurrent("游戏模式");

        Assert.False(result.Succeeded);
        Assert.Contains("同名", result.Error);
        Assert.Equal(0, _profiles.SaveCalls);
    }

    [Fact]
    public void SaveCurrent_AtProfileCap_IsRejected()
    {
        _profiles.Catalog = new ScenarioProfileCatalog
        {
            Profiles = Enumerable.Range(0, ScenarioProfileCatalog.MaxProfiles)
                .Select(i => new ScenarioProfile { Id = $"p-{i}", Name = $"档 {i}" })
                .ToList(),
        };

        var result = CreateService().SaveCurrent("再多一个");

        Assert.False(result.Succeeded);
        Assert.Contains("上限", result.Error);
        Assert.Equal(0, _profiles.SaveCalls);
    }

    /// <summary>CFG-01：不可用于系统写入的 games.json 不允许被"存档"成看起来可用的快照。</summary>
    [Fact]
    public void SaveCurrent_UnusableSettings_IsRejectedWithoutWriting()
    {
        _settings.Outcome = SettingsLoadOutcome.Corrupt;

        var result = CreateService().SaveCurrent("游戏模式");

        Assert.False(result.Succeeded);
        Assert.Contains("读取当前状态失败", result.Error);
        Assert.Contains("配置损坏", result.Error);
        Assert.Equal(0, _profiles.SaveCalls);
    }

    [Fact]
    public void SaveCurrent_SubscriptionInspectFailure_IsRejected()
    {
        _wmi.FailInspect = true;

        var result = CreateService().SaveCurrent("游戏模式");

        Assert.False(result.Succeeded);
        Assert.Contains("无法确认反作弊订阅状态", result.Error);
        Assert.Equal(0, _profiles.SaveCalls);
    }

    [Fact]
    public void SaveCurrent_PowerPlanEnumerationFailure_IsRejected()
    {
        _powerPlans.FailList = true;

        var result = CreateService().SaveCurrent("游戏模式");

        Assert.False(result.Succeeded);
        Assert.Contains("枚举电源方案失败", result.Error);
        Assert.Equal(0, _profiles.SaveCalls);
    }

    [Fact]
    public void SaveCurrent_UnusableProfileFile_IsRejected()
    {
        _profiles.Outcome = SettingsLoadOutcome.Corrupt;
        _profiles.FallbackReason = "profiles.json 的 schemaVersion=9 不是当前支持的版本 1";

        var result = CreateService().SaveCurrent("游戏模式");

        Assert.False(result.Succeeded);
        Assert.Contains("配置档文件不可用", result.Error);
        Assert.Equal(0, _profiles.SaveCalls);
    }

    [Fact]
    public void SaveCurrent_StoreSaveFailure_IsReported()
    {
        _profiles.FailSave = "磁盘只读";

        var result = CreateService().SaveCurrent("游戏模式");

        Assert.False(result.Succeeded);
        Assert.Contains("磁盘只读", result.Error);
    }

    // ---------- 删除 ----------

    [Fact]
    public void Delete_RemovesProfileAndClearsActiveMarker()
    {
        _profiles.Catalog = new ScenarioProfileCatalog
        {
            ActiveProfileId = "p-1",
            Profiles =
            [
                new ScenarioProfile { Id = "p-1", Name = "游戏模式" },
                new ScenarioProfile { Id = "p-2", Name = "日常模式" },
            ],
        };

        var result = CreateService().Delete("p-1");

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("日常模式", Assert.Single(_profiles.Catalog.Profiles).Name);
        Assert.Null(_profiles.Catalog.ActiveProfileId);
        Assert.Equal(0, _settings.SaveCalls);
    }

    [Fact]
    public void Delete_KeepsActiveMarkerForOtherProfile()
    {
        _profiles.Catalog = new ScenarioProfileCatalog
        {
            ActiveProfileId = "p-2",
            Profiles =
            [
                new ScenarioProfile { Id = "p-1", Name = "游戏模式" },
                new ScenarioProfile { Id = "p-2", Name = "日常模式" },
            ],
        };

        Assert.True(CreateService().Delete("p-1").Succeeded);

        Assert.Equal("p-2", _profiles.Catalog.ActiveProfileId);
    }

    [Fact]
    public void Delete_UnknownProfile_Fails()
    {
        var result = CreateService().Delete("p-missing");

        Assert.False(result.Succeeded);
        Assert.Contains("未找到配置档", result.Error);
        Assert.Equal(0, _profiles.SaveCalls);
    }

    // ---------- 切换 ----------

    [Fact]
    public void SwitchTo_CapturesPreviousWritesSettingsAppliesSwitchesAndRecordsActive()
    {
        _settings.Current = SettingsWith(("旧游戏", "old"));
        MarkSubscriptions(antiCheat: false, affinity: false, gameExit: true);
        _powerPlans.AddGamePlan(active: true);

        var target = Profile("p-game", "游戏模式", SettingsWith(("CS2", "cs2"), ("Dota 2", "dota2")),
            new ScenarioProfileSwitches
            {
                AntiCheatSubscription = true,
                GameAffinitySubscription = true,
                GameExitSubscription = false,
                GameLaunchSubscription = true,
                PowerPlan = true,
            });
        _profiles.Catalog = new ScenarioProfileCatalog { Profiles = [target] };

        var result = CreateService().SwitchTo("p-game");

        Assert.True(result.Succeeded);
        Assert.Null(result.Error);
        Assert.Equal(8, result.Steps.Count);
        Assert.All(result.Steps, step => Assert.False(step.Status.IsFailure(), step.Message));

        // 上一档：切换前的配置与开关（反作弊 / 相关性关、退出还原开、电源计划开）。
        var previous = _profiles.Catalog.Find(ScenarioProfile.PreviousProfileId)!;
        Assert.Equal("旧游戏", Assert.Single(previous.Settings.Games).Name);
        Assert.False(previous.Switches.AntiCheatSubscription);
        Assert.True(previous.Switches.GameExitSubscription);
        Assert.True(previous.Switches.PowerPlan);

        // 机器级配置：目标档案的列表，且是独立副本。
        Assert.Equal(1, _settings.SaveCalls);
        Assert.NotSame(target.Settings, _settings.LastSaved);
        Assert.Equal(2, _settings.LastSaved!.Games.Count);

        // 订阅：档案开启的三条被创建，档案关闭的一条被精确移除；回调都指向 Worker 的四个命令。
        Assert.Equal(
            new[]
            {
                KnownIdentifiers.AntiCheatWmiFilterName,
                KnownIdentifiers.GameAffinityWmiFilterName,
                KnownIdentifiers.GameLaunchWmiFilterName,
            },
            _wmi.Requests.Select(request => request.FilterName).ToArray());
        Assert.Contains(_wmi.Requests, request => request.ConsumerCommandLineTemplate.EndsWith(
            KnownIdentifiers.WorkerCommandOptimizeAntiCheat, StringComparison.Ordinal));
        Assert.Contains(_wmi.Requests, request => request.ConsumerCommandLineTemplate.EndsWith(
            KnownIdentifiers.WorkerCommandOptimizeGameAffinity, StringComparison.Ordinal));
        Assert.Contains(_wmi.Requests, request => request.ConsumerCommandLineTemplate.EndsWith(
            KnownIdentifiers.WorkerCommandActivatePowerPlan, StringComparison.Ordinal));
        Assert.Contains(_wmi.Removed, removed => removed.Filter == KnownIdentifiers.GameExitWmiFilterName);

        // 电源计划：档案要求开启 → 走既有创建 / 激活路径。
        Assert.True(_powerPlans.HasGamePlan);
        Assert.Equal("p-game", _profiles.Catalog.ActiveProfileId);
    }

    [Fact]
    public void SwitchTo_ProfileWithoutPrevious_KeepsSubscriptionsOffAndDeletesPlan()
    {
        _settings.Current = SettingsWith(("旧游戏", "old"));
        MarkSubscriptions(antiCheat: true, affinity: true, gameExit: true);
        _powerPlans.AddGamePlan(active: true);

        _profiles.Catalog = new ScenarioProfileCatalog
        {
            Profiles = [Profile("p-daily", "日常模式", SettingsWith(("CS2", "cs2")), new ScenarioProfileSwitches())],
        };

        var result = CreateService().SwitchTo("p-daily");

        Assert.True(result.Succeeded);
        Assert.Equal(4, _wmi.Removed.Count);
        Assert.Empty(_wmi.Requests);
        Assert.False(_powerPlans.HasGamePlan);
        Assert.Equal(KnownIdentifiers.BalancedPowerPlanGuid, _powerPlans.ActiveGuid);
        Assert.Equal("p-daily", _profiles.Catalog.ActiveProfileId);
    }

    [Fact]
    public void SwitchTo_PreviousProfile_DoesNotOverwriteItself()
    {
        var previousSnapshot = Profile(
            ScenarioProfile.PreviousProfileId,
            ScenarioProfile.PreviousProfileName,
            SettingsWith(("切回后的列表", "restored")));
        _profiles.Catalog = new ScenarioProfileCatalog
        {
            ActiveProfileId = "p-game",
            Profiles = [previousSnapshot, Profile("p-game", "游戏模式", SettingsWith(("CS2", "cs2")))],
        };
        _settings.Current = SettingsWith(("CS2", "cs2"));

        var result = CreateService().SwitchTo(ScenarioProfile.PreviousProfileId);

        Assert.True(result.Succeeded);
        Assert.Equal(OperationStatus.Skipped, result.Steps[0].Status);
        Assert.Null(result.PreviousProfile);
        var previous = _profiles.Catalog.Find(ScenarioProfile.PreviousProfileId)!;
        Assert.Equal("切回后的列表", Assert.Single(previous.Settings.Games).Name);
        Assert.Equal("切回后的列表", Assert.Single(_settings.LastSaved!.Games).Name);
        Assert.Equal(ScenarioProfile.PreviousProfileId, _profiles.Catalog.ActiveProfileId);
    }

    [Fact]
    public void SwitchTo_EmptyTargetLists_DisablesSubscriptionsAndReportsSkipped()
    {
        var target = new ScenarioProfile
        {
            Id = "p-empty",
            Name = "空列表",
            Switches = new ScenarioProfileSwitches { AntiCheatSubscription = true, GameAffinitySubscription = true },
            Settings = new OptimizerSettings(),
        };
        _profiles.Catalog = new ScenarioProfileCatalog { Profiles = [target] };

        var result = CreateService().SwitchTo("p-empty");

        // WMI-02：空列表是合法配置——不创建空查询订阅，改为禁用并按"跳过"呈现，不算失败。
        Assert.True(result.Succeeded);
        Assert.Empty(_wmi.Requests);
        Assert.Equal(4, _wmi.Removed.Count);
        Assert.Equal(2, result.Steps.Count(step => step.Status == OperationStatus.Skipped));
        Assert.Contains(result.Steps, step => step.Status == OperationStatus.Skipped && step.Message!.Contains("为空"));
    }

    /// <summary>SEC-05：档案配置里的受保护 / 路径形态条目在写回前过滤，其余条目照常应用。</summary>
    [Fact]
    public void SwitchTo_ProfileWithProtectedEntries_FiltersBeforeWriting()
    {
        var target = new ScenarioProfile
        {
            Id = "p-mixed",
            Name = "混合档",
            Switches = new ScenarioProfileSwitches(),
            Settings = new OptimizerSettings
            {
                Games =
                [
                    new GameDefinition { Name = "登录进程", Process = "lsass.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
                    new GameDefinition { Name = "安全游戏", Process = "safe.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
                ],
                AntiCheat = [new AntiCheatDefinition { Name = "服务宿主", Process = "svchost", Priority = AntiCheatPriority.Idle }],
            },
        };
        _profiles.Catalog = new ScenarioProfileCatalog { Profiles = [target] };

        var result = CreateService().SwitchTo("p-mixed");

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(1, _settings.SaveCalls);
        Assert.Equal("safe.exe", Assert.Single(_settings.Current.Games).Process);
        Assert.Empty(_settings.Current.AntiCheat);
        var settingsStep = Assert.Single(result.Steps, step => step.Target == "机器级配置（games.json）");
        Assert.Contains("已过滤", settingsStep.Message);
    }

    /// <summary>SEC-05：档案配置全部不得写入时拒绝切换，不保存上一档、不写系统。</summary>
    [Fact]
    public void SwitchTo_ProfileWithOnlyProtectedEntries_RefusesWithoutAnyWrite()
    {
        var target = new ScenarioProfile
        {
            Id = "p-protected",
            Name = "仅受保护",
            Switches = new ScenarioProfileSwitches { AntiCheatSubscription = true },
            Settings = new OptimizerSettings
            {
                Games = [new GameDefinition { Name = "登录进程", Process = "lsass.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
                AntiCheat = [new AntiCheatDefinition { Name = "服务宿主", Process = "svchost", Priority = AntiCheatPriority.Idle }],
            },
        };
        _profiles.Catalog = new ScenarioProfileCatalog { Profiles = [target] };

        var result = CreateService().SwitchTo("p-protected");

        Assert.False(result.Succeeded);
        Assert.Contains("全部不得写入", result.Error);
        Assert.Equal(0, _settings.SaveCalls);
        Assert.Equal(0, _profiles.SaveCalls);
        Assert.Empty(_wmi.Requests);
        Assert.Empty(_wmi.Removed);
    }

    [Fact]
    public void SwitchTo_UnusableProfileFile_RefusesBeforeAnySystemWrite()
    {
        _profiles.Outcome = SettingsLoadOutcome.Transient;
        _profiles.FallbackReason = "读取 profiles.json 失败：文件被占用";
        _profiles.Catalog = new ScenarioProfileCatalog
        {
            Profiles = [Profile("p-game", "游戏模式", SettingsWith(("CS2", "cs2")))],
        };

        var result = CreateService().SwitchTo("p-game");

        Assert.False(result.Succeeded);
        Assert.Contains("配置档文件不可用", result.Error);
        Assert.Equal(0, _settings.SaveCalls);
        Assert.Empty(_wmi.Requests);
        Assert.Empty(_wmi.Removed);
        Assert.Equal(0, _profiles.SaveCalls);
    }

    [Theory]
    [InlineData(SettingsLoadOutcome.Corrupt, "配置损坏")]
    [InlineData(SettingsLoadOutcome.Transient, "配置读取失败")]
    public void SwitchTo_UnusableSettings_RefusesBeforePreviousSlotOrSystemWrite(
        SettingsLoadOutcome outcome,
        string expected)
    {
        _settings.Outcome = outcome;
        _profiles.Catalog = new ScenarioProfileCatalog
        {
            Profiles = [Profile("p-game", "游戏模式", SettingsWith(("CS2", "cs2")))],
        };

        var result = CreateService().SwitchTo("p-game");

        Assert.False(result.Succeeded);
        Assert.Contains(expected, result.Error);
        Assert.Equal(0, _settings.SaveCalls);
        Assert.Equal(0, _profiles.SaveCalls);
        Assert.Empty(_wmi.Requests);
        Assert.Empty(_wmi.Removed);
        Assert.False(_powerPlans.HasGamePlan);
    }

    [Fact]
    public void SwitchTo_UnknownProfile_Fails()
    {
        var result = CreateService().SwitchTo("p-missing");

        Assert.False(result.Succeeded);
        Assert.Contains("未找到配置档", result.Error);
        Assert.Equal(0, _settings.SaveCalls);
    }

    /// <summary>读不到当前状态时不保存一份猜出来的"上一档"，也不开始切换。</summary>
    [Fact]
    public void SwitchTo_CaptureFailure_RefusesBeforeAnyWrite()
    {
        _wmi.FailInspect = true;
        _profiles.Catalog = new ScenarioProfileCatalog
        {
            Profiles = [Profile("p-game", "游戏模式", SettingsWith(("CS2", "cs2")))],
        };

        var result = CreateService().SwitchTo("p-game");

        Assert.False(result.Succeeded);
        Assert.Contains("读取当前状态失败", result.Error);
        Assert.Equal(0, _profiles.SaveCalls);
        Assert.Equal(0, _settings.SaveCalls);
        Assert.Empty(_wmi.Requests);
    }

    [Fact]
    public void SwitchTo_SettingsWriteFailure_StopsBeforeSwitches()
    {
        _settings.FailSave = true;
        _profiles.Catalog = new ScenarioProfileCatalog
        {
            Profiles = [Profile("p-game", "游戏模式", SettingsWith(("CS2", "cs2")))],
        };

        var result = CreateService().SwitchTo("p-game");

        Assert.False(result.Succeeded);
        Assert.Contains("写入机器级配置失败", result.Error);
        Assert.Empty(_wmiRemovedOrCreated());
        // 上一档已保存（可回退），但当前档标记没有被改写、订阅与电源计划一个都没动。
        Assert.NotNull(_profiles.Catalog.Find(ScenarioProfile.PreviousProfileId));
        Assert.Null(_profiles.Catalog.ActiveProfileId);
        Assert.Empty(_wmi.Requests);
        Assert.Empty(_wmi.Removed);
        Assert.False(_powerPlans.HasGamePlan || _powerPlans.DuplicateCalls > 0);
    }

    [Fact]
    public void SwitchTo_PartialFailure_ReportsHalfSwitchAndRetryConverges()
    {
        _settings.Current = SettingsWith(("旧状态", "old.exe"));
        _wmi.FailCreate = true;
        _profiles.Catalog = new ScenarioProfileCatalog
        {
            Profiles =
            [
                Profile("p-game", "游戏模式", SettingsWith(("CS2", "cs2")),
                    new ScenarioProfileSwitches { AntiCheatSubscription = true, PowerPlan = true }),
            ],
        };

        var service = CreateService();
        var first = service.SwitchTo("p-game");

        Assert.False(first.Succeeded);
        Assert.Null(first.Error);
        Assert.True(first.HasFailures);
        var failed = Assert.Single(first.Steps, step => step.Status.IsFailure());
        Assert.Equal("反作弊自动优化订阅", failed.Target);
        // 失败步骤不阻断其余步骤：电源计划仍然已按档案创建。
        Assert.True(_powerPlans.HasGamePlan);
        // 半切换不记录当前档（不能把半成品谎报成"已切到该档"）。
        Assert.Null(_profiles.Catalog.ActiveProfileId);
        Assert.Equal("old.exe", Assert.Single(_profiles.Catalog.Find(ScenarioProfile.PreviousProfileId)!.Settings.Games).Process);

        Assert.True(first.IsPartialSwitch);
        Assert.True(first.HasFailures);
        Assert.Equal("p-game", _profiles.Catalog.PendingProfileId);

        _wmi.FailCreate = false;
        var retry = service.SwitchTo("p-game", new ScenarioProfileSwitchOptions { IsRetry = true });

        Assert.True(retry.Succeeded);
        Assert.False(retry.IsPartialSwitch);
        Assert.Equal("p-game", _profiles.Catalog.ActiveProfileId);
        Assert.Null(_profiles.Catalog.PendingProfileId);
        Assert.Single(_wmi.ExistingFilters);
        Assert.Equal("old.exe", Assert.Single(_profiles.Catalog.Find(ScenarioProfile.PreviousProfileId)!.Settings.Games).Process);
    }

    [Fact]
    public void OrdinarySwitchTo_SameTargetAfterHalfSwitch_DoesNotReuseStalePreviousSlot()
    {
        _settings.Current = SettingsWith(("首次前状态", "old.exe"));
        _wmi.FailCreate = true;
        _profiles.Catalog = new ScenarioProfileCatalog
        {
            Profiles =
            [
                Profile("p-game", "游戏模式", SettingsWith(("CS2", "cs2")),
                    new ScenarioProfileSwitches { AntiCheatSubscription = true }),
            ],
        };
        var service = CreateService();

        var first = service.SwitchTo("p-game");
        Assert.True(first.IsPartialSwitch);
        Assert.Equal("p-game", _profiles.Catalog.PendingProfileId);

        // 半切换期间用户在现网做了配置修改：普通（非重试）切换必须按当前现网重拍上一档，不能复用陈旧上一档。
        _settings.Current = SettingsWith(("中途编辑", "interim.exe"));
        _wmi.FailCreate = false;
        var ordinary = service.SwitchTo("p-game");

        Assert.True(ordinary.Succeeded, ordinary.Error);
        Assert.False(ordinary.IsPartialSwitch);
        Assert.Null(_profiles.Catalog.PendingProfileId);
        Assert.Equal("interim.exe", Assert.Single(_profiles.Catalog.Find(ScenarioProfile.PreviousProfileId)!.Settings.Games).Process);
    }

    [Fact]
    public void Retry_WithIsRetryTrue_RetainsPreviousEvenAfterInterimEdits()
    {
        _settings.Current = SettingsWith(("首次前状态", "old.exe"));
        _wmi.FailCreate = true;
        _profiles.Catalog = new ScenarioProfileCatalog
        {
            Profiles =
            [
                Profile("p-game", "游戏模式", SettingsWith(("CS2", "cs2")),
                    new ScenarioProfileSwitches { AntiCheatSubscription = true }),
            ],
        };
        var service = CreateService();
        Assert.True(service.SwitchTo("p-game").IsPartialSwitch);

        _settings.Current = SettingsWith(("中途编辑", "interim.exe"));
        _wmi.FailCreate = false;
        var retry = service.SwitchTo("p-game", new ScenarioProfileSwitchOptions { IsRetry = true });

        Assert.True(retry.Succeeded, retry.Error);
        Assert.Equal("old.exe", Assert.Single(_profiles.Catalog.Find(ScenarioProfile.PreviousProfileId)!.Settings.Games).Process);
    }

    [Fact]
    public void Retry_IsRetryTrueWithoutMatchingPendingProfile_RefreshesPreviousSlot()
    {
        _settings.Current = SettingsWith(("现网状态", "live.exe"));
        _profiles.Catalog = new ScenarioProfileCatalog
        {
            PendingProfileId = "p-other",
            Profiles =
            [
                Profile(ScenarioProfile.PreviousProfileId, ScenarioProfile.PreviousProfileName, SettingsWith(("陈旧上一档", "stale.exe"))),
                Profile("p-game", "游戏模式", SettingsWith(("CS2", "cs2"))),
            ],
        };

        var result = CreateService().SwitchTo("p-game", new ScenarioProfileSwitchOptions { IsRetry = true });

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("live.exe", Assert.Single(_profiles.Catalog.Find(ScenarioProfile.PreviousProfileId)!.Settings.Games).Process);
    }

    [Fact]
    public void SwitchTo_PreWriteAbort_ClearsStalePendingProfileMarker()
    {
        _settings.Current = SettingsWith(("原配置", "orig.exe"));
        _settings.FailSave = true;
        _profiles.Catalog = new ScenarioProfileCatalog
        {
            PendingProfileId = "p-game",
            Profiles = [Profile("p-game", "游戏模式", SettingsWith(("CS2", "cs2")))],
        };

        var result = CreateService().SwitchTo("p-game");

        Assert.False(result.Succeeded);
        Assert.NotNull(result.Error);
        Assert.False(result.IsPartialSwitch);
        Assert.Null(_profiles.Catalog.PendingProfileId);
        Assert.NotNull(_profiles.Catalog.Find(ScenarioProfile.PreviousProfileId));
        Assert.Equal("orig.exe", Assert.Single(_settings.Current.Games).Process);
        Assert.Empty(_wmi.Requests);
    }

    [Fact]
    public void SwitchTo_UnknownProfile_ReportsTargetMissingFlag()
    {
        var result = CreateService().SwitchTo("p-missing");

        Assert.False(result.Succeeded);
        Assert.True(result.TargetMissing);
        Assert.False(result.IsPartialSwitch);
        Assert.Equal(0, _profiles.SaveCalls);
    }

    [Fact]
    public void SwitchTo_SwitchLockUnavailable_RefusesWithoutAnyWrite()
    {
        _profiles.FailSwitchLock = true;
        _profiles.Catalog = new ScenarioProfileCatalog
        {
            Profiles = [Profile("p-game", "游戏模式", SettingsWith(("CS2", "cs2")))],
        };

        var result = CreateService().SwitchTo("p-game");

        Assert.False(result.Succeeded);
        Assert.Contains("互斥锁", result.Error);
        Assert.Equal(0, _profiles.SaveCalls);
        Assert.Equal(0, _settings.SaveCalls);
        Assert.Empty(_wmi.Requests);
        Assert.Empty(_wmi.Removed);
    }

    [Fact]
    public void SwitchTo_ConcurrentProfileAddedDuringSlowSteps_IsPreservedByCompletionMerge()
    {
        var profilesPath = Path.Combine(_directory, "profiles-real.json");
        var store = new JsonScenarioProfileStore(profilesPath);
        Assert.True(store.Save(new ScenarioProfileCatalog
        {
            Profiles = [Profile("p-game", "游戏模式", SettingsWith(("CS2", "cs2")), new ScenarioProfileSwitches { AntiCheatSubscription = true })],
        }).Succeeded);

        var fired = 0;
        _wmi.OnCreate = () =>
        {
            if (Interlocked.Exchange(ref fired, 1) != 0)
            {
                return;
            }

            // 模拟慢速订阅步骤期间另一个进程保存了新档案。
            new JsonScenarioProfileStore(profilesPath).UpdateCatalog(latest =>
                latest.With([.. latest.Profiles, Profile("p-concurrent", "并发新增", SettingsWith(("新增游戏", "added.exe")))], latest.ActiveProfileId));
        };

        var result = CreateServiceWithStore(store).SwitchTo("p-game");

        Assert.True(result.Succeeded, result.Error);
        var reloaded = store.Load().Catalog;
        Assert.Equal("p-game", reloaded.ActiveProfileId);
        Assert.Null(reloaded.PendingProfileId);
        Assert.NotNull(reloaded.Find("p-concurrent"));
        Assert.NotNull(reloaded.Find(ScenarioProfile.PreviousProfileId));
    }

    [Fact]
    public void SwitchTo_TargetDeletedDuringSlowSteps_DoesNotResurrectTargetOrReportCleanSuccess()
    {
        var profilesPath = Path.Combine(_directory, "profiles-real-del.json");
        var store = new JsonScenarioProfileStore(profilesPath);
        Assert.True(store.Save(new ScenarioProfileCatalog
        {
            Profiles = [Profile("p-game", "游戏模式", SettingsWith(("CS2", "cs2")), new ScenarioProfileSwitches { AntiCheatSubscription = true })],
        }).Succeeded);

        var fired = 0;
        _wmi.OnCreate = () =>
        {
            if (Interlocked.Exchange(ref fired, 1) != 0)
            {
                return;
            }

            new JsonScenarioProfileStore(profilesPath).UpdateCatalog(latest =>
                latest.With(latest.Profiles.Where(p => p.Id != "p-game").ToList(), latest.ActiveProfileId, latest.PendingProfileId));
        };

        var result = CreateServiceWithStore(store).SwitchTo("p-game");

        Assert.False(result.Succeeded);
        Assert.Null(result.Error);
        Assert.True(result.IsPartialSwitch);
        var reloaded = store.Load().Catalog;
        Assert.Null(reloaded.Find("p-game"));
        Assert.Null(reloaded.ActiveProfileId);
        Assert.Null(reloaded.PendingProfileId);
    }

    private ScenarioProfileService CreateServiceWithStore(IScenarioProfileStore store) => new(
        store,
        _settings,
        new AntiCheatSubscriptionService(_wmi),
        new GameAffinitySubscriptionService(_wmi),
        new GameExitSubscriptionService(_wmi),
        new GameLaunchSubscriptionService(_wmi),
        new PowerPlanService(_powerPlans, new FakeStateStore()),
        new WorkerInstallation(@"C:\Program Files\GameOptimizer\Worker\GameOptimizer.Worker.exe"));

    [Fact]
    public void SwitchTo_AutomaticScenarioKeepsExitSubscriptionForParticipants()
    {
        var participant = new GameDefinition
        {
            Name = "正在运行的游戏",
            Process = "running.exe",
            Cpu = CpuPriority.High,
            Io = IoPriority.High,
        };
        _profiles.Catalog = new ScenarioProfileCatalog
        {
            Profiles =
            [
                Profile("p-game", "游戏模式", new OptimizerSettings(), new ScenarioProfileSwitches()),
            ],
        };

        var result = CreateService().SwitchTo("p-game", new ScenarioProfileSwitchOptions
        {
            EnsureGameExitSubscription = true,
            RequiredGameExitTargets = [participant],
        });

        Assert.True(result.Succeeded, result.Error);
        var request = Assert.Single(_wmi.Requests, request => request.FilterName == KnownIdentifiers.GameExitWmiFilterName);
        Assert.Contains("running.exe", request.Query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SwitchTo_BackupFailure_RefusesBeforeOverwritingGamesJson()
    {
        File.WriteAllText(_settingsFilePath, "原内容");
        _profiles.Catalog = new ScenarioProfileCatalog
        {
            Profiles = [Profile("p-game", "游戏模式", SettingsWith(("CS2", "cs2")))],
        };

        using (new FileStream(_settingsFilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = CreateService().SwitchTo("p-game");

            Assert.False(result.Succeeded);
            Assert.Contains("切换前备份 games.json 失败", result.Error);
            // SET-03：写入工作单元在备份阶段取消 —— 只有一次写入尝试，配置未被覆盖。
            Assert.Equal(1, _settings.SaveCalls);
            Assert.Null(_settings.LastSaved);
            Assert.Empty(_wmi.Requests);
            // 上一档已保存（只动 profiles.json，系统未被改动）。
            Assert.NotNull(_profiles.Catalog.Find(ScenarioProfile.PreviousProfileId));
        }
    }

    [Fact]
    public void SwitchTo_BacksUpExistingGamesJsonBeforeWriting()
    {
        File.WriteAllText(_settingsFilePath, "切换前的内容");
        _profiles.Catalog = new ScenarioProfileCatalog
        {
            Profiles = [Profile("p-game", "游戏模式", SettingsWith(("CS2", "cs2")))],
        };

        var result = CreateService().SwitchTo("p-game");

        Assert.True(result.Succeeded);
        var backup = Assert.Single(Directory.GetFiles(_directory, "games.json.Profile-*.bak"));
        Assert.Equal("切换前的内容", File.ReadAllText(backup));
        Assert.Equal(backup, result.SettingsBackupPath);
    }

    private IReadOnlyList<string> _wmiRemovedOrCreated() =>
        [.. _wmi.Requests.Select(request => request.FilterName), .. _wmi.Removed.Select(removed => removed.Filter)];

    // ---------- 测试夹具 ----------

    private static OptimizerSettings SettingsWith(params (string Name, string Process)[] games) => new()
    {
        Games = games.Select(g => new GameDefinition
        {
            Name = g.Name,
            Process = g.Process,
            Cpu = CpuPriority.High,
            Io = IoPriority.High,
        }).ToList(),
        AntiCheat = [new AntiCheatDefinition { Name = "ACE", Process = "ace", Priority = AntiCheatPriority.Idle }],
    };

    private static ScenarioProfile Profile(
        string id,
        string name,
        OptimizerSettings settings,
        ScenarioProfileSwitches? switches = null) => new()
        {
            Id = id,
            Name = name,
            Switches = switches ?? new ScenarioProfileSwitches(),
            Settings = settings,
        };

    /// <summary>把各条订阅的现网状态摆成指定组合（三要素同时存在或同时不存在；启动激活订阅未指定时视为关）。</summary>
    private void MarkSubscriptions(bool antiCheat, bool affinity, bool gameExit, bool gameLaunch = false)
    {
        _wmi.SetExists(KnownIdentifiers.AntiCheatWmiFilterName, antiCheat);
        _wmi.SetExists(KnownIdentifiers.GameAffinityWmiFilterName, affinity);
        _wmi.SetExists(KnownIdentifiers.GameExitWmiFilterName, gameExit);
        _wmi.SetExists(KnownIdentifiers.GameLaunchWmiFilterName, gameLaunch);
    }

    private sealed class FakeProfileStore : IScenarioProfileStore
    {
        public ScenarioProfileCatalog Catalog { get; set; } = ScenarioProfileCatalog.Empty;
        public SettingsLoadOutcome Outcome { get; set; } = SettingsLoadOutcome.Ok;
        public string? FallbackReason { get; set; }
        public string? FailSave { get; set; }
        public bool FailSwitchLock { get; set; }
        public int SaveCalls { get; private set; }

        public IDisposable? TryAcquireSwitchLock(TimeSpan timeout, out string? error)
        {
            if (FailSwitchLock)
            {
                error = "注入的切换锁占用";
                return null;
            }

            error = null;
            return ScenarioProfileNoopLease.Instance;
        }

        public ScenarioProfileLoadResult Load() => new()
        {
            Catalog = Outcome.CanApplyToSystem() ? Catalog : ScenarioProfileCatalog.Empty,
            Outcome = Outcome,
            FallbackReason = FallbackReason,
        };

        public ScenarioProfileSaveResult Save(ScenarioProfileCatalog catalog)
        {
            SaveCalls++;
            if (FailSave is not null)
            {
                return ScenarioProfileSaveResult.Fail(FailSave);
            }

            Catalog = catalog;
            return ScenarioProfileSaveResult.Ok;
        }
    }

    private sealed class FakeSettingsStore : IGameSettingsStore
    {
        public OptimizerSettings Current { get; set; } = new();
        public SettingsLoadOutcome Outcome { get; set; } = SettingsLoadOutcome.Ok;
        public bool FailSave { get; set; }
        public int SaveCalls { get; private set; }
        public OptimizerSettings? LastSaved { get; private set; }

        /// <summary>机器级配置的所在路径（SET-03：写入工作单元的写前备份按它复制现文件）。</summary>
        public string? FilePath { get; set; }

        public SettingsLoadResult Load() => new()
        {
            Settings = Current,
            Outcome = Outcome,
            FallbackReason = Outcome.CanApplyToSystem() ? null : "游戏配置损坏",
        };

        public SettingsSaveResult Save(OptimizerSettings settings)
        {
            SaveCalls++;
            if (FailSave)
            {
                return SettingsSaveResult.Fail("写入 games.json 失败");
            }

            LastSaved = settings;
            Current = settings;
            return SettingsSaveResult.Ok;
        }

        /// <summary>与真实存储同语义：备份在写入前完成，失败即取消写回。</summary>
        public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options)
        {
            if (string.IsNullOrEmpty(options.BackupReason) || FilePath is null || !File.Exists(FilePath))
            {
                return Save(settings);
            }

            try
            {
                var backupPath = $"{FilePath}.{options.BackupReason}-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
                File.Copy(FilePath, backupPath, overwrite: true);
                // 与真实存储一致：写入阶段失败时备份可能已写成，路径照样返回。
                return Save(settings) with { BackupPath = backupPath };
            }
            catch (Exception ex)
            {
                SaveCalls++;
                return SettingsSaveResult.Fail($"备份 games.json 失败：{ex.Message}") with { BackupFailed = true };
            }
        }
    }

    private sealed class FakeWmiManager : IWmiSubscriptionManager
    {
        private readonly HashSet<string> _existing = new(StringComparer.Ordinal);

        public List<WmiSubscriptionRequest> Requests { get; } = [];
        public List<(string Filter, string Consumer)> Removed { get; } = [];
        public bool FailInspect { get; set; }
        public bool FailCreate { get; set; }
        public bool FailRemove { get; set; }
        public Action? OnCreate { get; set; }

        public IReadOnlyCollection<string> ExistingFilters => _existing;

        public void SetExists(string filterName, bool exists)
        {
            if (exists)
            {
                _existing.Add(filterName);
            }
            else
            {
                _existing.Remove(filterName);
            }
        }

        public WmiSubscriptionState Inspect(string filterName, string consumerName) => FailInspect
            ? new WmiSubscriptionState
            {
                FilterName = filterName,
                ConsumerName = consumerName,
                QuerySucceeded = false,
                Error = "查询失败",
            }
            : new WmiSubscriptionState
            {
                FilterName = filterName,
                ConsumerName = consumerName,
                FilterExists = _existing.Contains(filterName),
                ConsumerExists = _existing.Contains(filterName),
                BindingExists = _existing.Contains(filterName),
            };

        public WmiOperationResult Create(WmiSubscriptionRequest request)
        {
            if (FailCreate)
            {
                return WmiOperationResult.Fail("创建订阅失败");
            }

            Requests.Add(request);
            _existing.Add(request.FilterName);
            OnCreate?.Invoke();
            return WmiOperationResult.Ok;
        }

        public WmiOperationResult Remove(string filterName, string consumerName)
        {
            Removed.Add((filterName, consumerName));
            if (FailRemove)
            {
                return WmiOperationResult.Fail("删除订阅失败");
            }

            _existing.Remove(filterName);
            return WmiOperationResult.Ok;
        }
    }

    private sealed class FakeStateStore : IPowerPlanStateStore
    {
        private string? _previous;

        public string? GetPreviousActiveSchemeGuid() => _previous;

        public void SavePreviousActiveSchemeGuid(string guid) => _previous = guid;

        public void ClearPreviousActiveSchemeGuid() => _previous = null;
    }

    private sealed class FakePowerPlanAdapter : IPowerPlanAdapter
    {
        private readonly List<PowerPlanScheme> _schemes =
        [
            new(KnownIdentifiers.HighPerformancePlanTemplateGuid, "高性能", false),
            new(KnownIdentifiers.BalancedPowerPlanGuid, "平衡", true),
        ];

        public bool FailList { get; set; }
        public int DuplicateCalls { get; private set; }

        public string ActiveGuid { get; private set; } = KnownIdentifiers.BalancedPowerPlanGuid;

        public bool HasGamePlan => _schemes.Any(s =>
            string.Equals(s.Guid, KnownIdentifiers.GamePowerPlanGuid, StringComparison.OrdinalIgnoreCase));

        public void AddGamePlan(bool active)
        {
            _schemes.RemoveAll(s => string.Equals(s.Guid, KnownIdentifiers.GamePowerPlanGuid, StringComparison.OrdinalIgnoreCase));
            _schemes.Add(new PowerPlanScheme(KnownIdentifiers.GamePowerPlanGuid, KnownIdentifiers.PowerPlanName, active));
            if (active)
            {
                ActiveGuid = KnownIdentifiers.GamePowerPlanGuid;
            }
        }

        public PowerPlanListResult ListSchemes() => FailList
            ? PowerPlanListResult.Fail("枚举失败")
            : new PowerPlanListResult(
                true,
                null,
                _schemes.Select(s => s with { IsActive = string.Equals(s.Guid, ActiveGuid, StringComparison.OrdinalIgnoreCase) }).ToList());

        public PowerPlanGuidResult GetActiveScheme() => new(true, 0, ActiveGuid);

        public PowerPlanGuidResult DuplicateScheme(string templateGuid, string? newSchemeGuid = null)
        {
            DuplicateCalls++;
            if (newSchemeGuid is null)
            {
                return new PowerPlanGuidResult(false, 1, null, "未指定 GUID");
            }

            _schemes.Add(new PowerPlanScheme(newSchemeGuid, "副本", false));
            return new PowerPlanGuidResult(true, 0, newSchemeGuid);
        }

        public PowerPlanStepResult RenameScheme(string schemeGuid, string name)
        {
            var index = _schemes.FindIndex(s => string.Equals(s.Guid, schemeGuid, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                return PowerPlanStepResult.Fail("rename", 1, "方案不存在");
            }

            _schemes[index] = _schemes[index] with { Name = name };
            return PowerPlanStepResult.Ok;
        }

        public PowerPlanStepResult SetActiveScheme(string schemeGuid)
        {
            ActiveGuid = schemeGuid;
            return PowerPlanStepResult.Ok;
        }

        public PowerPlanStepResult DeleteScheme(string schemeGuid)
        {
            _schemes.RemoveAll(s => string.Equals(s.Guid, schemeGuid, StringComparison.OrdinalIgnoreCase));
            return PowerPlanStepResult.Ok;
        }

        public PowerPlanSettingsApplyResult ApplyOptimizationSettings(string schemeGuid) => PowerPlanSettingsApplyResult.Ok;
    }
}
