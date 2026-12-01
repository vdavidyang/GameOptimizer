using System.Text;
using GameOptimizer.Core.Backup;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 页面与诊断报告共享的呈现文本（MAINT-02）：同一事实只保留一份格式化实现，
/// 逐页差异（如汇总前缀文案）由调用方作为参数给出。
/// </summary>
internal static class ViewModelText
{
    /// <summary>
    /// WMI 订阅结构详情（诊断报告使用）：三要素齐全 / 缺失清单 / 查询失败原因。内容归类（FEAT-07）优先于结构口径：
    /// 报告分节携带 <c>ContentCompleteness</c> 时按它呈现（Foreign = 同名订阅、旧版本残留或
    /// 回调指向其他程序）。
    /// </summary>
    public static string WmiSubscriptionDetail(WmiSubscriptionState state)
    {
        if (!state.QuerySucceeded)
        {
            // 状态契约保证查询失败时 Error 非空，回退文本与状态页该卡片的"查询失败"标签一致。
            return state.Error ?? "查询失败";
        }

        return state.ContentCompleteness switch
        {
            WmiSubscriptionCompleteness.Foreign =>
                "三要素齐全，但内容不是当前配置写入的（可能为同名订阅、旧版本残留或回调指向其他程序）",
            WmiSubscriptionCompleteness.Complete => "filter / consumer / binding 三要素齐全，内容与当前配置一致",
            _ => state.IsComplete
                ? "filter / consumer / binding 三要素齐全"
                : $"三要素缺失：{state.DescribeParts()}",
        };
    }

    /// <summary>设置来源汇总：来源与条目数，附"配置不可读"提示、回退原因与解析警告条数。
    /// <paramref name="sourceLabel"/> 为各页前缀文案。</summary>
    public static string SettingsSummary(OptimizerStatus status, string sourceLabel)
    {
        var source = status.SettingsSource switch
        {
            SettingsSource.File => "games.json",
            SettingsSource.LastKnownGood => "上次读取成功的配置",
            _ => "内置默认",
        };
        var text = $"{sourceLabel}：{source} · {status.GameListCount} 项";
        if (!status.SettingsOutcome.CanApplyToSystem())
        {
            text += "；配置不可读，自动优化已暂停";
        }

        // Missing 是正常的"尚未创建配置"，来源已写明内置默认，不再重复解释回退原因。
        if (status.SettingsOutcome != SettingsLoadOutcome.Missing
            && !string.IsNullOrEmpty(status.SettingsFallbackReason))
        {
            text += $"；{status.SettingsFallbackReason}";
        }

        if (status.SettingsWarnings.Count > 0)
        {
            text += $"；{status.SettingsWarnings.Count} 条解析警告";
        }

        return text;
    }

    /// <summary>
    /// CFG-01 / CFG-02：配置门禁拒绝系统写入时的页面提示。与状态页来源行的
    /// "配置不可读，自动优化已暂停"同口径；结局与回退原因如实展示，不猜原因。
    /// </summary>
    public static string ConfigGatePaused(SettingsLoadOutcome outcome, string? fallbackReason)
    {
        var detail = string.IsNullOrWhiteSpace(fallbackReason) ? outcome.Describe() : fallbackReason;
        return $"配置不可读，自动优化已暂停：{detail}";
    }

    /// <summary>批量条目失败摘要："目标：消息"以"；"连接；无失败条目时为空字符串。</summary>
    public static string FailureDetails(IReadOnlyList<OperationItemResult> items) =>
        string.Join("；", items.Where(i => i.Status.IsFailure()).Select(i => $"{i.Target}：{i.Message}"));

    /// <summary>
    /// UI-06：配置不可读（Corrupt / Transient）时拒绝导出的提示 —— 此时界面列表只是内置默认的
    /// 展示兜底（CFG-01），导出它会把默认列表伪装成用户保存的配置并可能被分享出去。
    /// 导出禁令只作用于呈现面：导出文件格式与 CFG-01 门禁语义不变。
    /// </summary>
    public static string ExportBlocked(SettingsLoadResult load)
    {
        var reason = string.IsNullOrWhiteSpace(load.FallbackReason) ? load.Outcome.Describe() : load.FallbackReason;
        return $"已取消导出：配置不可读（{reason}），当前列表只是内置默认值，不代表本机配置；请修复 games.json（或从 .Invalid-*.bak 备份恢复）后重试";
    }

