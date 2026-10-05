using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace GameOptimizer.GuiHost;

/// <summary>
/// 壳与 PowerShell 核心脚本之间的桥：以子进程方式调用 SetAntiCheatOptimizer.ps1 的静默开关，
/// 复用已验证的 5.1 自动切换、WMI 兼容等逻辑。GUI 不内嵌 PowerShell SDK。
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

    public async Task<bool> QueryAntiCheatWmiAsync()
        => (await RunScriptAsync("-QueryAntiCheatWmi")).StartsWith("OK", StringComparison.OrdinalIgnoreCase);

    public async Task<bool> QueryGameAffinityWmiAsync()
        => (await RunScriptAsync("-QueryGameAffinityWmi")).StartsWith("OK", StringComparison.OrdinalIgnoreCase);

    public async Task<(bool exists, string? guid)> QueryPowerPlanAsync()
    {
        var o = await RunScriptAsync("-QueryPowerPlan");
        if (o.StartsWith("OK|", StringComparison.OrdinalIgnoreCase))
            return (true, o.Substring(3).Trim());
        return (false, null);
    }

    public async Task<bool> QueryGamePriorityAsync(string process)
    {
        var o = await RunScriptAsync("-QueryGamePriority", $"-CustomProcess \"{process}\"");
        return o.IndexOf("ON", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    public async Task<int> SetGamePriorityAsync(string process, int cpu, int io, Action<string>? onOutput = null)
        => await RunAsync(new[] { "-SetCustomGamePriority", $"-CustomProcess \"{process}\"", $"-CustomCpu {cpu}", $"-CustomIo {io}" }, onOutput);

    public async Task<int> RemoveGamePriorityAsync(string process, Action<string>? onOutput = null)
        => await RunAsync(new[] { "-RemoveCustomGamePriority", $"-CustomProcess \"{process}\"" }, onOutput);

    /// <summary>
    /// 异步运行一个静默动作，逐行回传 stdout/stderr 到 onOutput。返回进程退出码。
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
        var stdoutTask = Task.CompletedTask;
        var stderrTask = Task.CompletedTask;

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

    /// <summary>
    /// 查询当前状态（只读）：返回 AntiCheatWmi / GameAffinityWmi / PowerPlanGuid。
    /// </summary>
    public async Task<OptimizerStatus> QueryStatusAsync()
    {
        var status = new OptimizerStatus();
        status.AntiCheatWmiExists = await QueryAntiCheatWmiAsync();
        status.GameAffinityWmiExists = await QueryGameAffinityWmiAsync();
        var pp = await QueryPowerPlanAsync();
        status.PowerPlanExists = pp.exists;
        status.PowerPlanGuid = pp.guid;
        return status;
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

public sealed class OptimizerStatus
{
    public bool AntiCheatWmiExists { get; set; }
    public bool AntiCheatWmiQueried { get; set; }
    public bool GameAffinityWmiExists { get; set; }
    public bool PowerPlanExists { get; set; }
    public string? PowerPlanGuid { get; set; }
}
