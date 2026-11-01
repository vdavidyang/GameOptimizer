using System.Text.Encodings.Web;
using System.Text.Json;

namespace GameOptimizer.UiSmoke;

internal sealed class SmokeReport
{
    public string StartedAtUtc { get; set; } = DateTime.UtcNow.ToString("O");
    public string AppPath { get; set; } = string.Empty;
    public string AppVersion { get; set; } = string.Empty;
    public string OsVersion { get; set; } = Environment.OSVersion.VersionString;
    public int Dpi { get; set; }
    public int DpiPercent => (int)Math.Round(Dpi * 100.0 / 96.0);
    public int OriginalTextScalePercent { get; set; }
    public bool OriginalHighContrast { get; set; }
    public List<ScenarioResult> Scenarios { get; } = [];
    public List<string> Uncovered { get; } = [];
    public int FailedCheckCount => Scenarios.Sum(scenario => scenario.Checks.Count(check => !check.Passed));
    public bool Passed => Scenarios.Count > 0 && Scenarios.All(scenario => scenario.Passed);

    public void WriteTo(string path)
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        File.WriteAllText(path, JsonSerializer.Serialize(this, options));
    }
}

internal sealed class ScenarioResult
{
    public string Name { get; set; } = string.Empty;
    public string Status { get; set; } = "passed";
    public string? Error { get; set; }
    public int Dpi { get; set; }
    public int DpiPercent => (int)Math.Round(Dpi * 100.0 / 96.0);
    public int TextScalePercent { get; set; }
    public bool HighContrast { get; set; }
    public string ClientSize { get; set; } = string.Empty;
    public string NarrowClientSize { get; set; } = string.Empty;
    public List<CheckResult> Checks { get; } = [];
    public List<PageEvidence> Pages { get; } = [];
    public bool Passed => Status == "passed" && Checks.All(check => check.Passed);

    public void Check(string name, bool passed, string detail) =>
        Checks.Add(new CheckResult { Name = name, Passed = passed, Detail = detail });

    public void Crash(Exception exception)
    {
        Status = "crashed";
        Error = exception.ToString();
        Check(Name, false, exception.Message);
    }
}

internal sealed class CheckResult
{
    public string Name { get; set; } = string.Empty;
    public bool Passed { get; set; }
    public string Detail { get; set; } = string.Empty;
}

internal sealed class PageEvidence
{
    public string Page { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
    public string TitleId { get; set; } = string.Empty;
    public string TitleName { get; set; } = string.Empty;
    public string NavigationName { get; set; } = string.Empty;
    public string? Screenshot { get; set; }
    public string? ScreenshotError { get; set; }
    public List<NodeEvidence> Nodes { get; } = [];
}

internal sealed class NodeEvidence
{
    public string AutomationId { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string? ControlType { get; set; }
    public bool Enabled { get; set; }
    public bool Offscreen { get; set; }
    public bool KeyboardFocusable { get; set; }
    public bool HasKeyboardFocus { get; set; }
    public string? ToggleState { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool HorizontallyInsideClient { get; set; }
    public bool Optional { get; set; }
    public string? BoundsCheckSkipped { get; set; }
    public string? Error { get; set; }
}
