# 鱼腥味的游戏优化工具箱

![GitHub last commit](https://img.shields.io/github/last-commit/vdavidyang/GameOptimizer) ![GitHub release](https://img.shields.io/github/v/release/vdavidyang/GameOptimizer) ![GitHub license](https://img.shields.io/github/license/vdavidyang/GameOptimizer)

一个用于优化游戏性能的 Windows 桌面工具（WinUI 3 / .NET 10），通过调整**游戏 / 反作弊进程**的 CPU 优先级与 I/O 优先级、绑定 CPU 亲和性、创建游戏专用电源计划，减少系统与后台进程对游戏资源的争抢，以缓解游戏卡顿、改善 LOW 帧表现。实际效果取决于硬件配置与游戏环境，详见[注意事项](#-注意事项)。

## 目录
- [功能特性](#-功能特性)
- [支持游戏](#-支持游戏)
- [系统要求](#-系统要求)
- [快速开始](#-快速开始)
- [界面说明](#-界面说明)
- [数据与日志](#-数据与日志)
- [升级与卸载](#-升级与卸载)
- [优化原理](#-优化原理)
- [注意事项](#-注意事项)
- [Windows Defender / 杀软排除说明](#-windows-defender--杀软排除说明)
- [验证下载的安装包](#-验证下载的安装包)
- [开发者：构建与测试](#-开发者构建与测试)
- [常见问题](#-常见问题)
- [工程文档索引](docs/README.md)

## ✨ 功能特性

- 🚀 **通用兼容**：支持多款热门游戏，可在界面中自由增删游戏列表
- ⚡ **性能优化**：调整优先级与亲和性，减少后台与系统进程对游戏资源的争抢
- 🔁 **自动优化**：通过 WMI 永久事件订阅，反作弊进程一启动即自动降优先级，免值守
- 🧲 **游戏 CPU 相关性优化**：独立 WMI 永久订阅，游戏进程一启动即自动清除其当前 CPU 亲和性掩码中的 CPU 首核位（其余核心保持系统分配不变），减少游戏与首核上中断 / 后台工作的争抢
- 🔒 **不动游戏本体**：不修改游戏内存与文件，仅调整系统调度规则（注册表 IFEO / WMI 订阅 / 电源计划），各项修改均可随时还原
- 🔋 **游戏电源计划**：一键创建"游戏专用高性能"电源方案（关闭 USB 节能、锁定处理器状态），亦可随时删除还原
- 🔄 **游戏退出自动还原电源计划**（默认关）：独立 WMI 退出事件订阅，已配置游戏进程**全部**退出且当前是本工具游戏方案时，自动恢复游戏前使用的方案（原方案记录不可用则回退内置“平衡”）；崩溃 / 强杀漏触发时保持现状，下次游戏启动或手动关闭收敛
- 🧹 **Cross 清理**：清理英雄联盟 Cross 缓存（先显示目标与条目数，确认后才删除），缓解客户端异常
- 📊 **状态透明**：所有开关展示系统真实状态，操作结果与失败均写入日志页可查
- 🕒 **优化事件面板**：无人值守的 WMI 回调跑在看不见的系统会话里，其最近结局（时间 / 操作 / 目标进程 / PID / 结果）按"一次游戏启动"的近似会话卡片列出（卡片摘要列出目标与结局计数），可一键隐藏 PID 后截图反馈
- 🩺 **一键自检诊断报告**：只读检查 WMI 订阅三要素与内容归属（回调是否指向当前 Worker / 是否为同名外部订阅）、IFEO 备份与逐游戏归属（外部值 / 漂移）、电源计划（含同名冲突）、Worker 可达性与数据目录 ACL，一键生成可复制的报告（可脱敏用户名与路径），不必逐个翻日志——冲突只报告，不自动接管
- 🏥 **健康中心 / 一键修复**：诊断发现的问题（订阅三要素损坏 / 内容漂移、数据目录 ACL 漂移）可一键生成修复计划，逐项勾选确认后修复并自动复检；每项展示目标、问题、动作、影响与回滚方式，不会自动执行
- 💾 **全量状态快照 / 恢复（命令行）**：一条命令把本工具的全部系统状态（配置 / IFEO 优先级 / WMI 订阅 / 电源计划）导出为版本化 JSON 快照，升级、重装或排障后可按快照恢复或核对（支持 `--dry-run` 预览）；恢复只走既有的所有权 / 事务路径，外部写入不会被误删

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
| CSGO2 | `cs2.exe` |
| 暗区突围 | `UAgame.exe` |
| 永劫无间 | `NarakaBladepoint.exe` |

反作弊进程默认覆盖 `SGuard` / `SGuard64` / `SGuardSvc64`。

*其他游戏需求？可直接在"游戏优先级"页新增（名称 / 进程名 / CPU 优先级 / I/O 优先级），
也可以点"添加预设"从内置预设库勾选批量加入（覆盖常见游戏与反作弊进程），也可以用"导出配置 / 导入配置"在多台机器之间搬运整份列表，或提交 Issue。*

## ⚙️ 系统要求

- ✅ Windows 10 / 11 64 位（10.0.19041 及以上）
- ✅ 启动时需同意 **UAC 管理员提权**（注册表 IFEO、WMI `root\subscription`、进程优先级与电源计划均需要）
- ✅ 免安装 .NET 运行时：安装包内置自包含运行时，安装即用
- ❌ 不支持 Windows 7 / 8、32 位系统

## 📥 快速开始

1. 下载最新版本：[Release 页面](https://github.com/vdavidyang/GameOptimizer/releases)
2. 下载 `GameOptimizer-<版本>-Setup.exe` 安装包：双击运行（管理员权限），全新安装的默认目录为 `C:\Program Files\GameOptimizer`（从旧版覆盖升级时沿用原安装目录）
3. 从开始菜单或桌面快捷方式启动 **GameOptimizer**（首次启动会弹出 UAC 提权确认）
4. 在界面中按需设置：

> 逐步操作教程见 [使用指南](./docs/使用指南.md)。

### 推荐设置（一次配置，长期生效）
1. **自动优化**页 → 开启"反作弊进程自动优化"：之后反作弊进程一启动就被自动降优先级并绑定最后一个 CPU 核心
2. **自动优化**页 → 开启"游戏进程 CPU 相关性自动优化"：游戏一启动就被自动清除 CPU 首核绑定（其余核心保持系统原本的分配）
3. **游戏优先级**页 → "全部写入"：为游戏进程写入 IFEO 注册表优先级（系统级持久生效）
4. **自动优化**页 → "一键全开"：顺序应用以上全部优化 + 立即优化 + 电源计划，适合快速部署

### 日常使用
未开启自动优化时，可在**自动优化**页点"立即优化反作弊进程"；游戏列表与各项开关按需调整即可，无需重启系统。

同一台机器**只允许运行一个实例**：重复双击会提示"已在运行"并退出（避免两次启动同时改写系统状态）。启动后立刻关闭窗口时，窗口会等后台的系统状态核对完成再自动关闭，避免把订阅写入截断在中间。

## 🖥️ 界面说明

主窗口为左侧导航 + 页面布局：

| 页面 | 功能 |
| --- | --- |
| **状态总览** | 四个开关的系统真实状态、配置来源与游戏优先级的 IFEO 写入状态；一键刷新所有检测结果 |
| **自动优化** | 四个开关（反作弊订阅 / 游戏相关性订阅 / 游戏电源计划 / 游戏退出自动还原）+ "立即优化反作弊进程" / "立即优化游戏亲和性" + "一键全开"（含逐步进度与"撤销已应用步骤"） |
| **优化事件** | 无人值守回调的最近结局（时间 / 操作 / 目标 / PID / 结果），按约 2 分钟空闲窗口归成"一次游戏启动"的近似会话卡片，会话与卡片内条目都最新在前；"隐藏 PID"开关就地脱敏。本页只读，不改动任何系统状态 |
| **游戏优先级** | 游戏列表（增 / 删 / 改 / 从预设库批量添加，自动保存）、单游戏与全部写入 / 恢复 IFEO 优先级、配置导出（先预览导出内容）/ 导入（先预览差异），两者都在确认后才写盘，导入前还会自动备份原配置 |
| **其他工具** | 清理英雄联盟 Cross 缓存（自动探测或手动填写路径；先预览目标 / 条目数 / 大小，确认后才删除，链接一律跳过）；一键自检诊断报告（只读检查订阅 / IFEO 备份与归属 / 电源计划 / Worker / 目录 ACL，识别回调指向非当前 Worker、同名订阅、外部 IFEO 值与同名电源方案等冲突并只报告不接管，生成可复制文本，可脱敏）；健康中心 / 一键修复（诊断 → 修复计划 → 逐项勾选确认 → 执行 → 自动复检；不自动执行，无法自动修复的问题给出手工处置建议） |
| **日志** | `gui.log` / `worker.log` 末尾内容，一键打开日志目录 |
| **关于** | 当前版本、作者信息、MIT 许可证、GitHub 主页与捐赠说明；"检查更新"只查询 GitHub 上的公开版本号（不下载 / 不安装 / 不改动系统状态），可打开发布页查看新版本与 SHA-256 校验说明，另有默认关闭的"启动时自动检查更新"开关 |

> 开关显示的是**系统真实状态**：加载期间显示"检测中…"并禁用；操作完成后从系统重新查询回填，不会只改显示不改系统。
> 游戏优先级页的开关只代表**本工具写入**的 IFEO 优先级——其他工具或手工写入的值会标注"外部写入"、开关为关且不会被删除（详见[系统集成 · IFEO 优先级所有权](docs/system-integration.md#ifeo-优先级所有权)）。

## 📂 数据与日志

所有机器级配置与日志位于 `%ProgramData%\GameOptimizer`（SYSTEM / 管理员可写，普通用户只读）：

| 路径 | 内容 |
| --- | --- |
| `%ProgramData%\GameOptimizer\games.json` | 游戏 / 反作弊列表（带 `schemaVersion` 的根对象格式，可直接用文本编辑器修改） |
| `%ProgramData%\GameOptimizer\logs\gui.log` | 界面操作日志（含每次状态查询与修改结果） |
| `%ProgramData%\GameOptimizer\logs\worker.log` | 后台 Worker 日志（WMI 回调、旧订阅迁移、卸载清理） |
| `%ProgramData%\GameOptimizer\logs\optimize-events.jsonl` | 优化回调的结构化结局记录（一行一条 JSON），"优化事件"页读的就是它；与日志同样 5 MB 轮转 |
| `%ProgramData%\GameOptimizer\snapshots\` | 状态快照目录（`state-<时间戳>.json`，继承数据目录 ACL；见下文"状态快照与恢复"） |

后台的 `GameOptimizer.Worker.exe` 由 WMI 订阅在**系统上下文（Session 0）**中调用，不面向普通用户启动，因此不在开始菜单/桌面创建入口。

> "关于"页的更新检查开关是唯一的联网相关偏好：存于 `HKLM\SOFTWARE\GameOptimizer\UpdateCheck`（DWORD，默认关闭，卸载时随 `Software\GameOptimizer` 整键删除）。检查本身只对 GitHub Releases 发一次公开 `GET`，不带认证、Cookie 或任何本机标识，也不写任何系统状态。

### 状态快照与恢复（命令行）

在升级、换机或故障排查前，可用管理员 PowerShell 把本工具的全部系统状态导出为一份 JSON 快照，之后恢复或核对：

```powershell
cd "C:\Program Files\GameOptimizer\Worker"
.\GameOptimizer.Worker.exe export-state                 # 导出快照（默认写入 %ProgramData%\GameOptimizer\snapshots\）
.\GameOptimizer.Worker.exe verify-state <快照路径>      # 核对现网与快照是否一致（有差异退出码 1，可用于脚本）
.\GameOptimizer.Worker.exe restore-state <快照路径> --dry-run   # 预览恢复会做哪些事，不写任何系统状态
.\GameOptimizer.Worker.exe restore-state <快照路径>     # 按快照恢复（外部写入默认跳过，--include-foreign 显式包含）
```

恢复只走与界面开关相同的所有权 / 事务路径：IFEO 外部值不会被误删、订阅按事务替换（回调始终指向**当前安装**的 Worker，旧路径不会复活）、电源计划按固定 GUID 认领、配置写回前自动备份为 `games.json.Restore-<时间戳>.bak`。快照是结构化的事实记录（配置、IFEO 值、订阅 WQL 与回调命令行、电源计划状态），不含游戏文件、PID 与用户名；回调命令行含 Worker 安装路径，分享快照文件前请留意。字段明细见[数据与迁移 · 状态快照](docs/data-and-migrations.md#全量状态快照feat-06)。

## 🔄 升级与卸载

### 从旧版本（PowerShell / WPF 版）升级
直接运行新安装包覆盖安装即可，安装过程会自动：

1. **迁移 WMI 订阅**：把指向旧 PowerShell 脚本的订阅替换为指向 `GameOptimizer.Worker.exe` 的回调；迁移成功后才清理旧入口文件，失败则旧订阅与旧脚本原样保留（可在数据目录 `logs\worker.log` 查看原因）
2. **合并旧配置**：首次启动时把旧版用户级配置（`%LocalAppData%\GameOptimizer\games.json`，含旧版安装目录中的副本）合并进新的机器级配置目录；多份副本按进程名去重、较新者优先，冲突逐条记录；原文件改名备份为 `games.json.migrated-<用户>-<时间戳>.bak`（不删除）
3. 机器级配置已存在时跳过导入，不会覆盖现有设置

> 旧 `optimizer.log` 留在原位不迁移；新日志一律写入 `%ProgramData%\GameOptimizer\logs`。

### 卸载
从"设置 → 应用"或开始菜单卸载快捷方式执行（执行前请先关闭工具本身；安装 / 升级 / 卸载都会检测运行中的程序，交互模式提示关闭后重试，不会在运行中覆盖文件），卸载过程会：

1. **清理系统状态**（删除文件前，由 Worker 完成）：移除本工具创建的三条 WMI 订阅、按备份精确还原 IFEO 优先级、删除游戏专用电源计划并恢复原活动方案，最后再核对一次三条订阅确实已不存在
2. **清理失败则保留全部程序文件**（含后台 Worker）与卸载入口，并给出日志路径与重试说明——避免残留订阅指向一个已被删除的程序；修好原因后重跑卸载即可（清理步骤幂等）。确认要放弃修复能力才用 `"<安装目录>\Uninstall.exe" /FORCE`
3. 清理成功后删除安装目录、快捷方式、卸载注册表项（32 / 64 位视图都清）与 `HKLM\SOFTWARE\GameOptimizer`（电源计划记录、更新检查偏好），并清理旧版遗留的用户级环境变量 `GameOptimizerDataDir`
4. **询问是否删除用户数据**：`%ProgramData%\GameOptimizer`（游戏列表、日志）默认保留，选"是"才删除

## 🔧 优化原理

| 操作目标 | 实现方式 | 效果 |
| --- | --- | --- |
| 游戏进程优先级 | 通过注册表 IFEO 写入 `CpuPriorityClass`（高）+ `IoPriority`（高） | 减少系统资源争夺 |
| 反作弊进程限制 | 由 WMI 永久订阅在进程启动后强制设为 `Idle` 优先级并绑定到 CPU 末核 | 反作弊进程一启动即自动优化，降低后台占用，避免与游戏抢资源 |
| 游戏进程 CPU 相关性 | 由独立 WMI 永久订阅在游戏进程启动后清除其当前亲和性掩码的 CPU 首核位（其余核心保持系统分配） | 把游戏从首核移开，减少与首核上中断 / 后台工作的争抢 |
| 游戏电源计划 | 新建"游戏专用高性能"方案：关闭 USB 选择性暂停 / USB3 链接节能、锁定最小/最大处理器状态、禁用节流与异类调度 | 减少节能降频与设备挂起导致的卡顿 |
| 游戏退出还原 | 由独立 WMI 永久订阅监听已配置游戏的进程退出事件；全部退出且当前是游戏方案时恢复游戏前方案 | 退出游戏后自动回到原来的用电 / 性能策略，不必手工切换 |

> 所有优化**仅调整系统调度规则与注册表**，不注入、不修改任何游戏内存或文件；上表"效果"描述的是调度行为本身，实际收益取决于硬件配置、游戏类型与当时的后台负载。

## ⚠️ 注意事项

- IFEO 优先级需重启游戏（或系统）后才对已在运行的进程生效
- `games.json` 存在但读不到或已损坏时（被安全软件占用 / 内容损坏），自动优化会**暂停**，不会按内置默认列表去调整进程或重建订阅：状态页的来源行显示"配置不可读，自动优化已暂停"，原因写入 `logs\worker.log`；修复文件或在"游戏优先级"页重新保存后自动恢复（损坏的文件会先备份为 `games.json.Invalid-<时间戳>.bak`）
- 修改 `games.json` 后：在"游戏优先级"页保存或"添加预设"都会按新列表立即核对重建**已开启**的订阅（页面保存只核对**相关性订阅**，"添加预设"会同时核对**反作弊订阅**与相关性订阅；未开启的订阅不会被自动启用）；只有直接手工编辑 `games.json` 文件的变更要等下次启动的核对，或在自动优化页手动"关→开"
- 超过 64 个逻辑处理器的机器上，反作弊进程的"绑定末核"优化会被保守拒绝并如实提示（单一亲和性掩码无法跨处理器组）；游戏相关性优化仅清除 CPU 首核位
- 优化效果取决于硬件配置、游戏类型与后台负载，本工具不承诺普适的帧率提升数字；使用前建议关闭其他优化工具避免冲突

## 🛡️ Windows Defender / 杀软排除说明

本工具会修改注册表（IFEO）、创建 WMI 永久订阅、调整进程优先级与电源计划，部分杀毒软件（尤其 Windows Defender）可能将其**误报为病毒或隔离**（这是误报，并非真实威胁）。当前未做 Authenticode 签名，可通过将安装目录加入 Defender **排除项**来降低被拦截、被删的概率：

```powershell
# 将安装目录加入排除（推荐，路径按实际安装位置修改）
Add-MpPreference -ExclusionPath "C:\Program Files\GameOptimizer"

# 验证
Get-MpPreference | Select-Object -ExpandProperty ExclusionPath
```

> 说明：排除项只能消除“发布者未知 / 文件被隔离”这类信任问题；**无法绕过** Defender 对“修改系统调度 / 注册表”等行为本身的启发式提示，遇到时请确认后允许。若后续在 CI 中对分发文件做了 Authenticode 签名，可优先用签名替代排除项。

## 🔢 验证下载的安装包

每个 Release 由 CI 在打包后生成 `SHA256SUMS.txt`（安装包的 SHA-256 清单），与 `GameOptimizer-<版本>-Setup.exe` 一同发布在 Release 附件中。下载后可比对哈希，确认安装包与发布流水线产出的文件逐字节一致：

```powershell
# 计算下载文件的 SHA-256，与 SHA256SUMS.txt 中的值比对（忽略大小写即可）
Get-FileHash -Algorithm SHA256 .\GameOptimizer-<版本>-Setup.exe
```

> 口径说明：哈希校验能发现**下载损坏或被中途替换**的安装包；它**不构成来源保证**——清单与安装包发布在同一 Release，若发布渠道被攻破两者可能被一同替换。来源验证需要 Authenticode 签名，当前尚未实施（见 [开放风险登记表](docs/development/open-risks.md)）。

## 🔨 开发者：构建与测试

解决方案为 .NET 10（WinUI 3 unpackaged）：`GameOptimizer.App`（界面）、`GameOptimizer.Core`（用例与领域）、`GameOptimizer.Windows`（注册表 / WMI / 电源计划 / 进程 / 文件适配器）、`GameOptimizer.Worker`（无界面 WMI 回调与维护命令）。

```powershell
dotnet build GameOptimizer.slnx -c Release     # 必须零警告零错误
dotnet test  GameOptimizer.slnx -c Release     # Core / Windows / App / Worker 测试（集成组默认跳过）

# 一键全链路：build + test + publish（自包含 win-x64）+ NSIS 安装包
pwsh scripts/build-winui.ps1
# 产物：artifacts/publish/app、artifacts/publish/worker、dist\GameOptimizer-<版本>-Setup.exe
```

| 文件 | 作用 |
| --- | --- |
| `scripts/build-winui.ps1` | 构建 / 测试 / 发布 / 打包 NSIS（版本取 git tag，无 tag 回退 `1.0.0`） |
| `src/Installer/GameOptimizer.nsi` | NSIS 安装脚本：安装到 `$PROGRAMFILES64`（即 `C:\Program Files\GameOptimizer`，旧版覆盖升级沿用原目录）、加固 `%ProgramData%` ACL、运行中程序门禁、双视图注册表清理、升级迁移与卸载清理 |
| `scripts/check-repo-hygiene.ps1` | 仓库卫生门禁（禁止提交构建产物 / 临时日志） |
| `tests/GameOptimizer.Core.Tests` | 纯 .NET 单元测试（任何机器可跑） |
| `tests/GameOptimizer.App.Tests` | ViewModel 交互回归：内存假件驱动真实 Core 用例装配页面 ViewModel，不实例化 XAML、不触碰系统 |
| `tests/GameOptimizer.Windows.Tests` | 解析类单测默认运行；触碰真实 WMI/注册表/powercfg 的集成测试用 `GAMEOPTIMIZER_ITEST=1` 门控（隔离环境执行），未启用时报告为 skipped |
| `tests/GameOptimizer.Worker.Tests` | Worker 命令路由与退出码矩阵：假 `IWorkerUseCases` 注入真实 `CommandRouter`，不触碰系统状态 |

> 发布为**自包含多文件**（`PublishSingleFile` 不可用：会导致窗口子类化时 `DllNotFoundException` 杀进程）；`Setup.exe` 是唯一分发形式（免签名），tag Release 由 CI 生成 `SHA256SUMS.txt` 校验清单随附件发布（见上文[验证下载的安装包](#-验证下载的安装包)）。

## ❓ 常见问题

**Q：会封号吗？**  
A：本工具不修改游戏内存或文件，仅调整系统调度规则（IFEO / WMI 订阅 / 电源计划）；作者长期自用未遇到问题。但这不构成任何保证——游戏厂商的反作弊策略可能变化，请自行评估后使用。

**Q：帧率提升明显吗？**  
A：没有普适的数字。本工具优化的是进程调度与电源策略，效果取决于硬件配置、游戏类型和当时的后台负载：在反作弊或后台进程争抢 CPU 的场景下，卡顿通常会有改善；具体幅度请以自己机器上开启 / 关闭优化的对比体验为准。

**Q：提示需要管理员权限 / 启动没有反应？**  
A：本工具所有功能都需要管理员权限。请确认 UAC 弹窗中选择了"是"；安装版从开始菜单启动时会自动请求提权。

**Q：开关打开失败怎么办？**  
A：在"日志"页查看错误信息（或 `%ProgramData%\GameOptimizer\logs\gui.log`），常见原因：杀软拦截、WMI 服务异常、电源计划被占用。也可尝试关闭系统上其他优化工具后重试。

**Q：怎么知道有没有新版本？会偷偷联网吗？**  
A：到"关于"页点"检查更新"即可，它只对 GitHub 上的公开发布列表发一次请求并比较版本号，不下载、不安装、不上传任何信息（请求里只有产品名与版本，无认证、无 Cookie、无机器标识）；可在同一页打开"启动时自动检查更新"开关（默认关闭，每进程最多检查一次）。断网、代理异常或超时只会显示"无法检查更新"，不影响使用，也不会阻塞启动或关闭窗口。

**Q：旧版脚本（`启动优化工具.bat` / 菜单版）还能用吗？**  
A：旧版入口已在新版本中移除；覆盖安装新版后所有功能都在图形界面里，WMI 订阅会自动迁移，游戏列表会自动合并，无需手动处理。

**Q：杀毒软件报毒？**  
A：因涉及注册表 / WMI 修改，部分杀软可能误报。请添加信任、将安装目录加入 Defender 排除项，或[查看源码](src/)验证安全性；详见上文「🛡️ Windows Defender / 杀软排除说明」。

## ⚠️ 免责声明

本工具仅供学习和技术研究使用，作者不对使用此工具导致的任何后果负责。使用即表示您已了解并接受相关风险。

## 📧 联系作者

- 邮箱：vdavidyang@gmail.com
- GitHub Issues: [提交问题](https://github.com/vdavidyang/GameOptimizer/issues)

## 📜 开源许可

本项目采用 [MIT License](./LICENSE) 开源协议。

---

**⭐ 如果这个项目对你有帮助，请给我一个 Star！**

---
