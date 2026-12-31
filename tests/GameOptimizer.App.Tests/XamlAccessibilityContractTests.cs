using System.Xml.Linq;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// UI-02：XAML 无障碍契约（确定性，不实例化 XAML、不触碰系统）。
/// 锁定自动化可读名称 / 稳定 ID、七个主导航项与工具子导航结构、模式开关的显式名称、行内编辑 / 删除的
/// 逐项名称，以及“交互控件默认保持键盘可达”这一前提；
/// 真实渲染下的窄窗 / 高对比 / 文本缩放由交互式 UI 冒烟套件（tests/GameOptimizer.UiSmoke）覆盖。
/// </summary>
public sealed class XamlAccessibilityContractTests
{
    private static readonly XNamespace XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly HashSet<string> InteractiveElementNames = new(StringComparer.Ordinal)
    {
        "Button",
        "ToggleSwitch",
        "CheckBox",
        "ComboBox",
        "TextBox",
        "PasswordBox",
        "HyperlinkButton",
        "RadioButton",
        "NavigationViewItem",
    };

    private static readonly Dictionary<string, string> PageTitleIds = new(StringComparer.Ordinal)
    {
        ["Pages/StatusPage.xaml"] = "StatusPageTitle",
        ["Pages/AutoOptimizePage.xaml"] = "AutoPageTitle",
        ["Pages/EventsPage.xaml"] = "EventsPageTitle",
        ["Pages/GamePriorityPage.xaml"] = "PriorityPageTitle",
        ["Pages/ToolsPage.xaml"] = "ToolsPageTitle",
        ["Pages/LogPage.xaml"] = "LogPageTitle",
        ["Pages/AboutPage.xaml"] = "AboutPageTitle",
    };

    private static readonly (string Id, string Content)[] ExpectedNavigation =
    {
        ("NavStatus", "状态总览"),
        ("NavAuto", "自动优化"),
        ("NavEvents", "优化事件"),
        ("NavPriority", "游戏优先级"),
        ("NavTools", "其他工具"),
        ("NavLogs", "日志"),
        ("NavAbout", "关于"),
    };

    private static readonly (string Id, string Content)[] ExpectedToolsNavigation =
    {
        ("NavToolsChecks", "检查"),
        ("NavToolsReports", "报告"),
        ("NavToolsRecovery", "恢复"),
        ("NavToolsCleanup", "清理"),
    };

    private static readonly string[] RequiredAutomationIds =
    {
        "AppNavigation",
        "PageHost",
        "DeferredCloseBar",
        "AntiCheatToggle",
        "GameAffinityToggle",
        "PowerPlanToggle",
        "GameExitToggle",
        "GameLaunchToggle",
        "StatusRefreshButton",
        "StatusHeartbeatToggle",
        "StatusForeignPolicyToggle",
        "AutoRefreshButton",
        "EventsRefreshButton",
        "EventsDateFilter",
        "PriorityRefreshButton",
        "PriorityAddButton",
        "PriorityPresetButton",
        "PriorityWriteAllButton",
        "PriorityRestoreAllButton",
        "PriorityExportButton",
        "PriorityImportButton",
        "PriorityGamesList",
        "ProfileDeleteButton",
        "OneClickRunButton",
        "OneClickRevertButton",
        "ToolsCleanPreviewButton",
        "ToolsConfirmCleanButton",
        "ToolsGenerateReportButton",
        "ToolsSaveReportButton",
        "ToolsOpenFeedbackButton",
        "ToolsDiagnoseButton",
        "ToolsExecuteRepairButton",
        "ToolsSnapshotCreateButton",
        "ToolsSnapshotRefreshButton",
        "ToolsSnapshotIncludeForeignCheckBox",
        "ToolsSnapshotList",
        "ToolsSnapshotDetailButton",
        "ToolsSnapshotVerifyButton",
        "ToolsSnapshotPreviewButton",
        "ToolsSnapshotConfirmRestoreButton",
        "ToolsSnapshotDeleteButton",
        "ToolsSnapshotConfirmDeleteButton",
        "ToolsSnapshotDetailBox",
        "ToolsSnapshotResultBox",
        "LogRefreshButton",
        "LogSourceSelector",
        "AboutCheckUpdatesButton",
        "AboutCancelCheckButton",
        "AboutOpenReleasePageButton",
        "GameEditNameBox",
        "GameEditProcessBox",
        "GameEditCpuBox",
        "GameEditIoBox",
        // UI-03：关键说明文本探测点（冒烟断言“说明文本不得裁切 / 不得被挤成竖排”依赖这些稳定 ID）。
        "AntiCheatCardTitle",
        "GameAffinityCardTitle",
        "PowerPlanCardTitle",
        "GameExitCardTitle",
        "GameLaunchCardTitle",
        "ToolsCrossCardTitle",
        "ToolsRecoveryCardTitle",
        "ToolsRecoveryInspectButton",
        "ToolsRecoveryPauseButton",
        "ToolsRecoveryRebuildButton",
        "ToolsRecoveryResultBox",
        "ToolsCompatibilityCardTitle",
        "ToolsCompatibilityPreviewButton",
        "ToolsCompatibilitySaveButton",
        "ToolsCompatibilityStatusText",
        "ToolsCompatibilityPreviewBox",
        "ToolsSupportPackageCardTitle",
        "ToolsSupportPreviewButton",
        "ToolsSupportSaveButton",
        "ToolsSupportPreviewBox",
        "ToolsDiagnosticsCardTitle",
        "ToolsRepairCardTitle",
        "ToolsSnapshotCardTitle",
        "PrioritySettingsSummary",
        // FEAT-16：本机游戏扫描按钮与扫描结果对话框。
        "PriorityScanGamesButton",
        "GameScanExplainText",
        "GameScanToggleAllButton",
        "GameScanCandidatesList",
        // FEAT-22：优化效果摘要卡（说明文本探测点 —— 冒烟断言统计行不裁切依赖稳定 ID）。
        "EventsStatsCard",
        "EventsStatsCardTitle",
        // FEAT-24：健康提醒卡（可关闭提醒 + 跳转健康中心）。
        "StatusHealthAttentionCard",
        "StatusHealthAttentionTitle",
        "StatusHealthAttentionGoButton",
        "StatusHealthAttentionDismissButton",
        // FEAT-25：新会话通知（事件页开关 + 主窗口通知条与跳转按钮）。
        "EventsNotificationToggle",
        "EventsNotificationBar",
        "EventsNotificationBarButton",
        // FEAT-26：日志页级别 / 关键字过滤与复制筛选结果。
        "LogLevelSelector",
        "LogKeywordBox",
        "LogCopyFilteredButton",
        "LogFilterSummary",
    };

