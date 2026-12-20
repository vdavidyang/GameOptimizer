using System.Globalization;
using GameOptimizer.App;
using Xunit;

namespace GameOptimizer.App.Tests;

public sealed class LocalizedTextTests
{
    [Fact]
    public void ChineseResourcePreservesExistingTerminology()
    {
        using var culture = new CultureScope("zh-CN");

        Assert.Equal("关于", LocalizedText.Get("About.PageTitle"));
        Assert.Equal("版本：1.2.3", LocalizedText.Get("About.Version", "1.2.3"));
    }

    [Fact]
    public void EnglishResourceUsesTheSameKeysAndParameters()
    {
        using var culture = new CultureScope("en-US");

        Assert.Equal("About", LocalizedText.Get("About.PageTitle"));
        Assert.Equal("Version: 1.2.3", LocalizedText.Get("About.Version", "1.2.3"));
    }

    [Fact]
    public void ExplicitUpdateFailureUsesLocalizedOutcomeResource()
    {
        using var culture = new CultureScope("en-US");

        Assert.Equal(
            "Setup Authenticode signature is invalid. The current version was kept.",
            LocalizedText.Get("About.InstallResult.signature-invalid"));
    }

    [Fact]
    public void MissingCultureFallsBackToChineseAndMissingKeyFallsBackToKey()
    {
        using var culture = new CultureScope("fr-FR");

        Assert.Equal("关于", LocalizedText.Get("About.PageTitle"));
        Assert.Equal("Missing.Key", LocalizedText.Get("Missing.Key"));
    }

    private sealed class CultureScope : IDisposable
    {
        private readonly CultureInfo _oldUiCulture = CultureInfo.CurrentUICulture;
        private readonly CultureInfo _oldCulture = CultureInfo.CurrentCulture;

        public CultureScope(string name)
        {
            var culture = CultureInfo.GetCultureInfo(name);
            CultureInfo.CurrentUICulture = culture;
            CultureInfo.CurrentCulture = culture;
        }

        public void Dispose()
        {
            CultureInfo.CurrentUICulture = _oldUiCulture;
            CultureInfo.CurrentCulture = _oldCulture;
        }
    }
}
