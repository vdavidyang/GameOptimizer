using GameOptimizer.Core.Optimization;
using Microsoft.Win32;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// Foreign 订阅"只报告不接管"策略的机器级偏好（FEAT-21）：HKLM\SOFTWARE\GameOptimizer\SubscriptionPolicy\ReportForeignOnly
/// （DWORD）。默认关 —— 值缺失、读取失败或未知值都按关闭处理（保守方向：核对路径沿用现行"Foreign 按当前配置重建"
/// 口径，读不到偏好绝不能把重建语义猜成只报告）；写入失败如实抛给调用方（界面回退开关并说明）。
/// 卸载器整体删除 Software\GameOptimizer，无需单独清理。
/// </summary>
public sealed class RegistryWmiForeignSubscriptionPreferences : IWmiForeignSubscriptionPreferences
{
    private const string PreferencePath = @"SOFTWARE\GameOptimizer\SubscriptionPolicy";
    private const string ValueName = "ReportForeignOnly";

    public bool GetReportForeignOnly()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(PreferencePath);
            return key?.GetValue(ValueName) is int value && value != 0;
        }
        catch (Exception)
        {
            // 静默降级为默认关（保守方向，ERR-04 口径）：策略读取失败绝不能改变核对的重建语义，
            // Foreign 仍按现行口径收敛（与 FEAT-15 策略端口的降级形态一致）。
            return false;
        }
    }

    public void SaveReportForeignOnly(bool reportForeignOnly)
    {
        using var key = Registry.LocalMachine.CreateSubKey(PreferencePath);
        key.SetValue(ValueName, reportForeignOnly ? 1 : 0, RegistryValueKind.DWord);
    }
}
