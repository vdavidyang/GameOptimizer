using System.Text;
using GameOptimizer.Core.IO;

namespace GameOptimizer.Core.Diagnostics;

/// <summary>
/// 诊断报告文件导出（FEAT-17）：把呈现层已渲染（含脱敏状态）的报告文本写入用户自选路径。
/// 内容责任在调用方 —— 导出即所见即所得，本用例不做二次遮蔽；与日志 / 配置导出同一编码口径
/// （UTF-8 无 BOM）。写入经共享的原子文本写入单元（FILE-01）：目标已存在时经同目录唯一临时文件
/// 整体替换，失败时已有目标逐字节不动、不留本次半成品。路径无效 / 磁盘失败等异常原样上抛，
/// 由调用方的独占执行模板折算为用户提示；用户取消时不进入本用例，天然零写入。
/// </summary>
public sealed class DiagnosticsReportExporter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly AtomicTextFileWriter _writer;

    public DiagnosticsReportExporter() : this(new AtomicTextFileWriter())
    {
    }

    /// <summary>测试接缝：可注入压短重试间隔的写入单元，失败注入用例不必等待默认窗口。</summary>
    internal DiagnosticsReportExporter(AtomicTextFileWriter writer) => _writer = writer;

    /// <summary>把报告文本写入目标路径；已存在的文件被覆盖（保存选择器已向用户确认覆盖）。</summary>
    public void Save(string targetPath, string reportText) =>
        _writer.Write(targetPath, reportText, Utf8NoBom);
}
