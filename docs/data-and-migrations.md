# 数据格式与迁移

> 状态：现行规范；配置格式、写入单元与迁移顺序以源码和本文为准。

本文说明机器级配置、备份行为和从旧 PowerShell / WPF 版本升级的路径。主要实现位于 `GameOptimizer.Core`（`Settings` / `Profiles` / `Snapshot` / `Events` / `Logging` 命名空间）与 `GameOptimizer.Windows` 的 `GameOptimizer.Windows.IO` 命名空间（文件系统适配器）。

> 最后核对：2026-12-31（已对照源码复核数据文件清单、profiles.json 锁与版本控制、scenario-state.json 耐久写与损坏隔离、导入/备份复核、IFEO 备份完成标记）。

## 数据位置与所有权

| 数据 | 位置 | 所有者 / 访问权限 |
| --- | --- | --- |
| 机器级配置 | `%ProgramData%\GameOptimizer\games.json` | GUI 与 Worker 共用；普通 Users 只读 |
| 配置写入锁 | `%ProgramData%\GameOptimizer\games.json.lock` | `JsonGameSettingsStore` 写入 `games.json` 时的跨进程锁文件：无配置内容、长期保留、继承数据目录 ACL；持有句柄即持有锁，不要手工删除 |
| 安装清单 | `%ProgramData%\GameOptimizer\install-manifest.json` | NSIS 在安装 / 升级时合并的 `schemaVersion: 1` 文件登记；由数据目录 ACL 保护，普通 Users 只读；安装目录内的 `install-manifest.ps1` 负责清单的创建 / 合并 / 登记 / 校验 / 修复 / 删除（安装时 NSIS 调用 `Merge` / `Register`，卸载时调用 `Remove`） |
| 场景配置档 | `%ProgramData%\GameOptimizer\profiles.json` | GUI 管理；Worker 的游戏启动/退出自动场景回调也会读取并在切档时写回（含“上一档”槽与当前档标记）；继承数据目录 ACL，普通 Users 只读 |
| 自动场景状态 | `%ProgramData%\GameOptimizer\scenario-state.json` | Worker 游戏启动/退出自动场景切换维护（活动档 / 记录的进入前活动档 ID / 参与进程名快照）；写入经同目录 `scenario-state.json.lock` 短锁 + `DurableFile` 落盘原子替换，`Clear` 在锁内删除且幂等；空文件 / 0 字节 / 损坏 JSON 隔离重命名为 `.corrupt-<时间>-<GUID>` 后按安全空状态返回（不抛异常），共享占用 / ACL 拒绝等 IO 失败重试后仍报错由上层折算零写入；继承数据目录 ACL |
| Broker 请求去重标记 | `%ProgramData%\GameOptimizer\broker-replay\<requestId>.request` | Worker `broker` 命令的一次性请求去重标记；过期标记自动清理 |
| GUI 日志 | `%ProgramData%\GameOptimizer\logs\gui.log` | GUI 进程 |
| Worker 日志 | `%ProgramData%\GameOptimizer\logs\worker.log` | WMI Worker 与维护命令 |
| 优化事件记录 | `%ProgramData%\GameOptimizer\logs\optimize-events.jsonl` | Worker 回调追加；GUI 默认只读，例外是 IFEO 自愈追加 `ifeo-drift-repair` 行 |
| 状态快照 | `%ProgramData%\GameOptimizer\snapshots\state-<时间戳>.json`（基线为 `state-baseline-<时间戳>.json`） | GUI 快照卡片与 Worker `export-state` 写入，GUI / `restore-state` / `verify-state` 读取；托管目录按写入时间倒序保留前 10 份窗口（基线文件永不删除但占窗口位置，详见下文）；继承数据目录 ACL，普通 Users 只读 |
| IFEO 快照 | `HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup`（64 位视图） | Windows 适配器用于恢复本工具写入的值；安装器的 `InstallDir` / 卸载项同在此视图，旧版 32 位 `WOW6432Node` 键在安装 / 卸载时按精确名清理 |
| 原活动电源方案 | 由 `PowerPlanStateStore` 保存 | 删除本工具方案时用于还原 |

