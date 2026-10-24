using GameOptimizer.Windows.SystemInterop;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// PowerPlanAdapter 的 Power API 写入矩阵回归（PWR-02）：11 项设置 × AC / DC 共 22 次进程内写入
/// （替代旧实现的 22 个 powercfg 子进程）、逐项错误如实收集且不中断其余项（best-effort 语义的适配器半边）、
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
        // 11 项设置 × (AC + DC) = 22 次进程内写入，全部面向同一方案。
        Assert.Equal(22, api.Calls.Count);
        Assert.Equal(11, api.Calls.Count(c => c.Mode == "AC"));
        Assert.Equal(11, api.Calls.Count(c => c.Mode == "DC"));
        Assert.All(api.Calls, c => Assert.Equal(SchemeGuid, c.Scheme));
        // 冻结矩阵抽查（漂移即失败）：最小处理器状态 100、USB 选择性暂停 0、性能时间检查间隔 5000、性能提高阈值 1。
        Assert.Contains(api.Calls, c => c.SubGroup == ProcessorSubGroup
            && c.Setting == new Guid("893dee8e-2bef-41e0-89c6-b55d0929964c") && c.Mode == "AC" && c.Value == 100);
        Assert.Contains(api.Calls, c => c.SubGroup == ProcessorSubGroup
            && c.Setting == new Guid("893dee8e-2bef-41e0-89c6-b55d0929964c") && c.Mode == "DC" && c.Value == 100);
        Assert.Contains(api.Calls, c => c.SubGroup == UsbSubGroup
            && c.Setting == new Guid("48e6b7a6-50f5-4782-a5d4-53bb8f07e226") && c.Mode == "AC" && c.Value == 0);
        Assert.Contains(api.Calls, c => c.SubGroup == ProcessorSubGroup
            && c.Setting == new Guid("4d2b0152-7d5c-498b-88e2-34345392a2c5") && c.Mode == "DC" && c.Value == 5000);
        Assert.Contains(api.Calls, c => c.SubGroup == ProcessorSubGroup
            && c.Setting == new Guid("06cadf0e-64ed-448a-8927-ce7bf90eb35d") && c.Mode == "AC" && c.Value == 1);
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
        // 单项失败不中断其余设置（best-effort）：写入次数仍是完整的 22 次。
        Assert.Equal(22, api.Calls.Count);
    }

    [Fact]
    public void ApplyOptimizationSettings_AllCallsFail_EveryItemReported()
    {
        var api = new RecordingPowerApi { ErrorInjector = (_, _, _) => 5 };
        var adapter = new PowerPlanAdapter(api);

        var result = adapter.ApplyOptimizationSettings(SchemeGuidString);

        Assert.False(result.Succeeded);
        Assert.Equal(22, result.Errors.Count); // AC 与 DC 各自逐条报告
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
