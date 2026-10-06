# AGENTS.md

This file provides guidance to Agents when working with code in this mono repository.

## 1. 项目概览

**GameOptimizer** 是一个 Windows 下的游戏性能优化工具，核心目标：

- 调整**游戏 / 反作弊进程**的 CPU 优先级与 I/O 优先级，减少卡顿；
- 通过 **WMI 永久事件订阅**实现"反作弊/游戏进程一启动就自动优化"的免值守机制；
- 提供**英雄联盟 Cross 文件夹缓存清理**、**游戏专用电源计划**、**桌面快捷方式**等辅助功能。

它**不修改任何游戏内存或文件**，仅调整系统调度规则与注册表（IFEO）、WMI 订阅、电源计划。

技术栈为 **.NET 10 + WinUI 3（unpackaged）+ C#**（2026-10 完成从 PowerShell/WPF 的重写，见 `docs/refactor-execution-plan.md` 与 P0~P6 报告）。**仓库中不再有 PowerShell 实现**：旧 `.ps1` / `.psm1` / `.bat` 与 WPF 外壳已在 P6 删除。

---

## 2. 仓库布局与文件地图

```
GameOptimizer/
├── AGENTS.md                      # 本文件
├── README.md                      # 人类可读产品说明
├── CHANGELOG.md                   # Keep a Changelog 格式变更记录
├── CONTRIBUTING.md                # 分支 / 提交 / 评审约定
├── GameOptimizer.slnx             # .NET 10 解决方案
├── global.json                    # SDK 固定 10.0.400（rollForward latestFeature）
├── Directory.Build.props          # GameOptimizer.* 项目公共设置（x64、Nullable、零警告基线）
├── src/
│   ├── GameOptimizer.Core/        # 领域模型、用例、接口、统一文件日志（net10.0，零 Windows 依赖）
│   │   ├── Domain/                # OptimizerSettings、优先级枚举与显示名、KnownIdentifiers（系统对象命名）
│   │   ├── Settings/              # JsonGameSettingsStore（原子写 + 旧格式迁移）、校验、CRUD、
│   │   │                          # LegacyUserSettingsImporter（P6 升级导入）
│   │   ├── Optimization/          # 即时优化、WMI 订阅用例/迁移器/刷新器、一键全开编排、Worker 回调命令
│   │   ├── PowerPlan/             # 电源计划用例
│   │   ├── CrossClean/            # Cross 清理用例（路径探测在 Windows 适配器）
│   │   ├── Shortcuts/             # 桌面快捷方式用例
│   │   ├── Status/                # 状态查询编排（OptimizerStatusService）与结构化 DTO
│   │   ├── Maintenance/           # 卸载清理用例
│   │   └── Logging/               # FileLoggerProvider（5MB 滚动、UTF-8 无 BOM）
│   ├── GameOptimizer.Windows/     # 适配器实现（net10.0-windows10.0.19041.0）
│   │   ├── SystemInterop/         # IfeoPriorityStore（快照/精确恢复）、WmiSubscriptionManager/Inspector、
│   │   │                          # WindowsProcessController、WindowsSystemInformation、PowerPlanStateStore
│   │   ├── IO/                    # ProgramDataLocations、DataDirectoryProvisioner（ACL 加固）、
│   │   │                          # LegacyUserSettingsLocator（旧用户配置探测）
│   │   ├── PowerPlan/             # PowerPlanAdapter（powercfg，退出码检查、OEM 解码）
│   │   ├── CrossClean/            # LoLPathProber（WeGame/Riot/注册表/config.json 探测）
│   │   ├── Shortcuts/             # WindowsShortcutService（WScript.Shell COM）
│   │   └── Process/               # RunningProcessScanner
│   ├── GameOptimizer.Worker/      # 无界面 Worker（WinExe）：WMI 回调 + 维护命令，退出码 0/1/2
│   ├── GameOptimizer.App/         # WinUI 3 桌面应用（requireAdministrator，MVVM + DI 组合根）
│   │   ├── App.xaml(.cs)          # 组合根（ServiceCollection）+ 启动迁移编排 + 全局异常
│   │   ├── MainWindow.xaml(.cs)   # NavigationView 导航壳 + 窗口关闭延迟（UiBusyTracker）
│   │   ├── Pages/                 # 状态总览 / 自动优化 / 游戏优先级 / 其他工具 / 日志 / 关于 + 编辑对话框
│   │   ├── ViewModels/            # 每页一个 ViewModel（CommunityToolkit.Mvvm）
│   │   └── Assets/AppIcon.ico     # exe 文件图标 + 窗口图标（窗口图标按绝对路径加载）
│   └── Installer/GameOptimizer.nsi # NSIS 安装脚本（唯一分发形式 Setup.exe）
├── tests/
│   ├── GameOptimizer.Core.Tests/      # 纯 .NET 单测（dotnet test 直接跑）
│   └── GameOptimizer.Windows.Tests/   # 解析类单测 + GAMEOPTIMIZER_ITEST=1 门控的真实系统集成测试
├── scripts/
│   ├── build-winui.ps1                # build + test + publish + NSIS 全链路
│   └── check-repo-hygiene.ps1         # 仓库卫生门禁（禁止提交构建产物/临时日志）
└── docs/                              # 使用指南.md + 重构执行计划与 P0~P6 报告
```

