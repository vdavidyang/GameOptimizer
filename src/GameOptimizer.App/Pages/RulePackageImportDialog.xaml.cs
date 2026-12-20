using GameOptimizer.Core.Settings;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>FEAT-49 structured rule package preview. Confirmation is the only path that calls the write use case.</summary>
public sealed partial class RulePackageImportDialog : AppDialogBase
{
    public Func<Task<string?>>? SubmitValidator { get; set; }

    public RulePackageImportDialog(RulePackagePreview preview)
    {
        InitializeComponent();
        AttachErrorText(ErrorText);
        Title = LocalizedText.Get("RulePackage.DialogTitle");
        PrimaryButtonText = preview.CanImport
            ? LocalizedText.Get("RulePackage.DialogImport")
            : LocalizedText.Get("RulePackage.DialogClose");
        CloseButtonText = preview.CanImport ? LocalizedText.Get("RulePackage.DialogCancel") : string.Empty;
        HelpText.Text = LocalizedText.Get("RulePackage.DialogInstructions");
        AutomationProperties.SetName(ChangeList, LocalizedText.Get("RulePackage.ListName"));
        SummaryText.Text = LocalizedText.Get(
            "RulePackage.DialogSummary",
            DescribeOutcome(preview.OutcomeCode),
            preview.Added.Count,
            preview.Overwritten.Count,
            preview.Deleted.Count,
            preview.Unchanged.Count,
            preview.Invalid.Count,
            preview.Duplicates.Count,
            preview.ProtectedProcesses.Count,
            preview.Unsupported.Count,
            preview.UnsafePaths.Count,
            preview.SignatureFailures.Count);
        ChangeList.ItemsSource = preview.Added
            .Concat(preview.Overwritten)
            .Concat(preview.Deleted)
            .Select(DescribeChange)
            .Concat(FormatIssues("RulePackage.Category.invalid", preview.Invalid))
            .Concat(FormatIssues("RulePackage.Category.duplicate", preview.Duplicates))
            .Concat(FormatIssues("RulePackage.Category.protected-process", preview.ProtectedProcesses))
            .Concat(FormatIssues("RulePackage.Category.unsupported", preview.Unsupported))
            .Concat(FormatIssues("RulePackage.Category.signature", preview.SignatureFailures, includeReason: true))
            .Concat(FormatIssues("RulePackage.Category.unsafe-path", preview.UnsafePaths))
            .ToList();
        PrimaryButtonClick += OnPrimaryButtonClick;
    }

    private static string DescribeChange(RulePackageEntryChange change) =>
        LocalizedText.Get(
            "RulePackage.Change",
            LocalizedText.Get($"RulePackage.ChangeType.{change.ChangeCode}"),
            LocalizedText.Get(change.Section == "games" ? "RulePackage.Section.Games" : "RulePackage.Section.AntiCheat"),
            change.Process,
            change.Name);

    private static IEnumerable<string> FormatIssues(
        string categoryKey,
        IReadOnlyList<RulePackageIssue> issues,
        bool includeReason = false) =>
        issues.Select(issue =>
        {
            var detail = includeReason && !string.IsNullOrWhiteSpace(issue.Detail)
                ? DescribeReason(issue.Detail!)
                : issue.Code;
            return LocalizedText.Get("RulePackage.Issue", LocalizedText.Get(categoryKey), issue.Target, detail);
        });

    private static string DescribeReason(string reason)
    {
        var key = $"RulePackage.Reason.{reason}";
        var text = LocalizedText.Get(key);
        return string.Equals(text, key, StringComparison.Ordinal) ? reason : text;
    }

    private static string DescribeOutcome(string outcomeCode)
    {
        var key = $"RulePackage.Outcome.{outcomeCode}";
        var text = LocalizedText.Get(key);
        return string.Equals(text, key, StringComparison.Ordinal) ? outcomeCode : text;
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (SubmitValidator is null)
        {
            return;
        }

        var deferral = args.GetDeferral();
        try
        {
            var error = await SubmitValidator();
            if (error is not null)
            {
                ShowError(error);
                args.Cancel = true;
            }
        }
        finally
        {
            deferral.Complete();
        }
    }
}
