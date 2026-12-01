using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 电源计划适配器（P3-4 / PWR-01 / PWR-02 / PWR-03）：**设置写入与激活走 Power API（进程内 P/Invoke）**，
/// 不再为 12 项设置 × AC / DC 启动 24 个 powercfg 进程；枚举 / 复制 / 改名 / 删除仍用 powercfg 子进程。
/// 每条命令的成功 / 失败判定统一经 <see cref="PowerCfgRunner.DescribeFailure"/>（运行层失败与退出码非 0 同一形态，
/// stderr 并入详情）；powercfg 参数逐项经 ArgumentList 传递（方案名含引号不被破坏）；
/// 进入 Power API 前先校验 GUID（非法值返回结构化失败而不是抛异常）；超时由 <see cref="PowerCfgRunner"/> 终止进程树。
/// 输出解析复用 <see cref="PowerPlanOutputParser"/>（纯逻辑，可单测）。
/// </summary>
public sealed class PowerPlanAdapter : IPowerPlanAdapter
{
    private readonly IPowerApi _powerApi;
    private readonly Func<IReadOnlyList<string>, PowerCfgRunResult> _runPowerCfg;

    public PowerPlanAdapter()
        : this(PowerApi.Default, PowerCfgRunner.Run)
    {
    }

    /// <summary>测试接缝：注入 Power API 替身，确定性验证写入矩阵（不触真实电源计划）。</summary>
    internal PowerPlanAdapter(IPowerApi powerApi)
        : this(powerApi, PowerCfgRunner.Run)
    {
    }

    /// <summary>测试接缝：同时注入 powercfg 运行器，确定性验证命令参数与失败通道（不触真实 powercfg）。</summary>
    internal PowerPlanAdapter(IPowerApi powerApi, Func<IReadOnlyList<string>, PowerCfgRunResult> runPowerCfg)
    {
        _powerApi = powerApi;
        _runPowerCfg = runPowerCfg;
    }

    public PowerPlanListResult ListSchemes()
    {
        try
        {
            var run = _runPowerCfg(["/list"]);
            return PowerCfgRunner.DescribeFailure(run, "/list") is { } failure
                ? PowerPlanListResult.Fail(failure)
                : new PowerPlanListResult(succeeded: true, schemes: PowerPlanOutputParser.ParseSchemes(run.Output));
        }
        catch (Exception ex)
        {
            return PowerPlanListResult.Fail(ex.Message);
        }
    }

    public PowerPlanGuidResult GetActiveScheme()
    {
        try
        {
            var run = _runPowerCfg(["/getactivescheme"]);
            if (PowerCfgRunner.DescribeFailure(run, "/getactivescheme") is { } failure)
            {
                return new PowerPlanGuidResult(false, run.ExitCode, Error: failure);
            }

            var guid = PowerPlanOutputParser.ExtractGuid(run.Output);
            return guid is null
                ? new PowerPlanGuidResult(false, run.ExitCode, Error: "无法从 /getactivescheme 输出解析方案 GUID")
                : new PowerPlanGuidResult(true, run.ExitCode, guid);
        }
        catch (Exception ex)
        {
            return new PowerPlanGuidResult(false, Error: ex.Message);
        }
    }

    public PowerPlanGuidResult DuplicateScheme(string templateGuid, string? newSchemeGuid = null)
    {
        IReadOnlyList<string> arguments = newSchemeGuid is null
            ? ["/duplicatescheme", templateGuid]
            : ["/duplicatescheme", templateGuid, newSchemeGuid];
        return RunGuidCommand(arguments, "duplicatescheme");
    }

    public PowerPlanStepResult RenameScheme(string schemeGuid, string name)
    {
        // ArgumentList 把名称作为单个参数原样传给 powercfg：含 " 的名称不再被手工拼接破坏（PWR-03）。
        // PWR-05：与其他命令同一失败契约 —— 运行器在进程无法启动时抛出，这里折算为结构化失败，不穿透用例层。
        try
        {
            var run = _runPowerCfg(["/changename", schemeGuid, name]);
            return ToStepResult(run, $"/changename {schemeGuid}");
        }
        catch (Exception ex)
        {
            return new PowerPlanStepResult(false, Error: $"powercfg /changename {schemeGuid} 未能执行：{ex.Message}");
        }
    }

