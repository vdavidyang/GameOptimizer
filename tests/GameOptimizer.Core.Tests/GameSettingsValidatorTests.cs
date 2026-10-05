using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.Core.Tests;

public class GameSettingsValidatorTests
{
    [Theory]
    [InlineData(CpuPriority.Idle, IoPriority.VeryLow, true)]
    [InlineData(CpuPriority.Idle, IoPriority.High, true)]
    [InlineData(CpuPriority.AboveNormal, IoPriority.High, true)]
    [InlineData((CpuPriority)0, IoPriority.Normal, false)] // 0 超出 IFEO Cpu 语义（1..6）
    [InlineData((CpuPriority)7, IoPriority.Normal, false)]
    [InlineData(CpuPriority.Normal, (IoPriority)4, false)]
    [InlineData(CpuPriority.Normal, (IoPriority)(-1), false)]
    public void GameValidity_FollowsIfeoSemantics(CpuPriority cpu, IoPriority io, bool expected)
    {
        var game = new GameDefinition { Name = "测试", Process = "test.exe", Cpu = cpu, Io = io };
        Assert.Equal(expected, GameSettingsValidator.IsValid(game));
    }

    [Theory]
    [InlineData("", "test.exe", false)]
    [InlineData("  ", "test.exe", false)]
    [InlineData("测试", "", false)]
    [InlineData(null, "test.exe", false)]
    [InlineData("测试", null, false)]
    [InlineData("测试", "test.exe", true)]
    public void EmptyNameOrProcess_AffectsValidity(string? name, string? process, bool expectedValid)
    {
        var game = new GameDefinition { Name = name!, Process = process!, Cpu = CpuPriority.High, Io = IoPriority.High };
        Assert.Equal(expectedValid, GameSettingsValidator.IsValid(game));
    }

    [Fact]
    public void AntiCheatValidity_RequiresNonEmptyFieldsAndValidPriority()
    {
        Assert.True(GameSettingsValidator.IsValid(new AntiCheatDefinition { Name = "反作弊", Process = "SGuard", Priority = AntiCheatPriority.Idle }));
        Assert.True(GameSettingsValidator.IsValid(new AntiCheatDefinition { Name = "反作弊", Process = "SGuard", Priority = AntiCheatPriority.High }));
        Assert.False(GameSettingsValidator.IsValid(new AntiCheatDefinition { Name = "", Process = "SGuard", Priority = AntiCheatPriority.Idle }));
        Assert.False(GameSettingsValidator.IsValid(new AntiCheatDefinition { Name = "反作弊", Process = " ", Priority = AntiCheatPriority.Idle }));
    }
}

public class PriorityNamesTests
{
    /// <summary>IFEO 数值 → 展示文本的逐值对照（P1 报告 §4 的唯一权威表迁移到 Core 枚举后仍需逐值锁定）。</summary>
    [Fact]
    public void CpuPriority_ValuesMatchIfeoSemantics()
    {
        Assert.Equal(1, (int)CpuPriority.Idle);
        Assert.Equal(2, (int)CpuPriority.Normal);
        Assert.Equal(3, (int)CpuPriority.High);
        Assert.Equal(4, (int)CpuPriority.Realtime);
        Assert.Equal(5, (int)CpuPriority.BelowNormal);
        Assert.Equal(6, (int)CpuPriority.AboveNormal);
    }

    [Fact]
    public void IoPriority_ValuesMatchWindowsSemantics()
    {
        Assert.Equal(0, (int)IoPriority.VeryLow);
        Assert.Equal(1, (int)IoPriority.Low);
        Assert.Equal(2, (int)IoPriority.Normal);
        Assert.Equal(3, (int)IoPriority.High);
    }

    [Fact]
    public void DisplayNames_ContainEnglishIdentifier()
    {
        Assert.Contains("Idle", PriorityNames.Cpu(CpuPriority.Idle));
        Assert.Contains("Realtime", PriorityNames.Cpu(CpuPriority.Realtime));
        Assert.Contains("VeryLow", PriorityNames.Io(IoPriority.VeryLow));
        Assert.Contains("High", PriorityNames.Io(IoPriority.High));
    }
}
