# AGENTS.md

This file provides guidance to Agents when working with code in this mono repository.

## 1. 项目概览

**GameOptimizer** 是一个 Windows 下的 PowerShell 游戏性能优化工具，核心目标：

- 调整**游戏 / 反作弊进程**的 CPU 优先级与 I/O 优先级，减少卡顿；
- 通过 **WMI 永久事件订阅**实现"反作弊/游戏进程一启动就自动优化"的免值守机制；
- 提供**英雄联盟 Cross 文件夹缓存清理**等辅助功能。

它**不修改任何游戏内存或文件**，仅调整系统调度规则与注册表（IFEO）、WMI 订阅。

---

## 2. 仓库布局与文件地图

```
GameOptimizer/
├── AGENTS.md                      # 本文件
├── README.md                      # 人类可读产品说明
├── LICENSE                        # MIT
├── src/                           # ★ 实际运行源码（唯一需要维护的部分）
│   ├── 启动优化工具.bat           # 入口启动器（请求 UAC 管理员权限后调用 .ps1）
│   ├── scripts/                   # ★ 核心脚本（逻辑唯一来源，CLI / WMI / GUI 共用）
│   │   ├── SetAntiCheatOptimizer.ps1   # ★ 统一菜单入口；WMI 回调目标（-Silent）；GUI 静默开关入口；-OneClickOptimize 一键全开
│   │   ├── GameOptimizer.Core.psm1     # ★ 聚合模块（门面）：dot-source 加载 core/ 下的职责片段并统一导出；对外仍单一 Import-Module 入口
│   │   ├── core/                       # ★ 核心模块按职责物理拆分的片段（点源加载，共享同一脚本作用域）
│   │   │   ├── Config.ps1              # 配置常量、数据目录解析、日志/通用工具所需的脚本作用域变量
│   │   │   ├── Common.ps1              # 通用函数：日志、状态输出、管理员检测、控制台初始化、游戏列表加载
│   │   │   ├── Business.ps1            # 业务逻辑：WMI 订阅、IFEO 优先级、电源计划、CPU 相关性、快捷方式、Cross 清理
│   │   │   └── Tui.ps1                 # 交互层：菜单渲染、一键全开、主菜单
│   │   ├── games.json                  # ★ 外置游戏列表（含 AntiCheat 反作弊段，可自由增删，无需改源码）
│   │   └── optimizer.log              # 运行日志（UTF-8 无 BOM，所有脚本共用；超 5MB 自动滚动归档）
│   └── GuiHost/                   # ★ 新增：WPF 桌面 GUI 壳（方案 B）
│       ├── GameOptimizer.GuiHost.csproj   # net8.0-windows，自包含（多文件）发布
│       ├── PowerShellLauncher.cs          # 子进程调用 SetAntiCheatOptimizer.ps1 + 日志捕获（UTF-8 解码）；全链路 async
│       ├── GameListManager.cs             # 读写 games.json（UTF-8 无 BOM）；GameListItem 视图模型
│       ├── GameInputDialog.xaml(.cs)      # 新增/编辑游戏的输入对话框（名称/进程名/CPU/IO）
│       ├── MainWindow.xaml(.cs)           # 4 个选项卡（自动优化/游戏优先级/ Cross 清理/快捷方式）+ 底部日志面板；SwitchStyle 在此；窗口图标在代码后置中加载
│       ├── App.xaml(.cs)                  # 全局异常捕获（含 TaskScheduler.UnobservedTaskException）+ 手动创建 MainWindow；崩溃日志写 LocalAppData\GameOptimizer\gui_crash.log
│       ├── app.manifest                   # requireAdministrator 自动 UAC 提权
│       └── Assets/AppIcon.ico             # 由 AppIcon.png 生成的 6 尺寸 ICO（exe 文件图标 + 窗口图标）
├── build/                         # 构建 / 测试脚本（双击 .bat 即可）
│   ├── build.bat / build.ps1      # 还原 + dotnet publish 自包含（多文件）发布 + 调用 makensis 生成 NSIS 安装包
│   ├── GameOptimizer.nsi          # NSIS 安装脚本（免签名 exe）；由 build.ps1 以 /DVERSION 与 /DROOT 传入后调用 makensis.exe 生成 Setup.exe
│   ├── test.bat  / test.ps1       # 模块导入 + 查询防挂起 + games.json 解析验证
│   └── test_result.txt            # 测试输出（被 .gitignore 忽略）
└── docs/                          # 使用指南.md / .pdf + assets/ 配图
```