    private static readonly Lazy<IReadOnlyList<XamlFile>> XamlFiles = new(LoadXamlFiles);

    [Fact]
    public void SevenPages_ExposeTitleAutomationIds()
    {
        foreach (var (file, id) in PageTitleIds)
        {
            var document = XamlFiles.Value.Single(f => f.RelativePath == file).Document;
            Assert.Contains(document.Descendants(), element => AutomationId(element) == id);
        }
    }

    [Fact]
    public void Shell_ExposesNavigationItemsWithStableIdsAndVisibleNames()
    {
        var shell = XamlFiles.Value.Single(f => f.RelativePath == "MainWindow.xaml").Document;
        var navigation = Assert.Single(shell.Descendants(), e => e.Name.LocalName == "NavigationView");

        Assert.Equal("AppNavigation", AutomationId(navigation));
        Assert.False(string.IsNullOrWhiteSpace(navigation.Attribute("AutomationProperties.Name")?.Value));

        var menuItems = navigation.Elements().Single(e => e.Name.LocalName == "NavigationView.MenuItems");
        var items = menuItems.Elements().Where(e => e.Name.LocalName == "NavigationViewItem").ToArray();
        Assert.Equal(ExpectedNavigation.Length, items.Length);

        for (var index = 0; index < ExpectedNavigation.Length; index++)
        {
            var (id, content) = ExpectedNavigation[index];
            Assert.Equal(id, AutomationId(items[index]));
            Assert.Equal(content, items[index].Attribute("Content")?.Value);
        }

        var toolsGroup = items.Single(item => AutomationId(item) == "NavTools");
        var toolsSubmenu = toolsGroup.Elements().Single(e => e.Name.LocalName == "NavigationViewItem.MenuItems");
        var toolsItems = toolsSubmenu.Elements()
            .Where(e => e.Name.LocalName == "NavigationViewItem")
            .ToArray();
        Assert.Equal(ExpectedToolsNavigation.Length, toolsItems.Length);

        for (var index = 0; index < ExpectedToolsNavigation.Length; index++)
        {
            var (id, content) = ExpectedToolsNavigation[index];
            Assert.Equal(id, AutomationId(toolsItems[index]));
            Assert.Equal(content, toolsItems[index].Attribute("Content")?.Value);
        }
    }

