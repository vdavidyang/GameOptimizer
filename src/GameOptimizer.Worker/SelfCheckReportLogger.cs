using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Worker;

/// <summary>
/// 诊断报告 → <c>worker.log</c> 的渲染器（FEAT-04；MAINT-04 从 <see cref="CommandRouter"/> 外提）：
/// 消费纯结构化的 <see cref="DiagnosticsReport"/>，只负责分节日志行与级别，不做任何查询或系统访问；
/// Worker.Tests 可直接注入报告断言日志行，不必再经由命令路由。
/// selfcheck 是诊断不是修复：报告产出即成功（退出码 0），分节失败只在日志里如实留痕，不翻转退出码；
/// 分节查询失败按 Error 留痕，订阅三要素缺失 / ACL 未加固按 Warning 留痕，其余按 Information。
/// </summary>
internal sealed class SelfCheckReportLogger
{
    private readonly ILogger _logger;

    public SelfCheckReportLogger(ILogger logger) => _logger = logger;

    /// <summary>把诊断报告逐节写入日志（自检命令与报告渲染的唯一入口）。</summary>
    public void Log(DiagnosticsReport report)
    {
        _logger.LogInformation("selfcheck[版本]：{Version}", report.Version);

        if (report.System is { QuerySucceeded: true, Value: { } system })
        {
            _logger.LogInformation("selfcheck[系统能力]：逻辑处理器 {Count}，反作弊末核绑定 {BindingSupport}",
                system.LogicalProcessorCount,
                system.Exceeds64LogicalProcessors ? "不支持（超过 64 逻辑处理器）" : "支持");
        }
        else
        {
            _logger.LogError("selfcheck[系统能力]：查询失败：{Error}", report.System.Error);
        }

        LogPowerSupply(report.PowerSupply);
        LogProcessorTopology(report.ProcessorTopology);

        LogWmiSection("反作弊订阅", report.AntiCheatWmi);
        LogWmiSection("相关性订阅", report.GameAffinityWmi);
        // FEAT-27：四条订阅统一进 selfcheck —— opt-in 订阅未开启（Absent）是正常态，Information 留痕不告警。
        LogWmiSection("退出还原订阅", report.GameExitWmi, optional: true);
        LogWmiSection("启动激活订阅", report.GameLaunchWmi, optional: true);

        if (report.PowerPlan.QuerySucceeded)
        {
            _logger.LogInformation("selfcheck[电源计划]：{State}",
                report.PowerPlan.Exists
                    ? (report.PowerPlan.IsActive == true ? "已创建并激活" : "已创建（未激活）")
                    : "未创建");

            // PWR-01 / FEAT-07 冲突检测：同名不同 GUID 的外部方案只报告 —— 不改名、不接管、不删除。
            if (!report.PowerPlan.Exists && report.PowerPlan.ForeignSameNameGuid is { } foreignSameName)
            {
                _logger.LogWarning("selfcheck[电源计划]：存在同名但 GUID 不同的外部方案（{Guid}），不属于本工具",
                    foreignSameName);
            }
        }
        else
        {
            _logger.LogError("selfcheck[电源计划]：查询失败：{Error}", report.PowerPlan.Error);
        }

        if (report.IfeoBackups is { QuerySucceeded: true, Value: { } backupNames })
        {
            if (backupNames.Count == 0)
            {
                _logger.LogInformation("selfcheck[IFEO 备份]：无备份记录");
            }
            else
            {
                _logger.LogInformation("selfcheck[IFEO 备份]：{Count} 个进程（{Names}）",
                    backupNames.Count, string.Join("、", backupNames));
            }
        }
        else
        {
            _logger.LogError("selfcheck[IFEO 备份]：查询失败：{Error}", report.IfeoBackups.Error);
        }

        LogIfeoOwnership(report.IfeoOwnership);

        if (report.Worker is { QuerySucceeded: true, Value: { } worker })
        {
            _logger.LogInformation("selfcheck[Worker]：{State}（{Path}）",
                worker.Exists ? "存在" : "缺失", worker.ExePath ?? "（无法确定路径）");
        }
        else
        {
            _logger.LogError("selfcheck[Worker]：查询失败：{Error}", report.Worker.Error);
        }

        if (report.DataDirectoryAcl.QuerySucceeded)
        {
            if (!report.DataDirectoryAcl.DirectoryExists)
            {
                _logger.LogWarning("selfcheck[数据目录 ACL]：目录不存在：{DataDir}", report.DataDirectory);
            }
            else
            {
                if (report.DataDirectoryAcl.DirectoryHardened)
                {
                    _logger.LogInformation("selfcheck[数据目录 ACL]：已加固（SYSTEM / Administrators 完全控制，Users 只读，继承已关闭）");
                }
                else if (!report.DataDirectoryAcl.InheritanceDisabled
                    || !report.DataDirectoryAcl.SystemFullControl
                    || !report.DataDirectoryAcl.AdministratorsFullControl
                    || !report.DataDirectoryAcl.UsersReadOnly)
                {
                    _logger.LogWarning(
                        "selfcheck[数据目录 ACL]：未加固：继承{Inheritance}，SYSTEM 完全控制={System}，Administrators 完全控制={Admins}，Users 只读={Users}",
                        report.DataDirectoryAcl.InheritanceDisabled ? "已关闭" : "未关闭",
                        report.DataDirectoryAcl.SystemFullControl,
                        report.DataDirectoryAcl.AdministratorsFullControl,
                        report.DataDirectoryAcl.UsersReadOnly);
                }

                // ACL-01：基线之外的授权项与关键文件的 ACL 都要单独留痕 —— 只报"四个布尔"无法
                // 说明"后来加的 Everyone 写 ACE"或"games.json 被设了独立 ACL"。
                if (report.DataDirectoryAcl.UnexpectedGrants.Count > 0)
                {
                    _logger.LogWarning("selfcheck[数据目录 ACL]：基线之外的授权：{Grants}",
                        string.Join("；", report.DataDirectoryAcl.UnexpectedGrants));
                }

                if (report.DataDirectoryAcl.GamesJson is { Exists: true } gamesJson)
                {
                    if (!gamesJson.Hardened)
                    {
                        _logger.LogWarning("selfcheck[数据目录 ACL]：games.json 文件 ACL 漂移：{Reason}",
                            gamesJson.InheritsFromDirectory
                                ? "显式授权：" + string.Join("；", gamesJson.UnexpectedGrants)
                                : "未继承数据目录");
                    }
                }
                else if (!report.DataDirectoryAcl.GamesJson.QuerySucceeded)
                {
                    _logger.LogError("selfcheck[数据目录 ACL]：games.json 查询失败：{Error}",
                        report.DataDirectoryAcl.GamesJson.Error);
                }
            }
        }
        else
        {
            _logger.LogError("selfcheck[数据目录 ACL]：查询失败：{Error}", report.DataDirectoryAcl.Error);
        }

        if (report.Settings is { QuerySucceeded: true, Value: { } settings })
        {
            _logger.LogInformation("selfcheck[配置]：来源 {Source}（游戏 {Games} 项，反作弊 {AntiCheat} 项）",
                settings.Source switch
                {
                    SettingsSource.File => "games.json",
                    SettingsSource.LastKnownGood => "上次读取成功的配置",
                    _ => "内置默认",
                },
                settings.GameCount, settings.AntiCheatCount);
            _logger.LogInformation("selfcheck[配置]：code={ReasonCode}", settings.ReasonCode);

            if (!settings.Outcome.CanApplyToSystem())
            {
                _logger.LogWarning(
                    "selfcheck[配置]：{Outcome}，自动优化已暂停（未按配置执行任何系统写入）",
                    settings.Outcome.Describe());
                _logger.LogWarning("selfcheck[配置]：code={ReasonCode}", settings.ReasonCode);
            }

            if (settings.FallbackReason is not null)
            {
                _logger.LogWarning("selfcheck[配置]：回退原因：{Reason}", settings.FallbackReason);
            }

            foreach (var warning in settings.Warnings)
            {
                _logger.LogWarning("selfcheck[配置]：警告：{Warning}", warning);
            }
        }
        else
        {
            _logger.LogError("selfcheck[配置]：查询失败：{Error}", report.Settings.Error);
        }

        LogSystemHealth(report.SystemHealth);
    }

