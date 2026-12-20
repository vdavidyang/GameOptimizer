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
            return state.Error ?? LocalizedText.Get("Wmi.QueryFailed");
        }

        return state.ContentCompleteness switch
        {
            WmiSubscriptionCompleteness.Foreign =>
                LocalizedText.Get("Wmi.Foreign"),
            WmiSubscriptionCompleteness.Complete => LocalizedText.Get("Wmi.CompleteMatching"),
            _ => state.IsComplete
                ? LocalizedText.Get("Wmi.Complete")
                : LocalizedText.Get("Wmi.MissingParts", state.DescribeParts()),
        };
    }

    /// <summary>设置来源汇总：来源与条目数，附"配置不可读"提示、回退原因与解析警告条数。
    /// <paramref name="sourceLabel"/> 为各页前缀文案。</summary>
    public static string SettingsSummary(OptimizerStatus status, string sourceLabel)
    {
        var source = status.SettingsSource switch
        {
            SettingsSource.File => LocalizedText.Get("Settings.SourceFile"),
            SettingsSource.LastKnownGood => LocalizedText.Get("Settings.SourceLastKnownGood"),
            _ => LocalizedText.Get("Settings.SourceDefaults"),
        };
        var text = LocalizedText.Get("Settings.Summary", sourceLabel, source, status.GameListCount);
        if (!status.SettingsOutcome.CanApplyToSystem())
        {
            text += LocalizedText.Get("Settings.PausedSuffix");
        }

        // Missing 是正常的"尚未创建配置"，来源已写明内置默认，不再重复解释回退原因。
        if (status.SettingsOutcome != SettingsLoadOutcome.Missing
            && !string.IsNullOrEmpty(status.SettingsFallbackReason))
        {
            text += LocalizedText.Get("Settings.FallbackSuffix", status.SettingsFallbackReason);
        }

        if (status.SettingsWarnings.Count > 0)
        {
            text += LocalizedText.Get("Settings.WarningSuffix", status.SettingsWarnings.Count);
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
        return LocalizedText.Get("Settings.GatePaused", detail);
    }

    /// <summary>批量条目失败摘要："目标：消息"以"；"连接；无失败条目时为空字符串。</summary>
    public static string FailureDetails(IReadOnlyList<OperationItemResult> items) =>
        string.Join(LocalizedText.Get("Common.ListSeparator"), items.Where(i => i.Status.IsFailure())
            .Select(i => LocalizedText.Get("Settings.FailureItem", i.Target, i.Message)));

    /// <summary>
    /// UI-06：配置不可读（Corrupt / Transient）时拒绝导出的提示 —— 此时界面列表只是内置默认的
    /// 展示兜底（CFG-01），导出它会把默认列表伪装成用户保存的配置并可能被分享出去。
    /// 导出禁令只作用于呈现面：导出文件格式与 CFG-01 门禁语义不变。
    /// </summary>
    public static string ExportBlocked(SettingsLoadResult load)
    {
        var reason = string.IsNullOrWhiteSpace(load.FallbackReason) ? load.Outcome.Describe() : load.FallbackReason;
        return LocalizedText.Get("Settings.ExportBlocked", reason);
    }

    /// <summary>UI-06：导出预览在页面提示条上的摘要；内置默认列表时附带来源警示。</summary>
    public static string ExportPreviewMessage(SettingsExportContent content)
    {
        var text = LocalizedText.Get("Settings.ExportPreview", content.GamesExported, content.AntiCheatExported);
        return content.Source == SettingsSource.Defaults
            ? $"{text}{LocalizedText.Get("Settings.ExportDefaultsSuffix")}"
            : text;
    }

    /// <summary>UI-06：导出成功（已写入用户选定路径）的提示条文本。</summary>
    public static string ExportWritten(SettingsExportContent content, string targetPath) =>
        LocalizedText.Get("Settings.ExportWritten", targetPath, content.GamesExported, content.AntiCheatExported);

    /// <summary>
    /// UI-06：导出预览对话框的来源警示（显著标识"不是已保存的配置"）；文件来源返回空字符串，
    /// 由对话框隐藏警示文本。
    /// </summary>
    public static string ExportSourceWarning(SettingsSource source) => source switch
    {
        SettingsSource.Defaults => LocalizedText.Get("Settings.ExportDefaultsWarning"),
        SettingsSource.LastKnownGood => LocalizedText.Get("Settings.ExportLastKnownGoodWarning"),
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
                ? LocalizedText.Get("PowerPlan.ForeignSameName", foreign)
                : string.Empty;
        }

        return status.NameMatches || status.Name is not { } name
            ? string.Empty
            : LocalizedText.Get("PowerPlan.Renamed", name, KnownIdentifiers.PowerPlanName);
    }

    /// <summary>
    /// 当前供电状态详情（PWR-04）：交流 / 电池 / 未知与电池电量，并说明游戏电源计划当前生效的
    /// 是 AC 还是 DC 列。未知绝不写成交流电（查询失败时状态恒为 Unknown）。
    /// </summary>
    public static string PowerSupplyDetail(PowerSupplyStatus status)
    {
        if (!status.QuerySucceeded)
        {
            return LocalizedText.Get("PowerSupply.QueryFailed", status.Error ?? LocalizedText.Get("PowerSupply.UnknownReason"));
        }

        var text = status.State switch
        {
            PowerSupplyState.Ac => LocalizedText.Get("PowerSupply.Ac"),
            PowerSupplyState.Battery => LocalizedText.Get("PowerSupply.Battery"),
            _ => LocalizedText.Get("PowerSupply.Unknown"),
        };

        if (!status.BatteryInfoKnown)
        {
            text += LocalizedText.Get("PowerSupply.BatteryInfoUnknown");
        }
        else if (status.HasBattery)
        {
            text += status.BatteryPercent is { } percent
                ? LocalizedText.Get("PowerSupply.BatteryPercent", percent)
                : LocalizedText.Get("PowerSupply.BatteryLevelUnknown");
        }
        else
        {
            text += LocalizedText.Get("PowerSupply.NoBattery");
        }

        return $"{text}。{PowerSupplyColumnNote(status)}";
    }

    /// <summary>游戏电源计划当前生效的供电列（PWR-04）：写入端两列都写，由 Windows 按供电状态选择。</summary>
    public static string PowerSupplyColumnNote(PowerSupplyStatus status)
    {
        if (!status.QuerySucceeded)
        {
            return LocalizedText.Get("PowerSupply.ColumnUnknown");
        }

        return status.State switch
        {
            PowerSupplyState.Ac => LocalizedText.Get("PowerSupply.ColumnAc"),
            PowerSupplyState.Battery =>
                LocalizedText.Get("PowerSupply.ColumnBattery", GamePowerPlanSettings.ReducedOnBattery.Count),
            _ => LocalizedText.Get("PowerSupply.ColumnUnknownState"),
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
            return LocalizedText.Get("Topology.QueryFailed", topology.Error ?? LocalizedText.Get("PowerSupply.UnknownReason"));
        }

        if (topology.PhysicalCoreCount <= 0)
        {
            return LocalizedText.Get("Topology.Unknown");
        }

        var classes = topology.EfficiencyClasses.Count == 0
            ? string.Empty
            : LocalizedText.Get("Topology.Classes", string.Join(" / ", topology.EfficiencyClasses));
        var architecture = topology.IsHybrid
            ? LocalizedText.Get("Topology.Hybrid", topology.PerformanceCoreCount, topology.EfficiencyCoreCount, classes)
            : LocalizedText.Get("Topology.NonHybrid", classes);
        var affinity = topology.CurrentAffinityKnown
            ? LocalizedText.Get("Topology.AffinityKnown", topology.CurrentProcessAffinityMask)
            : LocalizedText.Get("Topology.AffinityUnknown");

        var text = LocalizedText.Get(
            "Topology.Summary",
            architecture,
            topology.PhysicalCoreCount,
            topology.LogicalProcessorCount,
            topology.ProcessorGroupCount,
            topology.MaxProcessorsPerGroup,
            affinity);

        if (topology.LogicalProcessorCount > 64)
        {
            text += LocalizedText.Get("Topology.Over64");
        }

        return text + "。";
    }

    /// <summary>快照恢复的逐项结局文本（FEAT-12 / FEAT-20 共用）：汇总行 + 每条目"结局 目标：说明"。</summary>
    public static string DescribeRestore(StateRestoreResult result, bool dryRun)
    {
        var text = new StringBuilder();
        text.AppendLine(dryRun
            ? LocalizedText.Get("Restore.Preview", result.PlannedCount)
            : LocalizedText.Get("Restore.Result", result.ExecutedCount, result.SkippedCount, result.FailedCount));
        foreach (var item in result.Items)
        {
            var status = item.Status switch
            {
                StateRestoreItemStatus.Planned => LocalizedText.Get("Restore.Planned"),
                StateRestoreItemStatus.Executed => LocalizedText.Get("Restore.Executed"),
                StateRestoreItemStatus.Skipped => LocalizedText.Get("Restore.Skipped"),
                StateRestoreItemStatus.Failed => LocalizedText.Get("Restore.Failed"),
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
            LocalizedText.Get("Baseline.Created", Path.GetFileName(baseline.Path)),
        _ when baseline.Failed =>
            LocalizedText.Get("Baseline.Failed", baseline.Error),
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
            return LocalizedText.Get("Backup.Unrecognized");
        }

        return reason switch
        {
            SettingsBackupReasons.Save => LocalizedText.Get("Backup.Save"),
            SettingsBackupReasons.Import => LocalizedText.Get("Backup.Import"),
            SettingsBackupReasons.Profile => LocalizedText.Get("Backup.Profile"),
            SettingsBackupReasons.Restore => LocalizedText.Get("Backup.Restore"),
            SettingsBackupReasons.Legacy => LocalizedText.Get("Backup.Legacy"),
            SettingsBackupReasons.Invalid => LocalizedText.Get("Backup.Invalid"),
            SettingsBackupReasons.FirstAid => LocalizedText.Get("Backup.FirstAid"),
            SettingsBackupReasons.RulePackage => LocalizedText.Get("Backup.RulePackage"),
            _ => LocalizedText.Get("Backup.Unknown", reason),
        };
    }

    /// <summary>
    /// 配置备份预览摘要（FEAT-35）：备份的条目数与"恢复后增 / 减 / 变 / 同"四类差异。
    /// 当前配置不可读时不做差异（对内置兜底列表的差异会误导），说明恢复的后果与可回退性。
    /// </summary>
    public static string DescribeBackupPreview(SettingsBackupPreview preview)
    {
        var text = new StringBuilder();
        text.AppendLine(LocalizedText.Get("Backup.PreviewHeader", preview.FileName, preview.GamesInBackup, preview.AntiCheatInBackup));
        if (preview.CurrentReadable)
        {
            text.AppendLine($"游戏：{DescribeBackupDiff(preview.Games)}");
            text.AppendLine($"反作弊：{DescribeBackupDiff(preview.AntiCheat)}");
        }
        else
        {
            text.AppendLine(LocalizedText.Get("Backup.Unreadable"));
        }

        if (preview.Warnings.Count > 0)
        {
            text.AppendLine(LocalizedText.Get(
                "Backup.Warnings",
                preview.Warnings.Count,
                string.Join(LocalizedText.Get("Common.ListSeparator"), preview.Warnings)));
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>恢复差异摘要：备份相对当前配置的增 / 减 / 变 / 同四类计数（SET-07 配对口径）。</summary>
    private static string DescribeBackupDiff(SettingsBackupDiff diff) =>
        LocalizedText.Get("Backup.Diff", diff.Added, diff.Removed, diff.Changed, diff.Unchanged);

    /// <summary>
    /// 配置备份恢复结果（FEAT-35）：写入条目数、恢复前当前配置的备份（可再次回退），
    /// 以及订阅核对降级 / 被准入过滤条目等备注。失败时只呈现原因（当前配置未修改）。
    /// </summary>
    public static string DescribeBackupRestore(SettingsBackupRestoreResult result)
    {
        var text = new StringBuilder();
        if (!result.Restored)
        {
            text.AppendLine(LocalizedText.Get("Backup.RestoreFailed", result.Error));
        }
        else
        {
            text.AppendLine(LocalizedText.Get("Backup.RestoreCompleted", result.GamesWritten, result.AntiCheatWritten));
            if (result.BackupPath is { Length: > 0 } backupPath)
            {
                text.AppendLine(LocalizedText.Get("Backup.RestoreBackupPath", Path.GetFileName(backupPath)));
            }
        }

        foreach (var note in result.Notes)
        {
            text.AppendLine(LocalizedText.Get("Backup.Note", note));
        }

        return text.ToString().TrimEnd();
    }
}