    [Fact]
    public void AutomationIds_AreUniqueAndLiteralAcrossAllXaml()
    {
        var ids = XamlFiles.Value
            .SelectMany(file => file.Document.Descendants()
                .Select(element => (file.RelativePath, Id: AutomationId(element)))
                .Where(pair => pair.Id is not null))
            .ToArray();

        var duplicates = ids
            .GroupBy(pair => pair.Id!, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key}: {string.Join(", ", group.Select(pair => pair.RelativePath))}")
            .ToArray();
        Assert.Empty(duplicates);

        var malformed = ids
            .Where(pair => !pair.Id!.All(character => char.IsAsciiLetterOrDigit(character)) || !char.IsAsciiLetter(pair.Id![0]))
            .Select(pair => $"{pair.RelativePath}: {pair.Id}")
            .ToArray();
        Assert.Empty(malformed);
    }

    [Fact]
    public void RequiredAutomationIds_ArePresentExactlyOnce()
    {
        foreach (var id in RequiredAutomationIds)
        {
            var matches = XamlFiles.Value
                .SelectMany(file => file.Document.Descendants())
                .Count(element => AutomationId(element) == id);
            Assert.True(matches == 1, $"自动化 ID {id} 应恰好出现一次，实际 {matches} 次。");
        }
    }

