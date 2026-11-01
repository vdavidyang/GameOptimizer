using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;

namespace GameOptimizer.UiSmoke;

internal static class SmokeRunner
{
    private static readonly TimeSpan UiTimeout = TimeSpan.FromSeconds(20);
    private const int DefaultClientWidth = 1040;
    private const int DefaultClientHeight = 720;
    private const int NarrowClientWidth = 800;
    private const int NarrowClientHeight = 600;

    private static readonly PageDefinition[] Pages =
    {
        new("状态总览", "NavStatus", "StatusPageTitle", "StatusRefreshButton",
            new[] { "StatusRefreshButton", "StatusItemsList", "StatusGamesList" },
            new[] { "StatusRefreshButton" },
            Array.Empty<string>(),
            Array.Empty<string>()),
        new("自动优化", "NavAuto", "AutoPageTitle", "AutoRefreshButton",
            new[]
            {
                "AutoRefreshButton", "AntiCheatToggle", "GameAffinityToggle", "PowerPlanToggle",
                "GameExitToggle", "ProfileSelector", "ProfileDeleteButton", "OneClickRunButton",
                "OneClickRevertButton",
            },
            new[]
            {
                "AutoRefreshButton", "AntiCheatToggle", "GameAffinityToggle", "PowerPlanToggle",
                "GameExitToggle", "ProfileSelector", "ProfileDeleteButton", "OneClickRunButton",
                "OneClickRevertButton",
            },
            new[] { "AntiCheatToggle", "GameAffinityToggle", "PowerPlanToggle", "GameExitToggle" },
            new[] { "OneClickRevertButton" },
            "AutoPageScroll"),
        new("优化事件", "NavEvents", "EventsPageTitle", "EventsRefreshButton",
            new[] { "EventsRefreshButton", "EventsMaskToggle", "EventsSessionsList" },
            new[] { "EventsRefreshButton", "EventsMaskToggle" },
            new[] { "EventsMaskToggle" },
            Array.Empty<string>()),
        new("游戏优先级", "NavPriority", "PriorityPageTitle", "PriorityRefreshButton",
            new[]
            {
                "PriorityRefreshButton", "PriorityAddButton", "PriorityWriteAllButton",
                "PriorityRestoreAllButton", "PriorityExportButton", "PriorityImportButton",
                "PriorityGamesList",
            },
            new[]
            {
                "PriorityRefreshButton", "PriorityAddButton", "PriorityWriteAllButton",
                "PriorityRestoreAllButton", "PriorityExportButton", "PriorityImportButton",
            },
            Array.Empty<string>(),
            Array.Empty<string>()),
        new("其他工具", "NavTools", "ToolsPageTitle", "ToolsCleanPreviewButton",
            new[] { "ToolsCleanPreviewButton", "ToolsGenerateReportButton", "ToolsDiagnoseButton" },
            new[] { "ToolsCleanPreviewButton", "ToolsGenerateReportButton", "ToolsDiagnoseButton" },
            Array.Empty<string>(),
            Array.Empty<string>(),
            "ToolsPageScroll"),
        new("日志", "NavLogs", "LogPageTitle", "LogRefreshButton",
            new[] { "LogRefreshButton", "LogSourceSelector", "LogContentText" },
            new[] { "LogRefreshButton", "LogSourceSelector" },
            Array.Empty<string>(),
            Array.Empty<string>()),
        new("关于", "NavAbout", "AboutPageTitle", "AboutCheckUpdatesButton",
            new[] { "AboutCheckUpdatesButton", "AboutStartupCheckToggle" },
            new[] { "AboutCheckUpdatesButton", "AboutStartupCheckToggle" },
            new[] { "AboutStartupCheckToggle" },
            Array.Empty<string>()),
    };

