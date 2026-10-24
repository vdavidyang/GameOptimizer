namespace GameOptimizer.Core.PowerPlan;

/// <summary>单条电源命令的执行结果（退出码 / 错误码必须检查；Succeeded=false 时 Error 非空）。
/// <see cref="ExitCode"/> 在 powercfg 路径承载命令退出码，在 Power API 路径承载 Win32 错误码（PWR-02）。</summary>
public sealed record PowerPlanStepResult(bool Succeeded, int ExitCode = 0, string? Error = null)
{
    public static PowerPlanStepResult Ok { get; } = new(true);

    public static PowerPlanStepResult Fail(string command, int exitCode, string? details = null) =>
        new(false, exitCode, $"{command} 失败（退出码 {exitCode}）{(string.IsNullOrEmpty(details) ? string.Empty : $"：{details}")}");
}

/// <summary>电源方案条目（/list 解析结果）。</summary>
public sealed record PowerPlanScheme(string Guid, string Name, bool IsActive);

/// <summary>powercfg /list 查询结果。</summary>
public sealed record PowerPlanListResult
{
    public PowerPlanListResult() : this(true)
    {
    }

    public PowerPlanListResult(bool succeeded, string? error = null, IReadOnlyList<PowerPlanScheme>? schemes = null)
    {
        Succeeded = succeeded;
        Error = error;
        Schemes = schemes ?? [];
    }

    public bool Succeeded { get; init; }
    public string? Error { get; init; }
    public IReadOnlyList<PowerPlanScheme> Schemes { get; init; } = [];

    public static PowerPlanListResult Fail(string error) => new(false, error);

    /// <summary>
    /// 按方案 GUID 精确查找 —— **本工具方案的唯一识别方式**（PWR-01）。显示名称可被用户改名、
    /// 也随系统语言变化，不能作为所有权判据。
    /// </summary>
    public PowerPlanScheme? FindByGuid(string guid) =>
        Schemes.FirstOrDefault(s => string.Equals(s.Guid, guid, StringComparison.OrdinalIgnoreCase));

    /// <summary>按显示名称精确查找（只用于"同名不同 GUID"冲突提示，不用于识别本工具方案）。</summary>
    public PowerPlanScheme? FindByName(string name) =>
        Schemes.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));

    public bool ContainsGuid(string guid) =>
        Schemes.Any(s => string.Equals(s.Guid, guid, StringComparison.OrdinalIgnoreCase));
}

/// <summary>从命令输出解析出方案 GUID 的结果（/getactivescheme、/duplicatescheme 共用）。</summary>
public sealed record PowerPlanGuidResult(bool Succeeded, int ExitCode = 0, string? Guid = null, string? Error = null);

/// <summary>
/// 应用"游戏专用高性能"优化设置的结果（每条命令均检查退出码，失败逐条收集）。
/// <see cref="Succeeded"/> 表示**全部**设置项都写入成功；个别设置项在当前 Windows 版本不存在时
/// 由用例折算为警告而不是整体失败（PWR-01 的 best-effort 口径在 <see cref="PowerPlanService"/>）。
/// </summary>
public sealed record PowerPlanSettingsApplyResult(bool Succeeded, IReadOnlyList<string> Errors)
{
    public static PowerPlanSettingsApplyResult Ok { get; } = new(true, []);
}

/// <summary>
/// 电源计划系统适配器（实现位于 GameOptimizer.Windows）。设置写入与激活经 Power API 进程内完成（PWR-02），
/// 枚举 / 复制 / 改名 / 删除仍经 powercfg 子进程。所有方法检查退出码 / 错误码，
/// 失败如实返回（计划 P3-4：检查每条 powercfg 命令退出码）。
/// </summary>
public interface IPowerPlanAdapter
{
    /// <summary>列出全部电源方案（/list 解析）。</summary>
    PowerPlanListResult ListSchemes();

    /// <summary>读取当前活动方案 GUID（/getactivescheme；解析不出 GUID 时 Succeeded=false）。</summary>
    PowerPlanGuidResult GetActiveScheme();

    /// <summary>复制模板方案（可指定目标 GUID；输出中解析新方案 GUID）。</summary>
    PowerPlanGuidResult DuplicateScheme(string templateGuid, string? newSchemeGuid = null);

    /// <summary>重命名方案。</summary>
    PowerPlanStepResult RenameScheme(string schemeGuid, string name);

    /// <summary>激活方案（Power API PowerSetActiveScheme）。</summary>
    PowerPlanStepResult SetActiveScheme(string schemeGuid);

    /// <summary>删除方案。</summary>
    PowerPlanStepResult DeleteScheme(string schemeGuid);

    /// <summary>应用"游戏专用高性能"的 USB / 处理器电源管理设置（Power API PowerWriteACValueIndex /
    /// PowerWriteDCValueIndex 进程内写入，每项检查错误码；个别项失败逐条收集，best-effort 语义由用例折算为警告）。</summary>
    PowerPlanSettingsApplyResult ApplyOptimizationSettings(string schemeGuid);
}

/// <summary>
/// 本工具记录的"激活游戏电源计划前的原活动方案"（HKLM\SOFTWARE\GameOptimizer\PowerPlan，
/// 与 旧版实现 P1 语义一致：删除游戏方案时优先恢复该记录而非固定切"平衡"）。
/// </summary>
public interface IPowerPlanStateStore
{
    /// <summary>读取记录的原活动方案 GUID；无记录返回 null。</summary>
    string? GetPreviousActiveSchemeGuid();

    /// <summary>记录原活动方案 GUID（当前活动方案已是本工具方案时调用方不覆盖）。</summary>
    void SavePreviousActiveSchemeGuid(string guid);

    /// <summary>清除记录（删除游戏方案成功后调用）。</summary>
    void ClearPreviousActiveSchemeGuid();
}
