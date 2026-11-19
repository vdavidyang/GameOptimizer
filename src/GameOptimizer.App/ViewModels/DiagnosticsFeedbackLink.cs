using System.Text;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 反馈页确认对话框中用户可选的动作（PRIV-01）：打开预填页面前必须经过该确认 ——
/// 浏览器一旦导航，标题与正文就已作为 URL 查询串发送给 GitHub（并可能进入浏览器历史），
/// 无需等到用户在 GitHub 上点击提交，因此"打开"本身就是外发动作。
/// </summary>
public enum FeedbackOutboundChoice
{
    /// <summary>取消：零外发 —— 不启动浏览器、不写剪贴板、不发送任何内容。</summary>
    Cancel,

    /// <summary>以脱敏报告预填并打开（默认推荐项，任何脱敏状态下都可选）。</summary>
    OpenMasked,

    /// <summary>以当前未脱敏文本预填并打开（仅当页面当前渲染为未脱敏时由对话框提供）。</summary>
    OpenUnmasked,
}

/// <summary>
/// 诊断报告的预填 Issue 链接（FEAT-17）：标题携带产品版本，正文是确认后选定的报告文本。
/// 工具只负责打开浏览器 —— 是否提交、提交前如何修改都由用户在 GitHub 页面完成，本方法不发
/// 任何请求；但按 PRIV-01 的口径，"打开页面即发送查询串"：正文在浏览器导航时已随 URL 外发，
/// 因此打开动作必须经过 <see cref="FeedbackOutboundChoice"/> 的明确确认（默认脱敏）。
/// GitHub 网页与浏览器对查询串长度有实用上限（中文经百分号编码膨胀约 9 倍，报告很容易超限），
/// 超限时按比例收缩正文并追加截断说明（引导改用"保存到文件"导出完整报告），
/// 保证链接始终能被浏览器打开。
/// </summary>
internal static class DiagnosticsFeedbackLink
{
    /// <summary>本仓库"新建 Issue"页（与关于页的项目主页同源）。</summary>
    public const string NewIssueBaseUrl = "https://github.com/vdavidyang/GameOptimizer/issues/new";

    /// <summary>链接总长上限（字符）：GitHub 预填在约 8 KB 之外不再保证可用，留出余量。</summary>
    public const int MaxUrlLength = 6000;

    /// <summary>正文被截断时追加的说明。</summary>
    public const string TruncationMarker =
        "……\n\n（诊断报告过长，已截断。请改用工具页的“保存到文件”导出完整报告，随 Issue 上传。）";

    /// <summary>
    /// 外发说明固定句（PRIV-01，与使用指南口径一致）：说明"打开页面"与"提交"是两个外发时点，
    /// 打开即发送查询串。确认对话框与文档共用该句，不再只写"工具本身不发请求"。
    /// </summary>
    public const string OutboundNotice =
        "打开反馈页面即视为同意外发：标题与正文会作为 URL 查询串发送给 GitHub，"
        + "并可能进入浏览器历史——无需等到你在 GitHub 上点击提交。";

    private const string BodyHeader = "（请在此补充问题描述；下方诊断报告文本即随本页 URL 发送的内容。）\n\n";

    /// <summary>
    /// 构建预填标题 / 正文的 GitHub 新建 Issue 链接。正文超限时循环收缩报告文本
    /// （每次去掉后 1/4，链接长度与正文长度近似线性，必然收敛），截断后带
    /// <see cref="TruncationMarker"/>。
    /// </summary>
    public static string BuildIssueUrl(string reportText, string version)
    {
        var title = $"GameOptimizer 诊断报告反馈（版本 {version}）";
        var text = reportText ?? string.Empty;
        var url = BuildUrl(title, BuildBody(text, truncated: false));
        while (url.Length > MaxUrlLength && text.Length > 0)
        {
            text = text[..Math.Max(1, text.Length * 3 / 4)];
            url = BuildUrl(title, BuildBody(text, truncated: true));
        }

        return url;
    }

    private static string BuildBody(string report, bool truncated) =>
        BodyHeader + report + (truncated ? TruncationMarker : string.Empty);

    private static string BuildUrl(string title, string body) =>
        $"{NewIssueBaseUrl}?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body)}";
}
