using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Compatibility;
using GameOptimizer.Core.Diagnostics;
using Xunit;

namespace GameOptimizer.App.Tests;

public sealed class CompatibilityPanelViewModelTests
{
    [Fact]
    public async Task PreviewAndExportUseSameTextAndMaskChangeInvalidatesPreview()
    {
        using var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();

        await vm.Compatibility.PreviewCommand.ExecuteAsync(null);

        Assert.True(vm.Compatibility.HasPreview);
        var preview = vm.Compatibility.PreviewText;
        Assert.Contains("schemaVersion: 1", preview);
        Assert.Contains("reasonCode:", preview);
        var path = Path.Combine(Path.GetTempPath(), $"compatibility-{Guid.NewGuid():N}.txt");
        try
        {
            Assert.Null(await vm.Compatibility.SaveAsync(path));
            Assert.Equal(preview, File.ReadAllText(path));

            vm.MaskSensitiveInfo = true;
            Assert.False(vm.Compatibility.HasPreview);
            Assert.Equal("脱敏设置已改变，请重新预览兼容性报告", vm.Compatibility.StatusText);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
