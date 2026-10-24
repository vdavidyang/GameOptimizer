using System.Text.RegularExpressions;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 电源计划检查器：调用 powercfg /list 与 /getactivescheme（需管理员权限的场景由调用方保证）。
/// 只读；方案识别与 <see cref="PowerPlanService"/> 同一口径 —— **按固定 GUID**（PWR-01），
/// 显示名称只用于说明"被改名 / 同名外部方案"，因此状态页与操作路径看到的是同一个对象。
/// powercfg 子进程与输出解码复用 <see cref="PowerCfgRunner"/>（OEM 代码页）。
/// </summary>
public sealed class PowerPlanInspector : IPowerPlanInspector
{
    public PowerPlanStatus GetStatus()
    {
        var listRun = PowerCfgRunner.Run("/list");
        if (listRun.Error is not null)
        {
            throw new InvalidOperationException($"powercfg /list 未能执行：{listRun.Error}");
        }

        if (listRun.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"powercfg /list 退出码 {listRun.ExitCode}{(PowerCfgRunner.StderrDetail(listRun) is { } d ? $"：{d}" : string.Empty)}");
        }

        var activeRun = PowerCfgRunner.Run("/getactivescheme");
        if (activeRun.Error is not null)
        {
            throw new InvalidOperationException($"powercfg /getactivescheme 未能执行：{activeRun.Error}");
        }

        if (activeRun.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"powercfg /getactivescheme 退出码 {activeRun.ExitCode}{(PowerCfgRunner.StderrDetail(activeRun) is { } d ? $"：{d}" : string.Empty)}");
        }

        var activeGuid = PowerPlanOutputParser.ExtractGuid(activeRun.Output);
        var schemes = new PowerPlanListResult(true, schemes: PowerPlanOutputParser.ParseSchemes(listRun.Output));

        var plan = schemes.FindByGuid(KnownIdentifiers.GamePowerPlanGuid);
        if (plan is null)
        {
            // 本工具方案不存在：把同名但不同 GUID 的外部方案如实标注（不接管、不删除）。
            return new PowerPlanStatus
            {
                Exists = false,
                ForeignSameNameGuid = schemes.FindByName(KnownIdentifiers.PowerPlanName)?.Guid,
            };
        }

        return new PowerPlanStatus
        {
            Exists = true,
            Guid = plan.Guid,
            Name = plan.Name,
            IsActive = activeGuid is not null && string.Equals(activeGuid, plan.Guid, StringComparison.OrdinalIgnoreCase),
        };
    }
}

/// <summary>powercfg 文本输出的纯解析逻辑（可单测，不依赖系统）。</summary>
public static class PowerPlanOutputParser
{
    private static readonly Regex GuidRegex = new(
        @"([a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12})",
        RegexOptions.Compiled);

    /// <summary>从任意 powercfg 输出中提取首个 GUID（无则 null）。</summary>
    public static string? ExtractGuid(string output)
    {
        var match = GuidRegex.Match(output);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>
    /// 解析 /list 输出中的全部方案（GUID + 名称 + 是否活动）。名称取 GUID 之后的行尾文本。
    /// 实测 Windows 输出有两种形态，名称一律被 ASCII 括号包裹：
    ///   Win10（zh-CN / en-US）：电源方案 GUID: xxx  (名称) [*]   —— 活动方案在名称括号后带尾部星号；
    ///   Win11（zh-CN）：        电源方案 GUID: xxx  ( * 名称 * )  —— 星号在括号内。
    /// 必须剥掉括号与星号只留纯名称，否则按名称提示同名冲突会永远失配。
    /// 方案识别不依赖本方法返回的名称（PWR-01：按 GUID 识别）。
    /// </summary>
    public static IReadOnlyList<PowerPlanScheme> ParseSchemes(string listOutput)
    {
        var schemes = new List<PowerPlanScheme>();
        foreach (var line in listOutput.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');
            var match = GuidRegex.Match(trimmed);
            if (!match.Success)
            {
                continue;
            }

            var remainder = trimmed[(match.Index + match.Length)..].Trim();
            // 去除 (活动) / (* 活动 *) / (Active) 标记后即为名称。
            var isActive = false;
            foreach (var marker in new[] { "(* 活动 *)", "(活动)", "(Active)" })
            {
                var comparison = marker == "(Active)" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                var index = remainder.IndexOf(marker, comparison);
                if (index >= 0)
                {
                    isActive = true;
                    remainder = remainder.Remove(index, marker.Length).Trim();
                    break;
                }
            }

            // 星号活动标记（Win10 尾部 / Win11 括号内前后），随后剥掉包裹名称的括号。
            if (remainder.EndsWith('*'))
            {
                isActive = true;
                remainder = remainder.TrimEnd('*').Trim();
            }

            if (remainder.StartsWith('(') && remainder.EndsWith(')'))
            {
                remainder = remainder[1..^1].Trim();
            }

            if (remainder.StartsWith('*'))
            {
                isActive = true;
                remainder = remainder.TrimStart('*').Trim();
            }

            if (remainder.EndsWith('*'))
            {
                isActive = true;
                remainder = remainder.TrimEnd('*').Trim();
            }

            schemes.Add(new PowerPlanScheme(match.Groups[1].Value, remainder, isActive));
        }

        return schemes;
    }
}
