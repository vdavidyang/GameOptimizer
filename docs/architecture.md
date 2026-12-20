# 架构总览

> 状态：现行规范；项目职责、依赖方向与入口以源码和本文为准。

> 最后核对：2026-12-20（同步 MAINT-34 Worker JSON 结构化结局状态与 REL-05 发布版 stdout 校验；架构边界与入口事实已复核）。

## 项目定位

GameOptimizer 为配置的游戏和反作弊进程调整 Windows 调度及电源计划设置。UI 通过 Core 用例工作；Windows 项目拥有系统 API；无界面 Worker 执行永久 WMI 回调和维护命令。

依赖方向为：**App / Worker → Core + Windows；Windows → Core；Core 不依赖 Windows、UI、WMI、注册表或 PowerShell。** 若本文与实现不符，以源码为准并记录差异。

## 系统上下文

```mermaid
flowchart LR
  subgraph Interactive[交互式进程]
    Pages[WinUI 页面] --> VMs[ViewModels]
    VMs --> UseCases[Core 用例]
  end
  subgraph Background[后台回调]
    WMI[WMI 进程创建事件] --> Consumer[CommandLineEventConsumer]
    Consumer --> Worker[GameOptimizer.Worker.exe]
    Worker --> UseCases
  end
  UseCases --> Ports[Core 接口]
  Ports -. Windows 实现 .-> Adapters[GameOptimizer.Windows]
  Adapters --> OS[注册表 / WMI / 进程 / powercfg / 文件系统]
  Config[(%ProgramData%\GameOptimizer)] --> UseCases
```

App 和 Worker 在组合根中将 Core 服务与 Windows 适配器接线；Core 不查找或实例化 Windows 服务。

## 项目与职责

| 项目 | 目标框架 | 职责 |
| --- | --- | --- |
| `GameOptimizer.Core` | `net10.0` | 领域模型、校验、JSON 配置、用例、状态 DTO、操作结果与接口 |
| `GameOptimizer.Windows` | `net10.0-windows10.0.19041.0` | WMI、IFEO 注册表、进程、处理器信息、电源计划、ProgramData ACL 和路径探测适配器 |
| `GameOptimizer.App` | `net10.0-windows10.0.19041.0`，`win-x64` | 非 MSIX（`WindowsPackageType=None`）、`WindowsAppSDKSelfContained` 自包含、清单 `requireAdministrator` 的 WinUI 3 应用；直接引用 WinUI 拆分包 `Microsoft.WindowsAppSDK.WinUI`（跳过元包连带 AI/ML 载荷，P2）；组合根、NavigationView 外壳、页面和 ViewModel |
| `GameOptimizer.Worker` | `net10.0-windows10.0.19041.0`，`win-x64` | WMI 回调、旧版迁移、卸载清理、自检、状态快照导出 / 恢复 / 核对（FEAT-06）、只读 JSON CLI（FEAT-43）、一次性提升权限 Broker 命令（FEAT-41 首个切片）和版本输出的无界面 WinExe |
| `GameOptimizer.Core.Tests` | `net10.0` | 不依赖系统状态的 Core 单元测试 |
| `GameOptimizer.Architecture.Tests` | `net10.0-windows10.0.19041.0` | IL 元数据与项目引用守卫，验证冻结依赖方向；常规质量门禁和发布前实际执行，不进产品覆盖率分层 |
| `GameOptimizer.App.Tests` | `net10.0-windows10.0.19041.0` | ViewModel 交互回归：内存假件驱动真实 Core 用例装配页面 ViewModel，不实例化 XAML、不触碰系统 |
| `GameOptimizer.Windows.Tests` | `net10.0-windows10.0.19041.0` | 适配器解析、受控文件系统 / 自建进程测试，以及按环境门控的只读与写入系统集成检查 |
| `GameOptimizer.Worker.Tests` | `net10.0-windows10.0.19041.0` | Worker 命令路由与退出码矩阵的确定性回归：假接缝注入真实 `CommandRouter`，不触碰系统状态 |
| `GameOptimizer.UiSmoke` | `net10.0-windows10.0.19041.0` | 交互式 UI 自动化冒烟（FlaUI / UIA3，UI-02）：驱动真实 WinUI 窗口做七页导航、窄窗 / 200% 文本缩放 / 高对比度与可访问性断言；独立运行，不在 `GameOptimizer.slnx` 或确定性计数内；`ui-smoke.yml` 周期 / 手动运行，发布工作流按 CI-09 变更范围选择并阻断失败 |

App 引用 Core 和 Windows；Worker 也引用 Core 和 Windows；Windows 引用 Core。五个确定性测试项目引用被测项目，其中 Architecture 跨产品程序集验证依赖约束，这些项目引用位于 `GameOptimizer.slnx` 和各自的 `.csproj` 中；交互式 UI 冒烟项目独立于解决方案，经 `pwsh scripts/ui-smoke.ps1` 启动。

## App 组合根与导航

`src/GameOptimizer.App/App.xaml.cs` 是组合根。注册本体按层拆分在 `Composition/AppComposition.cs`（MAINT-15：`AddWindows` / `AddCore` / `AddAppServices` / `AddViewModels` / `AddPages` 五个扩展方法，注册内容与拆分前逐字一致），`BuildServices` 编排数据目录供应（先于容器）、分域注册、日志工厂与启动日志；解析结果由 App.Tests 的容器可解析性测试（临时数据目录 + NullLogger，全注册逐项真解析 + 页面描述符断言）锁定。七个导航页面为：

| 页面 | 主要职责 |
| --- | --- |
| 状态总览 | 系统状态只读、策略偏好可写：四张系统状态卡（三条订阅 + 游戏电源计划）、供电状态 / 电池与处理器拓扑两张只读信息卡（PWR-04，查询失败显示未知）、Foreign 订阅处置（FEAT-21）、健康提醒（FEAT-24）、亲和性策略（FEAT-15）、进程调度提示（FEAT-31）、IFEO 漂移自愈（FEAT-32）、回调心跳（FEAT-37）与配置来源；策略卡片按各自的确认路径写机器级偏好 |
| 自动优化 | 反作弊 / 游戏 WMI 订阅、游戏退出还原订阅（FEAT-08，默认关）、游戏启动自动激活订阅（FEAT-13，默认关）、电源计划、即时操作、一键启用与撤销；场景配置档（FEAT-11：把游戏列表与五个开关保存为命名档案，一键在"游戏 / 日常"之间切换，切换前自动保存"上一档"）；两条进程调度提示开关（FEAT-31）与 IFEO 漂移自愈开关（FEAT-32）是机器级偏好，不随配置档切换 |
| 优化事件 | 只读呈现 Worker 回调写进机器级事件记录的最近结局（时间 / 操作 / 目标 / PID / 结局），按"一次游戏启动"的时间窗近似会话以卡片呈现（含目标与结局汇总），可按开关隐藏 PID；FEAT-34 支持详情展开与筛选，FEAT-30 / 34 支持把当前已读尾部导出为 Markdown / CSV；系统状态只读，导出只写用户自选文件 |
| 游戏优先级 | 按进程配置 IFEO CPU / I/O 优先级并显示写入状态；列表条目可手工新增 / 编辑 / 删除，可从内置预设库（`GamePresetCatalog`）勾选批量添加（预设只写 `games.json`，不启用订阅），也可导出 / 导入与 `games.json` 同 schema 的配置文件（先预览、确认后才写盘，导入前备份原配置）；编辑对话框可为单个游戏设置可选安装目录约束（FEAT-18）与三项每游戏策略覆盖（FEAT-19，默认跟随全局）；列表上方的"运行中进程核对（只读）"区（FEAT-36，默认折叠）读取运行中游戏 / 反作弊进程的实时优先级、主组亲和性、内存优先级与电源节流，与运行时优化期望逐项对照，只读、不轮询、走页面忙碌门控 |
| 其他工具 | 清理英雄联盟 Cross 缓存；一键自检诊断报告（只读聚合系统能力 / 供电状态与核心拓扑（PWR-04）、反作弊 / 游戏亲和性两条创建事件订阅与游戏退出还原（FEAT-08）/ 游戏启动激活（FEAT-13）两条 opt-in 订阅——四条订阅（FEAT-27）——的三要素与内容归属、IFEO 备份与归属、电源计划（含 AC / DC 矩阵摘要）、Worker 可达性与数据目录 ACL，生成可复制文本；FEAT-17 另可保存为 UTF-8 无 BOM 文本文件（位置自选、取消零写入）或打开预填标题 / 正文的 GitHub 反馈页（仅跳转浏览器，用户在浏览器内确认后才提交），脱敏开关隐藏用户名与路径且导出 / 预填与页面所见一致）；部署体检（FEAT-33：只读检查 Worker 与安装布局 / 数据目录 ACL / 四条订阅完整性 / Defender 状态，可选自检演练使用临时订阅并自动清理）；健康中心 / 一键修复（FEAT-05：诊断 → 修复计划 → 逐项确认 → 执行 → 自动复检，只复用既有收敛路径，不自动执行；覆盖全部四条订阅（FEAT-27），opt-in 订阅"未开启 + Absent"是正常态、不出修复项）；只读系统体检卡片（FEAT-29：游戏模式 / Game Bar 后台录制 / HAGS / VBS 内存完整性 / 待重启更新 / Defender 状态与排除项 / 同名电源方案冲突 / 混合拓扑，零写入无修复按钮）；状态快照卡片（FEAT-12：创建 / 列表 / 详情 / 核对 / dry-run 预览 / 二次确认恢复 / 两阶段删除，只经 Core 快照库门面，不调用 Worker 进程）；配置急救与备份管理卡片（FEAT-35：列出 `games.json` 的写前备份、只读差异预览、经配置写入工作单元两阶段恢复、删除与按原因保留，只删备份不碰现网配置）；WMI / Worker 恢复中心（FEAT-38：只读检查四条订阅三要素、staging / 悬空 binding 和 Worker 回调尾部；确认后暂停或按当前配置重建，复用既有 WMI 事务与全局系统锁，动作后复检）；脱敏支持包（FEAT-39：只读聚合诊断、配置摘要、日志 / 事件尾部，统一脱敏，预览与最终 UTF-8 无 BOM 文件逐字一致，取消 / 失败零写入）；兼容性与诊断知识库（FEAT-40：消费同一份只读诊断事实，按版本化内置条目给出 Supported / Conditional / Unsupported / Unknown 结论，预览与脱敏导出共用文本，不联网、不上传、不写系统） |
| 日志 | 查看 `gui.log` 或 `worker.log`，打开日志目录；级别 / 关键字过滤为已读尾部上的纯客户端重画（Core 纯函数 `LogLineFilter`，FEAT-26 —— 级别判定取行头第二个中括号段，异常堆栈等延续行随其头部行保留或丢弃，不裁 ERROR 行的堆栈；关键字整行大小写不敏感；"复制筛选结果"只搬运已渲染文本，工具页"复制报告"同型） |
| 关于 | 版本、项目、许可证和产品信息；只读检查 GitHub Releases 上的最新版本号（FEAT-10：手动按钮 + 默认关的启动时一次检查，NET-01：检查全程异步、可随时取消并区分超时），可打开发布页；FEAT-47 只有用户确认“下载并安装”后才下载 Setup、SHA256SUMS.txt 和 SBOM，在唯一临时目录校验 SHA-256、Authenticode 签名和时间戳，校验成功才启动安装器，失败 / 取消清理临时文件并保留当前版本；FEAT-48 的 About 与共享呈现文本通过 App 资源键生成，中文为中性资源，英文按 UI culture 选择，缺失资源回退到中文再回退键名 |

