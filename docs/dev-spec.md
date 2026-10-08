# GameOptimizer 开发规格（当前事实维护）

> 本文只维护**会随开发演进、需要单一维护点的事实**：当前测试基线、文档事实来源归属、评审定案索引。
> 架构与运行时行为见 [architecture.md](architecture.md) / [system-integration.md](system-integration.md)，
> 工程约束与冻结规则见 [AGENTS.md](../AGENTS.md)，任务定义与执行记录见 [任务档案](development/review-tasks/README.md)。
> 历史快照不在这里改写——任务档案与归档计划中的计数和结论是当时快照，不随本文回写。

## 快速导航

| 事实 | 位置 |
| --- | --- |
| 当前测试基线 | 本文 [当前测试基线](#当前测试基线) |
| 文档事实来源归属 | 本文 [文档事实来源](#文档事实来源) |
| 评审定案索引 | 本文 [评审定案索引](#评审定案索引) |
| 架构、入口与运行时流程 | [architecture.md](architecture.md) |
| WMI / IFEO / 电源计划 / 安装卸载行为 | [system-integration.md](system-integration.md) |
| 测试层级、门禁与验收矩阵 | [testing-and-vm-acceptance.md](testing-and-vm-acceptance.md) |
| 开发 / 提交流程 | [CONTRIBUTING.md](../CONTRIBUTING.md) |

## 当前测试基线

维护规则：本表是**唯一**维护"当前确定性门禁计数"的地方。每次门禁运行后随代码变更更新（注明日期）；`AGENTS.md`、README、CONTRIBUTING 等文档不再书写具体计数，任务档案中的计数是闭环当时的快照，不回写。

| 测试项目 | 用例数 | 说明 |
| --- | --- | --- |
| `GameOptimizer.Core.Tests` | 221 | 纯 .NET 确定性单元测试，任何机器可运行；含 `games.json` 根节点分派与 schemaVersion 口径的直接用例（MAINT-03）、优化事件记录的格式 / 尾部读取 / 轮转 / 容错矩阵（FEAT-01）、预设库数据自洽与批量添加三态折算（FEAT-02）、配置导出 / 导入的 schema 逐字节同形 / 差异四类 / 确认前不写盘 / 写前必备份 / 合并语义 / 导入后订阅核对（FEAT-03）、只读诊断聚合的分节容错 / >64 判定 / 全程只读（FEAT-04） |
| `GameOptimizer.App.Tests` | 107 | ViewModel 交互回归：内存假件驱动真实 Core 用例装配页面 ViewModel，不实例化 XAML、不触碰系统；含独占执行样板与共享呈现文本的直接用例（MAINT-02）、一键全开请求装配的回调 / 名单归属用例（MAINT-03）、优化事件面板的映射 / 排序 / 脱敏 / 只读边界（FEAT-01）、预设添加的用例路径 / 重复回显 / 订阅零写 / 门控（FEAT-02）、配置导出 / 导入的预览不落盘 / 门控 / 结果文案 / 导入后订阅重建 / 备份失败取消（FEAT-03）、诊断报告的渲染 / 脱敏只重画不重读 / 门控 / 零系统写（FEAT-04） |
| `GameOptimizer.Windows.Tests` | 137 | 解析 / 受控文件系统测试默认运行；另有 `GAMEOPTIMIZER_ITEST=1` 门控的只读集成检查（不计入本基线） |
| `GameOptimizer.Worker.Tests` | 41 | Worker 命令路由与退出码矩阵：假 `IWorkerUseCases` 与假 `IOptimizationEventLog` 注入真实 `CommandRouter`，不触碰系统状态；含回调结局 → 事件字段的折算（FEAT-01）与 selfcheck 经接缝的逐节留痕（FEAT-04） |

- 基线记录（2026-10-08，WORKER-01 后）：`dotnet test GameOptimizer.slnx -c Release` 全绿（142 + 46 + 131 + 28，零失败零跳过）；`dotnet build` Release 零警告零错误。
- 基线记录（2026-10-08，CI-01 后）：计数不变；干净树（清空 `bin/` `obj/` 后全量还原 + 编译）以 `-warnaserror` 构建仍是 0 警告 0 错误，即零警告机控上线时无存量警告需要先清零。
- 基线记录（2026-10-08，ERR-01 后）：`dotnet test GameOptimizer.slnx -c Release` 全绿（146 + 47 + 131 + 30，零失败零跳过）；`dotnet build` Release 零警告零错误（计数 +4 / +1 / 0 / +2）。
- 基线记录（2026-10-08，MAINT-02 后）：`dotnet test GameOptimizer.slnx -c Release` 全绿（146 + 69 + 131 + 30，零失败零跳过）；`dotnet build` Release 零警告零错误（计数仅 App.Tests +22：新增独占执行样板 5、共享呈现文本 8、此前零覆盖的工具页 5 与日志页 4）。既有 47 个用例未修改即通过，作为"行为不变"证据。
- 基线记录（2026-10-08，MAINT-03 后）：`dotnet test GameOptimizer.slnx -c Release` 全绿（149 + 70 + 131 + 30，零失败零跳过）；`dotnet build GameOptimizer.slnx -c Release` 零警告零错误（计数 +3 / +1：`games.json` 根节点分派与 schemaVersion 口径 3 条、一键全开请求装配的回调与名单归属 1 条）。三处拆分（`LoLPathProber.CollectCandidates`、`JsonGameSettingsStore.Load`、`AutoOptimizeViewModel.RunOneClickAsync`）为逐字移动，既有 19 + 13 + 19 个用例未修改即通过，作为"行为不变"证据。
- 基线记录（2026-10-08，FEAT-01 后）：`dotnet test GameOptimizer.slnx -c Release` 全绿（174 + 81 + 131 + 40，零失败零跳过）；`dotnet build GameOptimizer.slnx -c Release` 零警告零错误（计数 +25 / +11 / 0 / +10，全部来自新功能的直接用例：Core 事件记录格式 / 尾部读取 / 轮转 / 残行容错 25、App 面板映射 / 排序 / 脱敏 / 门控 / 只读边界 11、Worker 回调 → 事件字段折算 10）。既有 149 + 70 + 131 + 30 个用例未修改即通过（`CommandRouterTests` 仅路由入口的构造点加了事件替身参数），作为"新功能未回退既有行为"证据。
- 基线记录（2026-10-08，FEAT-02 后）：`dotnet test GameOptimizer.slnx -c Release` 全绿（187 + 86 + 131 + 40，零失败零跳过）；`dotnet build GameOptimizer.slnx -c Release` 零警告零错误，另按 CI-01 的假阴性教训复跑一次 `--no-incremental -warnaserror` 全量构建仍 0 警告 0 错误（计数 +13 / +5 / 0 / 0：Core 预设库数据自洽 6 + 反作弊增补与批量三态折算 7；App 预设添加用例路径 / 重复回显 / 无效失败 / 空选择 / 忙碌门禁 5）。既有 174 + 81 + 131 + 40 个用例未修改即通过，作为"新功能未回退既有行为"证据；`DefaultSettings.cs` 零 diff 作为"兜底语义未变"证据。
- 基线记录（2026-10-08，FEAT-03 后）：`dotnet test GameOptimizer.slnx -c Release` 全绿（210 + 94 + 131 + 40，零失败零跳过）；`dotnet build GameOptimizer.slnx -c Release` 零警告零错误，另清空 `bin` / `obj` 后复跑 `--no-incremental -warnaserror` 全量构建仍 0 警告 0 错误（计数 +23 / +8 / 0 / 0，全部来自新功能的直接用例：Core 导出 schema 逐字节同形 / 差异四类 / 确认前不写盘 / 写前必备份 / 备份失败取消 / 合并语义 / 订阅核对 / 导出导入往返 23；App 导出预览与写盘 / 预览不落盘 / 导入确认后备份与订阅重建 / 备份失败取消 / 无差异 / 忙碌门控 8）。`JsonGameSettingsStore` 的既有 13 个用例与 App 既有 21 个（GamePriorityViewModelTests 中 FEAT-02 及之前的）用例未修改即通过，作为"新功能未回退既有行为"证据。
- 基线记录（2026-10-08，FEAT-04 后）：`dotnet build GameOptimizer.slnx -c Release --no-incremental -warnaserror --nologo` 0 警告 0 错误；`dotnet test GameOptimizer.slnx -c Release` 全绿（221 + 107 + 137 + 41，零失败零跳过；计数 +11 / +13 / +6 / +1，全部来自新功能的直接用例：Core 分节容错 / >64 判定 / 全程只读 11，App 报告渲染 / 脱敏 / 门控 / 零系统写 13，Windows ACL 判定对齐加固基线 6，Worker selfcheck 接缝留痕 2——替换原 1 条"不经接缝"用例）。既有用例未修改即通过；既有 `EventsViewModelTests.Refresh_WhileBusy_SecondRefreshDoesNotReadAgain` 存在以 `IsBusy` 为同步点的竞态，被本轮新增用例的并行负载暴露，按 flaky 政策修复等待条件（改以"读取已进入"为同步点）而非重跑到绿。
- 只读集成检查与隔离 VM 验收政策、环境门控说明见 [testing-and-vm-acceptance.md](testing-and-vm-acceptance.md)。

## 文档事实来源

每类事实只有一个维护位置；行为变更的 PR 必须同步下表对应文档与 `CHANGELOG.md`（流程见 [CONTRIBUTING.md](../CONTRIBUTING.md)），同口径的数字不重复维护（测试计数在本文，验收结论在验收记录）。

| 事实 | 维护位置 |
| --- | --- |
| 架构约束、冻结规则与踩坑清单 | [AGENTS.md](../AGENTS.md) |
| 项目分层、入口与运行时流程 | [architecture.md](architecture.md) |
| WMI 订阅、IFEO 所有权、电源计划、安装与卸载行为 | [system-integration.md](system-integration.md) |
| 配置格式、迁移顺序与备份语义 | [data-and-migrations.md](data-and-migrations.md) |
| 测试层级、门禁命令与验收矩阵 | [testing-and-vm-acceptance.md](testing-and-vm-acceptance.md) |
| 当前测试计数 | 本文 [当前测试基线](#当前测试基线) |
| 用户功能介绍与安装说明 | [README.md](../README.md) |
| 用户操作教程 | [使用指南](使用指南.md)（FAQ 与 README 单源，见文内指针） |
| UI 视觉与交互规范 | [DESIGN.md](../DESIGN.md) |
| 故障症状、日志位置与只读诊断 | [troubleshooting.md](troubleshooting.md) |
| 任务定义与执行记录（按轮次） | [任务档案](development/review-tasks/README.md) |
| 开放风险（条件触发与已接受） | [开放风险登记表](development/open-risks.md) |
| 行为变更记录 | [CHANGELOG.md](../CHANGELOG.md)（`[Unreleased]`） |

## 评审定案索引

评审轮次中"定案并冻结"的决策在此建立索引：每条只保留一句话结论和依据链接，完整论证与执行记录在任务档案中；`AGENTS.md` 的架构约束仍是规范本体，两者冲突时先登记定案再改。

| 决策 | 结论 | 依据 |
| --- | --- | --- |
| 处理器组亲和性（SYS-01，2026-10-07） | 反作弊"绑定末核"由逻辑处理器总数构造掩码，>64 保守拒绝；游戏亲和性只清除进程当前主组掩码的 bit 0（系统已授予掩码的严格子集），是唯一冻结例外，任意处理器数量下允许 | [SYS-01 任务档案](development/review-tasks/2026-10-06/SYS-01.md)、[AGENTS.md 约束 6](../AGENTS.md) |
| 安装期 WMI 迁移 = 安全门（MIG-01，2026-10-07） | 安装期 `migrate-wmi` 只保回调链路不断并门控旧入口文件删除（查询允许暂时基于内置默认）；"导入 → 迁移 → 核对"在每次 App 启动执行，漂移才幂等重建，保证最终 WQL == 最终配置 | [MIG-01 任务档案](development/review-tasks/2026-10-06/MIG-01.md)、[AGENTS.md 约束 4](../AGENTS.md) |
| Worker 回调退出码对称（WORKER-01，2026-10-08） | 两条 WMI 回调命令共用同一折算：环境结构性拒绝（未触碰任何进程）→ `1` 并记录原因，单进程失败逐条记录但流程完成 → `0`（回调与进程启动的天然竞态常态）；消费方 `CommandLineEventConsumer` 不读退出码，`migrate-wmi` / `uninstall` 的安装器门语义不变 | [WORKER-01 任务档案](development/review-tasks/2026-10-07/WORKER-01.md)、[系统集成 · Worker 命令契约](system-integration.md#worker-命令契约)、[AGENTS.md Worker 速查](../AGENTS.md) |
| VM-01 验收执行方式（2026-10-07） | 以用户明确授权的开发机全链路验收替代一次性隔离 VM（10 通过 / 2 部分 / 1 未执行）；正式发行前建议在可还原快照的干净 VM 复跑 | [VM-01 任务档案](development/review-tasks/2026-10-06/VM-01.md)、[验收记录](vm-acceptance-2026-10-07.md)、[开放风险登记表](development/open-risks.md) |
| 零警告门禁机控位置（CI-01，2026-10-08） | 政策本身不变（`Directory.Build.props` 继续不设 `TreatWarningsAsErrors`，本地构建宽松、警告只报告）；机控点只放在 CI 构建步骤的 `-warnaserror` + `$LASTEXITCODE` 守卫，且**不引入警告抑制白名单**——将来带警告的分支必须在流水线变红，而不是在流水线里被豁免 | [CI-01 任务档案](development/review-tasks/2026-10-07/CI-01.md)、[CONTRIBUTING · 获取、构建与测试](../CONTRIBUTING.md)、[测试与验收 · 仓库门禁](testing-and-vm-acceptance.md) |
| 进程枚举失败与"未找到"分态（ERR-01，2026-10-08） | `OperationStatus.EnumerationFailed` 表示"无法判定目标是否在运行"，经唯一呈现口径 `OperationStatus.IsFailure` 按失败呈现（UI 文案、`worker.log` 级别与汇总计数）；"跳过"保留给确认无事可做（未运行 / 仅绑核心 0 / 已取消）；逐目标记录语义不变——一个目标枚举失败不阻断其余目标，Worker 回调流程完成仍退出 `0` | [ERR-01 任务档案](development/review-tasks/2026-10-07/ERR-01.md)、[系统集成 · 回调行为](system-integration.md)、[AGENTS.md 踩坑清单](../AGENTS.md) |
| 页面 ViewModel 的依赖不聚合（MAINT-03，2026-10-08） | `AutoOptimizeViewModel` 的 11 个注入维持逐项注入，**不引入页面级门面**：8 个系统用例里 6 个只有本页消费（门面即单消费方抽象），多步编排的聚合点本就在 Core（`OneClickOptimizationService`），订阅服务镜像对按[归档计划 §6](archive/engineering-review-execution-plan-2026-10-07.md)明确不合并；"职责集中单文件"由超长方法拆分解决（`RunOneClickAsync` 61 → 36 行 + 三个逐字上提的辅助方法），不改分层 | [MAINT-03 任务档案](development/review-tasks/2026-10-07/MAINT-03.md)、[AGENTS.md 架构约束](../AGENTS.md) |
| Core 展示文案外提维持挂起（COPY-01，2026-10-08） | 触发条件经复核不成立（源码无 `.resx` / 附属程序集 / 资源管理器；四项功能候选其时未立项），**本轮不执行**。2026-10-08 同日四项候选立项为该轮 §4.4 的 FEAT-01..04（当日后续已逐项完成，见下方各条定案），**立项本身不建立触发判据**——判据是候选落地时需要程序化消费消息：FEAT-01 选择"解析既有中文日志行"即成立、选择"Worker 另写结构化事件"即不成立，FEAT-03 把导出格式对外固化则命中判据③。定案的实质是"立项第一步先分类而非先移动"——`KnownIdentifiers.PowerPlanName`（与旧版字节同形的冻结系统对象名）与 `DefaultSettings` 条目名（写入 `games.json` 的用户数据）不可作展示文案外提，`PriorityNames` 属本文件记录的 Core 职责；实测规模与三条再触发判据见 [COPY-01 任务档案](development/review-tasks/2026-10-07/COPY-01.md) | [COPY-01 任务档案](development/review-tasks/2026-10-07/COPY-01.md)、[FEAT-01..04 任务档案索引](development/review-tasks/2026-10-07/INDEX.md)、[开放风险登记表条目 10](development/open-risks.md) |
| 优化事件面板取形态 B（FEAT-01，2026-10-08） | Worker 回调在写 `worker.log` 之外**另写一份结构化事件记录**（`logs\optimize-events.jsonl`，字段只有时间 / 回调命令名 / 目标 / PID / `OperationStatus`），界面只读该文件——**不解析中文日志行**，故 COPY-01 判据①不成立、维持挂起。代价是新增一个机器级数据面：轮转与统一日志同口径（5 MB、`.1`/`.2`）、ACL 依赖目录 `(OI)`/`ObjectInherit` 对子对象的继承声明因此不需要逐文件加固（该继承尚未真机取证，见开放风险登记表条目 11）、卸载随"配置与日志"整体按用户选择保留或删除。两条推论一并定案：① 事件的"原因"只到 `OperationStatus` 粒度，逐条自由文本原因仍只在 `worker.log`（面板不消费用例文案）；② 结构性拒绝无逐目标条目，故记一条目标为空串的"回调整体"事件，否则界面无法区分"回调没跑"与"回调被环境拒绝"。写失败只记 Warning、不改退出码（事件文件是日志的镜像，日志才是权威记录） | [FEAT-01 任务档案](development/review-tasks/2026-10-07/FEAT-01.md)、[数据与迁移 · 优化事件记录](data-and-migrations.md#优化事件记录feat-01)、[开放风险登记表条目 10](development/open-risks.md) |
| 预设库与兜底列表是两份独立数据（FEAT-02，2026-10-08） | `GamePresetCatalog`（游戏 30 / 反作弊 8）是"用户可选的候选项"，`DefaultSettings` 是"缺 `games.json` 时的回退"——两者互不为来源：改动兜底列表只动 `DefaultSettings`，改动候选项只动预设目录（`AGENTS.md` 变更完备性规则里的"默认游戏列表唯一维护点"因此精确化为**兜底列表**的唯一维护点）。约束：兜底条目必须都能在预设中加回（用例钉住，否则用户删掉默认条目后无法恢复）；游戏进程名带 `.exe`（IFEO 键名），反作弊进程名不含 `.exe`（与既有条目同形，使去重能识别旧条目，`WmiQueryBuilder` 负责补后缀）——**不得加入非 `.exe` 扩展名的进程名**（如 `GameMon.des` 会被补成错误后缀），该约束有用例守着。添加预设的批量路径**只写 `games.json`**：逐条走 `GameSettingsService.AddGames` / `AddAntiCheats`（与 `AddGame` 同一校验、去重与原子保存），三态折算为 `Succeeded` / `Skipped`（重复进程名，跳过不是错误）/ `Failed`（无效条目、保存失败），并刻意**不调用订阅 Refresher**——订阅监控列表在下次启动的既有一致性核对中收敛，这是"预设不自动启用订阅"边界的实现方式（有反向验证证明该断言有判别力） | [FEAT-02 任务档案](development/review-tasks/2026-10-07/FEAT-02.md)、[AGENTS.md 变更完备性规则](../AGENTS.md) |
| 配置导入按进程名合并而非整体替换（FEAT-03，2026-10-08） | 导入只做"同名覆盖 + 新名追加"，**导入文件里没有的现有条目保持不变**——整体替换会静默丢掉其他条目（例如用户从别处拿到一份更小的列表）；同名同值的条目标注为"无需改动"而不进候选，故预览的"新增 M 项 + 覆盖 K 项"就是真正会写入的数量。安全面两条不可绕过：**覆盖现文件之前必备份**（`games.json.Import-<时间戳>.bak`，备份失败即取消导入，不留下无法回退的覆盖），**确认前不写盘**（预览只读计算差异，预览与写盘共用同一份导出文本 / 同一候选对象）。写入后按新列表核对两类订阅（与页面保存同一收敛路径），核对失败只记备注、不回滚配置（下次启动的既有核对继续收敛）。导出格式不新增：就是既有 `games.json` schema（与落盘共用同一写入器），故 COPY-01 判据③不成立、维持挂起 | [FEAT-03 任务档案](development/review-tasks/2026-10-07/FEAT-03.md)、[数据与迁移 · 配置导出 / 导入](data-and-migrations.md#配置导出--导入feat-03) |
| 配置导出 / 导入的文件选择器 API（FEAT-03，2026-10-08） | 用 `Microsoft.Windows.Storage.Pickers`（WinAppSDK）而非 `Windows.Storage.Pickers`——后者在**提升权限**下不可用，而本应用是 `requireAdministrator`；`WindowId` 经 `XamlRoot.ContentIslandEnvironment.AppWindowId` 取得（页面没有 `Window` 引用）。**文件选择留在呈现层、文件读写留在 Core**（`JsonGameSettingsStore` / `LegacyUserSettingsImporter` 已是同一形态：Core 掌握配置格式与文件读写，路径来自 `IGameDataLocations`）；不为选择器造 Core 接口 + Windows 适配器，因为它是单消费方且无法被现有测试层锁定的抽象（App.Tests 不实例化 XAML / 无消息泵）。选择器失败等于用户放弃选择，不写任何数据 | [FEAT-03 任务档案](development/review-tasks/2026-10-07/FEAT-03.md)、[开放风险登记表条目 12](development/open-risks.md) |
| 自检诊断报告只进剪贴板、selfcheck 报告产出即 0（FEAT-04，2026-10-08） | 报告是**只读聚合用例**（`DiagnosticsService`，分节容错、Core 零中文字面量，Worker `selfcheck` 与 App 生成报告共用同一接缝成员），输出**仅进页面预览 + 剪贴板复制、不落盘**——"全程只读"的字面落实，且避免产生含用户名 / 路径的留存文件；脱敏开关隐藏用户名与绝对路径、只重画不重读。selfcheck 是诊断不是修复：**报告产出即退出码 0**，分节失败只在报告与 `worker.log` 逐节留痕（查询失败 Error / 缺失与警告 Warning），不翻转退出码；不写优化事件记录。报告内容需在真实机器手工核对一次（开放风险登记表条目 13） | [FEAT-04 任务档案](development/review-tasks/2026-10-07/FEAT-04.md)、[系统集成 · Worker 命令契约](system-integration.md#worker-命令契约) |