    /// <summary>UI-06：导出预览在页面提示条上的摘要；内置默认列表时附带来源警示。</summary>
    public static string ExportPreviewMessage(SettingsExportContent content)
    {
        var text = $"导出预览已生成：游戏 {content.GamesExported} 项，反作弊 {content.AntiCheatExported} 项（尚未写入文件）";
        return content.Source == SettingsSource.Defaults
            ? $"{text}；当前没有机器级配置文件，以上为内置默认列表"
            : text;
    }

    /// <summary>UI-06：导出成功（已写入用户选定路径）的提示条文本。</summary>
    public static string ExportWritten(SettingsExportContent content, string targetPath) =>
        $"配置已导出：{targetPath}（游戏 {content.GamesExported} 项，反作弊 {content.AntiCheatExported} 项）";

    /// <summary>
    /// UI-06：导出预览对话框的来源警示（显著标识"不是已保存的配置"）；文件来源返回空字符串，
    /// 由对话框隐藏警示文本。
    /// </summary>
    public static string ExportSourceWarning(SettingsSource source) => source switch
    {
        SettingsSource.Defaults => "当前没有机器级配置文件（games.json）：以上内容为内置默认列表，不是已保存的本机配置，请确认后再分享。",
        SettingsSource.LastKnownGood => "当前配置不可读：以上内容来自本进程上次读取成功的配置（只读兜底），不是文件当前内容。",
        _ => string.Empty,
    };

    /// <summary>
    /// 电源计划的附加说明（PWR-01）：本工具方案被改名 / 存在同名但 GUID 不同的外部方案。
    /// 识别按固定 GUID，这里只负责让"看起来像却不是本工具的方案"与"被改名的本工具方案"在界面上说清楚；
    /// 无附加信息时返回空字符串，由调用方决定拼接方式。
    /// </summary>
    public static string PowerPlanNotes(PowerPlanStatus status)
    {
        if (!status.QuerySucceeded)
        {
            return string.Empty;
        }

        if (!status.Exists)
        {
            return status.ForeignSameNameGuid is { } foreign
                ? $"存在同名但 GUID 不同的方案（{foreign}），不属于本工具"
                : string.Empty;
        }

        return status.NameMatches || status.Name is not { } name
            ? string.Empty
            : $"当前显示名称：{name}（标准名称：{KnownIdentifiers.PowerPlanName}）";
    }

    /// <summary>
    /// 当前供电状态详情（PWR-04）：交流 / 电池 / 未知与电池电量，并说明游戏电源计划当前生效的
    /// 是 AC 还是 DC 列。未知绝不写成交流电（查询失败时状态恒为 Unknown）。
    /// </summary>
    public static string PowerSupplyDetail(PowerSupplyStatus status)
    {
        if (!status.QuerySucceeded)
        {
            return $"供电状态查询失败：{status.Error ?? "未知原因"}";
        }

        var text = status.State switch
        {
            PowerSupplyState.Ac => "交流电供电",
            PowerSupplyState.Battery => "电池供电",
            _ => "供电方式未知（系统未报告交流 / 电池状态）",
        };

        if (!status.BatteryInfoKnown)
        {
            text += "；电池信息未知";
        }
        else if (status.HasBattery)
        {
            text += status.BatteryPercent is { } percent ? $"；电池 {percent}%" : "；电池电量未知";
        }
        else
        {
            text += "；未检测到电池";
        }

        return $"{text}。{PowerSupplyColumnNote(status)}";
    }

