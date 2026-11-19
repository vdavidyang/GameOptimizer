using System.Reflection;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 单操作结果信封的约定断言辅助（MAINT-10）：以反射适配任意信封形状，钉住两要素不变量，
/// 供后续新增结果类型的直接用例复用（约定正文见 architecture.md「Core 用例与设计模式」）。
/// <list type="bullet">
/// <item><see cref="ShouldBeSuccess"/> / <see cref="ShouldBeFailure"/>：`Succeeded` 与 `Error` 两要素
/// ——成功时 `Error` 恰为 null、失败时 `Error` 非空（失败原因唯一入口）。无 `Error` 属性的信封
/// （失败原因由结局枚举承载，如 <c>GameExitPowerPlanResult</c>）只断言 `Succeeded`。</item>
/// <item><see cref="ShouldCarryWarnings"/>：警告列表按 `Warnings` / `WarningList` 属性结构化携带，
/// 断言按序精确相等；警告不翻转成功语义，由调用方各自断言。</item>
/// </list>
/// 存量信封不批量迁移（MAINT-10 边界）；辅助只覆盖约定本身，类型特有的语义（并入式 / 列表式呈现、
/// 结局折算）仍在各自的类型测试里。
/// </summary>
public static class ResultEnvelopeAssertions
{
    /// <summary>成功信封：`Succeeded` 为真，且声明了 `Error` 属性时它恰为 null。</summary>
    public static void ShouldBeSuccess(this object result)
    {
        Assert.True((bool)Require(result, "Succeeded").GetValue(result)!, $"{result.GetType().Name} 应为成功信封");
        var error = Property(result, "Error");
        if (error is not null)
        {
            Assert.Null(error.GetValue(result));
        }
    }

    /// <summary>失败信封：`Succeeded` 为假；声明了 `Error` 属性时它非空，并可断言原因子串（有序包含）。</summary>
    public static void ShouldBeFailure(this object result, string? errorSubstring = null)
    {
        Assert.False((bool)Require(result, "Succeeded").GetValue(result)!, $"{result.GetType().Name} 应为失败信封");
        var error = Property(result, "Error");
        if (error is null)
        {
            // 无 Error 属性的信封：失败原因由结局枚举承载（MAINT-10 约定允许的形态），只断言 Succeeded。
            return;
        }

        var text = Assert.IsType<string>(error.GetValue(result));
        Assert.NotEmpty(text);
        if (errorSubstring is not null)
        {
            Assert.Contains(errorSubstring, text);
        }
    }

    /// <summary>警告按结构化列表携带：`Warnings`（或 `WarningList`）与期望序列按序精确相等。</summary>
    public static void ShouldCarryWarnings(this object result, params string[] expected)
    {
        var property = Property(result, "Warnings") ?? Property(result, "WarningList")
            ?? throw new InvalidOperationException($"信封 {result.GetType().Name} 未声明 Warnings / WarningList 属性");
        var actual = Assert.IsAssignableFrom<IReadOnlyList<string>>(property.GetValue(result));
        Assert.Equal(expected, actual);
    }

    private static PropertyInfo? Property(object result, string name) =>
        result.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);

    private static PropertyInfo Require(object result, string name) =>
        Property(result, name)
            ?? throw new InvalidOperationException($"信封 {result.GetType().Name} 缺少 {name} 属性（MAINT-10 两要素约定）");
}