页面和 ViewModel 不包含注册表、WMI、`powercfg` 或进程控制代码。XAML 事件处理器只把控件事件交给 ViewModel；系统行为由用例和适配器接口负责。优化事件页对系统状态只读：它读取 `IOptimizationEventLog`（格式与文件读写在 `GameOptimizer.Core.Events`，与 `JsonGameSettingsStore` 同一形态），页面没有任何写系统状态的入口；唯一的写动作是 FEAT-30 把当前已读尾部导出到用户自选文件。

各页面对异步系统操作使用忙碌门控，并在 UI 线程外运行。门控样板（忙碌拒绝、在途登记、异常折算成用户提示、命令可用性刷新）只有一份实现 `ExclusiveOperationRunner`，`IsBusy` 与提示文本仍是各 ViewModel 的观察属性，因此 XAML 绑定不变；自动优化页的档位区块（`ScenarioProfileViewModel`）复用页面的同一个执行器，档位切换与开关 / 一键全开因此互斥（MAINT-01 的"按档案方向拆分辅助类型"在 FEAT-11 落地：区块状态与命令独立成类，`AutoOptimizeViewModel` 只多一个注入与属性）；两页共用的呈现文本（WMI 三要素详情、设置来源汇总、批量失败摘要）集中在 `ViewModels/ViewModelText.cs`。开关从真实系统状态回填：查询结果与控件不一致时抑制变更并以强制 INPC 通知复位控件，程序化回填绝不计为用户编辑。操作期间 `UiBusyTracker` 阻止关闭窗口中断系统写入，操作结束后允许关闭；状态页的只读刷新不登记在途。

## 主要运行流程

### 交互式启动

1. `App.OnLaunched` 先取得单实例互斥量 `Global\GameOptimizer.App`：已有实例则提示并退出，互斥量不可用则记录警告后继续（LIFECYCLE-01）。
2. 创建 DI 容器并供应 ProgramData 路径；DI 容器（含其日志工厂）在主窗口关闭时释放（RES-01）。
3. 在显示窗口前尝试一次性导入旧用户配置。
4. 解析并激活 `MainWindow`。
5. 后台执行旧 WMI 迁移，并按最终配置核对已启用的订阅：每次启动都执行，一致时只读跳过，WQL 或回调命令行漂移时才幂等重建。这一步在后台任务开跑前就登记为**在途工作**（`UiBusyTracker`），因此启动后立刻关窗会被延迟到维护结束，不会把 WMI 替换截断在中间。
6. 窗口激活后按机器级偏好发起一次更新检查（FEAT-10，默认关）：组合根 fire-and-forget 调用"关于"页 ViewModel，每进程最多一次、不登记在途，网络失败 / 超时 / 取消只更新关于页文案，不阻塞启动或关窗。检查全链路异步（NET-01）：ViewModel 直接等待 `UpdateCheckService.CheckAsync`，不再用 `Task.Run` 包裹同步调用；页面可取消在途请求，延迟到关窗时检查也不会拖住窗口。
7. 进程存续期间发生的 UI 线程未处理异常由全局处理器按 `UnhandledExceptionPolicy`（ERR-03）分诊：主窗口尚未创建（启动期）沿用可见 MessageBox + 退出码 `1`；用户取消是唯一的"已知可恢复"类型，只记 Warning 并继续；其余未知异常弹系统模态错误对话框，用户可选"退出并重启"（以当前可执行文件启动新实例）或"重新加载当前页"（页面从 `ContentFrame` 摘下再挂回，复用组合根单例）。同一签名在 1 分钟窗口内出现 3 次后只提供退出；页面自己的预期失败仍由 `ExclusiveOperationRunner` / `TrackedBackgroundWork` 折算，不上移到全局处理器。

