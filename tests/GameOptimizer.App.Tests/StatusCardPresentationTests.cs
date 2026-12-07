using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.App.Tests;

public sealed class StatusCardPresentationTests
{
    [Fact]
    public void WmiMapping_PreservesUnknownAndCompletenessStates()
    {
        var failed = new WmiSubscriptionState
        {
            FilterName = "filter",
            ConsumerName = "consumer",
            QuerySucceeded = false,
            Error = "拒绝访问",
        };
        var partial = new WmiSubscriptionState
        {
            FilterName = "filter",
            ConsumerName = "consumer",
            FilterExists = true,
        };
        var complete = new WmiSubscriptionState
        {
            FilterName = "filter",
            ConsumerName = "consumer",
            FilterExists = true,
            ConsumerExists = true,
            BindingExists = true,
        };

        Assert.Equal("Error", StatusCardPresentation.WmiLevel(failed));
        Assert.Equal("查询失败", StatusCardPresentation.WmiText(failed));
        Assert.Equal("拒绝访问", StatusCardPresentation.WmiDetail(failed));
        Assert.Equal("Caution", StatusCardPresentation.WmiLevel(partial));
        Assert.Equal("未开启", StatusCardPresentation.WmiText(partial));
        Assert.Equal("Normal", StatusCardPresentation.WmiLevel(complete));
        Assert.Equal("已开启", StatusCardPresentation.WmiText(complete));
        Assert.Empty(StatusCardPresentation.WmiDetail(complete));
    }

    [Fact]
    public void GameMapping_SeparatesForeignAndOwnedIfeoValues()
    {
        var game = new GameDefinition { Name = "游戏", Process = "game.exe" };

        var owned = StatusCardPresentation.BuildGameListItem(game,
            [new GamePriorityStatus { Process = "game.exe", Ownership = IfeoPriorityOwnership.Owned }]);
        var foreign = StatusCardPresentation.BuildGameListItem(game,
            [new GamePriorityStatus { Process = "game.exe", Ownership = IfeoPriorityOwnership.Foreign }]);

        Assert.Equal("已写入", owned.PriorityText);
        Assert.Equal("Normal", owned.PriorityLevel);
        Assert.Equal("外部写入", foreign.PriorityText);
        Assert.Equal("Caution", foreign.PriorityLevel);
    }
}