    /// <summary>
    /// 系统体检分节（FEAT-29）：逐项留痕，与工具页卡片同一份结构化结论。关注项（Attention）按
    /// Warning 留痕，其余（正常 / 无法确认 / 不支持）按 Information —— "无法确认"不是问题，只是
    /// 需要人工核对的呈现状态；整节查询失败按 Error 留痕。
    /// </summary>
    private void LogSystemHealth(DiagnosticsSection<SystemHealthReport> section)
    {
        if (section is not { QuerySucceeded: true, Value: { } health })
        {
            _logger.LogError("selfcheck[系统体检]：查询失败：{Error}", section.Error);
            return;
        }

        foreach (var item in health.Items)
        {
            var detail = item.Detail is null ? string.Empty : $"：{item.Detail}";
            _logger.Log(
                item.State == SystemHealthCheckState.Attention ? LogLevel.Warning : LogLevel.Information,
                "selfcheck[系统体检]：{Name}：{State}{Detail}",
                DescribeHealthCheckName(item.Id),
                item.State switch
                {
                    SystemHealthCheckState.Ok => "正常",
                    SystemHealthCheckState.Attention => "建议关注",
                    SystemHealthCheckState.NotSupported => "不支持",
                    _ => "无法确认",
                },
                detail);
        }
    }