> **维护者注意**：逻辑源码现为 `src/scripts/GameOptimizer.Core.psm1`（聚合门面）+ `src/scripts/core/*.ps1`（职责片段）+ `src/scripts/SetAntiCheatOptimizer.ps1`。`GameOptimizer.Core.psm1` 仅做 dot-source 与导出，实际实现分布在 `core/` 下的四个片段中。游戏列表数据（含 `AntiCheat` 反作弊段）已外置到 `src/scripts/games.json`（用户可直接编辑增删，无需改代码）。改动逻辑时，按职责编辑对应 `core/*.ps1` 片段：配置与数据 → `Config.ps1`；通用函数 → `Common.ps1`；WMI/IFEO/电源/优先级/快捷方式/Cross → `Business.ps1`；菜单与交互 → `Tui.ps1`。修改后如需新增导出函数，记得在 `GameOptimizer.Core.psm1` 的 `Export-ModuleMember` 中登记。
> **物理拆分说明**：原单体 `GameOptimizer.Core.psm1` 已拆分为 `core/` 下的职责片段，采用点源（`.` 操作符）而非独立子模块，以保证所有片段共享同一脚本作用域（`$script:` 变量与函数互相可见），避免 PowerShell 子模块作用域隔离复杂度，同时消除"巨型模块 / 上帝文件"问题。构建与发布时 `core/` 子目录会随脚本一并复制到输出目录（见 csproj 的 `CopyScriptsToPublishDir`）。
> **GUI 壳（`src/GuiHost/`）不参与任何优化逻辑**：它仅以子进程方式调用 `SetAntiCheatOptimizer.ps1` 的静默开关（见下方第 3 节），所有 WMI/注册表/电源计划行为仍由核心模块完成；自动优化页新增"一键全开"按钮调用 `-OneClickOptimize`。
> **GUI 发布为自包含多文件（非单文件）**：曾用 `PublishSingleFile=true`，但单文件打包会导致 WPF 的 `HwndSubclass` 在窗口子类化时抛出 `DllNotFoundException`（进程被杀）。现改为 `SelfContained=true` 多文件发布，产物布局与 `src\bin` 一致；NSIS 仍将其整体打包为单个 `Setup.exe` 分发。仅保留简体中文（`RemoveNonChineseSatellites` 目标在发布后删除非 `zh` 语言卫星程序集）。

---

## 3. 运行方式（与入口链路）

### 3.1 传统 CLI（.bat）
```
启动优化工具.bat
   └─(UAC 提权)→ PowerShell -File scripts\SetAntiCheatOptimizer.ps1
                    ├─ 若当前是 PowerShell 7+ → 自动用 System32\WindowsPowerShell\v1.0\powershell.exe 重启自身（见第 5 节）
                    ├─ Import-Module scripts\GameOptimizer.Core.psm1 -Force
                    ├─ -Silent → 直接 Optimize-RunningProcess -Silent 后退出（WMI 回调）
                    ├─ -GameAffinity -Silent → Optimize-GameAffinity -Silent（WMI 回调）
                    └─ 否则 Initialize-Console + Test-Admin + Show-MainMenu
```

### 3.2 GUI 桌面程序（方案 B 壳）
```
GameOptimizer.GuiHost.exe (WPF, app.manifest 要求管理员)
   └─ 控件 -> PowerShellLauncher 启动子进程:
        powershell.exe -NoProfile -ExecutionPolicy Bypass -File "<同目录>\SetAntiCheatOptimizer.ps1" <静默开关>
        - 自动优化页(开关)：-InstallAntiCheatWmi/-RemoveAntiCheatWmi、 -InstallGameAffinityWmi/-RemoveGameAffinityWmi、
                            -NewPowerPlan/-RemovePowerPlan；立即优化用 -Silent / -GameAffinity -Silent；
                            "一键全开"按钮调用 -OneClickOptimize（顺序应用全部优化）
        - 游戏优先级页(ListBox+开关)：每个游戏项查询 -QueryGamePriority -CustomProcess <proc> 回填开关状态；
                           开关 ON -> -SetCustomGamePriority -CustomProcess <proc> -CustomCpu <n> -CustomIo <n>，
                           开关 OFF -> -RemoveCustomGamePriority -CustomProcess <proc>；
                           新增/删除游戏通过输入对话框（GameInputDialog）录入后**自动保存** games.json（无需手动保存按钮）；
        - Cross 清理 / 快捷方式（合并在"其他"页）： -ClearLoLCross / -NewShortcut
        - 关于页：展示作者信息、MIT 许可证、GitHub 链接与捐赠说明，按钮调用 Process.Start 打开浏览器
        → 5.1 自动切换、WMI 守卫等已验证行为全部复用
        → 子进程 stdout/stderr 实时回显到 GUI 日志面板
   └─ 状态查询： -QueryAntiCheatWmi / -QueryGameAffinityWmi / -QueryPowerPlan / -QueryGamePriority
                → 输出 OK/MISSING 或 ON/OFF（核心新增 Get-GamePriorityState）
   └─ 中文乱码修复：入口脚本在 Import-Module 后设置 $OutputEncoding=[Console]::OutputEncoding=UTF8；
                    PowerShellLauncher 以 UTF8Encoding(false) 解码重定向流。
   └─ 列表项布局：ListBox 设 HorizontalContentAlignment=Stretch 使每项占满宽度；项模板为固定三列（名称 150 / 信息 * / 开关 56 右对齐），高度统一。
   └─ 启动时序：`App.OnStartup` 先 `new MainWindow()` 并设为 `Visibility=Hidden`，**await `RefreshStatusAsync()`（管理员与四项开关状态检测全部完成）后再 `Visibility=Visible`**，避免界面在状态未就绪时闪现；`AdminBadge` 初始显示“检测中...”，检测完成后更新。
```

