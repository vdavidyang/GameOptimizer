using System.Text;
using System.Text.Json;
using GameOptimizer.Core.IO;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 原子写落盘原语（SET-05）：四个写入者共用的"写满并落盘"。断电行为无法在确定性测试中取证
/// （开放风险登记表留条件项）；这里锁定可确定的契约 —— 临时流按覆盖语义创建、
/// FlushToDisk 后内容完整可读、失败路径由调用方的临时清理兜底（既有原子写矩阵覆盖）。
/// </summary>
public sealed class DurableFileTests : IDisposable
{
    private readonly string _directory;
    private readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public DurableFileTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "go-core-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void FlushToDisk_PersistsWrittenContent_ReadableAfterClose()
    {
        var tempPath = Path.Combine(_directory, "games.json.1-a.tmp");

        using (var stream = DurableFile.CreateTempWriteStream(tempPath))
        {
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("operation", "apply");
                writer.WriteEndObject();
            }

            DurableFile.FlushToDisk(stream);
        }

        Assert.Equal("""{"operation":"apply"}""", File.ReadAllText(tempPath));
    }

    [Fact]
    public void CreateTempWriteStream_OverwritesExistingTempFile()
    {
        var tempPath = Path.Combine(_directory, "export.txt.1-b.tmp");
        File.WriteAllText(tempPath, "上一次写入的残留", Utf8NoBom);

        using (var stream = DurableFile.CreateTempWriteStream(tempPath))
        {
            using var writer = new StreamWriter(stream, Utf8NoBom, bufferSize: 1024, leaveOpen: true);
            writer.Write("新内容");
            writer.Flush();
            DurableFile.FlushToDisk(stream);
        }

        Assert.Equal("新内容", File.ReadAllText(tempPath));
    }
}
