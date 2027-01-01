# 架构总览

> 状态：现行架构摘要；具体项目职责、依赖方向与入口以项目文件、源码和测试为准。

> 最后核对：2027-01-01（源码和结构测试承担项目边界；本文保留启动、回调和系统恢复流程）。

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

## App 组合根与导航

`src/GameOptimizer.App/App.xaml.cs` 是交互组合根，App 和 Worker 在各自组合根中把 Core 用例连接到适配器。项目引用、目标框架和平台由解决方案及项目文件定义，依赖边界由 Architecture.Tests 验证。导航与页面任务见 [README](../README.md#界面和运行方式)，交互选择见 [DESIGN.md](../DESIGN.md)。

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

Core 拥有领域判断和系统端口，平台项目实现操作。跨进程启动与恢复顺序由本页和系统集成文档记录，细节行为以结果类型和测试为准。

## 交互状态机索引

应用中的交互状态由其 ViewModel、页面协调器或 Core 结果类型单独持有。命令可用性必须从该状态推导，视图代码不另存确认副本。异步操作在提交结果前验证其请求仍然有效，系统写入仍经过既有 Core 用例和写入协调器。

| 状态拥有者 | 主要转换 | 验证入口 |
| --- | --- | --- |
| `ExclusiveOperationRunner` 与 `SystemWriteCoordinator` | 空闲 → 获取页面门控 → 执行 → 完成或结构化失败 → 释放。跨 ViewModel 的系统写入再由协调器串行化。 | App.Tests 中各 ViewModel 的 busy、异常与并发测试 |
| `AutoOptimizeViewModel` 与 `BackfillGuard` | 状态未知 → 读取真实状态 → 可操作或配置门禁拒绝。程序回填不触发用户写入；门禁拒绝同步收紧写入命令。 | `AutoOptimizeViewModelTests`、`AuditUiRegressionTests` |
| `StatusViewModel` | 加载真实运行状态 → 显示已知/未知结果 → 按忙碌门控执行用户切换。偏好写入失败后读取已保存值并回填控件。 | `StatusViewModelTests`、`AuditUiRegressionTests` |
| `SnapshotPanelViewModel` 与 `BackupPanelViewModel` | 选择 → 预览或登记删除/清理 → 确认 → 消费确认。每个面板只保留一个待确认动作，刷新、换选项或换目标会使旧动作失效；快照详情与核对结果只提交到仍选中的项目。快照恢复凭据固定预览时的内容版本。 | `SnapshotPanelViewModelTests`、`BackupPanelViewModelTests`、`StateSnapshotServiceTests`、`SettingsBackupServiceTests` |
| `ToolsViewModel` 的 Cross 清理 | 探测 → 预览 → 确认 → 重新解析并校验后删除。路径编辑或更新的探测请求使旧结果失效，确认时还校验当前目标仍与预览目标相同。 | `ToolsViewModelTests`、`CrossCacheServiceTests` |
| `AutoOptimizeViewModel` 的基线恢复 | 预览 → 确认或取消。确认关联到快照内容版本，基线内容或路径变化时零写入并要求重新预览。 | `AutoOptimizeBaselineRestoreTests`、`StateSnapshotServiceTests` |
| `OneClickOptimizationService` 与 `AutoOptimizeViewModel` | 等待 → 逐步执行、跳过或失败 → 汇总 → 可撤销。取消在当前步骤结束后生效，汇总分别呈现成功、跳过、失败和实际取消；配置门禁拒绝保留先前可撤销计划。 | `AutoOptimizeViewModelTests`、`AutoOptimizeBaselineRestoreTests`、`OneClickOptimizationServiceTests` |
| `AboutViewModel` | 未检查 → 检查中 → 最新/有新版本/失败，或进入安装中再结束。启动检查每进程最多一次。检查与安装互斥，只有明确发现新版本才开放安装，最新版本仍可打开发布页。 | `AboutViewModelTests`、`AuditUiRegressionTests` |
| `ScenarioProfileViewModel` 与场景档案用例 | 选档 → 切换 → 完成，或保留半切换结果并进入显式重试/恢复路径。档案文件中的活动、待完成和前一配置状态由 Core CAS 写入维护。 | `ScenarioProfileViewModelTests`、场景档案 Core 测试 |
| `EventsViewModel`、`RuntimeVerificationPanelViewModel` 与 `GamePriorityViewModel` | 页面从只读查询进入加载/结果状态，选中项、筛选和忙碌门控决定可执行命令。结果以对应数据模型与状态文本呈现。 | `EventsViewModelTests`、`RuntimeVerificationPanelViewModelTests`、`GamePriorityViewModelTests` |
| 工具页诊断、体检、恢复与部署面板 | 只读检查 → 生成计划/预览 → 用户选择并确认 → 执行及复检，或保留失败结果供重新检查。支持包预览文本就是保存时使用的内容。 | `ToolsViewModelHealthRepairTests`、`ToolsViewModelDeploymentTests`、`RecoveryPanelViewModelTests`、`ToolsViewModelExportTests` |
| `LogViewModel` 与页面后台工作 | 读取请求递增序号，只有最新读取可提交内容或错误。启动维护任务登记在途，关窗等待任务完成后释放容器。 | `LogViewModelTests`、`TrackedBackgroundWorkTests`、启动与关窗回归测试 |

修改这些流程时，应继续让一个模块持有待确认目标和请求有效性。UI 绑定的可见性、按钮状态和进度应从同一状态源派生。新增状态分支需要在对应 ViewModel/Core 测试中覆盖取消、过期结果、失败以及零写入路径。

## 数据与系统边界

- App 和 Worker 共用 `%ProgramData%\GameOptimizer` 中的机器级配置和日志，Worker 不依赖交互用户的配置文件。
- 系统写入包括 IFEO、WMI 永久订阅、进程调度和电源计划，以及产品注册表下的偏好与规则包信任锚。具体标识、所有权、失败和卸载语义以[Windows 系统集成](system-integration.md)为准。
- `games.json`、场景档案、事件记录、备份和快照的格式与生命周期以[数据与迁移](data-and-migrations.md)为准。
- 产品不读写游戏内存。Cross 清理需要用户预览和确认，并通过路径与重解析点检查限制目标。卸载按系统对象所有权清理，并按安装清单管理安装文件。

## 入口与关键配置

稳定标识和对象所有权见 [Windows 系统集成](system-integration.md)，数据格式与恢复语义见 [数据与迁移](data-and-migrations.md)，真实机器验证步骤见 [测试与 VM 验收](testing-and-vm-acceptance.md)。

## 修改指引

通用工作流见 [AGENTS.md](../AGENTS.md) 与 [CONTRIBUTING.md](../CONTRIBUTING.md)。架构层面的修改约束是：不要把系统访问放进 ViewModel 或 XAML code-behind；涉及 WMI、IFEO、电源计划、迁移或卸载时先阅读[Windows 系统集成](system-integration.md)，并按[测试与 VM 验收](testing-and-vm-acceptance.md)验收；文档更新归属见[文档导航](README.md)与[开发规格](dev-spec.md#文档事实来源)。
