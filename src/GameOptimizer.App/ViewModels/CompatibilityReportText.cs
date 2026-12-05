using System.Text;
using GameOptimizer.Core.Compatibility;

namespace GameOptimizer.App.ViewModels;

/// <summary>Localized compatibility report rendering. Core findings remain stable facts.</summary>
internal static class CompatibilityReportText
{
    public static string Build(CompatibilityReport report, bool mask, string dataDirectory, string userName)
    {
        var builder = new StringBuilder();
        builder.AppendLine("GameOptimizer 兼容性与诊断报告");
        builder.AppendLine($"schemaVersion: {report.SchemaVersion}");
        builder.AppendLine($"生成时间：{report.GeneratedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
        builder.AppendLine($"版本：{report.ProductVersion}");
        builder.AppendLine("隐私：本地只读生成；未联网、未上传、未修改系统状态");
        if (!report.DiagnosticsAvailable)
        {
            builder.AppendLine($"诊断查询失败：{MaskText(report.DiagnosticsError, mask, dataDirectory, userName)}");
        }

        foreach (var finding in report.Findings)
        {
            builder.AppendLine();
            builder.AppendLine($"[{DescribeId(finding.Id)}]");
            builder.AppendLine($"结论：{DescribeLevel(finding.SupportLevel)}");
            builder.AppendLine($"reasonCode: {finding.ReasonCode}");
            builder.AppendLine($"knowledgeBaseEntry: {finding.KnowledgeBaseEntryId}");
            foreach (var evidence in finding.Evidence.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                builder.AppendLine($"evidence.{evidence.Key}: {MaskText(evidence.Value, mask, dataDirectory, userName)}");
            }
        }

        return builder.ToString().TrimEnd() + Environment.NewLine;
    }

    private static string DescribeId(string id) => id switch
    {
        "diagnostics" => "诊断聚合",
        "system-capacity" => "系统容量",
        "processor-topology" => "处理器拓扑",
        "power-supply" => "供电状态",
        "wmi-anticheat" => "反作弊订阅",
        "wmi-game-affinity" => "游戏相关性订阅",
        "wmi-game-exit" => "游戏退出还原订阅",
        "wmi-game-launch" => "游戏启动激活订阅",
        "power-plan" => "游戏电源计划",
        "ifeo-ownership" => "IFEO 归属",
        "worker-deployment" => "Worker 部署",
        "data-directory-acl" => "数据目录 ACL",
        "configuration" => "配置文件",
        "system-health" => "系统体检",
        _ => id,
    };

    private static string DescribeLevel(CompatibilitySupportLevel level) => level switch
    {
        CompatibilitySupportLevel.Supported => "已支持",
        CompatibilitySupportLevel.Conditional => "有条件支持",
        CompatibilitySupportLevel.Unsupported => "不支持",
        _ => "无法确认",
    };

    private static string? MaskText(string? value, bool mask, string dataDirectory, string userName)
    {
        if (!mask || string.IsNullOrEmpty(value))
        {
            return value;
        }

        var masked = dataDirectory.Length > 0
            ? value.Replace(dataDirectory, DiagnosticsReportText.MaskedText, StringComparison.OrdinalIgnoreCase)
            : value;
        if (userName.Length > 0)
        {
            masked = masked.Replace(userName, DiagnosticsReportText.MaskedText, StringComparison.OrdinalIgnoreCase);
        }
        return DiagnosticsReportText.MaskFreeText(masked, dataDirectory, userName);
    }
}
