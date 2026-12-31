# GameOptimizer

[![Build](https://img.shields.io/github/actions/workflow/status/vdavidyang/GameOptimizer/quality.yml?branch=main&label=build)](https://github.com/vdavidyang/GameOptimizer/actions/workflows/quality.yml)
[![Release](https://img.shields.io/github/v/release/vdavidyang/GameOptimizer)](https://github.com/vdavidyang/GameOptimizer/releases)
[![License](https://img.shields.io/github/license/vdavidyang/GameOptimizer)](LICENSE)

> Windows 界面显示名称为“鱼腥味的游戏优化工具箱”。

GameOptimizer 是一个面向 Windows 10/11 x64 的游戏调度工具。它根据机器级配置调整游戏和反作弊进程的 CPU 优先级、I/O 优先级、CPU 亲和性以及电源计划，并通过 WMI 永久事件订阅让优化在进程启动时自动执行。

工具只修改系统调度规则和本工具拥有的系统对象，不修改游戏内存、游戏二进制或游戏资源文件。配置、日志和系统状态都可以在界面中检查，写入操作使用预览、快照、备份、事务替换和精确恢复规则保护。

## 目录

- [功能概览](#功能概览)
- [系统要求](#系统要求)
- [安装和首次使用](#安装和首次使用)
- [默认支持的进程](#默认支持的进程)
- [界面和运行方式](#界面和运行方式)
- [数据、日志和隐私](#数据日志和隐私)
- [Worker 命令](#worker-命令)
- [升级和卸载](#升级和卸载)
- [从源码构建](#从源码构建)
- [问题排查](#问题排查)
- [安全边界](#安全边界)
- [许可证](#许可证)

## 功能概览

| 能力 | 行为 |
| --- | --- |
| 反作弊自动优化 | 反作弊进程启动时，通过 WMI 回调调整 CPU 优先级并应用亲和性规则（默认末核绑定，混合架构感知时按能效核选核）；I/O 优先级只由 IFEO 游戏优先级路径写入。 |
| 游戏亲和性自动优化 | 游戏进程启动时，按当前策略清除当前主组掩码的首位（bit 0），或在明确启用混合架构感知策略时使用该组当前掩码与性能核掩码的交集。 |
| IFEO 游戏优先级 | 对配置中的游戏保存 CpuPriorityClass 和 IoPriority，写入前保存原始值，删除时只恢复本工具拥有的值。 |
| 游戏电源计划 | 创建固定 GUID 的专用电源计划。交流和电池两列都写入，电池列使用 Windows 平衡方案的节能取值。 |
| 游戏启动 / 退出电源动作 | 两条独立的可选 WMI 订阅。启动时激活专用方案，所有参与游戏退出后恢复此前记录的方案。两项默认关闭。 |
| 诊断和恢复 | 检查四条订阅的 filter、consumer、binding 三要素，识别 Partial、Foreign 和 Unknown，并在确认后执行修复。 |
| 状态快照和配置备份 | 在系统写入前创建一次基线快照，也可以手动预览、核对和恢复快照或 games.json 备份。 |
| League of Legends Cross 清理 | 先验证目标结构并预览条目和大小，确认后删除。不会跟随目标或内部的重解析点。 |
| 更新检查与显式安装 | 关于页可手动对公开 GitHub Releases 发起一次只读 GET（启动时自动检查默认关闭）。点击“下载并安装”后才开始下载，并校验哈希与 Authenticode 签名。 |

所有系统操作都返回结构化结果。操作结局区分成功、降级（部分成功）、跳过、失败和不可用；查询失败或未知状态在对应卡片和订阅完整度中单独标记，日志记录失败原因以及必要的恢复信息。

## 系统要求

- Windows 10 或 Windows 11，64 位，最低版本 10.0.19041.0
- x64 处理器架构
- 安装和系统写入需要 UAC 管理员权限
- 官方安装包自带 .NET 10 和 Windows App SDK 运行时，不需要单独安装运行时
- 需要打包源码时，使用 .NET SDK 10.0.400（global.json 采用 `latestFeature` 前滚，允许更高的 10.0.x feature band，不允许预发布）
- 只有构建安装包时才需要 NSIS

不支持 Windows 7/8、32 位系统或多实例同时写系统状态的运行方式。

## 安装和首次使用

1. 从 [Releases](https://github.com/vdavidyang/GameOptimizer/releases) 下载 GameOptimizer-<version>-Setup.exe 和 SHA256SUMS.txt。
2. 比对安装包的 SHA-256。正式发布的签名信息以 Release 说明和发布检查单为准。
3. 运行安装包并完成 UAC 确认。默认安装到 %ProgramFiles%\GameOptimizer，覆盖升级时沿用已有的专属安装目录。
4. 启动 GameOptimizer。应用只允许一个实例，第二次启动会提示已有实例正在运行。
5. 在“游戏优先级”页确认游戏和反作弊列表，在“自动优化”页按需启用订阅和电源计划。
6. 首次启动会先导入可识别的旧版配置，随后在后台迁移旧 WMI 订阅并按最终配置核对当前订阅。窗口关闭会等待这段维护完成。

推荐的验证顺序是先打开“状态总览”查看真实系统状态，再在“其他工具 → 报告”页使用“诊断报告”，或在“其他工具 → 恢复”页使用“自动化状态与恢复”查看不可用、Foreign 或 Partial 项，最后启用自动化开关。

完整操作步骤、升级边界和故障处理见 [使用指南](docs/使用指南.md) 与 [故障排查](docs/troubleshooting.md)。

## 默认支持的进程

默认列表来自 Core 的内置配置。用户可以在界面中编辑，也可以从预设库或本机只读扫描结果中添加条目。

| 游戏 | 进程 |
| --- | --- |
| 英雄联盟 | League of Legends.exe |
| 穿越火线 | crossfire.exe |
| 无畏契约 | VALORANT-Win64-Shipping.exe、VALORANT.exe |
| 三角洲 | DeltaForce-Win64-Shipping.exe、DeltaForceClient-Win64-Shipping.exe |
| 枪神纪 | TPS.exe |
| 界外狂潮 | FragPunk.exe |
| 守望先锋 | Overwatch.exe |
| CSGO2 | cs2.exe |
| 暗区突围 | UAgame.exe |
| 永劫无间 | NarakaBladepoint.exe |

上表按游戏合并展示进程；内置配置实际包含 12 条游戏条目（无畏契约、三角洲各分 WeGame 版与官方版两条），游戏默认 CPU 与 I/O 优先级均为 `High`。默认反作弊进程为 `SGuard`、`SGuard64` 和 `SGuardSvc64`，默认 CPU 优先级为 `Idle`。默认亲和性策略为现行规则（Standard）。关键系统进程、路径形态进程名和不满足准入策略的条目会被拒绝。

## 界面和运行方式

### 七个页面

| 页面 | 主要用途 |
| --- | --- |
| 状态总览 | 查看反作弊、游戏亲和性、启动激活三条订阅状态卡（退出还原订阅在健康提醒、诊断与恢复中心呈现）以及电源计划、供电状态、处理器拓扑、健康提醒、心跳和机器级偏好。 |
| 自动优化 | 启用或禁用反作弊、游戏亲和性、退出还原、启动激活、电源计划和一键优化，管理场景配置档、进程调度提示、游戏优先级自动修复与立即优化。 |
| 优化事件 | 只读查看 Worker 回调结局、近似会话、筛选结果和 Markdown/CSV 导出。 |
| 游戏优先级 | 管理游戏列表、IFEO 优先级、预设、本机扫描、配置导入导出、签名规则包和运行中进程核对。 |
| 其他工具 | 分为检查、报告、恢复、清理四个页面：检查页放兼容性报告、系统体检和部署体检，报告页放诊断报告和技术支持包，恢复页放自动化状态与恢复、修复问题、状态快照与恢复和配置备份，清理页放 Cross 缓存清理。 |
| 日志 | 查看 gui.log、worker.log 的尾部并按级别或关键词筛选。 |
| 关于 | 查看版本、许可证与发布信息，检查更新并可下载安装。 |

### 运行流程

```mermaid
sequenceDiagram
    participant OS as Windows
    participant WMI as root\subscription
    participant Worker as GameOptimizer.Worker.exe
    participant Core as Core use cases
    participant Win as Windows adapters

    OS->>WMI: Win32_Process creation/deletion event
    WMI->>Worker: fixed callback command
    Worker->>Core: load ProgramData configuration
    Core->>Win: process / registry / power plan operation
    Win->>OS: apply the requested system change
    Worker->>Worker: write worker.log and event record
```

App 和 Worker 都通过 Core 接口访问系统。Windows 适配器才可以调用 WMI、注册表、进程 API、Power API、powercfg 或文件系统。Worker 运行在 Session 0，不显示窗口，不提供用户快捷方式。

### 亲和性策略

默认规则保持保守语义。反作弊的末核绑定在超过 64 个逻辑处理器时拒绝执行，避免构造跨处理器组掩码。游戏规则只清除进程当前主组掩码中的首位。混合架构感知策略必须由用户明确启用；组感知路径按进程主处理器组读取并使用该组的组内 GROUP_AFFINITY 掩码（多处理器组与超过 64 个逻辑处理器时仍可按主组运行）。拓扑未知、查询失败、非混合架构或任一组掩码为空时回退到默认规则并显示原因。

## 数据、日志和隐私

机器级数据位于 %ProgramData%\GameOptimizer，目录由 SYSTEM、Administrators 和 Users 的只读基线 ACL 保护。App 和 Worker 读取同一份配置。

| 路径 | 用途 |
| --- | --- |
| games.json | 游戏和反作弊配置。根对象包含 schemaVersion、games 和 antiCheat。 |
| profiles.json | 场景配置档。其 settings 使用与 games.json 相同的格式；GUI 管理，Worker 的游戏启动/退出自动场景回调也会读取并在切换时写回。 |
| logs\gui.log | GUI 操作和启动维护日志。 |
| logs\worker.log | WMI 回调、Worker 命令和卸载清理日志。 |
| logs\optimize-events.jsonl | 优化动作的结构化事件记录，支持尾读和轮转。 |
| snapshots\ | 状态快照，默认保留最近十份手动快照，基线快照单独保留。 |
| install-manifest.json | 安装器登记的发布文件清单，位于 ProgramData 目录并用于安全卸载。 |

games.json 的读取结局是 Ok、Missing、Corrupt 或 Transient。只有 Ok 和 Missing 可以驱动系统写入。文件损坏或暂时不可读时，界面可以显示内置默认值帮助排查，但自动优化、WMI 重建、IFEO 写入和电源计划写入都会暂停。

更新检查和支持包导出不会自动上传数据。支持包在预览和导出前脱敏用户名、机器名、绝对路径、PID 和敏感字段。更多格式、备份、快照和迁移契约见 [数据与迁移](docs/data-and-migrations.md)。

## Worker 命令

Worker 通常由 WMI 和安装器调用。需要诊断或自动化时，可以在管理员 PowerShell 中运行以下常用只读或维护命令（完整命令与参数契约见 [Worker 命令契约](docs/system-integration.md#worker-命令契约)）：

```powershell
$worker = Join-Path $env:ProgramFiles 'GameOptimizer\Worker\GameOptimizer.Worker.exe'

& $worker --version
& $worker selfcheck
& $worker status --json
& $worker diagnose --json
& $worker reconcile --dry-run --json
& $worker export-state
& $worker verify-state --json 'C:\path\to\state.json'
& $worker restore-state 'C:\path\to\state.json' --dry-run
```

`status --json`、`diagnose --json`、`reconcile --dry-run --json` 和 `verify-state --json` 会输出单个版本化 JSON 信封，字段为 `schemaVersion`（当前为 1）、`command`、`outcomeCode`、`outcomeStatus`、`reasonCode`、`warnings`、`details` 和 `generatedAt`，日志不会混入 stdout。退出码为 `0` 成功、`1` 执行失败、`2` 用法错误、`3` 外部依赖不可用。`restore-state` 不带 `--dry-run` 时会执行写入，必须由用户明确执行。

## 升级和卸载

升级顺序由安装器和启动维护共同保证：导入旧配置、迁移旧 WMI 订阅、按最终配置核对订阅。安装器只有在 migrate-wmi 成功后才删除旧入口文件。迁移失败时会保留旧订阅和脚本，以便旧版本继续工作。

卸载会先要求 Worker 清理四条订阅、IFEO 备份和游戏电源计划，再重新读取系统状态确认没有残留。无法确认清理完成时，安装文件和卸载入口会被保留，用户可以重试。安装器只删除安装清单登记的文件和本次安装拥有的目录，外来文件会保留。

## 从源码构建

### 环境

- Windows 10/11 x64
- .NET SDK 10.0.400（由 global.json 约束最低版本，`rollForward` 为 `latestFeature`）
- PowerShell
- NSIS 只在创建安装包时需要

### 常用命令

```powershell
dotnet build GameOptimizer.slnx -c Release --nologo -p:Platform=x64
dotnet test GameOptimizer.slnx -c Release --nologo -p:Platform=x64
pwsh scripts/coverage.ps1
pwsh scripts/check-repo-hygiene.ps1
pwsh scripts/check-doc-links.ps1
pwsh scripts/check-agent-text.ps1
pwsh scripts/ui-smoke.ps1
pwsh scripts/build-winui.ps1
```

产物位于 artifacts/publish/app、artifacts/publish/worker 和 dist\GameOptimizer-<version>-Setup.exe。发布脚本会统一版本、生成安装清单、检查 Worker ReadyToRun、验证版本资源和 SHA256SUMS.txt。

### 解决方案结构

```text
src/
  GameOptimizer.Core/          领域模型、接口、用例和纯逻辑
  GameOptimizer.Windows/       Windows 系统适配器
  GameOptimizer.App/           WinUI 3 应用和 ViewModel
  GameOptimizer.Worker/        无界面回调与维护入口
  Installer/                   NSIS 安装器和卸载启动器
tests/
  GameOptimizer.Core.Tests/
  GameOptimizer.Architecture.Tests/
  GameOptimizer.App.Tests/
  GameOptimizer.Windows.Tests/
  GameOptimizer.Worker.Tests/
  GameOptimizer.LogRaceHelper/ 日志轮转竞态测试辅助进程（由 Core.Tests 引用）
  GameOptimizer.UiSmoke/       独立于默认解决方案的交互式冒烟
scripts/                       构建、发布、文档、覆盖率和 VM 验收工具
docs/                          架构、系统集成、数据迁移和测试文档
```

开发约定见 [CONTRIBUTING.md](CONTRIBUTING.md)，工程规则与可执行检查见 [AGENTS.md](AGENTS.md)，架构边界见 [架构总览](docs/architecture.md)，UI 设计规则见 [DESIGN.md](DESIGN.md)。

## 问题排查

1. 打开“日志”页，查看 gui.log 和 worker.log 的对应时间段。
2. 在“其他工具 → 报告”页运行只读诊断，确认配置来源、WMI 三要素、IFEO 归属、电源计划和 ACL。
3. 配置文件损坏时，先使用配置备份卡片预览差异，再确认恢复。
4. WMI 订阅出现 Partial、Foreign 或 Unknown 时，先保存诊断报告，再在恢复中心逐项确认修复。
5. 涉及安装、升级、卸载、系统服务或真实电源计划的行为，使用隔离 VM 按 [测试与 VM 验收](docs/testing-and-vm-acceptance.md) 执行。

## 安全边界

- 需要管理员权限是因为产品要访问 IFEO、root\subscription、进程调度和电源计划。
- IFEO、WMI 和电源计划对象使用固定标识和精确所有权。IFEO 外部值与同名外部电源方案只报告、不会被静默删除；WMI 同名但内容不一致的 Foreign 订阅默认在核对时按当前配置重建，开启“仅报告外部订阅”（默认关）后才只报告、零写入。
- WMI 替换是带快照恢复的事务。创建、删除和验证都覆盖 filter、consumer 和 binding。
- Cross 清理只接受经过结构验证的 League 安装目录中的 Cross 目录，默认调用只生成预览。
- 启动时自动检查更新默认关闭，手动“检查更新”始终可用且只读取公开 Release 列表。点击“下载并安装”即开始下载，并验证 SHA-256、Authenticode 签名与时间戳；未签名或签名无效的发布包会被拒绝安装（安装器不会启动），此时请手动下载并运行 Setup.exe。
- 部分安全软件可能拦截安装包或对系统写入告警：请先核对来源、SHA-256 与签名状态，只对确认可信的安装目录添加精确排除项，不要宽泛排除整个磁盘或用户目录。详见[使用指南 · Windows Defender 与其他安全软件](docs/使用指南.md#windows-defender-与其他安全软件)。
- 发现疑似漏洞时，请阅读 [SECURITY.md](SECURITY.md) 中的披露流程，不要在公开 Issue 中粘贴敏感细节。

## 许可证

本项目采用 [MIT License](LICENSE)。问题和功能建议请使用 [GitHub Issues](https://github.com/vdavidyang/GameOptimizer/issues)。

用户操作说明见 [docs/使用指南.md](docs/使用指南.md)，工程文档入口见 [docs/README.md](docs/README.md)。
