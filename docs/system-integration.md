# Windows 系统集成

> 状态：现行规范；Windows 系统写入与 Worker 契约以源码和本文为准。

本文说明 GameOptimizer 拥有的 Windows 系统状态、Worker 的调用方式，以及卸载时会恢复或删除哪些内容。修改这些行为前，也要执行[测试与 VM 验收](testing-and-vm-acceptance.md)中的隔离虚拟机清单。

> 最后核对：2026-12-31。

## 权限与进程模型

- 安装器要求管理员权限，以便安装到 64 位程序目录（NSIS 的 `$PROGRAMFILES64`，即 `C:\Program Files\GameOptimizer`）、写入机器级注册表、设置 ProgramData ACL 并注册 WMI 订阅。
- App 清单要求管理员权限（`requireAdministrator`）：**整个 App 进程**——WinUI 渲染、ViewModel、JSON 解析、文件选择器——都以高完整性运行，这是当前架构的诚实边界。特权操作的写入面收敛在 Core 用例之后：UI 不直接触碰系统，注册表 / WMI / 电源计划 / 进程 / ACL 访问全部经 Windows 适配器执行并受仓库契约约束（所有权、快照恢复、精确匹配，见根目录 `AGENTS.md` 与本文）。当前调用边界、兼容性假设与保留清单的理由已记录：既然 App 本身已是提升进程，游戏优先级页的单项 IFEO 启用、禁用与批量写入统一走同一个 `GamePriorityService`（不再为单项启用额外拉起 `Verb=runas` 的一次性 Broker，避免开启弹两次 UAC 而关闭/批量不弹的不一致路径）。`broker <管道> <SID>` 命令作为保留的一次性 IPC 切片继续存在并已加固，但尚未覆盖全部写入路径，因此清单仍不变。把 UI 降为中完整性、经 broker / Worker 窄接口提权执行系统写入的改造仍需真实低权限账户验收，见[开放风险登记表条目 27](development/open-risks.md)。
- 永久 WMI 命令行消费者在非交互式系统上下文（Session 0）启动 `GameOptimizer.Worker.exe`。WMI 回调不依赖 GUI 常驻。
- Worker 是内部 WinExe；不要为它增加普通用户快捷方式、启动项、交互输入或控制台 UI。
- Worker 日志位于 `%ProgramData%\GameOptimizer\logs\worker.log`，GUI 日志位于同目录的 `gui.log`；四条回调命令还把结局追加进同目录的 `optimize-events.jsonl`（字段契约与轮转 / 追加口径单点维护在[数据与迁移 · 优化事件记录](data-and-migrations.md#优化事件记录)：两条优化回调逐目标，游戏退出还原 / 游戏启动激活各记一条回调整体行）。

本地构建默认未签名。正式 Release 的签名状态以该 Release 的发布说明和[发布检查单](release-checklist.md)为准。仓库 secret `SIGNING_CERT_PFX`（与 `SIGNING_CERT_PASSWORD`）未配置时，流水线跳过签名与验签步骤并发布**未签名**产物，但 `build-release.yml` 会强制把该 GitHub Release 标为 **`prerelease: true`**（已配置证书时 `prerelease: false`），并用 `check-release-risk-gate.ps1` 在 Release 说明（UTF-8 无 BOM）追加中文《未签名构建说明》。这样 `GitHubReleaseFeed` 按既有规则跳过 `prerelease` / `draft`，应用内更新检查不会把未签名版本反复推给旧客户端（`GitHubExplicitUpdateInstaller` 强制校验 Authenticode `Valid` 与时间戳，本就拒绝未签名包）。手动下载未签名产物仅限人工核对验证。所有 tag Release 都由 CI 生成 `SHA256SUMS.txt` 安装包哈希清单并随附件发布（校验方式见 README）；哈希只保证分发完整性、不构成来源保证。

## WMI 永久事件订阅

订阅位于 `root\subscription`，由 `__EventFilter`、`CommandLineEventConsumer` 和 `__FilterToConsumerBinding` 三部分组成。

| 用途 | Filter 名称 | Consumer 名称 | Worker 命令 |
| --- | --- | --- | --- |
| 反作弊进程优化 | `SGuardProcessCreated` | `SGuardOptimizerConsumer` | `optimize-anticheat` |
| 游戏进程亲和性 | `GameProcessCreated` | `GameAffinityOptimizerConsumer` | `optimize-game-affinity` |
| 游戏退出还原电源计划（默认关） | `GameProcessExited` | `GameExitPowerPlanRestoreConsumer` | `restore-power-plan` |
| 游戏启动自动激活电源计划（默认关） | `GameProcessLaunched` | `GameLaunchPowerPlanConsumer` | `activate-power-plan` |

Core 的 `WmiQueryBuilder` 为未带后缀的进程名补上 `.exe`，并构造监听 `Win32_Process` 事件的 WQL：三条创建事件订阅轮询间隔为 5 秒，退出事件订阅为 10 秒（`__InstanceDeletionEvent`，与创建事件同一套名称条件、引号转义与空集合拒绝；退出事件频率低于启动、10 秒在还原时延与 WMI 轮询开销之间取保守值，定案）。Consumer 命令包含带引号的 Worker 绝对路径和明确的工作目录，不依赖 PATH 或用户环境变量。所有 `ManagementScope` 经 `WmiNamespaces` 工厂（`OpenSubscription` / `OpenCimV2`）打开，共用同一 30 秒操作超时。连接超时之外，枚举（`EnumerationOptions.Timeout`）、写入（`PutOptions.Timeout`）与删除（`DeleteOptions.Timeout`）也统一显式设置同一上限——`ConnectionOptions.Timeout` 不覆盖 `searcher.Get` 的枚举过程；WinMgmt 停止或提供程序挂起时，Inspect / Enable / Disable 都在有限时间返回结构化失败（真实停服注入待隔离 VM 补证）。

### 所有权与失败规则

- 只有 filter、consumer、binding 全部存在且检查结果完整时，订阅才算完整。
- **创建是事务替换，不是"先删后建"（定案）**：① 读现网三要素快照（读失败即失败，绝不在"旧状态未知"的前提下写系统）；② 现网内容（WQL + 回调命令行 + 工作目录）与绑定都已一致时零写入返回；③ 在临时命名（`<稳定名>.staging`）下预创建新 filter / consumer，验证新 WQL 与回调命令行能被 WMI 接受 —— 此阶段旧订阅仍在线，预创建对象没有绑定因此不会触发回调；④ 精确删除本工具旧三要素（binding → filter → consumer）；⑤ 按已验证内容重建 canonical 三要素并做组合验证；⑥ 回收预创建对象。staging 的 binding / filter / consumer 删除异常与复核残留以 `WmiStagingCleanupWarning` 结构化附在结果上，主事务仍按三要素验证决定成功 / 失败，后续创建 / 移除按精确名称继续收敛。
- **失败按快照恢复**：④⑤ 任一步失败都按快照把旧订阅恢复到原样（只修正与快照不一致的要素），并把"旧订阅已按快照恢复"或"旧订阅恢复失败（链路可能已断开，需人工处理）"写进失败文本 —— 不谎报成功、不静默留空。同一结论另以 `WmiSubscriptionRestoreOutcome`（`NotAttempted` / `Restored` / `RestoreFailed` / `VerifyMismatch`）结构化返回，经 `WmiOperationResult` → `WmiSubscriptionEnableResult` / `WmiSubscriptionRefreshResult` → `SystemRepairItemResult` 透传，修复计划的失败汇总据此判断链路是否可能已断开，不解析中文文本：只在结构化结局为 `RestoreFailed` / `VerifyMismatch` 时提示"恢复未确认"，不笼统宣称目标保持原样。`migrate-wmi` 因此不再自行重建旧订阅，只透传该文本结论。
- 删除顺序是先 binding，再 filter 和 consumer。Binding 依据被引用对象的 `__RELPATH` 精确匹配；禁止按子串广泛清理（`__FilterToConsumerBinding` 的枚举、后缀匹配与删除收敛在 `WmiSubscriptionBindings` 单点，检查器 / 旧订阅适配器 / 事务清理共用；`DeleteBindingsReferencing` 的语义是"删除引用任一对象的全部绑定"，精确配对判定只在快照的 `Exists`）。
- 共享端点的边界固定为：按对象删除会清理引用该 canonical filter 或 consumer 的全部 binding，但只按本次请求的精确名称删除 canonical filter / consumer 实例；未被请求命名的共享对象实例和完全无关的 binding 保留。恢复中心对 filter / consumer 任一端缺失的 binding 报为悬空引用，查询或复核失败保持未知 / 结构化失败，不折算为空。
- 移除**独立验证 binding 已消失**：绑定删除在真实实现里走"精确引用扫描 + 逐条删除"，单条失败会被吞掉，因此残留时重试一次，仍残留即报失败（旧实现只看 filter / consumer）。
- 部分创建或删除必须报告失败。“filter 存在”不能用来证明订阅已启用。
- **现网状态按完整度分类，不再只有"开启 / 未开启"（定案）**：`WmiSubscriptionState.Completeness` 给出
  `Absent`（三要素都不存在）/ `Partial`（只存在一部分）/ `Complete`（齐全；查询失败为 `Unknown`），
  `Classify` 再与当前配置生成的期望值比对，齐全但 WQL 或回调命令行不一致记为 `Foreign`（旧版本 / 旧脚本 / 其他工具写入）。
  核对按此分派：`Absent` 零写入（核对不负责启用）、`Complete` 零写入、**`Partial` 按当前配置补齐并报告缺失项**、
  `Foreign` 默认按当前配置重建（除非开启下方 `ReportForeignOnly`）；任一步失败如实报失败，不把"没做修改"报成"已修复"。
  **条件化放宽（默认不变）**：机器级 opt-in 设置 `HKLM\SOFTWARE\GameOptimizer\SubscriptionPolicy\ReportForeignOnly`
  （DWORD，默认关，读取失败 / 未知值按关折算）开启时，核对路径对 `Foreign` 折算为结构化"报告跳过"
  （`WmiSubscriptionRefreshOutcome.ForeignReported`，零写入、明示关闭开关后下次核对收敛），不再自动接管；
  策略位只门 `Foreign` —— `Partial` 补齐、空列表禁用与查询失败零写入三条规则不被门禁；手工修复
  显式旁路策略位（用户逐项确认）；卸载清理仍无条件移除四条订阅；默认关 = 冻结口径逐字节一致。
- **目标列表为空时订阅必须被禁用（定案）**：空列表拼不出合法 WQL（`WmiQueryBuilder` 对空集合直接抛异常，
  不再生成永不触发的 `AND ()`），因此 `Enable` 对空列表返回结构化的"应禁用"结局（`DisableRequired`，**不写系统**），
  由调用方改走禁用：核对路径在列表为空且现网仍有对象时精确移除订阅并报告"已禁用"，本来就没有订阅时零写入；
  删除最后一个游戏后的保存、导入与下次启动核对都走这条路径，界面同时给出提示。
- **订阅目标先过准入策略**：四条订阅只按可写入目标生成 WQL——受保护系统进程（`lsass` / `csrss` 等 12 个）与路径形态的进程名被过滤；列表非空但全部被拒时按空列表同一规则返回 `DisableRequired`、零写入，失败文本列出被拒取值。启动核对、配置导入后的核对、配置档切换与健康中心的目标计数 / 期望查询共用同一份过滤结果，因此被过滤条目不会被当成订阅漂移。
- **写入是两层锁、单方向的（定案）**；详见本节的锁顺序说明。
  - 进程内 `SemaphoreSlim` 保护 `System.Management` 对象与替换事务——管理器全部公开方法经这一进程内门闩串行（原始 WMI 操作收敛在内部 `WmiSubscriptionOperations` 接缝），门闩等待自身有上限（60 秒 = 跨进程锁等待 + 一次 WMI 操作超时），超时的调用方得到结构化失败、操作体不会执行。
  - 跨进程命名互斥量 `Global\GameOptimizer.SystemState` 只包住 `Create` / `Remove`。App、Worker（Session 0 回调与安装器调用的 `migrate-wmi` / `uninstall`）共用同一锁名，因此两个进程不会把对方"已删旧、未建新"的中间状态当成现网快照。
  - 拿不到锁（30 秒超时 / 打不开）即返回带原因的失败且**一次也不写系统**；只读的 `Inspect` 不取全局锁——写者持锁期间状态页仍可读取现网。
  - 旧订阅散落清理（`LegacyWmiSubscriptionFinder.Remove`）绕过管理器，也取同一把锁。
  - 锁顺序只有一个方向（进程内门闩 → 全局锁），没有反向持有的路径。
- App 侧另有单实例互斥量 `Global\GameOptimizer.App`（第二个实例提示后退出）与"启动维护在途时延迟关窗"；两者都不覆盖被强行结束的进程，那种情况下由上面的快照恢复与下次启动的核对收敛。
- 旧版迁移按 Consumer 命令中引用的 `SetAntiCheatOptimizer.ps1` 识别旧订阅。该文件名和当前稳定标识属于升级兼容契约，未经迁移不得改名。
- **游戏退出还原订阅与创建事件订阅相互独立**：开关默认关、不存在即关闭，开启与关闭只核对 / 创建 / 移除本订阅自己的三要素，不改变其余订阅；空目标列表同样按 `DisableRequired` 处理（零写入）；启动核对与配置导入后的核对按同一规则收敛。WQL 目标只含**参与退出还原**的游戏（条目 `ExitRestoreParticipation` 为 `Exclude` 的不进 WQL）；全部游戏被排除时返回独立的"订阅应禁用"文案（区别于准入过滤），绝不生成永不触发的 WQL。
- **游戏启动自动激活订阅同一形态**：`GameProcessLaunched` / `GameLaunchPowerPlanConsumer` 默认关、独立生命周期，与退出还原订阅互不联动（可单独开启）；核对 / 开关 / 空列表 / 准入策略与上条同一套规则，WQL 目标同样只含参与启动激活的游戏（全部被排除时独立"应禁用"文案）。
- **配置变更后的核对走同一条协调路径**：Core 的 `SubscriptionReconciliationCoordinator` 按调用方声明的变更分节选择核对对象——反作弊列表只进反作弊订阅；游戏列表进游戏相关性 / 退出还原 / 启动激活三条订阅。手工保存、预设 / 扫描批量添加、配置导入与 App 启动核对共用该协调器（收敛语义与各 Refresher 一致，见上），核对失败逐条结构化呈现且不回滚已写盘的配置；场景配置档切换**不**经过它——切换按档案开关状态走既有 `Enable` / `Disable` 开关路径（关闭档案开关的订阅必须禁用，而核对只收敛已开启订阅的内容）。配置不可作为系统写入依据时协调器统一拒绝、零写入。

### 回调行为

- **反作弊进程**：`RuntimeOptimizationService` 读取反作弊配置，为正在运行的进程设置对应优先级，并按亲和性策略绑定核心——现行冻结规则（默认）仅在总逻辑处理器数不超过 64 时构造单组掩码并绑定到最后一个逻辑处理器；混合架构感知策略（见下条）按进程主组绑定到拓扑报告的能效核掩码，多组机器使用组感知读写。未运行进程会跳过，逐进程错误会报告。现行规则下超过 64 个逻辑处理器时，该掩码不能跨处理器组指定末核，因此返回不支持且不改动进程。逻辑核心数经 WMI `root\cimv2` 的 `Win32_ComputerSystem` 读取，与订阅命名空间共用同一 30 秒操作超时并另有整体等待上限：WMI 服务挂起时按上限返回并回退进程可见核心数，回调不会无限期阻塞。
- **游戏亲和性**：`GameAffinityService` 按亲和性策略处理每个已配置游戏——现行冻结规则（默认）读取当前亲和性掩码并清除 bit 0（掩码按主处理器组解释），其余位保持不变；混合架构感知策略把掩码限制到"当前掩码 ∩ 性能核掩码"的交集。进程若只允许该核心（现行规则）或与性能核无交集（混合策略），会被跳过，因为写入零掩码会导致无可用处理器。
- **亲和性策略（逐条目覆盖）**：默认现行冻结规则与历史行为逐字节一致——默认策略不查询拓扑；只有用户显式选择混合架构感知后才查询拓扑并按同一探针选核。
  - 游戏条目可带 `AffinityPolicyOverride`（继承全局 / 现行规则 / 混合感知），游戏相关性用例按"条目覆盖 → 全局默认"逐条目解析——探针每次调用至多查询一次（首个混合请求触发），全部混合请求共用同一解析结局与回退说明；覆盖只选择既有策略、不新增掩码构造算法，条目级混合策略与全局策略一样经 `ProcessorGroupAffinityResolver.ResolvePolicy` 组感知解析（见下）。
  - 用户在状态页显式选用"混合架构感知"后（`HKLM\SOFTWARE\GameOptimizer\AffinityPolicy\Policy`，DWORD：0 = 现行规则、1 = 混合架构感知，缺省 / 读取失败 / 未知值一律按现行规则折算，随卸载整键删除），两个即时优化用例按拓扑探针逐核心报告的 `GROUP_AFFINITY` 选核：游戏限至"当前掩码 ∩ 性能核掩码"（严格子集，绝不授予原掩码之外的核心），反作弊限至当前主处理器组的能效核掩码（绝对组内掩码，与现行末核绑定同类写法）。
  - 多处理器组不合并成单个掩码。组感知路径先读取进程线程的主处理器组，再使用该组的独立 P / E 掩码通过 GROUP_AFFINITY 读写；任一线程跨组或掩码不一致时逐进程结构化失败。无法取得组内拓扑时回退现行规则。
  - 拓扑查询失败 / 拓扑不完整 / 非混合架构（EfficiencyClass 仅一档）/ P 或 E 掩码为零时回退 Standard 并如实说明：回退原因随 `RuntimeOptimizationResult.PolicyNote` 结构化携带（App"立即优化"消息前置显示，Worker 回调在 `worker.log` 写一条 Warning）。策略解析入口为 `ProcessorGroupAffinityResolver.ResolvePolicy`（纯函数）：组感知分支要求拓扑查询成功、为混合架构、各组掩码非空（不因多组而回退）；非混合 / 非组感知分支委托 `AffinityPolicyResolver.Resolve`，回退码共 6 种（`AffinityFallbackCode`：`TopologyUnavailable` / `TopologyReadFailed` / `TopologyIncomplete` / `NotHybrid` / `MultipleGroups` / `EmptyMasks`）。
  - HybridAware 组感知路径可在多处理器组和超过 64 个逻辑处理器时按进程主组运行（游戏取“当前掩码 ∩ 该组性能核掩码”，反作弊取该组能效核掩码）；Standard 路径保留反作弊末核绑定的 >64 拒绝（游戏清 bit 0 不受 >64 拒绝）。App 状态页的全局策略下拉框在拓扑查询失败、拓扑未知、>64 或非混合架构时禁用混合架构感知选项（`StatusViewModel.DescribePolicyAvailability`），但条目级 `AffinityPolicyOverride` 与已存储的全局设置在运行时仍按上述组感知解析器判定。
- **进程调度提示（机器级 opt-in 默认关）**：两条优化回调生产既有结果之后，Worker 装配层可按策略给"本次成功优化过"（身份门与优先级 / 亲和性写入都通过）的去重进程附加两项**建议性**调度提示——电源节流关断（`SetProcessInformation(ProcessPowerThrottling)` 携带 opt-out 结构体 `Version=1 / ControlMask=EXECUTION_SPEED / StateMask=0`；该信息类不支持读取，能力探测是 Worker 自身进程的一次 opt-out 写，进程局部、退出即消失）与内存优先级提升到 Normal（=5，系统默认值；对目标先读后写，**已是 5 零写入跳过**，与现有最小写入纪律一致）。同一控制器显式实现两个 IsSupported，各自探测和缓存；仅 API / 信息类不可用为 Unsupported，其他探测错误由该项动作返回 Failed（零目标写入），不阻断另一项。
  - 策略是 `HKLM\SOFTWARE\GameOptimizer\ProcessSchedulingPolicy` 双 DWORD（`Enabled` / `ApplyToAntiCheat`，默认 0；缺失 / 读取失败 / 非 1 值一律按双关折算——关 = 零调用，连能力探测都不发生；随卸载整键删除）；反作弊回调受显式子开关门控，游戏回调只受总开关门控，两条电源计划回调不触碰。
  - 提示是**建议性写**：能力不支持记结构化跳过（不是失败）、单进程失败只记该项且不传染另一项与其他进程——**都不改变回调既有结局 / 退出码 / 事件记录**（事件仍每目标一行，零写放大），只随 `RuntimeOptimizationResult.SchedulingHints` 逐条留痕（`worker.log` 每进程每项一行：应用 / 已是默认（零写入）/ 不支持（跳过）/ 失败）。提示随进程退出消失，不新增持久化还原对象；本特性不构造任何掩码，处理器组约束无关联面。
- **IFEO 漂移自愈（机器级 opt-in 默认关）**：App 启动维护的最后一步（导入 → WMI 迁移 → WMI 核对 → 自愈，**在核对之后**保证按收敛后的最终配置重写）按 `HKLM\SOFTWARE\GameOptimizer\IfeoDriftRepair\Enabled`（DWORD，默认关；缺失 / 读取失败 / 非 1 值一律按关折算——关 = 启动维护零查询零写入；随卸载整键删除）决定是否对当前配置逐游戏执行修复：先经共享 `ProcessTargetPolicy` 拒绝受保护 / 无效目标（零查询零写入），再读现网事实 → 按四态归类——`Owned` 不动、`Foreign` 只报告不接管（连写尝试都不发生）、`Drift` / `Missing` 才按既有快照 / 写入路径重写（`IfeoPriorityStore.SetPriority`：首写前快照、已有备份不覆盖首记录）、首个实际写入前确保一次整体基线快照（`BaselineSnapshotGuard`，失败结构化返回并记日志，按既定流程继续原操作；全跳过不创建基线），写入后再读一次复核（复核读取失败不改判"写入已成功"；复核仍不一致记警告说明，不改写不重试）。门禁前置：配置不可读（`Corrupt` / `Transient`）时拒绝 + 零写入并如实报告原因；单项失败逐条报告不传染；Worker 不新增自动修复入口（避免回调写放大）。
  - 保留五基础字段并追加可选 version=2 事实：启用后的每项判断记录稳定原因、动作耗时与 App 来源，同次维护共享随机关联 ID；关闭仍零查询零事件，配置不可用只记录拒绝、不写系统。修复前后值只进 `gui.log`；`IfeoDriftRepairEventQueries.LastRun` 对新行按关联 ID 取最近调用，旧行保留 120 秒近似归组；配置失败不算重写失败。状态页 / 诊断 / selfcheck 共用该读取面。事件写入失败保留 EventAppendError，不改变修复结果。
- **部署体检向导与受控自检演练**：其他工具 → 检查页的只读体检复用诊断聚合的四个部署面（Worker 与安装布局 / 数据目录 ACL / 四条订阅完整性含内容归属 / Defender 两项 —— 信息性，只报数量不收集路径），零写入、不自动修复、不修改 Defender；"最近一次自愈"随诊断报告的 `[IFEO 归属]` 分节同面呈现。
  - **受控自检演练的临时订阅**（显式确认后执行）：filter / consumer 用登记专名 `GameOptimizerDeploymentDrillFilter / GameOptimizerDeploymentDrillConsumer`，经既有 `IWmiSubscriptionManager.Create / Remove` 走**事务与全局互斥**（进程内门闩 + `Global\GameOptimizer.SystemState`，一个都不绕过）；WQL 由生产同一构造器生成、目标进程名是登记的**合成名** `GameOptimizerDrillTarget.exe` —— 没有任何真实进程叫这个名字，订阅**永不触发**（演练 = "WMI 接受生产同型内容 + Worker 以只读 `selfcheck` 真实启动退出码 0 + 按精确名清理核实零残留"的受控验收，事件真实触发到回调执行的完整链路属隔离 VM 取证面）；清理步骤保证执行，清理失败单独呈现并给出精确对象名，重跑演练收敛；不写 `games.json`、不写事件记录、不优化任何真实进程。
- **游戏退出还原电源计划**：`GameExitPowerPlanService` 先逐游戏确认**参与退出还原的游戏**（`ExitRestoreParticipation` 为 Exclude 的条目不参与判定，也不被查询——否则一个被排除但仍在运行的游戏会永久阻止还原）进程全部退出（进程枚举异常视为"无法确认"并零写入，不折算成已退出），再确认当前活动方案是本工具固定 GUID；只有两者都成立才写入：原方案记录可用且该方案仍存在时恢复游戏前方案，记录缺失 / 等于游戏方案 / 已被删除 / 切换失败时回退内置“平衡”（平衡方案回退语义）；活动方案查询或方案枚举失败一律保持现状零写入（宁可留在游戏方案，不把用户切到未知方案）。还原成功不清理原方案记录（记录指向的正是游戏前的方案，下次激活会重新记录）。不做精确会话跟踪：崩溃 / 强杀漏触发的事件由下次进程创建回调或手动关闭收敛。事件记录写一条 `target` 为空串的回调整体行。
- **游戏启动自动激活电源计划**：订阅 WQL 目标只含**参与启动激活**的游戏（`LaunchActivationParticipation` 为 Exclude 的条目不进 WQL；全部被排除 = "订阅应禁用"的独立文案，绝不生成永不触发的查询）。
  - `GameLaunchPowerPlanService` 判定顺序为"游戏方案存在（按固定 GUID）→ 读取当前活动方案 → 已是游戏方案则零写入跳过 → 记录原方案 → 激活"。
  - 方案不存在（未创建或已删除）记为跳过——方案的创建 / 删除仍由电源计划开关负责；活动方案读不到时零写入（无法记录"游戏前的方案"，退出还原将失去依据）；记录原方案失败降级为警告但继续激活（届时退出还原回退内置“平衡”）。
  - 只激活、不重建——改名与设置重应用是电源计划开关的职责，每次游戏启动只做最小写入。
  - 激活失败只记事件与日志，不重试、不阻塞游戏（下次启动事件重新收敛）。
  - 与退出还原的竞态按"全部退出才还原、任一启动即激活"收敛：活动方案已是游戏方案时本回调零写入，不会覆盖退出还原刚记录的原方案。
  - 事件记录同样写一条 `target` 为空串的回调整体行。
- **回调也做准入复核**：两条优化回调在逐目标执行前再查一次 `ProcessTargetPolicy`：受保护系统进程记为失败且零写入（不设优先级、不改亲和性），手工编辑 `games.json` 也无法绕过运行时防线；清理本工具既有 IFEO 值的恢复路径不受该策略阻断。
- **进程身份约束**：配置条目可选 `InstallRoot` 安装目录约束（schema 见[数据与迁移](data-and-migrations.md)）。
  - 约束存在时，两条即时优化回调在改动每个找到的进程之前，先经 `IProcessIdentityVerifier` 端口（Windows 适配器走 `QueryFullProcessImageName`）核对目标进程的映像路径：位于约束目录内（含子目录，目录边界对齐、大小写不敏感、正斜杠归一）才优化；映像路径读不到（进程恰好退出 / 访问被拒）或不匹配时**跳过该进程并留痕，绝不静默退化为按进程名优化**。
  - 非法约束（非法字符、通配符、引号、超长、相对路径——保存入口本应拒绝，但快照 / 手工构造的内存条目可绕过）在运行时一律**不命中**并按不匹配跳过（fail-closed，与「约束不可用绝不退化为按进程名优化」同一契约）；合法约束还必须是绝对目录（盘符根或 UNC）。
  - 逐条目校验与目录边界比对集中在 `ProcessIdentityPolicy`（纯字符串运算，校验与匹配共用同一归一化）；发行者 / 签名主体验证不在本阶段范围。
  - **IFEO 边界（如实呈现）**：Windows IFEO 按映像名生效，身份约束不能把 IFEO 键变成"路径专属"——约束只阻止不符合约束的**运行时**优化，同名进程仍会读取同一 IFEO 键；配置编辑对话框对此有明确说明文字。
- **处理器组策略（定案）**：Standard 规则下反作弊"绑定末核"的掩码由逻辑处理器总数构造，无法跨处理器组表达，超过 64 个逻辑处理器时保守拒绝且不改动进程；游戏亲和性默认只清除现有掩码的 bit 0，写回值始终是系统已授予掩码的严格子集。Win32 `Get/SetProcessAffinityMask` 的 64 位掩码按进程主组解释，读取失败会以逐进程异常如实报告。HybridAware 是唯一的可选选核路径：掩码来自拓扑逐核心组事实，按进程主组使用 GROUP_AFFINITY 读写，不构造跨组单掩码；拓扑或组内事实未知时回退，不改变 Standard 反作弊末核绑定的 >64 保守拒绝。
- **枚举失败 ≠ 未找到（定案）**：进程名查询本身失败（访问受阻）时，两条回调命令都把该目标记为 `OperationStatus.EnumerationFailed`，文案是"进程枚举失败：<原因>"，并按失败呈现（`OperationStatus.IsFailure` 是这条呈现口径的唯一位置）。"跳过"因此只表示"确认无事可做"：进程确实未运行、仅绑定核心 0、已取消。影响面只在呈现层：`worker.log` 该条按 Warning 记录、汇总计入"失败"而非"跳过"；一键全开的"立即优化反作弊进程"步骤如实失败，不再宣称"当前无运行中的反作弊进程"。逐目标语义不变——一个目标枚举失败不影响其余目标，回调流程仍算完成（退出码 `0`）。
- IFEO 优先级在进程启动时生效；修改 IFEO 不会追溯改变已经运行的进程。WMI 回调是另一个面向新进程创建事件的即时路径。
- **回调结局另写一份结构化事件（形态 B 定案）**：四条回调命令在写 `worker.log` 的同时，把结局追加进 `%ProgramData%\GameOptimizer\logs\optimize-events.jsonl`；字段、轮转、ACL 与追加失败语义单点维护在[数据与迁移 · 优化事件记录](data-and-migrations.md#优化事件记录)。本侧只列回调写入与呈现规则：
  - 两条优化回调按逐目标写，游戏退出还原与游戏启动激活各按回调整体写一条（`target` 为空串、PID 0）；环境结构性拒绝没有逐目标条目时也记一条目标为空串的回调整体行，区分“回调没跑”与“回调跑了但被环境拒绝”。
  - 基础 JSON 的 `status` 存 `OperationStatus` 成员名，**不含用例返回的中文消息**——呈现文案由 App 侧从结构化字段映射，不把该记录作为 Core 文案的程序化消费接口；`version: 2` 与 `source` / `correlationId` / `explanation` 可选扩展见[数据与迁移 · 可解释时间线扩展](data-and-migrations.md#可解释时间线扩展)。
  - 事件文件只是日志的镜像：追加失败写一条 Warning 后继续，退出码折算不变（`Worker.Tests` 锁定）。
  - 界面把已读尾部按约 2 分钟空闲窗口归成“一次游戏启动”的近似会话卡片（分组规则 `OptimizationEventSessions.GroupingRulesVersion` = v1）——纯读侧、不写任何东西、不回填历史、不推断“游戏结束”。页头摘要为 `显示 N / M 条事件，分为 S 个游戏会话`（无事件时为 `尚无事件记录`），不标规则版本；“约 N 分钟空闲窗口”与“规则 v1”写在 Markdown 会话报告导出的头部口径行（CSV 导出只有首行表头，规则版本见 Markdown）。会话卡片摘要附覆盖时长（会话首末事件时间差的派生事实，分钟数向下取整、单事件会话不显示——回调覆盖窗口而非精确游玩时长）；“优化记录统计”卡只展示时间窗与结局计数，不展示覆盖时长。


### 恢复中心

其他工具 → 恢复页的 WMI / Worker 恢复中心是既有订阅管理面的只读聚合，不直接访问 `System.Management`。它读取四条生产订阅的 filter、consumer、binding 三要素和内容归属，另外通过 Windows 适配器检查精确命名的 staging 对象、悬空 binding，并从 `optimize-events.jsonl` 尾部汇总四条 Worker 回调。事件记录读取失败以结构化不可用状态呈现，不能折算为“没有回调”。

“暂停全部自动化”逐条调用现有四个 `Disable` 入口；“按当前配置重建”逐条调用既有 Refresher，并显式旁路 Foreign 只报告策略。两条路径都经过既有 WMI 事务、`WmiSubscriptionRestoreOutcome` 和 `Global\GameOptimizer.SystemState` 锁，动作完成后再次 Inspect。`Corrupt` / `Transient` 配置只产生 fail-closed 结果，不删除或重建任何对象；空目标仍按空目标禁用规则收敛。恢复中心没有第二个 WMI 写入语义，也不启动常驻监视器。

## IFEO 优先级所有权

Windows 适配器只写入以下值：

```text
HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\<process>\PerfOptions
  CpuPriorityClass
  IoPriority
```

首次写入前，适配器把两个值的原有存在状态、内容、注册表类型，以及相关键的存在状态，保存到 `HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup`。新建备份在所有固定字段之后最后写入完成标记 `SnapshotComplete`（REG_DWORD = 1）并读回校验全部字段；只有含完整标记且字段齐全的备份（或字段齐全的旧版 PowerShell `PerfOptionsExists` 格式备份）才视为完整备份，已有完整备份不会被之后再次写入的值覆盖。无标记的新格式残缺备份**不覆盖也不用于恢复**：`SetPriority` 在任何 IFEO 值写入前返回失败，`RemovePriority` fail-closed 返回错误并保留残缺备份与原值（绝不把缺失标志默认成 false 去删值），`OwnedBackup` 对残缺备份返回 `false`；`GetBackedUpProcessNames` 仍列出残缺备份键，使卸载清理收到错误并中止卸载而不是误报已恢复。字段格式明细见[数据与迁移 · 数据位置与所有权](data-and-migrations.md#数据位置与所有权)。

还原时只触及本工具拥有的两个值，并精确恢复原类型。不得递归删除进程键；其他工具写入的 `Debugger`、`GlobalFlag` 等内容必须保留。本工具创建的键只有在为空时才删除（检查与删除保持同一可写句柄打开并在删除后复核，子键存在时注册表拒绝删除；`DeleteSubKey` 对并发写入的值非原子保护，但本工具所有写者已按下述互斥锁串行化）。没有本工具备份时返回 `NotOwned`，不执行写入。写入前还要通过准入策略：受保护系统进程与路径形态的进程名被拒绝并返回具体原因，不写注册表；恢复本工具既有值不受该策略阻断。

`IfeoPriorityStore` 的 `SetPriority` / `RemovePriority` 公共入口在 `ISystemStateLock`（默认 `GlobalSystemStateLock`，互斥量 `Global\GameOptimizer.SystemState`）内执行（同步临界区不跨 `await`，内部调用不加锁私有核避免自锁；只读状态查询不取写锁），拿不到锁即零写入失败。`SetPriority` 写中途失败或写后读回不一致时按写前快照补偿回滚（含删除本次新写的值、写回原类型值）并读回验证，本次新建备份在回滚验证一致时一并清理；回滚验证未通过时返回携带稳定标记 `IFEO_COMPENSATION_INCOMPLETE` 的失败——`OneClickOptimizationService` 对该标记不再当作"未改现网"，会立即按备份 `RemoveSingle` 补偿或重试目标值收敛并把结果写入步骤详情，`StateSnapshotRestorer` 也只在确认回滚/未写入时才输出"现网值保持原样"。另外，`WorkerProcessRunner` 改为分块异步排空并只保留有界尾部（各 ≤64K 字符）：子进程退出后最多等待 3 秒排空宽限即返回（孙进程持有管道句柄不再导致无限阻塞），超时或取消时杀整棵进程树并回填已捕获的 stdout/stderr 尾部。

### 所有权状态分类（定案）

"现网有没有值"与"值是不是本工具写的"分开判定：`GetPriorityState` 只返回现网事实——两个目标值的存在性与实际值（非整数值只报存在性）、`PerfOptionsBackup` 备份是否存在；Core 状态用例按当前配置把每个进程归类为：

| 归类 | 判定 | 界面呈现 |
| --- | --- | --- |
| `Missing` | 两个目标值都不存在（含备份残留但现网值被外部清空） | `未写入`，开关为关 |
| `Owned` | 有备份且两值都与当前配置一致 | `已写入`，开关为开 |
| `Drift` | 有备份但值与当前配置不一致（配置变更 / 值被改写 / 只剩单值 / 非整数值） | `已写入，与配置不一致`，开关为开 |
| `Foreign` | 现网有值但没有本工具备份（其他工具或用户手写） | `外部写入`，开关为关 |

开关只反映本工具写入的值（`On` = 有备份且任一目标值存在），因此外部值不会显示为"已写入"、也不会被恢复操作删除（`NotOwned` 语义不变）。覆盖外部值的写入属于**接管**：写前快照记录外部原值与类型（已有备份保留最初记录的规则不变），恢复时逐字还原，接管-恢复后回到外部状态；对外部值的接管提示在界面明示"外部原值已备份，可随时恢复"，与"全部写入"对同一现场的行为一致。Drift 的两个收敛方向复用既有入口（重写为当前配置 = 开关重拨或"全部写入"；恢复备份原值 = 开关拨关），不新增命令。

## 电源计划所有权

- 产品方案的稳定名称为 `鱼腥味的游戏专用电源计划`，固定 GUID 为 `af527407-532b-4391-90c8-5e943dd66c90`。
- **识别一律按固定 GUID**：启用、删除与状态查询都不依赖显示名称，因此用户改名或系统显示语言变化不会让本工具方案"消失"；名称只用于创建、改回标准名称与同名冲突提示。
- 新方案从 Windows 内置“高性能”模板 GUID 复制而来；重复启用时复用并更新已有方案。被改名的方案在启用时改回标准名称（改名失败只记警告，不影响复用与激活）。
- **同名不同 GUID 的方案属于别的所有者**：启用时如实报冲突并**零写入**（不改名、不覆盖、不删除，提示用户重命名或删除该方案）；删除路径只提示"不属于本工具"，不删除它。健康中心（已实现）的诊断与修复面同样不接管外部方案——同名冲突只报告并给出手工处置建议，任何路径都不默认接管外部对象。
- 创建是多步写入（复制 → 改名 → 应用设置 → 记录原活动方案 → 激活），**任一步失败都删除本次复制出的方案**；补偿删除失败时，失败文本给出可能残留的 GUID。`/duplicatescheme` 返回的 GUID 与固定 GUID 不一致同样按失败处理并补偿，避免产生无法识别的孤儿方案。已存在的本工具方案在激活失败时**不删除**——它在本操作前就存在。
- 设置项是 **best-effort**：个别设置项在当前 Windows 版本不存在时逐项降级为警告，方案仍创建并激活；"方案可用"因此不再等价于"全部设置已写入"，警告随操作结果文本（`PowerPlanOperationResult.Warnings`）呈现。
- **AC / DC 分段**：12 项游戏电源设置由 Core 的 `GamePowerPlanSettings` 持有两列值。AC 列保持既有性能优先值；DC 列把 10 项降级为 Windows Balanced 方案的电池默认值（最小处理器状态 5、核心停放 25 / 0、性能提高阈值 90、闲置降级阈值 20、时间检查间隔 30 ms、允许节流 2、USB 选择性暂停 1、USB3 链接电源管理 2），最大处理器状态保持 `100 / 100`（防止模板把上限压到 99% 而压掉睿频），异类线程调度策略保持 `0 / 0` —— 混合架构语义尚未验证，本轮不做供电差异化。适配器**无条件写入两列**（每项分别检查错误码），拔插电后由 Windows 选择对应列；写入端不按当前供电状态分支，未知供电状态不会漏写任何一列。电池供电时状态页与自动优化页说明 DC 列生效及降级项数，诊断报告与 `selfcheck` 同步给出 AC / DC 矩阵摘要。
- **硬件能力只读呈现**：`WindowsSystemHardwareInspector` 通过 `GetSystemPowerStatus`（交流 / 电池 / 未知、电池标志与电量）、`GetLogicalProcessorInformationEx(RelationProcessorCore)`（物理核心与 EfficiencyClass）、`GetActiveProcessorCount` / `GetActiveProcessorGroupCount`（逻辑处理器与组）与 `GetProcessAffinityMask`（当前进程主组相关性）提供只读能力。
  - 255 与其他未定义值一律映射为未知，查询失败返回结构化失败，绝不猜成交流电或非混合架构；CCD 没有公开查询接口，模型与呈现均明示未知。
  - 同一探针默认只进入状态页、诊断报告与 `selfcheck` 的呈现链路；用户显式选择混合架构感知后，它同时参与游戏 / 反作弊选核。默认路径不参与末核绑定、清 bit 0 或任何亲和性计算（冻结行为不变）。
  - Windows 或硬件固件可能拒绝个别设置值；该项会按 best-effort 作为警告返回，其他设置项继续处理。隔离 VM 与混合架构硬件验收状态见[开放风险登记表条目 42](development/open-risks.md)。
- 激活本工具方案前，`PowerPlanStateStore` 保存原活动方案 GUID。读取或写入失败都会以警告报告（不再静默），删除时据此回退内置"平衡"。若删除时无法读取当前活动方案，操作会取消，避免在不知道还原目标时删除当前方案。
- 若原方案记录缺失、已不存在或切换失败，移除流程会回退到内置“平衡”方案；恢复 / 切换成功后才删除本工具方案。
- 设置应用与激活经 **Power API**（`PowerWriteACValueIndex` / `PowerWriteDCValueIndex` / `PowerSetActiveScheme`，powrprof.dll）进程内完成：应用一次优化设置不再启动 24 个 `powercfg` 子进程（启用一次方案合计约 4 个）。枚举 / 复制 / 改名 / 删除仍走 `powercfg` 子进程，每条命令检查退出码并把 stderr 并入失败详情；子进程超过 30 秒未退出时终止整个进程树并返回明确错误，终止结局按 `ExitedBeforeKill` / `TreeKilled` / `KillFailed` / `ExitUnknown` 结构化记录，只有确认退出才描述为“已终止进程树”。输出按**系统** OEM 代码页（`GetOEMCP`，与用户文化无关）解码；GetOEMCP、代码页 provider 或对应编码任一步不可用时 fail-closed，不猜用户文化 / 控制台编码，也不启动 `powercfg`。SYSTEM 上下文与中文方案名不受用户语言影响。PowerWrite* 的改动在方案**重新激活**时生效——两条启用路径都在设置写入之后调用激活，刷新时序不变。`powercfg` 无法启动（被策略拦截、可执行文件缺失、安全软件注入等）时，改名与删除和其他命令一样折算为结构化失败，不向用例层抛异常；`PowerPlanService.Remove` 整体与 `CreateOrUpdate` 的既有方案更新段（`ActivateExisting`）、新建后的改名 / 设置 / 激活段（`CreateNew` 的 `DuplicateScheme` 之后）有 `try/catch` 兜底，把契约外异常折算为失败结果；但 `CreateOrUpdate` 入口的 `ListSchemes` 与新建时的 `DuplicateScheme` 位于 `try` 之外，这两处若抛出契约外异常仍可能向上传播（Windows 适配器正常路径以结构化结果返回错误，Worker 入口另有顶层兜底）。
- `powercfg` 以固定全路径 `%WINDIR%\System32\powercfg.exe` 启动、参数逐项经 `ArgumentList` 传递：不按 PATH / 工作目录解析（SYSTEM 上下文无歧义），方案名即使含 `"` 也作为单个参数原样到达。超时杀树后在确认进程退出的前提下等待异步输出回调排空，再返回已产生的 stdout / stderr，尾部输出不丢；杀树失败或句柄状态未知只报告相应结局，不声称已清理。
- 原生调用统一硬化：全库 P/Invoke 声明均为 `[LibraryImport]` 源生成封送并带 `[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]`，覆盖 powrprof、kernel32 与 user32 的电源、进程、硬件和启动报错入口；不依赖默认 DLL 搜索顺序（含工作目录等），`unsafe` 只存在于源生成桩内。签名、入口点与错误码语义不变；`MessageBoxW` 仍是启动期致命错误的可见报错路径。
- 方案解析使用 GUID，不依赖本地化显示名称。
- 状态查询（`PowerPlanInspector`）与用例同一口径：存在性按固定 GUID 判定，`Name` / `NameMatches` 说明当前显示名称，同名外部方案记为 `ForeignSameNameGuid`（不接管、不删除）。查询失败（退出码非 0 / 超时 / 进程无法启动）返回 `QuerySucceeded=false` 的结构化结果而不是抛异常，状态页与诊断报告因此与适配器共用同一错误通道；进入 Power API 前先校验 GUID，非法值折算为结构化失败且零写入。


## 脱敏支持包

支持包是本地只读聚合与用户确认后的文本导出：Core 读取诊断报告、可应用配置的摘要、GUI / Worker 日志尾部和优化事件尾部，不联网、不上传、不修改系统状态。配置为 `Corrupt` / `Transient`、日志或事件尾部不可读时不生成可确认内容。预览文本保存在内存中，确认后由 `AtomicTextFileWriter` 以 UTF-8 无 BOM 原子替换用户选择的目标；取消、空路径和写入失败不会留下半文件。

同一脱敏器处理用户名、机器标识、绝对路径、`InstallRoot` / Worker 路径、PID 与 token / secret / password 字段；稳定的状态、reason / outcome code、时间和计数保留。预览内容与最终文件共用同一字符串，避免确认后内容漂移。支持包只写用户明确选择的文件，不进入系统状态锁，也不改变日志或配置。

## 兼容性与诊断知识库

其他工具 → 检查页的兼容性卡片复用 `IDiagnosticsService` 的同一份只读聚合，不新增 WMI、注册表、进程、电源计划或配置查询。Core 的 `CompatibilityReportService` 将系统能力 / >64 边界、处理器组与混合拓扑、供电、四条订阅、电源计划、IFEO 归属、Worker、数据目录 ACL、配置加载结局和系统体检映射到随程序发布的版本化知识条目。查询失败或事实未知统一保留 `Unknown`，不以默认值猜测支持性，也不提供修复入口。App 预览与保存共用一份呈现文本和脱敏上下文；保存仍经 `DiagnosticsReportExporter` 的原子用户文件写入，取消、未预览、上下文失效或写入失败不会改变系统状态。

## 数据目录与 ACL

App 与 Worker 共享 `%ProgramData%\GameOptimizer` 同一目录；路径清单（含派生的锁文件与快照目录）、ACL 加固基线与 `DataDirectoryProvisioner` 每次启动的校验 / 修复行为、日志与优化事件记录共用的 `ReliableFileAppender` 追加器口径单点维护在[数据与迁移 · 数据位置与所有权](data-and-migrations.md#数据位置与所有权)，安装器侧的 `icacls` 口径与其一致，此处不再各写一份。本侧只保留两条系统集成事实：ACL 未达标**不阻断回调**（只有数据目录不可用才失败退出），诊断报告与 `selfcheck` 如实标注；跨进程轮转竞争与"永久不可写"的外部通道仍未取证，见[开放风险登记表条目 40](development/open-risks.md)。

## 稳定标识与兼容名称

本工具创建 / 识别的系统对象名称集中在 `src/GameOptimizer.Core/Domain/KnownIdentifiers.cs`。
这些名称与旧版 PowerShell 实现逐字节一致——升级迁移靠它们定位既有对象，**不得改名**：

| 常量 | 值 | 说明 |
| --- | --- | --- |
| `AntiCheatWmiFilterName` | `SGuardProcessCreated` | 反作弊事件筛选器名称 |
| `AntiCheatWmiConsumerName` | `SGuardOptimizerConsumer` | 反作弊消费者名称 |
| `GameAffinityWmiFilterName` | `GameProcessCreated` | 游戏亲和性事件筛选器名称 |
| `GameAffinityWmiConsumerName` | `GameAffinityOptimizerConsumer` | 游戏亲和性消费者名称 |
| `GameExitWmiFilterName` | `GameProcessExited` | 退出还原事件筛选器名称（默认关） |
| `GameExitWmiConsumerName` | `GameExitPowerPlanRestoreConsumer` | 退出还原消费者名称 |
| `GameLaunchWmiFilterName` | `GameProcessLaunched` | 启动激活事件筛选器名称（默认关） |
| `GameLaunchWmiConsumerName` | `GameLaunchPowerPlanConsumer` | 启动激活消费者名称 |
| `PowerPlanName` | `鱼腥味的游戏专用电源计划` | 游戏电源计划显示名称（识别按固定 GUID，名称只用于创建 / 改回 / 同名冲突提示） |
| `HighPerformancePlanTemplateGuid` | `8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c` | Windows 内置"高性能"模板 GUID（与区域无关） |
| `GamePowerPlanGuid` | `af527407-532b-4391-90c8-5e943dd66c90` | 本工具电源计划固定 GUID |
| `BalancedPowerPlanGuid` | `381b4222-f694-41f0-9685-ff5bb260df2e` | Windows 内置"平衡"方案 GUID（回退目标） |
| `LegacyPowerShellScriptName` | `SetAntiCheatOptimizer.ps1` | 旧订阅识别名（为升级兼容保留） |
| `WorkerCommandOptimizeAntiCheat` | `optimize-anticheat` | 反作弊回调命令名 |
| `WorkerCommandOptimizeGameAffinity` | `optimize-game-affinity` | 游戏亲和性回调命令名 |
| `WorkerCommandRestorePowerPlan` | `restore-power-plan` | 退出还原回调命令名 |
| `WorkerCommandActivatePowerPlan` | `activate-power-plan` | 启动激活回调命令名 |

## Worker 命令契约

Worker 每次只接收一个命令：四个回调命令与 `migrate-wmi` / `uninstall` / `selfcheck` / `--version` 只接受命令本身；`broker` 固定接受两个参数（`broker <一次性管道名> <客户端SID>`）；三个快照命令与四个只读 JSON CLI 入口按下表的形态接受参数：

| 命令 | 调用方 / 效果 |
| --- | --- |
| `optimize-anticheat` | WMI 回调；设置反作弊进程优先级并绑定末核 |
| `optimize-game-affinity` | WMI 回调；从进程当前亲和性掩码清除核心 0 |
| `restore-power-plan` | WMI 回调（退出还原订阅）；已配置游戏进程全部退出且当前是游戏方案时恢复游戏前方案（记录不可用回退“平衡”），其余情况零写入 |
| `activate-power-plan` | WMI 回调（游戏启动自动激活订阅）；游戏方案存在且当前不是活动方案时记录原方案并激活，方案不存在 / 已是活动方案零写入，查询或激活失败退出 `1` |
| `migrate-wmi` | NSIS 升级路径；把旧脚本订阅迁移为 Worker 回调 |
| `uninstall` | NSIS 卸载路径；移除本工具 WMI 订阅（四条）、还原 IFEO 值、删除本工具电源计划，并在收尾复核四条订阅确实已不存在（任一步失败即退出 `1`，安装器据此保留 Worker） |
| `selfcheck` | 只读诊断：版本 / 运行身份 / 系统能力（含 >64 判定）/ 供电状态（交流 / 电池 / 未知，电池时说明 DC 列生效）/ 核心拓扑（物理 / 逻辑核心、EfficiencyClass、处理器组、当前相关性；未知、混合架构与 >64 按 Warning，明示不改变冻结行为）/ 反作弊与游戏亲和性两条创建订阅及退出还原 / 启动激活两条 opt-in 订阅的三要素与内容归属（冲突检测：内容不是当前配置写入的按 Warning 留痕并单行记录现网 WQL / 回调；opt-in 订阅未开启（Absent）按 Information 留痕、不告警）/ IFEO 备份与 IFEO 归属（配置内进程逐项按配置归类，外部值与漂移按 Warning 留痕）/ 电源计划（同名外部方案按 Warning 留痕）/ Worker 可达性 / 数据目录 ACL / 配置来源与警告，逐节写入 `worker.log`（经 `IWorkerUseCases` 与 App 生成报告共用同一只读聚合用例；报告产出即退出码 0，分节失败只在日志如实留痕；冲突只报告，不接管）；末节 `selfcheck[日志写入]` 报告**本进程**的统一日志写入计数（成功写入次数、失败次数、轮转失败次数与最近失败原因；无失败时也写一行"无失败"，有失败按 Warning 留痕——这是"日志写不进去"唯一能落盘时的可见面，写不进去时本身也写不出，见开放风险条目 40） |
| `export-state [路径]` | 全量状态快照导出（只读）：捕获配置加载结局（可读时内嵌 `games.json` 内容）/ 每进程 IFEO 值事实与所有权（含仅见于备份键的进程）/ 各条订阅的完整度、WQL 与回调命令行 / 电源计划存在性与当时活动方案，写为 `schemaVersion: 1` 的 JSON；默认路径 `%ProgramData%\GameOptimizer\snapshots\state-<时间戳>.json`（继承数据目录 ACL），也可显式给路径；全程只读。写入托管目录时按保留策略收敛到最近 10 份（命名 / 临时文件 / 删除与失败留痕口径见[数据与迁移 · 全量状态快照](data-and-migrations.md#全量状态快照)）；显式路径在托管目录之外时不触发保留策略 |
| `restore-state <路径> [--dry-run] [--include-foreign]` | 按快照恢复：**只经既有收敛路径**逐项执行——IFEO 走所有权语义的写入 / 还原（外部值默认跳过并逐条说明，`--include-foreign` 才接管）、订阅走 WMI 事务（WQL 取快照，**回调命令行永远按当前 Worker 安装生成**，旧路径不复活）、电源计划走电源计划服务的创建 / 删除、配置写回前必备份 `games.json.Restore-<yyyyMMdd-HHmmss-fff>-<GUID>.bak`（备份失败即取消该分节）；任一项失败不阻断其余项，已与快照一致的项零写入跳过，快照侧未知与现网查询失败一律保守跳过；`--dry-run` 完整逐项判定并输出待执行预览但不调用任何写接口 |
| `verify-state <路径>` | 现网与快照逐分节核对（只读）：一致退出 `0`；发现差异**或**任一分节无法核对（快照侧未知 / 现网查询失败）退出 `1`——这是给脚本用的"现网是否回到快照状态"判定，不是诊断报告（selfcheck 承担后者） |
| `--version` | 向标准输出发出一行三段版本号并写入 `worker.log`，退出码 `0`（该输出读取运行时程序集版本——与关于页 / 更新检查 / 诊断报告同源；发布链一致性断言 `scripts/verify-release-version.ps1` 以它比对发布版本） |
| `broker <一次性管道名> <客户端SID>` | 一次性提升权限命名管道服务：参数必须为管道名与客户端 SID 两项；管道 ACL 只向该指定客户端 SID（`_expectedClientSid`）授予访问权限（不授予 Everyone / Users）。先在有界请求超时内读取一个请求行（命名管道在客户端先写出数据后才允许模拟，且身份解析带 5 秒有界超时），再读取模拟令牌的 SID（不经 LSA 名称翻译）并校验 `TokenElevation` 与 `TokenIntegrityLevel`（须已提升且 ≥ High IL）；同用户的中完整性进程即使 SID 相同也会被拒绝（`ClientIdentityMismatch`，零用例调用），身份超时返回 `Unavailable`。通过校验后只执行一个 `apply-ifeo-priority` 请求（校验协议版本、请求时效、请求 ID、进程名字符集与优先级枚举），经 `GamePriorityService.SetCustom` 注入 `BaselineSnapshotGuard` 与 `IfeoPriorityStore` 后退出。非提升启动直接失败；App 页面已统一走本机 `GamePriorityService` 不再拉起该命令，低权限 UI 切换仍待实机验证（条目 27） |
| `status --json` | 只读 JSON：向标准输出写一个信封（`schemaVersion` / `command` / `outcomeCode` / `outcomeStatus` / `reasonCode` / `warnings` / `details` / `generatedAt`，路径 / 用户名 / PID 脱敏）；拓扑 / 电源 / 配置查询失败时 `outcomeCode=partial`、`outcomeStatus=Degraded` 并退出 `1`，否则 `ok` / `Succeeded` 退出 `0`；不写系统状态 |
| `diagnose --json` | 只读 JSON：复用 `selfcheck` 的只读诊断聚合输出同一信封；任一分节缺失时 `partial` / `Degraded` 并退出 `1`，否则 `ok` / `Succeeded` 退出 `0` |
| `reconcile --dry-run --json` | 只读 JSON：输出核对预览（`details.writePerformed=false`），不调用任何写接口；配置 `Corrupt` / `Transient` 或参与核对的订阅查询失败时 `unavailable` / `Unavailable` 并退出 `3`，否则 `ok` / `Succeeded` 退出 `0` |
| `verify-state --json <路径>` | 只读 JSON：快照核对结果信封（一致 `ok` / `Succeeded` 退出 `0`；存在差异或无法核对 `failed` / `Failed` 退出 `1`；快照装载失败 `unavailable` / `Unavailable` 退出 `3`）；与无 `--json` 形态共用同一核对用例 |

GUI 的“其他工具 → 恢复”页快照卡片**不调用 Worker 进程**：App 组合根直接注册并使用 Core 的 `StateSnapshotLibraryService`，与上表三命令共用同一份捕获 / 核对 / 恢复语义和同一个托管快照目录。界面恢复同样是两阶段——“预览恢复”是 `DryRun`，只有“确认恢复”才进入 `StateSnapshotRestorer` 的既有写回路径；切换选中快照或修改“包含外部写入”会使待确认预览作废。界面的创建 / 删除同样受托管目录约束（只列 / 只删该目录的直接子文件），保留策略与 `export-state` 一致，删除最旧快照与删除失败写入 `gui.log`。

三个快照命令是**维护命令而非回调**：只写 `worker.log`，不写优化事件记录（`optimize-events.jsonl` 只承载四条回调命令的结局）。四个 JSON CLI 入口同样不是回调、不写优化事件记录；`reconcile --dry-run` 明示 `writePerformed=false`，不调用任何写接口。

退出码：`0` 成功、`1` 执行失败、`2` 用法错误（未知命令 / 参数个数或形态错误——回调等无参固定命令只接受命令本身，`broker` 只接受两个参数，三个快照命令与四个 JSON CLI 入口按上表形态；只有 `status` / `diagnose` / `reconcile` / `verify-state` 带 `--json` 才进入 JSON 分支，其他命令携带 `--json` 不再被位置无关的 `Contains` 劫持，仍走普通命令用法判定且 stdout 不输出 JSON 信封）、`3` 外部依赖不可用（JSON CLI：锁 / 权限 / 文件 / 外部依赖不可用）。回调命令与工作目录显式设置；不得改为通过 PATH 查找 Worker。`migrate-wmi` / `uninstall` 的 WMI 写入要取跨进程锁，拿不到锁（30 秒超时）按执行失败退出 `1`：安装器的删除门因此保留旧脚本与旧订阅，而不是在"不知道另一进程在写什么"的情况下继续。快照命令的退出 `1` 另含两类：`restore-state` 存在失败项（含快照读取失败），`verify-state` 有差异或无法核对；用法形态错误一律 `2`。JSON CLI 的 `3` 只表示前置依赖不可用（权限 / IO / 快照不可装载 / 坏配置 / WMI 查询失败），业务差异仍是 `1`。

未处理异常也折算为 `1`；退出码集合现为 `{0, 1, 2, 3}`，其中 `3` 只由 JSON CLI 的前置依赖不可用分支返回（业务失败与未处理异常仍是 `1`）。命令处理函数抛出的契约外异常（COM / IO / 路径解析等）由 `CommandRouter` 统一捕获，以 Critical 写入 `worker.log`（明确标注"未处理异常 / 非用例失败"）；入口 `Program` 另有顶层兜底，覆盖数据目录供应、日志建立与分发之前的异常，尽力写 `worker.log`，日志设施本身不可用时退回标准错误且不改变退出码。进程级致命异常（栈溢出、CLR 终止）不可捕获，不在此列。

四条回调命令共用同一配置门禁与退出码折算（`CommandRouter`，定案）：环境结构性拒绝（反作弊末核绑定在超过 64 逻辑处理器时被保守拒绝，本次未触碰任何进程）→ `1` 并把原因写入 `worker.log`；单个进程已退出或权限拒绝 → 逐条记录后流程仍算完成 → `0`（WMI 事件与进程启动的天然竞态是常态）。游戏退出还原与游戏启动激活按同一口径折算："跳过 = 确认无事可做 → `0`，查询 / 安全检查或写入失败 → `1`"。WMI `CommandLineEventConsumer` 不读退出码，因此这套折算只用于诊断；`migrate-wmi` 的退出码仍是安装器的删除门（见下节），不受本次对称化影响。命令 × 分支的矩阵由 `tests/GameOptimizer.Worker.Tests` 以假接缝确定性锁定（含三个快照命令、四个只读 JSON CLI 入口与 `broker` 固定命令的参数形态与退出码）。

## 升级与卸载的系统影响

升级时 NSIS 调用 `Worker.exe migrate-wmi`。只有退出码为 0 才删除旧版脚本 / WPF 入口；失败时旧脚本和订阅保留，以便旧版回退。旧安装目录中的 `games.json` 保留为后续导入来源。

迁移器清理散落旧订阅时遵守同一保留承诺：两条稳定命名订阅（反作弊 / 游戏亲和性）逐条记录结局，**`Failed` 的稳定命名订阅按其消费者名跳过清理**——配置不可读而拒绝重建、或创建失败后事务已按快照恢复时，旧订阅是唯一可用的优化链路，按脚本引用一刀切会把它删掉。清理只作用于非稳定命名的散落副本；清理后的终验保留，仍有消费者引用旧脚本（含被保留的稳定命名旧订阅）即如实失败并返回非零退出码。

迁移的空列表与逐项隔离语义：某类目标列表为空时不再尝试生成查询（空查询会抛参数异常并让整次迁移崩溃），该条以 `SkippedEmptyTargets` 结构化跳过——按“空列表意味着订阅不应存在”的规则处理，仍指向旧脚本的旧订阅随散落清理移除（不计入失败保留），用户添加目标后由启动核对重建；已指向 Worker 或不存在订阅时仍按 `AlreadyCurrent` / `NotPresent` 幂等返回。单条订阅的契约外异常折算为该条 `Failed`，另一条继续处理；迁移失败与终验残留同时存在时 `Error` 同时包含两类原因，不再丢弃残留。

App 启动时，程序在窗口显示前导入旧用户设置（仅当机器级配置不存在），随后后台执行旧 WMI 迁移、按最终配置核对已启用订阅，最后执行默认关闭的 IFEO 漂移自愈。订阅 WQL 与回调命令行一致时只读跳过，不一致时重建；IFEO 自愈开启时才查询现网并在 `Drift` / `Missing` 时复用既有快照与写入路径。每次启动都执行这条启动维护编排（定案）。因此 WMI 迁移分两层：安装器执行的是**安全门迁移**（查询可能基于内置默认，仅用于保住回调链路并门控旧入口文件删除），App 启动按导入 → 迁移 → 核对 → 自愈的冻结顺序收敛，保证最终 WQL 与最终配置一致。契约详见[数据与迁移](data-and-migrations.md)。

删除安装文件前，NSIS 调用 `Worker.exe uninstall`。Worker 先移除本工具四条订阅、还原本工具拥有的 IFEO 值并删除本工具电源计划，最后**独立复核**四条订阅都不存在于 `root\subscription`（`UninstallCleanupService` 的收尾步骤，定案）：移除调用报成功不等于现网干净，残留或查询失败（"无法确认"）都计入失败。全部步骤成功才退出 `0`；安装器再删除程序并询问是否删除 ProgramData 配置与日志，用户选择保留时数据保留。

### 安装器与卸载器的门禁（定案）

- **运行中的程序先关闭**：安装、升级、卸载都会先检测 `GameOptimizer.App.exe` / `GameOptimizer.Worker.exe`。安装器优先执行 `tasklist /FI "IMAGENAME eq <映像名>" /NH` 并读取退出码和输出，在退出码为 0 的输出中做大小写不敏感的映像名匹配；`tasklist` 非零退出（如 WinMgmt 停用）时回退到不依赖 WMI 的 `powershell.exe ... Get-Process -Name ...`（退出码 `0` 为运行中、`1` 为未运行），只有回退退出码也不是 `0` / `1` 时才判为未知状态（不能折算为未运行；判定与显示语言无关）。交互模式弹"请关闭后重试"（`MB_RETRYCANCEL`，10 次上限）；静默模式请求 App 正常退出（`taskkill` 不带 `/F`，因此 App 自己的关闭保护仍然生效——正在进行的启动维护会先完成）并最多等待 30 秒。等不到或无法确认即中止并返回退出码 `3`：不覆盖运行中的文件，也不强制结束用户程序。Worker 是无界面的短命回调进程，只等待、不关闭。
- **清理失败不删 Worker**：`Worker.exe uninstall` 退出码非 0 时，安装器**保留全部程序文件（含 Worker）、卸载注册表项与快捷方式**，给出日志路径、常见原因与重跑说明后以退出码 `1` 中止。理由：删掉 Worker 会让残留订阅的回调永久断链，用户失去自动优化且没有修复入口（App 已不在）。清理步骤幂等，修好原因后重跑卸载即可；确认要放弃残留订阅的修复能力时才用 `Uninstall.exe /FORCE`（此时如实说明后果）。静默模式不弹窗，只留日志与退出码。
- **卸载退出码可传播（定案）**：NSIS 卸载器默认是两进程模式——外层 stub 把自己复制到 `%TEMP%` 再运行，**外层进程退出码恒为 0**，`SetErrorLevel` 无法到达调用方（脚本 / 无人值守卸载因此看不到清理失败）。因此 `$INSTDIR\Uninstall.exe` 是独立编译的启动器（`src/Installer/GameOptimizer.UninstallLauncher.nsi`，安装器模式的单进程，退出码可传播），真正的卸载逻辑仍是 `WriteUninstaller` 写出的 `$INSTDIR\UninstallCore.exe`，卸载段与清理顺序不变。启动器原样转发参数（`/S`、`/FORCE` 等）并追加 `_?=$EXEDIR`，把核心复制到临时目录后以单进程原地模式运行，`ExecWait` 取回核心退出码后原样返回：清理失败时调用方得到 `1`（文件按上一条保留），`/FORCE` 成功时得到 `0`。核心成功后启动器延迟删除只剩启动器自身的安装目录（单进程模式删不掉运行中的自己；现行版本为非递归清理——只删启动器文件、目录已空才移除，残留的外来内容保留）；失败时不清理——保留是预期语义。构建 / CI 必须先编译启动器再打包主安装器（`scripts/build-winui.ps1` 与 `build-release.yml` 各自维护该序列）。
- **安装目录门禁、清单边界与快捷方式 Shell 上下文**：目录页离开时（交互）与 `Section "Main"` 开头（静默 `/S` + `/D=`）都校验目标目录——盘符根、UNC 服务器 / 共享根、主要系统根目录（Program Files / Windows / System32 / 公共文件 / 用户目录 / 桌面 / 开始菜单 / Temp）一律拒绝；非空目录必须是本工具现有安装（含 `GameOptimizer.App.exe`、`Worker\GameOptimizer.Worker.exe`，或旧版入口 `SetAntiCheatOptimizer.ps1` / `GameOptimizer.GuiHost.exe` 标记——旧栈入口用于兼容就地升级，不收会造成旧版就地升级被拒），否则静默安装以退出码 `5` 中止且不改动任何文件、交互模式留在目录页重选。安装清单位于安装目录外的 `%ProgramData%\GameOptimizer\install-manifest.json`，记录相对路径、大小、SHA-256 与组件；安装 / 升级先校验发布文件并合并清单，再登记运行时生成的 `UninstallCore.exe`。卸载成功完成 Worker 清理后只删除登记文件，外来文件和外来目录保留并在 JSON 结果的 `foreign` 中报告；清单损坏、缺失、哈希不符、目录 / 文件重解析点、占用或部分复制均以退出码 `6` 保留安装文件、注册信息和快捷方式，修复后可重试。快捷方式固定 all-users 上下文（公共桌面 / 所有用户开始菜单，安装与卸载对称，`SetShellVarContext all`），跨账户 UAC 提权时不再落进管理员个人 profile；升级与卸载另用 current 上下文清一遍旧版本写在"当前用户"位置的同名残留。卸载启动器退出后只做非递归延迟清理（删除自身 `Uninstall.exe`，目录为空才移除），不会再以 `RMDir /r` 删除外来内容。
- **注册表视图统一为 64 位**：`InstallDir` 与卸载项写在 `HKLM\SOFTWARE\GameOptimizer` / `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer` 的 64 位视图，与 App / Worker 写入的 IFEO 接管备份 `PerfOptionsBackup`、原活动电源方案记录 `PowerPlan`、九类机器级偏好键（`UpdateCheck` / `AffinityPolicy` / `SubscriptionPolicy` / `HealthReminder` / `EventNotification` / `ProcessSchedulingPolicy` / `IfeoDriftRepair` / `DeploymentWizard` / `Heartbeat`）以及只在导入验签时读取、由管理员预置的规则包信任锚 `RulePackage` 同一处。
  - 这九类偏好键都不参与系统调度写入，随卸载的 `HKLM\SOFTWARE\GameOptimizer` 整键删除一并清理：`UpdateCheck` 仅存"启动时自动检查更新"开关（默认关）；`AffinityPolicy` 仅存混合架构亲和性策略选择，默认现行规则；`SubscriptionPolicy` 仅存 Foreign 订阅"只报告"开关，默认关；`HealthReminder` 仅存状态页健康提醒卡的关闭标记与关闭时的主题清单；`EventNotification` 仅存优化事件"新会话通知"开关，默认关（关 = 零监视）；`ProcessSchedulingPolicy` 仅存进程调度提示（电源节流关断 / 内存优先级）开关，默认关（关 = 零调用）；`IfeoDriftRepair` 仅存 IFEO 漂移自愈开关，默认关（关 = 启动维护零查询零写入）；`DeploymentWizard` 仅存部署体检首次提示的关闭标记，默认未关闭；`Heartbeat` 仅存回调心跳开关与"长期未触发"阈值，默认开、阈值 7 天（1–30 天折算；关 = 零事件记录读取）。
  - `PerfOptionsBackup` / `PowerPlan` / `RulePackage` 同样落在整键删除范围内：安装器在删除前于详情日志说明 IFEO 接管备份（含被接管的外部原值与原始类型）此后不可还原，`RulePackage` 需在卸载后重新预置。
  - 覆盖升级仍兼容旧版 32 位安装器：`.onInit` 先读 64 位视图、再读 `WOW6432Node`，安装成功后按精确名清理旧键（`DeleteRegValue` + `DeleteRegKey /ifempty`），卸载时两个视图各清一次，因此 32 / 64 位都不会留下空壳（开放风险 5 由此关闭）。
- **安装清单辅助脚本**：安装器仍把 WMI、IFEO、电源计划和 Worker 状态判断留在 Worker / Core 侧，但文件边界由随安装包携带的 `scripts/install-manifest.ps1` 执行。NSIS 通过系统 `powershell.exe` 以 `-NoProfile -ExecutionPolicy Bypass` 调用 `Merge`、`Register` 和 `Remove`；脚本同时兼容 Windows PowerShell 5.1 与 pwsh。脚本只接受清单中的安全相对路径、校验大小与 SHA-256，并在清单写入 / 删除前拒绝重解析点、路径穿越、占用、缺失或篡改文件；脚本自身以 `0/1` 表示成功 / 拒绝，NSIS 将其映射为安装器 / 卸载器退出码 `6`，不继续注册或删除程序文件。`Remove` 的 JSON 结果会写入 NSIS 详情日志，因此外来文件和目录列表可见。
- **用户数据保留语义（显式化）**：卸载末尾的"是否同时删除用户配置与日志"对话框交互模式默认「否」（`MB_DEFBUTTON2`，文案推荐保留以便重装沿用游戏列表），删除必须由用户显式选「是」；`/SD IDNO` 把**静默卸载（`/S`）**的取值显式固定为「否」——静默路径永远保留用户数据（`%ProgramData%\GameOptimizer` 的配置与日志），与交互默认一致，且不再依赖按钮顺序这一隐式事实。`/FORCE` 只作用于"清理失败仍要删除程序文件"（见上条），不改变用户数据对话框的取值。

## 签名规则包导入

规则包导入只修改 `%ProgramData%\GameOptimizer\games.json`，不直接写 WMI、IFEO、电源计划或运行中进程。schema / 规范化哈希算法、预览条目分类与写前备份文件名规则单点维护在[数据与迁移 · 签名规则包](data-and-migrations.md#签名规则包)。本侧只补充平台信任与门禁事实：

- Windows 默认签名适配器（`WindowsRulePackageSignatureVerifier`）从 `HKLM\SOFTWARE\GameOptimizer\RulePackage` 读取字符串值 `KeyId` 与 `PublicKey`（Base64 编码的 SubjectPublicKeyInfo 公钥；包内公钥不参与信任决策），要求算法字段为 `RSA-SHA256` 且 `KeyId` 精确匹配，使用 RSA PKCS#1 v1.5 + SHA-256 验证包内容签名。
- Core 在确认前完成 schemaVersion / packageVersion、文件大小、段条数、进程目标准入、重复项、安装目录约束、删除列表和签名内容指纹校验，生成结构化预览；用户确认后重新读取配置并比较预览指纹，配置变化即令预览失效。
- 写入复用 `SettingsWriteGate.SaveAfterLoad` → `IGameSettingsStore.Save`（备份原因 `RulePackage`），走 `games.json.lock` 跨进程写锁与写前备份，备份失败取消替换。

## Cross 缓存清理

产品“不会修改游戏文件”的边界有一项明确例外：用户主动使用 Cross 缓存清理时，会删除经过校验的英雄联盟 `Cross` 缓存目录内容。

目标必须同时通过四道校验：绝对路径且叶子目录名为 `Cross`、目录存在、**目标自身不是 reparse point**（junction / symlink 会把递归删除引向别处）、**父级是英雄联盟安装目录**（含 `LeagueClient.exe` 或 `Game\League of Legends.exe`，按精确文件名判定）。盘符根 / UNC 共享根一律拒绝。

删除是两阶段的：`Confirmed=false` 的调用是 dry-run —— 解析并校验目标、逐层枚举可清理条目、汇总字节数（文件与空目录逐项计数，包含深层项），返回 `RequiresConfirmation` / `EntryCount` / `TotalBytes` / `SkippedReparsePoints` / `UnreadableItems` 且**不删除任何文件**；只有 `Confirmed=true` 的调用才在重新校验后删除。目录内的 reparse point 不跟随、不删除并逐条上报（确认阶段逐项复核属性，预览到确认之间被换成链接的条目同样跳过），属性、目录枚举或大小读不到的条目也不删除，保留项的父目录同样保留；确认按后序逐项清理，每次复查从 Cross 根到目标的父路径，目录只用非递归删除，禁止整树删除。两者与"删除失败项"分开呈现。运行中的英雄联盟进程仍会阻断清理，"忽略占用"只解除进程阻断，不跳过确认。

该文件操作与调度、WMI、IFEO 和电源计划分开。界面必须明确显示目标、条目数与大小并在确认后才删除；不得扩展到游戏安装目录或配置目录。

## 场景配置档切换

手动切换只发生在 App 内、且只能由用户点击触发（手动切档没有定时器，也没有专用 Worker 命令）；按游戏自动场景切换则由 Worker 启动 / 退出回调经同一 `ScenarioProfileService.SwitchTo` 触发（见下节），因此 `profiles.json` 会被 App 与 Worker 共同读写（跨进程并发协调见[数据与迁移](data-and-migrations.md#场景配置档-profilesjson)）。切换后机器级 `games.json` 仍是优化回调的目标依据。写路径**不新增任何系统写语义**，顺序固定为：

1. 读取 `profiles.json`（`Corrupt` / `Transient` 即拒绝，零写入）；
2. **捕获当前状态**（只读）：`games.json` 必须可作为写入依据、四条订阅的 `Inspect` 必须查得清、电源方案必须枚举得出来——任一处"查不到"都拒绝捕获并取消切换；
3. 把当前配置 + 各开关写入固定标识 `previous` 的"上一档"槽（目标就是它本身时跳过，避免覆盖）
   并把现文件备份为 `games.json.Profile-<yyyyMMdd-HHmmss-fff>-<GUID>.bak`；备份失败即取消；
4. 原子写入档案的 `games.json`（失败即停止，其余步骤不执行）；写回前先经准入策略过滤——
   全部条目被拒时拒绝切换且零系统写入，部分被拒只写过滤后的副本并在步骤备注列出被过滤条目；
5. 四条订阅按档案开关走既有开关路径（`Enable` 内容一致时零写入 / `Disable` 精确移除；空列表按规则改为禁用）；
6. 电源计划按档案开关走既有创建 / 删除（同名外部方案永不触碰）；
7. 以上全部无失败才把 `activeProfileId` 改为目标档。
   `pendingProfileId` 保留目标档时，只有显式 `ScenarioProfileSwitchOptions.IsRetry = true` 的重试才沿用首次保存的 `previous`；普通切换（`IsRetry = false`）一律按现网重拍 `previous`，前置写失败中止也会尽力清除本次目标的陈旧 `PendingProfileId`。

各步之间没有事务包裹：切换不是原子操作，中途失败会留下"半切换"状态（契约上 `Error` 保持 `null`、`HasFailures=true`、`Succeeded=false`、`IsPartialSwitch=true`；前置失败则 `Error != null` 且系统未按档案改动），界面只对半切换显示"重试切换"（重试传 `IsRetry = true` 再走同一档案，第 5 / 6 步幂等），不做静默回滚。并发切换由独立跨进程切换锁文件 `profiles.json.switch.lock`（默认 30 秒有界等待）串行；目录短写锁 `profiles.json.lock`（默认 5 秒）只覆盖读改写短临界区、**绝不跨 WMI / powercfg 慢步骤持有**。切换开始时读取目录，完成时经 `UpdateCatalog` 在锁内重读最新目录**只补丁 `ActiveProfileId` / `PendingProfileId`**，慢步骤期间其他写者新增或删除档案的变更不会被旧目录整表覆盖（目标档案在期间被删时不复活它，按对应步骤失败/半切换如实记录）。每一步的 WMI 写入仍由订阅管理器自己取 `Global\GameOptimizer.SystemState` 跨进程锁。IFEO **不在切换的写入面内**：档案只换游戏列表，IFEO 的写入 / 恢复仍由游戏优先级页的逐项开关驱动。档案删除与"保存当前为档案"都只动 `profiles.json`，零系统写入。

## 按游戏自动场景切换

游戏条目的可选 ScenarioProfileId 只影响 Worker 的游戏启动 / 退出回调。启动回调读取当前可应用配置，枚举所有带相同场景档引用且正在运行的游戏，确认场景档存在后先记录进入前的 activeProfileId、活动档案 ID 和参与进程名，再调用 ScenarioProfileService.SwitchTo。同一场景已活动时只更新参与进程快照，不重复切换。自动切换会临时确保退出还原订阅覆盖本次参与游戏，即使目标档案本身关闭该开关，避免切档后丢失退出触发条件。多个同时运行的游戏绑定不同档案时拒绝切换并保持系统不变。

退出回调要求 `games.json` 可读，但使用启动时保存的参与进程名（`ParticipatingProcesses`）判断是否仍有参与游戏运行。所有参与进程退出后统一调用 `SwitchTo("previous")` 恢复**切换前捕获的真实配置与开关快照**（不再切回启动时记录的命名档案 `PreviousProfileId`——命名档快照之后可能被用户修改，且 `PreviousProfileId` 为 `null` 时也必须仍能恢复；`IsPrevious` 守卫保证目标为 `"previous"` 时不覆盖该槽自身）。恢复成功或发现 `"previous"` 槽不存在（`TargetMissing`，返回 `SkippedNoPreviousState` 且保持系统现状）都会清理 `scenario-state.json` 的活动记录，避免残留 `ActiveProfileId` 卡死后续不同档启动；`scenario-state.json` 的清理经 `TryClearState` 容错，恢复已成功但清状态失败时不抛异常也不谎报失败，返回 `Restored` 并携带降级 `Warnings`（Worker 结局映射为 `Degraded`）。其它前置失败或半切换保留状态供后续退出回调幂等重试。状态文件缺少参与进程字段时仅为旧版本兼容而回读当前配置，新的状态始终保存进程快照，因此目标场景覆盖 `games.json` 后不会丢失退出判定依据。

自动场景在 Worker 装配层（`WorkerUseCases`）先于基础电源计划服务执行：场景 `Failed` **不再短路跳过基础电源还原**——仍照常执行 `RestoreIfAllGamesExited` 基础电源计划还原，随后汇总返回 `GameExitPowerPlanOutcome.Failed`（`Succeeded=false`、退出码 `1`、操作状态 `Failed`，`FailureReason` 优先取基础失败原因否则 `WriteFailed`），`Message` 明确写明“基础电源方案还原已执行：{基础结果}”并聚合场景失败原因，`WarningList` 同时带基础警告与场景失败警告，`RestoredSchemeGuid` 透传基础结果。`SkippedGameStillRunning` 与 `Restored`（场景已自行恢复，`Restored` 透传 `scenario.Warnings`）直接返回对应结局不重复调用基础服务；其余结局（如 `Switched` / `AlreadyActive` / `SkippedNoPreviousState` 等）才把 `Scenario` 结果附在基础电源计划结果上继续执行。

## 手动只读检查

以下命令只读取订阅命名空间，不会修改系统：

```powershell
$ns = 'root\subscription'
Get-CimInstance -Namespace $ns -ClassName __EventFilter
Get-CimInstance -Namespace $ns -ClassName CommandLineEventConsumer
Get-CimInstance -Namespace $ns -ClassName __FilterToConsumerBinding
```

不要用通配符或子串删除 WMI 对象。按本工具所有权标识排查，并参阅[故障排查](troubleshooting.md)。

App 的"系统体检"卡片与诊断报告 [系统体检] 分节同为只读面：读取的注册表键
（GameBar / GameConfigStore / GameDVR / GraphicsDrivers / DeviceGuard / CBS / WindowsUpdate /
Session Manager / Windows Defender）全部以只读方式打开，不创建、不改写任何键值；
powercfg 仅 `/list`；排除项只报数量不收集路径。读取失败折算为"无法确认"，
值未显式设置时按 Windows 文档默认折算并注明（映射集中在 Core 的 `SystemHealthCheckService`）。

## 优化时间线的决策来源

四条 Worker 回调与 App IFEO 自愈只扩展本地诊断事件；进程准入、身份核验、枚举、访问、亲和性回退、调度提示能力与电源计划结局均在原判断点携带原因，不增加系统查询、轮询、订阅或优化重试。反作弊优先级与亲和性分别计时，已成功动作不会被随后失败掩盖；调度提示关闭时只附带已有策略事实，默认关闭的自愈没有事件。Worker 原退出码与写入次数保持原义。格式、限制和旧版本兼容见 [数据契约](data-and-migrations.md#可解释时间线扩展)。
