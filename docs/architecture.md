# 架构总览

> 状态：现行规范；项目职责、依赖方向与入口以源码和本文为准。

> 最后核对：2026-12-31（已对照源码复核项目职责、IFEO 写入路径与补偿、跨进程锁与 Worker 契约、结果信封约定；另按 `ToolsPage.xaml` / `ToolsPage.xaml.cs` 与 UI 冒烟页面清单复核“其他工具”四个子页的卡片归属）。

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
| `GameOptimizer.App` | `net10.0-windows10.0.19041.0`，`win-x64` | 非 MSIX（`WindowsPackageType=None`）、`WindowsAppSDKSelfContained` 自包含、清单 `requireAdministrator` 的 WinUI 3 应用；直接引用 WinUI 拆分包 `Microsoft.WindowsAppSDK.WinUI`（跳过元包连带 AI/ML 载荷）；组合根、NavigationView 外壳、页面和 ViewModel |
| `GameOptimizer.Worker` | `net10.0-windows10.0.19041.0`，`win-x64` | WMI 回调、旧版迁移、卸载清理、自检、状态快照导出 / 恢复 / 核对、只读 JSON CLI、一次性提升权限 Broker 命令（可选 IPC 切片；App 页面 IFEO 开关已统一走本机 `GamePriorityService`）和版本输出的无界面 WinExe |
| `GameOptimizer.Core.Tests` | `net10.0` | 不依赖系统状态的 Core 单元测试 |
| `GameOptimizer.Architecture.Tests` | `net10.0-windows10.0.19041.0` | IL 元数据与项目引用守卫，验证冻结依赖方向；常规质量门禁和发布前实际执行，不进产品覆盖率分层 |
| `GameOptimizer.App.Tests` | `net10.0-windows10.0.19041.0` | ViewModel 交互回归：内存假件驱动真实 Core 用例装配页面 ViewModel，不实例化 XAML、不触碰系统 |
| `GameOptimizer.Windows.Tests` | `net10.0-windows10.0.19041.0` | 适配器解析、受控文件系统 / 自建进程测试，以及按环境门控的只读与写入系统集成检查 |
| `GameOptimizer.Worker.Tests` | `net10.0-windows10.0.19041.0` | Worker 命令路由与退出码矩阵的确定性回归：假接缝注入真实 `CommandRouter`，不触碰系统状态 |
| `GameOptimizer.UiSmoke` | `net10.0-windows10.0.19041.0` | 交互式 UI 自动化冒烟（FlaUI / UIA3）：驱动真实 WinUI 窗口做七页导航、窄窗 / 200% 文本缩放 / 高对比度与可访问性断言；独立运行，不在 `GameOptimizer.slnx` 或确定性计数内；`ui-smoke.yml` 周期 / 手动运行，发布工作流按变更范围选择并阻断失败 |

App 引用 Core 和 Windows；Worker 也引用 Core 和 Windows；Windows 引用 Core。五个确定性测试项目引用被测项目，其中 Architecture 跨产品程序集验证依赖约束，这些项目引用位于 `GameOptimizer.slnx` 和各自的 `.csproj` 中；交互式 UI 冒烟项目独立于解决方案，经 `pwsh scripts/ui-smoke.ps1` 启动。

## App 组合根与导航

`src/GameOptimizer.App/App.xaml.cs` 是组合根。注册本体按层拆分在 `Composition/AppComposition.cs`（`AddWindows` / `AddCore` / `AddAppServices` / `AddViewModels` / `AddPages` 五个扩展方法），`BuildServices` 编排数据目录供应（先于容器）、分域注册、日志工厂与启动日志；解析结果由 App.Tests 的容器可解析性测试（临时数据目录 + NullLogger，全注册逐项真解析 + 页面描述符断言）锁定。七个导航页面为：

