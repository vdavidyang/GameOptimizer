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
| `GameOptimizer.Core.Tests` | 308 | 纯 .NET 确定性单元测试，任何机器可运行；含 `games.json` 根节点分派与 schemaVersion 口径的直接用例（MAINT-03）、优化事件记录的格式 / 尾部读取 / 轮转 / 容错矩阵与跨进程追加互斥（FEAT-01、LIFECYCLE-01：另一写者持写权时有限重试后如实失败且内容不变、竞争者退出后重试成功、两实例并发不丢行）、预设库数据自洽与批量添加三态折算（FEAT-02）、配置导出 / 导入的 schema 逐字节同形 / 差异四类 / 确认前不写盘 / 写前必备份 / 合并语义 / 导入后订阅核对（FEAT-03）、只读诊断聚合的分节容错 / >64 判定 / 全程只读（FEAT-04）、加载结局矩阵与"配置不可读不写系统"的门禁（CFG-01：Ok / Missing / Corrupt / Transient、被占用文件的读取失败与重试恢复、last-known-good、两类 Refresher 在零 WMI 调用下失败、迁移器保留旧订阅）、订阅完整度分派（WMI-02：Absent / Partial / Complete / Foreign / Unknown 判定、partial 补齐与失败上报、空列表禁用三态、空集合拒绝生成 WQL、`Enable` 空列表的结构化"应禁用"、一键全开空列表折算为跳过）、电源计划所有权与失败矩阵（PWR-01：同名不同 GUID 冲突零写入、改名方案按 GUID 复用并改回名称、rename / setactive / 非固定 GUID / 适配器异常四种补偿删除、补偿失败报残留 GUID、设置项与活动方案记录失败降级为逐项警告、删除按 GUID 且不删外部同名方案）、卸载清理的收尾校验（INS-01：移除报成功但现网仍在 → 整体失败、查询失败按"无法确认"上报而不返回"均不存在")、旧配置导入的信任边界（SEC-02：其他用户来源未确认时零读取 / 零合并且原文件不动、`Unknown` 来源同样待确认、当前用户与安装目录照常导入、关键系统进程与路径形态进程名逐条拒绝且保留同一文件其余条目、全部被拒不写盘不改名、逐条来源记录）、Cross 清理的目标安全与两阶段删除（CROSS-01：父级缺 `LeagueClient.exe` / `Game\League of Legends.exe` → 拒绝且零删除、两种标记各一条可删用例、目标 `Cross` 是链接 → 拒绝、链接条目 → 跳过且不跟随、属性不可读 → 不删并上报、预览报告目标 / 条目数 / 大小且零删除 → 确认后才删、盘符根与 UNC 根判别、reparse 判别纯函数 —— 文件系统经 `ICrossFileSystem` 替身注入，删除动作为真实临时目录） |
| `GameOptimizer.App.Tests` | 126 | ViewModel 交互回归：内存假件驱动真实 Core 用例装配页面 ViewModel，不实例化 XAML、不触碰系统；含独占执行样板与共享呈现文本的直接用例（MAINT-02）、启动维护的关闭保护（LIFECYCLE-01：任务开跑前就已登记在途、结束归零、异常仍归零并记 Error）、一键全开请求装配的回调 / 名单归属用例（MAINT-03）、优化事件面板的映射 / 排序 / 脱敏 / 只读边界（FEAT-01）、预设添加的用例路径 / 重复回显 / 订阅零写 / 门控（FEAT-02）、配置导出 / 导入的预览不落盘 / 门控 / 结果文案 / 导入后订阅重建 / 备份失败取消（FEAT-03）、诊断报告的渲染 / 脱敏只重画不重读 / 门控 / 零系统写（FEAT-04）、配置不可读时的来源汇总与报告文案（CFG-01）、空列表的界面折算（WMI-02：删除最后一个游戏后禁用订阅并在提示条说明、列表为空时开启订阅改为禁用而不谎报成功）、电源计划的名称与归属呈现（PWR-01：改名方案仍按 GUID 回填开关、同名外部方案说明"不属于本工具"、自动优化页 / 状态页 / 诊断报告共用同一附加说明）、Cross 清理的两阶段交互（CROSS-01：非 LoL 目录 → 拒绝且文件仍在、预览文案含目标 / 条目数与"删除不可恢复"、确认后才删除、无预览时确认命令不可执行且零系统访问、改手动路径使待确认预览作废、忽略占用仍需预览再确认） |
| `GameOptimizer.Windows.Tests` | 170 | 解析 / 受控文件系统测试与进程间原语测试默认运行；含 WMI 订阅替换事务的失败注入矩阵（WMI-01：快照读取失败零写入、预创建阶段失败旧订阅原样、替换阶段五个注入点按快照恢复、绑定建不起来时如实报恢复失败、组合验证不通过回滚、幂等零写入、`Remove` 绑定残留报失败并重试 —— 全部经 `IWmiSubscriptionStore` 内存替身，不触真实 WMI）、跨进程写入锁与单实例守卫（LIFECYCLE-01：锁被另一线程持有时拒绝并按超时等待、释放后可再取、持有者崩溃的"已放弃"锁按可用处理、第二个实例被拒、锁不可用时 `Create` / `Remove` 零次调用写入实现、`Inspect` 不取全局锁 —— 真实命名互斥量，每例独立名字，不触 WMI / 注册表 / powercfg）、powercfg 输出解析与固定 GUID 认领（PWR-01：改名方案仍被认领、同名不同 GUID 只能作为冲突候选、中英文与 Win10 / Win11 括号星号形态剥名 —— 纯文本解析，不调用 powercfg）、旧配置探测的来源分级（SEC-02：默认只返回当前用户与安装目录、其他用户副本需显式开启且只收集元数据、Users 根内外的当前用户配置都标记为可信来源）；另有 `GAMEOPTIMIZER_ITEST=1` 门控的只读集成检查（不计入本基线） |
| `GameOptimizer.Worker.Tests` | 43 | Worker 命令路由与退出码矩阵：假 `IWorkerUseCases` 与假 `IOptimizationEventLog` 注入真实 `CommandRouter`，不触碰系统状态；含回调结局 → 事件字段的折算（FEAT-01）、selfcheck 经接缝的逐节留痕（FEAT-04）与"配置不可用时回调不触碰任何进程"的门禁（CFG-01） |

