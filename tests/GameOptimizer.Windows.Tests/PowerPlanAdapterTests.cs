using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Windows.SystemInterop;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// PowerPlanAdapter 的 Power API 写入矩阵回归（PWR-02）：12 项设置 × AC / DC 共 24 次进程内写入
/// （替代旧实现的 24 个 powercfg 子进程）、逐项错误如实收集且不中断其余项（best-effort 语义的适配器半边）、
/// 激活经 PowerSetActiveScheme 且错误码透传。Power API 以记录替身注入，不触真实电源计划。
/// </summary>
public sealed class PowerPlanAdapterTests
{
    private const string SchemeGuidString = "af527407-532b-4391-90c8-5e943dd66c90";
    private static readonly Guid SchemeGuid = new(SchemeGuidString);
    private static readonly Guid UsbSubGroup = new("2a737441-1930-4402-8d77-b2bebba308a3");
    private static readonly Guid ProcessorSubGroup = new("54533251-82be-4824-96c1-47b60b740d00");

    [Fact]
    public void ApplyOptimizationSettings_WritesEverySettingForAcAndDc_InProcess()
    {
        var api = new RecordingPowerApi();
        var adapter = new PowerPlanAdapter(api);

        var result = adapter.ApplyOptimizationSettings(SchemeGuidString);

        Assert.True(result.Succeeded);
        Assert.Empty(result.Errors);
        // 12 项设置 × (AC + DC) = 24 次进程内写入，全部面向同一方案。
        Assert.Equal(24, api.Calls.Count);
        Assert.Equal(12, api.Calls.Count(c => c.Mode == "AC"));
        Assert.Equal(12, api.Calls.Count(c => c.Mode == "DC"));
        Assert.All(api.Calls, c => Assert.Equal(SchemeGuid, c.Scheme));
        // PWR-04 AC / DC 分离抽查（漂移即失败）：AC 保持性能优先，DC 降级为 Balanced 默认值。
        var minProcessor = new Guid("893dee8e-2bef-41e0-89c6-b55d0929964c");
        Assert.Contains(api.Calls, c => c.SubGroup == ProcessorSubGroup
            && c.Setting == minProcessor && c.Mode == "AC" && c.Value == 100);
        Assert.Contains(api.Calls, c => c.SubGroup == ProcessorSubGroup
            && c.Setting == minProcessor && c.Mode == "DC" && c.Value == 5);

        var usbSuspend = new Guid("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");
        Assert.Contains(api.Calls, c => c.SubGroup == UsbSubGroup
            && c.Setting == usbSuspend && c.Mode == "AC" && c.Value == 0);
        Assert.Contains(api.Calls, c => c.SubGroup == UsbSubGroup
            && c.Setting == usbSuspend && c.Mode == "DC" && c.Value == 1);

        var interval = new Guid("4d2b0152-7d5c-498b-88e2-34345392a2c5");
        Assert.Contains(api.Calls, c => c.SubGroup == ProcessorSubGroup
            && c.Setting == interval && c.Mode == "AC" && c.Value == 5000);
        Assert.Contains(api.Calls, c => c.SubGroup == ProcessorSubGroup
            && c.Setting == interval && c.Mode == "DC" && c.Value == 30);

        var maxProcessor = new Guid("bc5038f7-23e0-4960-96da-33abaf5935ec");
        Assert.Contains(api.Calls, c => c.SubGroup == ProcessorSubGroup
            && c.Setting == maxProcessor && c.Mode == "AC" && c.Value == 100);
        Assert.Contains(api.Calls, c => c.SubGroup == ProcessorSubGroup
            && c.Setting == maxProcessor && c.Mode == "DC" && c.Value == 100);

        // 最大处理器状态与异类线程调度策略是 AC / DC 相同的两项。
        var heterogeneous = new Guid("93b8b6dc-0698-4d1c-9ee4-0644e900c85d");
        Assert.Contains(api.Calls, c => c.SubGroup == ProcessorSubGroup
            && c.Setting == heterogeneous && c.Mode == "AC" && c.Value == 0);
        Assert.Contains(api.Calls, c => c.SubGroup == ProcessorSubGroup
            && c.Setting == heterogeneous && c.Mode == "DC" && c.Value == 0);
    }

    [Fact]
    public void ApplyOptimizationSettings_BatteryReducedSettings_WriteBalancedDcDefaults()
    {
        var api = new RecordingPowerApi();
        var adapter = new PowerPlanAdapter(api);

        adapter.ApplyOptimizationSettings(SchemeGuidString);

        // 电池降级的 10 项（PWR-04）：逐项断言 DC 值来自 Core 矩阵的降级列。
        Assert.All(
            GamePowerPlanSettings.ReducedOnBattery,
            setting => Assert.Contains(api.Calls, c => c.SubGroup == setting.SubGroup
                && c.Setting == setting.Setting && c.Mode == "DC" && c.Value == (uint)setting.DcValue));
        Assert.Equal(10, GamePowerPlanSettings.ReducedOnBattery.Count);
    }