| 页面 | 主要职责 |
| --- | --- |
| 状态总览 | 系统状态只读、策略偏好可写：六张状态卡（反作弊进程自动优化、游戏进程 CPU 相关性、游戏启动自动激活电源计划、游戏专用电源计划、供电状态、处理器拓扑能力），另有外部订阅处理方式、健康提醒、亲和性策略、进程调度提示、最近一次游戏优先级自动修复、回调心跳与配置来源 |
| 自动优化 | 反作弊 / 游戏 WMI 订阅、游戏退出还原订阅（默认关）、游戏启动自动激活订阅（默认关）、电源计划、即时操作、一键启用与撤销；场景配置档（把游戏列表与五个开关保存为命名档案，一键在"游戏 / 日常"之间切换，切换前自动保存"上一档"）；两条进程调度提示开关与游戏优先级自动修复（IFEO 漂移自愈）开关是机器级偏好，不随配置档切换 |
| 优化事件 | 只读呈现 Worker 回调写进机器级事件记录的最近结局（时间 / 操作 / 目标 / PID / 结局），按"一次游戏启动"的时间窗近似会话以卡片呈现（含目标与结局汇总），可按“隐藏进程 ID”开关隐藏进程号；支持详情展开与筛选，并支持把当前已读尾部导出为 Markdown / CSV；系统状态只读，导出只写用户自选文件 |
| 游戏优先级 | 按进程配置 IFEO CPU / I/O 优先级并显示写入状态（启用、禁用、批量统一在已提升 App 内经 `GamePriorityService` 写入，不拉起二次 UAC Broker）；列表条目可手工新增 / 编辑 / 删除，可从内置预设库（`GamePresetCatalog`）勾选批量添加（预设只写 `games.json`，不启用订阅），也可导出 / 导入与 `games.json` 同 schema 的配置文件（先预览、确认后才写盘，导入前备份原配置）；编辑对话框可为单个游戏设置可选安装目录约束、`ScenarioProfileId` 自动场景配置档与三项每游戏策略覆盖（默认跟随全局）；列表上方的"运行中进程核对"区（默认折叠）读取运行中游戏 / 反作弊进程的实时优先级、主组亲和性、内存优先级与电源节流，与运行时优化期望逐项对照，只读、不轮询、走页面忙碌门控 |
| 其他工具 | 分四个子页。检查页——兼容性与诊断知识库（消费同一份只读诊断事实，按版本化内置条目给出 Supported / Conditional / Unsupported / Unknown 结论，预览与脱敏导出共用文本，不联网、不上传、不写系统）；只读系统体检卡片（游戏模式 / Game Bar 后台录制 / HAGS / VBS 内存完整性 / 待重启更新 / Defender 状态与排除项 / 同名电源方案冲突 / 混合拓扑，零写入无修复按钮）；部署体检（只读检查 Worker 与安装布局 / 数据目录 ACL / 四条订阅完整性 / Defender 状态，可选自检演练使用临时订阅并自动清理）。报告页——脱敏支持包（只读聚合诊断、配置摘要、日志 / 事件尾部，统一脱敏，预览与最终 UTF-8 无 BOM 文件逐字一致，取消 / 失败零写入）；一键自检诊断报告（只读聚合系统能力 / 供电状态与核心拓扑、反作弊 / 游戏亲和性两条创建事件订阅与游戏退出还原 / 游戏启动激活两条 opt-in 订阅——四条订阅——的三要素与内容归属、IFEO 备份与归属、电源计划（含 AC / DC 矩阵摘要）、Worker 可达性与数据目录 ACL，生成可复制文本；另可保存为 UTF-8 无 BOM 文本文件（位置自选、取消零写入）或打开预填标题 / 正文的 GitHub 反馈页（仅跳转浏览器，用户在浏览器内确认后才提交），“隐藏敏感信息”开关隐藏用户名与路径且导出 / 预填与页面所见一致）。恢复页——WMI / Worker 恢复中心（只读检查四条订阅三要素、staging / 悬空 binding 和 Worker 回调尾部；确认后暂停或按当前配置重建，复用既有 WMI 事务与全局系统锁，动作后复检）；健康中心 / 一键修复（诊断 → 修复计划 → 逐项确认 → 执行 → 自动复检，只复用既有收敛路径，不自动执行；覆盖全部四条订阅，opt-in 订阅"未开启 + Absent"是正常态、不出修复项）；状态快照卡片（创建 / 列表 / 详情 / 核对 / dry-run 预览 / 二次确认恢复 / 两阶段删除，只经 Core 快照库门面，不调用 Worker 进程）；配置急救与备份管理卡片（列出 `games.json` 的写前备份、只读差异预览、经配置写入工作单元两阶段恢复、删除与按原因保留，只删备份不碰现网配置）。清理页——清理英雄联盟 Cross 缓存。 |
| 日志 | 查看 `gui.log` 或 `worker.log`，打开日志目录；级别 / 关键字过滤为已读尾部上的纯客户端重画（Core 纯函数 `LogLineFilter`，级别判定取行头第二个中括号段，异常堆栈等延续行随其头部行保留或丢弃，不裁 ERROR 行的堆栈；关键字整行大小写不敏感；"复制筛选结果"只搬运已渲染文本，诊断报告卡片的"复制报告"同型） |
| 关于 | 版本、项目、许可证和产品信息；只读检查 GitHub Releases 上的最新版本号（手动按钮 + 默认关的启动时一次检查，检查全程异步、可随时取消并区分超时），可打开发布页；点击“下载并安装”即视为用户确认并开始下载 Setup、SHA256SUMS.txt 和 SBOM（无二次确认对话框），在唯一临时目录校验 SHA-256、Authenticode 签名和时间戳，校验成功才启动安装器；未签名或签名无效会被拒绝安装，失败 / 取消清理临时文件并保留当前版本；About 与共享呈现文本通过 App 资源键生成，中文为中性资源，英文按 UI culture 选择，缺失资源回退到中文再回退键名 |

