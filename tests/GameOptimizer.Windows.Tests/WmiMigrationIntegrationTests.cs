using System.Management;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;
using GameOptimizer.Windows.SystemInterop;
using Xunit;
using Xunit.Abstractions;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// P4 旧订阅迁移的真实 WMI 集成验证。含写操作（自建唯一命名的测试对象并在 finally 中清理），
/// 按执行纪律（计划 §6：破坏性/系统级验收只在隔离环境执行）用 GAMEOPTIMIZER_ITEST=1 门控。
/// 安全边界：测试订阅的 WQL 只匹配恒不存在的进程名，且消费者指向不存在的脚本，即使意外触发也无副作用。
/// 验证内容：脚本引用识别（FindReferencing）、精确清理（Remover）、
/// 消费者 WorkingDirectory / CommandLineTemplate 的写入与读取（Inspect 状态字段）。
/// </summary>
public sealed class WmiMigrationIntegrationTests
{
    private const string TestScriptMarker = "gameoptimizer-itest-fake.ps1";
    private const string LegacyFilterName = "GOITestLegacyFilter";
    private const string LegacyConsumerName = "GOITestLegacyConsumer";
    private const string WorkingDirFilterName = "GOITestWorkingDirFilter";
    private const string WorkingDirConsumerName = "GOITestWorkingDirConsumer";
    private const string NeverMatchingQuery =
        "SELECT * FROM __InstanceCreationEvent WITHIN 5\n"
        + "WHERE TargetInstance ISA 'Win32_Process'\n"
        + "AND (TargetInstance.Name = 'GO-ITest-Nonexistent-Process-XYZ')";

    private readonly ITestOutputHelper _output;

    public WmiMigrationIntegrationTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void LegacyFinder_FindsAndPreciselyRemovesScriptReferencingSubscription()
    {
        if (!IntegrationEnabled)
        {
            _output.WriteLine("SKIPPED：需要 GAMEOPTIMIZER_ITEST=1（隔离环境执行）");
            return;
        }

        var scope = new ManagementScope(@"root\subscription");
        try
        {
            CreateTestSubscription(scope,
                filterName: LegacyFilterName,
                consumerName: LegacyConsumerName,
                commandLine: $"PowerShell -ExecutionPolicy Bypass -WindowStyle Hidden -File \"C:\\Program Files\\GameOptimizer\\SetAntiCheatOptimizer.ps1\" -Silent");

            var finder = new LegacyWmiSubscriptionFinder();
            var found = finder.FindReferencing(KnownIdentifiers.LegacyPowerShellScriptName);

            var record = Assert.Single(found.Where(r => r.ConsumerName == LegacyConsumerName).ToList());
            Assert.Contains(TestScriptMarker, record.ConsumerCommandLine, StringComparison.OrdinalIgnoreCase);
            var filter = Assert.Single(record.Filters);
            Assert.Equal(LegacyFilterName, filter.Name);

            var removed = finder.Remove(record);
            Assert.True(removed.Succeeded, removed.Error);

            // 消费者与其筛选器（已无绑定引用）被移除；引用二者的绑定不再存在（不误伤其他绑定）。
            Assert.Null(GetInstance(scope, "__EventFilter", LegacyFilterName));
            Assert.Null(GetInstance(scope, "CommandLineEventConsumer", LegacyConsumerName));
            Assert.Equal(0, CountBindingsReferencing(scope, LegacyFilterName, LegacyConsumerName));
            _output.WriteLine("旧订阅（消费者+筛选器+绑定）已精确移除");
        }
        finally
        {
            CleanupTestSubscription(scope, LegacyFilterName, LegacyConsumerName);
        }
    }

    [Fact]
    public void WmiSubscriptionManager_Create_PersistsWorkingDirectoryAndIsReadBack()
    {
        if (!IntegrationEnabled)
        {
            _output.WriteLine("SKIPPED：需要 GAMEOPTIMIZER_ITEST=1（隔离环境执行）");
            return;
        }

        var callback = WorkerCallbackCommand.Create(
            @"C:\Program Files\GameOptimizer\Worker\GameOptimizer.Worker.exe",
            KnownIdentifiers.WorkerCommandOptimizeGameAffinity);
        var manager = new WmiSubscriptionManager();
        try
        {
            var created = manager.Create(new WmiSubscriptionRequest
            {
                FilterName = WorkingDirFilterName,
                ConsumerName = WorkingDirConsumerName,
                Query = NeverMatchingQuery,
                ConsumerCommandLineTemplate = callback.CommandLine,
                WorkingDirectory = callback.WorkingDirectory,
            });
            Assert.True(created.Succeeded, created.Error);

            var state = manager.Inspect(WorkingDirFilterName, WorkingDirConsumerName);
            Assert.True(state.IsComplete, "filter/consumer/binding 三要素应完整");
            Assert.Equal(callback.CommandLine, state.ConsumerCommandLine);
            Assert.Equal(NeverMatchingQuery, state.FilterQuery);

            var consumer = GetInstance(new ManagementScope(@"root\subscription"), "CommandLineEventConsumer", WorkingDirConsumerName);
            Assert.NotNull(consumer);
            Assert.Equal(callback.WorkingDirectory, consumer!.GetPropertyValue("WorkingDirectory") as string);
            _output.WriteLine($"WorkingDirectory 已持久化：{state.ConsumerCommandLine}");
        }
        finally
        {
            manager.Remove(WorkingDirFilterName, WorkingDirConsumerName);
        }
    }