- **必须管理员权限**：注册表 IFEO、WMI `root\subscription`、进程优先级设置都需要管理员。GUI 通过 `app.manifest` 的 `requireAdministrator` 在启动时 UAC 提权；CLI 通过 `.bat` 提权。
- `src\启动优化工具.bat` 与 `src\scripts\SetAntiCheatOptimizer.ps1` **必须同目录**（`.bat` 用 `%~dp0scripts\...` 引用）。
- GUI 发布时由 `CopyScriptsToPublishDir` 目标（发布后执行）把 `scripts/*.ps1`、`scripts/*.psm1`、`scripts/games.json`、`Assets/AppIcon.ico` 复制到发布目录，保持与 exe 同目录（核心模块依赖 `$PSScriptRoot`）。`AppIcon.ico` 同时作为 exe 文件图标（`csproj` 的 `<ApplicationIcon>`）与窗口图标（`MainWindow` 代码后置从 `AppContext.BaseDirectory\AppIcon.ico` 加载，避免单文件包 URI 解析为 null 导致 XamlParseException 崩溃）。
- 开关控件采用 `MainWindow.xaml` 的 `<Window.Resources>` 中的 `SwitchStyle`（CheckBox 模板）；刷新状态时用 `_refreshing` 标志防止程序回填触发动作回调（用 `try/finally` 保证复位，避免单个查询异常锁死所有开关）。

### 3.3 构建 / 打包 GUI
```bash
# 方式一：直接双击仓库根 build\build.bat（内部调用 build\build.ps1）
# 方式二：手动
cd src/GuiHost
dotnet publish -c Release -r win-x64 --self-contained true
# 产物： bin/Release/net8.0-windows/win-x64/publish/ （自包含多文件，免装 .NET）
# 注意：不要用 PublishSingleFile=true —— 单文件打包会使 WPF HwndSubclass 在窗口子类化时
#       抛出 DllNotFoundException 杀进程（事件 ID 1000/1026，异常代码 0xc000041d）。
# 可选：signtool 对 exe 做 Authenticode 签名，缓解杀软误报
```
- 发布后 `RemoveNonChineseSatellites` 目标自动删除发布目录中所有非 `zh` 语言卫星程序集目录（约 13MB），本程序界面硬编码中文、不依赖资源卫星程序集，删除零风险。
- 发布后 `CopyScriptsToPublishDir` 目标把 `scripts/*.ps1`、`scripts/*.psm1`、`scripts/games.json`、`Assets/AppIcon.ico` 复制到发布目录，保持与 exe 同目录。
- NSIS 安装包：`build\build.ps1` 在 `dotnet publish` 后调用 `makensis.exe /DVERSION=<ver> /DROOT=<repo> build\GameOptimizer.nsi`，生成 `build\GameOptimizer-<ver>-Setup.exe`（免签名；安装到 `C:\Program Files\GameOptimizer` 并写入系统环境变量 `GameOptimizerDataDir`）。

### 3.4 验证 / 测试
```bash
# 双击 build\test.bat（内部调用 build\test.ps1，建议在管理员下运行）
# 测试内容：
#   1) 用 PowerShell 5.1 导入核心模块，确认无报错并导出 39 个函数；
#   2) 对每个只读查询开关（-QueryAntiCheatWmi / -QueryGameAffinityWmi / -QueryPowerPlan / -QueryGamePriority）
#      启动子进程并强制 20 秒超时，防止任何 Read-Host 挂起回归；
#   3) 校验 games.json 可解析。
# 结果写入 build/test_result.txt（PowerShell 7 下自动用 5.1 重跑自身以规避 profile 噪音）。
```

