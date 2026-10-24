using System.Globalization;
using System.Text;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 一键自检诊断报告的呈现文本（FEAT-04）：报告是结构化模型（Core 零中文字面量），
/// 本类把它渲染为可复制的纯文本。脱敏开关只重画不重读 —— 隐藏运行用户名与绝对路径。
/// </summary>
internal static class DiagnosticsReportText
{
    /// <summary>脱敏时的替代文本（用户名与路径共用）。</summary>
    public const string MaskedText = "（已隐藏）";

    public static string Build(DiagnosticsReport report, bool mask)
    {
        var builder = new StringBuilder();
        builder.AppendLine("GameOptimizer 自检诊断报告");
        builder.AppendLine($"生成时间：{report.GeneratedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}");
        builder.AppendLine($"版本：{report.Version}");
        builder.AppendLine($"运行用户：{(mask ? MaskedText : report.UserName)}（已提升：{(report.IsElevated ? "是" : "否")}）");
        builder.AppendLine($"数据目录：{(mask ? MaskedText : report.DataDirectory)}");

        AppendSectionHeader(builder, "系统能力");
        builder.AppendLine(report.System is { QuerySucceeded: true, Value: { } system }
            ? $"逻辑处理器：{system.LogicalProcessorCount}（反作弊末核绑定：{(system.Exceeds64LogicalProcessors ? "不支持，超过 64 逻辑处理器" : "支持")}）"
            : $"查询失败：{report.System.Error}");

        AppendSectionHeader(builder, "WMI 订阅");
        builder.AppendLine($"反作弊订阅：{ViewModelText.WmiSubscriptionDetail(report.AntiCheatWmi)}");
        builder.AppendLine($"相关性订阅：{ViewModelText.WmiSubscriptionDetail(report.GameAffinityWmi)}");

        AppendSectionHeader(builder, "电源计划");
        builder.AppendLine(DescribePowerPlan(report.PowerPlan));

        AppendSectionHeader(builder, "IFEO 备份");
        builder.AppendLine(report.IfeoBackups is { QuerySucceeded: true, Value: { } backupNames }
            ? backupNames.Count == 0
                ? "无备份记录"
                : $"备份进程：{backupNames.Count} 个（{string.Join("、", backupNames)}）"
            : $"查询失败：{report.IfeoBackups.Error}");

        AppendSectionHeader(builder, "Worker");
        builder.AppendLine(report.Worker is { QuerySucceeded: true, Value: { } worker }
            ? $"{(worker.Exists ? "存在" : "缺失")}：{(mask ? MaskedText : worker.ExePath ?? "（无法确定路径）")}"
            : $"查询失败：{report.Worker.Error}");

        AppendSectionHeader(builder, "数据目录 ACL");
        builder.AppendLine(DescribeAcl(report.DataDirectoryAcl));

        AppendSectionHeader(builder, "配置");
        builder.AppendLine(report.Settings is { QuerySucceeded: true, Value: { } settings }
            ? DescribeSettings(settings)
            : $"查询失败：{report.Settings.Error}");

        return builder.ToString().TrimEnd();
    }

    private static void AppendSectionHeader(StringBuilder builder, string title)
    {
        builder.AppendLine();
        builder.AppendLine($"[{title}]");
    }

    /// <summary>电源计划分节：按固定 GUID 判定的存在 / 激活态，附改名与同名外部方案说明（PWR-01）。</summary>
    private static string DescribePowerPlan(PowerPlanStatus plan)
    {
        if (!plan.QuerySucceeded)
        {
            return $"查询失败：{plan.Error}";
        }

        var text = plan.Exists
            ? plan.IsActive == true ? "已创建并激活" : "已创建（未激活）"
            : "未创建";
        var notes = ViewModelText.PowerPlanNotes(plan);
        return notes.Length == 0 ? text : $"{text}（{notes}）";
    }

    /// <summary>
    /// 数据目录 ACL 分节（ACL-01）：目录四项基线 + 基线外授权 + 关键文件三行，
    /// 只报布尔无法说明"后来加的 Everyone 写 ACE"或"games.json 被设了独立 ACL"。
    /// </summary>
    private static string DescribeAcl(DataDirectoryAclStatus acl)
    {
        if (!acl.QuerySucceeded)
        {
            return $"查询失败：{acl.Error}";
        }

        if (!acl.DirectoryExists)
        {
            return "目录不存在";
        }

        var baselineOk = acl.InheritanceDisabled && acl.SystemFullControl
            && acl.AdministratorsFullControl && acl.UsersReadOnly;
        var text = !baselineOk
            ? "未加固："
              + $"继承{(acl.InheritanceDisabled ? "已关闭" : "未关闭")}"
              + $"，SYSTEM 完全控制={YesNo(acl.SystemFullControl)}"
              + $"，Administrators 完全控制={YesNo(acl.AdministratorsFullControl)}"
              + $"，Users 只读={YesNo(acl.UsersReadOnly)}"
            : acl.UnexpectedGrants.Count == 0
                ? "已加固：SYSTEM / Administrators 完全控制，Users 只读，继承已关闭"
                : "目录基线达标，但存在基线之外的授权";

        if (acl.UnexpectedGrants.Count > 0)
        {
            text += $"{Environment.NewLine}基线之外的授权：{string.Join("、", acl.UnexpectedGrants)}";
        }

        text += $"{Environment.NewLine}games.json：{DescribeFileAcl(acl.GamesJson)}";
        return text;
    }

    private static string DescribeFileAcl(DataFileAclStatus file) => !file.QuerySucceeded
        ? $"查询失败：{file.Error}"
        : !file.Exists
            ? "不存在（尚未生成）"
            : file.Hardened
                ? "继承数据目录（已加固）"
                : file.InheritsFromDirectory
                    ? $"漂移：显式授权 {string.Join("、", file.UnexpectedGrants)}"
                    : "漂移：ACL 未继承数据目录";

    private static string DescribeSettings(SettingsDiagnostics settings)
    {
        var source = settings.Source switch
        {
            SettingsSource.File => "games.json",
            SettingsSource.LastKnownGood => "上次读取成功的配置",
            _ => "内置默认",
        };
        var text = $"来源：{source}（游戏 {settings.GameCount} 项，反作弊 {settings.AntiCheatCount} 项）";

        // CFG-01：文件存在但读不到 / 损坏时，列表只是兜底展示值 —— 报告必须写明自动优化已暂停，
        // 否则"来源：内置默认"会被读成"用户没有配置"。
        if (!settings.Outcome.CanApplyToSystem())
        {
            text += $"{Environment.NewLine}读取结果：{DescribeOutcome(settings.Outcome)}，自动优化已暂停（未执行任何系统写入）";
        }

        if (!string.IsNullOrEmpty(settings.FallbackReason))
        {
            text += $"{Environment.NewLine}回退原因：{settings.FallbackReason}";
        }

        foreach (var warning in settings.Warnings)
        {
            text += $"{Environment.NewLine}警告：{warning}";
        }

        return text;
    }

    /// <summary>加载结局的界面文案（呈现层映射，Core 只给枚举）。</summary>
    private static string DescribeOutcome(SettingsLoadOutcome outcome) => outcome switch
    {
        SettingsLoadOutcome.Corrupt => "配置文件损坏",
        SettingsLoadOutcome.Transient => "配置文件读取失败",
        SettingsLoadOutcome.Missing => "配置文件不存在",
        _ => "读取成功",
    };

    private static string YesNo(bool value) => value ? "是" : "否";
}
