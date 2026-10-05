using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace GameOptimizer.GuiHost;

/// <summary>
/// 壳与 PowerShell 核心脚本之间的桥：以子进程方式调用 SetAntiCheatOptimizer.ps1 的静默开关，
/// 复用已验证的 5.1 自动切换、WMI 兼容等逻辑。GUI 不内嵌 PowerShell SDK。
/// 状态查询使用 -QueryStatus 输出的单行 JSON 结构化 DTO，不解析文本标记。
/// </summary>
public sealed class PowerShellLauncher
{
    private readonly string _scriptPath;
    private readonly string _dataDir;

    public PowerShellLauncher()
    {
        // 发布后脚本与 exe 同目录；开发时 exe 在 bin 下，脚本在上级 scripts 中也被复制进来。
        var exeDir = AppContext.BaseDirectory;
        _scriptPath = Path.Combine(exeDir, "SetAntiCheatOptimizer.ps1");
        if (!File.Exists(_scriptPath))
        {
            // 兜底：从源码位置解析（未发布、直接运行场景）
            var fallback = Path.GetFullPath(Path.Combine(exeDir, @"..\..\..\scripts\SetAntiCheatOptimizer.ps1"));
            if (File.Exists(fallback)) _scriptPath = fallback;
        }

        // MSIX/只读安装场景下，games.json 与 optimizer.log 需要可写目录。
        // 统一放到 LocalAppData\GameOptimizer；首次运行把包内 games.json 复制过来，
        // 之后用户的所有游戏增删只作用于该副本（包目录只读）。通过环境变量告知 PowerShell 核心模块。
        _dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GameOptimizer");
        EnsureDataDirReady();
    }

    /// <summary>可写数据目录（LocalAppData\GameOptimizer）。</summary>
    public string DataDir => _dataDir;

    public string ScriptPath => _scriptPath;

    /// <summary>
    /// 确保可写数据目录存在，并在首次运行时把包内 games.json 复制到数据目录。
    /// 复制失败不阻断主流程（核心模块会在数据目录不可用时回退到包内只读文件）。
    /// </summary>
    private void EnsureDataDirReady()
    {
        try
        {
            if (!Directory.Exists(_dataDir))
                Directory.CreateDirectory(_dataDir);

            var target = Path.Combine(_dataDir, "games.json");
            if (!File.Exists(target))
            {
                var source = Path.Combine(AppContext.BaseDirectory, "games.json");
                if (File.Exists(source))
                    File.Copy(source, target, false);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[PowerShellLauncher] 初始化数据目录失败: {ex.Message}");
        }
    }

    /// <summary>异步运行并返回全部标准输出（用于状态查询，不阻塞 UI 线程）。</summary>
    public async Task<string> RunScriptAsync(params string[] args)
    {
        var sb = new StringBuilder();
        await RunAsync(args, s => sb.AppendLine(s));
        return sb.ToString().Trim();
    }

    /// <summary>
    /// 查询当前状态（只读）：单次调用 -QueryStatus，解析结构化 JSON DTO，
    /// 返回 AntiCheatWmi / GameAffinityWmi / PowerPlan 状态。
    /// </summary>
    public async Task<OptimizerStatus> QueryStatusAsync()
    {
        var json = await RunScriptAsync("-QueryStatus");
        var dto = ParseStatusDto(json);
        return new OptimizerStatus
        {
            AntiCheatWmiExists = dto.AntiCheatWmi,
            GameAffinityWmiExists = dto.GameAffinityWmi,
            PowerPlanExists = dto.PowerPlan?.Exists ?? false,
            PowerPlanGuid = dto.PowerPlan?.Guid
        };
    }

    /// <summary>查询指定进程是否由本工具写入过 IFEO 优先级（结构化 DTO 中的 gamePriority.on）。</summary>
    public async Task<bool> QueryGamePriorityAsync(string process)
    {
        var json = await RunScriptAsync("-QueryGamePriority", $"-CustomProcess \"{process}\"");
        var dto = ParseStatusDto(json);
        return dto.GamePriority?.On ?? false;
    }

    public async Task<int> SetGamePriorityAsync(string process, int cpu, int io, Action<string>? onOutput = null)
        => await RunAsync(new[] { "-SetCustomGamePriority", $"-CustomProcess \"{process}\"", $"-CustomCpu {cpu}", $"-CustomIo {io}" }, onOutput);

    public async Task<int> RemoveGamePriorityAsync(string process, Action<string>? onOutput = null)
        => await RunAsync(new[] { "-RemoveCustomGamePriority", $"-CustomProcess \"{process}\"" }, onOutput);

    /// <summary>解析核心模块输出的状态 DTO（单行 JSON）；解析失败抛出带原文摘要的异常。</summary>
    internal static StatusDto ParseStatusDto(string json)
    {
        try
        {
            var dto = JsonSerializer.Deserialize<StatusDto>(json);
            if (dto == null) throw new JsonException("DTO 为空");
            return dto;
        }
        catch (Exception ex)
        {
            var snippet = json.Length > 200 ? json.Substring(0, 200) + "..." : json;
            throw new InvalidOperationException($"状态 DTO 解析失败: {ex.Message}；原始输出: {snippet}", ex);
        }
    }

    /// <summary>
    /// 异步运行一个静默动作，逐行回传 stdout/stderr 到 onOutput。返回进程退出码
    /// （核心模块自 P1 起对失败返回 1，GUI 依据退出码判断成功与否）。
    /// </summary>
    public async Task<int> RunAsync(IEnumerable<string> args, Action<string>? onOutput = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = BuildArguments(args),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        // 告知 PowerShell 子进程使用可写数据目录（MSIX 等只读安装场景）
        psi.Environment["GameOptimizerDataDir"] = _dataDir;

        using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data != null) onOutput?.Invoke(e.Data);
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null) onOutput?.Invoke("[ERR] " + e.Data);
        };

        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        await proc.WaitForExitAsync();
        return proc.ExitCode;
    }

    private string BuildArguments(IEnumerable<string> args)
    {
        var sb = new StringBuilder("-NoProfile -ExecutionPolicy Bypass -File \"");
        sb.Append(_scriptPath);
        sb.Append("\"");
        foreach (var a in args)
        {
            sb.Append(' ');
            sb.Append(a);
        }
        return sb.ToString();
    }
}

/// <summary>核心模块状态 DTO（SetAntiCheatOptimizer.ps1 -QueryStatus 输出的 JSON 结构）。</summary>
internal sealed class StatusDto
{
    [JsonPropertyName("antiCheatWmi")] public bool AntiCheatWmi { get; set; }

    [JsonPropertyName("gameAffinityWmi")] public bool GameAffinityWmi { get; set; }

    [JsonPropertyName("powerPlan")] public PowerPlanDto? PowerPlan { get; set; }

    [JsonPropertyName("gamePriority")] public GamePriorityDto? GamePriority { get; set; }
}

internal sealed class PowerPlanDto
{
    [JsonPropertyName("exists")] public bool Exists { get; set; }

    [JsonPropertyName("guid")] public string? Guid { get; set; }
}

internal sealed class GamePriorityDto
{
    [JsonPropertyName("on")] public bool On { get; set; }
}

public sealed class OptimizerStatus
{
    public bool AntiCheatWmiExists { get; set; }
    public bool AntiCheatWmiQueried { get; set; }
    public bool GameAffinityWmiExists { get; set; }
    public bool PowerPlanExists { get; set; }
    public string? PowerPlanGuid { get; set; }
}
