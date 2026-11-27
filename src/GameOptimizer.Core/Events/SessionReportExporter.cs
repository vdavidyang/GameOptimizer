using System.Text;
using GameOptimizer.Core.IO;

namespace GameOptimizer.Core.Events;

/// <summary>
/// 游戏会话报告文件导出（FEAT-30）：把呈现层已渲染（含 PID 脱敏状态）的会话报告文本写入
/// 用户自选路径。内容责任在调用方 —— 导出即所见即所得，本用例不做二次遮蔽。写入经共享的
/// 原子文本写入单元（FILE-01）：目标已存在时经同目录唯一临时文件整体替换，失败时已有目标
/// 逐字节不动、不留本次半成品。路径无效 / 磁盘失败等异常原样上抛，由调用方的独占执行模板
/// 折算为用户提示；用户取消时不进入本用例，天然零写入。
/// 两种格式两种编码（登记的呈现决策）：Markdown 与诊断报告同一口径（UTF-8 无 BOM）；
/// CSV 用带 BOM 的 UTF-8 —— CSV 的主要消费方式是双击用表格软件打开，无 BOM 时
/// 中文内容会被按系统 ANSI 解码成乱码。
/// </summary>
public sealed class SessionReportExporter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    private readonly AtomicTextFileWriter _writer;

    public SessionReportExporter() : this(new AtomicTextFileWriter())
    {
    }

    /// <summary>测试接缝：可注入压短重试间隔的写入单元，失败注入用例不必等待默认窗口。</summary>
    internal SessionReportExporter(AtomicTextFileWriter writer) => _writer = writer;

    /// <summary>把 Markdown 报告写入目标路径；已存在的文件被覆盖（保存选择器已向用户确认覆盖）。</summary>
    public void SaveMarkdown(string targetPath, string reportText) =>
        _writer.Write(targetPath, reportText, Utf8NoBom);

    /// <summary>把 CSV 报告写入目标路径（UTF-8 带 BOM，见类型说明）；已存在的文件被覆盖。</summary>
    public void SaveCsv(string targetPath, string reportText) =>
        _writer.Write(targetPath, reportText, Utf8WithBom);
}
