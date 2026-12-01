using System.Diagnostics;
using System.Security.Principal;
using GameOptimizer.Core.CrossClean;
using Xunit;

namespace GameOptimizer.Windows.Tests;

[Trait("Category", "Process")]
public sealed class CrossNativeLinkTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Clean_RealJunctionAndExternalSentinel_Survive(bool nested) => VerifyLink("Junction", nested);

    [ElevatedLinkTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Clean_RealSymlinkAndExternalSentinel_Survive(bool nested) => VerifyLink("SymbolicLink", nested);

    private static void VerifyLink(string kind, bool nested)
    {
        var root = Path.Combine(Path.GetTempPath(), "GameOptimizerCrossLinks", Guid.NewGuid().ToString("N"));
        var install = Path.Combine(root, "install");
        var cross = Path.Combine(install, "Cross");
        var target = Path.Combine(root, "outside");
        var parent = nested ? Path.Combine(cross, "nested") : cross;
        var link = Path.Combine(parent, "link");
        Directory.CreateDirectory(parent);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(install, "LeagueClient.exe"), "");
        File.WriteAllText(Path.Combine(target, "sentinel"), "keep");
        File.WriteAllText(Path.Combine(parent, "normal"), "remove");
        try
        {
            var start = new ProcessStartInfo("pwsh") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add($"$ErrorActionPreference='Stop'; New-Item -ItemType {kind} -Path '{link.Replace("'", "''")}' -Target '{target.Replace("'", "''")}' | Out-Null");
            using var creator = Process.Start(start)!;
            var errorRead = creator.StandardError.ReadToEndAsync();
            if (!creator.WaitForExit(10000))
            {
                creator.Kill(entireProcessTree: true);
                creator.WaitForExit();
                Assert.Fail("创建测试链接超时");
            }
            var error = errorRead.GetAwaiter().GetResult();
            Assert.True(creator.ExitCode == 0, error);
            var service = new CrossCacheService(new Prober(install), new Scanner());
            var preview = service.Clean(new CrossCleanRequest());
            Assert.Equal([link], preview.SkippedReparsePoints);
            Assert.True(File.Exists(Path.Combine(parent, "normal")));
            var result = service.Clean(new CrossCleanRequest { Confirmed = true });
            Assert.True(result.Succeeded, result.Error);
            Assert.Equal(preview.EntryCount, result.DeletedCount);
            Assert.Equal([link], result.SkippedReparsePoints);
            Assert.Empty(result.FailedItems);
            Assert.True(Directory.Exists(link));
            Assert.True(File.Exists(Path.Combine(target, "sentinel")));
            Assert.False(File.Exists(Path.Combine(parent, "normal")));
        }
        finally
        {
            // 先显式移除测试自己创建的链接，再清理临时根；产品清理从未删除此链接。
            if (Directory.Exists(link)) Directory.Delete(link);
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class Prober(string root) : ILoLPathProber
    {
        public string? FindInstallPathWithCross() => root;
        public string? ResolveCrossFolderRoot(string? path) => root;
    }

    private sealed class Scanner : IRunningProcessScanner
    {
        public IReadOnlyList<string> FindRunning(IEnumerable<string> processNames) => [];
    }
}

/// <summary>符号链接验收需提升权限；不满足时明确跳过，不将未运行写成通过。</summary>
internal sealed class ElevatedLinkTheoryAttribute : TheoryAttribute
{
    public ElevatedLinkTheoryAttribute()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            Skip = "真实符号链接验收要求提升权限（普通会话仍执行 junction 验收）";
        }
    }
}
