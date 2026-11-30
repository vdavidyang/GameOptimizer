using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 一键自检诊断报告的呈现文本（FEAT-04）：报告是结构化模型（Core 零中文字面量），
/// 本类把它渲染为可复制的纯文本。脱敏开关只重画不重读 —— 除固定的用户名 / 数据目录 /
/// Worker 路径字段外，**一切自由文本**（分节查询失败的异常消息、配置回退原因、解析警告，
/// DIAG-01）都经过路径 / 用户名替换，因为它们不是本工具生成的文案，可能携带本机信息。
/// </summary>
internal static class DiagnosticsReportText
{
    /// <summary>脱敏时的替代文本（用户名与路径共用）。</summary>
    public const string MaskedText = "（已隐藏）";

    public static string Build(DiagnosticsReport report, bool mask)
    {
        // 自由文本统一经 T：不脱敏时恒等，脱敏时做路径 / 用户名替换（结构化事实不变）。
        string? T(string? raw) => mask ? MaskFreeText(raw, report.DataDirectory, report.UserName) : raw;

        var builder = new StringBuilder();
        builder.AppendLine("GameOptimizer 自检诊断报告");
        builder.AppendLine($"生成时间：{report.GeneratedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}");
        builder.AppendLine($"版本：{report.Version}");
        builder.AppendLine($"运行用户：{(mask ? MaskedText : report.UserName)}（已提升：{(report.IsElevated ? "是" : "否")}）");
        builder.AppendLine($"数据目录：{(mask ? MaskedText : report.DataDirectory)}");

        AppendSectionHeader(builder, "系统能力");
        builder.AppendLine(report.System is { QuerySucceeded: true, Value: { } system }
            ? $"逻辑处理器：{system.LogicalProcessorCount}（反作弊末核绑定：{(system.Exceeds64LogicalProcessors ? "不支持，超过 64 逻辑处理器" : "支持")}）"
            : $"查询失败：{T(report.System.Error)}");

        AppendSectionHeader(builder, "供电状态");
        builder.AppendLine(report.PowerSupply is { QuerySucceeded: true, Value: { } supply }
            ? T(ViewModelText.PowerSupplyDetail(supply))
            : $"查询失败：{T(report.PowerSupply.Error)}");
        AppendPowerSettingsMatrix(builder);

        AppendSectionHeader(builder, "核心拓扑");
        builder.AppendLine(report.ProcessorTopology is { QuerySucceeded: true, Value: { } topology }
            ? T(ViewModelText.ProcessorTopologyDetail(topology))
            : $"查询失败：{T(report.ProcessorTopology.Error)}");

        AppendSectionHeader(builder, "WMI 订阅");
        builder.AppendLine($"反作弊订阅：{T(ViewModelText.WmiSubscriptionDetail(report.AntiCheatWmi))}");
        builder.AppendLine($"相关性订阅：{T(ViewModelText.WmiSubscriptionDetail(report.GameAffinityWmi))}");
        // FEAT-27：退出还原 / 启动激活订阅与另两条同一套呈现（未开启时按三要素明细如实显示）。
        builder.AppendLine($"退出还原订阅：{T(ViewModelText.WmiSubscriptionDetail(report.GameExitWmi))}");
        builder.AppendLine($"启动激活订阅：{T(ViewModelText.WmiSubscriptionDetail(report.GameLaunchWmi))}");

        AppendSectionHeader(builder, "电源计划");
        builder.AppendLine(T(DescribePowerPlan(report.PowerPlan)));

        AppendSectionHeader(builder, "IFEO 备份");
        builder.AppendLine(report.IfeoBackups is { QuerySucceeded: true, Value: { } backupNames }
            ? backupNames.Count == 0
                ? "无备份记录"
                : $"备份进程：{backupNames.Count} 个（{string.Join("、", backupNames)}）"
            : $"查询失败：{T(report.IfeoBackups.Error)}");

        AppendSectionHeader(builder, "IFEO 归属");
        builder.AppendLine(report.IfeoOwnership is { QuerySucceeded: true, Value: { } ownership }
            ? T(DescribeIfeoOwnership(ownership))
            : $"查询失败：{T(report.IfeoOwnership.Error)}");

        AppendSectionHeader(builder, "Worker");
        builder.AppendLine(report.Worker is { QuerySucceeded: true, Value: { } worker }
            ? $"{(worker.Exists ? "存在" : "缺失")}：{(mask ? MaskedText : worker.ExePath ?? "（无法确定路径）")}"
            : $"查询失败：{T(report.Worker.Error)}");

        AppendSectionHeader(builder, "数据目录 ACL");
        builder.AppendLine(T(DescribeAcl(report.DataDirectoryAcl)));

        AppendSectionHeader(builder, "配置");
        builder.AppendLine(report.Settings is { QuerySucceeded: true, Value: { } settings }
            ? T(DescribeSettings(settings))
            : $"查询失败：{T(report.Settings.Error)}");

        // FEAT-29：只读系统体检分节 —— 逐项一行（与工具页卡片共用名称 / 状态文案）。
        AppendSectionHeader(builder, "系统体检");
        builder.AppendLine(report.SystemHealth is { QuerySucceeded: true, Value: { } health }
            ? string.Join(Environment.NewLine, health.Items.Select(item => SystemHealthText.DescribeCompact(item, T)))
            : $"查询失败：{T(report.SystemHealth.Error)}");

        return builder.ToString().TrimEnd();
    }

