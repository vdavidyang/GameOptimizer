namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 程序化回填守卫（MAINT-18）：收敛四个 ViewModel 原先各自持有的 <c>_suppressXxx</c> 标志与
/// "同值也强制 INPC"的 ForceXxx 方法。页面事件转发见到 <see cref="IsBackfilling"/> 必须直接返回
/// （不写回、不改控件）；回填经 <see cref="Run"/> 划定的区间执行，<see cref="Set"/> 在区间内
/// 回填一个可观察值（同值也通知，控件才能从用户误选复位）。正常路径的行为与逐份实现一致。
/// </summary>
internal sealed class BackfillGuard
{
    private bool _isBackfilling;

    /// <summary>回填进行中：页面事件转发见到此标志必须直接返回（不注册为用户编辑）。</summary>
    public bool IsBackfilling => _isBackfilling;

    /// <summary>执行一次程序化回填；区间结束（含异常）后复位。</summary>
    public void Run(Action backfill)
    {
        _isBackfilling = true;
        try
        {
            backfill();
        }
        finally
        {
            _isBackfilling = false;
        }
    }

    /// <summary>回填一个可观察值：同值也强制通知（否则控件停留用户误选的状态）。</summary>
    public static void Set<T>(T value, Func<T> getter, Action<T> setter, Action<string?> notify, string propertyName)
    {
        if (EqualityComparer<T>.Default.Equals(getter(), value))
        {
            notify(propertyName);
        }
        else
        {
            setter(value);
        }
    }
}
