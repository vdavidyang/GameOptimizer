using System.ComponentModel;
using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;

namespace GameOptimizer.UiSmoke;

// UI Smoke 覆盖工具下的四个独立页面和 720px 最小窗口布局。
// TEST-06 分类说明：本文件保留的 28 处 Thread.Sleep 全部是交互自动化驱动器的**节奏控制**——
// 在 FlaUI 自带的重试 / 超时原语（UiTimeout 等待条件、WaitUntil* 之外）给真实窗口的出现、
// 动画收尾与用户感知级的间隔留出物理时间。它们不是"等待测试结果"的固定猜测：结果的判定
// 都落在 FlaUI 条件等待与显式断言上。本套件不在确定性门禁内（需无人操作的可交互提升会话），
// 逐处改造未经冒烟运行验证前不做——见 2026-11-24 轮 TEST-06 档案。
internal static class SmokeRunner
{
    private static readonly TimeSpan UiTimeout = TimeSpan.FromSeconds(20);
    private const int DefaultClientWidth = 1040;
    private const int DefaultClientHeight = 720;
    private const int NarrowClientWidth = 720;
    private const int NarrowClientHeight = 600;

    private static readonly PageDefinition[] Pages =
    {
        new("状态总览", "NavStatus", "StatusPageTitle", "StatusRefreshButton",
            new[] { "StatusRefreshButton", "StatusItemsList", "StatusGamesList", "StatusHeartbeatCard", "StatusHeartbeatToggle", "StatusForeignPolicyToggle" },
            new[] { "StatusRefreshButton", "StatusHeartbeatToggle" },
            new[] { "StatusHeartbeatToggle", "StatusForeignPolicyToggle" },
            Array.Empty<string>(),
            "StatusPageScroll"),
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
            "AutoPageScroll",
            new[]
            {
                // UI-03：四张开关卡标题是 200% 窄窗的已知裁切面（第四张曾单行裁切）；
                // 断言可读、边界在客户区内且不被挤成竖排。
                "AntiCheatCardTitle", "GameAffinityCardTitle", "PowerPlanCardTitle", "GameExitCardTitle",
            }),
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
                "PriorityGamesList", "PriorityRuntimeExpander",
            },
            new[]
            {
                "PriorityRefreshButton", "PriorityAddButton", "PriorityWriteAllButton",
                "PriorityRestoreAllButton", "PriorityExportButton", "PriorityImportButton",
                "PriorityRuntimeExpander",
            },
            Array.Empty<string>(),
            new[] { "PriorityRuntimeRefreshButton", "PriorityRuntimeMaskToggle", "PriorityRuntimeStatus", "PriorityRuntimeReport" },
            null,
            new[] { "PrioritySettingsSummary" }),
        new("工具检查", "NavToolsChecks", "ToolsPageTitle", "ToolsCompatibilityPreviewButton",
            new[]
            {
                "ToolsCompatibilityCardTitle", "ToolsCompatibilityPreviewButton",
                "ToolsHealthCheckCardTitle", "ToolsHealthCheckButton",
                "ToolsDeploymentCardTitle", "ToolsDeploymentCheckButton",
            },
            new[] { "ToolsCompatibilityPreviewButton", "ToolsHealthCheckButton", "ToolsDeploymentCheckButton" },
            Array.Empty<string>(),
            Array.Empty<string>(),
            "ToolsPageScroll",
            new[]
            {
                // UI-03：工具检查页首屏标题与操作用于检查 200% 文字缩放下的可读性。
                "ToolsCompatibilityCardTitle", "ToolsHealthCheckCardTitle", "ToolsDeploymentCardTitle",
            }),
        new("工具报告", "NavToolsReports", "ToolsPageTitle", "ToolsGenerateReportButton",
            new[] { "ToolsSupportPackageCardTitle", "ToolsSupportPreviewButton", "ToolsDiagnosticsCardTitle", "ToolsGenerateReportButton" },
            new[] { "ToolsSupportPreviewButton", "ToolsGenerateReportButton" },
            Array.Empty<string>(),
            Array.Empty<string>(),
            "ToolsPageScroll",
            new[] { "ToolsSupportPackageCardTitle", "ToolsDiagnosticsCardTitle" }),
        new("工具恢复", "NavToolsRecovery", "ToolsPageTitle", "ToolsRecoveryInspectButton",
            new[] { "ToolsRecoveryCardTitle", "ToolsRecoveryInspectButton", "ToolsRepairCardTitle", "ToolsSnapshotCardTitle", "ToolsBackupCardTitle", "ToolsSnapshotRefreshButton", "ToolsBackupRefreshButton" },
            new[] { "ToolsRecoveryInspectButton", "ToolsSnapshotRefreshButton", "ToolsBackupRefreshButton" },
            Array.Empty<string>(),
            Array.Empty<string>(),
            "ToolsPageScroll",
            new[] { "ToolsRecoveryCardTitle", "ToolsRepairCardTitle", "ToolsSnapshotCardTitle", "ToolsBackupCardTitle" }),
        new("工具清理", "NavToolsCleanup", "ToolsPageTitle", "ToolsCleanPreviewButton",
            new[] { "ToolsCrossCardTitle", "ToolsCleanPreviewButton", "ToolsManualPathBox" },
            new[] { "ToolsCleanPreviewButton" },
            Array.Empty<string>(),
            Array.Empty<string>(),
            "ToolsPageScroll",
            new[] { "ToolsCrossCardTitle" }),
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

            application = AttachWhenReady(process);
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

            // 场景在窗口建立前崩溃时 window 为 null，应用会被留在原地并污染后续场景
            // （“已有实例”拒绝）。这里只回收本场景亲手启动的进程：先温和关闭
            // （走 App 自己的关闭守卫），再逐级降级到普通 Kill 与整树 Kill，绝不触碰其他实例。
            if (process is not null && !process.HasExited)
            {
                TerminateLaunchedProcess(process);
            }

            application?.Dispose();
            automation?.Dispose();
        }

        return scenario;
    }

    /// <summary>回收本场景启动的应用进程（温和关闭 → 普通 Kill → 整树 Kill，逐级降级，尽力而为）。</summary>
    private static void TerminateLaunchedProcess(Process process)
    {
        try
        {
            process.CloseMainWindow();
            if (process.WaitForExit(10000))
            {
                return;
            }

            process.Kill();
            process.WaitForExit(5000);
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"警告：回收场景启动的应用进程失败（{exception.Message}）；"
                + "残留实例会让下一次运行按“已有实例”拒绝。");
        }
    }

    /// <summary>等应用进程就绪后再 attach。刚创建的进程枚举模块会抛 ERROR_PARTIAL_COPY（299，
    /// 2026-11-08 两次实测都在启动后亚秒内命中），WaitForInputIdle 加有界重试覆盖该初始化间隙；
    /// 进程提前退出（如单实例拒绝）时给出明确原因而不是模糊的 Win32 错误。</summary>
    private static Application AttachWhenReady(Process process)
    {
        try
        {
            process.WaitForInputIdle((int)UiTimeout.TotalMilliseconds);
        }
        catch (InvalidOperationException)
        {
            // 进程尚无消息循环或已退出：交由下面的 attach 重试 / 退出检查处理。
        }

        var deadline = DateTime.UtcNow + UiTimeout;
        do
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException(
                    $"应用进程在 attach 前退出（退出码 {process.ExitCode}）——常见原因是已有实例正在运行。");
            }

            try
            {
                return Application.Attach(process.Id);
            }
            catch (Win32Exception)
            {
                // 模块表尚未就绪：短退避后重试直到超时。
                Thread.Sleep(250);
            }
        }
        while (DateTime.UtcNow < deadline);

        throw new InvalidOperationException("应用进程在超时内无法 attach（EnumProcessModules 持续失败）。");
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
        if (navigation is null && page.NavId.StartsWith("NavTools", StringComparison.Ordinal))
        {
            navigation = FindId(window, "NavTools");
        }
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

        VerifyTextProbes(window, page, context, scenario, evidence, client);

        if (page.NavId == "NavStatus" && mode == "default" && page.ScrollId is not null)
        {
            ScrollPageToElement(window, page.ScrollId, "StatusGamesList");
            TrySetScrollPercent(window, page.ScrollId, 100);
            Thread.Sleep(TimeSpan.FromMilliseconds(150));
            TakeScreenshot(window, Path.Combine(scenarioDirectory, "status-game-priorities.png"), evidence);

            foreach (var (elementId, fileName) in new[]
                     {
                         ("StatusHeartbeatCard", "status-heartbeat-settings.png"),
                         ("StatusForeignPolicyCard", "status-foreign-settings.png"),
                     })
            {
                ScrollPageToElement(window, page.ScrollId, elementId);
                ScrollPageDown(window, page.ScrollId, 12);
                Thread.Sleep(TimeSpan.FromMilliseconds(150));
                TakeScreenshot(window, Path.Combine(scenarioDirectory, fileName), evidence);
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

    /// <summary>
    /// UI-03：“关键说明文本不得裁切”断言。对页面上登记的说明性文本探测点逐个断言
    /// 节点可读、边界在客户区内，且没有被后续的 Auto 列挤压成“竖排”（高 > 宽 × 2 的形态，
    /// 即 UI-02 在 200% 窄窗下观察到的优先级页说明列裁切形态）。
    /// </summary>
    private static void VerifyTextProbes(
        Window window,
        PageDefinition page,
        string context,
        ScenarioResult scenario,
        PageEvidence evidence,
        System.Drawing.Rectangle client)
    {
        foreach (var id in page.TextProbeIds ?? Array.Empty<string>())
        {
            var element = WaitForId(window, id, TimeSpan.FromSeconds(3));
            // UIA 是全树检索：滚动到视口外的节点也会以 0x0 / offscreen 的占位形态被"找到"，
            // 不能只在 null 时滚动——200% 文本缩放下页尾卡片（快照卡）永远停在视口外
            // （20261108-013359 / 014203 两轮实测），量不到尺寸前先滚动再测量。
            if (page.ScrollId is not null
                && (element is null
                    || element.IsOffscreen
                    || element.BoundingRectangle.Width <= 0
                    || element.BoundingRectangle.Height <= 0))
            {
                element = ScrollPageToElement(window, page.ScrollId, id) ?? element;
            }

            if (element is null)
            {
                scenario.Check($"{context}/{id} 说明文本存在", false, "未找到节点。");
                evidence.Nodes.Add(new NodeEvidence { AutomationId = id, Error = "not found" });
                continue;
            }

            var bounds = element.BoundingRectangle;
            var node = new NodeEvidence
            {
                AutomationId = id,
                Name = element.Name,
                ControlType = element.ControlType.ToString(),
                Enabled = element.IsEnabled,
                Offscreen = element.IsOffscreen,
                X = bounds.X,
                Y = bounds.Y,
                Width = bounds.Width,
                Height = bounds.Height,
                HorizontallyInsideClient = bounds.Width > 0
                    && bounds.Left >= client.Left - 2
                    && bounds.Right <= client.Right + 2,
                Optional = false,
            };
            evidence.Nodes.Add(node);

            scenario.Check(
                $"{context}/{id} 说明文本可读",
                !string.IsNullOrWhiteSpace(node.Name),
                string.IsNullOrWhiteSpace(node.Name) ? "(空)" : TruncateDetail(node.Name));
            if (node.Width <= 0 || node.Height <= 0)
            {
                scenario.Check(
                    $"{context}/{id} 说明文本尺寸可测",
                    false,
                    $"滚动后仍为 {node.Width}x{node.Height}（offscreen={node.Offscreen}）");
                continue;
            }

            scenario.Check(
                $"{context}/{id} 说明文本未水平裁切",
                node.HorizontallyInsideClient,
                $"节点 [{bounds.Left},{bounds.Right}] / 客户区 [{client.Left},{client.Right}]");
            scenario.Check(
                $"{context}/{id} 说明文本未被挤成竖排",
                bounds.Height <= bounds.Width * 2.0,
                $"{bounds.Width}x{bounds.Height}");
        }

        static string TruncateDetail(string text) =>
            text.Length <= 40 ? text : text[..40] + "…";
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

            if (target.NavId == "NavStatus")
            {
                VerifyHeartbeatCard(window, scenario);
            }
        }
    }

    /// <summary>
    /// FEAT-37：心跳是状态页的只读派生事实。smoke 只读取卡片、开关和详情文本，
    /// 不切换机器级偏好，也不写事件记录；偏好关闭时仍应显示明确的关闭状态。
    /// </summary>
    private static void VerifyHeartbeatCard(Window window, ScenarioResult scenario)
    {
        var card = WaitForId(window, "StatusHeartbeatCard", TimeSpan.FromSeconds(5));
        var toggle = WaitForId(window, "StatusHeartbeatToggle", TimeSpan.FromSeconds(5));
        var state = WaitForId(window, "StatusHeartbeatState", TimeSpan.FromSeconds(5));
        var detail = WaitForId(window, "StatusHeartbeatDetail", TimeSpan.FromSeconds(5));
        var toggleState = toggle?.Patterns.Toggle.PatternOrDefault?.ToggleState.ToString();

        scenario.Check("自动优化心跳卡存在", card is not null, card is null ? "未找到心跳卡" : "ok");
        scenario.Check("自动优化心跳开关可读", toggleState is "On" or "Off", toggleState ?? "(空)");
        scenario.Check("自动优化心跳状态可读", !string.IsNullOrWhiteSpace(state?.Name), state?.Name ?? "(空)");
        scenario.Check("自动优化心跳详情可读", !string.IsNullOrWhiteSpace(detail?.Name), detail?.Name ?? "(空)");
    }

    private static void RunInteractionChecks(
        Window window,
        ScenarioResult scenario,
        string scenarioDirectory)
    {
        var checks = Pages.Single(page => page.Name == "工具检查");
        if (!Navigate(window, checks))
        {
            scenario.Check("交互检查可进入工具检查页", false, "导航失败。");
            return;
        }

        VerifyCompatibilityPreview(window, scenario);

        var reports = Pages.Single(page => page.Name == "工具报告");
        if (!Navigate(window, reports))
        {
            scenario.Check("交互检查可进入工具报告页", false, "导航失败。");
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
                var otherEnabled = FindId(window, "ToolsSupportPreviewButton")?.IsEnabled;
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
                    && FindId(window, "ToolsSupportPreviewButton")?.IsEnabled == true,
                TimeSpan.FromSeconds(30));
        }

        scenario.Check(
            "忙碌禁用（只读诊断期间主操作不可用）",
            sawBusy,
            sawBusy ? "观察到 IsEnabled=false" : "未观察到忙碌窗口");
        var recovered = WaitUntil(
            () => FindId(window, "ToolsGenerateReportButton")?.IsEnabled == true
                && FindId(window, "ToolsSupportPreviewButton")?.IsEnabled == true,
            TimeSpan.FromSeconds(10));
        scenario.Check("忙碌结束后恢复可用", recovered, recovered ? "ok" : "10 秒内未恢复");

        var cleanup = Pages.Single(page => page.Name == "工具清理");
        if (!Navigate(window, cleanup))
        {
            scenario.Check("交互检查可进入工具清理页", false, "导航失败。");
            return;
        }

        var pathBox = FindId(window, "ToolsManualPathBox");
        if (pathBox?.Patterns.Value.PatternOrDefault is not { } valuePattern)
        {
            scenario.Check("错误 InfoBar", false, "手动路径输入框没有 ValuePattern。");
            scenario.Pages.Add(new PageEvidence { Page = "工具清理", Mode = "info-bar" });
            return;
        }

        valuePattern.SetValue(@"C:\Windows");
        if (!TryInvokeWhenEnabled(window, "ToolsCleanPreviewButton", TimeSpan.FromSeconds(10), out var previewReason))
        {
            scenario.Check("错误 InfoBar 触发", false, previewReason);
        }

        ScrollPageToTop(window, "ToolsPageScroll");
        var infoBarVisible = WaitUntil(
            () =>
            {
                var infoBar = FindId(window, "ToolsInfoBar");
                return IsElementVisible(infoBar);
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
            Page = "工具清理",
            Mode = "info-bar",
            TitleId = "ToolsInfoBar",
            TitleName = infoBarText,
        };
        TakeScreenshot(window, Path.Combine(scenarioDirectory, "tools-info-bar.png"), infoBarEvidence);
        scenario.Pages.Add(infoBarEvidence);

        scenario.Check("键盘 Tab 焦点移动", TabMovesFocus(window), "焦点从清理预览按钮移到下一个控件。");

        var recovery = Pages.Single(page => page.Name == "工具恢复");
        if (!Navigate(window, recovery))
        {
            scenario.Check("交互检查可进入工具恢复页", false, "导航失败。");
            return;
        }

        RunSnapshotTwoPhaseChecks(window, scenario);
        RunBackupTwoPhaseChecks(window, scenario);
        RunRuntimeVerificationChecks(window, scenario);
        RunDialogChecks(window, scenario, scenarioDirectory);
        RunHealthReminderNavigationChecks(window, scenario, scenarioDirectory);
        RunToolsViewportChecks(window, scenario, scenarioDirectory);
    }

    private static void RunHealthReminderNavigationChecks(
        Window window,
        ScenarioResult scenario,
        string scenarioDirectory)
    {
        var status = Pages.Single(page => page.Name == "状态总览");
        if (!Navigate(window, status))
        {
            scenario.Check("健康提醒导航准备", false, "无法进入状态总览。");
            return;
        }

        ScrollPageToTop(window, status.ScrollId);
        var healthButton = FindId(window, "StatusHealthAttentionGoButton");
        if (!IsElementVisible(healthButton))
        {
            scenario.Check("健康提醒进入检查分类", true, "当前没有待处理提醒，入口按需隐藏。");
            return;
        }

        if (!TryInvokeWhenEnabled(window, "StatusHealthAttentionGoButton", TimeSpan.FromSeconds(10), out var reason))
        {
            scenario.Check("健康提醒进入检查分类", false, reason);
            return;
        }

        var openedChecks = WaitUntil(
            () => IsElementVisible(FindId(window, "ToolsCompatibilityPreviewButton"))
                && FindId(window, "ToolsPageTitle")?.Name == "检查",
            TimeSpan.FromSeconds(10));
        scenario.Check(
            "健康提醒进入检查分类",
            openedChecks,
            openedChecks ? "点击提醒后显示检查分类" : "工具页没有切换到检查分类");
    }

    private static void RunToolsViewportChecks(
        Window window,
        ScenarioResult scenario,
        string scenarioDirectory)
    {
        var checks = Pages.Single(page => page.Name == "工具检查");
        if (!Navigate(window, checks))
        {
            scenario.Check("工具页尺寸检查准备", false, "无法进入工具检查页。");
            return;
        }

        var handle = window.Properties.NativeWindowHandle.ValueOrDefault;
        foreach (var viewport in new[]
                 {
                     (Width: 1440, Height: 900),
                     (Width: 1280, Height: 800),
                     (Width: 1024, Height: 768),
                     (Width: 768, Height: 600),
                     (Width: 390, Height: 600),
                 })
        {
            NativeMethods.ResizeClient(handle, viewport.Width, viewport.Height);
            var ready = WaitUntil(
                () => IsElementVisible(FindId(window, "ToolsPageTitle"))
                    && IsElementVisible(FindId(window, "ToolsCompatibilityPreviewButton")),
                TimeSpan.FromSeconds(5));
            var client = NativeMethods.GetClientRectangle(handle);
            var primaryAction = FindId(window, "ToolsCompatibilityPreviewButton");
            var actionBounds = primaryAction?.BoundingRectangle;
            var actionInsideClient = actionBounds is { } bounds
                && bounds.Width > 0
                && bounds.Height > 0
                && bounds.Left >= client.Left
                && bounds.Right <= client.Right
                && bounds.Top >= client.Top
                && bounds.Bottom <= client.Bottom;
            var widthApplied = viewport.Width >= 720
                ? client.Width == viewport.Width
                : client.Width > viewport.Width;
            var layoutPassed = ready && widthApplied && IsElementVisible(primaryAction) && actionInsideClient;
            scenario.Check(
                $"工具页 {viewport.Width}px 布局",
                layoutPassed,
                $"请求 {viewport.Width}x{viewport.Height}，实际客户区 {client.Width}x{client.Height}，主操作在客户区内={actionInsideClient}");

            if (viewport.Width >= 1024
                && string.Equals(Path.GetFileName(scenarioDirectory), "baseline", StringComparison.OrdinalIgnoreCase))
            {
                var evidence = new PageEvidence
                {
                    Page = "工具检查",
                    Mode = $"宽度-{viewport.Width}",
                    TitleId = "ToolsPageTitle",
                    TitleName = FindId(window, "ToolsPageTitle")?.Name ?? string.Empty,
                };
                TakeScreenshot(window, Path.Combine(scenarioDirectory, $"tools-width-{viewport.Width}.png"), evidence);
                scenario.Pages.Add(evidence);
            }
        }

        NativeMethods.ResizeClient(handle, DefaultClientWidth, DefaultClientHeight);
    }

    private static void VerifyCompatibilityPreview(Window window, ScenarioResult scenario)
    {
        ScrollPageToElement(window, "ToolsPageScroll", "ToolsCompatibilityPreviewButton");
        if (!TryInvokeWhenEnabled(
                window,
                "ToolsCompatibilityPreviewButton",
                TimeSpan.FromSeconds(30),
                out var reason))
        {
            scenario.Check("兼容性报告预览可触发", false, reason);
            return;
        }

        var previewGenerated = WaitUntil(
            () => FindId(window, "ToolsCompatibilityPreviewBox") is not null,
            TimeSpan.FromSeconds(30));
        if (!previewGenerated)
        {
            scenario.Check("兼容性报告预览可见", false, "预览完成后未找到报告文本框。");
            return;
        }

        var preview = ScrollPageToElement(window, "ToolsPageScroll", "ToolsCompatibilityPreviewBox")
            ?? FindId(window, "ToolsCompatibilityPreviewBox");
        if (preview is null)
        {
            scenario.Check("兼容性报告预览可见", false, "预览完成后未找到报告文本框。");
            return;
        }

        var bounds = preview.BoundingRectangle;
        var visible = !preview.IsOffscreen && bounds.Width > 0 && bounds.Height > 0;
        scenario.Check(
            "兼容性报告预览可见",
            visible,
            $"{bounds.Width}x{bounds.Height}, offscreen={preview.IsOffscreen}");
    }

    /// <summary>
    /// FEAT-36：展开运行态核对卡并执行一次只读刷新。该路径只查询运行中进程，
    /// 不确认任何系统写入；报告框为空时也不判失败（当前可能没有运行中的目标）。
    /// </summary>
    private static void RunRuntimeVerificationChecks(Window window, ScenarioResult scenario)
    {
        var priority = Pages.Single(page => page.Name == "游戏优先级");
        if (!Navigate(window, priority))
        {
            scenario.Check("运行态核对卡：可进入游戏优先级页", false, "导航失败。");
            return;
        }

        var expander = FindId(window, "PriorityRuntimeExpander");
        var expand = expander?.Patterns.ExpandCollapse.PatternOrDefault;
        if (expand is null)
        {
            scenario.Check("运行态核对卡：可展开", false, "Expander 没有 ExpandCollapsePattern。");
            return;
        }

        try
        {
            expand.Expand();
        }
        catch (Exception exception)
        {
            scenario.Check("运行态核对卡：可展开", false, exception.Message);
            return;
        }

        var refresh = WaitForId(window, "PriorityRuntimeRefreshButton", TimeSpan.FromSeconds(10));
        scenario.Check("运行态核对卡：展开后控件出现", refresh is not null, refresh is null ? "未找到刷新按钮" : "ok");
        if (refresh is null)
        {
            return;
        }

        if (!TryInvokeWhenEnabled(window, "PriorityRuntimeRefreshButton", TimeSpan.FromSeconds(10), out var refreshReason))
        {
            scenario.Check("运行态核对卡：只读刷新可触发", false, refreshReason);
        }
        else
        {
            var recovered = WaitUntil(
                () => FindId(window, "PriorityRuntimeRefreshButton")?.IsEnabled == true,
                TimeSpan.FromSeconds(30));
            scenario.Check("运行态核对卡：只读刷新结束", recovered, recovered ? "ok" : "30 秒内未恢复可用");
            scenario.Check(
                "运行态核对卡：状态摘要可见",
                FindId(window, "PriorityRuntimeStatus") is not null,
                "刷新后状态摘要节点存在");
        }

        try
        {
            expand.Collapse();
        }
        catch (Exception)
        {
            // 关闭 Expander 失败只影响后续页面布局，不改变已经完成的只读核对结论。
        }
    }

    /// <summary>
    /// FEAT-35：备份卡的只读 smoke。刷新只枚举备份；若机器上已有备份，选择一份并打开恢复预览，
    /// 然后再次刷新使待确认预览失效。套件不会确认恢复、删除或清理，避免改动真实用户配置。
    /// </summary>
    private static void RunBackupTwoPhaseChecks(Window window, ScenarioResult scenario)
    {
        ScrollPageToElement(window, "ToolsPageScroll", "ToolsBackupRefreshButton");
        if (!TryInvokeWhenEnabled(window, "ToolsBackupRefreshButton", TimeSpan.FromSeconds(30), out var refreshReason))
        {
            scenario.Check("配置备份卡：刷新列表可触发", false, refreshReason);
            return;
        }

        var refreshed = WaitUntil(
            () => FindId(window, "ToolsBackupRefreshButton")?.IsEnabled == true,
            TimeSpan.FromSeconds(30));
        scenario.Check("配置备份卡：刷新列表结束", refreshed, refreshed ? "ok" : "30 秒内未恢复可用");
        if (!refreshed)
        {
            return;
        }

        var list = FindId(window, "ToolsBackupList");
        var items = list?.FindAllDescendants(condition => condition.ByControlType(FlaUI.Core.Definitions.ControlType.ListItem))
            ?? Array.Empty<AutomationElement>();
        if (items.Length == 0)
        {
            scenario.Check(
                "配置备份卡：空列表状态如实呈现",
                FindId(window, "ToolsBackupEmptyText") is not null,
                "当前数据目录没有可用备份，未创建测试备份。");
            return;
        }

        var selection = items[0].Patterns.SelectionItem.PatternOrDefault;
        if (selection is null)
        {
            scenario.Check("配置备份卡：可选择备份", false, "列表项没有 SelectionItemPattern。");
            return;
        }

        selection.Select();
        Thread.Sleep(TimeSpan.FromMilliseconds(250));
        if (!TryInvokeWhenEnabled(window, "ToolsBackupPreviewButton", TimeSpan.FromSeconds(10), out var previewReason))
        {
            scenario.Check("配置备份卡：恢复预览可触发", false, previewReason);
            return;
        }

        var previewed = WaitUntil(
            () => FindId(window, "ToolsBackupPreviewBox") is not null
                && FindId(window, "ToolsBackupConfirmRestoreButton") is not null,
            TimeSpan.FromSeconds(30));
        scenario.Check(
            "配置备份卡：预览显示且出现确认入口",
            previewed,
            previewed ? "预览完成，尚未写入配置" : "预览未在 30 秒内完成");

        // 登记另一项删除动作会作废恢复预览；第二步确认仍不点击，因此全程不写文件。
        var deleteReason = string.Empty;
        if (previewed
            && TryInvokeWhenEnabled(window, "ToolsBackupDeleteButton", TimeSpan.FromSeconds(10), out deleteReason))
        {
            var invalidated = WaitUntil(
                () => FindId(window, "ToolsBackupConfirmRestoreButton") is null,
                TimeSpan.FromSeconds(10));
            scenario.Check(
                "配置备份卡：登记删除后旧预览作废",
                invalidated,
                invalidated ? "确认入口已隐藏" : "旧预览仍可确认");
        }
        else if (previewed)
        {
            scenario.Check("配置备份卡：可登记第二步删除", false, deleteReason);
        }
    }

    /// <summary>
    /// UI-03：快照两阶段确认的只读门控检查（FEAT-12）。未预览时确认入口必须隐藏；
    /// 预览恢复是 DryRun（零系统写入）；切换“包含外部写入”必须让旧预览作废。
    /// 本机从未创建快照时只创建一份（空目录不会触发保留淘汰），检查完删除它，
    /// 借此顺带覆盖删除的二次确认；列表非空时绝不创建、绝不删除。
    /// </summary>
    private static void RunSnapshotTwoPhaseChecks(Window window, ScenarioResult scenario)
    {
        ScrollPageToElement(window, "ToolsPageScroll", "ToolsSnapshotRefreshButton");
        if (!TryInvokeWhenEnabled(window, "ToolsSnapshotRefreshButton", TimeSpan.FromSeconds(10), out var refreshReason))
        {
            scenario.Check("快照两阶段：刷新列表可触发", false, refreshReason);
            return;
        }

        WaitUntil(
            () => FindId(window, "ToolsSnapshotRefreshButton")?.IsEnabled == true,
            TimeSpan.FromSeconds(30));

        var confirmBefore = WaitUntil(
            () => FindId(window, "ToolsSnapshotConfirmRestoreButton") is not null,
            TimeSpan.FromMilliseconds(800));
        scenario.Check(
            "快照两阶段：未预览时确认入口隐藏",
            !confirmBefore,
            confirmBefore ? "未预览就出现了确认恢复入口" : "ok（未预览不可确认）");

        var items = SnapshotListItems(window);
        var createdHere = false;
        if (items.Length == 0)
        {
            if (!TryInvokeWhenEnabled(window, "ToolsSnapshotCreateButton", TimeSpan.FromSeconds(10), out var createReason))
            {
                scenario.Check("快照两阶段：创建快照可触发", false, createReason);
                return;
            }

            var created = WaitUntil(
                () => FindId(window, "ToolsSnapshotCreateButton")?.IsEnabled == true
                    && SnapshotListItems(window).Length > 0,
                TimeSpan.FromSeconds(60));
            scenario.Check(
                "快照两阶段：空列表创建一份快照（无保留淘汰风险）",
                created,
                created ? "已创建用于两阶段检查的快照" : "60 秒内列表仍为空");
            if (!created)
            {
                return;
            }

            createdHere = true;
            items = SnapshotListItems(window);
        }
        else
        {
            scenario.Check(
                "快照两阶段：已有快照（不创建、不删除）",
                true,
                $"列表现有 {items.Length} 份快照，只做预览与作废检查。");
        }

        var selection = items[0].Patterns.SelectionItem.PatternOrDefault;
        if (selection is null)
        {
            scenario.Check("快照两阶段：选中首个快照", false, "列表项没有 SelectionItemPattern。");
            return;
        }

        selection.Select();
        Thread.Sleep(TimeSpan.FromMilliseconds(300));

        if (!TryInvokeWhenEnabled(window, "ToolsSnapshotPreviewButton", TimeSpan.FromSeconds(10), out var previewReason))
        {
            scenario.Check("快照两阶段：预览恢复可触发", false, previewReason);
            return;
        }

        var recovered = WaitUntil(
            () => FindId(window, "ToolsSnapshotPreviewButton")?.IsEnabled == true,
            TimeSpan.FromSeconds(60));
        scenario.Check(
            "快照两阶段：预览恢复结束（dry-run 零写入）",
            recovered,
            recovered ? "预览结束且按钮恢复可用" : "60 秒内未恢复");

        var confirmNow = WaitUntil(
            () => FindId(window, "ToolsSnapshotConfirmRestoreButton") is not null,
            TimeSpan.FromSeconds(5));
        scenario.Check(
            "快照两阶段：预览后确认入口出现",
            confirmNow,
            confirmNow ? "ok（确认恢复仅在预览后可用）" : "预览后确认入口未出现（若预览失败见状态文本）");
        if (!confirmNow)
        {
            return;
        }

        var foreignToggle = FindId(window, "ToolsSnapshotIncludeForeignCheckBox")?.Patterns.Toggle.PatternOrDefault;
        if (foreignToggle is null)
        {
            scenario.Check("快照两阶段：切换选项作废旧预览", false, "复选框没有 TogglePattern。");
            return;
        }

        foreignToggle.Toggle();
        var invalidated = WaitUntil(
            () => FindId(window, "ToolsSnapshotConfirmRestoreButton") is null,
            TimeSpan.FromSeconds(5));
        scenario.Check(
            "快照两阶段：切换选项后旧预览作废",
            invalidated,
            invalidated ? "确认入口回到隐藏并提示重新预览" : "旧预览未被作废");
        foreignToggle.Toggle();

        // 只有“空列表起步、由本套件亲手创建”的情况才删除：删除目标始终是刚创建的那一份，
        // 机器上原有的快照永远不动。
        if (createdHere)
        {
            DeleteSuiteCreatedSnapshot(window, scenario, items);
        }
    }

    /// <summary>删除本套件刚创建的快照（两阶段：先“删除快照”再“确认删除”），恢复列表空态。</summary>
    private static void DeleteSuiteCreatedSnapshot(Window window, ScenarioResult scenario, AutomationElement[] items)
    {
        items[0].Patterns.SelectionItem.PatternOrDefault?.Select();
        Thread.Sleep(TimeSpan.FromMilliseconds(300));

        if (!TryInvokeWhenEnabled(window, "ToolsSnapshotDeleteButton", TimeSpan.FromSeconds(10), out var requestReason))
        {
            scenario.Check("快照两阶段：删除请求可触发", false, requestReason);
            return;
        }

        var confirmDelete = WaitUntil(
            () => FindId(window, "ToolsSnapshotConfirmDeleteButton") is not null,
            TimeSpan.FromSeconds(5));
        scenario.Check(
            "快照两阶段：删除需要二次确认",
            confirmDelete,
            confirmDelete ? "确认删除入口仅在请求删除后出现" : "二次确认入口未出现");
        if (!confirmDelete)
        {
            return;
        }

        if (!TryInvokeWhenEnabled(window, "ToolsSnapshotConfirmDeleteButton", TimeSpan.FromSeconds(10), out var confirmReason))
        {
            scenario.Check("快照两阶段：确认删除可触发", false, confirmReason);
            return;
        }

        // 删除后选中项被清空（删除按钮回到禁用是正确形态），以“空态文案出现 + 确认入口消失”为准。
        var backToEmpty = WaitUntil(
            () => FindId(window, "ToolsSnapshotEmptyText") is not null
                && FindId(window, "ToolsSnapshotConfirmDeleteButton") is null,
            TimeSpan.FromSeconds(60));
        scenario.Check(
            "快照两阶段：确认删除后回到空态",
            backToEmpty,
            backToEmpty ? "快照已删除且空态文案可见" : "60 秒内未回到空态");
    }

    private static AutomationElement[] SnapshotListItems(Window window)
    {
        var list = FindId(window, "ToolsSnapshotList");
        if (list is null)
        {
            return [];
        }

        return list.FindAllDescendants(condition => condition.ByControlType(FlaUI.Core.Definitions.ControlType.ListItem));
    }

    /// <summary>
    /// UI-03：对话框交互路径（只读断言）。四个对话框一律用 ESC 取消关闭，不点主按钮：
    /// 编辑 / 预设取消零写入；导出对话框只在主按钮确认后才写盘；导入需先经文件选择器，
    /// 用临时夹具（一个不与本机配置冲突的条目）走完“选择器 → 差异预览 → ESC 取消”，全程零写入。
    /// </summary>
    private static void RunDialogChecks(Window window, ScenarioResult scenario, string scenarioDirectory)
    {
        var priority = Pages.Single(page => page.Name == "游戏优先级");
        if (!Navigate(window, priority))
        {
            scenario.Check("对话框路径可进入游戏优先级页", false, "导航失败。");
            return;
        }

        ScrollPageToTop(window, priority.ScrollId);
        Thread.Sleep(TimeSpan.FromMilliseconds(200));

        // 前一个对话框未关闭时跳过后续打开尝试：应用同一时刻只允许一个 ContentDialog，
        // 强行打开会触发应用级异常与恢复对话框（阻塞一切输入）。
        var healthy = OpenEditDialogAndCancel(window, scenario);
        healthy = GateDialogOpen(scenario, "预设对话框", healthy) && OpenPresetDialogAndCancel(window, scenario);
        healthy = GateDialogOpen(scenario, "导出对话框", healthy) && OpenExportDialogAndCancel(window, scenario);
        if (GateDialogOpen(scenario, "导入对话框", healthy))
        {
            OpenImportDialogAndCancel(window, scenario, scenarioDirectory);
        }
    }

    private static bool OpenEditDialogAndCancel(Window window, ScenarioResult scenario)
    {
        if (!TryInvokeWhenEnabled(window, "PriorityAddButton", TimeSpan.FromSeconds(10), out var reason))
        {
            scenario.Check("编辑对话框可打开", false, reason);
            return false;
        }

        var nameBox = WaitForId(window, "GameEditNameBox", TimeSpan.FromSeconds(10));
        scenario.Check("编辑对话框可打开", nameBox is not null, nameBox is null ? "10 秒内未出现名称输入框" : "ok");
        if (nameBox is not null)
        {
            scenario.Check(
                "编辑对话框名称输入框可读",
                !string.IsNullOrWhiteSpace(nameBox.Name),
                nameBox.Name ?? "(空)");
            foreach (var id in new[] { "GameEditProcessBox", "GameEditCpuBox", "GameEditIoBox" })
            {
                var element = WaitForId(window, id, TimeSpan.FromSeconds(5));
                scenario.Check($"编辑对话框 {id} 存在", element is not null, element is null ? "未找到" : "ok");
            }
        }

        return CloseDialogWithEscape(window, () => FindId(window, "GameEditNameBox"), scenario, "编辑对话框");
    }

    private static bool OpenPresetDialogAndCancel(Window window, ScenarioResult scenario)
    {
        if (!TryInvokeWhenEnabled(window, "PriorityPresetButton", TimeSpan.FromSeconds(10), out var reason))
        {
            scenario.Check("预设对话框可打开", false, reason);
            return false;
        }

        var dialog = WaitForName(window, "添加预设条目", TimeSpan.FromSeconds(10));
        scenario.Check("预设对话框可打开", dialog is not null, dialog is null ? "10 秒内未出现对话框" : "ok");
        if (dialog is not null)
        {
            // 按名称抓到的可能是对话框标题文本而非容器，勾选计数从窗口级找
            // （优先级页本身没有复选框，此窗口下的 CheckBox 都是预设条目）。
            // ListView 是惰性 realize 的，对话框刚出现时可能还没有任何项——有界等待渲染完成。
            var checkboxCount = 0;
            var renderDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (DateTime.UtcNow < renderDeadline)
            {
                checkboxCount = window
                    .FindAllDescendants(condition => condition.ByControlType(FlaUI.Core.Definitions.ControlType.CheckBox))
                    .Length;
                if (checkboxCount > 0)
                {
                    break;
                }

                Thread.Sleep(250);
            }
            scenario.Check(
                "预设对话框候选列表已渲染",
                checkboxCount > 0,
                $"发现 {checkboxCount} 个预设勾选项（等待渲染 10 秒）");
        }

        return CloseDialogWithEscape(window, () => FindByName(window, "添加预设条目"), scenario, "预设对话框");
    }

    private static bool OpenExportDialogAndCancel(Window window, ScenarioResult scenario)
    {
        if (!TryInvokeWhenEnabled(window, "PriorityExportButton", TimeSpan.FromSeconds(10), out var reason))
        {
            scenario.Check("导出对话框可打开", false, reason);
            return false;
        }

        var summary = WaitForId(window, "ExportSummaryText", TimeSpan.FromSeconds(30));
        scenario.Check("导出对话框可打开（预览零写盘）", summary is not null, summary is null ? "30 秒内未出现导出摘要" : "ok");
        if (summary is not null)
        {
            scenario.Check(
                "导出对话框摘要可读",
                !string.IsNullOrWhiteSpace(summary.Name),
                summary.Name ?? "(空)");
            scenario.Check(
                "导出对话框内容框存在",
                FindId(window, "ExportContentBox") is not null,
                "ok");
        }

        return CloseDialogWithEscape(window, () => FindId(window, "ExportSummaryText"), scenario, "导出对话框");
    }

    private static void OpenImportDialogAndCancel(Window window, ScenarioResult scenario, string scenarioDirectory)
    {
        var fixturePath = Path.Combine(scenarioDirectory, "import-fixture.json");
        File.WriteAllText(fixturePath, ImportFixtureJson);

        if (!TryInvokeWhenEnabled(window, "PriorityImportButton", TimeSpan.FromSeconds(10), out var reason))
        {
            scenario.Check("导入对话框：文件选择器可打开", false, reason);
            return;
        }

        var picker = WaitFor(
            () => FindPickerWindow(window),
            TimeSpan.FromSeconds(20));
        scenario.Check(
            "导入对话框：文件选择器可打开",
            picker is not null,
            picker is null ? "20 秒内未出现文件选择器窗口（Win32 EnumWindows 全量枚举）" : "ok");
        if (picker is null)
        {
            return;
        }

        var opened = TryOpenFileInPicker(picker, fixturePath, out var openReason);
        if (!opened)
        {
            scenario.Check("导入对话框：选择器写入夹具并确认", false, openReason);
            // 无论如何都要关掉模态选择器（WM_CLOSE 等价取消），否则主窗口关不掉、进程成为孤儿。
            NativeMethods.PostCloseMessage(picker.Properties.NativeWindowHandle.ValueOrDefault);
            WaitUntil(() => FindPickerWindow(window) is null, TimeSpan.FromSeconds(5));
            return;
        }

        scenario.Check("导入对话框：选择器写入夹具并确认", true, "ok");

        var diffList = WaitForId(window, "ImportDiffList", TimeSpan.FromSeconds(15));
        scenario.Check("导入对话框：差异预览可打开（零写入）", diffList is not null, diffList is null ? "15 秒内未出现差异列表" : "ok");
        if (diffList is not null)
        {
            var rows = diffList.FindAllDescendants(condition => condition.ByControlType(FlaUI.Core.Definitions.ControlType.ListItem));
            scenario.Check(
                "导入对话框：差异列表呈现夹具条目",
                rows.Length >= 1,
                $"差异行数 {rows.Length}");
        }

        CloseDialogWithEscape(window, () => FindId(window, "ImportDiffList"), scenario, "导入对话框");
    }

    /// <summary>导入夹具：与 games.json 同 schema 的最小文档；进程名不与本机配置冲突，取消后零写入。</summary>
    private const string ImportFixtureJson =
        """
        {
          "schemaVersion": 1,
          "games": [
            { "Name": "UI 冒烟导入条目", "Process": "UiSmokeImportGame.exe", "Cpu": 3, "Io": 3 }
          ],
          "antiCheat": []
        }
        """;

    /// <summary>在文件选择器里写入路径并点“打开”。主路径走经典 Win32 公共对话框控件
    /// （WM_SETTEXT 写文件名 Edit + WM_COMMAND IDOK）——UIA ValuePattern 在文件名 ComboBox
    /// 包装上读回恒为空、“打开”按钮在 UIA 树里又存在同名展开按钮与占用 '1' 的干扰项
    /// （2026-11-08 探针实测）；Win32 控件 ID 不受两者影响。UIA 路径整体保留为回退
    /// （按钮按“名称（打开 / Open）→ 控件 ID”顺序定位），失败时把按钮清单写进原因，
    /// 让下一次运行自带诊断信息。</summary>
    private static bool TryOpenFileInPicker(AutomationElement picker, string fixturePath, out string reason)
    {
        var pickerHandle = picker.Properties.NativeWindowHandle.ValueOrDefault;
        if (pickerHandle is IntPtr dialogHandle
            && NativeMethods.TryConfirmOpenDialog(dialogHandle, fixturePath))
        {
            reason = "ok（Win32 WM_SETTEXT + WM_COMMAND IDOK）";
            return true;
        }

        var edit = WaitFor(
            () => FindFileNameEdit(picker),
            TimeSpan.FromSeconds(5));
        if (edit?.Patterns.Value.PatternOrDefault is not { } value)
        {
            reason = "选择器内没有可写入的文件名输入框（Win32 主路径与 UIA 回退均未命中）。";
            return false;
        }

        try
        {
            value.SetValue(fixturePath);
        }
        catch (Exception exception)
        {
            reason = $"写入文件名失败：{exception.Message}";
            return false;
        }

        var buttons = picker.FindAllDescendants(condition => condition.ByControlType(FlaUI.Core.Definitions.ControlType.Button));
        var inventory = string.Join(" | ", buttons
            .Select(element => $"id={SafeAutomationId(element)},name={SafeName(element)}"));

        // “打开”按钮必须三重过滤（控件 ID '1' = IDOK + Button 类型 + 名称含 打开/Open）：
        // 文件夹树里存在同名“打开”的展开按钮（id='DropDown'），且不同树状态下会出现
        // 其他占用 '1' 的元素（2026-11-08 实测命中过 name='am-ET' 的干扰项），
        // 单一条件匹配会点错。本地化的“打开(O)”名称含加速键，用包含而非全等匹配。
        var openButton = buttons.FirstOrDefault(element =>
            SafeAutomationId(element) == "1"
            && (SafeName(element).Contains("打开", StringComparison.Ordinal)
                || SafeName(element).Contains("Open", StringComparison.OrdinalIgnoreCase)))
            ?? buttons.FirstOrDefault(element =>
            {
                var name = SafeName(element);
                return name.Contains("打开", StringComparison.Ordinal)
                    && name.Contains('(')
                    && SafeAutomationId(element) != "DropDown";
            });
        if (openButton?.Patterns.Invoke.PatternOrDefault is not { } invoke)
        {
            reason = $"找不到“打开”按钮（按钮清单：{inventory}）。";
            return false;
        }

        try
        {
            invoke.Invoke();
        }
        catch (Exception exception)
        {
            reason = $"点击“打开”失败：{exception.Message}（按钮清单：{inventory}）";
            return false;
        }

        reason = $"已点击 id={SafeAutomationId(openButton)},name={SafeName(openButton)}";
        return true;
    }

    private static string SafeAutomationId(AutomationElement element)
    {
        try
        {
            return element.Properties.AutomationId.ValueOrDefault ?? "?";
        }
        catch (Exception)
        {
            return "?";
        }
    }

    private static string SafeName(AutomationElement element)
    {
        try
        {
            return element.Name ?? string.Empty;
        }
        catch (Exception)
        {
            return "?";
        }
    }

    /// <summary>文件名输入框：优先按经典对话框控件 ID，再回退到启用的编辑框。</summary>
    private static AutomationElement? FindFileNameEdit(AutomationElement picker)
    {
        var byClassicId = picker.FindFirstDescendant(condition => condition.ByAutomationId("1148"))
            ?? picker.FindFirstDescendant(condition => condition.ByAutomationId("1152"));
        if (byClassicId is not null)
        {
            return byClassicId;
        }

        var edits = picker.FindAllDescendants(condition => condition.ByControlType(FlaUI.Core.Definitions.ControlType.Edit));
        return edits.FirstOrDefault(element => element.IsEnabled && element.Patterns.Value.IsSupported);
    }

    /// <summary>查找应用进程（或其属主弹窗）的文件选择器窗口（Win32 公共对话框，类名 #32770），
    /// 返回其 UIA 元素以便继续定位文件名输入框与“打开”按钮。</summary>
    private static AutomationElement? FindPickerWindow(Window window)
    {
        var appProcessId = window.Properties.ProcessId.ValueOrDefault;
        var mainWindowHandle = window.Properties.NativeWindowHandle.ValueOrDefault;
        var handle = NativeMethods.FindVisibleWindowByClass(appProcessId, "#32770", mainWindowHandle);
        return handle is IntPtr value ? window.Automation.FromHandle(value) : null;
    }

    /// <summary>ESC 关闭 ContentDialog（四个对话框都带“取消”按钮），并断言对话框内的探测元素消失。
    /// 焦点竞态可能让单次 ESC 落空（20261108-015024 实测：ESC 未关闭 → 下一个对话框触发
    /// 应用级 "Only a single ContentDialog" 异常 → 恢复对话框阻塞一切），故最多按 3 次 ESC
    /// 并返回是否关闭；调用方在未关闭时跳过后续对话框，防止异常级联。</summary>
    private static bool CloseDialogWithEscape(Window window, Func<AutomationElement?> probe, ScenarioResult scenario, string label)
    {
        var closed = false;
        for (var attempt = 0; attempt < 3 && !closed; attempt++)
        {
            try
            {
                probe()?.Focus();
            }
            catch (Exception)
            {
                // 探测元素可能是不可聚焦的标题文本；焦点保持原位，ESC 仍发给当前前台对话框。
            }

            Thread.Sleep(TimeSpan.FromMilliseconds(150));
            Keyboard.Press(VirtualKeyShort.ESC);
            closed = WaitUntil(() => probe() is null, TimeSpan.FromSeconds(3));
            Thread.Sleep(TimeSpan.FromMilliseconds(200));
        }

        scenario.Check($"{label}可经 ESC 取消（零写入）", closed, closed ? "对话框已关闭" : "对话框仍未关闭（已重试 3 次）");
        Thread.Sleep(TimeSpan.FromMilliseconds(300));
        return closed;
    }

    /// <summary>上一个对话框未关闭时跳过本对话框的打开尝试（返回 false 保持链路不健康状态）。</summary>
    private static bool GateDialogOpen(ScenarioResult scenario, string label, bool gateOpen)
    {
        if (!gateOpen)
        {
            scenario.Check($"{label}可打开", false, "上一个对话框未能关闭，跳过以避免 ContentDialog 冲突。");
        }

        return gateOpen;
    }

    private static AutomationElement? FindByName(Window window, string name) =>
        window.FindFirstDescendant(condition => condition.ByName(name));

    private static AutomationElement? WaitForName(Window window, string name, TimeSpan timeout) =>
        WaitFor(() => FindByName(window, name), timeout);

    private static bool TabMovesFocus(Window window)
    {
        var target = FindId(window, "ToolsCleanPreviewButton");
        if (target is null)
        {
            return false;
        }

        // 单次 Tab 可能落在焦点竞态里（Focus 未生效 / 下一控件名称未就绪，
        // 20261108-015024 / 020039 各命中一次）；重试 3 次，任一次移动即通过。
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                target.Focus();
                Thread.Sleep(TimeSpan.FromMilliseconds(250));
                var before = window.Automation.FocusedElement();
                Keyboard.Press(VirtualKeyShort.TAB);
                Thread.Sleep(TimeSpan.FromMilliseconds(350));
                var after = window.Automation.FocusedElement();
                if (after is not null
                    && !HasSameRuntimeId(before, after)
                    && !string.IsNullOrWhiteSpace(after.Name))
                {
                    return true;
                }
            }
            catch (Exception)
            {
                // 本轮失败（Focus / FocusedElement 竞态），下一轮重试。
            }

            Thread.Sleep(TimeSpan.FromMilliseconds(300));
        }

        return false;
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
        if (page.NavId.StartsWith("NavTools", StringComparison.Ordinal)
            && FindId(window, "NavTools")?.Patterns.ExpandCollapse.PatternOrDefault is { } toolsExpand)
        {
            try
            {
                toolsExpand.Expand();
            }
            catch (Exception)
            {
                // The parent may already be expanded or the compact pane may expose the child directly.
            }

            Thread.Sleep(TimeSpan.FromMilliseconds(100));
        }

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

    private static void ScrollPageDown(Window window, string scrollId, double percent)
    {
        var scroll = FindId(window, scrollId)?.Patterns.Scroll.PatternOrDefault;
        if (scroll is null || !scroll.VerticallyScrollable.ValueOrDefault)
        {
            return;
        }

        scroll.SetScrollPercent(-1, Math.Min(100, scroll.VerticalScrollPercent.ValueOrDefault + percent));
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
                // 页面在导航 / 重排瞬间可能短暂不可滚动；等一拍继续（200% 文本缩放下
                // 大页面重排更久，直接放弃会让页尾的卡片永远量不到尺寸——20261108-013359 实测）。
                Thread.Sleep(TimeSpan.FromMilliseconds(200));
                continue;
            }

            Thread.Sleep(TimeSpan.FromMilliseconds(80));
        }

        // 兜底：直接滚到页底再找一次（页尾探测点在 200% 文本缩放下的最后一根稻草）。
        TrySetScrollPercent(window, scrollId, 100);
        Thread.Sleep(TimeSpan.FromMilliseconds(300));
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

    private static bool IsElementVisible(AutomationElement? element)
    {
        if (element is null)
        {
            return false;
        }

        try
        {
            var bounds = element.BoundingRectangle;
            return !element.IsOffscreen && bounds.Width > 0 && bounds.Height > 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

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
        string? ScrollId = null,
        string[]? TextProbeIds = null)
    {
        public string FileName { get; } = TitleId.Replace("PageTitle", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
    }
}