    /// <summary>游戏电源计划当前生效的供电列（PWR-04）：写入端两列都写，由 Windows 按供电状态选择。</summary>
    public static string PowerSupplyColumnNote(PowerSupplyStatus status)
    {
        if (!status.QuerySucceeded)
        {
            return "无法确认当前生效的电源列。";
        }

        return status.State switch
        {
            PowerSupplyState.Ac => "游戏电源计划按交流列生效，性能优先。",
            PowerSupplyState.Battery =>
                $"游戏电源计划按电池列生效，{GamePowerPlanSettings.ReducedOnBattery.Count} 项处理器 / USB 设置降级为 Windows 平衡（Balanced）的电池默认值。",
            _ => "供电方式未知，无法确认当前生效的电源列；Windows 会按交流 / 电池自动切换。",
        };
    }

    /// <summary>
    /// 处理器拓扑能力详情（PWR-04 呈现，FEAT-15 选核）：P/E 核、能效等级、处理器组与当前进程相关性。
    /// 默认策略不查询拓扑；用户显式选择混合架构感知后，同一探针参与选核。
    /// </summary>
    public static string ProcessorTopologyDetail(ProcessorTopology topology)
    {
        if (!topology.QuerySucceeded)
        {
            return $"处理器拓扑查询失败：{topology.Error ?? "未知原因"}";
        }

        if (topology.PhysicalCoreCount <= 0)
        {
            return "处理器拓扑未知";
        }

        var classes = topology.EfficiencyClasses.Count == 0
            ? string.Empty
            : $"，能效等级 {string.Join(" / ", topology.EfficiencyClasses)}";
        var architecture = topology.IsHybrid
            ? $"混合架构，性能核 {topology.PerformanceCoreCount}，能效核 {topology.EfficiencyCoreCount}{classes}"
            : $"非混合架构{classes}";
        var affinity = topology.CurrentAffinityKnown
            ? $"当前进程相关性 0x{topology.CurrentProcessAffinityMask:X}"
            : "当前进程相关性未知";

        var text = $"{architecture}，物理核心 {topology.PhysicalCoreCount}，逻辑处理器 {topology.LogicalProcessorCount}，"
            + $"处理器组 {topology.ProcessorGroupCount}，每组最多 {topology.MaxProcessorsPerGroup} 个处理器，{affinity}";

        if (topology.LogicalProcessorCount > 64)
        {
            text += "；超过 64 逻辑处理器，末核绑定已禁用";
        }

        return text + "。";
    }

