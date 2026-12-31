# 架构总览

> 状态：现行架构摘要；具体项目职责、依赖方向与入口以项目文件、源码和测试为准。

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
| `GameOptimizer.App` | `net10.0-windows10.0.19041.0`，`win-x64` | 非 MSIX、自包含的 WinUI 3 应用；负责 UI、ViewModel 和依赖组合根，清单要求管理员权限 |
| `GameOptimizer.Worker` | `net10.0-windows10.0.19041.0`，`win-x64` | 无界面 WinExe，处理 WMI 回调、维护命令、只读 JSON CLI 和状态快照命令 |
| `GameOptimizer.Core.Tests` | `net10.0` | 不依赖系统状态的 Core 单元测试 |
| `GameOptimizer.Architecture.Tests` | `net10.0-windows10.0.19041.0` | 检查项目引用、依赖方向和 x64 解决方案契约 |
| `GameOptimizer.App.Tests` | `net10.0-windows10.0.19041.0` | ViewModel 与 XAML 契约的确定性回归测试 |
| `GameOptimizer.Windows.Tests` | `net10.0-windows10.0.19041.0` | Windows 适配器测试及按环境门控的系统集成检查 |
| `GameOptimizer.Worker.Tests` | `net10.0-windows10.0.19041.0` | Worker 命令路由、回调与退出码测试 |
| `GameOptimizer.UiSmoke` | `net10.0-windows10.0.19041.0` | FlaUI / UIA3 交互式冒烟工程，独立于默认解决方案和确定性测试计数 |

App 和 Worker 引用 Core 与 Windows，Windows 引用 Core。五个确定性测试项目列在 `GameOptimizer.slnx` 中，交互式 UI 冒烟工程单独通过 `pwsh scripts/ui-smoke.ps1` 启动。

## 技术栈与依赖

- C# / .NET 10。`global.json` 指定 SDK 10.0.400 并允许同一主版本后续 feature band；`Directory.Build.props` 集中配置可空引用、隐式 using、确定性构建和 x64 平台。
- App 使用 WinUI 3 与 Windows App SDK，采用非 MSIX、自包含 `win-x64` 发布。ViewModel 使用 `CommunityToolkit.Mvvm`，依赖注入和日志使用 `Microsoft.Extensions.DependencyInjection` 与 `Microsoft.Extensions.Logging`。
- Windows 适配器使用 `System.Management` 访问 WMI。注册表、进程、电源计划和文件系统访问集中在 Windows 项目。
- 确定性测试使用 xUnit；架构守卫使用 `NetArchTest.Rules`；交互式 UI 冒烟使用 FlaUI UIA3。NSIS 脚本位于 `src/Installer`。

NuGet 版本集中在 `Directory.Packages.props`。构建、发布与文档检查脚本位于 `scripts`，CI 工作流位于 `.github/workflows`。

## App 组合根与导航

`src/GameOptimizer.App/App.xaml.cs` 是组合根。注册本体按层拆分在 `Composition/AppComposition.cs`（`AddWindows` / `AddCore` / `AddAppServices` / `AddViewModels` / `AddPages`）。`BuildServices` 先供应数据目录，再注册服务并建立日志工厂；容器解析由 App.Tests 覆盖。

主导航包含状态总览、自动优化、优化事件、游戏优先级、其他工具、日志和关于。其他工具下分检查、报告、恢复和清理四个子页。各页面向用户的具体用途见 [README](../README.md#界面和运行方式)。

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

- **端口与适配器**：Core 定义领域规则、用例和系统访问接口，Windows 提供 WMI、IFEO、进程、电源计划与文件系统适配器。依赖方向由 `GameOptimizer.Architecture.Tests` 守卫。
- **用例编排**：Core 服务组合配置、自动化、恢复和诊断流程。App 通过 ViewModel 呈现用例结果，Worker 将 WMI 回调和 CLI 命令路由到相同的 Core 能力。
- **依赖注入**：App 与 Worker 各自负责组合根。App 的注册按 Windows 适配器、Core 服务、App 服务、ViewModel 和页面分域；Worker 通过 `WorkerComposition` 装配生产用例。
- **幂等与精确所有权**：WMI 订阅按三要素完整度核对，电源计划按固定 GUID 识别，IFEO 通过备份区分本工具值与外部值。多步系统写入采用锁、快照恢复或补偿结果，无法确认时返回结构化失败。完整契约见[Windows 系统集成](system-integration.md)。
- **共享写入路径**：配置写入由 Core 的写入工作单元串行、备份并原子替换；配置档、导入和快照恢复复用它。文件格式、恢复语义和跨进程锁见[数据与迁移](data-and-migrations.md)。
- **结构化结果与只读聚合**：预期操作失败作为结果返回，区分成功、降级、跳过、失败和不可用。只读诊断、状态汇总和事件会话归并由 Core 逻辑计算，App 和 Worker 负责展示或转换为命令行退出码。
- **UI 操作门控**：ViewModel 通过共享操作执行器串行系统写入，并由 `UiBusyTracker` 在操作结束前阻止关闭窗口中断流程；只读刷新不占用写入门。

## 数据与系统边界

- App 和 Worker 共用 `%ProgramData%\GameOptimizer` 中的机器级配置和日志，Worker 不依赖交互用户的配置文件。
- 系统写入包括 IFEO、WMI 永久订阅、进程调度和电源计划，以及产品注册表下的偏好与规则包信任锚。具体标识、所有权、失败和卸载语义以[Windows 系统集成](system-integration.md)为准。
- `games.json`、场景档案、事件记录、备份和快照的格式与生命周期以[数据与迁移](data-and-migrations.md)为准。
- 产品不读写游戏内存。Cross 清理需要用户预览和确认，并通过路径与重解析点检查限制目标。卸载按系统对象所有权清理，并按安装清单管理安装文件。

## 入口与关键配置

逐符号清单不再复制到本文。源码、项目文件和测试是唯一可执行事实来源。需要追踪入口时，使用代码图谱并从这些稳定边界开始：GameOptimizer.slnx 与各 .csproj 定义项目图，src/GameOptimizer.App/App.xaml.cs 是交互式组合根，src/GameOptimizer.Worker/Program.cs 是无界面入口，GameOptimizer.Architecture.Tests 证明依赖方向，GameOptimizer.Worker.Tests 证明命令契约。

系统行为的稳定标识、文件格式和验收矩阵分别由 [Windows 系统集成](system-integration.md)、[数据与迁移](data-and-migrations.md) 和 [测试与 VM 验收](testing-and-vm-acceptance.md) 维护。新增类型或入口时只改源码、测试和对应的事实来源，不在此处追加源码清单。

## 修改指引

通用工作流见 [AGENTS.md](../AGENTS.md) 与 [CONTRIBUTING.md](../CONTRIBUTING.md)。架构层面的修改约束是：不要把系统访问放进 ViewModel 或 XAML code-behind；涉及 WMI、IFEO、电源计划、迁移或卸载时先阅读[Windows 系统集成](system-integration.md)，并按[测试与 VM 验收](testing-and-vm-acceptance.md)验收；文档更新归属见[文档导航](README.md)与[开发规格](dev-spec.md#文档事实来源)。