    [Fact]
    public void ApplyOptimizationSettings_SettingFailure_ReportsNamedItemAndContinuesOthers()
    {
        var throttleSetting = new Guid("3b04d4fd-1cc7-4f23-ab1c-d1337819c4bb"); // 允许节流状态
        var api = new RecordingPowerApi
        {
            ErrorInjector = (_, setting, mode) => setting == throttleSetting && mode == "DC" ? 259 : 0,
        };
        var adapter = new PowerPlanAdapter(api);

        var result = adapter.ApplyOptimizationSettings(SchemeGuidString);

        Assert.False(result.Succeeded);
        Assert.Single(result.Errors);
        Assert.Contains("允许节流状态", result.Errors[0]);
        Assert.Contains("DC", result.Errors[0]);
        Assert.Contains("259", result.Errors[0]);
        // 单项失败不中断其余设置（best-effort）：写入次数仍是完整的 24 次。
        Assert.Equal(24, api.Calls.Count);
    }

    [Fact]
    public void ApplyOptimizationSettings_AllCallsFail_EveryItemReported()
    {
        var api = new RecordingPowerApi { ErrorInjector = (_, _, _) => 5 };
        var adapter = new PowerPlanAdapter(api);

        var result = adapter.ApplyOptimizationSettings(SchemeGuidString);

        Assert.False(result.Succeeded);
        Assert.Equal(24, result.Errors.Count); // AC 与 DC 各自逐条报告
        Assert.All(result.Errors, e => Assert.Contains("Power API 错误码 5", e));
    }

