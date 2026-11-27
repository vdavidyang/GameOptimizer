using System.Text;
using GameOptimizer.Core.Events;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 会话报告导出用例（FEAT-30）：锁定两种格式各自的编码契约 —— Markdown 与诊断报告同一口径
/// （UTF-8 无 BOM）、CSV 带 BOM（表格软件双击打开不乱码）。写入本体（原子替换 / 失败不留半成品）
/// 由共享的 AtomicTextFileWriter 用例（FILE-01 / SET-05）覆盖，这里只锁定导出用例自己的契约。
/// </summary>
public sealed class SessionReportExporterTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), $"GameOptimizer.SessionExportTests.{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void SaveMarkdown_WritesContentAsUtf8WithoutBom()
    {
        Directory.CreateDirectory(_directory);
        var exporter = new SessionReportExporter();
        var target = Path.Combine(_directory, "report.md");

        exporter.SaveMarkdown(target, "# 游戏优化会话报告\r\n\r\n- 事件 1 条");

        var bytes = File.ReadAllBytes(target);
        Assert.False(bytes.AsSpan(0, 3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }));
        Assert.Equal("# 游戏优化会话报告\r\n\r\n- 事件 1 条", new UTF8Encoding(false).GetString(bytes));
    }

    [Fact]
    public void SaveCsv_WritesContentAsUtf8WithBom()
    {
        Directory.CreateDirectory(_directory);
        var exporter = new SessionReportExporter();
        var target = Path.Combine(_directory, "report.csv");

        exporter.SaveCsv(target, "会话,时间,结局\r\n1,2026-11-28 12:00:00,已应用");

        var bytes = File.ReadAllBytes(target);
        Assert.True(bytes.AsSpan(0, 3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }));
        Assert.Equal("会话,时间,结局\r\n1,2026-11-28 12:00:00,已应用", new UTF8Encoding(false).GetString(bytes[3..]));
    }

    [Fact]
    public void SaveMarkdown_OverwritesExistingTargetByteForByte()
    {
        Directory.CreateDirectory(_directory);
        var exporter = new SessionReportExporter();
        var target = Path.Combine(_directory, "report.md");
        File.WriteAllText(target, "旧内容");

        exporter.SaveMarkdown(target, "新内容");

        Assert.Equal("新内容", File.ReadAllText(target));
    }
}