升级时 NSIS 还会在删除旧入口文件前调用 `Worker.exe migrate-wmi`。安装期迁移与 App 首次启动顺序都属于当前实现的一部分；其与冻结迁移契约的关系见[数据与迁移](data-and-migrations.md)与 [MIG-01 任务档案](development/review-tasks/2026-10-06/MIG-01.md)。迁移器清理散落旧订阅时保留迁移失败的稳定命名订阅（MIG-02，见[系统集成](system-integration.md#升级与卸载的系统影响)）。

卸载入口 `$INSTDIR\Uninstall.exe` 是 `src/Installer/GameOptimizer.UninstallLauncher.nsi` 编译出的启动器（INS-04）：它原样转发参数并以 `_?=` 单进程模式运行 `UninstallCore.exe`（`WriteUninstaller` 产出的真正卸载逻辑），把卸载退出码传播给调用方。卸载核心先完成 Worker 系统状态清理，再通过安装目录外的 `%ProgramData%\GameOptimizer\install-manifest.json` 逐项校验并删除登记文件；外来文件保留，清单失败返回 `6` 并保留安装入口。启动器退出后只删除自身文件并尝试移除空目录。构建链先生成清单、编译启动器，再打包主安装器（`scripts/build-winui.ps1` 与 `build-release.yml` 共用这一发布契约）。

### 永久进程优化

```mermaid
sequenceDiagram
  participant OS as Windows 进程创建
  participant WMI as root\subscription
  participant Worker as Worker（Session 0）
  participant Core as Core 用例
  participant Adapter as Windows 适配器
  participant Events as 机器级事件记录
  OS->>WMI: Win32_Process 创建事件
  WMI->>Worker: Worker 绝对路径 + 固定命令
  Worker->>Core: 读取 ProgramData 配置并执行用例
  Core->>Adapter: 进程控制接口
  Adapter->>OS: 设置优先级或亲和性
  Worker->>Worker: 结果写入 worker.log
  Worker->>Events: 逐目标结局追加为结构化事件（FEAT-01）
```

回调不要求 GUI 常驻，也不依赖交互式用户会话。Worker 不是面向用户的快捷方式或启动项。游戏退出还原（FEAT-08）与游戏启动自动激活（FEAT-13）走同一链路：前者事件源为 `__InstanceDeletionEvent`、固定命令为 `restore-power-plan`，后者为 `__InstanceCreationEvent` / `activate-power-plan`，两条订阅都默认关闭、相互独立。命令契约与对象所有权见[Windows 系统集成](system-integration.md)。事件记录的字段与轮转口径见[数据与迁移](data-and-migrations.md)；"优化事件"页只读呈现它，回调本身仍是无人值守的。

## Core 用例与设计模式

- **端口与适配器**：Core 定义 `IProcessController`、`IWmiSubscriptionManager`、`IPowerPlanAdapter`、`IGameDataLocations`、`IReleaseFeed`、`IUpdateCheckPreferences` 等接口；Windows 项目提供实现（更新检查的 HTTP 适配器同样在 Windows 层，App 只做组合根）。
- **用例服务**：配置 CRUD、配置导出 / 导入（FEAT-03）、IFEO 优先级、运行时优化、运行态生效核对（FEAT-36）、订阅管理 / 刷新、状态查询、电源计划、游戏退出还原（FEAT-08）、场景配置档（FEAT-11）、缓存清理、卸载清理、只读诊断聚合（FEAT-04）与诊断报告文件导出（FEAT-17）、兼容性报告映射（FEAT-40）、健康修复（FEAT-05）、状态快照（FEAT-06）与 GUI 快照库门面（FEAT-12）、配置备份清单 / 预览 / 恢复 / 保留（FEAT-35）、只读更新检查（FEAT-10）、只读硬件能力查询（PWR-04）和只读系统体检归类（FEAT-29：探针只报事实、Core 归类）各自封装为服务。GUI 快照库只编排既有快照服务与文件库，配置备份服务只做 `%ProgramData%` 内文件操作且恢复走既有写入单元，运行态核对只读取进程事实且以运行时优化的同一套期望口径折算，兼容性报告只读消费诊断结果，都不新增写入或恢复语义。
- **配置写入工作单元单点（SET-03）**：`JsonGameSettingsStore.Save` 是所有 `games.json` 写入的唯一次临界区——同目录 `games.json.lock` 跨进程串行（有界等待，等不到即失败）、锁内写前备份（失败取消写回）、进程 ID + GUID 唯一临时文件、原子替换（仅共享 / 锁定冲突有界重试）与自有临时文件清理；锁从不与 WMI 的 `SystemState` 嵌套持有。导入 / 配置档切换 / 快照恢复不再各自复制备份，备份与写回之间不存在可插入的其他写者。
- **配置档是薄层而非第三条写路径（FEAT-11）**：`ScenarioProfileService` 只做"捕获当前 → 按档案顺序调用既有入口"（配置写入工作单元（含锁内写前备份）、四条订阅的 `Enable` / `Disable`、电源计划的 `CreateOrUpdate` / `Remove`），不新增写语义；准备阶段任一失败即零系统写入，开始后各步互不阻断并把失败如实计入逐步骤结局（半切换可幂等重试），不做静默回滚。
- **带补偿的编排**：`OneClickOptimizationService` 顺序执行步骤，区分成功 / 跳过 / 失败，在步骤间响应取消，并只撤销本次实际改变过状态的步骤；IFEO 步骤先逐条读取现网事实并按目标值归类（ONECLICK-01），一键前已是本工具目标值（Owned）或读取失败的条目不进撤销集，撤销只恢复本次真正改变的游戏子集。
- **单操作结果信封约定（MAINT-10）**：Core 用例的返回值是结果信封（而非向调用方抛异常）；**后续新增结果类型**的强制口径是两要素 + 结构化警告——`Succeeded` 与 `Error` 两要素（成功时 `Error` 恰为 null，失败时非空、失败原因唯一入口），成功摘要放 `Message`；"未阻断成功的降级事实"以 `IReadOnlyList<string> Warnings` 列表结构化携带（默认空、永不为 null、不翻转 `Succeeded`），呈现形态二选一并写进类型的 XML 注释：**并入式**（如 `PowerPlanOperationResult`——警告同时并入 `Message` / `Error`，只读展示文本的调用方不会漏看，列表仍供逐条核对）或**列表式**（如 `GameExitPowerPlanResult`——警告只进列表，由 UI / Worker 各自渲染）。"跳过"是结局枚举的独立值而非失败（与 ERR-01 / ERR-02 同口径），构造收敛在 `Ok` / `Fail` 工厂。存量信封不批量迁移（避免无谓 churn 与文案风险）；Core.Tests 的 `ResultEnvelopeAssertions` 以反射断言两要素与警告列表不变量，供新类型的直接用例挑用对应重载（示范见 `ResultEnvelopeConventionTests`）。
- **统一操作状态投影（MAINT-34）**：`OperationOutcome` 根据现有结构化结局映射为 `Succeeded`、`Degraded`、`Failed`、`Unavailable` 或 `Skipped`，不替代旧的 `Succeeded`、`Error`、`Warnings`、子结局和退出码。批量部分失败、查询 / 补偿无法确认、电源设置或 staging 清理警告、零写入跳过分别保留其类别；Worker JSON 信封新增稳定 `outcomeStatus`，Worker / App 日志记录该状态，安装清单脚本输出相同状态并由 NSIS 按操作类型校验。
- **WMI 结果码迁移（MAINT-22 首批）**：WMI 操作、订阅启用 / 刷新、恢复中心和健康修复结果同时携带稳定的 `ReasonCode` / `OutcomeCode` 枚举；App 的 `WmiSubscriptionFailureText` 负责中文映射，日志 / 诊断按代码和 `WmiSubscriptionRestoreOutcome` 判定，不解析 `Error` / `Message`。旧文本和既有恢复结局继续保留，其他 Core 结果按消费风险分批迁移。
- **按所有权还原**：IFEO 首次写入前保存快照；WMI 按本工具标识与对象引用精确删除。
- **进程目标准入单点（SEC-05）**：`ProcessTargetPolicy` 定义受保护系统进程（12 个）、进程名形状与拒绝原因；旧配置导入、全部配置变更入口（新增 / 编辑 / 反作弊新增 / 批量添加 / 配置导入 / 快照恢复 / 配置档切换）与运行时目标生成 / IFEO 写入 / 回调共用同一判定，手工编辑 `games.json` 也不能绕过。策略只做进程名准入，不做路径识别或签名校验。
- **绑定查询单点（WMI-03）**：`__FilterToConsumerBinding` 的枚举、`__RELPATH` 后缀精确匹配与删除收敛在 Windows 适配器的 `WmiSubscriptionBindings`，检查器 / 旧订阅适配器 / 事务清理共用；原始 Store 不再反向调用编排层，依赖方向固定为"编排 → 原始操作面"。
- **幂等协调**：订阅按完整度核对、电源计划按固定 GUID 认领（显示名只用于创建 / 改回标准名称 / 同名冲突提示），避免无控制地重复创建；电源计划创建失败会删除本次复制出的方案。
- **结构化状态与故障隔离**：Inspector 将状态输入 `OptimizerStatusService`；单个检查器失败不应抹掉其他区块的结果。FEAT-24：健康提醒判定与状态查询合并为同一次编排——订阅状态本就是查询产物，额外补一次只读 ACL 检查与 Worker 回调期望值，`HealthAttentionStatus` 随状态返回（条件与健康修复计划同向：订阅 Partial / 内容漂移、ACL 漂移；查询失败与配置不可用折算为不可用、不出卡；空列表"应禁用"不在提醒面——启动核对自动收敛）。FEAT-37：请求心跳时同一次编排额外做一次有界事件尾读（偏好关闭 / 配置不可用时零读取），以"订阅齐全 + 目标非空"确定应有回调的四条命令；长期未触发 / 回调过但从未成功追加健康提醒主题，心跳不可用本身不使健康判定失效（观测面，原因在心跳卡）。
- **回调心跳与生效时延（FEAT-37）**：`OptimizationHeartbeat.Summarize` 是纯函数（不读文件、不写盘），对已读尾部按命令给出最近成功 / 最近事件 / 计数与 `Normal / Stale / NeverSucceeded / NotExpected`；状态页心跳卡与开关走 `IHeartbeatPreferences`（`HKLM\...\Heartbeat`，默认开、阈值 7 天，关 = 零事件记录读取）。事件 v2 的 `explanation.startupToActionMs` 由运行时优化用例在成功动作上计算（`RunningProcess.StartTime` 可选，读不到如实缺席；0–30 天校验），随既有事件批次进入 Worker 记录，事件详情与会话导出透出；它是"进程启动 → 动作写入"的观测值，不是游戏时长或性能收益。
- **电源策略分段与只读硬件能力（PWR-04）**：游戏电源计划的 12 项设置由 Core 的 `GamePowerPlanSettings` 持有 AC / DC 两列——AC 保持性能优先值，DC 把 10 项降级为 Windows Balanced 的电池默认值，最大处理器状态与异类线程调度策略两列相同（前者防止模板把上限压到 99%，后者因混合架构语义未验证）。Windows 适配器无条件写入两列，由系统按供电状态选择；写入端不按当前供电状态分支，未知供电不会漏写。新增 `ISystemHardwareInspector`（供电状态 / 电池事实 / 物理与逻辑核心 / EfficiencyClass / 处理器组 / 当前进程相关性）：默认策略下只进入状态页、诊断报告与 Worker `selfcheck` 的呈现链路，不查询拓扑；用户显式选择混合架构感知（FEAT-15）后，同一探针按逐核心 `GROUP_AFFINITY` 事实参与游戏 / 反作弊选核。查询失败显示未知、绝不猜成交流电或非混合架构；CCD 无公开接口，明示未知。默认路径仍不查询拓扑，SYS-01 的末核绑定 / 清 bit 0 / >64 保守拒绝保持不变。
- **只读外发检查（FEAT-10 / NET-01）**：`UpdateCheckService.CheckAsync` 只消费 `IReleaseFeed` 的结构化结果（新版本 / 无更新 / 网络失败 / 超时 / 响应不可解析 / 调用方取消），不抛异常、不下载、不改系统状态；端口与用例都是异步签名并接收 `CancellationToken`，预先取消不再发起查询。适配器对公开 Releases 列表发一次 GET（10 秒上限以可链接令牌实现、系统代理、无认证 / Cookie / 机器标识），按共享的 `ReleaseVersion.TryParseTag` 选最高 `vX.Y.Z`、跳过草稿 / 预发布并丢弃非 `github.com` 的发布 URL；调用方取消与截止超时分别折算为 `Canceled` / `Timeout`，`HttpClient` 自身无限超时并负责释放 handler，生产路径没有同步等待异步。启动检查偏好经 `IUpdateCheckPreferences` 存为机器级应用设置（`HKLM\SOFTWARE\GameOptimizer\UpdateCheck`，默认关），与 IFEO / WMI / 电源计划等系统调度状态相互独立。
- **读侧纯函数聚合（FEAT-09）**：优化事件页不解析记录里的自由文本，也不新增写入面；消费侧的会话分组是 `OptimizationEventSessions` 的纯函数（时间窗切段 + 会话内目标聚类），规则版本化，界面把"约 N 分钟"与版本一起标注；会话卡片与统计卡呈现覆盖时长（FEAT-28：`CoverageDuration` = 首末事件时间差的只读派生事实，分组排序保证非负；分钟数向下取整、单事件会话不显示——"回调覆盖窗口"而非精确游玩时长，FEAT-08"不做精确会话跟踪"边界延伸）。分组只作用于已读尾部，不回填历史，也不推断"游戏结束"语义。
- **优化效果摘要卡（FEAT-22）**：事件页顶部的统计卡消费 `OptimizationEventStatistics.Summarize` 的只读聚合（近 7 / 30 天按回调命令分列 + 最近一次会话），与下方会话卡片同源（同一批已读尾部）；聚合在读取的 `Task.Run` 内执行，统计行只含计数与命令名（PID 与目标明细保留在会话卡片层；最近会话行的覆盖时长为 FEAT-28 派生事实）。首次成功读取后出现；读取失败不出现（失败折算留在页头消息，"读不到"不伪装成"没有事件"，ERR-01 同口径）。
- **会话摘要与会话报告导出（FEAT-30）**：`OptimizationEventSessions.Summarize` 对单个会话做纯函数聚合（结局计数、枚举失败单列、非空目标数、不同非零 PID 的"涉及进程数"、回调整体行数），不改分组规则（版本仍为 1）；FEAT-34 的可选扩展提供稳定原因、策略、动作耗时与独立调用关联；历史记录不猜测原因。会话卡片摘要行、统计卡最近会话行与导出文件同源同折算。"导出 Markdown / CSV"把当前已读尾部按会话写成用户自选文件（Markdown 与诊断报告同一编码口径 UTF-8 无 BOM，CSV 带 BOM——表格软件双击打开不乱码；会话按时间先后、会话内事件旧→新），写入经 `SessionReportExporter` → 共享原子写入单元（FILE-01），PID 脱敏跟随页面开关；尚无事件记录不落盘；零系统写入；FEAT-34 导出跟随筛选并包含详情列。
- **新会话通知（FEAT-25）**：opt-in（默认关，`HKLM\SOFTWARE\GameOptimizer\EventNotification`，读取失败按关折算 = 零监视）。形态为 App 内通知条（主窗口置顶 InfoBar，开工评审定案 —— 系统 toast 不采用：unpackaged 应用通知需要应用身份（AUMID）注册，与任务"零系统写入"验收面冲突，且身份未注册时 toast 静默不达）。`EventNotificationWatcher`（App 层）监视 `optimize-events.jsonl` 变更，防抖合并后 复用 `IOptimizationEventLog` 尾读 + `OptimizationEventSessions` 分组 + `OptimizationEventNotificationTracker` 水位线检测（纯 Core 状态机，身份 = 会话 StartedAt；基线尾读只抬高水位线不通知；同一会话追加不重复提醒；轮转 / 截断后旧会话不重放）；通知文案 `OptimizationEventNotification.DescribeSessions` 只含"操作 / 结果"粒度（命令名映射自此单源，事件页逐条呈现委托至此），不含 PID 与目标名。监视器不注册 `UiBusyTracker`（NET-01 先例），检测回调经 `DispatcherQueue` 调度 UI；读取失败本轮无通知并留痕，监视器 Error 时停止监视（通知静默停用）。Worker、WMI 订阅与事件记录格式零改动，零第三写语义。
- **并发与生命周期（LIFECYCLE-01）**：单实例互斥量挡住第二个 App；跨进程机器级写入锁（Core 定义 `ISystemStateLock`，Windows 提供命名互斥量实现）串行化多步的 WMI 订阅写入，锁顺序固定为"进程内门闩 → 全局锁"；启动维护登记在 `UiBusyTracker` 里参与"关闭延迟"；事件记录用文件句柄的共享模式做跨进程追加互斥；`games.json` 写入用同目录 `games.json.lock` 的独占句柄串行（有界等待、不与上述全局锁嵌套，SET-03）。拿不到锁时一律如实失败、绝不无锁写入；被强杀的进程不在此保护内，由 WMI 事务的快照恢复与下次启动的核对收敛。

## 数据与系统边界

- 机器配置与日志位于 `%ProgramData%\GameOptimizer`；`ProgramDataLocations` 为 App 和 Worker 提供一致路径。
- `games.json` 的所有写入经配置写入工作单元（SET-03）：同目录 `games.json.lock` 是跨进程串行点，唯一临时文件与写前备份都在锁内完成（行为细节见[数据与迁移 · 读取、写入和备份行为](data-and-migrations.md#读取写入和备份行为)）。
- 两个机器级日志文件（`logs\gui.log`、`logs\worker.log`）与 `logs\optimize-events.jsonl` 的追加都经同一实现 `ReliableFileAppender`（LOG-01）：按路径的进程内门闩 → 整批写入（`FileShare.Read`，读者以 `FileShare.ReadWrite | FileShare.Delete` 打开，不阻断 Windows 重命名）→ 轮转与追加同临界区，仅 `ERROR_SHARING_VIOLATION` / `ERROR_LOCK_VIOLATION` 有界重试（20 × 25 ms），确定性失败立即返回且从不抛出。轮转失败继续追加原文件；写失败计入进程内统计，并在下一次成功写入时以 `[WARN]` 行可见（Worker `selfcheck` 另以 `selfcheck[日志写入]` 分节呈现）。
- 优化事件记录（`logs\optimize-events.jsonl`）由 Worker 回调及 opt-in App IFEO 自愈追加、"优化事件"页只读；格式与文件读写在 `GameOptimizer.Core.Events`（与 `games.json` 的 `JsonGameSettingsStore` 同一形态：Core 拥有格式，路径来自 `IGameDataLocations`）。
- App 与 Worker 共享同一配置；Worker 不依赖交互用户配置文件。
- 系统写入范围为 IFEO `PerfOptions`、WMI 永久订阅、进程调度 / 亲和性和电源计划；另有机器级应用偏好 `HKLM\SOFTWARE\GameOptimizer\UpdateCheck`（仅存更新检查开关，默认关，卸载随 `Software\GameOptimizer` 整键删除）。
- 产品不读写游戏内存。Cross 缓存清理是用户主动发起、受目标路径校验保护的文件操作：目标必须是英雄联盟安装目录（含 `LeagueClient.exe` 或 `Game\League of Legends.exe`）下的真实 `Cross` 目录，删除前只预览目标 / 条目数 / 大小，确认后才删除，链接（reparse point）不跟随也不删除；不得扩大为游戏安装目录或配置目录清理。
- 卸载用例清理本工具订阅（四条）、还原本工具拥有的 IFEO 值、删除本工具电源计划，并复核四条订阅确实已移除（残留或查不清即失败，安装器据此保留 Worker）；系统清理成功后安装清单只删除登记文件，外来内容保留；配置和日志由安装器按用户选择保留或删除。

## 入口与关键配置

| 路径 | 职责 |
| --- | --- |
| `src/GameOptimizer.App/App.xaml.cs` | App 启动、单实例入口、依赖注册、旧配置导入与后台启动维护（FEAT-32 起为 导入 → WMI 迁移 → WMI 核对 → IFEO 漂移自愈四步，自愈默认关 = 零调用） |
| `src/GameOptimizer.App/UnhandledExceptionPolicy.cs` | UI 未处理异常的分类策略（ERR-03）：启动期 / 已知可恢复 / 未知三类与滑动窗口重复检测，纯逻辑、不依赖 WinUI |
| `src/GameOptimizer.App/TrackedBackgroundWork.cs` | 启动维护的关闭保护（LIFECYCLE-01）：先登记在途再开跑，窗口关闭延迟到维护结束 |
| `src/GameOptimizer.Core/Concurrency/ISystemStateLock.cs` | 机器级写入的跨进程锁端口与共享超时口径（LIFECYCLE-01） |
| `src/GameOptimizer.Windows/SystemInterop/GlobalSystemStateLock.cs` | 命名互斥量实现的跨进程锁与 App 单实例守卫（LIFECYCLE-01） |
| `src/GameOptimizer.Core/PowerPlan/GamePowerPlanSettings.cs` | 游戏电源计划的 AC / DC 设置矩阵（PWR-04）：12 项设置、两组 GUID、`Reduced` / `Same` 电池策略与 `ReducedOnBattery`（UI 文案的唯一来源） |
| `src/GameOptimizer.Core/Status/HardwareModels.cs` | 只读硬件能力模型（PWR-04）：`PowerSupplyStatus`（交流 / 电池 / 未知、电池信息与电量）与 `ProcessorTopology`（物理 / 逻辑核心、EfficiencyClass、处理器组、当前相关性） |
| `src/GameOptimizer.Windows/SystemInterop/WindowsSystemHardwareInspector.cs` | 只读硬件探针（PWR-04）：`GetSystemPowerStatus` / `GetLogicalProcessorInformationEx` / 处理器组与当前相关性；未定义值映射为未知，P/Invoke 按 SEC-04 硬化 |
| `src/GameOptimizer.App/MainWindow.xaml` / `.xaml.cs` | 导航外壳和页面选择 |
| `src/GameOptimizer.Worker/Program.cs` | Worker 入口：数据目录供应 + 日志建立，随后交给命令路由；ERR-05 顶层异常兜底（未处理异常折算为退出码 `1` 并尽力写入 `worker.log`） |
| `src/GameOptimizer.Worker/CommandRouter.cs` | 命令表分发与退出码契约（`IWorkerUseCases` 接缝可替换，矩阵由 `Worker.Tests` 锁定）：固定命令（`--version` / `selfcheck` / `migrate-wmi` / `uninstall` / `broker` 与四条回调）经 `RunFixedCommand` 单点校验"只接受命令本身"；四个只读 JSON CLI 入口在普通命令路由前截获、stdout 只输出单个信封；回调结局同时追加进优化事件记录（MAINT-04）；ERR-05 命令处理函数抛出的契约外异常折算为 `Failure` 并写 Critical 日志 |
| `src/GameOptimizer.Worker/SelfCheckReportLogger.cs` / `StateSnapshotCommandRunner.cs` / `JsonCliOutput.cs` | MAINT-04 从 `CommandRouter` 外提：前者把纯结构化 `DiagnosticsReport` 逐分节渲染为日志行（含 PWR-04 的 `selfcheck[供电状态]` / `selfcheck[核心拓扑]`，可直接注入测试），`StateSnapshotCommandRunner` 承载 FEAT-06 三命令的参数形态、逐项留痕与退出码折算，`JsonCliOutput` 生成 FEAT-43 的稳定 JSON 信封（固定英文代码、脱敏详情、stdout 不混日志）；`export-state` 另把 FEAT-12 保留策略删除的最旧快照与删除失败写入 `worker.log` |
| `src/GameOptimizer.Worker/WorkerUseCases.cs` | Worker 组合根：逐命令装配 Core 用例与 Windows 适配器 |
| `src/GameOptimizer.Core/Events/OptimizationExplanation.cs` | FEAT-34 稳定原因 / 动作 / 策略事实与每调用有界事件批次；Core 决策携带事实，Worker / 自愈入口负责独立关联，单调耗时只解释动作，不改变系统写入或退出码 |
| `src/GameOptimizer.Core/Events/JsonOptimizationEventLog.cs` | 优化事件记录的格式、追加与尾部读取（FEAT-01；`logs\optimize-events.jsonl`）；追加走共享的 `ReliableFileAppender`（LOG-01） |
| `src/GameOptimizer.Core/Logging/ReliableFileAppender.cs` | 共享的高可靠文件追加单元（LOG-01）：按路径门闩、整批写入（`FileShare.Read`）、轮转与追加同临界区、仅共享 / 锁定冲突的有界重试、失败计数；LOG-02 后"大小核查 → 轮转 → 追加"整体在跨进程锁文件临界区内执行（与 SET-03 的 `games.json.lock` 同型，从不与 `SystemState` 嵌套），多进程追加不再因并发轮转丢行；统一日志（`FileLoggerProvider`）与优化事件记录共用 |
| `src/GameOptimizer.Core/IO/AtomicTextFileWriter.cs` | 外部文本导出的原子写入单元（FILE-01）：诊断报告与配置导出共用——内容先写进程 ID + GUID 唯一同目录临时文件，关闭后才原子替换目标（仅共享 / 锁定冲突有界重试，失败时既有目标逐字节不变、自有临时文件必被清理）；确认覆盖语义与 UTF-8 无 BOM 编码不变 |
| `src/GameOptimizer.Core/IO/RetryableFile.cs` | 共享文件 I/O 重试管道（MAINT-07）：有界重试读（`ReadTextWithRetry` + `IsRetryable`）、原子替换（`MoveWithRetry`，仅 ERROR_SHARING_VIOLATION / ERROR_LOCK_VIOLATION 有界重试）、冲突判定（`IsSharingConflict`，HResult 低 16 位 32 / 33）与自有临时文件清理的唯一实现；`games.json` / `profiles.json` 存储、`AtomicTextFileWriter` 导出与 `ReliableFileAppender` 追加共用一份（重试窗口与失败语义由 SET-03 / FILE-01 / LOG-01 / LOG-02 契约矩阵零修改锁定；刻意不合并 `games.json.lock` 与其他锁） |
| `src/GameOptimizer.Core/ProductVersion.cs` | 产品版本解析单源（MAINT-07）：入口程序集版本（Worker / App 各自的版本），无法解析时回退 Core 程序集版本，再不可得 `0.0.0`；诊断报告（FEAT-04）与快照 `ToolVersion`（FEAT-06）共用 |
| `src/GameOptimizer.Core/Optimization/SubscriptionDescriptor.cs` | 订阅描述符与消费实现（MAINT-06）：一条 WMI 订阅的全部差异位（固定名 / 目标选择 ± FEAT-19 参与 / 创建或退出事件 WQL / "应禁用"文案 / 核对主题 / 列表来源）以静态代码注册于各订阅 Service 类；Enable / Disable / Inspect / 期望查询 / CFG-01 门禁与 WMI-02 核对的唯一实现是泛型 `DescriptorSubscriptionService` / `DescriptorSubscriptionRefresher`，四对 Service / Refresher 塌缩为门面（公共签名、WQL 语义与文案逐字节不变；新增第五条订阅 = 注册描述符 + 声明门面，不做运行时动态注册） |
| `src/GameOptimizer.Core/Events/OptimizationEventSessions.cs` | 事件记录的消费侧会话分组（FEAT-09）：纯函数、规则版本化；按空闲窗口切段并在会话内按目标聚类，只对已读尾部生效；`Summarize` 输出单会话结构化摘要（FEAT-30） |
| `src/GameOptimizer.Core/Events/OptimizationHeartbeat.cs` | 回调心跳聚合（FEAT-37）：纯函数对已读尾部按回调命令聚合最近成功 / 最近事件 / 事件与成功计数，输出 Normal / Stale / NeverSucceeded / NotExpected；阈值判定为"超过"（恰好等于仍正常），从未触发的零事件命令不参与健康提醒；零文件 I/O、零写盘 |
| `src/GameOptimizer.Core/Status/IHeartbeatPreferences.cs` / `src/GameOptimizer.Windows/IO/RegistryHeartbeatPreferences.cs` | 心跳偏好端口与适配器（FEAT-37）：`HKLM\SOFTWARE\GameOptimizer\Heartbeat` 的 `Enabled`（默认开，关 = 零事件记录读取）与 `StaleAfterDays`（默认 7，折算到 1–30）；读取失败按默认值折算，写入失败上抛 |
| `src/GameOptimizer.Core/Events/SessionReportExporter.cs` | 会话报告文件导出（FEAT-30）：Markdown（UTF-8 无 BOM）/ CSV（UTF-8 带 BOM）写入用户自选路径，内容 = 页面所见，写入经共享原子写入单元 |
| `src/GameOptimizer.App/ViewModels/EventsViewModel.cs` | 优化事件面板：会话卡片映射、会话 / 行排序、PID 脱敏与只读刷新门控 |
| `src/GameOptimizer.Core/Updates/UpdateCheckService.cs` | 只读更新检查用例（FEAT-10 / NET-01）：异步消费 `IReleaseFeed` 的结构化结果并比较版本，六种结局不抛异常（取消与超时分列）；`ReleaseVersion.TryParseTag` 与适配器共用标签解析口径 |
| `src/GameOptimizer.Windows/Updates/GitHubReleaseFeed.cs` | GitHub Releases 适配器（FEAT-10 / NET-01）：原生异步单次 GET 发布列表、10 秒上限用可链接令牌实现、系统代理、无认证 / Cookie / 机器标识，跳过草稿 / 预发布并按最高 `vX.Y.Z` 选取；调用方取消 / 截止超时 / 网络失败分别折算为结构化结局，`HttpClient` 释放其 handler |
| `src/GameOptimizer.Windows/IO/RegistryUpdateCheckPreferences.cs` / `src/GameOptimizer.App/ViewModels/AboutViewModel.cs` | 更新检查偏好存储与关于页消费（FEAT-10 / NET-01）：`HKLM\SOFTWARE\GameOptimizer\UpdateCheck` 默认关、构造期不写回、保存失败回退开关；手动检查在途门控、启动检查每进程一次，检查直接等待异步用例且可取消（取消后恢复按钮并显示"已取消"文案） |
| `src/GameOptimizer.Core/Profiles/ScenarioProfileService.cs` | 场景配置档用例（FEAT-11）：保存当前为命名档案、按档案切换（上一档捕获 → 配置写入工作单元（锁内写前备份 + 原子写回，SET-03）→ 四条订阅既有开关路径 → 电源计划既有创建 / 删除）、半切换逐步骤如实上报；`JsonScenarioProfileStore` 拥有 `profiles.json`（`schemaVersion=1`）的原子写与四档读取结局，内嵌配置与 `games.json` 共用同一份条目映射与序列化 |
| `src/GameOptimizer.App/ViewModels/ScenarioProfileViewModel.cs` | 自动优化页的档位区块（FEAT-11）：档案列表 / 当前档标记 / 保存当前 / 切换 / 重试 / 删除与三种如实口径（未执行 / 已切换 / 半切换），复用页面 `ExclusiveOperationRunner` 做互斥门控 |
| `src/GameOptimizer.Core/Settings/GamePresetCatalog.cs` | 内置游戏 / 反作弊预设候选（FEAT-02；与 `DefaultSettings` 兜底列表互不为来源，只作为"添加预设"的数据） |
| `src/GameOptimizer.Core/Settings/SettingsTransferService.cs` | 配置导出 / 导入用例（FEAT-03）：导出用与存储同一写入器序列化后写用户选定路径、导入按归一化进程名合并（写前必备份、备份失败即取消）、写入后按新列表核对四类订阅；差异预览的"同名同值 / 覆盖"与合并去重共用 `GameSettingsSemantics`（SET-07） |
| `src/GameOptimizer.Core/Settings/GameSettingsJsonCodec.cs` | games.json 格式的纯编解码单点（MAINT-08 自 `JsonGameSettingsStore` 拆出）：schemaVersion 读取、根对象 / 旧数组条目映射与校验、当前格式序列化；无文件 I/O、无锁、无加载结局折算（存储侧仍全在 `JsonGameSettingsStore`）；FEAT-03 导出导入、FEAT-11 内嵌配置、FEAT-12 快照与 Load 共用同一实现（条目校验不可能漂移）；调用方经 `JsonGameSettingsStore` 同名转发，引用面不变 |
| `src/GameOptimizer.Core/Settings/ProcessTargetPolicy.cs` | 关键系统进程与进程名形状的准入门槛（SEC-05）：旧配置导入、全部配置变更入口、订阅目标生成与 IFEO / 运行时写入共用同一判定与拒绝原因；只做进程名准入，不做路径识别或签名校验 |
| `src/GameOptimizer.Core/Settings/ProcessIdentityPolicy.cs` | 配置条目可选安装目录约束（FEAT-18）的校验与目录边界比对：单点归一化（大小写不敏感、正斜杠归一、尾分隔符剥离、显式非法字符集）同时供保存入口校验 / 拒绝原因与运行时匹配共用；非法 / 相对路径约束在运行时一律不命中（SEC-07 fail-closed，不因约束不可用退化为按进程名优化）；IFEO 按映像名生效的边界在此注释并要求 UI 如实呈现；`AreEquivalentRoots` 供语义相等比较（SET-07） |
| `src/GameOptimizer.Core/Settings/GameSettingsSemantics.cs` | 配置条目语义相等与进程名去重口径的唯一实现（SET-07）：`ProcessKey` 复用 `WmiQueryBuilder.NormalizeProcessName`（缺省 `.exe`），`SameGame` / `SameAntiCheat` 比较全部生效字段（名称、进程名、优先级、`InstallRoot`、FEAT-19 覆盖）；导入预览 / 合并、新增与编辑去重、本机发现去重、WQL 目标去重与 `verify-state` 配置核对共用，不可能各写一套 |
| `src/GameOptimizer.Core/Optimization/IProcessIdentityVerifier.cs` / `ProcessIdentityGate.cs` | 运行时身份核对端口与其门（FEAT-18）：门在逐进程优化前经端口核对映像路径——约束存在且路径读不到 / 不在约束目录内即跳过并留痕，绝不静默退化为按进程名优化；跳过文案不含路径（路径属机器数据，不得进事件记录） |
| `src/GameOptimizer.Windows/SystemInterop/WindowsProcessIdentityVerifier.cs` | 映像路径查询适配器（FEAT-18 实现 Core 端口）：`OpenProcess` + `QueryFullProcessImageName`，查询失败折算为结构化失败（错误文本、无路径、不抛出）；P/Invoke 按 SEC-04 硬化（`LibraryImport` + System32 搜索限定） |
| `src/GameOptimizer.Core/Domain/OptimizerModels.cs` | 每游戏策略继承 / 覆盖（FEAT-19）：条目可选 `AffinityPolicyOverride`（继承全局 / 现行规则 / 混合感知）与 `ExitRestoreParticipation` / `LaunchActivationParticipation`（参与 / 排除）三个可选枚举字段，参与规则在 Core 单点判定；亲和性覆盖按"条目覆盖 → 全局默认"逐条目解析（拓扑探针每次优化调用至多查询一次），被排除游戏不进对应订阅 WQL、也不阻塞退出还原的"全部已退出"判定 |
| `src/GameOptimizer.Core/Diagnostics/DiagnosticsService.cs` | 只读诊断聚合用例（FEAT-04）：版本 / 系统能力（含 >64 判定）/ 反作弊与游戏亲和性两条创建事件订阅与退出还原（FEAT-08）/ 启动激活（FEAT-13）两条 opt-in 订阅——四条订阅（FEAT-27）——的三要素与内容归属（FEAT-07：齐全但 WQL / 回调不是当前配置生成的记 `Foreign`）/ IFEO 备份与逐配置进程归属（FEAT-07：Owned / Drift / Foreign / Missing）/ 电源计划 / Worker 可达性 / 数据目录 ACL / 配置来源逐节容错编排；Worker `selfcheck` 与 App 生成报告共用，报告为纯结构化模型（呈现文案在 App / Worker 侧） |
| `src/GameOptimizer.Core/Health/SystemHealthCheckService.cs` / `src/GameOptimizer.Windows/Health/WindowsSystemHealthProbe.cs` | 只读系统体检（FEAT-29）：适配器只读聚合注册表 / powercfg /list / 拓扑的原始事实（逐项失败折算进事实、永不抛出），Core 用例归类为九项结构化结论（"未设置按 Windows 文档默认折算"的映射单点；读取失败绝不折算为开或关）；工具页卡片与诊断报告 [系统体检] 分节共用，接口只有读取方法 |
| `src/GameOptimizer.Core/Optimization/ProcessSchedulingHints.cs` / `ProcessSchedulingHintService.cs` | 进程调度提示（FEAT-31）：策略 record（`Enabled` / `ApplyToAntiCheat`，`AppliesTo` 是唯一门判定）与双控制器端口（电源节流关断 / 内存优先级提升——Core 不见 Win32 结构体）+ 逐进程逐项应用用例（每 Apply 至多一次能力探测、已是默认零写入跳过、单项失败不传染、空列表零调用）；结局由 Worker 装配层按机器级策略附加进优化结果，Core 优化用例本体不生产它（App"立即优化"路径零变化） |
| `src/GameOptimizer.Windows/SystemInterop/WindowsProcessSchedulingController.cs` / `src/GameOptimizer.Windows/IO/RegistryProcessSchedulingPolicyPreferences.cs` | 调度提示适配器（FEAT-31 实现 Core 端口）：`SetProcessInformation` / `GetProcessInformation`（节流 opt-out 结构体 / 内存优先级 Normal=5，能力探测各一次按实例缓存——节流探测为自身进程一次 opt-out 写、内存优先级为自身进程一次读）与 `HKLM\...\ProcessSchedulingPolicy` 偏好键（缺失 / 读取失败 / 非 1 值按关折算、写失败上抛）；P/Invoke 按 SEC-04 硬化（`LibraryImport` + System32 搜索限定 + 显式 `EntryPoint`） |
| `src/GameOptimizer.Core/Maintenance/IfeoDriftRepairService.cs` / `src/GameOptimizer.Windows/IO/RegistryIfeoDriftRepairPreferences.cs` | IFEO 漂移自愈（FEAT-32）：Core 用例按机器级 opt-in（`HKLM\...\IfeoDriftRepair\Enabled`，缺失 / 读取失败 / 非 1 值按关折算——关 = 零查询零写入）对当前配置逐游戏读现网事实、按 IFEO-01 四态归类（`Owned / Foreign` 零写，`Drift / Missing` 复用 `IfeoPriorityStore` 既有快照 / 写入路径重写）、写入后复核（读取失败不改判、不一致只警告不改写）、CFG-01 门禁前置、单项失败不传染；每次"尝试重写"追加一行 `ifeo-drift-repair` 事件（`KnownIdentifiers` 登记、非 Worker 命令），"最近一次自愈"聚合单源 `IfeoDriftRepairEventQueries.LastRun` 供状态页 / 诊断报告 / selfcheck 共用 |
| `src/GameOptimizer.Core/Maintenance/DeploymentCheckService.cs` / `CallbackDrillService.cs` / `src/GameOptimizer.Windows/SystemInterop/WorkerProcessRunner.cs` / `src/GameOptimizer.Windows/IO/RegistryDeploymentWizardPreferences.cs` | 部署体检向导（FEAT-33）：Core 只读体检复用诊断聚合（FEAT-04）报告折算四个部署面（Worker / ACL / 四条订阅 / Defender 信息性）的三态结论；演练四步（临时订阅 WMI-01 事务创建 → 回读验证 → Worker 以只读 selfcheck 真实启动要求退出码 0 → 精确名清理核实零残留）——WQL 经生产构造器生成、目标为登记的永不触发合成名，清理保证执行、失败单独呈现；进程适配器 30 秒超时杀整棵树、输出双侧排空不解析；首次提示偏好存 `HKLM\...\DeploymentWizard` |
| `src/GameOptimizer.Core/Diagnostics/DiagnosticsReportExporter.cs` / `src/GameOptimizer.App/ViewModels/DiagnosticsFeedbackLink.cs` | 诊断报告一键导出（FEAT-17）：前者把呈现层已渲染（含脱敏状态）的报告文本写入用户自选路径（UTF-8 无 BOM，与日志 / 配置导出同一编码口径；异常上抛由页面独占执行模板折算，取消不进入用例）；后者纯函数构建预填标题 / 正文的 GitHub 新建 Issue 链接（标题带版本、正文编码页面当前报告，超长报告按比例收缩并追加"改用保存到文件"的截断说明，链接长度恒在上限内），工具只启动浏览器、不发任何请求 |
| `src/GameOptimizer.Windows/IO/DataDirectoryAclInspector.cs` / `DataDirectoryAclBaseline.cs` | 数据目录 ACL 只读检查（FEAT-04）：读 DACL 判定与安装器 `icacls` 同基线的加固口径，ACE 判定为 internal 纯函数（确定性测试对齐 `DataDirectoryProvisioner.CreateHardenedSecurity`）；加固基线（三个主体 + `(OI)(CI)`）由 `DataDirectoryAclBaseline` 单点维护、供应器与检查器共用（ACL-02） |
| `src/GameOptimizer.Core/Snapshot/StateSnapshotService.cs` | 全量状态快照的用例门面（FEAT-06）：公共签名冻结、只做入口编排与按路径读写；捕获 / 核对 / 恢复分别由同目录 `StateSnapshotCapture` / `StateSnapshotVerifier` / `StateSnapshotRestorer` 承担（MAINT-05），捕获全程只读，恢复只经既有收敛路径（IFEO / WMI-01 事务 / PWR-01 / 存储原子保存），回调命令行永远按当前 Worker 安装生成；同目录含版本化模型、手写 JSON 与原子文件存储（默认 `%ProgramData%\GameOptimizer\snapshots\`）及 verify / restore 共用的现网读取与配置内容解析辅助 |
| `src/GameOptimizer.Core/Snapshot/StateSnapshotLibraryService.cs` | GUI 快照库门面（FEAT-12）：创建 / 列表 / 详情 / 核对 / dry-run 预览 / 确认恢复 / 删除只委托冻结的 `StateSnapshotService` 与文件库，不保存"已预览"状态、不在启动时恢复；同目录文件库增加托管目录 `List`（按写入时间倒序）、`DeleteManaged`（只允许目录内直接子文件）、同秒默认名序号、GUID 唯一临时文件与"最近 10 份"保留策略（跳过本次刚写入文件，删除路径 / 失败原因随结果返回） |
| `src/GameOptimizer.App/ViewModels/SnapshotPanelViewModel.cs` | Tools 页快照卡片区块（FEAT-12）：列表 / 详情 / 核对 / 预览 / 确认恢复 / 两阶段删除；切换选中项或修改"包含外部写入"使待确认预览作废；复用页面 `ExclusiveOperationRunner`，忙碌时全部命令禁用，空态只在列表成功读取且为空时显示 |
| `src/GameOptimizer.App/ViewModels/DeploymentPanelViewModel.cs` | Tools 页部署体检 / 受控演练面板（MAINT-17）：持有结果、提示偏好和三个命令，由 Singleton `ToolsViewModel` 构造并持有；共用同一 `ExclusiveOperationRunner` / 页面 Busy / `UiBusyTracker`，消息回写页面，脱敏切换只重绘已缓存结果，子属性经 INPC 更新嵌套 XAML 绑定 |
| `src/GameOptimizer.Core/Backup/SettingsBackupService.cs` | 配置急救与备份管理用例（FEAT-35）：只读列出 `%ProgramData%` 内 `games.json.<原因>-<时间戳>.bak` 备份族（目录不存在 = 空清单，枚举失败如实返回）、预览备份内容与当前配置的差异（当前格式 / 旧数组只读解析，schemaVersion 不符不猜旧格式）、经设置写入单元两阶段恢复（锁内 `FirstAid` 备份当前文件 + 原子替换 → 两段订阅核对，核对降级只进备注）、删除与按原因保留；只做数据目录内文件操作，绝不触碰现网文件 |
| `src/GameOptimizer.App/ViewModels/BackupPanelViewModel.cs` | Tools 页配置急救与备份管理区块（FEAT-35）：列表 / 预览 / 确认恢复 / 两阶段删除与清理；选中项或登记另一动作时作废待确认状态；复用页面 `ExclusiveOperationRunner`，读取失败与"没有备份"分开呈现，界面只显示文件名与大小 |
| `src/GameOptimizer.Core/Optimization/RuntimeVerification.cs` | 运行态生效核对用例（FEAT-36，只读）：`IRunningProcessInspector` 端口返回进程实时优先级类 / 主组亲和性 / 内存优先级 / 电源节流四字段；`RuntimeVerificationService` 按 CFG-01 门禁与 FEAT-18 身份约束逐实例枚举，期望口径复用运行时优化（IFEO 优先级、标准 / 混合亲和性、末核 / 能效核掩码，`>64` 逻辑处理器保守报不支持），调度提示未开启时对应行记"未请求"，读不到与未生效分列 |
| `src/GameOptimizer.Windows/SystemInterop/WindowsRunningProcessInspector.cs` | 运行中进程只读事实探针（FEAT-36 实现 Core 端口）：一次 `OpenProcess(QUERY_LIMITED)` 后 `GetPriorityClass` / `GetProcessAffinityMask` / `GetProcessInformation(ProcessMemoryPriority, ProcessPowerThrottling)`，字段级失败带 Win32 原因、不抛出；电源节流读取按平台能力（Win10 22H2 不支持 `GetProcessInformation`）如实标注；P/Invoke 按 SEC-04 硬化（`LibraryImport` + System32 搜索限定 + 显式 `EntryPoint`） |
| `src/GameOptimizer.App/ViewModels/RuntimeVerificationPanelViewModel.cs` / `RuntimeVerificationText.cs` | Game Priority 页运行态核对区块（FEAT-36）：刷新（页面独占门控）/ 隐藏 PID（只重画不重查）/ 状态摘要与可复制报告文本；空态、配置不可读与配置为空分开呈现；`RuntimeVerificationText` 单一维护结局词表与逐项"期望｜实际 → 结局"格式 |
| `src/GameOptimizer.App/Pages/AppPageBase.cs` / `AppDialogBase.cs` | 页面 / 对话框基类（UI-03）：七个页面与五个对话框的统一根。`AppPageBase.ToVisibility`（布尔 → 可见性，x:Bind 函数绑定的 protected 实例成员，P5 红线）三页共用；`AppDialogBase.ShowError` 单点承载"错误条文本 + 可见"语义——各对话框 XAML 的 `ErrorText` 生成字段是 private，子类在 `InitializeComponent()` 后以 `AttachErrorText(ErrorText)` 一行接线。基类与子类同在根命名空间（P2 红线），对应 XAML 的根元素即基类类型（否则 .g.i.cs 的基类子句冲突 CS0263） |
| `src/GameOptimizer.App/Pages/SettingsExportDialog.xaml(.cs)` / `SettingsImportDialog.xaml(.cs)` | 导出内容预览 / 导入差异预览对话框（确认前不写盘；文件位置选择由 `GamePriorityPage` 的 WinUI 选择器完成） |
| `src/GameOptimizer.Core/Discovery/GameDiscoveryService.cs` / `IGameInstallationScanner.cs` | 本机游戏只读扫描的折算用例（FEAT-16）：扫描 → `ProcessTargetPolicy` 准入过滤 → 按归一化进程名去重（缺省 `.exe`，保留首现；SET-07）→ 已在游戏 / 反作弊列表单列；配置不可用（Corrupt / Transient，CFG-01）整体拒绝且不扫描。零系统写入——加入列表仍走 `GameSettingsService.AddGamesAndAntiCheats` 既有批量入口 |
| `src/GameOptimizer.Windows/Discovery/WindowsGameInstallationScanner.cs`（SCAN-02 起为协调器 + `.Epic` / `.Steam` / `.LauncherDirectories` / `.UninstallRegistry` / `.GameDirectories` 五个分域 partial） | 本机游戏安装只读扫描器（FEAT-16 / FEAT-23，实现 Core 接口）：协调器承载固定来源顺序表与 `AggregateSources`，七个来源的分域实现分布于五个 partial 文件（成员逐字搬迁）：Epic 清单（`LaunchExecutable`）→ Steam 库（`libraryfolders.vdf` + `appmanifest_*.acf` + 目录扫描）→ WeGame / Riot 目录约定（`rail_apps` 布局展开一级、`common_apps` 等基础设施目录跳过）→ 卸载注册表（只收进程名命中 `GamePresetCatalog` 的条目，宁缺勿滥）→ Battle.net / GOG 厂商标记卸载项（FEAT-23：Publisher 为 Blizzard Entertainment（排除 Battle.net Agent 本体）/ GOG.com 的条目即为游戏、不过预设库门；Agent 的 SQLite 产品数据库因"不新增运行时依赖"红线不走）；目录扫描深度 ≤ 4、单根按大小上限 8、噪音筛（安装器 / 运行库 / 反作弊辅助 / 版本号安装包）、重解析点不跟随；来源级失败经 `GameScanResult.SourceErrors` 结构化返回并继续其余来源、单份清单 / 单个候选的损坏或非法路径字段只跳过该条（SCAN-01），注册表键句柄即读即释。解析与筛选为 internal 可测函数；`Scan(CancellationToken = default, IProgress<GameScanProgress>? = null)`（SCAN-02）：来源之间与目录遍历响应取消（OCE 原样上抛——不进来源错误、不被逐条兜底吞掉），每完成一来源上报一次进度（失败来源也报 0，顺序 = 来源顺序），无取消 / 无进度时与拆分前行为逐字一致（Core 调用面零修改） |
| `src/GameOptimizer.App/Pages/GameScanDialog.xaml(.cs)` | 扫描结果勾选对话框（FEAT-16）：候选按来源与安装目录列出，"全选 / 清除"与"至少勾选一项"客户端校验、服务端失败保持打开并回显原因；复用 `PresetItem` 展示模型，确认后经 `GamePriorityViewModel.AddDiscoveredGamesAsync` 走预设同一条批量路径 |
| `src/GameOptimizer.Core/Domain/KnownIdentifiers.cs` | 稳定 WMI / 电源计划标识；升级兼容名称不得随意改动 |
| `src/Installer/GameOptimizer.nsi` | 安装、升级、运行中程序门禁、ACL、快捷方式（INS-05 起为 all-users 上下文）、安装目录门禁（盘符根 / UNC 根 / 非空非专属目录拒绝）、注册表双视图、外置安装清单合并 / 登记和逐项卸载流程 |
| `scripts/install-manifest.ps1` | INS-07 / FEAT-44 的清单生成、升级合并、运行时登记、验证、修复和安全卸载辅助；Windows PowerShell 5.1 与 pwsh 均可执行，所有路径和哈希失败均 fail-closed |
| `scripts/build-winui.ps1` | Release 构建、测试、发布、生成并自检安装清单、可选 NSIS 打包与 SHA-256 校验清单；发布布局为自包含多文件目录（不用 `PublishSingleFile`——单文件布局破坏 WinUI 窗口子类化，报 `DllNotFoundException`），安装器按原样打包发布目录。版本经单一入口解析（REL-01）并以同一 `-p:Version` 贯穿构建 / 发布，清单在签名后对应最终 App / Worker / Uninstall.exe 字节 |
| `scripts/resolve-release-version.ps1` | 发布版本单一入口（REL-01）：接受 `X.Y.Z` 三段数字版本（可选 `v`/`V` 前缀），非法输入在构建前失败；CI（tag 名 / 手动输入）与 build-winui.ps1 共用同一校验口径，无 tag 的纯本地构建回退 `1.0.0` |
| `scripts/verify-release-version.ps1` | 打包后版本一致性断言（REL-01）：App / Worker / 安装器的版本资源与 Worker `--version` 的标准输出必须全部等于解析出的发布版本，不一致不产出 SHA-256 清单 |
| `scripts/build-release-checksums.ps1` | 发布产物 SHA-256 校验清单（`SHA256SUMS.txt`）生成，tag Release workflow 与 build-winui.ps1 共用 |
| `.github/workflows/build-release.yml` | CI 构建与 tag Release 打包（`SHA256SUMS.txt` 随 Release 附件发布）；版本单一入口（REL-01）：手动触发必须显式输入版本，非法 tag 在构建前失败，`-p:Version` 与 NSIS `/DVERSION` 同源，打包后断言一致性；CI-12：事件上下文与步骤输出经 `env:` 进入 pwsh、顶层 `contents: read` 且仅发布 job 提升 write、Action 钉提交 SHA、按 ref 的 concurrency 组串行化 |
| `.github/workflows/quality.yml` | 常规 push / PR 质量门禁（CI-04）：仓库卫生与文档检查无条件运行，代码变更（`scripts/detect-code-changes.ps1` 分类）时额外执行 Release `-warnaserror` 构建及 Architecture.Tests（CI-08）；产品测试与覆盖率由 coverage 工作流执行，UI 选择器回归在常规质量门禁执行（CI-09） |
| `.github/workflows/coverage.yml` | 覆盖率采集与 ratchet 门禁（Core / Worker / App / Windows 四层行与分支均强制，CI-10；见 [dev-spec](dev-spec.md#覆盖率基线)） |
| `.github/workflows/codeql.yml` | CodeQL（csharp）安全静态分析（CI-03）：定时 + PR + push main 触发，手动构建模式显式 `dotnet build`，告警进 Security 标签页分诊、不作 PR 门禁 |
| `.github/workflows/ui-smoke.yml` | 交互式 UI 冒烟的 CI / VM 触发通道（UI-03）：手动 + 每周定时，交互式 windows runner，不混入默认确定性门禁 |
| `.github/dependabot.yml` | Dependabot 依赖更新自动化（CI-03）：nuget（周更，minor / patch 分组）与 github-actions 两生态只提 PR，版本变更仍须显式评审（MAINT-01） |
| `global.json` | .NET SDK 基线（10.0.400 及配置的 roll-forward） |
| `Directory.Build.props` | 统一语言版本、Nullable、确定性构建和 x64 设置 |
| `Directory.Packages.props` | 中央 NuGet 包版本（MAINT-01）：新增包只在此登记 `PackageVersion`，csproj 的 `PackageReference` 只带 id；版本变更须经显式评审（Dependabot 只提 PR，CI-03） |
| `GameOptimizer.slnx` | 解决方案：4 个 src 工程 + 5 个测试工程（UiSmoke 不在内） |
| `scripts/coverage.ps1` | 覆盖率采集 + 分层并集 + ratchet 门禁的一条本地命令（TEST-05；基线与采集口径见 [dev-spec](dev-spec.md#覆盖率基线)） |
| `scripts/check-repo-hygiene.ps1` | 仓库卫生门禁：扫描 `git ls-files` 中被跟踪的构建产物 / 日志 / 发布目录（镜像 `.gitignore`） |
| `scripts/check-doc-links.ps1` | 文档门禁：相对链接与 `#锚点` 可解析、代码围栏配平、每文档一个 H1、标题层级不跳级，点查 README / 使用指南 / 故障排查的易漂移计数 / 已废止行为短语，并将 dev-spec 测试项目与 slnx、覆盖率表与 JSON 基线对账（扫描已跟踪 + 尚未新增的文档） |
| `scripts/ui-smoke.ps1` | 交互式 UI 冒烟启动器（UI-02 / UI-03，自提升）：缺 App / harness 时先构建，运行后还原用户的文本缩放 / 主题 / 高对比度，证据写入被忽略的 `artifacts/ui-smoke/`；`-ExpectDpiPercent` 断言非 100% 缩放会话 |
| `src/GameOptimizer.App/Assets/AppIcon.ico` | exe 文件图标 + 窗口图标（`AppWindow.SetIcon` 按绝对路径加载；经 `Link` `Content` 项发布到应用根目录） |

## 修改指引

改动功能前，定位对应的 Core 用例、接口、Windows 适配器、App / Worker 调用方及测试。不要把系统访问放进 ViewModel 或 XAML code-behind。涉及 WMI、IFEO、电源计划、迁移或卸载时，先阅读[Windows 系统集成](system-integration.md)，并按[测试与 VM 验收](testing-and-vm-acceptance.md)执行。用户可见行为写入 README 或[使用指南](使用指南.md)；技术文档加入[文档索引](README.md)。