    [Fact]
    public void InteractiveControls_DeclareAnAccessibleName()
    {
        var offenders = new List<string>();
        foreach (var file in XamlFiles.Value)
        {
            foreach (var element in file.Document.Descendants().Where(IsInteractive))
            {
                if (!HasAccessibleName(element))
                {
                    offenders.Add($"{file.RelativePath}: <{element.Name.LocalName}> {Describe(element)}");
                }
            }
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void ToggleSwitches_DeclareExplicitAccessibleNames()
    {
        var offenders = new List<string>();
        foreach (var file in XamlFiles.Value)
        {
            foreach (var toggle in file.Document.Descendants().Where(e => e.Name.LocalName == "ToggleSwitch"))
            {
                // 开关的 OnContent / OffContent 只表达“开 / 关”，不能标识被切换的项。
                if (string.IsNullOrWhiteSpace(toggle.Attribute("AutomationProperties.Name")?.Value))
                {
                    offenders.Add($"{file.RelativePath}: {Describe(toggle)}");
                }
            }
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void InteractiveControlsOutsideTemplates_HaveStableIdentifier()
    {
        var offenders = new List<string>();
        foreach (var file in XamlFiles.Value)
        {
            foreach (var element in file.Document.Descendants().Where(IsInteractive))
            {
                if (IsInsideDataTemplate(element))
                {
                    continue;
                }

                if (AutomationId(element) is null && element.Attribute(XamlNamespace + "Name") is null)
                {
                    offenders.Add($"{file.RelativePath}: <{element.Name.LocalName}> 缺少 AutomationId / x:Name");
                }
            }
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void InteractiveControls_RemainKeyboardReachableByDefault()
    {
        var offenders = new List<string>();
        foreach (var file in XamlFiles.Value)
        {
            foreach (var element in file.Document.Descendants().Where(IsInteractive))
            {
                if (IsLiteralFalse(element.Attribute("IsTabStop")?.Value)
                    || IsLiteralFalse(element.Attribute("IsEnabled")?.Value)
                    || string.Equals(element.Attribute("Visibility")?.Value, "Collapsed", StringComparison.OrdinalIgnoreCase))
                {
                    offenders.Add($"{file.RelativePath}: {Describe(element)}");
                }
            }
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void RowActions_ExposePerItemAccessibleNames()
    {
        var priority = XamlFiles.Value.Single(f => f.RelativePath == "Pages/GamePriorityPage.xaml").Document;
        var rowToggle = Assert.Single(priority.Descendants(), e =>
            e.Name.LocalName == "ToggleSwitch"
            && IsInsideDataTemplate(e)
            && e.Attribute("AutomationProperties.Name")?.Value.Contains("ToggleAutomationName", StringComparison.Ordinal) == true);
        Assert.Contains("x:Bind", rowToggle.Attribute("AutomationProperties.Name")!.Value, StringComparison.Ordinal);

        var rowButtons = priority.Descendants()
            .Where(e => e.Name.LocalName == "Button" && IsInsideDataTemplate(e))
            .Select(e => e.Attribute("AutomationProperties.Name")?.Value ?? string.Empty)
            .ToArray();
        Assert.Contains(rowButtons, value => value.Contains("EditAutomationName", StringComparison.Ordinal));
        Assert.Contains(rowButtons, value => value.Contains("DeleteAutomationName", StringComparison.Ordinal));

        var tools = XamlFiles.Value.Single(f => f.RelativePath == "Pages/ToolsPage.xaml").Document;
        var repairCheckBox = Assert.Single(tools.Descendants(), e =>
            e.Name.LocalName == "CheckBox"
            && IsInsideDataTemplate(e)
            && e.Attribute("AutomationProperties.Name")?.Value.Contains("SelectionAutomationName", StringComparison.Ordinal) == true);
        Assert.Contains("x:Bind", repairCheckBox.Attribute("AutomationProperties.Name")!.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void StatusAndDialogDetails_WrapWithoutTrimming()
    {
        var status = XamlFiles.Value.Single(file => file.RelativePath == "Pages/StatusPage.xaml").Document;
        var statusItems = Assert.Single(status.Descendants(), element => AutomationId(element) == "StatusItemsList");
        var statusCards = statusItems.Descendants().Where(element => element.Name.LocalName == "ContentControl").ToArray();
        Assert.Equal(6, statusCards.Length);
        Assert.All(statusCards, element => Assert.Equal("Stretch", element.Attribute("HorizontalContentAlignment")?.Value));

        var statusTemplate = Assert.Single(status.Descendants(), element =>
            element.Name.LocalName == "DataTemplate"
            && element.Attribute(XamlNamespace + "Key")?.Value == "StatusItemCardTemplate");
        AssertTextBlocksWrap(statusTemplate);

        var appRoot = Path.Combine(FindRepositoryRoot(), "src", "GameOptimizer.App");
        var app = XDocument.Load(Path.Combine(appRoot, "App.xaml"));
        var candidateTemplate = Assert.Single(app.Descendants(), element =>
            element.Name.LocalName == "DataTemplate"
            && element.Attribute(XamlNamespace + "Key")?.Value == "GameCandidateItemTemplate");
        AssertTextBlocksWrap(candidateTemplate);

        var candidateTemplateUses = XamlFiles.Value
            .SelectMany(file => file.Document.Descendants())
            .Count(element => element.Attribute("ItemTemplate")?.Value == "{StaticResource GameCandidateItemTemplate}");
        Assert.Equal(3, candidateTemplateUses);

        var import = XamlFiles.Value.Single(file => file.RelativePath == "Pages/SettingsImportDialog.xaml").Document;
        var importTemplate = Assert.Single(import.Descendants(), element =>
            element.Name.LocalName == "DataTemplate"
            && element.Attribute(XamlNamespace + "DataType")?.Value == "local:SettingsImportDiffItem");
        AssertTextBlocksWrap(importTemplate);
    }

    private static bool IsInteractive(XElement element) => InteractiveElementNames.Contains(element.Name.LocalName);

    private static void AssertTextBlocksWrap(XElement template)
    {
        var textBlocks = template.Descendants().Where(element => element.Name.LocalName == "TextBlock").ToArray();
        Assert.NotEmpty(textBlocks);
        Assert.All(textBlocks, element =>
        {
            Assert.Equal("Wrap", element.Attribute("TextWrapping")?.Value);
            Assert.Null(element.Attribute("TextTrimming"));
        });
    }

    private static bool IsInsideDataTemplate(XElement element) =>
        element.Ancestors().Any(ancestor => ancestor.Name.LocalName == "DataTemplate");

    private static bool HasAccessibleName(XElement element) =>
        !string.IsNullOrWhiteSpace(element.Attribute("AutomationProperties.Name")?.Value)
        || !string.IsNullOrWhiteSpace(element.Attribute("Content")?.Value)
        || !string.IsNullOrWhiteSpace(element.Attribute("Header")?.Value);

    private static bool IsLiteralFalse(string? value) =>
        string.Equals(value, "False", StringComparison.OrdinalIgnoreCase);

    private static string? AutomationId(XElement element) =>
        element.Attribute("AutomationProperties.AutomationId")?.Value.Trim();

    private static string Describe(XElement element)
    {
        var id = AutomationId(element);
        if (!string.IsNullOrEmpty(id))
        {
            return $"AutomationId={id}";
        }

        var name = element.Attribute(XamlNamespace + "Name")?.Value;
        return string.IsNullOrEmpty(name) ? "(无标识)" : $"x:Name={name}";
    }

    private static IReadOnlyList<XamlFile> LoadXamlFiles()
    {
        var appRoot = Path.Combine(FindRepositoryRoot(), "src", "GameOptimizer.App");
        var paths = new List<string> { Path.Combine(appRoot, "MainWindow.xaml") };
        paths.AddRange(Directory.EnumerateFiles(Path.Combine(appRoot, "Pages"), "*.xaml")
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase));

        return paths
            .Select(path => new XamlFile(
                Path.GetRelativePath(appRoot, path).Replace('\\', '/'),
                XDocument.Load(path)))
            .ToArray();
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GameOptimizer.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("找不到仓库根目录（GameOptimizer.slnx）。");
    }

    private sealed record XamlFile(string RelativePath, XDocument Document);
}