    /// <summary>
    /// 自由文本里的绝对路径形态（DIAG-01）：UNC（\\server\share\…）与盘符（C:\…）。
    /// 路径体不含空白、引号、Windows 文件名非法字符与常见全角标点 —— 遇到即视为路径结束，
    /// 截断残留不含盘符与用户名；`S-1-1-0:FullControl` 这类 SID:权限串没有反斜杠，不受影响。
    /// </summary>
    private static readonly Regex AbsolutePathPattern = new(
        @"\\\\[^\s\\/""'*?<>|：，。；、！？（）]+\\[^\s/""'*?<>|：，。；、！？（）]+"
        + @"|[A-Za-z]:\\[^\s/""'*?<>|：，。；、！？（）]+",
        RegexOptions.Compiled);

    /// <summary>
    /// 自由文本脱敏（DIAG-01）：异常消息 / 回退原因 / 解析警告可能携带本机绝对路径与运行用户名。
    /// 顺序有讲究 —— 先按已知值精确替换数据目录（保留 <c>\games.json</c> 之类的尾部，
    /// 保留"哪个文件出错"的可诊断性），再对剩余的盘符 / UNC 形态路径整体替换，
    /// 最后替换独立出现的用户名：若用户名先替换，路径中的用户名会变成全角括号文本，
    /// 正则会在括号处截断，留下双重替换与路径残尾。
    /// 内部可见（FEAT-05）：健康中心的计划 / 结果渲染复用同一脱敏实现，避免第二份口径。
    /// </summary>
    internal static string? MaskFreeText(string? raw, string dataDirectory, string userName)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return raw;
        }

        var masked = dataDirectory.Length > 0
            ? raw.Replace(dataDirectory, MaskedText, StringComparison.OrdinalIgnoreCase)
            : raw;
        masked = AbsolutePathPattern.Replace(masked, MaskedText);
        return userName.Length > 0
            ? masked.Replace(userName, MaskedText, StringComparison.OrdinalIgnoreCase)
            : masked;
    }

    private static void AppendSectionHeader(StringBuilder builder, string title)
    {
        builder.AppendLine();
        builder.AppendLine($"[{title}]");
    }

    /// <summary>
    /// 电源设置矩阵（PWR-04）：逐项列出电池供电时降级的设置 —— 与写入端的唯一来源
    /// <see cref="GamePowerPlanSettings"/> 同源，界面说明不会与实际写入值漂移。
    /// </summary>
    private static void AppendPowerSettingsMatrix(StringBuilder builder)
    {
        var reduced = GamePowerPlanSettings.ReducedOnBattery;
        var unchanged = GamePowerPlanSettings.All.Except(reduced).ToList();
        builder.AppendLine($"交流（AC）列：性能优先，共写入 {GamePowerPlanSettings.All.Count} 项设置。");
        builder.AppendLine(reduced.Count == 0
            ? "电池（DC）列：与交流列相同。"
            : $"电池（DC）列：{reduced.Count} 项降级为 Windows 平衡（Balanced）的电池默认值：{string.Join("、", reduced.Select(s => s.Name))}。");
        if (unchanged.Count > 0)
        {
            builder.AppendLine($"交流 / 电池相同：{string.Join("、", unchanged.Select(s => s.Name))}。");
        }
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
    /// 内部可见（FEAT-05）：健康中心 ACL 修复项的"问题"行复用同一渲染，避免两份口径。
    /// </summary>
    internal static string DescribeAcl(DataDirectoryAclStatus acl)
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

    /// <summary>
    /// IFEO 归属分节（FEAT-07 冲突检测）：按 IFEO-01 语义区分已写入 / 未写入 / 外部值 / 漂移，
    /// 冲突条目逐行列出 —— 只报告，不接管、不修复。措辞与优先级页的所有权文案同源。
    /// </summary>
    private static string DescribeIfeoOwnership(IfeoOwnershipDiagnostics ownership)
    {
        // FEAT-32：最近一次自愈独立于归类结果（配置不可读时也呈现），有则追加一行。
        var lastRepairSuffix = ownership.LastRepairNote is { } note
            ? Environment.NewLine + note
            : string.Empty;
        if (!ownership.ConfigUsable)
        {
            return "配置不可读，未按当前配置逐项归类（自动优化已暂停）" + lastRepairSuffix;
        }

        if (ownership.Priorities.Count == 0)
        {
            return "配置中没有游戏条目" + lastRepairSuffix;
        }

        var owned = ownership.Priorities.Count(p => p.Ownership == IfeoPriorityOwnership.Owned);
        var missing = ownership.Priorities.Count(p => p.Ownership == IfeoPriorityOwnership.Missing);
        var conflicts = ownership.Priorities
            .Select(DescribeOwnershipConflict)
            .Where(description => description is not null)
            .ToList();

        var text = $"已按当前配置归类 {ownership.Priorities.Count} 项：已写入 {owned} 项，未写入 {missing} 项";
        return lastRepairSuffix + (conflicts.Count == 0
            ? $"{text}，无冲突"
            : $"{text}；冲突 {conflicts.Count} 项：{Environment.NewLine}{string.Join(Environment.NewLine, conflicts)}");
    }

    /// <summary>单个进程的冲突行；健康条目（已写入 / 未写入）不产生行，只进上面的聚合计数。</summary>
    private static string? DescribeOwnershipConflict(GamePriorityStatus priority) =>
        !priority.QuerySucceeded ? $"{priority.Process}：查询失败：{priority.Error}"
        : priority.Ownership switch
        {
            IfeoPriorityOwnership.Foreign => $"{priority.Process}：外部写入（非本工具），本工具不会接管或删除",
            IfeoPriorityOwnership.Drift => $"{priority.Process}：已写入 IFEO（与当前配置不一致）",
            _ => null,
        };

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