### 3.5 发布打包（GitHub Actions）
`.github/workflows/build-release.yml` 在推送 `vX.Y.Z` tag 或手动触发时：
1. 跑 PSScriptAnalyzer + Pester；
2. `choco install nsis` 安装 NSIS（加入 `GITHUB_PATH`）；
3. `dotnet publish` 生成 GUI 自包含（多文件）发布；
4. 用 `makensis.exe /DVERSION=<ver> /DROOT=. build\GameOptimizer.nsi` 生成 `GameOptimizer-<ver>-Setup.exe`；
5. 上传 `GameOptimizer-*-Setup.exe` 到 Release（唯一分发文件）。

> 已废弃 MSIX 方案：`build/package-msix.ps1` 与 `src/GuiHost/Package.appxmanifest` 已删除，CI 不再生成 `.msix`。分发统一使用 NSIS 的 `Setup.exe`（免签名；安装到 `C:\Program Files\GameOptimizer` 并写入系统环境变量 `GameOptimizerDataDir`）。

### 3.6 NSIS 安装包（唯一分发方式）
- 脚本：`build\GameOptimizer.nsi`（`Unicode true`，UTF-8 BOM）。
- 入参：`/DVERSION=x.y.z`（从 git tag `vX.Y.Z` 解析，无 tag 时回退 `1.0.0`）、`/DROOT=<repo根>`（用于定位 `src` 与 `LICENSE`，否则回退当前工作目录）。
- 图标：`MUI_ICON`/`MUI_UNICON` 指向 `src\GuiHost\Assets\AppIcon.ico`（同时作为 exe 文件图标与安装/卸载程序图标）。
- 行为：安装 GUI 发布目录全部文件（`File /r publish\*.*`）+ `src\启动优化工具.bat` 到 `C:\Program Files\GameOptimizer`；写系统环境变量 `GameOptimizerDataDir=%LocalAppData%\GameOptimizer` 并广播 `WM_SETTINGCHANGE` 使 CLI 版生效；GUI 版自行注入该变量不受影响。
- 可写数据重定向：安装目录（`Program Files`）只读，`games.json` 与 `optimizer.log` 通过环境变量 `$env:GameOptimizerDataDir`（`LocalAppData\GameOptimizer`）读写；`PowerShellLauncher` 首次运行把 `games.json` 复制到该目录，核心模块据此重定向路径。脚本版（不设置该变量）行为不变。
- 卸载：删除安装目录与系统环境变量项，并提供"保留数据"提示。

---

## 4. 主菜单（`Show-MainMenu`）功能映射

| 选项 | 功能 | 调用 |
|------|------|------|
| 1 | 开启/关闭反作弊进程自动优化（子菜单） | `Show-AntiCheatAutoMenu` |
| 2 | 立即优化当前反作弊进程 | `Optimize-RunningProcess` |
| 3 | 游戏进程优先级优化 | `Show-GamePriorityMenu` |
| 4 | 清理英雄联盟 Cross 文件夹 | `Clear-LoLCrossFolder` |
| 5 | 创建/删除游戏专用电源计划（子菜单） | `Show-GamePowerPlanMenu` |
| 6 | 游戏进程 CPU 相关性优化 | `Show-GameAffinityMenu` |
| 7 | 创建桌面快捷方式 | `New-DesktopShortcut` |
| A | 一键全开优化（自动优化+优先级+电源计划） | `Enable-AllOptimizations` |
| H | 关于 / 捐赠支持 | `Show-About` |
| Q | 退出（ESC 亦可取消当前输入） | — |

> 子菜单 1：`[1]` 开启（`New-WMISubscription`）/ `[2]` 关闭（`Remove-WMISubscription`）/ `[0]` 返回。
> 子菜单 5：`[1]` 创建（`New-GamePowerPlan`）/ `[2]` 删除（`Remove-GamePowerPlan`）/ `[0]` 返回。
> 子菜单 6：`[1]` 开启自动优化 / `[2]` 关闭自动优化 / `[3]` 立即优化 / `[0]` 返回。

---

## 5. ⚠️ 关键约束：PowerShell 版本

- 核心模块大量使用 **`Get-WmiObject` / `Set-WmiInstance` / `Remove-WmiObject`**（WMI v1 cmdlet），这些 **仅在 Windows PowerShell 5.1 存在**，在 PowerShell 7+ 中已被移除（改用 `Get-CimInstance` 等 CIM cmdlet）。
- 入口脚本 `SetAntiCheatOptimizer.ps1` 顶部检测：`$PSVersionTable.PSVersion.Major -gt 5` 时用 `System32\WindowsPowerShell\v1.0\powershell.exe` **自动重启自身**并透传参数。
- 模块内 `Assert-WindowsPowerShell` 作为守卫：非 5.1 时输出提示并返回 `$false`，调用方据此跳过 WMI 操作。
- **调试提示**：测试 WMI 相关逻辑务必用 `powershell.exe`（5.1）或让入口脚本自动切换。

