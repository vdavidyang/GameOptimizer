using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 电源计划适配器（P3-4 / PWR-01 / PWR-02 / PWR-03）：**设置写入与激活走 Power API（进程内 P/Invoke）**，
/// 不再为 11 项设置 × AC / DC 启动 22 个 powercfg 进程；枚举 / 复制 / 改名 / 删除仍用 powercfg 子进程。
/// 每条命令的成功 / 失败判定统一经 <see cref="PowerCfgRunner.DescribeFailure"/>（运行层失败与退出码非 0 同一形态，
/// stderr 并入详情）；powercfg 参数逐项经 ArgumentList 传递（方案名含引号不被破坏）；
/// 进入 Power API 前先校验 GUID（非法值返回结构化失败而不是抛异常）；超时由 <see cref="PowerCfgRunner"/> 终止进程树。
/// 输出解析复用 <see cref="PowerPlanOutputParser"/>（纯逻辑，可单测）。
/// </summary>
public sealed class PowerPlanAdapter : IPowerPlanAdapter
{
    private static readonly Guid UsbSubGroupGuid = new("2a737441-1930-4402-8d77-b2bebba308a3");
    private static readonly Guid ProcessorSubGroupGuid = new("54533251-82be-4824-96c1-47b60b740d00");

    /// <summary>游戏专用高性能的设置矩阵（名称只用于失败文案；沿用旧版实现的逐值设置）。</summary>
    private static readonly (string Name, Guid SubGroup, Guid Setting, int Ac, int Dc)[] OptimizationSettings =
    [
        ("USB 选择性暂停", UsbSubGroupGuid, new Guid("48e6b7a6-50f5-4782-a5d4-53bb8f07e226"), 0, 0),
        ("USB 3 链接电源管理", UsbSubGroupGuid, new Guid("d4e98f31-5ffe-4ce1-be31-1b38b384c009"), 0, 0),
        ("性能提高阈值", ProcessorSubGroupGuid, new Guid("06cadf0e-64ed-448a-8927-ce7bf90eb35d"), 1, 1),
        ("第1类性能提升阈值", ProcessorSubGroupGuid, new Guid("06cadf0e-64ed-448a-8927-ce7bf90eb35e"), 1, 1),
        ("最小核心处理器状态（核心放置）", ProcessorSubGroupGuid, new Guid("0cc5b647-c1df-4637-891a-dec35c318583"), 100, 100),
        ("第1类最小核心处理器状态", ProcessorSubGroupGuid, new Guid("0cc5b647-c1df-4637-891a-dec35c318584"), 100, 100),
        ("允许节流状态", ProcessorSubGroupGuid, new Guid("3b04d4fd-1cc7-4f23-ab1c-d1337819c4bb"), 0, 0),
        ("闲置降级阈值", ProcessorSubGroupGuid, new Guid("4b92d758-5a24-4851-a470-815d78aee119"), 100, 100),
        ("性能时间检查间隔", ProcessorSubGroupGuid, new Guid("4d2b0152-7d5c-498b-88e2-34345392a2c5"), 5000, 5000),
        ("最小处理器状态", ProcessorSubGroupGuid, new Guid("893dee8e-2bef-41e0-89c6-b55d0929964c"), 100, 100),
        ("异类线程调度策略", ProcessorSubGroupGuid, new Guid("93b8b6dc-0698-4d1c-9ee4-0644e900c85d"), 0, 0),
    ];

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
        var run = _runPowerCfg(["/changename", schemeGuid, name]);
        return ToStepResult(run, $"/changename {schemeGuid}");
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
        var run = _runPowerCfg(["/delete", schemeGuid]);
        return ToStepResult(run, $"/delete {schemeGuid}");
    }

    /// <summary>
    /// 应用"游戏专用高性能"的 USB / 处理器电源管理设置（PWR-02：经 <see cref="IPowerApi"/> 进程内写入，
    /// 每项检查错误码；个别项失败逐条收集、不中断其余项 —— best-effort 语义由用例折算为警告）。
    /// 非法 GUID 在进入 Power API 前即返回结构化失败（PWR-03：不再抛 <see cref="FormatException"/>）。
    /// </summary>
    public PowerPlanSettingsApplyResult ApplyOptimizationSettings(string schemeGuid)
    {
        if (!Guid.TryParse(schemeGuid, out var scheme))
        {
            return new PowerPlanSettingsApplyResult(false, [$"无效的电源方案 GUID：{schemeGuid}"]);
        }

        var errors = new List<string>();
        foreach (var (name, subGroup, setting, ac, dc) in OptimizationSettings)
        {
            var acError = _powerApi.WriteAcValueIndex(scheme, subGroup, setting, (uint)ac);
            if (acError != 0)
            {
                errors.Add($"{name}（AC，Power API 错误码 {acError}）");
            }

            var dcError = _powerApi.WriteDcValueIndex(scheme, subGroup, setting, (uint)dc);
            if (dcError != 0)
            {
                errors.Add($"{name}（DC，Power API 错误码 {dcError}）");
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