    /// <summary>体检检查项名称（呈现层映射；Core 只给稳定 ID）。</summary>
    private static string DescribeHealthCheckName(string id) => id switch
    {
        SystemHealthCheckIds.GameMode => "游戏模式",
        SystemHealthCheckIds.GameBarBackgroundRecording => "Game Bar 后台录制",
        SystemHealthCheckIds.HardwareAcceleratedGpuScheduling => "硬件加速 GPU 计划",
        SystemHealthCheckIds.VirtualizationBasedSecurity => "虚拟化安全 / 内存完整性",
        SystemHealthCheckIds.PendingReboot => "待重启的更新",
        SystemHealthCheckIds.DefenderRealTimeProtection => "Defender 实时防护",
        SystemHealthCheckIds.DefenderExclusions => "Defender 扫描排除项",
        SystemHealthCheckIds.PowerPlanDuplicateNames => "同名电源方案",
        SystemHealthCheckIds.HybridTopology => "处理器拓扑",
        _ => id,
    };

    /// <summary>
    /// 供电状态分节（PWR-04）：交流 / 电池 / 未知与游戏方案当前生效的电源列。电池供电与未知按 Warning 留痕
    /// （前者说明设置了降级，后者说明无法确认生效列）；查询失败按 Error 留痕。
    /// </summary>
    private void LogPowerSupply(DiagnosticsSection<PowerSupplyStatus> section)
    {
        if (section is not { QuerySucceeded: true, Value: { } supply })
        {
            _logger.LogError("selfcheck[供电状态]：查询失败：{Error}", section.Error);
            return;
        }

        var state = supply.State switch
        {
            PowerSupplyState.Ac => "交流电供电",
            PowerSupplyState.Battery => "电池供电",
            _ => "未知（系统未报告交流 / 电池状态）",
        };
        var battery = !supply.BatteryInfoKnown
            ? "电池信息未知"
            : supply.HasBattery
                ? supply.BatteryPercent is { } percent ? $"电池 {percent}%" : "电池电量未知"
                : "未检测到电池";
        var column = supply.State switch
        {
            PowerSupplyState.Ac => "游戏电源计划按交流（AC）列生效",
            PowerSupplyState.Battery =>
                $"游戏电源计划按电池（DC）列生效（{GamePowerPlanSettings.ReducedOnBattery.Count} 项降级为 Windows 平衡（Balanced）的电池默认值）",
            _ => "无法确认当前生效的电源列",
        };

        var level = supply.State == PowerSupplyState.Ac ? LogLevel.Information : LogLevel.Warning;
        _logger.Log(level, "selfcheck[供电状态]：{State}，{Battery}，{Column}", state, battery, column);
    }

    /// <summary>
    /// 核心拓扑分节（PWR-04 呈现，FEAT-15 选核）：P/E 核、处理器组与当前进程相关性。超过 64
    /// 逻辑处理器与混合架构都按 Warning 留痕 —— 前者确认 SYS-01 保守拒绝仍生效，后者提示可显式
    /// 选择混合架构感知策略；默认规则不查询拓扑，也不改变任何核心选择行为。
    /// </summary>
    private void LogProcessorTopology(DiagnosticsSection<ProcessorTopology> section)
    {
        if (section is not { QuerySucceeded: true, Value: { } topology })
        {
            _logger.LogError("selfcheck[核心拓扑]：查询失败：{Error}", section.Error);
            return;
        }

        if (topology.PhysicalCoreCount <= 0)
        {
            _logger.LogWarning("selfcheck[核心拓扑]：未知（系统未返回物理核心信息）");
            return;
        }

        var architecture = topology.IsHybrid
            ? $"混合架构（性能核 {topology.PerformanceCoreCount} / 能效核 {topology.EfficiencyCoreCount}，EfficiencyClass {string.Join(" / ", topology.EfficiencyClasses)}）"
            : "非混合架构";
        var affinity = topology.CurrentAffinityKnown
            ? $"当前进程相关性 0x{topology.CurrentProcessAffinityMask:X}"
            : "当前进程相关性未知";
        var line = $"{architecture}，物理核心 {topology.PhysicalCoreCount}，逻辑处理器 {topology.LogicalProcessorCount}，"
            + $"处理器组 {topology.ProcessorGroupCount}，{affinity}，CCD 未知（无公开查询接口）";

        if (topology.LogicalProcessorCount > 64)
        {
            _logger.LogWarning(
                "selfcheck[核心拓扑]：{Topology}；超过 64 逻辑处理器，反作弊末核绑定保守拒绝（SYS-01）", line);
        }
        else if (topology.IsHybrid)
        {
            _logger.LogWarning(
                "selfcheck[核心拓扑]：{Topology}；可显式选择混合架构感知策略（FEAT-15），默认仍为现行末核绑定与清 bit 0 规则", line);
        }
        else
        {
            _logger.LogInformation("selfcheck[核心拓扑]：{Topology}", line);
        }
    }