---

## 6. 核心机制详解

### 6.1 WMI 永久事件订阅（自动优化反作弊）
- 命名空间：`root\subscription`，三要素协作：
  - `__EventFilter`（`Name = "SGuardProcessCreated"`）：WQL 监听 `__InstanceCreationEvent`，当 `Win32_Process` 新建且名为 `SGuard` / `SGuard64` / `SGuardSvc64` 时触发。
  - `CommandLineEventConsumer`（`Name = "SGuardOptimizerConsumer"`）：回调 `PowerShell -ExecutionPolicy Bypass -WindowStyle Hidden -File "<WmiScriptPath>" -Silent`。
  - `__FilterToConsumerBinding`：绑定两者。
- 创建流程（`New-WMISubscription`）：清理旧订阅 → 建 filter → 建 consumer → 建 binding（首次失败清理冲突绑定后重试）→ 验证。
- 回调落到 `Optimize-RunningProcess -Silent`：反作弊进程设为 `Idle` 优先级 + 绑定到**最后一个 CPU 核心**。

### 6.1b WMI 永久事件订阅（游戏进程 CPU 相关性）
- 与 6.1 **相互独立**（独立 filter/consumer 名称），互不干扰。
- `__EventFilter`（`Name = "GameProcessCreated"`）：`TargetInstance.Name` 为 `$script:GameList` 全部游戏进程名（动态 `OR` 拼接）时触发。
- `CommandLineEventConsumer`（`Name = "GameAffinityOptimizerConsumer"`）：回调 `PowerShell -ExecutionPolicy Bypass -WindowStyle Hidden -File "<WmiScriptPath>" -GameAffinity -Silent`。
- 创建流程（`New-GameAffinityWmiSubscription`）与 6.1 完全对称。
- 回调落到 `Optimize-GameAffinity -Silent`：游戏进程亲和性设为"除 CPU 第 0 核外的所有核心"（掩码置位 bit 1 ~ bit N-1）。

### 6.2 IFEO 注册表优先级（游戏进程）
- 路径：`HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\<进程名>\PerfOptions`，写入 `CpuPriorityClass` 与 `IoPriority`（DWORD）。
- 游戏优先级映射在 `$script:GameList`（仅含游戏进程，进程名、CPU、I/O 优先级）。
- 底层读写 `Set-GamePriority` / `Remove-GamePriority`；菜单封装 `Set-AllGamePriorities` / `Remove-AllGamePriorities` / `Set-CustomGamePriority` / `Remove-CustomGamePriority`（`Set-CustomGamePriority` 用 `[int]::TryParse` 做输入校验）。

### 6.2b 游戏列表加载（`Import-GameList`）
- **此前缺陷（已修复）**：模块在末尾调用了 `Import-GameList` 却从未定义该函数，导致 `$script:GameList` 恒为 `$null`、游戏优先级与相关性优化全部失效。现已补齐该函数并在模块加载时调用。
- 读取与模块同目录的 `games.json`（`$script:GameListFile`），逐条校验：
  - `Name` / `Process` 不得为空；
  - `Cpu` ∈ 1..6（Idle=1 … Realtime=6），`Io` ∈ 0..3（VeryLow=0 … High=3）；
  - 非法项记录日志并 `continue` 跳过，不阻断其余项。
- 文件不存在 / 内容为空 / JSON 解析失败 / 解析后无有效项时，回退到 `$script:GameListDefault`（内置 12 项兜底），保证工具在缺文件或坏文件情况下仍可运行。

### 6.3 英雄联盟 Cross 清理
- `Find-LoLPath`：多源探测安装目录（WeGame 默认目录、Riot 默认路径、WeGame 注册表、`config.json`、系统卸载项），用 `Test-LoLCrossFolder` 判定 `Cross` 子目录是否存在，返回首个命中；仅扫本地固定磁盘，失败回退 `Get-PSDrive`。
- `Clear-LoLCrossFolder`：找到路径（自动探测失败可手动输入）→ 检测 League 进程是否运行（占用致删除失败）→ **只统计 Cross 目录内项目数量，不逐项列出**：为空则提示"已干净"直接返回，非空则确认后删除 → 仅汇总失败项（不展示剩余内容）。

### 6.4 日志与 TUI
- `Write-Log`：写 `src/optimizer.log`，UTF-8 无 BOM，写失败不影响主流程。
- `Write-Status`：同时写日志+控制台；`-Silent` 时只写日志。
- `Get-DisplayWidth`：按 CJK / 全角字符宽度计算显示宽度，用于 `Show-TitleBox` 中文对齐。

