using Microsoft.Win32;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 注册表根访问抽象（HKLM；评审 TEST-03 接缝）：路径语义与 <see cref="Registry.LocalMachine"/> 一致。
/// 真实实现 <see cref="IfeoRegistryAccess"/> 逐方法委托 Microsoft.Win32；测试注入内存替身，
/// 在不触碰真实注册表的前提下验证 <see cref="IfeoPriorityStore"/> 的"写入 → 快照 → 还原 → 备份清理"全链路。
/// </summary>
internal interface IIfeoRegistryRoot
{
    /// <summary>打开既有键；不存在返回 null（writable 仅决定写权限，不影响存在性语义）。</summary>
    IRegistryKeyHandle? OpenSubKey(string path, bool writable);

    /// <summary>打开或创建键（父路径按需创建），永不返回 null。</summary>
    IRegistryKeyHandle CreateSubKey(string path, bool writable);

    /// <summary>删除子键；不存在且 throwOnMissingSubKey=false 时静默返回；目标含子键时抛出（与 RegistryKey 语义一致）。</summary>
    void DeleteSubKey(string path, bool throwOnMissingSubKey);
}

/// <summary>注册表键句柄抽象：即 IfeoPriorityStore 用到的 RegistryKey 值 / 子键读写成员子集。</summary>
internal interface IRegistryKeyHandle : IDisposable
{
    /// <summary>
    /// 读取值的原始内容：REG_EXPAND_SZ **不展开**环境变量（IFEO-03 —— 快照与逐字还原要求未展开原文；
    /// 事实读取只消费 DWORD、呈现层不接收字符串，没有调用方需要展开形态）。
    /// </summary>
    object? GetValue(string name);

    /// <summary>读取值类型；值不存在时抛出（调用方捕获后按 String 回退，与 RegistryKey 语义一致）。</summary>
    RegistryValueKind GetValueKind(string name);

    void SetValue(string name, object value, RegistryValueKind kind);

    void DeleteValue(string name, bool throwOnMissingValue);

    int SubKeyCount { get; }

    int ValueCount { get; }

    IReadOnlyList<string> GetSubKeyNames();

    /// <summary>打开子键；不存在返回 null。</summary>
    IRegistryKeyHandle? OpenSubKey(string name, bool writable);

    /// <summary>打开或创建子键，永不返回 null。</summary>
    IRegistryKeyHandle CreateSubKey(string name, bool writable);

    void Close();
}

/// <summary><see cref="IIfeoRegistryRoot"/> 的真实实现：逐方法委托 Microsoft.Win32（internal，测试经接缝替换）。</summary>
internal sealed class IfeoRegistryAccess : IIfeoRegistryRoot
{
    public IRegistryKeyHandle? OpenSubKey(string path, bool writable) =>
        Registry.LocalMachine.OpenSubKey(path, writable) is { } key ? new RegistryKeyHandle(key) : null;

    public IRegistryKeyHandle CreateSubKey(string path, bool writable) =>
        new RegistryKeyHandle(Registry.LocalMachine.CreateSubKey(path, writable));

    public void DeleteSubKey(string path, bool throwOnMissingSubKey) =>
        Registry.LocalMachine.DeleteSubKey(path, throwOnMissingSubKey);

    private sealed class RegistryKeyHandle(RegistryKey key) : IRegistryKeyHandle
    {
        // IFEO-03：REG_EXPAND_SZ 不展开 —— 单参默认 GetValue 会把 %...% 展开成字面值，
        // 快照（含 Foreign 接管）与备份读回都会丢失未展开原文，还原写回展开字面量，
        // 违背约束 2 的"逐字还原"。必须用三参重载显式传默认值 null —— 两参形式是
        // GetValue(name, object defaultValue)，枚举会被当作默认值（缺失值返回枚举而非 null）。
        public object? GetValue(string name) => key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);

        public RegistryValueKind GetValueKind(string name) => key.GetValueKind(name);

        public void SetValue(string name, object value, RegistryValueKind kind) => key.SetValue(name, value, kind);

        public void DeleteValue(string name, bool throwOnMissingValue) => key.DeleteValue(name, throwOnMissingValue);

        public int SubKeyCount => key.SubKeyCount;

        public int ValueCount => key.ValueCount;

        public IReadOnlyList<string> GetSubKeyNames() => key.GetSubKeyNames();

        public IRegistryKeyHandle? OpenSubKey(string name, bool writable) =>
            key.OpenSubKey(name, writable) is { } child ? new RegistryKeyHandle(child) : null;

        public IRegistryKeyHandle CreateSubKey(string name, bool writable) =>
            new RegistryKeyHandle(key.CreateSubKey(name, writable));

        public void Close() => key.Close();

        public void Dispose() => key.Dispose();
    }
}
