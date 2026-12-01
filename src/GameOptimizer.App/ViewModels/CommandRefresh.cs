using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 命令可用性刷新原语（MAINT-18）：六份手工 NotifyXxxCommands 清单原逐行调用
/// <c>XxxCommand.NotifyCanExecuteChanged()</c>；本原语按同一顺序逐个通知，新增命令只需在清单里多一个名字。
/// 传入的必须是 CommunityToolkit 生成的 RelayCommand / AsyncRelayCommand 属性
/// （AsyncRelayCommand 同样实现 <see cref="IRelayCommand"/>，8.4.2 已核对）。
/// </summary>
internal static class CommandRefresh
{
    public static void Notify(params ICommand[] commands)
    {
        foreach (var command in commands)
        {
            ((IRelayCommand)command).NotifyCanExecuteChanged();
        }
    }
}
