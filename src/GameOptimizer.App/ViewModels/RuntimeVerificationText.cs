using System.Text;
using GameOptimizer.Core.Optimization;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 运行态核对报告的呈现文本（FEAT-36）：汇总行 + 每个进程条目的结局 / 明细，再逐行列出
/// 优先级 / 亲和性 / 内存优先级 / 电源节流的期望与实际。进程 ID 只在未勾选“隐藏进程 ID”时呈现。
/// 只格式化已折算好的报告，不重新查询、不解释系统调用。
/// </summary>
internal static class RuntimeVerificationText
{
    public static string Build(RuntimeVerificationReport report, bool maskPids)
    {
        var text = new StringBuilder();
        if (report.Note is { Length: > 0 } note)
        {
            text.AppendLine(note);
        }

        if (report.Items.Count == 0)
        {
            // 带说明的空报告是门禁拒绝（配置不可读），不是“配置为空”——不能把两者混为一谈。
            if (report.Note is not { Length: > 0 })
            {
                text.AppendLine("当前配置为空：没有可核对的游戏 / 反作弊进程。");
            }

            return text.ToString().TrimEnd();
        }

        text.AppendLine(
            $"汇总：已生效 {report.AppliedCount}，未生效 {report.NotAppliedCount}，未运行 {report.NotRunningCount}，"
            + $"读取失败 {report.ReadFailedCount}，不支持 {report.UnsupportedCount}，跳过 {report.SkippedCount}");
        foreach (var item in report.Items)
        {
            var kind = item.Kind == RuntimeVerificationKind.Game ? "游戏" : "反作弊";
            var pid = item.ProcessId > 0
                ? maskPids ? "，进程 ID 已隐藏" : $"，进程 ID {item.ProcessId}"
                : string.Empty;
            var detail = string.IsNullOrEmpty(item.Detail) ? string.Empty : $"：{item.Detail}";
            text.AppendLine($"[{Describe(item.Outcome)}] {kind} {item.Name}（{item.Process}{pid}）{detail}");
            foreach (var check in item.Checks)
            {
                text.AppendLine(
                    $"    {check.Aspect}：期望 {check.Expected}｜实际 {check.Actual} → {Describe(check.Outcome)}");
            }
        }

        return text.ToString().TrimEnd();
    }

    public static string Describe(RuntimeVerificationOutcome outcome) => outcome switch
    {
        RuntimeVerificationOutcome.Applied => "已生效",
        RuntimeVerificationOutcome.NotApplied => "未生效",
        RuntimeVerificationOutcome.NotRunning => "未运行",
        RuntimeVerificationOutcome.ReadFailed => "读取失败",
        RuntimeVerificationOutcome.Unsupported => "不支持",
        RuntimeVerificationOutcome.Skipped => "跳过",
        _ => outcome.ToString(),
    };

    public static string Describe(RuntimeCheckOutcome outcome) => outcome switch
    {
        RuntimeCheckOutcome.Applied => "已生效",
        RuntimeCheckOutcome.NotApplied => "未生效",
        RuntimeCheckOutcome.Unknown => "无法读取",
        RuntimeCheckOutcome.Unsupported => "不支持",
        RuntimeCheckOutcome.Skipped => "跳过",
        RuntimeCheckOutcome.NotRequested => "未请求",
        _ => outcome.ToString(),
    };
}