### 6.5 游戏电源计划（主菜单 `[5]`）
- `New-GamePowerPlan`：用 `powercfg /duplicatescheme` 复制内置"高性能"模板（固定 GUID `8c5e7fda-...`，**跨语言环境**可用）创建名为 `游戏专用高性能` 的方案，应用 USB / 处理器电源管理优化并激活；已存在则幂等复用。
- `Remove-GamePowerPlan`：按名称提取 GUID 定位；若该方案正被使用，先切到"平衡"（`381b4222-...`）再删除；找不到不报错。
- 注意：`powercfg` 需管理员权限，但不依赖 WMI，故 PowerShell 7+ 下也能直接运行。

---

## 7. 配置常量（位于 `src/scripts/core/Config.ps1` 顶部"配置区"）

| 变量 | 值 | 说明 |
|------|-----|------|
| `$script:WmiFilterName` | `SGuardProcessCreated` | 反作弊事件筛选器名 |
| `$script:WmiConsumerName` | `SGuardOptimizerConsumer` | 反作弊命令行消费者名 |
| `$script:WmiNamespace` | `root\subscription` | WMI 订阅命名空间 |
| `$script:WmiScriptPath` | `<模块目录>\SetAntiCheatOptimizer.ps1` | 回调目标（用 `$PSScriptRoot`） |
| `$script:GameWmiFilterName` | `GameProcessCreated` | 游戏相关性订阅筛选器名 |
| `$script:GameWmiConsumerName` | `GameAffinityOptimizerConsumer` | 游戏相关性订阅消费者名 |
| `$script:RegPath` | `HKLM:\...\Image File Execution Options` | IFEO 根 |
| `$script:GameList` | 12 项游戏（外置 `games.json`） | 名称、进程名、CPU、I/O 优先级（不含反作弊）；模块加载时由 `Import-GameList` 填充，缺失/解析失败时回退 `$script:GameListDefault` |
| `$script:GameListFile` | `<数据目录>\games.json` | 外置游戏列表路径。优先使用 `$env:GameOptimizerDataDir`（安装目录只读场景，由 GUI / NSIS 设为 `LocalAppData\GameOptimizer`），否则回退模块同目录 `Join-Path $PSScriptRoot "games.json"` |
| `$script:GameListDefault` | 12 项兜底（哈希表数组） | `games.json` 不可用时的回退列表，字段与 `games.json` 项一致 |
| `$script:AntiCheatProcessSettings` | SGuard/SGuard64/SGuardSvc64 → Idle（可被 `games.json` 的 `AntiCheat` 段覆盖） | 运行时优化目标；外置后支持增删新反作弊进程，无需改源码 |
| `$script:GamePowerPlanName` | `游戏专用高性能` | 游戏电源计划名（创建/删除标识） |
| `$script:HighPerformancePlanGuid` | `8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c` | 内置"高性能"方案固定 GUID |
| `$script:LogFile` | `<数据目录>\optimizer.log` | 共享日志。路径规则同 `GameListFile`（优先 `$env:GameOptimizerDataDir`，否则模块同目录） |

---

## 8. 函数索引（导出的 38 个）

通用：`Write-Log` `Test-Admin` `Initialize-Console` `Write-Status`
运行时优化：`Optimize-RunningProcess` `Assert-WindowsPowerShell` `Optimize-GameAffinity`
WMI 订阅：`Remove-WMISubscriptionInternal` `Remove-WMISubscription` `New-WMISubscription` `Remove-GameAffinityWmiSubscriptionInternal` `Remove-GameAffinityWmiSubscription` `New-GameAffinityWmiSubscription`
快捷方式：`New-DesktopShortcut`
电源计划：`New-GamePowerPlan` `Remove-GamePowerPlan`（辅助 `Find-GamePowerPlanGuid` `Set-GamePowerPlanSettings`）
IFEO 注册表：`Set-GamePriority` `Remove-GamePriority`
英雄联盟：`Find-LoLPath` `Test-LoLCrossFolder` `Clear-LoLCrossFolder`
TUI：`Show-Line` `Show-TitleBox` `Show-GameList` `Set-AllGamePriorities` `Set-CustomGamePriority` `Show-SetSingleGameMenu` `Remove-AllGamePriorities` `Remove-CustomGamePriority` `Show-DeleteSingleGameMenu` `Show-GamePriorityMenu` `Show-GameAffinityMenu` `Show-AntiCheatAutoMenu` `Show-GamePowerPlanMenu` `Show-MainMenu` `Invoke-OptimizeAndExit` `Read-MenuInput`（菜单输入辅助，支持 ESC 中断） `Show-About`（关于/捐赠信息）
一键全开：`Enable-AllOptimizations`（顺序应用全部优化；CLI 用 `-OneClickOptimize`，GUI 自动优化页"一键全开"按钮）
GUI 支持：`Get-OptimizerStatus` `Get-GamePriorityState`（只读状态查询，供 GUI 状态轮询）

