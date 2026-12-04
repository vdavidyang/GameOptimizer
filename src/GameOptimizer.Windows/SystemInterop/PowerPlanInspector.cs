using System.Text.RegularExpressions;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 电源计划检查器：调用 powercfg /list 与 /getactivescheme（需管理员权限的场景由调用方保证）。
/// 只读；方案识别与 <see cref="PowerPlanService"/> 同一口径 —— **按固定 GUID**（PWR-01），
/// 显示名称只用于说明"被改名 / 同名外部方案"，因此状态页与操作路径看到的是同一个对象。
/// PWR-03：查询失败返回 <see cref="PowerPlanStatus.Failed"/>（与适配器同一结构化口径），不再抛异常；
/// 调用方（状态聚合 / 诊断报告）因此无需为电源计划单列 try/catch。
/// powercfg 子进程参数、全路径启动与输出解码复用 <see cref="PowerCfgRunner"/>（OEM 代码页）。
/// </summary>
public sealed class PowerPlanInspector : IPowerPlanInspector
{
    private readonly Func<IReadOnlyList<string>, PowerCfgRunResult> _runPowerCfg;

    public PowerPlanInspector()
        : this(PowerCfgRunner.Run)
    {
    }

    /// <summary>测试接缝：注入 powercfg 运行器，确定性验证查询失败通道（不触真实电源计划）。</summary>
    internal PowerPlanInspector(Func<IReadOnlyList<string>, PowerCfgRunResult> runPowerCfg) => _runPowerCfg = runPowerCfg;

    public PowerPlanStatus GetStatus()
    {
        try
        {
            var listRun = _runPowerCfg(["/list"]);
            if (PowerCfgRunner.DescribeFailure(listRun, "/list") is { } listFailure)
            {
                return PowerPlanStatus.Failed(listFailure);
            }

            var activeRun = _runPowerCfg(["/getactivescheme"]);
            if (PowerCfgRunner.DescribeFailure(activeRun, "/getactivescheme") is { } activeFailure)
            {
                return PowerPlanStatus.Failed(activeFailure);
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
        catch (Exception ex)
        {
            // 进程无法启动等运行层异常同样折算为结构化失败（检查器对调用方承诺不抛）。
            return PowerPlanStatus.Failed(ex.Message);
        }
    }
}

/// <summary>powercfg 文本输出的纯解析逻辑（可单测，不依赖系统）。</summary>
public static class PowerPlanOutputParser
{
    private static readonly Regex GuidRegex = new(
        @"([a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12})",
        RegexOptions.Compiled);

    private static readonly Regex ActiveSuffixRegex = new(
        @"(?:^|\s)\*\s*(?:Active|活动)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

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
            foreach (var marker in new[] { "(* 活动 *)", "(* Active *)", "(活动)", "(Active)" })
            {
                var comparison = marker.Contains("Active", StringComparison.Ordinal)
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;
                var index = remainder.IndexOf(marker, comparison);
                if (index >= 0)
                {
                    isActive = true;
                    remainder = remainder.Remove(index, marker.Length).Trim();
                    break;
                }
            }

            // 某些 en-US / OEM 输出把活动标记写在名称括号之后："(Balanced) * Active"。
            // 只识别完整的尾部标记，避免把方案名中的单词 Active 当成活动状态。
            var activeSuffix = ActiveSuffixRegex.Match(remainder);
            if (activeSuffix.Success)
            {
                isActive = true;
                remainder = remainder[..activeSuffix.Index].Trim();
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