    [Fact]
    public void SetActiveScheme_Success_ReturnsOk()
    {
        var api = new RecordingPowerApi();
        var adapter = new PowerPlanAdapter(api);

        var result = adapter.SetActiveScheme(SchemeGuidString);

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.ExitCode);
        Assert.Null(result.Error);
        Assert.Equal([SchemeGuid], api.SetActiveCalls);
    }

    [Fact]
    public void SetActiveScheme_Failure_CarriesWin32ErrorCode()
    {
        var api = new RecordingPowerApi { SetActiveError = 2 };
        var adapter = new PowerPlanAdapter(api);

        var result = adapter.SetActiveScheme(SchemeGuidString);

        Assert.False(result.Succeeded);
        Assert.Equal(2, result.ExitCode);
        Assert.NotNull(result.Error);
        Assert.Contains("PowerSetActiveScheme", result.Error);
        Assert.Contains("（错误码 2）", result.Error);
    }

    [Fact]
    public void RenameScheme_NameWithQuote_PassesExactNameAsSingleArgument()
    {
        var runner = new RecordingPowerCfgRunner();
        var adapter = new PowerPlanAdapter(new RecordingPowerApi(), runner.Run);

        var result = adapter.RenameScheme(SchemeGuidString, "游戏\"专用\"高性能");

        Assert.True(result.Succeeded, result.Error);
        var command = Assert.Single(runner.Commands);
        Assert.Equal(3, command.Count);
        Assert.Equal("/changename", command[0]);
        Assert.Equal(SchemeGuidString, command[1]);
        // PWR-03：名称整体作为单个参数传给 ArgumentList，内嵌引号不被拼接破坏。
        Assert.Equal("游戏\"专用\"高性能", command[2]);
    }

    [Fact]
    public void RenameScheme_NonZeroExit_ReportsExitCodeAndStderr()
    {
        var runner = new RecordingPowerCfgRunner
        {
            Result = new PowerCfgRunResult(1, string.Empty, "拒绝访问。"),
        };
        var adapter = new PowerPlanAdapter(new RecordingPowerApi(), runner.Run);

        var result = adapter.RenameScheme(SchemeGuidString, "游戏专用高性能");

        Assert.False(result.Succeeded);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains($"powercfg /changename {SchemeGuidString} 退出码 1", result.Error);
        Assert.Contains("拒绝访问", result.Error);
    }

    [Fact]
    public void RenameScheme_RunnerTimeout_ReportsRunLayerFailure()
    {
        var runner = new RecordingPowerCfgRunner
        {
            Result = new PowerCfgRunResult(-1, string.Empty, string.Empty, "powercfg.exe 在 30 秒内未退出，已终止进程树"),
        };
        var adapter = new PowerPlanAdapter(new RecordingPowerApi(), runner.Run);

        var result = adapter.RenameScheme(SchemeGuidString, "游戏专用高性能");

        Assert.False(result.Succeeded);
        Assert.Contains("未能执行", result.Error);
        Assert.Contains("已终止进程树", result.Error);
    }

    /// <summary>PWR-05：运行器在启动进程时抛出 → 结构化失败，与退出码 / 超时失败同一契约。</summary>
    [Fact]
    public void RenameScheme_RunnerThrows_ReturnsStructuredFailure()
    {
        var adapter = new PowerPlanAdapter(
            new RecordingPowerApi(),
            _ => throw new InvalidOperationException("进程无法启动"));

        var result = adapter.RenameScheme(SchemeGuidString, "游戏专用高性能");

        Assert.False(result.Succeeded);
        Assert.Contains("powercfg /changename", result.Error);
        Assert.Contains("未能执行", result.Error);
        Assert.Contains("进程无法启动", result.Error);
    }

    [Fact]
    public void DeleteScheme_PassesGuidAsSeparateArgument()
    {
        var runner = new RecordingPowerCfgRunner();
        var adapter = new PowerPlanAdapter(new RecordingPowerApi(), runner.Run);

        var result = adapter.DeleteScheme(SchemeGuidString);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["/delete", SchemeGuidString], Assert.Single(runner.Commands));
    }

    /// <summary>PWR-05：删除命令与改名同一失败契约 —— 运行器异常折算为结构化失败。</summary>
    [Fact]
    public void DeleteScheme_RunnerThrows_ReturnsStructuredFailure()
    {
        var adapter = new PowerPlanAdapter(
            new RecordingPowerApi(),
            _ => throw new InvalidOperationException("进程无法启动"));

        var result = adapter.DeleteScheme(SchemeGuidString);

        Assert.False(result.Succeeded);
        Assert.Contains("powercfg /delete", result.Error);
        Assert.Contains("未能执行", result.Error);
        Assert.Contains("进程无法启动", result.Error);
    }

    [Fact]
    public void DuplicateScheme_TargetGuid_PassedAsSeparateArgument()
    {
        const string TemplateGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";
        var runner = new RecordingPowerCfgRunner
        {
            Result = new PowerCfgRunResult(0, $"电源方案 GUID: {SchemeGuidString}  (游戏专用高性能)\r\n", string.Empty),
        };
        var adapter = new PowerPlanAdapter(new RecordingPowerApi(), runner.Run);

        var result = adapter.DuplicateScheme(TemplateGuid, SchemeGuidString);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(SchemeGuidString, result.Guid);
        var command = Assert.Single(runner.Commands);
        Assert.Equal(["/duplicatescheme", TemplateGuid, SchemeGuidString], command);
    }

    [Fact]
    public void SetActiveScheme_InvalidGuid_ReturnsStructuredFailureWithoutCallingApi()
    {
        var api = new RecordingPowerApi();
        var adapter = new PowerPlanAdapter(api, _ => throw new InvalidOperationException("非法 GUID 不应启动 powercfg"));

        var result = adapter.SetActiveScheme("not-a-guid");

        Assert.False(result.Succeeded);
        Assert.Contains("无效的电源方案 GUID", result.Error);
        Assert.Contains("not-a-guid", result.Error);
        Assert.Empty(api.SetActiveCalls);
    }

    [Fact]
    public void ApplyOptimizationSettings_InvalidGuid_ReturnsStructuredFailureWithoutWrites()
    {
        var api = new RecordingPowerApi();
        var adapter = new PowerPlanAdapter(api, _ => throw new InvalidOperationException("非法 GUID 不应启动 powercfg"));

        var result = adapter.ApplyOptimizationSettings("not-a-guid");

        Assert.False(result.Succeeded);
        Assert.Single(result.Errors);
        Assert.Contains("无效的电源方案 GUID", result.Errors[0]);
        Assert.Contains("not-a-guid", result.Errors[0]);
        Assert.Empty(api.Calls);
    }

    /// <summary>powercfg 运行器的记录替身：记录每次参数列表并返回预设结果（不启动子进程）。</summary>
    internal sealed class RecordingPowerCfgRunner
    {
        public List<IReadOnlyList<string>> Commands { get; } = [];

        public PowerCfgRunResult Result { get; init; } = new(0, string.Empty, string.Empty);

        public PowerCfgRunResult Run(IReadOnlyList<string> arguments)
        {
            Commands.Add(arguments);
            return Result;
        }
    }

    /// <summary>IPowerApi 的记录替身：记录每次写入（模式 / 方案 / 子组 / 设置 / 值），可注入逐项错误。</summary>
    internal sealed class RecordingPowerApi : IPowerApi
    {
        public sealed record WriteCall(string Mode, Guid Scheme, Guid SubGroup, Guid Setting, uint Value);

        public List<WriteCall> Calls { get; } = [];

        /// <summary>(scheme, setting, mode) → 错误码；null 表示全部成功。</summary>
        public Func<Guid, Guid, string, int>? ErrorInjector { get; init; }

        public List<Guid> SetActiveCalls { get; } = [];

        public int SetActiveError { get; init; }

        public int WriteAcValueIndex(Guid schemeGuid, Guid subGroupGuid, Guid settingGuid, uint value) =>
            Write("AC", schemeGuid, subGroupGuid, settingGuid, value);

        public int WriteDcValueIndex(Guid schemeGuid, Guid subGroupGuid, Guid settingGuid, uint value) =>
            Write("DC", schemeGuid, subGroupGuid, settingGuid, value);

        public int SetActiveScheme(Guid schemeGuid)
        {
            SetActiveCalls.Add(schemeGuid);
            return SetActiveError;
        }

        private int Write(string mode, Guid schemeGuid, Guid subGroupGuid, Guid settingGuid, uint value)
        {
            Calls.Add(new WriteCall(mode, schemeGuid, subGroupGuid, settingGuid, value));
            return ErrorInjector?.Invoke(schemeGuid, settingGuid, mode) ?? 0;
        }
    }
}
