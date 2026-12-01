namespace GameOptimizer.App;

/// <summary>
/// 页面级独占操作宿主（MAINT-18）：只暴露 <see cref="ExclusiveOperationRunner"/> 需要的两个观察属性。
/// 四个 ViewModel 的执行器构造行原为同一串委托逐字重复，收敛为
/// <c>new ExclusiveOperationRunner(tracker, logger, this)</c>；提示条仍由页面持有（XAML 绑定不变）。
/// </summary>
internal interface IOperationHost
{
    bool IsBusy { get; set; }

    string LastMessage { get; set; }
}
