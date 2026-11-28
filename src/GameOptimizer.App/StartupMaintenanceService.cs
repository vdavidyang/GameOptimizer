using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Windows.IO;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App;

/// <summary>
/// 启动维护编排（MAINT-11）：旧配置导入 → 旧 WMI 订阅迁移 → 按当前配置核对订阅 → IFEO 漂移自愈（FEAT-32，opt-in）。
/// MIG-01 的冻结顺序（导入 → 迁移 → 核对）由调用方保证 —— 组合根先同步调用导入，
/// 再在后台登记（<see cref="UiBusyTracker"/>）后按序调用迁移与核对；自愈在核对之后（FEAT-32）。
/// 本类只承载时序无关的编排与结局折算：异常折算、日志措辞（消费协调器
/// <see cref="SubscriptionReconciliationCoordinator"/> 的单源 Notes）与 FEAT-14 基线留痕，
/// 组合根不再自带第二份结局 → 文案映射。App.Tests 以内存假件直接锁定折算矩阵。
/// </summary>
public sealed class StartupMaintenanceService(
    LegacyUserSettingsImporter importer,
    WmiLegacySubscriptionMigrator migrator,
    WorkerInstallation worker,
    IGameSettingsStore settingsStore,
    SubscriptionReconciliationCoordinator reconciler,
    IfeoDriftRepairService ifeoRepair,
    Func<IReadOnlyList<LegacySettingsCandidate>> findCandidates)
{
    /// <summary>
    /// 旧版用户级配置的一次性导入（SEC-02 信任边界在导入器内）：跨用户来源只做元数据探测并保持
    /// "待确认"，绝不合并 —— 候选探测（<paramref name="findCandidates"/>）由组合根接线提供
    /// （生产：当前用户 + 安装目录 + 其他用户元数据）。
    /// </summary>
    public void ImportLegacyUserSettings(ILogger? logger)
    {
        try
        {
            var result = importer.Import(findCandidates(), allowOtherUserProfiles: false);

            if (result.Performed)
            {
                logger?.LogInformation(
                    "旧版用户配置导入完成：游戏 {Games} 项，反作弊 {AntiCheat} 项，原文件备份 {Backups} 份",
                    result.GamesImported, result.AntiCheatImported, result.Backups.Count);
            }
            else
            {
                logger?.LogInformation("旧版用户配置导入跳过：{Reason}", result.Reason);
            }

            foreach (var origin in result.Origins)
            {
                logger?.LogInformation(
                    "旧配置条目来源：{Kind} {Process} ← {Owner}（{Source}）",
                    origin.Kind, origin.Process, origin.Owner,
                    LegacySettingsImportPolicy.Describe(origin.Source));
            }

            foreach (var rejected in result.RejectedProcesses)
            {
                logger?.LogWarning("旧配置中的关键系统进程条目已拒绝：{Process}", rejected);
            }

            foreach (var pending in result.PendingOtherUserProfiles)
            {
                logger?.LogWarning(
                    "其他用户的旧配置未导入（跨用户来源需显式确认，内容未读取）：{Owner} —— {Path}",
                    pending.Owner, pending.FilePath);
            }

            foreach (var note in result.Notes)
            {
                logger?.LogWarning("旧配置导入备注：{Note}", note);
            }

            foreach (var backup in result.Backups)
            {
                logger?.LogInformation("旧配置文件已备份保留：{Backup}", backup);
            }
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "旧版用户配置导入未执行（旧配置保持不变，不影响应用其余功能）");
        }
    }

    /// <summary>旧 WMI 订阅迁移（MIG-01 安全门）：失败只记录，旧订阅保持不变（回退安装旧版本仍可用）。</summary>
    public void MigrateLegacyWmiSubscriptions(ILogger? logger)
    {
        try
        {
            var result = migrator.Migrate(worker);

            foreach (var note in result.Notes)
            {
                logger?.LogWarning("旧订阅迁移备注：{Note}", note);
            }

            foreach (var item in result.Items)
            {
                logger?.LogInformation("旧订阅迁移[{Kind}]：{Outcome}{Detail}",
                    item.Kind, item.Outcome, string.IsNullOrEmpty(item.Detail) ? string.Empty : $" —— {item.Detail}");
            }

            if (result.StraysRemoved > 0)
            {
                logger?.LogInformation("已精确清理散落旧订阅 {Count} 条", result.StraysRemoved);
            }

            if (!result.Succeeded)
            {
                logger?.LogError("旧 WMI 订阅迁移失败：{Error}", result.Error);
            }
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "旧 WMI 订阅迁移未执行（旧订阅保持不变，不影响应用其余功能）");
        }
    }

    /// <summary>
    /// 按机器级最终配置核对已开启订阅（MIG-01 定案；经 RECON-01 协调器与页面保存 / 导入同一条路径）：
    /// 一致时只读零写入，漂移幂等重建，配置不可读（CFG-01）时协调器统一拒绝、零写入。
    /// 结局文案单源：失败 / 改动直接消费协调器的 <c>FailureNotes()</c> / <c>ChangedNotes()</c>；
    /// "未改动"逐条简行与"启动订阅核对"前缀是启动日志的刻意差异位（逐字记录于 MAINT-11 任务档案）。
    /// </summary>
    public void RefreshSubscriptionsFromCurrentSettings(ILogger? logger)
    {
        try
        {
            var settings = settingsStore.Load();
            var reconciliation = reconciler.ReconcileAfterSettingsChange(
                settings,
                SettingsChangeSections.Games | SettingsChangeSections.AntiCheat);

            foreach (var note in reconciliation.FailureNotes())
            {
                logger?.LogError("启动订阅核对：{Note}", note);
            }

            foreach (var note in reconciliation.ChangedNotes())
            {
                logger?.LogInformation("启动订阅核对：{Note}", note);
            }

            // FEAT-14：补齐 / 重建属于系统写入，可能顺带触发首次基线快照（或其失败），随核对结局留痕
            // （聚合口径：多项核对共享同一基线闸，首个需要留痕的结局即代表本次操作）。
            if (reconciliation.Baseline is { } baseline && (baseline.Created || baseline.Failed))
            {
                logger?.LogInformation("订阅核对触发自动基线快照：{Note}", ViewModelText.BaselineNote(baseline));
            }

            foreach (var item in reconciliation.Items.Where(i => i.Result.Succeeded && !i.Result.ChangedSystem))
            {
                logger?.LogInformation("{Subject}订阅与当前配置一致（未修改）", item.Subject);
            }
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "按当前配置核对订阅未执行（订阅保持原样，可在自动优化页手动重开）");
        }
    }

    /// <summary>
    /// IFEO 漂移可选自愈（FEAT-32，机器级 opt-in 默认关）：启动维护的最后一步。开关关闭时
    /// <see cref="IfeoDriftRepairService.Repair"/> 零查询零写入（行为与引入前一致）；配置不可读
    /// （CFG-01）时零写入；Foreign 只报告不接管；单项失败不中断其他条目。逐项结局（含修复前后值）
    /// 写入 gui.log；每次重写追加一条结构化事件（追加失败如实留痕，不打断流程）。
    /// </summary>
    public void RepairIfeoDrift(ILogger? logger)
    {
        try
        {
            var result = ifeoRepair.Repair();
            if (!result.EnabledRun)
            {
                logger?.LogInformation("IFEO 漂移自愈未开启（默认关），跳过");
                return;
            }

            if (result.EventAppendError is { } appendError)
            {
                logger?.LogWarning("IFEO 自愈事件追加失败（修复本身不受影响）：{Error}", appendError);
            }

            if (!result.ConfigUsable)
            {
                logger?.LogWarning("IFEO 漂移自愈：配置不可读，零写入（{Reason}）", result.RefusalReason);
                return;
            }

            foreach (var item in result.Items)
            {
                switch (item.Action)
                {
                    case IfeoDriftRepairItemAction.Rewritten:
                        logger?.LogInformation(
                            "IFEO 自愈[{Process}]：已按当前配置重写（修复前 {Before}；修复后 {After}）{Note}",
                            item.Process,
                            IfeoDriftRepairItem.FormatValues(item.Before),
                            IfeoDriftRepairItem.FormatValues(item.After),
                            string.IsNullOrEmpty(item.Note) ? string.Empty : $" —— {item.Note}");
                        break;

                    case IfeoDriftRepairItemAction.RewriteFailed:
                        logger?.LogError(
                            "IFEO 自愈[{Process}]：重写失败（修复前 {Before}）：{Error}",
                            item.Process, IfeoDriftRepairItem.FormatValues(item.Before), item.Error);
                        break;

                    case IfeoDriftRepairItemAction.SkippedForeign:
                        logger?.LogWarning(
                            "IFEO 自愈[{Process}]：外部写入（非本工具），只报告不接管（现值 {Before}）",
                            item.Process, IfeoDriftRepairItem.FormatValues(item.Before));
                        break;

                    case IfeoDriftRepairItemAction.SkippedQueryFailed:
                        logger?.LogWarning("IFEO 自愈[{Process}]：现网事实读不到，保守跳过：{Error}", item.Process, item.Error);
                        break;

                    case IfeoDriftRepairItemAction.SkippedTargetRejected:
                        logger?.LogWarning("IFEO 自愈[{Process}]：目标准入拒绝：{Error}", item.Process, item.Error);
                        break;
                }
            }

            if (result.Baseline is { } baseline)
            {
                logger?.LogInformation("IFEO 自愈触发自动基线快照：{Note}", ViewModelText.BaselineNote(baseline));
            }

            logger?.LogInformation(
                "IFEO 漂移自愈完成：归类 {Total} 项，重写 {Rewritten} 项（失败 {Failed} 项），外部值 {Foreign} 项未接管；其余见逐项结果",
                result.Items.Count,
                result.RewrittenCount,
                result.FailedCount,
                result.Items.Count(item => item.Action == IfeoDriftRepairItemAction.SkippedForeign));

        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "IFEO 漂移自愈未执行（不影响应用其余功能，可在自动优化页手动重试写入优先级）");
        }
    }
}
