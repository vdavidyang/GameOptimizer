using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>游戏列表增删改查用例（P3-1）：校验、重复进程名拒绝、持久化回读。</summary>
public sealed class GameSettingsServiceTests : IDisposable
{
    private readonly string _filePath;
    private readonly JsonGameSettingsStore _store;
    private readonly GameSettingsService _service;

    public GameSettingsServiceTests()
    {
        _filePath = Path.Combine(Path.GetTempPath(), "go-core-tests", Guid.NewGuid().ToString("N"), "games.json");
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
        _store = new JsonGameSettingsStore(_filePath);
        _service = new GameSettingsService(_store);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path.GetDirectoryName(_filePath)!, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    [Fact]
    public void AddGame_ValidEntry_PersistsToFile()
    {
        var save = _service.AddGame(new GameDefinition { Name = "新游戏", Process = "new.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal });

        Assert.True(save.Succeeded, save.Error);
        var reloaded = _service.Load();
        Assert.Contains(reloaded.Settings.Games, g => g.Process == "new.exe" && g.Cpu == CpuPriority.Normal);
    }

    [Fact]
    public void AddGame_DuplicateProcessName_Rejected()
    {
        var first = _service.AddGame(new GameDefinition { Name = "A", Process = "dup.exe", Cpu = CpuPriority.High, Io = IoPriority.High });

        var second = _service.AddGame(new GameDefinition { Name = "B", Process = "DUP.EXE", Cpu = CpuPriority.High, Io = IoPriority.High });

        Assert.True(first.Succeeded);
        Assert.False(second.Succeeded);
        Assert.Contains("相同进程名", second.Error);
    }

    [Fact]
    public void AddGame_InvalidEntry_RejectedWithoutWrite()
    {
        var save = _service.AddGame(new GameDefinition { Name = "", Process = "x.exe", Cpu = CpuPriority.High, Io = IoPriority.High });

        Assert.False(save.Succeeded);
        Assert.False(File.Exists(_filePath));
    }

    [Fact]
    public void UpdateGame_ExistingProcess_UpdatesFields()
    {
        _service.AddGame(new GameDefinition { Name = "旧名", Process = "game.exe", Cpu = CpuPriority.High, Io = IoPriority.High });

        var save = _service.UpdateGame("game.exe", new GameDefinition { Name = "新名", Process = "game.exe", Cpu = CpuPriority.Idle, Io = IoPriority.VeryLow });

        Assert.True(save.Succeeded, save.Error);
        var game = _service.Load().Settings.Games.Single(g => g.Process == "game.exe");
        Assert.Equal("新名", game.Name);
        Assert.Equal(CpuPriority.Idle, game.Cpu);
    }

    [Fact]
    public void UpdateGame_MissingProcess_Rejected()
    {
        var save = _service.UpdateGame("missing.exe", new GameDefinition { Name = "X", Process = "missing.exe", Cpu = CpuPriority.High, Io = IoPriority.High });

        Assert.False(save.Succeeded);
    }

    [Fact]
    public void RemoveGame_ExistingProcess_Removes()
    {
        _service.AddGame(new GameDefinition { Name = "目标", Process = "gone.exe", Cpu = CpuPriority.High, Io = IoPriority.High });

        var save = _service.RemoveGame("gone.exe");

        Assert.True(save.Succeeded, save.Error);
        Assert.DoesNotContain(_service.Load().Settings.Games, g => g.Process == "gone.exe");
    }

    [Fact]
    public void RemoveGame_MissingProcess_ReturnsError()
    {
        var save = _service.RemoveGame("never.exe");

        Assert.False(save.Succeeded);
        Assert.Contains("未找到", save.Error);
    }
}