    public static ScenarioResult RunScenario(
        string name,
        string appPath,
        string outputDirectory,
        bool runInteractionChecks)
    {
        var scenario = new ScenarioResult
        {
            Name = name,
            TextScalePercent = DisplaySettings.ReadTextScalePercent(),
            HighContrast = DisplaySettings.ReadHighContrast(),
        };
        var scenarioDirectory = Path.Combine(outputDirectory, name);
        Directory.CreateDirectory(scenarioDirectory);

        UIA3Automation? automation = null;
        Application? application = null;
        Window? window = null;
        Process? process = null;
        try
        {
            EnsureNoRunningApplication();
            automation = new UIA3Automation();
            process = Process.Start(new ProcessStartInfo(appPath)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(appPath)!,
            }) ?? throw new InvalidOperationException($"无法启动应用：{appPath}");

            application = Application.Attach(process.Id);
            window = application.GetMainWindow(automation, UiTimeout)
                ?? throw new InvalidOperationException("应用在超时内没有产生主窗口。");
            window.SetForeground();
            if (WaitForId(window, "AppNavigation", UiTimeout) is null)
            {
                throw new InvalidOperationException("主导航没有出现在 UI Automation 树中。");
            }

            // 启动维护（迁移 + 订阅核对）在后台运行；等待其收敛后再开始交互。
            Thread.Sleep(TimeSpan.FromSeconds(2));

            var handle = window.Properties.NativeWindowHandle.ValueOrDefault;
            scenario.Dpi = (int)NativeMethods.GetDpiForWindow(handle);
            scenario.ClientSize = DescribeClientSize(handle);
            scenario.Check("默认窗口客户区可读", scenario.ClientSize != "0x0", scenario.ClientSize);

            foreach (var page in Pages)
            {
                if (!Navigate(window, page))
                {
                    scenario.Check($"导航到 {page.Name}", false, "导航项或页面标题在超时内不可用。");
                    continue;
                }

                VerifyPage(window, page, "default", scenario, scenarioDirectory);

                NativeMethods.ResizeClient(handle, NarrowClientWidth, NarrowClientHeight);
                Thread.Sleep(TimeSpan.FromMilliseconds(700));
                scenario.NarrowClientSize = DescribeClientSize(handle);
                VerifyPage(window, page, "narrow", scenario, scenarioDirectory);

                NativeMethods.ResizeClient(handle, DefaultClientWidth, DefaultClientHeight);
                Thread.Sleep(TimeSpan.FromMilliseconds(700));
            }

            if (runInteractionChecks)
            {
                RunRefreshChecks(window, scenario);
                RunInteractionChecks(window, scenario, scenarioDirectory);
            }

            CloseApplication(window, process, scenario);
            window = null;
            process = null;
        }
        catch (Exception exception)
        {
            scenario.Crash(exception);
        }
        finally
        {
            if (window is not null)
            {
                try
                {
                    window.Close();
                }
                catch
                {
                    // 清理尽力而为：真正的失败已记录在场景结果里。
                }
            }

            application?.Dispose();
            automation?.Dispose();
        }

