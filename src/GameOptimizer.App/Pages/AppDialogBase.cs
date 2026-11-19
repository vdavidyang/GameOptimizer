using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>
/// 对话框基类（UI-03）：承载"校验失败展示在对话框错误条"的共享呈现样板，五个对话框的统一根。
/// 各对话框 XAML 的错误条 <c>x:Name="ErrorText"</c> 由 XAML 编译器生成 private 字段，基类不可直接
/// 引用 —— 子类在 <c>InitializeComponent()</c> 之后把字段交给基类（<see cref="AttachErrorText"/>，
/// 每对话框一行），"文本 + 可见"的展示语义单点化（基类与子类同在根命名空间，P2 红线）。
/// </summary>
public class AppDialogBase : ContentDialog
{
    private TextBlock? _errorText;

    /// <summary>接线 XAML 错误条（仅 <c>InitializeComponent()</c> 之后调用一次）。</summary>
    protected void AttachErrorText(TextBlock errorText) => _errorText = errorText;

    /// <summary>错误条呈现：文本 + 可见；关闭是否取消由调用方决定（服务端校验失败保持对话框打开）。</summary>
    protected void ShowError(string message)
    {
        if (_errorText is not { } errorText)
        {
            throw new InvalidOperationException(
                $"{GetType().Name} 未接线错误条：InitializeComponent 之后先调用 AttachErrorText(ErrorText)");
        }

        errorText.Text = message;
        errorText.Visibility = Visibility.Visible;
    }
}
