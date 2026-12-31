namespace GameOptimizer.App;

/// <summary>
/// 页面重载的纯映射逻辑（ERR-03）：把指向旧页面实例的全部标签（含工具分组别名）替换为新实例。
/// 与 WinUI 解耦，可在 App.Tests 直接锁定别名一致替换。
/// </summary>
internal static class PageReloadPlan
{
    public static IReadOnlyList<string> FindKeysToReplace<T>(
        IEnumerable<KeyValuePair<string, T>> pages,
        T oldPage) where T : class =>
        pages.Where(pair => ReferenceEquals(pair.Value, oldPage))
            .Select(pair => pair.Key)
            .ToList();
}
