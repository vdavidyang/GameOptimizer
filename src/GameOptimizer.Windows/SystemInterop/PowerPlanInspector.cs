using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 电源计划检查器：调用 powercfg /list 与 /getactivescheme（需管理员权限的场景由调用方保证）。
/// 输出按系统 OEM 代码页解码（powercfg 重定向输出不使用 UTF-8）。
/// </summary>
public sealed class PowerPlanInspector : IPowerPlanInspector
{
    public PowerPlanStatus GetStatus()
    {
        var listOutput = RunPowerCfg("/list");
        var activeOutput = RunPowerCfg("/getactivescheme");

        var activeGuid = PowerPlanOutputParser.ExtractGuid(activeOutput);
        var plan = PowerPlanOutputParser.FindPlanByName(listOutput, KnownIdentifiers.PowerPlanName);

        return plan is null
            ? new PowerPlanStatus { Exists = false }
            : new PowerPlanStatus
            {
                Exists = true,
                Guid = plan.Value.Guid,
                IsActive = activeGuid is not null && string.Equals(activeGuid, plan.Value.Guid, StringComparison.OrdinalIgnoreCase),
            };
    }

    private static string RunPowerCfg(string arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "powercfg",
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = GetConsoleEncoding(),
        };

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("无法启动 powercfg 进程。");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(30_000);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"powercfg {arguments} 退出码 {process.ExitCode}");
        }

        return output;
    }

    private static Encoding GetConsoleEncoding()
    {
        try
        {
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch (Exception)
        {
            return Console.OutputEncoding;
        }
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
    /// 在 powercfg /list 输出中按名称查找方案。行形如：
    /// 中文：  电源方案 GUID: 8c5e7fda-... (活动) 游戏专用高性能
    /// 英文：  Power Scheme GUID: 8c5e7fda-... (Active) Game Plan
    /// 返回 (GUID, 是否活动)；未找到返回 null。
    /// </summary>
    public static (string Guid, bool IsActive)? FindPlanByName(string listOutput, string planName)
    {
        foreach (var line in listOutput.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');
            var match = GuidRegex.Match(trimmed);
            if (!match.Success)
            {
                continue;
            }

            // 名称比较去除 (活动)/(Active) 标记前后空白后包含匹配，与 PS 版 -match 行为等价。
            var withoutGuid = trimmed.Remove(match.Index, match.Length);
            var nameIndex = withoutGuid.IndexOf(planName, StringComparison.Ordinal);
            if (nameIndex < 0)
            {
                continue;
            }

            var isActive = withoutGuid.Contains("(活动)", StringComparison.Ordinal)
                || withoutGuid.Contains("(* 活动 *)", StringComparison.Ordinal)
                || withoutGuid.Contains("(Active)", StringComparison.OrdinalIgnoreCase);
            return (match.Groups[1].Value, isActive);
        }

        return null;
    }
}
