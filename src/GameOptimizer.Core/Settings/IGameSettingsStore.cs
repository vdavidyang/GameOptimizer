using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>游戏/反作弊配置的读取与保存（实现方负责原子写入与迁移，见计划 §3 P1/P3）。</summary>
public interface IGameSettingsStore
{
    /// <summary>加载当前配置；失败时回退默认并说明原因，不抛异常打断调用方。</summary>
    SettingsLoadResult Load();
}