> **实现分布**：上述函数分别位于 `src/scripts/core/` 下的 `Config.ps1`/`Common.ps1`/`Business.ps1`/`Tui.ps1` 片段，由 `GameOptimizer.Core.psm1` 点源聚合后统一导出。
> 导出函数现共 39 个。多个交互函数在 GUI 静默调用时支持 `-Silent` 开关（跳过 `Clear-Host`/`Read-Host`/标题框）：`Set-AllGamePriorities`、`Remove-AllGamePriorities`、`Set-CustomGamePriority`、`Remove-CustomGamePriority`、`New-GamePowerPlan`、`Remove-GamePowerPlan`、`Clear-LoLCrossFolder`。`Enable-AllOptimizations` 亦支持 `-Silent`。`Show-About` 为纯展示型菜单（不修改系统）。
> 注：`*Internal` 后缀函数为模块内部辅助函数（如 `Remove-WMISubscriptionInternal`、`New-WmiSubscriptionInternal`），**未导出**；索引中仅作逻辑归属说明。

---

## 9. 如何验证 / 测试

- **一键测试**：双击 `build\test.bat`（建议管理员运行）。脚本会用 PowerShell 5.1 导入核心模块、对四个只读查询开关做 20 秒超时防挂起回归、并校验 `games.json`；结果写入 `build/test_result.txt`。
- **手动模块导入**：用 PowerShell 5.1 运行
  `Import-Module .\src\scripts\GameOptimizer.Core.psm1 -Force`，应无报错并导出 39 个函数。
- **查看 WMI 订阅状态**（5.1 或 7 的 CIM）：
  ```powershell
  $ns='root/subscription'
  Get-CimInstance -Namespace $ns -ClassName __EventFilter
  Get-CimInstance -Namespace $ns -ClassName CommandLineEventConsumer
  Get-CimInstance -Namespace $ns -ClassName __FilterToConsumerBinding
  ```
- 端到端：双击 `src\启动优化工具.bat` → 菜单 `[1]`→`[1]` 建反作弊订阅（或 `[6]`→`[1]` 建游戏相关性订阅）→ 启动游戏/反作弊观察是否被自动优化 → 用各自子菜单 `[2]` 删除订阅。

---

## 10. 改动须知（Do / Don't）

- **Do**：新增/修改业务逻辑只动 `src/scripts/GameOptimizer.Core.psm1` 与 `src/scripts/SetAntiCheatOptimizer.ps1`；改完用 5.1 验证导入。
- **Do**：增删游戏只需编辑 `src/scripts/games.json`（`Name`/`Process`/`Cpu`(1-6)/`Io`(0-3)），无需改 PowerShell 源码，重载模块即生效；改完用 `Import-GameList` 的日志确认项数。
- **Do**：保持 `Export-ModuleMember` 与函数定义同步（新增对外函数要显式导出）。
- **Don't**：不要在非 5.1 环境下用 `Get-WmiObject` 系列；不要删除 `| Out-Null` 导致对象 dump；不要退化 `Set-CustomGamePriority` 的 `TryParse` 校验。
- **Don't**：不要让 `src\启动优化工具.bat` 与 `src\scripts\SetAntiCheatOptimizer.ps1` 分离。
- **Don't**：不要给 GUI 启用 `PublishSingleFile=true`——单文件打包会导致 WPF `HwndSubclass` 在窗口子类化时 `DllNotFoundException`（事件 1000/1026，异常码 0xc000041d）杀进程；保持 `SelfContained=true` 多文件发布。
- **Don't**：不要在 `MainWindow.xaml` 用相对 pack URI 引用 `AppIcon.ico`（单文件安装下会解析为 null 触发 XamlParseException）；窗口图标必须在代码后置中按绝对路径加载。

---

## 11. WinUI 3 重构（进行中，P0~P5 已完成）

仓库正处于 PowerShell → WinUI 3/C# 的分阶段重构（见 `docs/refactor-execution-plan.md`；P0~P5 报告在同目录）。**P6 之前，第 1~10 节描述的 PowerShell 应用仍是面向用户的产品**；本节描述新增的 C# 解决方案。

### .NET 10 解决方案（`GameOptimizer.slnx`）

