using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 机器级偏好的"即选即存"写入模板（MAINT-18）：六处 ViewModel 原各有一份
/// <c>try { await Task.Run(Save) } catch { 记录日志; 回填真实状态; 写失败文案 }</c> 逐字同型。
/// 本原语只承担"后台写入 + 失败留痕并交还异常"这一段；失败后的回填与文案、成功后的回填与文案
/// 仍由各页面决定（它们的偏好源与措辞不同）。
/// </summary>
internal static class PreferenceSave
{
    /// <summary>在后台线程执行保存：成功返回 null，失败记录日志并返回异常（消息供界面文案使用）。</summary>
    public static async Task<Exception?> TrySaveAsync(ILogger logger, string failureLog, Action save)
    {
        try
        {
            await Task.Run(save);
            return null;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, failureLog);
            return ex;
        }
    }
}