    /// <summary>快照恢复的逐项结局文本（FEAT-12 / FEAT-20 共用）：汇总行 + 每条目"结局 目标：说明"。</summary>
    public static string DescribeRestore(StateRestoreResult result, bool dryRun)
    {
        var text = new StringBuilder();
        text.AppendLine(dryRun
            ? $"恢复预览（dry-run，未写入系统）：计划 {result.PlannedCount} 项"
            : $"恢复结果：执行 {result.ExecutedCount} 项，跳过 {result.SkippedCount} 项，失败 {result.FailedCount} 项");
        foreach (var item in result.Items)
        {
            var status = item.Status switch
            {
                StateRestoreItemStatus.Planned => "计划",
                StateRestoreItemStatus.Executed => "完成",
                StateRestoreItemStatus.Skipped => "跳过",
                StateRestoreItemStatus.Failed => "失败",
                _ => item.Status.ToString(),
            };
            text.AppendLine($"[{status}] {item.Target}" + (string.IsNullOrEmpty(item.Detail) ? string.Empty : $"：{item.Detail}"));
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>
    /// 自动基线快照的用户可读说明（FEAT-14）：只有"首次创建"与"创建失败"需要提示，
    /// 已存在（正常情况）静默不重复打扰；未接线基线闸时为空串。
    /// </summary>
    public static string BaselineNote(BaselineSnapshotEnsureResult? baseline) => baseline switch
    {
        null => string.Empty,
        _ when baseline.Created =>
            $"已自动创建基线快照 {Path.GetFileName(baseline.Path)}（工具页“状态快照”卡可核对或恢复）",
        _ when baseline.Failed =>
            $"自动创建基线快照失败（不影响本次操作）：{baseline.Error}",
        _ => string.Empty,
    };

    /// <summary>把非空的基线说明以"；"接到现有提示之后（空说明时原文返回，不产生悬空分隔符）。</summary>
    public static string WithBaselineNote(string text, BaselineSnapshotEnsureResult? baseline)
    {
        var note = BaselineNote(baseline);
        return note.Length == 0 ? text : $"{text}；{note}";
    }

    /// <summary>
    /// 配置备份的命名原因（FEAT-35）：把文件名里解析出的原因翻译为用户可读的来源说明；
    /// 无法识别的命名（用户手工复制的备份）如实标注，不猜来源。未知但符合命名的原因原文呈现。
    /// </summary>
    public static string DescribeBackupReason(string reason, bool recognized)
    {
        if (!recognized)
        {
            return "未识别的备份命名（可能是手工复制）";
        }

        return reason switch
        {
            SettingsBackupReasons.Save => "普通保存前备份",
            SettingsBackupReasons.Import => "配置导入前备份",
            SettingsBackupReasons.Profile => "配置档切换前备份",
            SettingsBackupReasons.Restore => "快照恢复前备份",
            SettingsBackupReasons.Legacy => "旧格式迁移前备份",
            SettingsBackupReasons.Invalid => "损坏文件副本",
            SettingsBackupReasons.FirstAid => "配置急救恢复前备份",
            _ => $"备份（{reason}）",
        };
    }

    /// <summary>
    /// 配置备份预览摘要（FEAT-35）：备份的条目数与"恢复后增 / 减 / 变 / 同"四类差异。
    /// 当前配置不可读时不做差异（对内置兜底列表的差异会误导），说明恢复的后果与可回退性。
    /// </summary>
    public static string DescribeBackupPreview(SettingsBackupPreview preview)
    {
        var text = new StringBuilder();
        text.AppendLine($"备份 {preview.FileName}：游戏 {preview.GamesInBackup} 项，反作弊 {preview.AntiCheatInBackup} 项");
        if (preview.CurrentReadable)
        {
            text.AppendLine($"游戏：{DescribeBackupDiff(preview.Games)}");
            text.AppendLine($"反作弊：{DescribeBackupDiff(preview.AntiCheat)}");
        }
        else
        {
            text.AppendLine("当前配置不可读，无法计算差异；恢复将以备份内容整份替换（当前文件会先备份，可回退）");
        }

        if (preview.Warnings.Count > 0)
        {
            text.AppendLine($"解析警告 {preview.Warnings.Count} 条（无效条目已跳过）：{string.Join("；", preview.Warnings)}");
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>恢复差异摘要：备份相对当前配置的增 / 减 / 变 / 同四类计数（SET-07 配对口径）。</summary>
    private static string DescribeBackupDiff(SettingsBackupDiff diff) =>
        $"恢复后新增 {diff.Added} 项、移除 {diff.Removed} 项、变化 {diff.Changed} 项、不变 {diff.Unchanged} 项";

    /// <summary>
    /// 配置备份恢复结果（FEAT-35）：写入条目数、恢复前当前配置的备份（可再次回退），
    /// 以及订阅核对降级 / 被准入过滤条目等备注。失败时只呈现原因（当前配置未修改）。
    /// </summary>
    public static string DescribeBackupRestore(SettingsBackupRestoreResult result)
    {
        var text = new StringBuilder();
        if (!result.Restored)
        {
            text.AppendLine($"恢复失败（当前配置未修改）：{result.Error}");
        }
        else
        {
            text.AppendLine($"恢复完成：写入游戏 {result.GamesWritten} 项、反作弊 {result.AntiCheatWritten} 项");
            if (result.BackupPath is { Length: > 0 } backupPath)
            {
                text.AppendLine($"恢复前的配置已备份：{Path.GetFileName(backupPath)}（可再次从本列表恢复）");
            }
        }

        foreach (var note in result.Notes)
        {
            text.AppendLine($"备注：{note}");
        }

        return text.ToString().TrimEnd();
    }
}