```
src/
  GameOptimizer.Core/      领域模型、用例（设置/IFEO 优先级/即时优化/亲和性/WMI 订阅/电源计划/Cross 清理/快捷方式/
                           一键全开编排/订阅刷新）、状态查询、统一文件日志（net10.0，零 Windows 依赖；internal 逻辑对 Core.Tests 开放）
  GameOptimizer.Windows/   适配器实现：注册表（IfeoPriorityStore/PowerPlanStateStore）、WMI（检查器/订阅管理器）、
                           powercfg（PowerPlanAdapter，OEM 解码）、进程（WindowsProcessController）、
                           路径探测（LoLPathProber）、快捷方式（COM）；ProgramData 数据目录与 ACL 加固
                           （net10.0-windows10.0.19041.0）
  GameOptimizer.Worker/    无界面 Worker（WMI 回调目标 + 维护命令：optimize-anticheat / optimize-game-affinity /
                           migrate-wmi / uninstall / selfcheck / 版本输出；退出码 0=成功 1=失败 2=用法错误）
  GameOptimizer.App/       WinUI 3 unpackaged 桌面应用（requireAdministrator，MVVM + DI 组合根）：
                           NavigationView 导航壳 + 六页面（状态总览/自动优化/游戏优先级/其他工具/日志/关于，Pages/ 下、
                           根命名空间代码后置），页面为 DI 单例；系统访问全部经 Core 用例
  Installer/GameOptimizer.nsi   新 NSIS 安装脚本（自包含 Windows App SDK Runtime + icacls ACL 加固）
tests/
  GameOptimizer.Core.Tests/     纯 .NET 单测（dotnet test 直接跑）
  GameOptimizer.Windows.Tests/  真实系统集成测试，GAMEOPTIMIZER_ITEST=1 门控（隔离 VM 跑）
```

依赖方向：`App/Worker → Core + Windows`，`Windows 实现 Core 接口`，Core 不引用 WinUI/WMI/注册表。系统级操作的
所有权语义（IFEO 快照/精确恢复、WMI 三要素与精确名称、电源计划原方案记录/恢复、games.json 迁移备份）与 PowerShell 版
P1 报告一致；优化功能的用例→适配器映射见 `docs/refactor-p3-report.md` §1；页面交互与一键全开语义见
`docs/refactor-p5-report.md`。

### 构建与测试

```powershell
dotnet build GameOptimizer.slnx -c Release        # 必须零警告零错误
dotnet test GameOptimizer.slnx -c Release         # Core 123 项 + Windows 16 项（集成组自动跳过）
pwsh scripts/build-winui.ps1                      # build + test + publish + NSIS 全链路
```

注意：
- SDK 由 `global.json` 固定 10.0.400；平台统一 x64（`Directory.Build.props` 只作用于新 `GameOptimizer.*` 项目，旧 GuiHost 不受影响）。
- **XAML 代码后置类必须放根命名空间 `GameOptimizer.App`**：嵌套子命名空间（如 `.Views`）+ 复杂 x:Bind 模板会触发 WinAppSDK 2.5.1 XAML 编译器 pass1 静默失败（0 字节 .g.cs，无 MSBuild 报错），详见 `docs/refactor-p2-report.md` §2。
- **x:Bind 工程约束（P5 实测）**：x:Bind 函数绑定必须是实例方法（静态报 CS0176）；x:Bind 引用的属性不能是 `const`；ContentDialog 子类不要用 `init`-only 属性（XamlTypeInfo 赋值报 CS8852）。App 报错时 XAML 编译器会连带输出 `WMC9999` 噪音，先修 C# 错误再看。
- **UI 线程纪律（P5）**：所有系统操作经 `Task.Run` 异步执行，每页 `IsBusy` 独占闸门防重入；开关回填以"值与已知系统状态一致"守卫忽略，忽略时强制 INPC 通知回正控件；窗口关闭经 `UiBusyTracker` 延迟至在途操作完成（不打断系统写入一半）。
- 机器级数据目录为 `%ProgramData%\GameOptimizer`（SYSTEM/Administrators 完全控制、Users 只读）；Worker 日志在 `logs/worker.log`、GUI 日志在 `logs/gui.log`。

---

<!-- CODEGRAPH_START -->

## CodeGraph

In repositories indexed by CodeGraph (a `.codegraph/` directory exists at the repo root), reach for it BEFORE grep/find or reading files when you need to understand or locate code:

- **MCP tool** (when available): `codegraph_explore` answers most code questions in one call — the relevant symbols' verbatim source plus the call paths between them, including dynamic-dispatch hops grep can't follow. Name a file or symbol in the query to read its current line-numbered source. If it's listed but deferred, load it by name via tool search.
- **Shell** (always works): `codegraph explore "<symbol names or question>"` prints the same output.

If there is no `.codegraph/` directory, skip CodeGraph entirely — indexing is the user's decision.
<!-- CODEGRAPH_END -->