    private static bool IntegrationEnabled =>
        Environment.GetEnvironmentVariable("GAMEOPTIMIZER_ITEST") == "1";

    private static void CreateTestSubscription(ManagementScope scope, string filterName, string consumerName, string commandLine)
    {
        var filterClass = new ManagementClass(scope, new ManagementPath("__EventFilter"), null);
        var filter = filterClass.CreateInstance();
        filter["Name"] = filterName;
        filter["EventNamespace"] = @"root\cimv2";
        filter["QueryLanguage"] = "WQL";
        filter["Query"] = NeverMatchingQuery;
        filter.Put();

        var consumerClass = new ManagementClass(scope, new ManagementPath("CommandLineEventConsumer"), null);
        var consumer = consumerClass.CreateInstance();
        consumer["Name"] = consumerName;
        consumer["CommandLineTemplate"] = commandLine;
        consumer.Put();

        var bindingClass = new ManagementClass(scope, new ManagementPath("__FilterToConsumerBinding"), null);
        var binding = bindingClass.CreateInstance();
        binding["Filter"] = filter.Path;
        binding["Consumer"] = consumer.Path;
        binding.Put();
    }

    private static ManagementBaseObject? GetInstance(ManagementScope scope, string className, string? name)
    {
        var query = name is null
            ? new ObjectQuery($"SELECT * FROM {className}")
            : new ObjectQuery($"SELECT * FROM {className} WHERE Name = '{name.Replace("'", "''", StringComparison.Ordinal)}'");
        using var searcher = new ManagementObjectSearcher(scope, query);
        foreach (var instance in searcher.Get())
        {
            // 无 Name 过滤时按类全量查询（绑定类没有 Name 属性），有结果即视为仍存在。
            return instance;
        }

        return null;
    }

    /// <summary>统计仍引用指定 filter 或 consumer 的绑定数（验证精确移除；不影响其他订阅）。</summary>
    private static int CountBindingsReferencing(ManagementScope scope, string filterName, string consumerName)
    {
        var count = 0;
        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM __FilterToConsumerBinding"));
        foreach (var binding in searcher.Get().Cast<ManagementBaseObject>())
        {
            var filterRef = binding.GetPropertyValue("Filter") as string;
            var consumerRef = binding.GetPropertyValue("Consumer") as string;
            if ((filterRef?.Contains(filterName, StringComparison.OrdinalIgnoreCase) ?? false)
                || (consumerRef?.Contains(consumerName, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>尽力清理测试对象（正常路径由被测代码移除；此处兜底保证不残留）。</summary>
    private static void CleanupTestSubscription(ManagementScope scope, string filterName, string consumerName)
    {
        foreach (var binding in Enumerate(scope, "__FilterToConsumerBinding").ToList())
        {
            var filterRef = binding.GetPropertyValue("Filter") as string;
            var consumerRef = binding.GetPropertyValue("Consumer") as string;
            if ((filterRef?.Contains(filterName, StringComparison.OrdinalIgnoreCase) ?? false)
                || (consumerRef?.Contains(consumerName, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                TryDelete(binding);
            }
        }

        foreach (var consumer in Enumerate(scope, "CommandLineEventConsumer").ToList())
        {
            if (string.Equals(consumer.GetPropertyValue("Name") as string, consumerName, StringComparison.Ordinal))
            {
                TryDelete(consumer);
            }
        }

        foreach (var filter in Enumerate(scope, "__EventFilter").ToList())
        {
            if (string.Equals(filter.GetPropertyValue("Name") as string, filterName, StringComparison.Ordinal))
            {
                TryDelete(filter);
            }
        }
    }

    private static IEnumerable<ManagementBaseObject> Enumerate(ManagementScope scope, string className)
    {
        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM {className}"));
        foreach (var instance in searcher.Get())
        {
            yield return instance;
        }
    }

    private static void TryDelete(ManagementBaseObject instance)
    {
        try
        {
            ((ManagementObject)instance).Delete();
        }
        catch (Exception)
        {
            // 兜底清理尽力而为。
        }
    }
}
