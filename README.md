# 鱼腥味的游戏优化工具箱 v3.0.0

![GitHub last commit](https://img.shields.io/github/last-commit/vdavidyang/GameOptimizer) ![GitHub license](https://img.shields.io/github/license/vdavidyang/GameOptimizer)

一个用于优化游戏性能的 Windows 脚本，通过调整**游戏/反作弊进程**的 CPU 优先级与 I/O 优先级、并将其绑定到指定 CPU 核心，来减少游戏卡顿问题，提升LOW帧。

## 目录
- [功能特性](#-功能特性)
- [支持游戏](#-支持游戏)
- [快速开始](#-快速开始)
- [主菜单功能](#-主菜单功能)
- [近期更新](#-近期更新)
- [使用说明](#-使用说明)
- [优化原理](#-优化原理)
- [常见问题](#-常见问题)

## ✨ 功能特性

- 🚀 **通用兼容**：支持多款热门游戏一键优化
- ⚡ **性能优化**：有效减少游戏突然卡顿现象
- 🔁 **自动优化**：通过 WMI 永久事件订阅，反作弊进程一启动即自动降优先级，免值守
- 🧲 **游戏 CPU 相关性优化**：通过独立 WMI 永久订阅，游戏进程一启动即自动绑定"除 CPU 首核外的所有核心"，把游戏与系统/后台进程隔离到不同核心，减少资源争抢
- 🔒 **安全可靠**：不修改游戏文件，仅调整系统调度规则（注册表 IFEO / WMI 订阅）
- 🔋 **游戏电源计划**：一键创建"游戏专用高性能"电源方案（关闭 USB 节能、锁定处理器状态），亦可随时删除还原
- 📌 **便捷使用**：自动生成桌面快捷方式，操作简单
- 🧹 **Cross 清理**：一键清理英雄联盟 Cross 文件夹缓存，缓解客户端异常

## 🎮 支持游戏

| 游戏 | 进程名 |
| --- | --- |
| 英雄联盟 | `League of Legends.exe` |
| 穿越火线 | `crossfire.exe` |
| 无畏契约（WeGame / 官方版） | `VALORANT-Win64-Shipping.exe` / `VALORANT.exe` |
| 三角洲（WeGame / 官方版） | `DeltaForce-Win64-Shipping.exe` / `DeltaForceClient-Win64-Shipping.exe` |
| 枪神纪 | `TPS.exe` |
| 界外狂潮 | `FragPunk.exe` |
| 守望先锋 | `Overwatch.exe` |
| CS2 | `cs2.exe` |
| 暗区突围 | `UAgame.exe` |
| 永劫无间 | `NarakaBladepoint.exe` |

*其他游戏需求？欢迎提交 Issue、自行修改源码或联系作者。游戏的进程优先级还可在菜单 [3] 中自定义添加。*

## ⚙️ 系统要求
- ✅ Windows 10 / 11 64 位
- ✅ 必须**以管理员权限**运行（注册表 IFEO、WMI `root\subscription`、进程优先级设置均需要）
- ✅ 核心逻辑依赖 **Windows PowerShell 5.1**；若在 PowerShell 7+ 下运行，入口脚本会自动重启到 5.1，**无需手动切换**
- ❌ 不支持 Windows 7

## 📥 快速开始

### 下载安装
1. 下载最新版本：[Release 页面](https://github.com/vdavidyang/GameOptimizer/releases)
2. 下载 `GameOptimizer-<版本>-Setup.exe` 安装版：双击运行（需管理员权限），自动安装 GUI 程序、脚本版入口并写入**用户级**环境变量 `GameOptimizerDataDir`（`HKCU`，无需管理员即可写入，卸载无系统残留）。
3. 安装完成后从开始菜单 / 桌面快捷方式启动 GUI；或进入安装目录双击 `启动优化工具.bat` 使用脚本版（脚本会自动请求管理员权限并切换到 Windows PowerShell 5.1）。
4. 在菜单中按需设置，并按提示完成设置。

> 当前仅提供 NSIS 安装包（`Setup.exe`）一种分发形式，安装即包含 GUI 与脚本版全部文件。

### 推荐设置（一次配置，长期生效）
1. 菜单 [1] → 开启自动优化：之后反作弊进程一启动就被自动降优先级
2. 菜单 [6] 开启**游戏进程 CPU 相关性自动优化**：游戏一启动就被自动绑定到除 CPU 首核外的核心
3. 菜单 [3] 设置游戏的**注册表优先级**：系统级持久生效
4. 菜单 [7] 创建**桌面快捷方式**，方便日常一键调用

### 日常使用
每次启动游戏后，若未开启自动优化，可双击桌面 `鱼腥味的游戏优化工具箱` 快捷方式（或 `src\启动优化工具.bat`）执行菜单 [2] 立即优化。

## 🖥️ 主菜单功能

运行 `src\启动优化工具.bat` 后显示主菜单：

| 选项 | 功能 |
| --- | --- |
| `1` | **开启/关闭反作弊进程自动优化**（子菜单）：进入后可 `[1]` 创建 / `[2]` 删除 WMI 永久事件订阅（监听 `SGuard*` 进程创建，自动回调降优先级） |
| `2` | **立即优化当前反作弊进程**：对当前正在运行的反作弊进程即时降优先级 |
| `3` | **游戏进程优先级优化**：批量设置、单项设置 / 删除、自定义添加（仅游戏进程） |
| `4` | **清理英雄联盟 Cross 文件夹**：多源探测安装目录后清理缓存 |
| `5` | **创建/删除游戏专用电源计划**（子菜单）：进入后可 `[1]` 新建 / `[2]` 移除"游戏专用高性能"方案 |
| `6` | **游戏进程CPU相关性优化**：创建 / 关闭独立 WMI 永久事件订阅，将游戏进程绑定到除 CPU 首核外的所有核心（亦支持立即优化） |
| `7` | **创建桌面快捷方式** |
| `A` | **一键全开优化**：顺序应用全部优化（反作弊自动优化 + 立即优化 + 游戏优先级 + 相关性 + 电源计划），适合快速部署 |
| `Q` | 退出（菜单输入时按 **ESC** 可取消当前输入） |

## 🛠️ 使用说明

详细使用教程请参阅：[使用指南](./docs/使用指南.pdf)

## 🔧 优化原理

| 操作目标 | 实现方式 | 效果 |
| --- | --- | --- |
| 游戏进程优先级 | 通过注册表 IFEO 写入 `CpuPriorityClass`（高）+ `IoPriority`（高） | 减少系统资源争夺 |
| 反作弊进程限制 | 由 WMI 永久订阅在进程启动后强制设为 `Idle` 优先级并绑定到 CPU 末核 | 反作弊进程一启动即自动优化，降低后台占用，避免与游戏抢资源 |
| 游戏进程 CPU 相关性 | 由独立 WMI 永久订阅在游戏进程启动后强制设置 CPU 亲和性（排除 CPU 首核） | 将游戏进程与系统/后台进程分散到不同核心，降低上下文切换与缓存争抢 |
| 游戏电源计划 | 新建"游戏专用高性能"方案：关闭 USB 选择性暂停 / USB3 链接节能、锁定最小/最大处理器状态、禁用节流与异类调度 | 减少节能降频与设备挂起导致的卡顿 |

> 所有优化**仅调整系统调度规则与注册表**，不注入、不修改任何游戏内存或文件。

## ⚠️ 注意事项

- `src\启动优化工具.bat` 与 `src\scripts\SetAntiCheatOptimizer.ps1` **必须保持同目录**（`.bat` 通过 `%~dp0scripts\...` 引用）。
- 删除 / 移动脚本后请务必重新部署 WMI 永久订阅（菜单 [1] → 关闭 → 开启），否则自动优化会断链。
- 本脚本不会注入或修改任何游戏内存 / 文件。
- 优化效果因硬件配置可能有所差异。
- 使用前建议关闭其他优化工具避免冲突。

## 🛡️ Windows Defender / 杀软排除说明

本工具会修改注册表（IFEO）、创建 WMI 永久订阅、调整进程优先级与电源计划，部分杀毒软件（尤其 Windows Defender）可能将其**误报为病毒或隔离**（这是误报，并非真实威胁）。当前未做 Authenticode 签名，可通过将工具目录加入 Defender **排除项**来降低被拦截、被删的概率。

> 说明：排除项只能消除“发布者未知 / 文件被隔离”这类信任问题；**无法绕过** Defender 对“修改系统调度 / 注册表”等行为本身的启发式提示，遇到时请确认后允许。若后续在 CI 中对分发文件做了 Authenticode 签名，可优先用签名替代排除项。

### 方法一：PowerShell（以管理员运行）

```powershell
# 将整个工具目录加入排除（推荐，路径按实际解压位置修改）
Add-MpPreference -ExclusionPath "E:\VSCodeProjects\GameOptimizer\src"

# 若只想排除具体脚本，可分别添加：
Add-MpPreference -ExclusionPath "E:\VSCodeProjects\GameOptimizer\src\scripts\GameOptimizer.Core.psm1"
Add-MpPreference -ExclusionPath "E:\VSCodeProjects\GameOptimizer\src\scripts\SetAntiCheatOptimizer.ps1"
```

### 方法二：Windows 安全中心（GUI）

1. 打开 **Windows 安全中心** → **病毒和威胁防护**
2. 点击“病毒和威胁防护”设置下的 **管理设置**
3. 滚动到 **排除项** → 点击 **添加或删除排除项** → **添加排除项** → **文件夹**
4. 选择工具解压目录（如 `GameOptimizer\src`），确认

### 验证排除已生效

```powershell
Get-MpPreference | Select-Object -ExpandProperty ExclusionPath
```

> 注意：排除目录会降低该目录的实时防护强度，**仅对你完全信任的目录**添加。

## 🔨 开发者：构建与测试

GUI 为 WPF (.NET 8) 自包含（多文件）程序，构建与验证脚本位于仓库 `build/` 目录：

| 脚本 | 作用 |
| --- | --- |
| `build\build.bat` | **双击运行**：还原依赖并对 GUI 做 `dotnet publish` 自包含（多文件）发布（win-x64），随后调用 NSIS 生成安装包 |
| `build\test.bat`  | **双击运行**（建议以管理员运行）：验证核心模块导入、四个只读查询开关不挂起、games.json 可解析 |
| `build\GameOptimizer.nsi` | NSIS 安装脚本（免签名 exe）；由 `build.ps1` 以 `/DVERSION=x.y.z` 与 `/DROOT=<repo>` 传入后调用 `makensis.exe` 生成 `build\GameOptimizer-<版本>-Setup.exe` |

- 构建产物：`src\GuiHost\bin\Release\net8.0-windows\win-x64\publish\`（自包含多文件，含 `GameOptimizer.GuiHost.exe` 与 `scripts/*.ps1`、`.psm1`、`scripts/core/*.ps1`、`games.json`、`AppIcon.ico` 同目录）。发布后自动删除非中文（`zh` 外）语言卫星程序集以减小体积。
- 安装包会把 GUI 程序与脚本版入口安装到 `C:\Program Files\GameOptimizer`，并写入**用户级**环境变量 `GameOptimizerDataDir=%LocalAppData%\GameOptimizer`（CLI 版的可写数据目录）；GUI 版自行注入该变量不受影响。
- 测试逻辑（`build\test.ps1`）：用 PowerShell 5.1 导入 `GameOptimizer.Core.psm1` 确认导出 39 个函数；对 `-QueryAntiCheatWmi / -QueryGameAffinityWmi / -QueryPowerPlan / -QueryGamePriority` 启动子进程并强制 20 秒超时，防止任何 `Read-Host` 挂起回归；结果写入 `build/test_result.txt`。
- 也可用命令行手动运行：`powershell -ExecutionPolicy Bypass -File build\build.ps1`（或 `build\test.ps1`）。
- ⚠️ **不要用 `PublishSingleFile=true`**：单文件打包会导致 WPF 在窗口子类化时抛出 `DllNotFoundException` 杀进程（事件 ID 1000/1026，异常码 0xc000041d）。当前为自包含多文件发布。

## 📝 近期更新

### 26.7.31
- 🐛 **修复游戏列表加载缺陷**：补齐此前缺失的 `Import-GameList` 函数，解决 `$script:GameList` 为 `$null`、导致游戏优先级 / 相关性优化全部失效的问题。
- 📦 **游戏列表外置**：将硬编码的游戏列表迁移至 `src\scripts\games.json`，支持直接编辑增删（含字段校验与兜底回退），无需改动 PowerShell 源码。
- 🛡️ **新增 Defender / 杀软排除说明**：因当前未做 Authenticode 签名，补充将工具目录加入排除项的方法，缓解误报与隔离。

### 26.8.06
- 🖥️ **GUI 游戏列表增强**：新增 / 编辑游戏弹出输入对话框（名称 / 进程名 / CPU 优先级 / I/O 优先级），并**自动保存**到 `games.json`（移除独立"保存"按钮）。
- 📐 **列表项布局统一**：游戏列表每项占满列表宽度，固定三列（名称 / 进程·优先级信息 / 开关）且高度一致。
- 🔨 **新增构建与测试脚本**：`build\build.bat`（双击发布 GUI exe）、`build\test.bat`（双击验证模块导入与查询不挂起），方便自行构建测试。
- 📦 **改用 NSIS 安装包**：弃用 MSIX，分发统一为 `GameOptimizer-<版本>-Setup.exe`；安装到 `C:\Program Files\GameOptimizer` 并写入系统环境变量 `GameOptimizerDataDir`。
- 🐛 **修复单文件发布崩溃**：GUI 改为自包含**多文件**发布（移除 `PublishSingleFile`），修复单文件打包下 WPF 窗口子类化 `DllNotFoundException` 导致进程被杀（事件 1000/1026）的问题。

### 26.8.07
- 🧩 **核心模块物理拆分（消除"巨型模块 / 上帝文件"）**：原单体 `GameOptimizer.Core.psm1` 按职责拆为 `src/scripts/core/` 下的 `Config.ps1` / `Common.ps1` / `Business.ps1` / `Tui.ps1` 四个片段，由聚合模块点源加载并统一导出；对外仍保持单一 `Import-Module` 入口（CLI / GUI 零改动）。
- 🚀 **一键全开优化**：主菜单新增 `[A] 一键全开`，CLI 支持 `-OneClickOptimize`，GUI 自动优化页新增"一键全开（全部优化）"按钮，顺序应用全部优化。
- 🎮 **反作弊进程名外置**：反作弊进程（SGuard 等）转移至 `games.json` 的 `AntiCheat` 段，新增反作弊无需改源码；缺失时回退内置默认列表。
- 📜 **统一为 MIT 许可证**：核心脚本与入口脚本补充 MIT 许可证头，与仓库 `LICENSE` 一致。
- 🪪 **环境变量降风险**：NSIS 安装由写入系统级（`HKLM`）环境变量改为用户级（`HKCU`），降低攻击面与卸载残留。
- 📝 **日志轮转**：`optimizer.log` 超过 5MB 自动滚动归档，保留 3 份历史，避免长期运行日志膨胀。
- 🔧 **数据目录单一来源**：安装模式下数据目录（`GameOptimizerDataDir`）为唯一权威来源，缺失文件自动从模块目录复制，消除双来源歧义。

### 26.8.07（补丁）
- 🐛 **修复路径定位（模块化拆分遗留）**：由于 `core/*.ps1` 位于 `scripts/core/` 子目录，WMI 回调脚本路径与桌面快捷方式目标原误指向 `core/` 自身，现已回退一级正确指向 `scripts/SetAntiCheatOptimizer.ps1`，修复开启反作弊 / 游戏相关性自动优化时"找不到脚本文件"的错误。
- 🐛 **修复游戏优先级 Null 数组索引**：`Set-GamePriority` 引用了此前未定义的 `$script:CpuPriorityMap` / `$script:IoPriorityMap`，已在 `Config.ps1` 中补齐映射（CPU 1-6 / IO 0-3），修复开启游戏优先级优化时的 `NullArray` 报错。
- 📦 **修复 CI 仅脚本版打包**：`build-release.yml` 的 "仅脚本版" 压缩包原漏复制 `scripts/core/` 子目录，现已补上，确保聚合模块点源加载不失效。

### 26.8.07（UI）
- 🗂️ **GUI 页面整理**：原"Cross 清理"与"快捷方式"两个独立选项卡合并为"其他"页，界面更紧凑。
- ℹ️ **GUI 新增"关于"页**：展示作者信息（鱼腥味 / vdavidyang）、MIT 许可证、GitHub 主页链接与捐赠支持说明，并提供"GitHub 主页""捐赠支持"按钮一键打开浏览器。
- ℹ️ **TUI 新增关于/捐赠**：主菜单新增 `[H] 关于 / 捐赠支持`，展示作者信息、GitHub 地址与捐赠说明。

## ❓ 常见问题

**Q：会封号吗？**  
A：绝对安全！仅调整系统调度规则，不修改游戏文件，作者长期实测。

**Q：帧率提升明显吗？**  
A：多数用户反馈有效，实测可提升 10-20 帧，显著改善团战卡顿。

**Q：脚本报错怎么办？**  
A：请检查是否以管理员身份运行；若提示 PowerShell 相关错误，请确认入口脚本已自动切换到 Windows PowerShell 5.1。仍无法解决可提交 Issue 反馈，并附上 `src\optimizer.log` 日志。

**Q：杀毒软件报毒？**  
A：因涉及注册表 / WMI 修改，部分杀软可能误报。请添加信任、将工具目录加入 Defender 排除项，或[查看源码](src/scripts/)验证安全性；详见上文「🛡️ Windows Defender / 杀软排除说明」。

## ⚠️ 免责声明

本脚本仅供学习和技术研究使用，作者不对使用此脚本导致的任何后果负责。使用本脚本即表示您已了解并接受相关风险。

## 📧 联系作者

- 邮箱：vdavidyang@gmail.com
- GitHub Issues: [提交问题](https://github.com/vdavidyang/GameOptimizer/issues)

## 📜 开源许可

本项目采用 [MIT License](./LICENSE) 开源协议。

---

**⭐ 如果这个项目对你有帮助，请给我一个 Star！**

---
