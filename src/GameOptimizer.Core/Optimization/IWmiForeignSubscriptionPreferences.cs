namespace GameOptimizer.Core.Optimization;

/// <summary>
/// Foreign 订阅"只报告不接管"策略的机器级偏好端口（FEAT-21）：只影响核对路径对 Foreign 判定的处置
/// （默认按当前配置重建；开启后折算为结构化报告跳过，关闭后下次核对立即收敛），不是系统写入本身。
/// 实现位于 GameOptimizer.Windows（注册表，与 AffinityPolicy / UpdateCheck 同形态）；
/// 读取失败按默认关处理（保守方向：读不到偏好就沿用现行重建口径，绝不能把读取失败猜成开启），
/// 写入失败如实抛给调用方（界面回退选择并说明）。
/// </summary>
public interface IWmiForeignSubscriptionPreferences
{
    /// <summary>读取"Foreign 只报告"开关（缺失 / 读取失败 / 未知值都折算为关 = 现行重建口径）。</summary>
    bool GetReportForeignOnly();

    /// <summary>保存开关偏好；失败以异常表达，由调用方决定呈现与回退。</summary>
    void SaveReportForeignOnly(bool reportForeignOnly);
}