`ProgramDataLocations` 为 App 和 Worker 提供统一路径。安装器将 ACL 设置为 SYSTEM / Administrators 完全控制、Users 只读 / 执行，并关闭继承；清单写入前 ACL 加固失败会以安装清单错误退出，不注册卸载项。`DataDirectoryProvisioner` 在 App 与 Worker 每次启动校验同一基线并修复漂移：目录缺失时以安全描述符一步创建，已存在时按基线重写（基线外的 Allow 授权被移除、缺失的基线授权被补齐，`games.json` 的独立 / 受保护 DACL 恢复为继承），已达标时零写入，修复动作与修复前漂移写入日志。安装器的 `icacls` 与供应器的 `CreateHardenedSecurity` 都**声明**继承适用于容器与子对象（`(OI)(CI)` / `ObjectInherit`），按该声明，后来才首次写入 `logs\` 的文件（如优化事件记录）应取得同一加固口径、无需逐文件设置；这条继承关系本身尚未在真机取证，取证点见 [开放风险登记表条目 11](development/open-risks.md)。

`FileLoggerProvider` 使用 UTF-8 无 BOM，并在日志达到 5 MB 时滚动，保留 `.1` / `.2` 两份备份；追加由共享的 `ReliableFileAppender` 承担，口径如下：

- "大小检查 → 轮转 → 追加"全过程由同目录锁文件（`<日志>.lock`，独占句柄、长期保留、不参与轮转）串行——轮转不再发生在跨进程追加句柄之外，两个进程同时冲过轮转阈值不会重复轮转或覆盖代际；锁等待有界（默认约 500 ms，与追加重试预算同量级），拿不到锁时明确失败并计入可见统计，不无限阻塞回调。
- 写句柄以 `FileShare.Read` 打开；日志读方以 `FileShare.ReadWrite | FileShare.Delete` 打开，因此读者可以继续读取且不阻断 Windows 重命名。轮转和追加遇到外部独占持有者时按 20 × 25 ms 有界重试，耗尽即记失败并放弃本次写入——不抛出、不写半行；轮转失败继续追加原文件。
- 日志锁是叶子锁：持有期间从不获取 `games.json.lock` 或 WMI 的 `Global\GameOptimizer.SystemState`，锁文件随数据目录的 `(OI)` 继承获得 ACL。
- 写失败不再完全静默：进程内维护成功 / 失败 / 轮转失败计数，下一次成功写入会先落一行 `[WARN] [GameOptimizer.Log] 日志写入失败 N 次（最近一次：…）`（轮转失败同理），Worker `selfcheck` 另以 `selfcheck[日志写入]` 分节报告本进程的计数；但进程在下次写入前就退出时，计数只存在于内存（永久不可写的目录没有外部 fallback 通道，见[开放风险登记表条目 40](development/open-risks.md)）。
- 日志页显示当前日志；如调查需要更早事件，应保留滚动日志文件。

## 优化事件记录

无人值守回调的结局除了写在 `worker.log` 的中文文本行里，还追加一份**结构化**记录，供"优化事件"页只读呈现。格式是一行一条 JSON（UTF-8 无 BOM、非 ASCII 不转义），保留原五个基础字段；以 version=2 和可选扩展兼容演进，旧行无需重写：

```json
{"timestamp":"2026-10-08T16:20:31.0000000+08:00","operation":"optimize-anticheat","target":"SGuard","processId":4021,"status":"Succeeded"}
```

| 字段 | 取值 | 说明 |
| --- | --- | --- |
| `timestamp` | 往返格式（含本地偏移） | 事件写入时刻 |
| `operation` | `optimize-anticheat` / `optimize-game-affinity` / `restore-power-plan` / `activate-power-plan` / `ifeo-drift-repair` | 前四者即 `KnownIdentifiers` 里的回调命令名，字节稳定、与区域无关；两条电源计划回调各只写一条回调整体行。`ifeo-drift-repair`**不是 Worker 命令**——是 App 启动维护的 IFEO 漂移自愈启用后对每项判断追加的行（默认关闭仍零查询、零事件），登记于 `KnownIdentifiers` 并注明写入方 |
| `target` | 配置条目名 | 空串表示"本次回调整体"（整体拒绝：环境结构性不支持或配置不可读，均未触碰任何进程；游戏退出还原与游戏启动激活固定为空串） |
| `processId` | 整数 | 未定位到进程时为 `0`（两条电源计划回调固定为 `0`） |
| `status` | `OperationStatus` 成员名 | `Succeeded` / `Skipped` / `Failed` / `EnumerationFailed`；两条电源计划回调按结局映射：恢复成功（含回退“平衡”）与激活成功记 `Succeeded`，各类跳过（含方案缺失 / 已是活动方案）记 `Skipped`，检查或写入失败记 `Failed` |

- **刻意不含中文消息**：Core 用例返回的 `Message` 只进 `worker.log`。事件文件因此不是界面本地化的障碍，也不构成对用例文案的程序化消费。呈现文案由 App 侧从结构化字段映射。
- 大小上限与轮转备份与统一日志一致：5 MB、保留 `.1` / `.2`（同一个 Worker 在同一个目录里写两个文件，两套轮转语义必须相同）。
- **追加经与统一日志共用的 `ReliableFileAppender`**（跨进程锁文件、写方 `FileShare.Read`、读方 `FileShare.ReadWrite | FileShare.Delete`、有界重试、轮转与追加同临界区、从不抛出），串行 / 重试 / 轮转口径在[数据位置与所有权](#数据位置与所有权)节单点维护，此处不复述。事件记录侧特有的两条事实：读方可在轮转期间继续读取，回调追加与“优化事件”页刷新互不挤掉；追加失败只留 `worker.log` 警告、不改回调退出码——权威记录仍是日志。
- **写入方不限于 Worker**：App 启动维护的 IFEO 漂移自愈（默认关）也向本文件追加 `ifeo-drift-repair` 行——经同一 `IOptimizationEventLog` 抽象与同一 `ReliableFileAppender` 串行口径（GUI 侧追加失败折算为 `gui.log` 警告与结果模型的 `EventAppendError`，不吞）；除该登记项外 GUI 仍只读。
- 读取侧对不可解析的行（并发追加被切断的尾行、轮转中断的残行、不认识的 `status` 值）按"没有这条事件"处理，不猜结局；文件打不开则如实失败——"读不到"不等于"没有事件"（同一错误口径）。读取采用尾部块读：按块从文件尾倒读、只解析最后 N 行（UTF-8 多字节跨块由"合并后解码"保证），当前文件不足 N 行时补读 `.1` 轮转备份的尾部（`.2` 及更早的备份超出"最近事件"面板的目的，不补读）；行槽口径（空行 / 坏行占槽）与逐行读取一致。
- 该文件属"配置与日志"目录内容，卸载时随 `%ProgramData%\GameOptimizer` 整体保留或删除（安装器询问用户，默认保留），`UninstallCleanupService` 不逐文件处理。
- 格式由 `GameOptimizer.Core.Events.JsonOptimizationEventLog` 拥有（与 `JsonGameSettingsStore` 同一形态：Core 掌握格式与文件读写，路径来自 `IGameDataLocations`）。字段名是机器级数据契约，改名即改格式。
- **读侧会话分组不改文件**：`OptimizationEventSessions` 只对调用方传入的已读尾部事件做纯函数分组，规则版本为 `GroupingRulesVersion = 1`，空闲窗口 120 秒。规则是"时间窗切段 + 会话内目标聚类"：相邻事件间隔超过窗口即新会话，会话内按目标首次出现顺序聚类；回调整体行（目标为空）归入它落入的会话。分组不解析消息文本、不推断"游戏结束"、不回填历史；页头与卡片如实标注"约 N 分钟"空闲窗口，规则版本（`v1`）标在 Markdown 导出文件头。文件格式与写入路径零变化。
- **读侧时间窗统计不改文件**：`OptimizationEventStatistics.Summarize` 对同一批已读尾部事件做纯函数聚合（近 7 / 30 天按回调命令分列的结局计数 + 复用 `OptimizationEventSessions` 分组取"最近一次会话"），失败计数沿用 `IsFailure` 口径。统计只覆盖传入尾部（不回填历史），窗口边界含端点；呈现层（优化记录统计卡）只含计数与命令名，PID 与目标明细保留在会话卡片层（不新增记录字段）。文件格式与写入路径零变化、不新增文件或字段。
- **读侧会话摘要与会话报告导出不改文件**：`OptimizationEventSessions.Summarize` 对单个会话做纯函数聚合（结局计数与枚举失败单列、非空目标数、不同非零 PID 的"涉及进程数"、回调整体行数；原因与策略来自可选扩展，历史行显示未采集），不改分组规则（`GroupingRulesVersion` 仍为 1）。导出把当前已读尾部按会话写成 Markdown（UTF-8 无 BOM）或 CSV（UTF-8 带 BOM）的用户自选文件——内容与页面所见同源（PID 脱敏跟随页面开关），写入经共享原子写入单元，零系统写入、尚无事件记录不落盘。导出跟随当前筛选并增补详情列，不新增机器级文件。
- **读侧回调心跳不改文件**：`OptimizationHeartbeat.Summarize` 对同一批已读尾部事件做纯函数聚合（每个回调命令最近一次成功时刻 / 最近一次事件时刻 / 事件与成功计数，按调用方给定顺序输出），阈值判定为"超过阈值才算长期未触发"（恰好等于仍正常）。状态页一次有界尾读（500 条）；偏好关闭、配置不可用或未请求时零读取。未期望命令（订阅未开启 / 无目标）只呈现为"未启用"，不参与健康提醒；读取失败如实折算不可用，不折算成"从未触发"。文件格式与写入路径零变化、不新增文件或字段。

### 可解释时间线扩展

基础字段名与 status 含义不变；新生产者显式写 `version: 2`，可选 `source`（Worker / App）、`correlationId`（每次调用随机 GUID，32 位 N 格式）、`explanation`。旧读取器忽略新增字段，仍能读取动作结局，但无法解释原因、关联或耗时；新读取器保留旧行、缺字段不补造。未知 version 保留基础五字段而忽略扩展；未知原因 / 动作码或损坏的 explanation 将整块详情降为未知，基础结局保留；基础格式坏行与截断尾行跳过。没有日志迁移或影子事件库。在同一 `explanation` 内追加可选 `startupToActionMs`：旧记录缺字段保持 null，读取端按 0..2592000000（30 天）校验，越界按未采集。

`explanation` 只允许结构化枚举与数值，无错误消息、完整路径、用户名、命令行或凭据：

| 字段 | 固定语义 |
| --- | --- |
| `action` | Callback / LoadConfiguration / LocateProcess / VerifyIdentity / Priority / Affinity / PowerThrottling / MemoryPriority / RestorePowerPlan / ActivatePowerPlan / IfeoRepair / Truncated |
| `reason` | 稳定原因码，来源于决策位置，见下文；缺失或 Unknown 不能按 PID 或 status 猜测 |
| `durationMs` | 单调 Stopwatch 动作耗时，毫秒，最多三位小数，0..86400000；未采集为 null，不是游戏时长或性能收益 |
| `startupToActionMs` | 进程启动 → 动作写入的时延，毫秒，最多三位小数，0..2592000000；仅成功动作记录，启动时间不可读 / 历史记录为 null，不是动作耗时或性能收益 |
| `policySource` | Global（反作弊 / 调度提示）/ Inherited（游戏继承）/ Override（单游戏覆盖） |
| `requestedPolicy` / `appliedPolicy` | Standard / HybridAware；只记录已有策略，不新增算法 |
| `fallback` | TopologyUnavailable / TopologyReadFailed / TopologyIncomplete / NotHybrid / MultipleGroups / EmptyMasks |
| `schedulingPolicyReason` | 已有回调读到调度提示关闭时，在原动作行上附 PolicyOff；不为关闭功能制造动作或能力探测 |
| `omittedEvents` | 超过批次上限时被省略的动作数，只在 Truncated 行出现 |

原因码：Applied、ConfigUnavailable、TargetRejected、IdentityRejected、IdentityUnavailable、EnumerationFailed、AccessFailed、Unsupported、PolicyOff、AlreadyTarget、AffinityFallback、ProcessNotRunning、EmptyAffinity、NoEligibleTargets、ForeignOwned、GameStillRunning、PlanNotActive、PlanMissing、ReadFailed、WriteFailed、BalancedFallback、LimitReached、Unknown。各码含义由命名对应的实际分支固定；显示文案可演进，禁止解析本地化日志生成原因。

动作粒度：反作弊优先级与亲和性分别记录（可观察先成功后失败）；游戏亲和性一条；进程定位 / 身份拒绝独立说明；启用的调度提示每 PID 两项；两条电源计划回调各一项（包含已有安全检查）；App IFEO 自愈每项判断一条。关联标识覆盖整次调用，独立于 PID、事件时间、目标名；120 秒近似会话规则仍为 v1。事件数是动作数，不能与旧版本的逐目标条数直接当作优化次数比较。

每次调用最多 256 条，超限后最后一槽替换为省略计数，系统操作继续；单行 UTF-8 至多 4096 字节（操作名至多 128 字符、目标至多 512 字符），超限整批拒写并沿既有日志通道报错。单次尾读最多 10000 行槽、每文件最多 4 MiB（当前 + .1）；超过字节窗口的旧行不保证可见。保留 8 KiB 倒读块、5 MB 轮转、两份备份、ACL 和跨进程追加锁。日志失败不改变优化结果、调用顺序或 Worker 退出码，不重试优化。

页面详情与 Markdown / CSV 共用呈现，筛选按目标、动作、原因、关联标识匹配；“隐藏进程 ID”开关同时应用于页面与两种导出。缺失信息显示“历史记录未采集”或“未采集或未知”，不声称已经知道跳过原因。默认关闭的 IFEO 自愈仍不读取配置、IFEO 或写事件。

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
      "Io": 3,
      "InstallRoot": "C:\\Games\\Example"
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

`GameSettingsValidator` 拒绝空白名称 / 进程名和越界优先级。读取时会跳过无效条目并记录警告，不会因此丢弃其他有效条目。共享映射先检查条目 Object 与优先级字段类型；null / 标量 / 数组条目、非数值的 Cpu / Io 或不合法 Priority 返回无效条目，不抛类型访问异常。`games` 与 `antiCheat` 都是**显式的空数组**（`[]`）时是合法空配置（`Ok`，可驱动系统写入，订阅随之禁用）；"条目存在但全部无效"、段缺失与根节点非对象仍按内容不可用处理。快照内容全部无有效条目时不可应用，profile 内嵌条目全部无效时跳过该档案（不转换成可应用的空配置），导入按逐项失败呈现。进程名去重（新增 / 编辑、导入预览与合并、本机发现、WQL 目标构造）统一使用 `GameSettingsSemantics.ProcessKey` —— 复用 WMI 查询的归一化（缺省 `.exe` 后缀，比较大小写不敏感），`game` 与 `game.exe` 视为同一映像、列表里最多一个条目；条目语义相等（导入的"同名同值 / 覆盖"与 `verify-state` 的配置核对）同样收敛为该类的单点实现，比较**全部生效字段**（名称、进程名、优先级、`InstallRoot`、三个覆盖与 `ScenarioProfileId`）。

**可选的进程身份约束（`schemaVersion` 保持 1）**：游戏与反作弊条目都可以带可选的
`InstallRoot`（绝对安装目录）。无约束的条目**不写出该字段**（旧格式文件往返逐字节不变，读取零警告）；
带约束时，运行时优化（反作弊优先级 / 游戏相关性）在改变进程前先经 Windows 适配器
（`QueryFullProcessImageName`）核验进程映像路径 —— 位于约束目录内（含子目录，目录边界对齐、
大小写不敏感）才优化；路径不可读或不匹配按 Skipped 跳过并留痕，**绝不静默退化为按进程名优化**。
`InstallRoot` 存在但非法（相对路径 / 含非法字符 / 超长）时整条条目无效（跳过并警告），保存入口
（新增 / 编辑 / 批量 / 导入）同样当场拒绝。约束只作用于**运行时**优化：IFEO 优先级写入仍按映像名
生效，同名进程仍会读取同一 IFEO 键（边界在配置页与使用指南写实）。**隐私**：约束值是本机绝对路径，
配置导出在生成文本前剥离 `InstallRoot`（条目照常导出，导入方得到"仅按进程名匹配"的等价条目）；
`profiles.json` 内嵌配置与状态快照是机器本地数据，约束原样保留。

**可选的每游戏策略覆盖（`schemaVersion` 保持 1）**：游戏条目（不含反作弊条目）可以带三个
可选覆盖字段——`AffinityPolicyOverride`（`Inherit` / `Standard` / `HybridAware`）、
`ExitRestoreParticipation`（`Inherit` / `Exclude`）、`LaunchActivationParticipation`（`Inherit` /
`Exclude`），都以枚举名称字符串写出。缺省（继承全局）的条目**不写出这些字段**（与 `GameSettingsJsonCodec` 同一套
往返口径，旧文件读取零警告）；字段存在但取值不是已定义的枚举名时整条条目无效（跳过并警告，与
`InstallRoot` 同一 fail-closed 口径，绝不按继承全局静默执行）。语义：亲和性覆盖按"条目覆盖 → 全局默认"
逐条目解析（覆盖只选择既有策略，不新增掩码构造算法，Standard 覆盖仍按现行规则执行、混合覆盖仍遵循亲和性回退规则）；两个
参与字段只支持"排除个别游戏"——被排除的游戏不进对应订阅的 WQL（全部被排除 = 订阅应禁用的独立文案），
退出还原的"全部已退出"判定也只等待参与游戏（被排除的游戏不得永久阻塞还原）。参与字段不携带机器本地
信息，配置导出**原样保留**（继承语义由导入方按自己的全局开关解读）；`profiles.json` 内嵌配置与状态
快照同原样保留。运行时优化（反作弊 / 游戏相关性）不受参与排除影响，仍覆盖全部已配置游戏。

**可选的场景配置档引用（`schemaVersion` 保持 1）**：游戏条目可带可选 `ScenarioProfileId`（`profiles.json` 中档案的 `id`），缺省不写出；非字符串或不符合 `ScenarioProfileReferencePolicy` 校验时该条目无效（跳过并警告）（反作弊条目无此字段）。它供 Worker 的游戏启动/退出回调自动切换场景档案（见[系统集成 · 按游戏自动场景切换](system-integration.md#按游戏自动场景切换)）；配置导入合并比较、`verify-state` 与快照配置核对同样把它计入生效字段，导出时非空值原样保留。

配置读取门禁：`games.json` 以实际读取异常分类，不用 `File.Exists` 授权默认配置。仅明确的 `FileNotFoundException` 为 Missing；目录占位、拒绝访问、父路径不可达（含 `DirectoryNotFoundException`）、非法路径及持续 I/O 冲突均为 Transient。重试保留最后异常；上次有效设置只供显示，不恢复系统写入权限。

## 场景配置档 `profiles.json`

档案是 `games.json` **之上的薄层**：它不改变机器级配置的格式与读写方，只额外保存“切到这一档时配置与五个开关应该是什么”。
放在独立文件而不是升 `games.json` 的 `schemaVersion`，是因为 `games.json` 是 Worker 每次回调都要读的热路径契约
（games.json 的加载结局门禁、profiles.json 的结构闸都按它冻结），而档案主要由 GUI 管理（Worker 的游戏启动/退出自动场景回调也会读取并在切档时写回）——文件不存在时一切行为与原来一致。

根对象（小驼峰，`schemaVersion: 1`）：

```json
{
  "schemaVersion": 1,
  "activeProfileId": "p-6f1c…",
  "pendingProfileId": null,
  "profiles": [
    {
      "id": "p-6f1c…",
      "name": "游戏模式",
      "switches": {
        "antiCheatSubscription": true,
        "gameAffinitySubscription": true,
        "gameExitSubscription": false,
        "gameLaunchSubscription": false,
        "powerPlan": true
      },
      "settings": {
        "schemaVersion": 1,
        "games": [ { "Name": "Example Game", "Process": "ExampleGame.exe", "Cpu": 3, "Io": 3 } ],
        "antiCheat": [ { "Name": "Example Anti-cheat", "Process": "ExampleAntiCheat.exe", "Priority": "Idle" } ]
      }
    }
  ]
}
```

- `settings` 是**与 `games.json` 完全同形**的一份配置：字段名、条目映射与校验复用同一实现
  （写出走 `JsonGameSettingsStore.Serialize`，读取走同一份 `MapGame` / `MapAntiCheat` / `ReadSchemaVersion`；
  实现单点在 `GameSettingsJsonCodec`，经 `JsonGameSettingsStore` 同名转发，调用方引用面不变），
  因此不存在第二套游戏列表 schema，也没有第二个校验器。它的 `schemaVersion` 独立判定：与当前版本不一致的档案
  被**整条跳过并记警告**（版本化演进，不猜字段），其余档案照常可用。
- `switches` 是五个开关的期望值（反作弊订阅 / 游戏相关性订阅 / 游戏退出还原订阅 / 游戏启动激活订阅 / 游戏专用电源计划）。
  缺失或非布尔一律按关；档案的"开启"在捕获侧表示该订阅三要素结构齐全 / 方案存在，在切换侧表示走既有开关路径。
- `activeProfileId` 是"当前档"标记：只在**切换的全部步骤都没有失败**时改写；指向不存在的档案时按"没有当前档"
  处理并记警告，不静默改文件。
- `pendingProfileId` 记录最近一次已写入上一档、但尚未完整收敛的切换目标。重试同一档案时保留首次切换前的
  `previous` 恢复槽，完整成功后清除；指向不存在的档案时忽略并记警告。旧版没有该字段时按没有未完成切换处理。
- 每次切换前，当前机器的配置 + 各开关被写入固定标识 `previous` 的内置"上一档"槽（切换目标就是它本身时不覆盖），
  同时把现文件备份为 `games.json.Profile-<yyyyMMdd-HHmmss-fff>-<GUID>.bak`（与其他配置备份使用相同的唯一命名格式）。
  **备份失败即取消切换**，系统不会被按档案改动。
- 目标档的条目在写回前经 `ProcessTargetPolicy` 准入策略过滤：全部条目被拒时拒绝切换且零系统写入，部分被拒只写过滤后的副本，步骤备注列出被过滤条目。
- 读取结局与 `games.json` 同一套四档词汇（`Ok` / `Missing` / `Corrupt` / `Transient`）：文件不存在是合法的空目录（`Missing`）；
  语法损坏、根节点不受支持、根 `schemaVersion` 非当前版本按 `Corrupt` 并**保留原文件**；对可重试异常最多尝试 3 次（间隔 40 ms）仍失败再按 `Transient`（目录不存在 / 路径非法等路径类异常不重试）。
  只有 `Ok` / `Missing` 可以驱动切换。逐项无效档案（缺 `id` / `name`、缺内嵌配置、内嵌版本非当前）与无效条目
  （`Name` / `Process` 为空、优先级越界）只跳过该条并记警告，不整份拒绝。重复标识保留首次出现的档案。
- 结构闸：手动新增保存时校验档案数上限 20（含已有"上一档"；切换写入“上一档”槽的 Upsert 与文件读取不重复校验该上限）、名称修剪后非空且 ≤ 32 字符、不得占用"上一档"的保留名称、同名（忽略大小写）拒绝新增、
  文件大小上限 1 MB（超限拒绝读取）。
- 写入是原子替换（同目录**唯一临时文件** `profiles.json.<进程 ID>-<GUID>.tmp` + 替换目标；同时与
  `games.json` / 导出 / 快照同一口径，固定名 `profiles.json.tmp` 已废弃——被独占持有也不影响本次写入，
  本次自有临时文件无论成败都清理；临时文件以 `WriteThrough` 创建并在替换前显式落盘）。
  档案文件本身不做 `.bak`：可回退性由"上一档"槽与 `games.json` 的写前备份承担。
  删除档案只动本文件，零系统写入。并发写协调：普通写入在短临界区持同目录跨进程锁 `profiles.json.lock`
  （独占句柄，默认 5 秒有界等待，超时返回结构化失败零覆盖），读取结果携带 `Revision`（内容 SHA-256，缺失文件为 `"missing"`），
  写入口支持 `expectedRevision` CAS 比对（不一致返回 `Conflict=true` 不覆盖）；`SaveCurrent` / `Delete` 走 CAS，
  `UpdateCatalog` 在 `profiles.json.lock` 内重读最新目录后合并提交，避免读-改-写窗口丢档案。
  整个 `SwitchTo` 另由独立 `profiles.json.switch.lock`（默认 30 秒等待）串行化并发切换，完成时经 `UpdateCatalog` 重读最新目录
  只补丁 `ActiveProfileId` / `PendingProfileId`（目标档案期间被删不复活）。`profiles.json.lock` 从不跨慢系统步骤持有。
- 该文件由目录 ACL 继承（`(OI)(CI)`，与 `optimize-events.jsonl` 同口径）；供应器不为它单列修复步骤，真机取证点同在
  [开放风险登记表条目 11](development/open-risks.md)。切换的写路径见[系统集成 · 场景配置档切换](system-integration.md#场景配置档切换)。

## 配置导出 / 导入

GUI"游戏优先级"页提供两条路径，把机器级游戏列表带出 / 带回本机。两条都是**先预览、确认后才写盘**，
核心实现在 `GameOptimizer.Core.Settings.SettingsTransferService`。

**导出**（"导出配置"按钮）：

1. 生成完整文本供预览（`JsonGameSettingsStore.Serialize`，与落盘共用同一写入器）；**预览不产生任何文件**。
2. 用户在预览对话框上确认后，才弹出保存位置选择器并写入（UTF-8 无 BOM、非 ASCII 不转义）。
   写入经共享的原子文本写入单元（`AtomicTextFileWriter`，与诊断报告导出同一实现）：
   先写同目录唯一临时文件（进程 ID + GUID 命名；同时以 `WriteThrough` 创建、关闭前显式落盘），
   完整关闭后原子替换目标 —— 替换失败时已有文件
   逐字节不变、不留本次临时文件，目标原本不存在时不产生空文件，目标目录不可写在创建临时文件阶段
   立即失败。
   导出文件与 `games.json` 的 schema 逐字节同形（`schemaVersion` / `games` / `antiCheat`，
   根小写、条目 PascalCase），因此既可直接分享，也可直接手编后走导入。
   位置选择器用 WinAppSDK 的 `Microsoft.Windows.Storage.Pickers`（由页面代码隐藏持有，
   `WindowId` 取自 `XamlRoot.ContentIslandEnvironment.AppWindowId`）：旧的 `Windows.Storage.Pickers`
   在提权进程里不可用，而本应用清单为 `requireAdministrator`。
3. 文件里包含条目名 / 进程名 / 优先级值（反作弊条目为 `Name` / `Process` / `Priority` 三字段），游戏条目除 `Name` / `Process` / `Cpu` / `Io` 外，非默认的可选字段（`AffinityPolicyOverride` / `ExitRestoreParticipation` / `LaunchActivationParticipation` / `ScenarioProfileId`）也原样导出；`InstallRoot` 会被剥离。文件不含 PID、用户名或本机安装路径标识。

**导出来源可见**：预览携带配置来源——文件不存在（`Missing`）时导出的是内置默认列表，预览对话框以警告样式标注"不是已保存的本机配置"、页面提示条同时说明；配置损坏 / 读取失败（`Corrupt` / `Transient`）时**拒绝导出**并给出修复指引（此时界面列表只是内置默认的展示兜底，导出它会把默认值伪装成用户保存的配置）。导出文本内容与"文件不存在时允许导出"的既有语义不变。

**导入**（"导入配置"按钮）：

1. 选定候选文件后先算**差异预览**（不写盘），逐条分为四类，计数与逐条原因一起展示：
   **新增**（当前列表没有该进程名）、**覆盖**（同名且配置不同，按导入文件的值；"不同"按
   `GameSettingsSemantics` 的全部生效字段判定，只差 `InstallRoot` / 覆盖 / `ScenarioProfileId` 也算覆盖）、
   **同名同值**（完全相同，无需改动）、**无效**（校验不通过或文件内重复进程名，跳过并给出原因）。
   条目校验复用 `Load` 的同一份映射（`MapGame` / `MapAntiCheat` + `GameSettingsValidator`），
   之后还要经 `ProcessTargetPolicy` 准入：受保护系统进程与路径形态进程名计入"无效"，
   不进入候选 / 覆盖集，也不影响同文件其余条目。
2. 确认后按**归一化进程名（缺省 `.exe`，大小写不敏感）合并**写回，**不是整体替换**：导入文件里没有的现有条目
   **保持不变**，同名条目以导入文件的值为准，新进程名追加。写入仍走既有的原子替换路径。
3. 覆盖现文件之前**先备份**为 `games.json.Import-<yyyyMMdd-HHmmss-fff>-<GUID>.bak`（与 `Legacy` / `Invalid`
   等原因使用相同的唯一命名格式、位于同一个数据目录）——备份由配置写入工作单元在锁内完成，
   与写回之间没有可插入的其他写者；**备份失败即取消导入**，不留下无法回退的覆盖。
   现文件不存在时无需备份（会直接按内置默认合并写盘，与"新增游戏"首次落盘同一行为）。
4. 写入成功后**按变更分节核对订阅**（订阅核对协调器：候选里写入了游戏段 → 核对游戏相关性 /
   游戏退出还原 / 游戏启动激活三条消费游戏列表的订阅；写入了反作弊段 → 核对反作弊订阅；
   订阅开启且漂移才幂等重建，未开启时只读无操作）——与页面保存 / 批量添加 / App 启动核对共用
   同一条协调路径，各路径只保留自己的提示文案边界；核对失败只记录并展示，**不回滚已写入的配置**
   （下次 App 启动的既有核对会继续收敛）。

导入文件必须是**当前根对象格式**；旧数组格式会被明确拒绝并提示交由升级导入路径处理
（本路径不重复实现一套旧格式迁移）。候选文件不存在 / 不可读 / 解析失败时，预览如实报错且**无可确认内容**。

**基准门禁与写前复核**：预览计算差异前要求当前 `games.json` 加载结果 `CanApplyToSystem == true`；
`Corrupt` / `Transient`（`CanApplyToSystem=false`）时预览直接失败（`Succeeded=false`），不再按回退默认列表计算差异，
`ApplyImport` 在写前也复查当前配置 `CanApplyToSystem`。`ApplyImport` 不无条件信任已确认的公开可构造 `preview.Candidate`：
在任何读配置 / 写前备份 / 写盘之前重新校验 `Candidate`（列表非空引用；每段条数 ≤ `MaxImportEntriesPerSegment`（1000）；
`ProcessTargetPolicy` 准入；游戏 `Cpu` 1..6、`Io` 0..3、反作弊 `Priority` 0..4，枚举 `Enum.IsDefined`，
`ScenarioProfileId` 与 `InstallRoot` 校验与 `MapGame` 一致），任一条目非法即**整份拒绝**（`Performed=false`、零写盘、零备份、零订阅写入）。
`GameSettingsService.SaveSettings` 已收窄为 `internal`（仅 `Core.Tests` 使用的测试接缝），不再是对外公开的无校验入口。

导入还有三道**结构闸**，任一不满足即**整份拒绝**、不做逐条预览：大小上限 5 MB
（预览要把整个文件读进内存，超限文件在读取前就拒绝）；`schemaVersion` 必须是当前版本（缺失或非整数同样
拒绝——导入是显式的数据注入路径，不按当前规则"猜"非当前 schema 的内容）；`games` / `antiCheat`
单段条目数上限 1000（差异预览逐条回显，规模需要收敛）。"文件内重复进程名"按种类各自判定
（游戏查游戏、反作弊查反作弊）——机器级配置本就允许游戏与反作弊跨种类同名。导入完成后的提示计数是
**本次新增 / 覆盖的条目数**（与用户确认过的预览同口径），不是合并后的配置总数。

## 读取、写入和备份行为

每次读取都给出一个**加载结局**（`SettingsLoadOutcome`），调用方据此决定能否按这份配置执行系统写入：

| 结局 | 触发条件 | 返回的列表 | 能否驱动系统写入 |
| --- | --- | --- | --- |
| `Ok` | `games.json` 读取并解析成功；两段都是显式空数组时同样是 `Ok`（合法空配置） | 文件内容（空配置即空列表） | 可以 |
| `Missing` | `games.json` 不存在（全新安装 / 尚未保存） | `DefaultSettings` 内置列表 | 可以：内置默认就是本机合法基线 |
| `Corrupt` | 文件存在但语法损坏、根节点不受支持、段缺失或"条目存在但全部无效" | 内置列表（兜底展示） | **不可以** |
| `Transient` | 文件存在但本次读不到（共享冲突 / 权限 / 杀软扫描），已做有限重试 | 本进程内上次成功读取的配置；没有缓存时内置列表 | **不可以** |

- 只有 `Ok` 与 `Missing` 可以作为 IFEO、WMI 订阅、电源计划的写入依据。`Corrupt` / `Transient` 时：Worker 回调不执行任何进程优化并如实失败，启动核对不重建订阅，`migrate-wmi` 不新建订阅（旧订阅保留，旧链路仍可用），界面在配置来源行提示“配置不可读，自动优化已暂停”。配置不可读期间，新增、编辑、删除、批量添加和整包保存等配置写入也会被门禁拒绝；`Corrupt` 时应通过“其他工具”页的配置急救恢复有效备份或修正文件内容，`Transient` 时先排除占用 / 权限问题。配置恢复为 `Ok` 或 `Missing` 后，下一次回调 / 启动会按可读配置恢复。
- 合法的空配置（两段都是显式空数组）是可写入基线 —— 按"空目标列表意味着订阅必须不存在"收敛：已开启的相关订阅被禁用，一键与导入按跳过处理，不把空列表折算成配置不可用。
- `Transient` 对可重试异常（共享冲突 / 瞬时权限 / I/O 冲突）最多尝试 3 次（间隔 40 ms）以跨过瞬时占用窗口；目录占位、`DirectoryNotFoundException` / `PathTooLongException` 等路径类异常不重试。最终仍失败时用本进程内上次成功读取的配置兜底展示（`Source=LastKnownGood`），避免界面在文件被短暂占用时跳回 12 个内置游戏。
- 文件不存在时使用 `DefaultSettings` 内置列表；仅因读取回退，不会自动把默认项写入磁盘。
- 读取器允许 JSON 注释和尾随逗号。`games.json` 的版本兼容政策按方向区分：
  `schemaVersion` 缺失或低于当前版本时，继续按当前字段解析并保留警告（这是既有向后兼容口径，缺失版本仍可作为当前基线）；
  高于当前版本时直接返回 `Corrupt`，内置列表只作展示回退，`CanApplyToSystem=false`，不迁移、不备份、不写回原文件。
  这样即使高版本同时含已知字段和未知字段，也不会因“能解析已知字段”而在下一次保存时静默丢失未来数据；用户应使用生成该文件的版本，
  或先导出 / 手工迁移到当前 schema。配置写入口、WMI / IFEO / 电源计划门禁都沿用 `CanApplyToSystem`，因此高版本文件不会驱动系统写入。
  导入候选本来要求当前版本，profile 内嵌配置和状态快照继续使用各自严格的版本闸；本政策不改变旧数组格式的显式迁移，也不改写任何现有文件。
- 保存是**配置写入工作单元**，写入 UTF-8 无 BOM、保留非 ASCII 字符：
  1. 在数据目录取**跨进程写锁**：同目录 `games.json.lock` 以独占句柄打开（App 与 Worker 的独立存储实例因此串行）。
     默认等待上限 5 秒；等不到即返回明确失败，**不写任何内容**，绝不"没拿到锁也写"。
  2. 锁内先做**写前备份**：替换既有文件时**默认执行**；普通保存记作 `games.json.Save-<yyyyMMdd-HHmmss-fff>-<GUID>.bak`，
     导入 / 配置档切换 / 快照恢复 / 旧格式迁移各用自己的原因，备份失败即取消写回；原文件不存在（首次保存）不产生备份。
  3. 写**唯一临时文件** `games.json.<进程 ID>-<GUID>.tmp`（不再使用共用的 `games.json.tmp`），随后原子替换目标文件；
     临时文件以 `WriteThrough` 创建并在替换前显式落盘（`DurableFile` 原语，四个写入者共用），
     断电窗口不再出现"目录项已生效、内容零字节 / 截断"的新配置；
     只对共享冲突 / 锁定冲突做有界重试（10 × 50 ms），权限拒绝、磁盘满等确定性失败立即上报。
  4. 无论成败都清理本次自己的临时文件。锁只覆盖这一次写入，返回后调用方才继续做订阅 / 电源计划等系统写入
     —— 配置锁从不与 `Global\GameOptimizer.SystemState` 嵌套持有，不存在反向锁序。
- 写锁文件 `games.json.lock` 是写入协调产物（不是配置格式的一部分），首次写入时创建并按目录 ACL 继承，
  长期保留；卸载时随 `%ProgramData%\GameOptimizer` 整体保留或删除。
- 可识别的旧数组格式会转换为当前根对象格式；迁移写入经同一工作单元，并在锁内先备份原文件为
   `games.json.Legacy-<yyyyMMdd-HHmmss-fff>-<GUID>.bak`（备份失败即取消本次迁移写入，旧格式文件保持不动、下次加载重试）。
- 语法损坏的 JSON 会尝试备份为 `games.json.Invalid-<yyyyMMdd-HHmmss-fff>-<GUID>.bak`；原文件不被覆盖，读取回退到内置默认。
  同一份损坏内容只备份一次：已存在内容相同的 `.Invalid-*.bak` 时不再复制——Worker 回调以秒级
  频率触发 Load 时备份文件不累积；损坏内容变化（新一轮损坏）时清理旧备份，目录里始终只保留当前这份。
- 根节点不支持、段缺失或"条目存在但全部无效"时同样回退并说明原因（显式空数组是合法空配置，见上）。不要认为每种回退情况都会生成“损坏 JSON”备份。
- `Corrupt` / `Transient` 不仅禁止系统写入，也禁止**配置本身的编辑写入**。页面新增 / 编辑 / 删除、
  批量添加与整包保存全部在用例层检查加载结局，不可用时返回结构化失败（结局描述 + 恢复指引）、零写盘；
  导入与配置档切换沿用同一门禁。内置默认列表在这些结局下只是展示回退，绝不作为"默认 ± 本次编辑"的起点覆盖原文件。
- **配置急救与备份管理**：其他工具 → 恢复页的备份卡片只读取数据目录内的 `games.json.<原因>-<yyyyMMdd-HHmmss-fff>-<GUID>.bak`
  备份族（`Save` / `Import` / `Profile` / `Restore` / `Legacy` / `Invalid` / `FirstAid` / `RulePackage`；无法识别命名的文件也列出并标注），
  按文件名时间戳倒序；目录不存在视为空清单，枚举失败如实返回。预览用只读解析器读取备份（当前根对象格式或旧数组
  格式，后者标注"恢复时按当前格式写出"；schemaVersion 不符不猜旧格式），当前配置不可读时不做差异。恢复只接受
  通过预览的对象：`ProcessTargetPolicy` 准入过滤 → 对过滤后剩余条目复核优先级数值 / 枚举定义域 / `ScenarioProfileId` / `InstallRoot`
  （任一非法则整份拒绝恢复、零写入，不破坏当前 `Corrupt` / `Transient` 时的急救恢复能力）→ 配置写入工作单元（锁内先备份当前文件为
  `games.json.FirstAid-<yyyyMMdd-HHmmss-fff>-<GUID>.bak`，失败即取消）→ 原子替换 → 把游戏与反作弊两段交给订阅协调器（空列表禁用）。
  删除与"按原因保留最近 10 份"只接受本目录 `<live>.*.bak` 文件，现网 `games.json` 与任何非备份文件一律拒绝；
  `profiles.json` 按设计不产生 `.bak`（见上文），因此不在清单内。旧的秒级命名仍可读取；新备份使用毫秒时间戳与 GUID，复制始终不覆盖既有文件。
- 配置属于用户数据。保存或迁移失败不得静默地用部分结果覆盖原文件。

## 旧版用户配置导入

`LegacyUserSettingsLocator` 会从**可信来源**——当前用户的 `%LocalAppData%\GameOptimizer\games.json`（含域 / 漫游配置文件中不在 `C:\Users` 下的那份）与旧安装目录——查找 `games.json` 候选；其他本地用户配置文件下的副本默认不返回，显式探测时也只收集路径 / 属主 / 时间等元数据，不读取内容。导入器按以下规则处理：

1. 若 ProgramData 目标文件已存在，则跳过导入；机器级配置是唯一权威配置，不会被旧用户文件覆盖。
2. **来源分级**：只有当前用户与安装目录可以自动导入；其他用户的副本在默认调用（`allowOtherUserProfiles: false`）下既不读取也不合并，只作为"待确认来源"返回并写入日志。需要导入这些配置时，走游戏优先级页的"导入配置"（自选文件 → 差异预览 → 逐条确认 → 写前自动备份）。
3. 按文件修改时间从新到旧处理可导入候选。
4. 每个候选通过相同 JSON / 旧数组读取逻辑解析；不可用候选跳过并记录备注。
5. **条目准入**：进程名必须是合法的 IFEO 名称（不含路径分隔符 / 冒号 / 非法文件名字符，长度不超过 255）；`smss / csrss / wininit / winlogon / services / lsass / lsaiso / svchost / system / idle / registry / memory compression` 等系统关键进程一律拒绝；其余条目仍按同一份 `GameSettingsValidator` 校验。被拒条目逐条记录来源，不影响同一文件里的合法条目。
6. 游戏和反作弊条目按 `Process` 不区分大小写去重；修改时间较新的候选优先，冲突写入备注供人工复核。
7. 合并结果成功写入 ProgramData 后，才把成功读取的来源文件在原目录改名为 `games.json.migrated-<owner>-<timestamp>.bak`；整份候选没有任何条目被并入时不写盘、也不改名原文件。
8. 每个并入条目记录来源（条目 / 属主 / 来源类别）；导入或改名备份失败都要记录，不得删除原始来源文件。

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
  App->>WMI: 按最终配置核对已启用订阅，仅在不一致时重建
```

