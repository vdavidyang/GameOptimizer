using System.Text;
using GameOptimizer.Core.IO;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 外部文本原子写入单元（FILE-01）：目标已存在时经同目录唯一临时文件整体替换 ——
/// 替换失败时原内容逐字节不变、无临时文件残留；目标不存在且失败时不留空文件；
/// 成功后无临时文件残留。失败注入用真实句柄锁住目标（FileShare.None），替换必然共享冲突。
/// </summary>
public sealed class AtomicTextFileWriterTests : IDisposable
{
    private readonly string _directory;
    private readonly string _targetPath;
    private readonly AtomicTextFileWriter _writer = new(TimeSpan.Zero);

    public AtomicTextFileWriterTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "go-core-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _targetPath = Path.Combine(_directory, "export.txt");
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

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    [Fact]
    public void Write_NewTarget_CreatesFileWithContentUtf8NoBom()
    {
        _writer.Write(_targetPath, "诊断报告内容", Utf8NoBom);

        Assert.Equal(Utf8NoBom.GetBytes("诊断报告内容"), File.ReadAllBytes(_targetPath));
    }

    [Fact]
    public void Write_ExistingTarget_ReplacesContentAndLeavesNoTempFile()
    {
        File.WriteAllText(_targetPath, "旧内容", Utf8NoBom);

        _writer.Write(_targetPath, "新内容", Utf8NoBom);

        Assert.Equal(Utf8NoBom.GetBytes("新内容"), File.ReadAllBytes(_targetPath));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public void Write_ReplaceFailsWhileTargetIsLocked_OriginalBytesUnchangedAndNoTempResidue()
    {
        var original = Utf8NoBom.GetBytes("用户原有内容");
        File.WriteAllBytes(_targetPath, original);
        // 与 JsonGameSettingsStore 同一失败注入口径：FileShare.None 独占句柄让原子替换必然共享冲突。
        using (var lockHandle = new FileStream(_targetPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            // Windows 上对被独占句柄打开的目标做替换抛 UnauthorizedAccessException（确定性失败，立即上抛）。
            Assert.ThrowsAny<Exception>(() => _writer.Write(_targetPath, "新内容", Utf8NoBom));
        }

        // 原有目标逐字节不变；本次临时文件已清理。
        Assert.Equal(original, File.ReadAllBytes(_targetPath));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public void Write_MissingTargetAndReplaceFails_LeavesNoEmptyFile()
    {
        // 目标路径被目录占用：临时文件写入成功、替换必然失败 —— 目标位置不留半成品。
        Directory.CreateDirectory(_targetPath);

        Assert.ThrowsAny<Exception>(() => _writer.Write(_targetPath, "新内容", Utf8NoBom));

        Assert.True(Directory.Exists(_targetPath));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public void Write_UnwritableDirectory_FailsAtTempCreationWithoutTouchingAnything()
    {
        // 路径指向不存在的深层目录：创建临时文件阶段立即失败，不产生任何文件。
        var deepTarget = Path.Combine(_directory, "missing", "sub", "report.txt");

        Assert.ThrowsAny<Exception>(() => _writer.Write(deepTarget, "内容", Utf8NoBom));

        Assert.False(File.Exists(deepTarget));
        Assert.False(Directory.Exists(Path.Combine(_directory, "missing")));
    }
}