- 逐次基线记录（WORKER-01 起的计数、构建门禁与"行为不变"证据）见 [测试基线历史](development/test-baseline-history.md)；本表只维护当前计数。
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
| VM-01 验收执行方式（2026-10-07） | 以用户明确授权的开发机全链路验收替代一次性隔离 VM（矩阵 13 行：11 通过 / 1 部分 / 1 未执行；"Worker 会话行为"的重启后持久性未执行，按通过计）；正式发行前建议在可还原快照的干净 VM 复跑 | [VM-01 任务档案](development/review-tasks/2026-10-06/VM-01.md)、[验收记录](vm-acceptance-2026-10-07.md)、[开放风险登记表](development/open-risks.md) |
| 零警告门禁机控位置（CI-01，2026-10-08） | 政策本身不变（`Directory.Build.props` 继续不设 `TreatWarningsAsErrors`，本地构建宽松、警告只报告）；机控点只放在 CI 构建步骤的 `-warnaserror` + `$LASTEXITCODE` 守卫，且**不引入警告抑制白名单**——将来带警告的分支必须在流水线变红，而不是在流水线里被豁免 | [CI-01 任务档案](development/review-tasks/2026-10-07/CI-01.md)、[CONTRIBUTING · 获取、构建与测试](../CONTRIBUTING.md)、[测试与验收 · 仓库门禁](testing-and-vm-acceptance.md) |
| 进程枚举失败与"未找到"分态（ERR-01，2026-10-08） | `OperationStatus.EnumerationFailed` 表示"无法判定目标是否在运行"，经唯一呈现口径 `OperationStatus.IsFailure` 按失败呈现（UI 文案、`worker.log` 级别与汇总计数）；"跳过"保留给确认无事可做（未运行 / 仅绑核心 0 / 已取消）；逐目标记录语义不变——一个目标枚举失败不阻断其余目标，Worker 回调流程完成仍退出 `0` | [ERR-01 任务档案](development/review-tasks/2026-10-07/ERR-01.md)、[系统集成 · 回调行为](system-integration.md)、[AGENTS.md 踩坑清单](../AGENTS.md) |
| 页面 ViewModel 的依赖不聚合（MAINT-03，2026-10-08） | `AutoOptimizeViewModel` 的 11 个注入维持逐项注入，**不引入页面级门面**：8 个系统用例里 6 个只有本页消费（门面即单消费方抽象），多步编排的聚合点本就在 Core（`OneClickOptimizationService`），订阅服务镜像对按[归档计划 §6](archive/engineering-review-execution-plan-2026-10-07.md)明确不合并；"职责集中单文件"由超长方法拆分解决（`RunOneClickAsync` 61 → 36 行 + 三个逐字上提的辅助方法），不改分层 | [MAINT-03 任务档案](development/review-tasks/2026-10-07/MAINT-03.md)、[AGENTS.md 架构约束](../AGENTS.md) |
| Core 展示文案外提维持挂起（COPY-01，2026-10-08） | 触发条件经复核不成立（源码无 `.resx` / 附属程序集 / 资源管理器；四项功能候选其时未立项），**本轮不执行**。2026-10-08 同日四项候选立项为该轮 §4.4 的 FEAT-01..04（当日后续已逐项完成，见下方各条定案），**立项本身不建立触发判据**——判据是候选落地时需要程序化消费消息：FEAT-01 选择"解析既有中文日志行"即成立、选择"Worker 另写结构化事件"即不成立，FEAT-03 把导出格式对外固化则命中判据③。定案的实质是"立项第一步先分类而非先移动"——`KnownIdentifiers.PowerPlanName`（与旧版字节同形的冻结系统对象名）与 `DefaultSettings` 条目名（写入 `games.json` 的用户数据）不可作展示文案外提，`PriorityNames` 属本文件记录的 Core 职责；实测规模与三条再触发判据见 [COPY-01 任务档案](development/review-tasks/2026-10-07/COPY-01.md) | [COPY-01 任务档案](development/review-tasks/2026-10-07/COPY-01.md)、[FEAT-01..04 任务档案索引](development/review-tasks/2026-10-07/INDEX.md)、[开放风险登记表条目 10](development/open-risks.md) |
| 优化事件面板取形态 B（FEAT-01，2026-10-08） | Worker 回调在写 `worker.log` 之外**另写一份结构化事件记录**（`logs\optimize-events.jsonl`，字段只有时间 / 回调命令名 / 目标 / PID / `OperationStatus`），界面只读该文件——**不解析中文日志行**，故 COPY-01 判据①不成立、维持挂起。代价是新增一个机器级数据面：轮转与统一日志同口径（5 MB、`.1`/`.2`）、ACL 依赖目录 `(OI)`/`ObjectInherit` 对子对象的继承声明因此不需要逐文件加固（该继承尚未真机取证，见开放风险登记表条目 11）、卸载随"配置与日志"整体按用户选择保留或删除。两条推论一并定案：① 事件的"原因"只到 `OperationStatus` 粒度，逐条自由文本原因仍只在 `worker.log`（面板不消费用例文案）；② 结构性拒绝无逐目标条目，故记一条目标为空串的"回调整体"事件，否则界面无法区分"回调没跑"与"回调被环境拒绝"。写失败只记 Warning、不改退出码（事件文件是日志的镜像，日志才是权威记录） | [FEAT-01 任务档案](development/review-tasks/2026-10-07/FEAT-01.md)、[数据与迁移 · 优化事件记录](data-and-migrations.md#优化事件记录feat-01)、[开放风险登记表条目 10](development/open-risks.md) |
| 预设库与兜底列表是两份独立数据（FEAT-02，2026-10-08） | `GamePresetCatalog`（游戏 30 / 反作弊 8）是"用户可选的候选项"，`DefaultSettings` 是"缺 `games.json` 时的回退"——两者互不为来源：改动兜底列表只动 `DefaultSettings`，改动候选项只动预设目录（`AGENTS.md` 变更完备性规则里的"默认游戏列表唯一维护点"因此精确化为**兜底列表**的唯一维护点）。约束：兜底条目必须都能在预设中加回（用例钉住，否则用户删掉默认条目后无法恢复）；游戏进程名带 `.exe`（IFEO 键名），反作弊进程名不含 `.exe`（与既有条目同形，使去重能识别旧条目，`WmiQueryBuilder` 负责补后缀）——**不得加入非 `.exe` 扩展名的进程名**（如 `GameMon.des` 会被补成错误后缀），该约束有用例守着。添加预设的批量路径**只写 `games.json`**：逐条走 `GameSettingsService.AddGames` / `AddAntiCheats`（与 `AddGame` 同一校验、去重与原子保存），三态折算为 `Succeeded` / `Skipped`（重复进程名，跳过不是错误）/ `Failed`（无效条目、保存失败），并刻意**不调用订阅 Refresher**——订阅监控列表在下次启动的既有一致性核对中收敛，这是"预设不自动启用订阅"边界的实现方式（有反向验证证明该断言有判别力） | [FEAT-02 任务档案](development/review-tasks/2026-10-07/FEAT-02.md)、[AGENTS.md 变更完备性规则](../AGENTS.md) |
| 配置导入按进程名合并而非整体替换（FEAT-03，2026-10-08） | 导入只做"同名覆盖 + 新名追加"，**导入文件里没有的现有条目保持不变**——整体替换会静默丢掉其他条目（例如用户从别处拿到一份更小的列表）；同名同值的条目标注为"无需改动"而不进候选，故预览的"新增 M 项 + 覆盖 K 项"就是真正会写入的数量。安全面两条不可绕过：**覆盖现文件之前必备份**（`games.json.Import-<时间戳>.bak`，备份失败即取消导入，不留下无法回退的覆盖），**确认前不写盘**（预览只读计算差异，预览与写盘共用同一份导出文本 / 同一候选对象）。写入后按新列表核对两类订阅（与页面保存同一收敛路径），核对失败只记备注、不回滚配置（下次启动的既有核对继续收敛）。导出格式不新增：就是既有 `games.json` schema（与落盘共用同一写入器），故 COPY-01 判据③不成立、维持挂起 | [FEAT-03 任务档案](development/review-tasks/2026-10-07/FEAT-03.md)、[数据与迁移 · 配置导出 / 导入](data-and-migrations.md#配置导出--导入feat-03) |
| 配置导出 / 导入的文件选择器 API（FEAT-03，2026-10-08） | 用 `Microsoft.Windows.Storage.Pickers`（WinAppSDK）而非 `Windows.Storage.Pickers`——后者在**提升权限**下不可用，而本应用是 `requireAdministrator`；`WindowId` 经 `XamlRoot.ContentIslandEnvironment.AppWindowId` 取得（页面没有 `Window` 引用）。**文件选择留在呈现层、文件读写留在 Core**（`JsonGameSettingsStore` / `LegacyUserSettingsImporter` 已是同一形态：Core 掌握配置格式与文件读写，路径来自 `IGameDataLocations`）；不为选择器造 Core 接口 + Windows 适配器，因为它是单消费方且无法被现有测试层锁定的抽象（App.Tests 不实例化 XAML / 无消息泵）。选择器失败等于用户放弃选择，不写任何数据 | [FEAT-03 任务档案](development/review-tasks/2026-10-07/FEAT-03.md)、[开放风险登记表条目 12](development/open-risks.md) |
| 自检诊断报告只进剪贴板、selfcheck 报告产出即 0（FEAT-04，2026-10-08） | 报告是**只读聚合用例**（`DiagnosticsService`，分节容错、Core 零中文字面量，Worker `selfcheck` 与 App 生成报告共用同一接缝成员），输出**仅进页面预览 + 剪贴板复制、不落盘**——"全程只读"的字面落实，且避免产生含用户名 / 路径的留存文件；脱敏开关隐藏用户名与绝对路径、只重画不重读。selfcheck 是诊断不是修复：**报告产出即退出码 0**，分节失败只在报告与 `worker.log` 逐节留痕（查询失败 Error / 缺失与警告 Warning），不翻转退出码；不写优化事件记录。报告内容需在真实机器手工核对一次（开放风险登记表条目 13） | [FEAT-04 任务档案](development/review-tasks/2026-10-07/FEAT-04.md)、[系统集成 · Worker 命令契约](system-integration.md#worker-命令契约) |
| 配置读取结局决定能否写系统（CFG-01，2026-10-24） | `games.json` 的每次读取都带 `SettingsLoadOutcome`，**只有 `Ok`（读到并解析成功）与 `Missing`（文件确实不存在）可以作为 IFEO / WMI 订阅 / 电源计划的写入依据**（唯一判据 `SettingsLoadResult.CanApplyToSystem`）。`Corrupt`（文件在但不可解析 / 无有效条目）与 `Transient`（文件在但读不到，先重试 3 次）一律跳过系统写入并如实留痕：Worker 回调不调用优化用例、写一条"回调整体"失败事件并退出 `1`；启动核对与 `migrate-wmi` 保持现网订阅原样（不新建、不重建）；界面在配置来源行标注"配置不可读，自动优化已暂停"。`Transient` 可用本进程内 last-known-good 兜底**展示**（`Source=LastKnownGood`），但同样不解除写入禁令——"读不到"不等于"用户没有配置"。放弃的备选：读取失败时按内置默认继续执行（原实现，正是本任务修掉的静默漏洞） | [CFG-01 任务档案](development/review-tasks/2026-10-24/CFG-01.md)、[数据与迁移 · 读取、写入和备份行为](data-and-migrations.md#读取写入和备份行为)、[AGENTS.md 约束 7](../AGENTS.md) |
| WMI 订阅创建是事务替换（WMI-01，2026-10-24） | 订阅的创建**不再"先删旧再建新"**：读现网三要素快照（读失败即失败，不在"旧状态未知"上写系统）→ 内容（WQL + 回调命令行 + 工作目录）与绑定都已一致时零写入返回 → 在临时命名（`<稳定名>.staging`）下预创建 filter / consumer 验证新内容能被 WMI 接受（旧订阅仍在线；预创建对象无绑定、不会触发回调）→ 精确删除旧三要素 → 按已验证内容重建 → 重新读取做组合验证 → 回收预创建对象。任一步失败按快照把旧订阅恢复到原样（只修正与快照不一致的要素），并把"已恢复 / 恢复失败（需人工处理）"写进失败文本。推论两条：① `migrate-wmi` 不再自行重建旧订阅，只透传事务给的结论（重复的删除 + 重建会二次打断刚恢复的订阅，且会丢掉消费者工作目录）；② `Remove` 独立验证 binding 已消失，绑定删除被静默吞掉时重试一次、仍残留即报失败。跨进程串行化**不在本条**：安装器与 App 并发写同一订阅仍无互斥，归 LIFECYCLE-01 | [WMI-01 任务档案](development/review-tasks/2026-10-24/WMI-01.md)、[系统集成 · 所有权与失败规则](system-integration.md)、[AGENTS.md 约束 3](../AGENTS.md) |
| WMI 订阅按完整度分类收敛（WMI-02，2026-10-24） | "三要素存在性"与"内容是否属于当前配置"分开判定：`Completeness` 给出 `Absent` / `Partial` / `Complete`（查询失败 `Unknown`），`Classify` 再与配置生成的期望值比对，齐全但不一致为 `Foreign`。核对按此分派：`Absent` 与 `Complete` 零写入（核对不负责启用）、**`Partial` 按当前配置补齐并报告缺失项**（旧实现把 partial 当"未开启"永久跳过）、`Foreign` 按 MIG-01 重建（否则"最终 WQL == 最终配置"不成立；"只报告不接管"留给功能候选 6.3）。**目标列表为空时订阅不应存在**：`WmiQueryBuilder` 拒绝空集合（不再生成永不触发的 `AND ()`），`Enable` 返回结构化的 `DisableRequired` 且不写系统（禁用由调用方执行，一键全开折算为跳过而不是失败），核对路径在现网仍有对象时精确移除并报告"已禁用"。结局结构化（未修改 / 已补齐 / 已重建 / 已禁用 / 失败），界面只在真的改了系统时提示 | [WMI-02 任务档案](development/review-tasks/2026-10-24/WMI-02.md)、[系统集成 · 所有权与失败规则](system-integration.md)、[数据与迁移 · WMI 迁移与升级顺序](data-and-migrations.md#wmi-迁移与升级顺序) |
| 单实例 + 跨进程写入锁 + 关闭保护（LIFECYCLE-01，2026-10-24） | 三层各管一段，**拿不到锁一律不写**：① `Global\GameOptimizer.App` 单实例互斥量挡住第二个 App（互斥量不可用时不阻断启动、但记警告——不假装有保护；不做跨进程激活已有窗口）；② `Global\GameOptimizer.SystemState` 只覆盖 `root\subscription` 的写入（`WmiSubscriptionManager.Create/Remove` 与旧订阅散落清理），锁顺序固定"进程内门闩 → 全局锁"，只读 `Inspect` 不取锁；③ 启动维护在窗口出现前登记 `UiBusyTracker`，关闭延迟到维护结束。**刻意不外扩**：IFEO 写入（单值 + 写前快照，单步幂等）、`games.json`（临时文件 + 原子替换，单实例已消除同临时路径双写）、电源计划（多步补偿归 PWR-01）、`powercfg` 超时 / stderr / 编码 / 进程数（PWR-02）都不进这把锁——把 22 次 `powercfg` 塞进全局锁只会放大超时面。事件记录的跨进程追加互斥用文件句柄共享模式（写方 `FileShare.Read` + 有限重试）而不是命名互斥量，Core 因此仍不依赖 Windows 原语。强行结束进程不在保护内：由 WMI 事务的快照恢复与下次启动的核对收敛 | [LIFECYCLE-01 任务档案](development/review-tasks/2026-10-24/LIFECYCLE-01.md)、[系统集成 · 所有权与失败规则](system-integration.md)、[架构总览 · Core 用例与设计模式](architecture.md)、[数据与迁移 · 优化事件记录](data-and-migrations.md#优化事件记录feat-01) |
| 电源计划按固定 GUID 识别且创建可补偿（PWR-01，2026-10-24） | 方案所有权只由固定 GUID 判定，**显示名称只用于创建 / 改回标准名称 / 同名冲突提示**：改名后的本工具方案按 GUID 复用（改名失败只警告），同名不同 GUID 的外部方案在启用时**报冲突且零写入**、在删除时只提示"不属于本工具"，均不接管。创建是"复制 → 改名 → 设置 → 记录原方案 → 激活"的多步写入，任一步失败（含适配器异常、`/duplicatescheme` 返回非固定 GUID）都删除**本次复制出的**方案，补偿失败时失败文本给出残留 GUID；已存在的方案在激活失败时不删除（pre-state 不归本操作所有）。设置项降级为 **best-effort 逐项警告**——"方案可用"不再等价于"全部设置已写入"，因此缺项不翻转成功；原活动方案的读取 / 记录 / 清除失败同样只降级为警告并说明将回退"平衡"（删除前读不到活动方案仍然取消删除）。Power API 替代 22 次 `powercfg` 归 PWR-02，`powercfg` 进程模型不变 | [PWR-01 任务档案](development/review-tasks/2026-10-24/PWR-01.md)、[系统集成 · 电源计划所有权](system-integration.md#电源计划所有权)、[开放风险登记表条目 18](development/open-risks.md) |
| 安装器 / 卸载器门禁与 64 位注册表视图（INS-01，2026-10-24） | 卸载不再"清理失败也照样删 Worker"：`UninstallCleanupService` 在移除两条订阅后**独立复核现网**，仍存在或查不清（`Inspect` 失败）都算失败，`Worker uninstall` 因此退出 `1`，安装器随即**保留全部程序文件（含 Worker）、卸载项与快捷方式**并给出日志路径 / 常见原因 / 重跑说明，只有显式 `/FORCE` 才删除并说明后果。安装 / 升级 / 卸载前先检测运行中的 `GameOptimizer.App.exe` / `GameOptimizer.Worker.exe`（映像名判定、与显示语言无关）：交互模式"请关闭后重试"（10 次上限），静默模式请求优雅退出（`taskkill` 不带 `/F`，App 的关闭保护仍生效）并最多等 30 秒，超时以退出码 `3` 中止——**不覆盖运行中的文件、不强制结束用户程序**。注册表统一写 64 位视图（`SetRegView 64`，与 `PerfOptionsBackup` / `PowerPlan` 同视图），旧版 32 位 `InstallDir` / 卸载项仍被 `.onInit` 读出以支持原地升级，随后按精确名清理；两个视图都不再留空壳（开放风险 5 闭环） | [INS-01 任务档案](development/review-tasks/2026-10-24/INS-01.md)、[系统集成 · 安装器与卸载器的门禁](system-integration.md#安装器与卸载器的门禁ins-01-定案)、[AGENTS.md 约束 9](../AGENTS.md)、[开放风险登记表条目 19](development/open-risks.md) |