安装器迁移阶段是**安全门而非权威迁移**（定案）：只有旧订阅替换成功后才删旧脚本，避免回调断链。该阶段机器级配置可能尚不存在，因此迁移器可能使用内置默认项生成查询（仅限 `Missing`：配置存在但不可读 / 损坏时 `migrate-wmi` 不新建订阅并如实失败，旧订阅保留，见上方加载结局表）。App 启动按冻结顺序**导入 → 迁移 → 核对 → IFEO 自愈**收敛（每次启动执行）：导入仅在机器级配置缺失时进行，迁移幂等，随后把已启用订阅的实际 WQL 与回调命令行同当前配置生成的期望值核对 —— 一致时只读跳过，不一致（含安装期基于默认的查询、上次核对失败）才幂等重建；最后的 IFEO 漂移自愈为机器级 opt-in，默认关时零查询零写入。因此“最终 WQL 与最终配置一致”在每次 App 启动后都成立，不依赖某一次刷新成功；配置不可读时核对整体跳过，订阅保持原样，不会退化成默认列表。

核对的完整口径（`Absent` / `Partial` / `Complete` / `Foreign` 分类、空列表禁用、结构化结局；该分类规则已定案）由[系统集成 · 所有权与失败规则](system-integration.md#所有权与失败规则)单点维护，此处不复述；对迁移顺序只有两条影响：Partial 按当前配置补齐、Foreign 按当前配置重建——安装期基于内置默认的查询会在 App 启动核对时被换回最终配置，空列表的订阅在核对中被禁用而不是留下监控已删除条目的陈旧订阅。

失败行为是有意设计：只有 `migrate-wmi` 返回 0，NSIS 才删除旧入口；失败时保留旧脚本并把原因写入 `worker.log`，以便旧版本仍能触发回调。迁移依赖 `KnownIdentifiers` 中保留的兼容名称和旧订阅发现器。

散落清理同样服从这一承诺：迁移器逐条记录两条稳定命名订阅（反作弊 / 游戏亲和性）的结局，**结局为 `Failed` 的稳定命名订阅按其消费者名跳过清理** —— 此时旧订阅是唯一可用的优化链路（配置不可读而拒绝重建，或创建失败后订阅事务已按快照恢复），按脚本引用一刀切会把它删掉。清理只作用于非稳定命名的散落副本；清理后的终验保留，若仍有消费者引用旧脚本（包括被保留的稳定命名旧订阅）则如实失败，由调用方看到非零退出码。

## 全量状态快照

快照围绕一份**版本化机器基线快照**工作：Worker 的 `export-state` 只读导出，`restore-state` 按快照恢复，`verify-state` 核对现网与快照（命令契约见[系统集成](system-integration.md#worker-命令契约)）；GUI 的“其他工具 → 恢复”页快照卡片通过 Core 的 `StateSnapshotLibraryService` 直接提供同一套创建 / 列表 / 详情 / 核对 / dry-run 预览 / 确认恢复 / 删除，**不调用 Worker 进程**。快照覆盖本工具拥有（或明确标记的外部）系统对象的事实：配置内容、IFEO 值与归属、订阅 WQL 与回调命令行、电源计划状态——不含游戏文件与 PID；配置中的安装目录约束（`InstallRoot`）与回调命令行的 Worker 绝对安装路径会原样保留，可能包含本机用户名，对外分享快照文件前请留意。

文件默认写入 `%ProgramData%\GameOptimizer\snapshots\state-<yyyyMMdd-HHmmss>.json`（同一秒内已存在时追加 `-2`、`-3` 序号，避免 GUI / Worker 同秒创建互相覆盖；也可显式给路径），UTF-8 带缩进，原子写（GUID 唯一的临时文件 + 替换，失败时清理自己的临时文件；临时文件以 `WriteThrough` 创建并在替换前显式落盘）。文件名与临时名不含用户名 / PID（快照内容中仅安装目录约束与回调命令行保留本机绝对路径，见上段）；快照文件的唯一写入者是 `StateSnapshotFileStore`（GUI 快照卡片与 Worker `export-state` 都经它落盘）。目录在数据目录之下，继承加固 ACL；读取有与配置导入同口径的结构闸——**大小上限 5 MB**、`schemaVersion` 必须是当前版本（`1`），否则按 `TooLarge` / `UnsupportedVersion` 结构化拒绝，解析失败按 `Corrupt`，都不驱动任何写入。枚举字段（`settings.outcome` / `ifeo.ownership`）在 `Enum.TryParse` 之外再以 `Enum.IsDefined` 闭合（`TryParse` 也接受 `"99"` 这类数字字符串，未闭合会把未定义枚举带进恢复面），未定义值按 `Corrupt` 拒绝。

**托管目录的列表 / 删除 / 保留**：GUI 列表只枚举该目录内的 `state-*.json`（按写入时间倒序），删除只允许该目录的直接子文件——目录外路径（例如显式导出到桌面或网络位置的快照）没有删除入口。写入托管目录成功后按“保留最近 10 份”删除最旧快照；本次刚写成的文件永不被删除（粗粒度时间戳 / 时钟回拨也不误删），被删路径与删除失败原因随写入结果返回并写入日志（GUI 写 `gui.log`，Worker 写 `worker.log`），删除失败不推翻本次写入。显式导出到托管目录之外时不触发保留策略。删除是真实的文件删除、没有回收站，界面上必须二次确认；保留策略也不归档；普通快照与基线快照一起按写入时间倒序进入前 10 份窗口，第 11 份之后的普通快照会被删除（基线本身跳过不删，因此普通快照实际保留数可能少于 10 份）。

**首次系统写入前的自动基线快照**：系统写入用例（订阅 `Enable`、IFEO 写入、电源计划创建、一键全开，以及 IFEO 漂移自愈的首次实际重写）在写入前经 `BaselineSnapshotGuard.Ensure` 做一次薄检查——快照目录内还没有 `state-baseline-*.json` 时先捕获一份当前系统状态写入 `state-baseline-<yyyyMMdd-HHmmss>.json`（同秒追加 `-2`、`-3` 序号；复用 `StateSnapshotCapture` 的捕获管线与 `StateSnapshotFileStore` 的文件写入，不新增写语义），让“什么都没改过”的原始状态始终有据可回。已存在时零写入不重复；创建失败返回结构化失败结局并继续原操作（快照是保险，不是写入前提），一键与开关路径会把结局并入提示条，启动核对则写入日志。基线快照自身**永不被保留策略删除**（但仍占前 10 份排序窗口的位置）；它同样出现在 GUI 快照列表中，可正常核对、dry-run 预览与确认恢复。空目标列表（订阅应禁用）、同名电源方案冲突、恢复类路径（IFEO 恢复 / 订阅禁用 / 电源计划删除）都是零写入或还原方向，不触发基线。四条 WMI 优化回调路径未接线该闸（全新安装时订阅只能经 GUI 创建，基线在此之前已就位）；例外是 Worker 的 `broker`（`apply-ifeo-priority`）路径复用注入了基线闸的 `GamePriorityService.SetCustom`，以及安装期 `migrate-wmi` 可在 App 首次启动前迁移订阅（未注入基线闸）。

根对象（小驼峰）：

```json
{
  "schemaVersion": 1,
  "createdAt": "2026-10-24T12:00:00.0000000+08:00",
  "toolVersion": "1.0.0",
  "settings": { "outcome": "Ok", "content": { "schemaVersion": 1, "games": [], "antiCheat": [] }, "fallbackReason": null },
  "ifeo": [ { "process": "ExampleGame.exe", "querySucceeded": true, "cpuPresent": true, "ioPresent": true,
              "cpuValue": 3, "ioValue": 3, "ownedBackup": true, "ownership": "Owned" } ],
  "wmiSubscriptions": [ { "filterName": "SGuardProcessCreated", "consumerName": "SGuardOptimizerConsumer",
                          "querySucceeded": true, "error": null,
                          "filterExists": true, "consumerExists": true, "bindingExists": true,
                          "filterQuery": "…", "consumerCommandLine": "…" } ],
  "powerPlan": { "querySucceeded": true, "exists": false, "name": null, "isActive": null, "activeSchemeGuid": "…" }
}
```

分节语义（写入与恢复都按"只记事实、恢复只走既有收敛路径"设计）：

- **配置**：记录加载结局；只有 `Ok` 内嵌 `games.json` 全文（与落盘同 schema），`Missing` 明确记录"当时内置默认即基线"，`Corrupt` / `Transient` 只记原因不猜内容。恢复前把现文件备份为 `games.json.Restore-<yyyyMMdd-HHmmss-fff>-<GUID>.bak`，备份失败即取消该分节；恢复是**整体替换**（"回到当时的机器基线"，与导入的按名合并语义不同），现文件不存在时无需备份。写回前经 `ProcessTargetPolicy` 过滤：部分条目被拒时只写可写入条目并在备注列出，全部被拒时该分节 `Skipped` 且不写盘。
- **IFEO**：每进程记录两值存在性 / 实际值 / `PerfOptionsBackup` 备份存在性；配置内进程的 `ownership` 按当前配置与现网事实归类（`Missing` / `Owned` / `Drift` / `Foreign`），配置外进程（来自备份键）`ownership` 为空但值事实照记。恢复：外部值默认跳过并逐条说明，`--include-foreign` / 界面“包含外部写入”才接管（接管前外部原值先入快照备份）；快照记录"当时不存在"的本工具条目恢复为移除。读取层用与配置校验同源的范围（CPU 1–6 / IO 0–3）校验快照值：越界值不判文件损坏，但该条目记为“快照值不可用”——恢复时以跳过项呈现、核对时按 `SnapshotUnknown` 呈现，既不把非法值写进系统，也不谎报一致或差异。
- **订阅**：按 filter / consumer 对记录三要素存在性（filter / consumer / binding）、WQL 与回调命令行；完整度由存在性在读取时推算，不落盘。恢复时 **WQL 取快照、回调命令行永远按当前 Worker 安装生成**——照抄快照回调会把订阅指向已删除的旧程序（卸载清理正是要避免的断链）；Worker 路径解析不到时订阅项如实失败，绝不写出指向未知程序的回调。已与快照一致（WQL + 当前回调 + 绑定）的项零写入跳过；快照侧查询失败与现网查询失败都保守跳过。
- **电源计划**：记录存在性 / 名称 / 是否激活 / 当时活动方案 GUID。存在则经 `PowerPlanService` 创建或更新并按记录的活动方案恢复激活（记录缺失或该方案已不存在时**保持现网激活状态**——回退“平衡”只属于删除路径），当时不存在则移除（同名外部方案照旧永不触碰）；列举失败保守跳过。

三命令与 GUI 的边界：`export-state` / 列表 / 详情 / 核对全程只读；`restore-state --dry-run` 与界面“预览恢复”都完整逐项判定并输出待执行预览但**不调用任何写接口**，界面只有“确认恢复”才真实写入，切换选中快照或修改“包含外部写入”会使待确认预览作废；任一项失败不阻断其余项，逐项结局与汇总写入 `worker.log` / `gui.log`。快照命令不是回调，不写优化事件记录；GUI 不在启动时自动恢复，自动捕获只有一条路——首次系统写入前经 `BaselineSnapshotGuard` 创建一份基线快照（见本节上方），导入 / 配置档切换不再有额外的自动捕获。真实卸载 / 重装后的恢复序列（含真实 WMI 重建与回调触发）与快照 ACL 继承待隔离 VM（[开放风险登记表条目 29](development/open-risks.md)）；交互式界面的完整创建 → 修改 → 预览 → 恢复 → 再核对路径待补（[开放风险登记表条目 43](development/open-risks.md)）。

## 还原与卸载

- 需要"把整个机器状态回到某一刻"时，用 GUI 快照卡片的“创建快照 → 预览恢复 → 确认恢复”或 `export-state` / `restore-state`（见上一节）：这是显式的整基线恢复，与下面按对象所有权的逐项还原、一键撤销（只回滚本次创建）并存、互不替代。

- IFEO 快照（`HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup\<清洗后进程名>`，64 位视图）保存 `CpuPriorityClass`、`IoPriority` 的原始存在状态、值和注册表类型（固定字段 `ProcessName` / `ProcessKeyExists` / `PerfOptionsKeyExists` / `CpuExists` / `CpuValue` / `CpuKind` / `IoExists` / `IoValue` / `IoKind` 等，兼容旧字段），新建备份最后写入 **`SnapshotComplete`（DWord = 1）** 完成标记并读回校验（无目标值备份共 6 个值、两值均有快照共 10 个值）。恢复只读固定 Cpu/Io 字段、忽略标记；有标记但字段残缺或新格式缺标记的残缺备份 fail-closed（拒绝覆盖、恢复报错、不计 `OwnedBackup`、保留备份与原值，卸载清理遇其报错中止卸载），字段齐全的旧版 `PerfOptionsExists` 备份仍兼容恢复。详见[系统集成 · IFEO 优先级](system-integration.md)（含补偿回滚与 `IFEO_COMPENSATION_INCOMPLETE` 标记）。
- 电源计划服务在激活本工具方案前保存当前活动方案；移除时优先恢复仍然存在的原方案，否则按实现规则回退“平衡”。若无法读取当前活动方案，则取消删除。
- 删除二进制前的系统清理序列（四条订阅 + IFEO 快照 + 电源方案 + 独立复核；失败时安装器保留全部程序文件与 Worker、以退出码 `1` 中止，只有显式 `/FORCE` 才强行删除。该规则已定案）由[系统集成 · 升级与卸载的系统影响](system-integration.md#升级与卸载的系统影响)单点维护，此处不复述。
- 清理成功后，安装器按 `%ProgramData%\GameOptimizer\install-manifest.json` 逐项删除登记的安装文件；卸载启动器自身在核心退出后只做非递归延迟清理。外来文件、外来目录和登记文件缺失项不会被目录递归删除，清单校验 / 占用 / 重解析点 / 部分复制失败会以退出码 `6` 保留安装文件、注册信息和快捷方式，供修复后重试。成功的程序卸载会同时删除外置安装清单，随后安装器删除 32 / 64 位两个注册表视图中的本工具键，并询问是否删除 ProgramData 配置和日志（`games.json` / `profiles.json`、`logs\`、`snapshots\` 与 `.bak` 备份、`games.json.lock` 随目录整体保留或删除）。选择“否”会保留用户数据，以便重装沿用配置。

系统对象的所有权规则见[Windows 系统集成](system-integration.md)；恢复排查见[故障排查](troubleshooting.md)。

## 签名规则包

规则包是 `schemaVersion: 1` 的独立 JSON 文档，包含 `packageVersion`（当前接受主版本 1，发布版本 `1.0`）、可选 `installRootConstraint` 与 `affinityPolicy`、必填数组 `games` 与 `antiCheat`、可选数组 `removeGames` 与 `removeAntiCheat`（缺省按空列表处理）和必填 `signature`。`signature` 元数据包含 `algorithm`（RSA-SHA256）、`keyId`、`contentSha256` 与 Base64 `value`。`contentSha256` 覆盖递归移除任意层级 `signature` 属性后由 `Utf8JsonWriter` 压缩序列化的 JSON，输入属性顺序会保留。

导入分为预览和确认两个阶段。预览携带完整合并结果和结构化差异，确认前零写入。确认时重新读取 games.json，指纹变化会返回 current-configuration-changed 并要求重新预览。成功写入经 `SettingsWriteGate.SaveAfterLoad` 保存，使用 `games.json.RulePackage-<yyyyMMdd-HHmmss-fff>-<GUID>.bak` 写前备份。规则包只提供配置条目，不承载 WMI、IFEO、电源计划或进程写入命令。