        return scenario;
    }

    private static void VerifyPage(
        Window window,
        PageDefinition page,
        string mode,
        ScenarioResult scenario,
        string scenarioDirectory)
    {
        var handle = window.Properties.NativeWindowHandle.ValueOrDefault;
        var client = NativeMethods.GetClientRectangle(handle);
        var context = $"{page.Name}/{mode}";
        var evidence = new PageEvidence { Page = page.Name, Mode = mode, TitleId = page.TitleId };

        // 页面实例是导航壳里的单例，滚动位置会在模式 / 场景之间保留；UIA SetFocus 不会把
        // 已滚到底的页面带回页首，所以这里显式复位滚动位置，再检查标题。
        FocusElement(window, page.FocusId);
        ScrollPageToTop(window, page.ScrollId);
        Thread.Sleep(TimeSpan.FromMilliseconds(200));

        var navigation = FindId(window, page.NavId);
        scenario.Check($"{context} 导航项存在", navigation is not null, navigation is null ? "未找到" : "ok");
        if (navigation is not null)
        {
            evidence.NavigationName = navigation.Name ?? string.Empty;
            scenario.Check(
                $"{context} 导航项可访问名称",
                !string.IsNullOrWhiteSpace(navigation.Name),
                navigation.Name ?? "(空)");
        }

        var title = WaitForId(window, page.TitleId, TimeSpan.FromSeconds(5));
        if (title is null)
        {
            scenario.Check($"{context} 页面标题", false, "未找到页面标题节点。");
            scenario.Pages.Add(evidence);
            return;
        }

        evidence.TitleName = title.Name ?? string.Empty;
        scenario.Check($"{context} 页面标题可见", !title.IsOffscreen, title.Name ?? "(空)");

        foreach (var id in page.KeyNodeIds)
        {
            var optional = page.OptionalNodeIds.Contains(id);
            var element = WaitForId(window, id, TimeSpan.FromSeconds(optional ? 1 : 5));
            if (element is null)
            {
                if (optional)
                {
                    scenario.Check(
                        $"{context}/{id} 可选节点",
                        true,
                        "当前状态下不出现（例如没有可回滚的一键操作），不判失败。");
                    evidence.Nodes.Add(new NodeEvidence
                    {
                        AutomationId = id,
                        Optional = true,
                        Error = "not present (optional)",
                    });
                }
                else
                {
                    scenario.Check($"{context}/{id} 存在", false, "未找到节点。");
                    evidence.Nodes.Add(new NodeEvidence { AutomationId = id, Error = "not found" });
                }

                continue;
            }

            var bounds = element.BoundingRectangle;
            var mustMeasure = page.FocusableIds.Contains(id);
            if (mustMeasure
                && (element.IsOffscreen || bounds.Width <= 0 || bounds.Height <= 0))
            {
                // ScrollViewer 内的离屏控件在 UIA 里会报 0x0；先聚焦（禁用控件无法聚焦），
                // 聚焦不奏效时再让页面滚动到该节点。
                if (element.IsEnabled)
                {
                    FocusElement(window, id);
                }

                Thread.Sleep(TimeSpan.FromMilliseconds(200));
                element = FindId(window, id) ?? element;
                bounds = element.BoundingRectangle;
                if ((element.IsOffscreen || bounds.Width <= 0 || bounds.Height <= 0)
                    && page.ScrollId is not null)
                {
                    element = ScrollPageToElement(window, page.ScrollId, id) ?? element;
                    bounds = element.BoundingRectangle;
                }
            }

            var node = new NodeEvidence
            {
                AutomationId = id,
                Name = element.Name,
                ControlType = element.ControlType.ToString(),
                Enabled = element.IsEnabled,
                Offscreen = element.IsOffscreen,
                KeyboardFocusable = element.Properties.IsKeyboardFocusable.ValueOrDefault,
                HasKeyboardFocus = element.Properties.HasKeyboardFocus.ValueOrDefault,
                X = bounds.X,
                Y = bounds.Y,
                Width = bounds.Width,
                Height = bounds.Height,
                HorizontallyInsideClient = bounds.Width > 0
                    && bounds.Left >= client.Left - 2
                    && bounds.Right <= client.Right + 2,
                Optional = optional,
            };
            if (page.ToggleIds.Contains(id))
            {
                node.ToggleState = element.Patterns.Toggle.PatternOrDefault?.ToggleState.ToString();
            }

            evidence.Nodes.Add(node);

            scenario.Check($"{context}/{id} 可访问名称", !string.IsNullOrWhiteSpace(node.Name), node.Name ?? "(空)");
            if (node.Width > 0 && node.Height > 0)
            {
                scenario.Check($"{context}/{id} 非零尺寸", true, $"{node.Width}x{node.Height}");
                scenario.Check(
                    $"{context}/{id} 未水平裁切",
                    node.HorizontallyInsideClient,
                    $"节点 [{bounds.Left},{bounds.Right}] / 客户区 [{client.Left},{client.Right}]");
            }
            else if (!mustMeasure)
            {
                node.BoundsCheckSkipped =
                    "位于滚动区外，UIA 未提供尺寸（虚拟化）；该控件不属于本轮必检主操作，未判为裁切";
                scenario.Check($"{context}/{id} 尺寸检查", true, node.BoundsCheckSkipped);
            }
            else
            {
                scenario.Check(
                    $"{context}/{id} 非零尺寸",
                    false,
                    $"聚焦后仍为 {node.Width}x{node.Height}（offscreen={node.Offscreen}）");
            }

            if (mustMeasure && node.Enabled)
            {
                scenario.Check(
                    $"{context}/{id} 键盘可聚焦",
                    node.KeyboardFocusable,
                    node.KeyboardFocusable ? "ok" : "IsKeyboardFocusable=false");
            }

            if (node.ToggleState is not null)
            {
                scenario.Check(
                    $"{context}/{id} 开关状态可读",
                    node.ToggleState is "On" or "Off",
                    node.ToggleState);
            }
        }

        if (FocusElement(window, page.FocusId))
        {
            var focusedNode = evidence.Nodes.FirstOrDefault(node => node.AutomationId == page.FocusId);
            if (focusedNode is not null)
            {
                focusedNode.HasKeyboardFocus = true;
            }

            scenario.Check($"{context}/{page.FocusId} 键盘焦点", true, "SetFocus 后 HasKeyboardFocus=true");
        }
        else
        {
            var element = FindId(window, page.FocusId);
            scenario.Check(
                $"{context}/{page.FocusId} 键盘焦点",
                element is { IsEnabled: false },
                element is null ? "未找到控件" : $"启用={element.IsEnabled}，未获得键盘焦点");
        }

        FocusElement(window, page.FocusId);
        ScrollPageToTop(window, page.ScrollId);
        Thread.Sleep(TimeSpan.FromMilliseconds(200));
        TakeScreenshot(window, Path.Combine(scenarioDirectory, $"{page.FileName}-{mode}.png"), evidence);
        scenario.Pages.Add(evidence);
    }

    private static void RunRefreshChecks(Window window, ScenarioResult scenario)
    {
        var targets = new (string NavId, string PageName, string ButtonId)[]
        {
            ("NavStatus", "状态总览", "StatusRefreshButton"),
            ("NavAuto", "自动优化", "AutoRefreshButton"),
            ("NavEvents", "优化事件", "EventsRefreshButton"),
            ("NavPriority", "游戏优先级", "PriorityRefreshButton"),
            ("NavLogs", "日志", "LogRefreshButton"),
        };

        foreach (var target in targets)
        {
            var page = Pages.Single(candidate => candidate.NavId == target.NavId);
            if (!Navigate(window, page))
            {
                scenario.Check($"刷新 {target.PageName}（只读）", false, "导航失败。");
                continue;
            }

            ScrollPageToTop(window, page.ScrollId);
            // 页面导航本身会触发一次只读刷新（页面单例的 Loaded 路径），按钮可能短暂不可用；
            // 直接 Invoke 会抛 ElementNotEnabledException 并让整个场景记为崩溃。
            if (!TryInvokeWhenEnabled(window, target.ButtonId, TimeSpan.FromSeconds(30), out var reason))
            {
                scenario.Check($"刷新 {target.PageName}（只读）", false, $"无法触发刷新：{reason}");
                continue;
            }

            var recovered = WaitUntil(
                () => FindId(window, target.ButtonId)?.IsEnabled == true,
                TimeSpan.FromSeconds(30));
            scenario.Check(
                $"刷新 {target.PageName}（只读）",
                recovered,
                recovered ? "刷新结束且按钮恢复可用" : "30 秒内未恢复可用");

            if (target.NavId == "NavAuto")
            {
                // 刷新是只读的系统状态读取；刷新结束后四个开关仍必须给出确定的、可读的状态。
                foreach (var toggleId in new[]
                         {
                             "AntiCheatToggle", "GameAffinityToggle", "PowerPlanToggle", "GameExitToggle",
                         })
                {
                    var toggle = WaitForId(window, toggleId, TimeSpan.FromSeconds(5));
                    var state = toggle?.Patterns.Toggle.PatternOrDefault?.ToggleState.ToString();
                    scenario.Check(
                        $"刷新后开关状态可读 {toggleId}",
                        state is "On" or "Off",
                        state ?? "(空)");
                }
            }
        }
    }

    private static void RunInteractionChecks(
        Window window,
        ScenarioResult scenario,
        string scenarioDirectory)
    {
        var tools = Pages.Single(page => page.Name == "其他工具");
        if (!Navigate(window, tools))
        {
            scenario.Check("交互检查可进入其他工具页", false, "导航失败。");
            return;
        }

        var sawBusy = false;
        for (var attempt = 0; attempt < 3 && !sawBusy; attempt++)
        {
            if (!TryInvokeWhenEnabled(window, "ToolsGenerateReportButton", TimeSpan.FromSeconds(30), out var reason))
            {
                scenario.Check("忙碌禁用", false, $"无法触发生成报告：{reason}");
                return;
            }

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
            while (DateTime.UtcNow < deadline)
            {
                var otherEnabled = FindId(window, "ToolsCleanPreviewButton")?.IsEnabled;
                var selfEnabled = FindId(window, "ToolsGenerateReportButton")?.IsEnabled;
                if (otherEnabled == false || selfEnabled == false)
                {
                    sawBusy = true;
                    break;
                }

                Thread.Sleep(25);
            }

            WaitUntil(
                () => FindId(window, "ToolsGenerateReportButton")?.IsEnabled == true
                    && FindId(window, "ToolsCleanPreviewButton")?.IsEnabled == true,
                TimeSpan.FromSeconds(30));
        }

        scenario.Check(
            "忙碌禁用（只读诊断期间主操作不可用）",
            sawBusy,
            sawBusy ? "观察到 IsEnabled=false" : "未观察到忙碌窗口");
        var recovered = WaitUntil(
            () => FindId(window, "ToolsGenerateReportButton")?.IsEnabled == true
                && FindId(window, "ToolsCleanPreviewButton")?.IsEnabled == true,
            TimeSpan.FromSeconds(10));
        scenario.Check("忙碌结束后恢复可用", recovered, recovered ? "ok" : "10 秒内未恢复");

        var pathBox = FindId(window, "ToolsManualPathBox");
        if (pathBox?.Patterns.Value.PatternOrDefault is not { } valuePattern)
        {
            scenario.Check("错误 InfoBar", false, "手动路径输入框没有 ValuePattern。");
            scenario.Pages.Add(new PageEvidence { Page = "其他工具", Mode = "info-bar" });
            return;
        }

        valuePattern.SetValue(@"C:\Windows");
        if (!TryInvokeWhenEnabled(window, "ToolsCleanPreviewButton", TimeSpan.FromSeconds(10), out var previewReason))
        {
            scenario.Check("错误 InfoBar 触发", false, previewReason);
        }

        // InfoBar 位于工具页最下方；先滚到页尾再判断可见性，避免把“在滚动区外”误报成“未显示”。
        ScrollPageToBottom(window);
        var infoBarVisible = WaitUntil(
            () =>
            {
                var infoBar = FindId(window, "ToolsInfoBar");
                if (infoBar is null)
                {
                    return false;
                }

                if (!infoBar.IsOffscreen)
                {
                    return true;
                }

                ScrollPageToBottom(window);
                return false;
            },
            TimeSpan.FromSeconds(10));
        var infoBarText = ReadInfoBarText(window);
        scenario.Check("错误 InfoBar 可见", infoBarVisible, infoBarVisible ? "ok" : DescribeInfoBar(window));
        scenario.Check(
            "错误 InfoBar 含失败文案",
            infoBarText.Contains("失败", StringComparison.Ordinal),
            string.IsNullOrEmpty(infoBarText) ? "(空)" : infoBarText);

        var infoBarEvidence = new PageEvidence
        {
            Page = "其他工具",
            Mode = "info-bar",
            TitleId = "ToolsInfoBar",
            TitleName = infoBarText,
        };
        TakeScreenshot(window, Path.Combine(scenarioDirectory, "tools-info-bar.png"), infoBarEvidence);
        scenario.Pages.Add(infoBarEvidence);

        scenario.Check("键盘 Tab 焦点移动", TabMovesFocus(window), "焦点从预览按钮移到下一个控件。");
    }

    private static bool TabMovesFocus(Window window)
    {
        var target = FindId(window, "ToolsCleanPreviewButton");
        if (target is null)
        {
            return false;
        }

        try
        {
            target.Focus();
            Thread.Sleep(TimeSpan.FromMilliseconds(250));
            var before = window.Automation.FocusedElement();
            Keyboard.Press(VirtualKeyShort.TAB);
            Thread.Sleep(TimeSpan.FromMilliseconds(350));
            var after = window.Automation.FocusedElement();
            return after is not null
                && !HasSameRuntimeId(before, after)
                && !string.IsNullOrWhiteSpace(after.Name);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool HasSameRuntimeId(AutomationElement? left, AutomationElement? right)
    {
        if (left is null || right is null)
        {
            return false;
        }

        return left.Properties.RuntimeId.ValueOrDefault.SequenceEqual(right.Properties.RuntimeId.ValueOrDefault);
    }

    private static bool FocusElement(Window window, string automationId)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        do
        {
            var element = FindId(window, automationId);
            if (element is { IsEnabled: true })
            {
                try
                {
                    element.Focus();
                }
                catch (Exception)
                {
                    return false;
                }

                if (WaitUntil(
                        () => FindId(window, automationId)?.Properties.HasKeyboardFocus.ValueOrDefault == true,
                        TimeSpan.FromMilliseconds(700)))
                {
                    return true;
                }
            }

            Thread.Sleep(100);
        }
        while (DateTime.UtcNow < deadline);

        return false;
    }

    private static bool Navigate(Window window, PageDefinition page)
    {
        var item = WaitForId(window, page.NavId, TimeSpan.FromSeconds(10));
        if (item is null)
        {
            return false;
        }

        if (item.Patterns.SelectionItem.PatternOrDefault is { } selection)
        {
            selection.Select();
        }
        else if (item.Patterns.Invoke.PatternOrDefault is { } invoke)
        {
            invoke.Invoke();
        }
        else
        {
            item.Click();
        }

        return WaitForId(window, page.TitleId, UiTimeout) is not null;
    }

    private static void CloseApplication(Window window, Process process, ScenarioResult scenario)
    {
        try
        {
            window.Close();
        }
        catch (Exception exception)
        {
            scenario.Check("关闭应用", false, exception.Message);
            return;
        }

        if (process.WaitForExit(TimeSpan.FromSeconds(30)))
        {
            return;
        }

        scenario.Check("应用正常退出", false, "窗口关闭后 30 秒内进程未退出。");
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // 留下进程比静默挂起更糟；清理失败只影响下一次启动的“已有实例”检查。
        }
    }

    private static void EnsureNoRunningApplication()
    {
        var running = Process.GetProcessesByName("GameOptimizer.App");
        try
        {
            if (running.Length > 0)
            {
                throw new InvalidOperationException(
                    "检测到已运行的 GameOptimizer.App；套件不会强杀用户进程，请先手动关闭后重试。");
            }
        }
        finally
        {
            foreach (var process in running)
            {
                process.Dispose();
            }
        }
    }

    private static void TakeScreenshot(Window window, string path, PageEvidence evidence)
    {
        try
        {
            window.CaptureToFile(path);
            evidence.Screenshot = path;
        }
        catch (Exception exception)
        {
            evidence.ScreenshotError = exception.Message;
        }
    }

    private static string ReadInfoBarText(Window window)
    {
        var infoBar = FindId(window, "ToolsInfoBar");
        if (infoBar is null)
        {
            return string.Empty;
        }

        return string.Join(
            " | ",
            new[] { infoBar.Name }
                .Concat(infoBar.FindAllDescendants().Select(element => element.Name))
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.Ordinal));
    }

    private static string DescribeInfoBar(Window window)
    {
        var infoBar = FindId(window, "ToolsInfoBar");
        if (infoBar is null)
        {
            return "未找到信息条节点（可能尚未打开或仍在滚动区外）。";
        }

        var bounds = infoBar.BoundingRectangle;
        return $"信息条存在但不可见（offscreen={infoBar.IsOffscreen}，尺寸 {bounds.Width}x{bounds.Height}）。";
    }

    private static void ScrollPageToTop(Window window, string? scrollId)
    {
        if (scrollId is null)
        {
            return;
        }

        TrySetScrollPercent(window, scrollId, 0);
    }

    private static AutomationElement? ScrollPageToElement(Window window, string scrollId, string elementId)
    {
        if (!TrySetScrollPercent(window, scrollId, 0))
        {
            return null;
        }

        // 从页首开始向下扫描：目标在视口上方时也能被找到，且每次测量不依赖上一次的滚动位置。
        Thread.Sleep(TimeSpan.FromMilliseconds(100));
        for (var step = 0; step < 16; step++)
        {
            var element = FindId(window, elementId);
            if (element is not null
                && !element.IsOffscreen
                && element.BoundingRectangle.Width > 0
                && element.BoundingRectangle.Height > 0)
            {
                return element;
            }

            var scroll = FindId(window, scrollId)?.Patterns.Scroll.PatternOrDefault;
            double percent;
            try
            {
                if (scroll is null || !scroll.VerticallyScrollable.ValueOrDefault)
                {
                    break;
                }

                percent = scroll.VerticalScrollPercent.ValueOrDefault;
                if (percent >= 99)
                {
                    break;
                }

                scroll.SetScrollPercent(-1, Math.Min(100, percent + 8));
            }
            catch (Exception)
            {
                // 页面在导航 / 重排瞬间可能短暂不可滚动；下一轮重新读取模式。
                break;
            }

            Thread.Sleep(TimeSpan.FromMilliseconds(80));
        }

        return FindId(window, elementId);
    }

    private static bool TrySetScrollPercent(Window window, string scrollId, double percent)
    {
        try
        {
            var scroll = FindId(window, scrollId)?.Patterns.Scroll.PatternOrDefault;
            if (scroll is null || !scroll.VerticallyScrollable.ValueOrDefault)
            {
                return false;
            }

            scroll.SetScrollPercent(-1, percent);
            return true;
        }
        catch (Exception)
        {
            // 内容不足一屏或模式尚未就绪时 SetScrollPercent 抛 InvalidOperationException，无需滚动。
            return false;
        }
    }

    private static bool ScrollPageToBottom(Window window)
    {
        var scrollHost = FindId(window, "ToolsPageScroll");
        if (scrollHost?.Patterns.Scroll.PatternOrDefault is { } scroll)
        {
            scroll.SetScrollPercent(-1, 100);
            return true;
        }

        var preview = FindId(window, "ToolsCleanPreviewButton");
        for (var current = preview?.Parent; current is not null; current = current.Parent)
        {
            if (current.Patterns.Scroll.PatternOrDefault is { } ancestorScroll)
            {
                ancestorScroll.SetScrollPercent(-1, 100);
                return true;
            }
        }

        return false;
    }

    private static string DescribeClientSize(IntPtr handle)
    {
        var rectangle = NativeMethods.GetClientRectangle(handle);
        return $"{rectangle.Width}x{rectangle.Height}";
    }

    private static AutomationElement? FindId(Window window, string automationId) =>
        window.FindFirstDescendant(condition => condition.ByAutomationId(automationId));

    private static AutomationElement? WaitForId(Window window, string automationId, TimeSpan timeout) =>
        WaitFor(() => FindId(window, automationId), timeout);

    private static T? WaitFor<T>(Func<T?> probe, TimeSpan timeout)
        where T : class
    {
        var deadline = DateTime.UtcNow + timeout;
        do
        {
            var value = probe();
            if (value is not null)
            {
                return value;
            }

            Thread.Sleep(100);
        }
        while (DateTime.UtcNow < deadline);

        return probe();
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        do
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(100);
        }
        while (DateTime.UtcNow < deadline);

        return condition();
    }

    /// <summary>等待控件变为可用后再 Invoke；不可用 / 调用被拒时返回原因而不是抛到场景层。</summary>
    private static bool TryInvokeWhenEnabled(
        Window window,
        string automationId,
        TimeSpan timeout,
        out string reason)
    {
        var deadline = DateTime.UtcNow + timeout;
        do
        {
            var element = FindId(window, automationId);
            if (element is { IsEnabled: true })
            {
                try
                {
                    if (element.Patterns.Invoke.PatternOrDefault is not { } invoke)
                    {
                        reason = $"{automationId} 没有 InvokePattern。";
                        return false;
                    }

                    invoke.Invoke();
                    reason = string.Empty;
                    return true;
                }
                catch (Exception exception)
                {
                    reason = exception.Message;
                    return false;
                }
            }

            Thread.Sleep(100);
        }
        while (DateTime.UtcNow < deadline);

        reason = $"{automationId} 在等待窗口内未变为可用。";
        return false;
    }

    private sealed record PageDefinition(
        string Name,
        string NavId,
        string TitleId,
        string FocusId,
        string[] KeyNodeIds,
        string[] FocusableIds,
        string[] ToggleIds,
        string[] OptionalNodeIds,
        string? ScrollId = null)
    {
        public string FileName { get; } = TitleId.Replace("PageTitle", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
    }
}
