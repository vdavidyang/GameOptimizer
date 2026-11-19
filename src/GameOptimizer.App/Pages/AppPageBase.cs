using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>
/// 页面基类（UI-03）：承载页面间复用的呈现样板，七个导航页面的统一根。
/// 共享成员必须是 protected 实例成员（x:Bind 函数绑定要求实例方法，P5 红线）；
/// 基类与子类同在根命名空间 <c>GameOptimizer.App</c>（嵌套命名空间会让 XAML 编译器
/// pass-1 静默失败，P2 红线），对应 XAML 的根元素也写成本类型。
/// </summary>
public class AppPageBase : Page
{
    /// <summary>布尔 → 可见性折算（x:Bind 函数绑定共用一份实现）。</summary>
    protected Visibility ToVisibility(bool value) =>
        value ? Visibility.Visible : Visibility.Collapsed;
}