    /// <summary>激活方案（Power API PowerSetActiveScheme：进程内调用，不再启动 powercfg 子进程）。</summary>
    public PowerPlanStepResult SetActiveScheme(string schemeGuid)
    {
        if (!Guid.TryParse(schemeGuid, out var scheme))
        {
            return new PowerPlanStepResult(false, Error: $"无效的电源方案 GUID：{schemeGuid}");
        }

        var error = _powerApi.SetActiveScheme(scheme);
        return error == 0
            ? PowerPlanStepResult.Ok
            : new PowerPlanStepResult(false, error, $"PowerSetActiveScheme 失败（错误码 {error}）");
    }

    public PowerPlanStepResult DeleteScheme(string schemeGuid)
    {
        // PWR-05：同 RenameScheme —— 运行层异常折算为结构化失败，不穿透用例层。
        try
        {
            var run = _runPowerCfg(["/delete", schemeGuid]);
            return ToStepResult(run, $"/delete {schemeGuid}");
        }
        catch (Exception ex)
        {
            return new PowerPlanStepResult(false, Error: $"powercfg /delete {schemeGuid} 未能执行：{ex.Message}");
        }
    }

    /// <summary>
    /// 应用游戏专用电源计划的 USB / 处理器电源管理设置（PWR-02：经 <see cref="IPowerApi"/> 进程内写入，
    /// 每项检查错误码；个别项失败逐条收集、不中断其余项 —— best-effort 语义由用例折算为警告）。
    /// 设置矩阵由 Core 的 <see cref="GamePowerPlanSettings"/> 持有（PWR-04）：AC / DC 两列都显式写入，
    /// 写入端不按当前供电状态分支，拔插电后由 Windows 使用对应列。
    /// 非法 GUID 在进入 Power API 前即返回结构化失败（PWR-03：不再抛 <see cref="FormatException"/>）。
    /// </summary>
    public PowerPlanSettingsApplyResult ApplyOptimizationSettings(string schemeGuid)
    {
        if (!Guid.TryParse(schemeGuid, out var scheme))
        {
            return new PowerPlanSettingsApplyResult(false, [$"无效的电源方案 GUID：{schemeGuid}"]);
        }

        var errors = new List<string>();
        foreach (var setting in GamePowerPlanSettings.All)
        {
            var acError = _powerApi.WriteAcValueIndex(scheme, setting.SubGroup, setting.Setting, (uint)setting.AcValue);
            if (acError != 0)
            {
                errors.Add($"{setting.Name}（AC，Power API 错误码 {acError}）");
            }

            var dcError = _powerApi.WriteDcValueIndex(scheme, setting.SubGroup, setting.Setting, (uint)setting.DcValue);
            if (dcError != 0)
            {
                errors.Add($"{setting.Name}（DC，Power API 错误码 {dcError}）");
            }
        }

        return new PowerPlanSettingsApplyResult(errors.Count == 0, errors);
    }

    private static PowerPlanStepResult ToStepResult(PowerCfgRunResult run, string command)
    {
        return PowerCfgRunner.DescribeFailure(run, command) is { } failure
            ? new PowerPlanStepResult(false, run.ExitCode, failure)
            : PowerPlanStepResult.Ok;
    }

    private PowerPlanGuidResult RunGuidCommand(IReadOnlyList<string> arguments, string commandName)
    {
        try
        {
            var run = _runPowerCfg(arguments);
            if (PowerCfgRunner.DescribeFailure(run, $"/{commandName}") is { } failure)
            {
                return new PowerPlanGuidResult(false, run.ExitCode, Error: failure);
            }

            var guid = PowerPlanOutputParser.ExtractGuid(run.Output);
            return guid is null
                ? new PowerPlanGuidResult(false, run.ExitCode, Error: $"无法从 /{commandName} 输出解析方案 GUID")
                : new PowerPlanGuidResult(true, run.ExitCode, guid);
        }
        catch (Exception ex)
        {
            return new PowerPlanGuidResult(false, Error: ex.Message);
        }
    }
}
