using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;

namespace GameOptimizer.UiSmoke;

// TEST-06 分类说明：本文件的 6 处 Thread.Sleep 同为交互自动化驱动器的节奏控制（进程启动、
// 首帧出现与收尾间隔），性质与 SmokeRunner.cs 头注一致——判定不落在 sleep 上，保留见档案。
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--help", StringComparer.Ordinal))
        {
            PrintUsage();
            return 0;
        }

        try
        {
            var options = SmokeOptions.Parse(args);
            if (!IsElevated())
            {
                Console.Error.WriteLine(
                    "UI 冒烟需要提升权限（被测应用为 requireAdministrator，UIPI 会阻止普通进程的 UI Automation）。"
                    + Environment.NewLine
                    + "请通过 scripts/ui-smoke.ps1 运行，它会请求提升。");
                return 2;
            }

            if (!File.Exists(options.AppPath))
            {
                Console.Error.WriteLine($"找不到应用：{options.AppPath}");
                return 2;
            }

            Directory.CreateDirectory(options.OutputDirectory);
            return Run(options);
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            PrintUsage();
            return 2;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static int Run(SmokeOptions options)
    {
        var report = new SmokeReport
        {
            AppPath = options.AppPath,
            AppVersion = FileVersionInfo.GetVersionInfo(options.AppPath).FileVersion ?? "unknown",
        };

        var statePath = Path.Combine(
            Path.GetDirectoryName(options.OutputDirectory)!,
            ".display-original.json");
        RestoreInterruptedDisplayState(statePath);

        var originalTextScale = DisplaySettings.ReadTextScaleValue();
        var originalHighContrast = DisplaySettings.ReadHighContrast();
        var originalLightTheme = DisplaySettings.ReadAppsUseLightTheme();
        report.OriginalTextScalePercent = originalTextScale ?? 100;
        report.OriginalHighContrast = originalHighContrast;

        // 先落盘原始值：进程被强制终止时 finally 不会执行，下一次运行据此还原用户的显示设置。
        File.WriteAllText(
            statePath,
            JsonSerializer.Serialize(new DisplayState(originalTextScale, originalHighContrast, originalLightTheme)));

        try
        {
            var baseline = SmokeRunner.RunScenario(
                "baseline",
                options.AppPath,
                options.OutputDirectory,
                runInteractionChecks: true);
            if (options.ExpectDpiPercent is { } expectedDpiPercent)
            {
                // UI-03：非 100% DPI 断言守卫。套件不修改系统显示缩放（本机实测注册表覆盖对
                // PMv2 新进程不生效，需要注销才生效），在显示缩放非 100% 的机器上运行时，
                // 用该参数断言会话 DPI 确实达到预期，报告与截图即“非 100% DPI 组合”的执行记录。
                baseline.Check(
                    $"渲染 DPI = {expectedDpiPercent}%",
                    baseline.DpiPercent == expectedDpiPercent,
                    $"实际 {baseline.DpiPercent}%（GetDpiForWindow={baseline.Dpi}）");
            }
            report.Scenarios.Add(baseline);
            report.Dpi = baseline.Dpi;

            if (!options.SkipTextScale)
            {
                try
                {
                    DisplaySettings.SetTextScaleValue(200);
                    Thread.Sleep(TimeSpan.FromMilliseconds(800));
                    var scenario = SmokeRunner.RunScenario(
                        "text-scale-200",
                        options.AppPath,
                        options.OutputDirectory,
                        runInteractionChecks: false);
                    scenario.Check(
                        "文本缩放注册表 = 200",
                        DisplaySettings.ReadTextScalePercent() == 200,
                        DisplaySettings.ReadTextScalePercent().ToString());
                    report.Scenarios.Add(scenario);
                }
                finally
                {
                    DisplaySettings.SetTextScaleValue(originalTextScale);
                    Thread.Sleep(TimeSpan.FromMilliseconds(500));
                }
            }

            if (!options.SkipDarkTheme)
            {
                try
                {
                    DisplaySettings.SetAppsUseLightTheme(false);
                    Thread.Sleep(TimeSpan.FromMilliseconds(800));
                    // 深色主题下跑完整页面检查 + 交互 / 对话框路径：这是“对话框 × 深色主题”组合的执行记录。
                    var scenario = SmokeRunner.RunScenario(
                        "dark-theme",
                        options.AppPath,
                        options.OutputDirectory,
                        runInteractionChecks: true);
                    scenario.Check(
                        "应用主题注册表 = 深色",
                        DisplaySettings.ReadAppsUseLightTheme() == false,
                        (DisplaySettings.ReadAppsUseLightTheme() ?? true) ? "light" : "dark");
                    report.Scenarios.Add(scenario);
                }
                finally
                {
                    DisplaySettings.SetAppsUseLightTheme(originalLightTheme);
                    Thread.Sleep(TimeSpan.FromMilliseconds(500));
                }
            }

            if (!options.SkipHighContrast)
            {
                try
                {
                    DisplaySettings.SetHighContrast(true);
                    Thread.Sleep(TimeSpan.FromMilliseconds(800));
                    var scenario = SmokeRunner.RunScenario(
                        "high-contrast",
                        options.AppPath,
                        options.OutputDirectory,
                        runInteractionChecks: false);
                    scenario.Check(
                        "高对比度已启用",
                        DisplaySettings.ReadHighContrast(),
                        DisplaySettings.ReadHighContrast() ? "on" : "off");
                    report.Scenarios.Add(scenario);
                }
                finally
                {
                    DisplaySettings.SetHighContrast(originalHighContrast);
                    Thread.Sleep(TimeSpan.FromMilliseconds(500));
                }
            }
        }
        finally
        {
            try
            {
                DisplaySettings.SetTextScaleValue(originalTextScale);
                DisplaySettings.SetHighContrast(originalHighContrast);
                DisplaySettings.SetAppsUseLightTheme(originalLightTheme);
            }
            finally
            {
                TryDelete(statePath);
            }
        }

        AddUncoveredItems(report);

        var reportPath = Path.Combine(options.OutputDirectory, "report.json");
        report.WriteTo(reportPath);
        PrintSummary(report, reportPath);
        return report.Passed ? 0 : 1;
    }

    private static void RestoreInterruptedDisplayState(string statePath)
    {
        if (!File.Exists(statePath))
        {
            return;
        }

        DisplayState? state;
        try
        {
            state = JsonSerializer.Deserialize<DisplayState>(File.ReadAllText(statePath));
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"警告：显示设置快照无法读取（{exception.Message}），请手动确认文本缩放与高对比度。");
            TryDelete(statePath);
            return;
        }

        if (state is null)
        {
            TryDelete(statePath);
            return;
        }

        try
        {
            DisplaySettings.SetTextScaleValue(state.TextScaleFactor);
            DisplaySettings.SetHighContrast(state.HighContrast);
            DisplaySettings.SetAppsUseLightTheme(state.AppsUseLightTheme);
            Console.WriteLine("上一次运行未正常结束：已先把文本缩放 / 高对比度 / 主题还原到运行前的值。");
            TryDelete(statePath);
        }
        catch (Exception exception)
        {
            // 保留快照文件，下一次运行再尝试还原。
            Console.Error.WriteLine($"警告：无法还原上一次中断运行留下的显示设置：{exception.Message}");
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception)
        {
            // 清理失败不影响本次结果；下一次运行最坏多一次无害的重复还原。
        }
    }

    private sealed record DisplayState(int? TextScaleFactor, bool HighContrast, bool? AppsUseLightTheme);

    private static void AddUncoveredItems(SmokeReport report)
    {
        if (report.DpiPercent < 125)
        {
            report.Uncovered.Add(
                $"非 100% 渲染缩放：本会话 DPI 为 {report.DpiPercent}%。套件不修改系统显示缩放"
                + "（本机实测：注册表 LogPixels 覆盖对 PerMonitorV2 新进程不生效，需注销，故无法在本机伪造）；"
                + "请在显示缩放非 100% 的机器 / 会话上运行本套件并加 --expect-dpi-percent 断言，"
                + "报告与截图即“非 100% DPI 组合”的执行记录。");
        }

        report.Uncovered.Add(
            "屏幕阅读器朗读：套件通过 UI Automation 读取可访问名称与键盘焦点，未启动讲述人（Narrator）做端到端朗读验证。");
        report.Uncovered.Add(
            "视觉设计验收：结构化节点证据与截图不替代人工设计走查；套件只断言名称、可见性、水平边界与键盘焦点。");
        report.Uncovered.Add(
            "真实系统写入：套件刻意不触发 IFEO / WMI / 电源计划 / Cross 删除；这些仍由隔离 VM 验收覆盖。");
        report.Uncovered.Add(
            "开关回填语义：开关与实际系统状态一致由确定性 ViewModel 测试锁定；套件只验证 ToggleState 可读且开关有名称。");
        report.Uncovered.Add(
            "窄于 800×600 的窗口：应用自 2026-11 起强制 820×640 物理像素最小尺寸，更小的布局不再支持，未纳入冒烟。");
        if (report.Scenarios.Any(scenario => scenario.Name == "dark-theme"))
        {
            report.Uncovered.Add(
                "深色主题为整会话注册表切换 + 逐场景还原；应用是否真正渲染深色由各场景截图佐证，未做逐像素断言。");
        }
    }

    private static void PrintSummary(SmokeReport report, string reportPath)
    {
        Console.WriteLine($"UI smoke: {(report.Passed ? "PASS" : "FAIL")} — {report.Scenarios.Count} 个场景，{report.FailedCheckCount} 项失败。");
        foreach (var scenario in report.Scenarios)
        {
            var failed = scenario.Checks.Count(check => !check.Passed);
            var status = scenario.Passed ? "PASS" : "FAIL";
            Console.WriteLine(
                $"  [{status}] {scenario.Name}: {scenario.Checks.Count} 项检查，{failed} 项失败"
                + (scenario.Error is null ? string.Empty : $"（{scenario.Error.Split('\n')[0].Trim()}）"));
        }

        Console.WriteLine($"报告：{reportPath}");
    }

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            """
            用法: GameOptimizer.UiSmoke.exe [--app <GameOptimizer.App.exe>] [--output <目录>]
                                           [--skip-text-scale] [--skip-high-contrast] [--skip-dark-theme]
                                           [--expect-dpi-percent <50-500>]

              --app                  被测应用路径；默认取仓库内 Release 输出。
              --output               证据输出目录；默认 artifacts/ui-smoke/<时间戳>。
              --skip-text-scale      跳过 200% 文本缩放场景。
              --skip-high-contrast   跳过高对比度场景。
              --skip-dark-theme      跳过深色主题场景。
              --expect-dpi-percent   断言会话渲染 DPI 达到该百分比（在非 100% 缩放的机器 / 会话上使用；
                                     套件不修改系统显示缩放）。

            套件只执行只读交互（导航、刷新、诊断报告、无效路径预览、对话框取消、快照 dry-run 预览），
            不触发 IFEO / WMI / 电源计划 / Cross 删除等系统写入。
            必须提升运行；建议通过 scripts/ui-smoke.ps1 调用。
            """);
    }

    private sealed class SmokeOptions
    {
        public string AppPath { get; private init; } = string.Empty;
        public string OutputDirectory { get; private init; } = string.Empty;
        public bool SkipTextScale { get; private init; }
        public bool SkipHighContrast { get; private init; }
        public bool SkipDarkTheme { get; private init; }
        public int? ExpectDpiPercent { get; private init; }

        public static SmokeOptions Parse(string[] args)
        {
            var repositoryRoot = FindRepositoryRoot();
            var appPath = Path.Combine(
                repositoryRoot,
                "src",
                "GameOptimizer.App",
                "bin",
                "x64",
                "Release",
                "net10.0-windows10.0.19041.0",
                "win-x64",
                "GameOptimizer.App.exe");
            var outputDirectory = Path.Combine(
                repositoryRoot,
                "artifacts",
                "ui-smoke",
                DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            var skipTextScale = false;
            var skipHighContrast = false;
            var skipDarkTheme = false;
            int? expectDpiPercent = null;

            for (var index = 0; index < args.Length; index++)
            {
                switch (args[index])
                {
                    case "--app":
                        appPath = RequireValue(args, ref index);
                        break;
                    case "--output":
                        outputDirectory = RequireValue(args, ref index);
                        break;
                    case "--skip-text-scale":
                        skipTextScale = true;
                        break;
                    case "--skip-high-contrast":
                        skipHighContrast = true;
                        break;
                    case "--skip-dark-theme":
                        skipDarkTheme = true;
                        break;
                    case "--expect-dpi-percent":
                        expectDpiPercent = RequireIntValue(args, ref index);
                        break;
                    default:
                        throw new ArgumentException($"未知参数：{args[index]}");
                }
            }

            return new SmokeOptions
            {
                AppPath = Path.GetFullPath(appPath),
                OutputDirectory = Path.GetFullPath(outputDirectory),
                SkipTextScale = skipTextScale,
                SkipHighContrast = skipHighContrast,
                SkipDarkTheme = skipDarkTheme,
                ExpectDpiPercent = expectDpiPercent,
            };
        }

        private static int RequireIntValue(string[] args, ref int index)
        {
            var value = RequireValue(args, ref index);
            if (!int.TryParse(value, out var parsed) || parsed is < 50 or > 500)
            {
                throw new ArgumentException($"--expect-dpi-percent 需要一个 50–500 之间的整数，实际：{value}");
            }

            return parsed;
        }

        private static string RequireValue(string[] args, ref int index)
        {
            index++;
            if (index >= args.Length || string.IsNullOrWhiteSpace(args[index]))
            {
                throw new ArgumentException($"参数 {args[index - 1]} 缺少值。");
            }

            return args[index];
        }

        private static string FindRepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null
                   && !File.Exists(Path.Combine(directory.FullName, "GameOptimizer.slnx")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName
                ?? throw new InvalidOperationException("找不到仓库根目录（GameOptimizer.slnx）。");
        }
    }
}