页面和 ViewModel 不包含注册表、WMI、`powercfg` 或进程控制代码。XAML 事件处理器只把控件事件交给 ViewModel；系统行为由用例和适配器接口负责。优化事件页对系统状态只读：它读取 `IOptimizationEventLog`（格式与文件读写在 `GameOptimizer.Core.Events`，与 `JsonGameSettingsStore` 同一形态），页面没有任何写系统状态的入口；唯一的写动作是把当前已读尾部导出到用户自选文件。

各页面对异步系统操作使用忙碌门控，并在 UI 线程外运行。门控样板（忙碌拒绝、在途登记、异常折算成用户提示、命令可用性刷新）只有一份实现 `ExclusiveOperationRunner`，`IsBusy` 与提示文本仍是各 ViewModel 的观察属性，因此 XAML 绑定不变；自动优化页的档位区块（`ScenarioProfileViewModel`）复用页面的同一个执行器，档位切换与开关 / 一键全开因此互斥（区块状态与命令独立为 `ScenarioProfileViewModel`）；两页共用的呈现文本（WMI 三要素详情、设置来源汇总、批量失败摘要）集中在 `ViewModels/ViewModelText.cs`。开关从真实系统状态回填：查询结果与控件不一致时抑制变更并以强制 INPC 通知复位控件，程序化回填绝不计为用户编辑。操作期间 `UiBusyTracker` 阻止关闭窗口中断系统写入，操作结束后允许关闭；状态页的只读刷新不登记在途。

## 主要运行流程

### 交互式启动

1. `App.OnLaunched` 先取得单实例互斥量 `Global\GameOptimizer.App`：已有实例则提示并退出，互斥量不可用则记录警告后继续。
2. 创建 DI 容器并供应 ProgramData 路径；DI 容器（含其日志工厂）在主窗口关闭时释放。
3. 在显示窗口前尝试一次性导入旧用户配置。
4. 解析并激活 `MainWindow`。
5. 后台执行旧 WMI 迁移，并按最终配置核对已启用的订阅：每次启动都执行，一致时只读跳过，WQL 或回调命令行漂移时才幂等重建。这一步在后台任务开跑前就登记为**在途工作**（`UiBusyTracker`），因此启动后立刻关窗会被延迟到维护结束，不会把 WMI 替换截断在中间。
6. 窗口激活后按机器级偏好发起一次更新检查（默认关）：组合根 fire-and-forget 调用"关于"页 ViewModel，每进程最多一次、不登记在途，网络失败 / 超时 / 取消只更新关于页文案，不阻塞启动或关窗。检查全链路异步：ViewModel 直接等待 `UpdateCheckService.CheckAsync`，不再用 `Task.Run` 包裹同步调用；页面可取消在途请求，延迟到关窗时检查也不会拖住窗口。
7. 进程存续期间发生的 UI 线程未处理异常由全局处理器按 `UnhandledExceptionPolicy` 分诊：主窗口尚未创建（启动期）沿用可见 MessageBox + 退出码 `1`；用户取消是唯一的"已知可恢复"类型，只记 Warning 并继续；其余未知异常弹系统模态错误对话框，用户可选"退出并重启"（以当前可执行文件启动新实例）或"重新加载当前页"（页面从 `ContentFrame` 摘下再挂回，复用组合根单例）。同一签名在 1 分钟窗口内出现 3 次后只提供退出；页面自己的预期失败仍由 `ExclusiveOperationRunner` / `TrackedBackgroundWork` 折算，不上移到全局处理器。

