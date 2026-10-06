namespace GameOptimizer.Core.CrossClean;

/// <summary>
/// 英雄联盟安装路径探测（实现位于 GameOptimizer.Windows：注册表/磁盘枚举属于系统适配）。
/// 探测与删除职责分离（P3-5）：本接口只负责找到候选并验证其中含 Cross 目录，
/// 删除由 <see cref="CrossCacheService"/> 仅对经过校验的目标执行。
/// </summary>
public interface ILoLPathProber
{
    /// <summary>
    /// 解析候选安装目录下实际含 Cross 文件夹的根目录（语义对齐 旧版实现 Test-LoLCrossFolder）：
    /// &lt;目录&gt;\Cross 存在返回该目录；&lt;目录&gt;\英雄联盟\Cross 存在返回"英雄联盟"子目录；否则返回 null。
    /// </summary>
    string? ResolveCrossFolderRoot(string? candidatePath);

    /// <summary>多源探测（WeGame/Riot 默认目录、注册表、config.json、卸载项），返回首个含 Cross 的安装根目录；找不到返回 null。</summary>
    string? FindInstallPathWithCross();
}

/// <summary>运行中进程扫描（实现位于 GameOptimizer.Windows）。</summary>
public interface IRunningProcessScanner
{
    /// <summary>返回给定进程名（不含扩展名）中正在运行的名称（去重、保持传入顺序）。</summary>
    IReadOnlyList<string> FindRunning(IEnumerable<string> processNames);
}
