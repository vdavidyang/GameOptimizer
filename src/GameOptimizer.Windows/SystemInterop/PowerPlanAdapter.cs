using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// powercfg 命令适配器（P3-4）：每条命令均检查退出码，失败如实返回错误与退出码。
/// 输出解析复用 <see cref="PowerPlanOutputParser"/>（纯逻辑，可单测）。
/// </summary>
public sealed class PowerPlanAdapter : IPowerPlanAdapter
{
    public PowerPlanListResult ListSchemes()
    {
        try
        {
            var (exitCode, output) = PowerCfgRunner.Run("/list");
            if (exitCode != 0)
            {
                return PowerPlanListResult.Fail($"powercfg /list 退出码 {exitCode}");
            }

            return new PowerPlanListResult(succeeded: true, schemes: PowerPlanOutputParser.ParseSchemes(output));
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
            var (exitCode, output) = PowerCfgRunner.Run("/getactivescheme");
            if (exitCode != 0)
            {
                return new PowerPlanGuidResult(false, exitCode, Error: $"powercfg /getactivescheme 退出码 {exitCode}");
            }

            var guid = PowerPlanOutputParser.ExtractGuid(output);
            return guid is null
                ? new PowerPlanGuidResult(false, exitCode, Error: "无法从 /getactivescheme 输出解析方案 GUID")
                : new PowerPlanGuidResult(true, exitCode, guid);
        }
        catch (Exception ex)
        {
            return new PowerPlanGuidResult(false, Error: ex.Message);
        }
    }

    public PowerPlanGuidResult DuplicateScheme(string templateGuid, string? newSchemeGuid = null)
    {
        var arguments = newSchemeGuid is null
            ? $"/duplicatescheme {templateGuid}"
            : $"/duplicatescheme {templateGuid} {newSchemeGuid}";
        return RunGuidCommand(arguments, "duplicatescheme");
    }

    public PowerPlanStepResult RenameScheme(string schemeGuid, string name)
    {
        var (exitCode, _) = PowerCfgRunner.Run($"/changename {schemeGuid} \"{name}\"");
        return exitCode == 0
            ? PowerPlanStepResult.Ok
            : PowerPlanStepResult.Fail($"powercfg /changename {schemeGuid}", exitCode);
    }

    public PowerPlanStepResult SetActiveScheme(string schemeGuid)
    {
        var (exitCode, _) = PowerCfgRunner.Run($"/setactive {schemeGuid}");
        return exitCode == 0
            ? PowerPlanStepResult.Ok
            : PowerPlanStepResult.Fail($"powercfg /setactive {schemeGuid}", exitCode);
    }

    public PowerPlanStepResult DeleteScheme(string schemeGuid)
    {
        var (exitCode, _) = PowerCfgRunner.Run($"/delete {schemeGuid}");
        return exitCode == 0
            ? PowerPlanStepResult.Ok
            : PowerPlanStepResult.Fail($"powercfg /delete {schemeGuid}", exitCode);
    }

    public PowerPlanSettingsApplyResult ApplyOptimizationSettings(string schemeGuid)
    {
        var errors = new List<string>();
        var usbSubGroup = "2a737441-1930-4402-8d77-b2bebba308a3";
        var usbSettings = new[]
        {
            ("USB 选择性暂停", "48e6b7a6-50f5-4782-a5d4-53bb8f07e226", 0),
            ("USB 3 链接电源管理", "d4e98f31-5ffe-4ce1-be31-1b38b384c009", 0),
        };
        foreach (var (name, settingGuid, value) in usbSettings)
        {
            ApplySetting(errors, schemeGuid, usbSubGroup, settingGuid, name, value, value);
        }

        var processorSubGroup = "54533251-82be-4824-96c1-47b60b740d00";
        // [设置GUID, AC值, DC值]（与 PS 版 Set-GamePowerPlanSettings 逐值一致）
        var processorSettings = new[]
        {
            ("性能提高阈值", "06cadf0e-64ed-448a-8927-ce7bf90eb35d", 1, 1),
            ("第1类性能提升阈值", "06cadf0e-64ed-448a-8927-ce7bf90eb35e", 1, 1),
            ("最小核心处理器状态（核心放置）", "0cc5b647-c1df-4637-891a-dec35c318583", 100, 100),
            ("第1类最小核心处理器状态", "0cc5b647-c1df-4637-891a-dec35c318584", 100, 100),
            ("允许节流状态", "3b04d4fd-1cc7-4f23-ab1c-d1337819c4bb", 0, 0),
            ("闲置降级阈值", "4b92d758-5a24-4851-a470-815d78aee119", 100, 100),
            ("性能时间检查间隔", "4d2b0152-7d5c-498b-88e2-34345392a2c5", 5000, 5000),
            ("最小处理器状态", "893dee8e-2bef-41e0-89c6-b55d0929964c", 100, 100),
            ("异类线程调度策略", "93b8b6dc-0698-4d1c-9ee4-0644e900c85d", 0, 0),
        };
        foreach (var (name, settingGuid, ac, dc) in processorSettings)
        {
            ApplySetting(errors, schemeGuid, processorSubGroup, settingGuid, name, ac, dc);
        }

        return new PowerPlanSettingsApplyResult(errors.Count == 0, errors);
    }

    private static void ApplySetting(
        List<string> errors,
        string schemeGuid,
        string subGroup,
        string settingGuid,
        string name,
        int acValue,
        int dcValue)
    {
        var (acExit, _) = PowerCfgRunner.Run($"/setacvalueindex {schemeGuid} {subGroup} {settingGuid} {acValue}");
        if (acExit != 0)
        {
            errors.Add($"{name}（AC，退出码 {acExit}）");
        }

        var (dcExit, _) = PowerCfgRunner.Run($"/setdcvalueindex {schemeGuid} {subGroup} {settingGuid} {dcValue}");
        if (dcExit != 0)
        {
            errors.Add($"{name}（DC，退出码 {dcExit}）");
        }
    }

    private static PowerPlanGuidResult RunGuidCommand(string arguments, string commandName)
    {
        try
        {
            var (exitCode, output) = PowerCfgRunner.Run(arguments);
            if (exitCode != 0)
            {
                return new PowerPlanGuidResult(false, exitCode, Error: $"powercfg /{commandName} 退出码 {exitCode}");
            }

            var guid = PowerPlanOutputParser.ExtractGuid(output);
            return guid is null
                ? new PowerPlanGuidResult(false, exitCode, Error: $"无法从 /{commandName} 输出解析方案 GUID")
                : new PowerPlanGuidResult(true, exitCode, guid);
        }
        catch (Exception ex)
        {
            return new PowerPlanGuidResult(false, Error: ex.Message);
        }
    }
}
