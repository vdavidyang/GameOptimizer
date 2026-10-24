using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 真实系统集成测试入口（TEST-04）：未设置 GAMEOPTIMIZER_ITEST=1 时在发现期把用例标记为 skipped，
/// 让测试报告如实显示"未执行"，而不是空方法执行后计为通过；设置后照常运行。
/// </summary>
public sealed class IntegrationFactAttribute : FactAttribute
{
    public IntegrationFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("GAMEOPTIMIZER_ITEST") != "1")
        {
            Skip = "需要 GAMEOPTIMIZER_ITEST=1（隔离环境执行）";
        }
    }
}