升级时 NSIS 还会在删除旧入口文件前调用 `Worker.exe migrate-wmi`。安装期迁移与 App 首次启动顺序都属于当前实现的一部分；其与迁移契约的关系见[数据与迁移 · WMI 迁移与升级顺序](data-and-migrations.md#wmi-迁移与升级顺序)。迁移器清理散落旧订阅时保留迁移失败的稳定命名订阅（见[系统集成](system-integration.md#升级与卸载的系统影响)）。

卸载入口 `$INSTDIR\Uninstall.exe` 是 `src/Installer/GameOptimizer.UninstallLauncher.nsi` 编译出的启动器：它原样转发参数，把 `UninstallCore.exe`（`WriteUninstaller` 产出的真正卸载逻辑）复制到插件临时目录 `$PLUGINSDIR` 后带 `_?=$EXEDIR` 以单进程模式运行，把卸载退出码传播给调用方。卸载核心先完成 Worker 系统状态清理，再通过安装目录外的 `%ProgramData%\GameOptimizer\install-manifest.json` 逐项校验并删除登记文件；外来文件保留，清单失败返回 `6` 并保留安装入口。启动器退出后只删除自身文件并尝试移除空目录。构建链先编译卸载启动器，再生成安装清单，最后打包主安装器（`scripts/build-winui.ps1` 与 `build-release.yml` 共用这一发布契约）。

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
  Worker->>Events: 逐目标结局追加为结构化事件
```

回调不要求 GUI 常驻，也不依赖交互式用户会话。Worker 不是面向用户的快捷方式或启动项。游戏退出还原与游戏启动自动激活走同一链路：前者事件源为 `__InstanceDeletionEvent`、固定命令为 `restore-power-plan`，后者为 `__InstanceCreationEvent` / `activate-power-plan`，两条订阅都默认关闭、相互独立。命令契约与对象所有权见[Windows 系统集成](system-integration.md)。事件记录的字段与轮转口径见[数据与迁移](data-and-migrations.md)；"优化事件"页只读呈现它，回调本身仍是无人值守的。

## Core 用例与设计模式

- **端口与适配器**：Core 定义 `IProcessController`、`IWmiSubscriptionManager`、`IPowerPlanAdapter`、`IGameDataLocations`、`IReleaseFeed`、`IUpdateCheckPreferences` 等接口；Windows 项目提供实现（更新检查的 HTTP 适配器同样在 Windows 层，App 只做组合根）。
- **用例服务**：配置 CRUD、配置导出 / 导入、IFEO 优先级、运行时优化、运行态生效核对、订阅管理 / 刷新、状态查询、电源计划、游戏退出还原、场景配置档、缓存清理、卸载清理、只读诊断聚合与诊断报告文件导出、兼容性报告映射、健康修复、状态快照与 GUI 快照库门面、配置备份清单 / 预览 / 恢复 / 保留、只读更新检查、只读硬件能力查询和只读系统体检归类（探针只报事实、Core 归类）各自封装为服务。GUI 快照库只编排既有快照服务与文件库，配置备份服务只做 `%ProgramData%` 内文件操作且恢复走既有写入单元，运行态核对只读取进程事实且以运行时优化的同一套期望口径折算，兼容性报告只读消费诊断结果，都不新增写入或恢复语义。
- **配置写入工作单元单点**：`JsonGameSettingsStore.Save` 是所有 `games.json` 写入的唯一次临界区——同目录 `games.json.lock` 跨进程串行（有界等待，等不到即失败）、锁内写前备份（失败取消写回）、进程 ID + GUID 唯一临时文件、原子替换（仅共享 / 锁定冲突有界重试）与自有临时文件清理；锁从不与 WMI 的 `SystemState` 嵌套持有。导入 / 配置档切换 / 快照恢复不再各自复制备份，备份与写回之间不存在可插入的其他写者。
- **配置档是薄层而非第三条写路径**：`ScenarioProfileService` 只做"捕获当前 → 按档案顺序调用既有入口"（配置写入工作单元（含锁内写前备份）、四条订阅的 `Enable` / `Disable`、电源计划的 `CreateOrUpdate` / `Remove`），不新增写语义；准备阶段任一失败即零系统写入，开始后各步互不阻断并把失败如实计入逐步骤结局（半切换可幂等重试），不做静默回滚。并发切换由 `profiles.json.switch.lock` 串行，`profiles.json.lock` 仅覆盖短读改写且支持 `expectedRevision` CAS / `UpdateCatalog` 锁内合并；`SwitchTo` 完成时只补丁活动档 / 待定档标记。重试必须显式传 `ScenarioProfileSwitchOptions.IsRetry = true` 才沿用首次 `previous` 槽，普通切换按现网重拍 `previous`。
- **带补偿的编排**：`OneClickOptimizationService` 顺序执行步骤，区分成功 / 跳过 / 失败，在步骤间响应取消，并只撤销本次实际改变过状态的步骤；IFEO 步骤先逐条读取现网事实并按目标值归类，一键前已是本工具目标值（Owned）或读取失败的条目不进撤销集，撤销只恢复本次真正改变的游戏子集。IFEO 写入失败若带 `IfeoCompensation.IncompleteMarker`（适配器自动回滚未验证完成），不再视作"未改现网"：立即按写前快照 `RemoveSingle` 补偿（一键前非 Owned）或 `SetSingle` 收敛重试，补偿失败项保留进撤销计划并在步骤详情报告。App 侧跨 ViewModel 系统写入另由单例 `SystemWriteCoordinator`（`ExclusiveOperationRunner(isSystemWrite: true)` + AsyncLocal 同流重入）串行，只读刷新不经过该门，且不替代底层跨进程 `ISystemStateLock`。
- **单操作结果信封约定**：Core 用例的返回值是结果信封（而非向调用方抛异常）；**后续新增结果类型**的强制口径是两要素 + 结构化警告——`Succeeded` 与 `Error` 两要素（成功时 `Error` 恰为 null，失败时非空、失败原因唯一入口），成功摘要放 `Message`；"未阻断成功的降级事实"以 `IReadOnlyList<string> Warnings` 列表结构化携带（默认空、永不为 null、不翻转 `Succeeded`），呈现形态二选一并写进类型的 XML 注释：**并入式**（如 `PowerPlanOperationResult`、`GameScenarioAutomationResult`——警告同时并入 `Message` / `Error` 文本，只读展示文本的调用方不会漏看，列表仍供逐条核对）或**列表式**（如 `GameExitPowerPlanResult`——警告只进列表，由 UI / Worker 各自渲染）。"跳过"是结局枚举的独立值而非失败（与统一操作状态投影的 `Skipped` 同口径），构造收敛在 `Ok` / `Fail` 工厂。**已文档化的存量显式例外**：`ScenarioProfileSwitchResult` 采用三态契约——完整成功（`Succeeded=true`）/ 前置失败（`Error != null`，系统未按档案改动）/ **半切换**（`Error == null && HasFailures`，`IsPartialSwitch = true`，刻意保留 `Error` 为 null 以便自动场景与 UI 区分"可复用恢复槽重试"与"清临时状态即可"）；`ResultEnvelopeConventionTests` 同时钉住 `Ok`、`Fail`、CAS `Conflict` 与该三态契约。其余存量信封不批量迁移（避免无谓 churn 与文案风险）；Core.Tests 的 `ResultEnvelopeAssertions` 以反射断言两要素与警告列表不变量，供新类型的直接用例挑用对应重载。
- **统一操作状态投影**：`OperationOutcome` 根据现有结构化结局映射为 `Succeeded`、`Degraded`、`Failed`、`Unavailable` 或 `Skipped`，不替代旧的 `Succeeded`、`Error`、`Warnings`、子结局和退出码。批量部分失败、查询 / 补偿无法确认、电源设置或 staging 清理警告、零写入跳过分别保留其类别；Worker JSON 信封新增稳定 `outcomeStatus`，Worker / App 日志记录该状态，安装清单脚本输出相同状态并由 NSIS 按操作类型校验。
- **WMI 结果码迁移（首批）**：WMI 操作、订阅启用 / 刷新、恢复中心和健康修复结果同时携带稳定的 `ReasonCode` / `OutcomeCode` 枚举；App 的 `WmiSubscriptionFailureText` 负责中文映射，日志 / 诊断按代码和 `WmiSubscriptionRestoreOutcome` 判定，不解析 `Error` / `Message`。旧文本和既有恢复结局继续保留，其他 Core 结果按消费风险分批迁移。
- **按所有权还原**：IFEO 首次写入前保存快照；WMI 按本工具标识与对象引用精确删除。
- **进程目标准入单点**：`ProcessTargetPolicy` 定义受保护系统进程（12 个）、进程名形状与拒绝原因；旧配置导入、全部配置变更入口（新增 / 编辑 / 反作弊新增 / 批量添加 / 配置导入 / 快照恢复 / 配置档切换）与运行时目标生成 / IFEO 写入 / 回调共用同一判定，手工编辑 `games.json` 也不能绕过。策略只做进程名准入，不做路径识别或签名校验。
- **绑定查询单点**：`__FilterToConsumerBinding` 的枚举、`__RELPATH` 后缀精确匹配与删除收敛在 Windows 适配器的 `WmiSubscriptionBindings`，检查器 / 旧订阅适配器 / 事务清理共用；原始 Store 不再反向调用编排层，依赖方向固定为"编排 → 原始操作面"。
- **幂等协调**：订阅按完整度核对、电源计划按固定 GUID 认领（显示名只用于创建 / 改回标准名称 / 同名冲突提示），避免无控制地重复创建；电源计划创建失败会删除本次复制出的方案。
- **结构化状态与故障隔离**：Inspector 将状态输入 `OptimizerStatusService`；单个检查器失败不应抹掉其他区块的结果。健康提醒判定与状态查询合并为同一次编排——订阅状态本就是查询产物，额外补一次只读 ACL 检查与 Worker 回调期望值，`HealthAttentionStatus` 随状态返回（条件与健康修复计划同向：订阅 Partial / 内容漂移、ACL 漂移；查询失败与配置不可用折算为不可用、不出卡；空列表"应禁用"不在提醒面——启动核对自动收敛）。请求心跳时同一次编排额外做一次有界事件尾读（偏好关闭 / 配置不可用时零读取），以"订阅齐全 + 目标非空"确定应有回调的四条命令；长期未触发 / 回调过但从未成功追加健康提醒主题，心跳不可用本身不使健康判定失效（观测面，原因在心跳卡）。
- **回调心跳与生效时延**：`OptimizationHeartbeat.Summarize` 是纯函数（不读文件、不写盘），对已读尾部按命令给出最近成功 / 最近事件 / 计数与 `Normal / Stale / NeverSucceeded / NotExpected`；状态页心跳卡与开关走 `IHeartbeatPreferences`（`HKLM\...\Heartbeat`，默认开、阈值 7 天，关 = 零事件记录读取）。事件 v2 的 `explanation.startupToActionMs` 由运行时优化用例在成功动作上计算（`RunningProcess.StartTime` 可选，读不到如实缺席；0–30 天校验），随既有事件批次进入 Worker 记录，事件详情与会话导出透出；它是"进程启动 → 动作写入"的观测值，不是游戏时长或性能收益。
- **电源策略分段与只读硬件能力**：游戏电源计划的 12 项设置由 Core 的 `GamePowerPlanSettings` 持有 AC / DC 两列——AC 保持性能优先值，DC 把 10 项降级为 Windows Balanced 的电池默认值，最大处理器状态与异类线程调度策略两列相同（前者防止模板把上限压到 99%，后者因混合架构语义未验证）。Windows 适配器无条件写入两列，由系统按供电状态选择；写入端不按当前供电状态分支，未知供电不会漏写。新增 `ISystemHardwareInspector`（供电状态 / 电池事实 / 物理与逻辑核心 / EfficiencyClass / 处理器组 / 当前进程相关性）：默认策略下拓扑只进入状态页、诊断报告与 Worker `selfcheck` 的呈现链路，优化路径不查询拓扑、不参与选核；显式选用混合架构感知后，同一探针按逐核心 `GROUP_AFFINITY` 事实参与游戏 / 反作弊选核。查询失败显示未知、绝不猜成交流电或非混合架构；CCD 无公开接口，明示未知。Standard 默认路径不查询拓扑，反作弊末核绑定 >64 保守拒绝、游戏清 bit 0 保持不变；混合感知的组感知路径本身支持多组与 >64（但状态页全局选择器在 >64 时禁用选择，详见系统集成文档）。
- **只读外发检查**：`UpdateCheckService.CheckAsync` 只消费 `IReleaseFeed` 的结构化结果（新版本 / 无更新 / 网络失败 / 超时 / 响应不可解析 / 调用方取消），不抛异常、不下载、不改系统状态；端口与用例都是异步签名并接收 `CancellationToken`，预先取消不再发起查询。适配器对公开 Releases 列表发一次 GET（10 秒上限以可链接令牌实现、系统代理、无认证 / Cookie / 机器标识），按共享的 `ReleaseVersion.TryParseTag` 选最高 `vX.Y.Z`、跳过草稿 / 预发布并丢弃非 `github.com` 的发布 URL；调用方取消与截止超时分别折算为 `Canceled` / `Timeout`，`HttpClient` 自身无限超时并负责释放 handler，生产路径没有同步等待异步。启动检查偏好经 `IUpdateCheckPreferences` 存为机器级应用设置（`HKLM\SOFTWARE\GameOptimizer\UpdateCheck`，默认关），与 IFEO / WMI / 电源计划等系统调度状态相互独立。
- **读侧纯函数聚合**：优化事件页不解析记录里的自由文本，也不新增写入面；消费侧的会话分组是 `OptimizationEventSessions` 的纯函数（时间窗切段 + 会话内目标聚类），规则版本化，界面把"约 N 分钟"与版本一起标注；会话卡片摘要呈现覆盖时长（`CoverageDuration` = 首末事件时间差的只读派生事实，分组排序保证非负；分钟数向下取整、单事件会话不显示——"回调覆盖窗口"而非精确游玩时长，"不做精确会话跟踪"边界延伸）。分组只作用于已读尾部，不回填历史，也不推断"游戏结束"语义。
- **优化记录统计卡**：事件页顶部的统计卡消费 `OptimizationEventStatistics.Summarize` 的只读聚合（近 7 / 30 天按回调命令分列 + 最近一次会话），与下方会话卡片同源（同一批已读尾部）；聚合在读取的 `Task.Run` 内执行，统计行只含计数与命令名（PID、目标明细与覆盖时长保留在会话卡片层）。首次成功读取后出现；读取失败不出现（失败折算留在页头消息，"读不到"不伪装成"没有事件"，同口径）。
- **会话摘要与会话报告导出**：`OptimizationEventSessions.Summarize` 对单个会话做纯函数聚合（结局计数、枚举失败单列、非空目标数、不同非零 PID 的"涉及进程数"、回调整体行数），不改分组规则（版本仍为 1）；可选扩展提供稳定原因、策略、动作耗时与独立调用关联；历史记录不猜测原因。会话卡片摘要行与导出文件同源同折算。"导出 Markdown / CSV"把当前已读尾部按会话写成用户自选文件（Markdown 与诊断报告同一编码口径 UTF-8 无 BOM，CSV 带 BOM——表格软件双击打开不乱码；会话按时间先后、会话内事件旧→新），写入经 `SessionReportExporter` → 共享原子写入单元，PID 脱敏跟随页面开关；尚无事件记录不落盘；零系统写入；导出跟随筛选并包含详情列。
- **新会话通知**：opt-in（默认关，`HKLM\SOFTWARE\GameOptimizer\EventNotification`，读取失败按关折算 = 零监视）。形态为 App 内通知条（主窗口置顶 InfoBar，产品决定 —— 系统 toast 不采用：unpackaged 应用通知需要应用身份（AUMID）注册，与任务"零系统写入"验收面冲突，且身份未注册时 toast 静默不达）。`EventNotificationWatcher`（App 层）监视 `optimize-events.jsonl` 变更，防抖合并后复用 `IOptimizationEventLog` 尾读 + `OptimizationEventSessions` 分组 + `OptimizationEventNotificationTracker` 水位线检测（纯 Core 状态机，身份 = 会话 StartedAt；基线尾读只抬高水位线不通知；同一会话追加不重复提醒；轮转 / 截断后旧会话不重放）；通知文案 `OptimizationEventNotification.DescribeSessions` 只含"操作 / 结果"粒度（命令名映射自此单源，事件页逐条呈现委托至此），不含 PID 与目标名。监视器不注册 `UiBusyTracker`（已有先例），检测回调经 `DispatcherQueue` 调度 UI；读取失败本轮无通知并留痕，监视器 Error 时停止监视（通知静默停用）。Worker、WMI 订阅与事件记录格式零改动，零第三写语义。
- **并发与生命周期**：单实例互斥量挡住第二个 App；跨进程机器级写入锁（Core 定义 `ISystemStateLock`，Windows 提供命名互斥量实现）串行化多步的 WMI 订阅写入，锁顺序固定为"进程内门闩 → 全局锁"；启动维护登记在 `UiBusyTracker` 里参与"关闭延迟"；日志与事件记录经 `ReliableFileAppender` 用同目录 `<日志>.lock` 独占句柄做跨进程串行；`games.json` 写入用同目录 `games.json.lock` 的独占句柄串行（有界等待、不与上述全局锁嵌套）。拿不到锁时一律如实失败、绝不无锁写入；被强杀的进程不在此保护内，由 WMI 事务的快照恢复与下次启动的核对收敛。

## 数据与系统边界

- 机器配置与日志位于 `%ProgramData%\GameOptimizer`；`ProgramDataLocations` 为 App 和 Worker 提供一致路径。
- `games.json` 的所有写入经配置写入工作单元：同目录 `games.json.lock` 是跨进程串行点，唯一临时文件与写前备份都在锁内完成（行为细节见[数据与迁移 · 读取、写入和备份行为](data-and-migrations.md#读取写入和备份行为)）。
- 两个机器级日志文件（`logs\gui.log`、`logs\worker.log`）与 `logs\optimize-events.jsonl` 的追加都经同一实现 `ReliableFileAppender`：进程内按路径门闩 → 同目录 `<日志>.lock` 跨进程独占句柄（有界等待约 500 ms）→ 锁内完成大小检查、轮转与整批追加（写句柄 `FileShare.Read`、仅共享 / 锁定冲突有界重试 20 × 25 ms，从不抛出）。锁文件与追加重试细节单点维护在[数据与迁移 · 数据位置与所有权](data-and-migrations.md#数据位置与所有权)；写失败计数在下一次成功写入时以 `[WARN]` 行可见（Worker `selfcheck` 另以 `selfcheck[日志写入]` 分节呈现）。
- 优化事件记录（`logs\optimize-events.jsonl`）由 Worker 回调及 opt-in App IFEO 自愈追加、"优化事件"页只读；格式与文件读写在 `GameOptimizer.Core.Events`（与 `games.json` 的 `JsonGameSettingsStore` 同一形态：Core 拥有格式，路径来自 `IGameDataLocations`）。
- App 与 Worker 共享同一配置；Worker 不依赖交互用户配置文件。
- 系统写入范围为 IFEO `PerfOptions`、WMI 永久订阅、进程调度 / 亲和性和电源计划；另有 `HKLM\SOFTWARE\GameOptimizer` 下的机器级应用偏好键（`UpdateCheck`、`AffinityPolicy`、`SubscriptionPolicy`、`HealthReminder`、`EventNotification`、`ProcessSchedulingPolicy`、`IfeoDriftRepair`、`DeploymentWizard`、`Heartbeat` 及电源计划原方案记录）与 `RulePackage` 规则包信任锚，卸载随 `HKLM\SOFTWARE\GameOptimizer` 整键删除（各键含义清单见[系统集成](system-integration.md#安装器与卸载器的门禁定案)）。
- 产品不读写游戏内存。Cross 缓存清理是用户主动发起、受目标路径校验保护的文件操作：目标必须是英雄联盟安装目录（含 `LeagueClient.exe` 或 `Game\League of Legends.exe`）下的真实 `Cross` 目录，删除前只预览目标 / 条目数 / 大小，确认后才删除，链接（reparse point）不跟随也不删除；不得扩大为游戏安装目录或配置目录清理。
- 卸载用例清理本工具订阅（四条）、还原本工具拥有的 IFEO 值、删除本工具电源计划，并复核四条订阅确实已移除（残留或查不清即失败，安装器据此保留 Worker）；系统清理成功后安装清单只删除登记文件，外来内容保留；配置和日志由安装器按用户选择保留或删除。

## 入口与关键配置

逐符号清单不再复制到本文。源码、项目文件和测试是唯一可执行事实来源。需要追踪入口时，使用代码图谱并从这些稳定边界开始：GameOptimizer.slnx 与各 .csproj 定义项目图，src/GameOptimizer.App/App.xaml.cs 是交互式组合根，src/GameOptimizer.Worker/Program.cs 是无界面入口，GameOptimizer.Architecture.Tests 证明依赖方向，GameOptimizer.Worker.Tests 证明命令契约。

系统行为的稳定标识、文件格式和验收矩阵分别由 [Windows 系统集成](system-integration.md)、[数据与迁移](data-and-migrations.md) 和 [测试与 VM 验收](testing-and-vm-acceptance.md) 维护。新增类型或入口时只改源码、测试和对应的事实来源，不在此处追加源码清单。

## 修改指引

通用工作流见 [AGENTS.md](../AGENTS.md) 与 [CONTRIBUTING.md](../CONTRIBUTING.md)。架构层面的修改约束是：不要把系统访问放进 ViewModel 或 XAML code-behind；涉及 WMI、IFEO、电源计划、迁移或卸载时先阅读[Windows 系统集成](system-integration.md)，并按[测试与 VM 验收](testing-and-vm-acceptance.md)验收；文档更新归属见[文档导航](README.md)与[开发规格](dev-spec.md#文档事实来源)。