---

## 3. 运行方式（进程与入口链路）

### 3.1 桌面应用（唯一用户入口）

```
GameOptimizer.App.exe (WinUI 3, app.manifest 要求管理员 → UAC)
   ├─ App.xaml.cs 组合根：注册全部 Core 用例与 Windows 适配器（DI 单例）
   ├─ 页面经 Core 接口访问系统；所有系统操作 Task.Run 异步 + 每页 IsBusy 独占闸门
   │   ├─ 自动优化页：反作弊订阅开关（AntiCheatSubscriptionService）、相关性订阅开关
   │   │   （GameAffinitySubscriptionService）、电源计划开关（PowerPlanService）、
   │   │   立即优化（RuntimeOptimizationService / GameAffinityService）、一键全开
   │   │   （OneClickOptimizationService，逐步进度 + 撤销已应用步骤）
   │   ├─ 游戏优先级页：列表 CRUD（GameSettingsService，保存即原子落盘 games.json）+
   │   │   开关（GamePriorityService → IFEO）+ 保存后刷新相关性订阅
   │   ├─ 其他工具页：CrossCacheService（探测与删除分离）、DesktopShortcutService
   │   └─ 状态总览 / 日志页：OptimizerStatusService 结构化查询 + 日志尾部
   └─ 启动后台迁移（幂等空操作直到发现旧数据，失败只记录不修改系统）：
        1) LegacyUserSettingsImporter 合并旧版用户级 games.json → 机器级配置
        2) WmiLegacySubscriptionMigrator 把指向旧 PowerShell 脚本的 WMI 订阅换成本 Worker
        3) AntiCheat/GameAffinity SubscriptionRefresher 按最终配置重建已开启订阅的 WQL
```

### 3.2 Worker（无界面，不面向普通用户）

```
GameOptimizer.Worker.exe <命令>            # 恰好一个固定命令，未知/多参 → 退出码 2
   ├─ optimize-anticheat                # 反作弊 WMI 回调：Idle 优先级 + 绑定最后一个 CPU 核心
   ├─ optimize-game-affinity            # 游戏 WMI 回调：仅清除核心 0 亲和位
   ├─ migrate-wmi                       # NSIS 安装段：旧 PowerShell 订阅 → Worker 回调（失败保留旧订阅）
   ├─ uninstall                         # NSIS 卸载段：移除订阅、按备份还原 IFEO、删电源计划恢复原方案
   ├─ selfcheck                         # 诊断：版本/目录/ACL
   └─ --version
```

