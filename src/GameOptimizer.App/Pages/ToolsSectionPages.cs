using GameOptimizer.App.ViewModels;

namespace GameOptimizer.App;

public enum ToolsPageSection
{
    Checks,
    Reports,
    Recovery,
    Cleanup,
}

public sealed class ToolsChecksPage : ToolsPage
{
    public ToolsChecksPage(ToolsViewModel viewModel)
        : base(viewModel, ToolsPageSection.Checks)
    {
    }
}

public sealed class ToolsReportsPage : ToolsPage
{
    public ToolsReportsPage(ToolsViewModel viewModel)
        : base(viewModel, ToolsPageSection.Reports)
    {
    }
}

public sealed class ToolsRecoveryPage : ToolsPage
{
    public ToolsRecoveryPage(ToolsViewModel viewModel)
        : base(viewModel, ToolsPageSection.Recovery)
    {
    }
}

public sealed class ToolsCleanupPage : ToolsPage
{
    public ToolsCleanupPage(ToolsViewModel viewModel)
        : base(viewModel, ToolsPageSection.Cleanup)
    {
    }
}
