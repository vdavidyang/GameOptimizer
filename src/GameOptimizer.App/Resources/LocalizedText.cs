using System.Globalization;
using System.Resources;

namespace GameOptimizer.App;

/// <summary>
/// App-only localization boundary. The neutral resource is Chinese to preserve the existing UI,
/// English is selected by the normal UI culture, and a missing key has a deterministic key fallback.
/// Core facts and stable result codes never depend on this class.
/// </summary>
internal static class LocalizedText
{
    private static readonly ResourceManager ResourceManager =
        new("GameOptimizer.App.Resources.AppStrings", typeof(LocalizedText).Assembly);

    private static readonly CultureInfo FallbackCulture = CultureInfo.GetCultureInfo("zh-CN");

    public static string Get(string key, params object?[] arguments)
    {
        var value = TryGet(key, CultureInfo.CurrentUICulture)
            ?? TryGet(key, FallbackCulture)
            ?? key;

        return arguments.Length == 0
            ? value
            : string.Format(CultureInfo.CurrentUICulture, value, arguments);
    }

    private static string? TryGet(string key, CultureInfo culture)
    {
        try
        {
            return ResourceManager.GetString(key, culture);
        }
        catch (MissingManifestResourceException)
        {
            return null;
        }
    }
}