WMI `CommandLineEventConsumer` 以**绝对路径 + 明确工作目录**引用 Worker（`$INSTDIR\Worker\`），回调在系统上下文（Session 0）执行；Worker 不加载 WinUI、不显示窗口、不读交互输入。**不要**为 Worker 创建开始菜单/桌面快捷方式（它不是普通用户入口）。

### 3.3 数据目录与 ACL

- 机器级数据目录 `%ProgramData%\GameOptimizer`：`games.json`、`logs\gui.log`、`logs\worker.log`。
- ACL：SYSTEM / Administrators 完全控制，Users 只读，禁用继承（安装器 `icacls` 落地，`DataDirectoryProvisioner` 首次运行兜底）。
- 旧版用户级目录 `%LocalAppData%\GameOptimizer` 与旧安装目录的 `games.json` 仅作**导入来源**读取一次，改名备份后保留，不删除。

---

## 4. 构建与测试

```powershell
dotnet build GameOptimizer.slnx -c Release        # 必须零警告零错误
dotnet test GameOptimizer.slnx -c Release        # Core + Windows（集成组未设 GAMEOPTIMIZER_ITEST=1 时自动跳过）
pwsh scripts/build-winui.ps1                     # build + test + publish + NSIS 全链路
pwsh scripts/check-repo-hygiene.ps1              # 仓库卫生门禁
```

- SDK 由 `global.json` 固定 10.0.400；平台统一 x64（`Directory.Build.props`）。
- 发布为**自包含多文件**（`artifacts/publish/app`、`artifacts/publish/worker`）；安装器按目录整体打包，不要引入单文件发布。
- NSIS：`makensis.exe /DVERSION=x.y.z /DROOT=<仓库根> src\Installer\GameOptimizer.nsi`（`scripts/build-winui.ps1` 已封装）。产物 `GameOptimizer-<版本>-Setup.exe`（唯一分发形式，免签名）。
- CI（`.github/workflows/build-release.yml`）：hygiene → build → test → publish → NSIS → Release 附件，仅在 `vX.Y.Z` tag 或手动触发时运行。

---

## 5. 关键技术约束（踩坑记录，改动前必读）

1. **XAML 代码后置类必须在根命名空间 `GameOptimizer.App`**：嵌套子命名空间 + 复杂 x:Bind 模板会触发 XAML 编译器 pass1 静默失败（0 字节 .g.cs，无 MSBuild 报错），见 P2 报告 §2。
2. **x:Bind 约束**（P5）：函数绑定必须是实例方法（静态报 CS0176）；被引用属性不能是 `const`；ContentDialog 子类不要用 `init`-only 属性（XamlTypeInfo 赋值报 CS8852）。App 编译报错时 XAML 编译器会连带输出 `WMC9999` / `WMC1509` 噪音，先修 C# 错误。
3. **窗口图标按绝对路径加载**（`AppWindow.SetIcon`），不要用 pack URI（解析失败会触发 XamlParseException）；图标资产在 `src/GameOptimizer.App/Assets/AppIcon.ico`，csproj 以 `Link` 发布到应用根目录（`Content Remove` 默认 `Assets/**` 复制项，避免重复）。
4. **UI 线程纪律**：所有系统操作经 `Task.Run`；每页 `IsBusy` 独占闸门防重入；开关回填以"值与已知系统状态一致"守卫忽略，忽略时强制 INPC 通知回正控件（避免程序回填触发修改）。
5. **窗口关闭延迟**：`UiBusyTracker` 记录在途操作，关闭时存在在途操作则取消关闭并提示，完成后自动补关（不打断系统写入一半）。
6. **WMI 三要素与精确名称**：任何订阅操作都必须验证 filter + consumer + binding 完整组合；删除只按精确名称与精确 `__RELPATH` 引用，禁止子串清理。
7. **IFEO 所有权**：写入前快照原始值/类型/存在性到 `HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup`；恢复只处理本工具写过的两个值，绝不递归删除进程键。
8. **电源计划**：创建前记录当前活动方案，删除时优先恢复它（读不到活动方案则取消删除）；每条 `powercfg` 命令检查退出码。
9. **跨语言环境**：内置电源方案用固定 GUID（高性能 `8c5e7fda-…`、平衡 `381b4222-…`）；ACL 用 SID（`*S-1-5-18` 等）；powercfg 输出解析不能依赖显示名。
10. **>64 逻辑处理器**：单一亲和性掩码无法跨处理器组，相关性优化保守拒绝并结构化报告（不静默失败）。
11. **配置格式**：`games.json` 为带版本的根对象（`schemaVersion`/`games`/`antiCheat`）；保存先写临时文件再原子替换，UTF-8 无 BOM、非 ASCII 不转义；旧数组格式加载即迁移（备份后写入新格式）；解析失败备份为 `*.Invalid-*.bak` 且原文件逐字节不动。
12. **升级迁移顺序不可颠倒**：先导入旧配置 → 再迁移旧订阅 → 后按最终配置刷新订阅；NSIS 仅在 `migrate-wmi` 成功后才删除旧入口文件（失败时旧订阅与旧脚本原样保留，保证可回退）。

---

## 6. 领域常量索引（`src/GameOptimizer.Core/Domain/KnownIdentifiers.cs`）

| 常量 | 值 | 说明 |
| --- | --- | --- |
| `AntiCheatWmiFilterName` | `SGuardProcessCreated` | 反作弊事件筛选器名 |
| `AntiCheatWmiConsumerName` | `SGuardOptimizerConsumer` | 反作弊消费者名 |
| `GameAffinityWmiFilterName` | `GameProcessCreated` | 游戏相关性筛选器名 |
| `GameAffinityWmiConsumerName` | `GameAffinityOptimizerConsumer` | 游戏相关性消费者名 |
| `PowerPlanName` | `游戏专用高性能` | 游戏电源计划名 |
| `HighPerformancePlanTemplateGuid` | `8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c` | 内置"高性能"模板 |
| `GamePowerPlanGuid` | `af527407-532b-4391-90c8-5e943dd66c90` | 本工具电源计划 GUID |
| `BalancedPowerPlanGuid` | `381b4222-f694-41f0-9685-ff5bb260df2e` | 兜底"平衡"方案 |
| `LegacyPowerShellScriptName` | `SetAntiCheatOptimizer.ps1` | 旧订阅识别依据（迁移逻辑保留此常量，用于升级兼容） |
| `WorkerCommandOptimizeAntiCheat` | `optimize-anticheat` | Worker 反作弊回调命令 |
| `WorkerCommandOptimizeGameAffinity` | `optimize-game-affinity` | Worker 相关性回调命令 |

---

## 7. 如何验证 / 测试

- **单元测试**：`dotnet test GameOptimizer.slnx -c Release`（Core 135 项 + Windows 22 项，集成组默认跳过）。
- **真实系统集成测试**：隔离 VM 上设 `GAMEOPTIMIZER_ITEST=1` 后跑 Windows.Tests（只读探针）。
- **全链路**：`pwsh scripts/build-winui.ps1` → 检查 `GameOptimizer-<版本>-Setup.exe`。
- **手工 e2e（隔离 VM）**：安装 → UAC 启动 → 六个页面渲染 → 开启两条订阅（核对 `root\subscription` 三要素与消费者命令行为 Worker 路径）→ 启动游戏/反作弊观察回调 → 重启后订阅仍在 → 覆盖安装旧版本验证迁移 → 卸载后确认 WMI/IFEO/电源计划已清理、用户数据按选择保留。
- **查看 WMI 订阅状态**（任意 PowerShell）：
  ```powershell
  $ns='root/subscription'
  Get-CimInstance -Namespace $ns -ClassName __EventFilter
  Get-CimInstance -Namespace $ns -ClassName CommandLineEventConsumer
  Get-CimInstance -Namespace $ns -ClassName __FilterToConsumerBinding
  ```

---

## 8. 改动须知（Do / Don't）

- **Do**：新增/修改业务逻辑只动 `src/GameOptimizer.Core`（用例/领域）与 `src/GameOptimizer.Windows`（系统适配器）；界面只经 Core 接口。改完跑 `dotnet build` + `dotnet test`。
- **Do**：增删默认游戏只需改 `DefaultSettings.cs`（`games.json` 缺失时的兜底）；用户实际列表在机器级数据目录，不随代码变更。
- **Do**：保持依赖方向单调：`App / Worker → Core + Windows`，`Windows 实现 Core 接口`，`Core 不引用 WinUI / WMI / 注册表`。
- **Do**：新增系统级对象（WMI/注册表/电源计划）时，在 `KnownIdentifiers` 登记名称，并遵循第 5 节的"所有权/精确恢复"语义。
- **Do**：改动破坏性系统行为（WMI、IFEO、电源计划、卸载清理）时同步更新 `docs/refactor-execution-plan.md` 验证清单与报告，并在隔离 VM 验收。
- **Don't**：不要在 ViewModel / 页面代码后置里直接调用注册表、WMI、powercfg 或 Process.Start 改系统状态。
- **Don't**：不要删除 `LegacyUserSettingsImporter` / `WmiLegacySubscriptionMigrator` 的旧路径识别逻辑 —— 那是旧版升级兼容的关键（`SetAntiCheatOptimizer.ps1` 类文件名在迁移期仍会出现）。
- **Don't**：不要把 Worker 作为普通用户菜单程序发布、创建快捷方式或写进启动项。
- **Don't**：不要在仓库根留下除 `GameOptimizer-*-Setup.exe` 之外的构建产物；`scripts/check-repo-hygiene.ps1` 是 CI 门禁。