    /// <summary>
    /// 单个订阅分节。<paramref name="optional"/>（FEAT-27，opt-in 订阅传真）：三要素全无（Absent）
    /// 是"未开启"的正常态，按 Information 留痕 —— 不按缺失告警（两条创建订阅缺失才是断链告警）。
    /// </summary>
    private void LogWmiSection(string section, WmiSubscriptionState state, bool optional = false)
    {
        if (!state.QuerySucceeded)
        {
            _logger.LogError("selfcheck[{Section}]：查询失败：{Error}", section, state.Error);
        }
        else if (state.ContentCompleteness == WmiSubscriptionCompleteness.Foreign)
        {
            // FEAT-07 冲突检测：三要素齐全但内容不是当前配置写入的（同名订阅 / 旧版本残留 /
            // 回调指向非当前 Worker）。现网 WQL 与回调命令行原样留痕便于定位（WQL 是多行文本，
            // 拍平换行保持日志单行可检索）；冲突只报告，收敛由启动核对按既有语义执行。
            _logger.LogWarning(
                "selfcheck[{Section}]：三要素齐全，但内容不是当前配置写入的（同名订阅 / 旧版本残留 / 回调指向其他程序）：WQL={Query}，回调={CommandLine}",
                section, FlattenLogText(state.FilterQuery), FlattenLogText(state.ConsumerCommandLine));
        }
        else if (state.IsComplete)
        {
            _logger.LogInformation("selfcheck[{Section}]：filter / consumer / binding 三要素齐全", section);
        }
        else if (optional && state.Completeness == WmiSubscriptionCompleteness.Absent)
        {
            _logger.LogInformation("selfcheck[{Section}]：未开启（三要素均不存在，属正常状态）", section);
        }
        else
        {
            _logger.LogWarning("selfcheck[{Section}]：三要素缺失：filter={Filter}，consumer={Consumer}，binding={Binding}",
                section, state.FilterExists, state.ConsumerExists, state.BindingExists);
        }
    }

    /// <summary>日志留痕用：把多行内容（WQL 查询文本）拍平为单行，保证日志行可检索。</summary>
    private static string? FlattenLogText(string? text) =>
        string.IsNullOrEmpty(text) ? text : text.Replace("\r", string.Empty).Replace("\n", " ");

    /// <summary>
    /// IFEO 归属分节（FEAT-07 冲突检测）：配置内游戏进程逐项按 IFEO-01 归类，
    /// 外部值与漂移按 Warning 留痕 —— 只报告，不接管、不删除（恢复路径的 NotOwned 语义不变）。
    /// </summary>
    private void LogIfeoOwnership(DiagnosticsSection<IfeoOwnershipDiagnostics> section)
    {
        if (section is not { QuerySucceeded: true, Value: { } ownership })
        {
            _logger.LogError("selfcheck[IFEO 归属]：查询失败：{Error}", section.Error);
            return;
        }

        if (!ownership.ConfigUsable)
        {
            _logger.LogWarning("selfcheck[IFEO 归属]：配置不可读，未按当前配置逐项归类");
            return;
        }

        if (ownership.Priorities.Count == 0)
        {
            _logger.LogInformation("selfcheck[IFEO 归属]：配置中没有游戏条目");
            return;
        }

        var owned = ownership.Priorities.Count(p => p.Ownership == IfeoPriorityOwnership.Owned);
        var missing = ownership.Priorities.Count(p => p.Ownership == IfeoPriorityOwnership.Missing);
        _logger.LogInformation("selfcheck[IFEO 归属]：已按当前配置归类 {Count} 项：已写入 {Owned} 项，未写入 {Missing} 项",
            ownership.Priorities.Count, owned, missing);

        foreach (var priority in ownership.Priorities)
        {
            if (!priority.QuerySucceeded)
            {
                _logger.LogWarning("selfcheck[IFEO 归属]：{Process}：查询失败：{Error}", priority.Process, priority.Error);
            }
            else if (priority.Ownership == IfeoPriorityOwnership.Foreign)
            {
                _logger.LogWarning("selfcheck[IFEO 归属]：{Process}：外部写入（非本工具）", priority.Process);
            }
            else if (priority.Ownership == IfeoPriorityOwnership.Drift)
            {
                _logger.LogWarning("selfcheck[IFEO 归属]：{Process}：已写入 IFEO（与当前配置不一致）", priority.Process);
            }
        }
    }
}
