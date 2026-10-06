# 数据格式与迁移

本文说明机器级配置、备份行为和从旧 PowerShell / WPF 版本升级的路径。主要实现位于 `GameOptimizer.Core.Settings` 和 `GameOptimizer.Windows.IO`。

## 数据位置与所有权

| 数据 | 位置 | 所有者 / 访问权限 |
| --- | --- | --- |
| 机器级配置 | `%ProgramData%\GameOptimizer\games.json` | GUI 与 Worker 共用；普通 Users 只读 |
| GUI 日志 | `%ProgramData%\GameOptimizer\logs\gui.log` | GUI 进程 |
| Worker 日志 | `%ProgramData%\GameOptimizer\logs\worker.log` | WMI Worker 与维护命令 |
| IFEO 快照 | `HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup` | Windows 适配器用于恢复本工具写入的值 |
| 原活动电源方案 | 由 `PowerPlanStateStore` 保存 | 删除本工具方案时用于还原 |

`ProgramDataLocations` 为 App 和 Worker 提供统一路径。安装器将 ACL 设置为 SYSTEM / Administrators 完全控制、Users 只读 / 执行，并关闭继承。首次运行供应器仅在创建目录时应用此 ACL，不会修复已存在目录的 ACL。

`FileLoggerProvider` 使用 UTF-8 无 BOM，并在日志达到 5 MB 时滚动。日志页显示当前日志；如调查需要更早事件，应保留滚动日志文件。

## 当前 `games.json` 格式

根对象包含 `schemaVersion: 1`、`games` 数组和 `antiCheat` 数组。根属性为小驼峰，条目属性为 PascalCase。

```json
{
  "schemaVersion": 1,
  "games": [
    {
      "Name": "Example Game",
      "Process": "ExampleGame.exe",
      "Cpu": 3,
      "Io": 3
    }
  ],
  "antiCheat": [
    {
      "Name": "Example Anti-cheat",
      "Process": "ExampleAntiCheat.exe",
      "Priority": "Idle"
    }
  ]
}
```

上例中的名称是占位符。`Cpu` 和 `Io` 是对应 Windows IFEO 语义的数值枚举；有效 CPU 值为 1–6，有效 I/O 值为 0–3。`antiCheat.Priority` 当前写为枚举名称，读取时也兼容有效的数值枚举值。反作弊优先级不包含 `Realtime`。

`GameSettingsValidator` 拒绝空白名称 / 进程名和越界优先级。读取时会跳过无效条目并记录警告，不会因此丢弃其他有效条目。构造 WMI 查询时，没有 `.exe` 后缀的进程名会自动补后缀。

## 读取、写入和备份行为

- 文件不存在时使用 `DefaultSettings` 内置列表；仅因读取回退，不会自动把默认项写入磁盘。
- 读取器允许 JSON 注释和尾随逗号。根对象若使用其他 schema 版本，会发出警告并按当前字段尝试解析；这不构成通用的向前兼容保证。
- 保存时写入 UTF-8 无 BOM、保留非 ASCII 字符，先写入同目录临时文件，再替换目标文件。
- 可识别的旧数组格式会转换为当前根对象格式；写入迁移结果前先备份原文件为 `games.json.Legacy-<timestamp>.bak`。
- 语法损坏的 JSON 会备份为 `games.json.Invalid-<timestamp>.bak`；原文件不被覆盖，读取回退到内置默认。
- 根节点不支持、文件不可读或没有有效条目时，会回退并说明原因。不要认为每种回退情况都会生成“损坏 JSON”备份。
- 配置属于用户数据。保存或迁移失败不得静默地用部分结果覆盖原文件。

## 旧版用户配置导入

`LegacyUserSettingsLocator` 会从旧版每用户目录以及旧安装目录中查找 `games.json` 候选。导入器按以下规则处理：

1. 若 ProgramData 目标文件已存在，则跳过导入；机器级配置是唯一权威配置，不会被旧用户文件覆盖。
2. 按文件修改时间从新到旧处理有效候选。
3. 每个候选通过相同 JSON / 旧数组读取逻辑解析；不可用候选跳过并记录备注。
4. 游戏和反作弊条目按 `Process` 不区分大小写去重；修改时间较新的候选优先，冲突写入备注供人工复核。
5. 合并结果成功写入 ProgramData 后，才把成功使用的来源文件在原目录改名为 `games.json.migrated-<owner>-<timestamp>.bak`。
6. 导入或改名备份失败都要记录；不得删除原始来源文件。

导入在首次窗口显示前完成，避免用户先编辑内置默认列表并覆盖尚未导入的设置。旧日志不会迁移；原 `optimizer.log` 留在旧位置。

## WMI 迁移与升级顺序

升级过程中存在两个阶段，必须一起理解：

```mermaid
sequenceDiagram
  participant Setup as NSIS 安装器
  participant Worker as Worker migrate-wmi
  participant App as App 首次启动
  participant Importer as 旧配置导入器
  participant WMI as 本工具 WMI 订阅
  Setup->>Worker: 删除旧入口文件前执行 migrate-wmi
  Worker->>WMI: 将旧脚本订阅换成 Worker 回调
  Worker-->>Setup: 返回退出码
  Note over Setup: 仅退出码为 0 时删除旧入口文件
  App->>Importer: 仅当 ProgramData 文件不存在时导入旧配置
  App->>App: 导入结束后显示窗口
  App->>WMI: 后台执行旧订阅迁移
  App->>WMI: 若刚导入配置，则刷新已启用订阅
```

安装器迁移阶段的目的是：只有旧订阅替换成功后才删旧脚本，避免回调断链。该阶段机器级配置可能尚不存在，因此迁移器可能使用内置默认项。App 首次启动导入旧配置后，会按最终配置刷新已启用订阅。

这里有一个尚需收口的契约顺序问题：`AGENTS.md` 将迁移顺序冻结为**导入配置 → 迁移旧 WMI → 重建已启用订阅**，而 NSIS 会在 App 能导入旧用户配置前先执行一次 WMI 迁移。App 首次启动又按导入 → 迁移 → 条件刷新处理。仅凭本文不得擅自改写实现；需确认安装器前置迁移的安全门语义、首次启动后的最终 WQL 是否与导入配置一致，并同步调整代码 / 测试或冻结约束。此项列在[工程评审计划](engineering-review-execution-plan-2026-10-06.md)中。

失败行为是有意设计：只有 `migrate-wmi` 返回 0，NSIS 才删除旧入口；失败时保留旧脚本并把原因写入 `worker.log`，以便旧版本仍能触发回调。迁移依赖 `KnownIdentifiers` 中保留的兼容名称和旧订阅发现器。

## 还原与卸载

- IFEO 快照保存 `CpuPriorityClass`、`IoPriority` 的原始存在状态、值和注册表类型。还原只改这两个值；没有本工具备份时不视为本工具拥有。
- 电源计划服务在激活本工具方案前保存当前活动方案；移除时优先恢复仍然存在的原方案，否则按实现规则回退“平衡”。若无法读取当前活动方案，则取消删除。
- 删除二进制前，Worker 卸载用例先精确删除本工具 WMI 订阅、还原 IFEO 快照并删除本工具电源方案。
- 随后安装器询问是否删除 ProgramData 配置和日志。选择“否”会保留，以便重装沿用配置。

系统对象的所有权规则见[Windows 系统集成](system-integration.md)；恢复排查见[故障排查](troubleshooting.md)。
