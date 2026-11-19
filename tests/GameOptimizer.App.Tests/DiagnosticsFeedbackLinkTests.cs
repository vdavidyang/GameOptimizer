using GameOptimizer.App.ViewModels;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 预填 Issue 链接构建（FEAT-17）：标题带版本、正文完整编码传入文本（脱敏责任在调用方，
/// 链接只做编码）；超长报告被收缩到链接长度上限内并带截断说明（引导改用"保存到文件"）。
/// 纯字符串构建，不发任何请求。
/// </summary>
public sealed class DiagnosticsFeedbackLinkTests
{
    [Fact]
    public void ShortReport_PrefillsTitleWithVersionAndBodyWithFullText()
    {
        var report = "GameOptimizer 自检诊断报告\n[系统能力]\n逻辑处理器：8";

        var url = DiagnosticsFeedbackLink.BuildIssueUrl(report, "1.2.3");

        Assert.StartsWith(DiagnosticsFeedbackLink.NewIssueBaseUrl + "?title=", url);
        Assert.Contains("&body=", url);
        // 链接内是百分号编码；解码后标题含版本号、正文逐字包含页面报告文本。
        var query = url[(url.IndexOf('?') + 1)..].Split('&');
        var title = Uri.UnescapeDataString(query.Single(p => p.StartsWith("title=", StringComparison.Ordinal))["title=".Length..]);
        var body = Uri.UnescapeDataString(query.Single(p => p.StartsWith("body=", StringComparison.Ordinal))["body=".Length..]);
        Assert.Equal("GameOptimizer 诊断报告反馈（版本 1.2.3）", title);
        Assert.StartsWith("（请在此补充问题描述", body);
        Assert.Contains(report, body);
        Assert.DoesNotContain(DiagnosticsFeedbackLink.TruncationMarker, body);
    }

    [Fact]
    public void OversizedReport_TruncatesBodyWithMarkerAndStaysUnderCap()
    {
        // 句式重复的正文 + 唯一尾部标记：截断后头部保留、唯一尾部必然消失。
        var report = string.Concat(Enumerable.Repeat("反作弊订阅三要素齐全，回调指向当前 Worker。\n", 400))
            + "唯一尾部标记XYZZY";

        var url = DiagnosticsFeedbackLink.BuildIssueUrl(report, "1.2.3");

        Assert.True(url.Length <= DiagnosticsFeedbackLink.MaxUrlLength, $"链接长度 {url.Length} 超过上限");
        var bodyStart = url.IndexOf("&body=", StringComparison.Ordinal) + "&body=".Length;
        var body = Uri.UnescapeDataString(url[bodyStart..]);
        Assert.Contains(DiagnosticsFeedbackLink.TruncationMarker, body);
        // 头部保留（前文可见），被截掉的是尾部。
        Assert.Contains(report[..20], body);
        Assert.DoesNotContain("唯一尾部标记XYZZY", body);
    }

    [Fact]
    public void NullOrEmptyReport_StillProducesOpenableLink()
    {
        foreach (var report in new[] { string.Empty, null! })
        {
            var url = DiagnosticsFeedbackLink.BuildIssueUrl(report, "1.2.3");
            Assert.StartsWith(DiagnosticsFeedbackLink.NewIssueBaseUrl, url);
            Assert.True(url.Length <= DiagnosticsFeedbackLink.MaxUrlLength);
        }
    }

    /// <summary>
    /// PRIV-01：外发说明固定句必须如实说明"打开页面即发送查询串"——确认对话框与使用指南
    /// 共用该句，不再只写"工具本身不发请求"。
    /// </summary>
    [Fact]
    public void OutboundNotice_StatesQueryStringOutboundExplicitly()
    {
        Assert.Contains("打开反馈页面即视为同意外发", DiagnosticsFeedbackLink.OutboundNotice);
        Assert.Contains("URL 查询串发送给 GitHub", DiagnosticsFeedbackLink.OutboundNotice);
        Assert.Contains("无需等到你在 GitHub 上点击提交", DiagnosticsFeedbackLink.OutboundNotice);
    }
}
