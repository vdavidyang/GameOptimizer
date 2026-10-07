namespace GameOptimizer.App.Tests.TestInfrastructure;

/// <summary>
/// fire-and-forget 的 ViewModel 操作（开关转发 / 独占执行）没有可等待句柄，
/// 以短轮询等待其收敛；所有底层操作均为内存操作，收敛在微秒级，超时只反映真实挂死。
/// </summary>
internal static class TestWait
{
    public static async Task UntilAsync(Func<bool> condition, string description, int timeoutMs = 10_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"等待超时：{description}");
            }

            await Task.Delay(10);
        }
    }
}
