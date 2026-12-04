using GameOptimizer.Core.Optimization;

namespace GameOptimizer.App.ViewModels;

/// <summary>Current Chinese presentation for stable WMI failure reason codes (MAINT-22).</summary>
internal static class WmiSubscriptionFailureText
{
    public static string Describe(WmiSubscriptionFailureReason reasonCode) => reasonCode switch
    {
        WmiSubscriptionFailureReason.ConfigurationUnavailable => "配置不可用，未写入订阅",
        WmiSubscriptionFailureReason.SystemLockUnavailable => "系统写入锁不可用，未执行订阅操作",
        WmiSubscriptionFailureReason.OperationGateTimeout => "订阅操作等待超时，未执行写入",
        WmiSubscriptionFailureReason.SnapshotReadFailed => "无法读取旧订阅快照，未修改现网",
        WmiSubscriptionFailureReason.StagingValidationFailed => "临时订阅预创建验证失败，旧订阅保持原样",
        WmiSubscriptionFailureReason.ReplacementFailed => "订阅替换步骤失败，已尝试恢复旧快照",
        WmiSubscriptionFailureReason.VerificationReadFailed => "新订阅创建后无法复核，已尝试恢复旧快照",
        WmiSubscriptionFailureReason.VerificationMismatch => "新订阅复核与请求不一致，已尝试恢复旧快照",
        WmiSubscriptionFailureReason.RemovalFailed => "订阅移除步骤失败",
        WmiSubscriptionFailureReason.ObjectsRemain => "订阅移除后仍有对象残留",
        WmiSubscriptionFailureReason.SubscriptionStateQueryFailed => "无法读取订阅状态，未执行修复",
        _ => "订阅操作失败，具体原因见错误详情",
    };
}
