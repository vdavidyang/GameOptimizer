# 故障排查

先查看界面操作结果，再检查对应日志。系统操作由 Core 用例和 Windows 适配器执行；日志通常包含操作名称和底层失败原因。

## 日志位置

```text
%ProgramData%\GameOptimizer\logs\gui.log
%ProgramData%\GameOptimizer\logs\worker.log
%ProgramData%\GameOptimizer\logs\optimize-events.jsonl
```

“日志”页面可在 GUI / Worker 日志间切换、刷新并打开日志目录。`gui.log` 记录 UI 操作和启动迁移；`worker.log` 记录 WMI 回调、安装期迁移、自检和卸载清理。

无人值守回调的结局还另有一份结构化记录 `optimize-events.jsonl`（一行一条 JSON：时间 / 回调命令名 / 目标 / PID / `OperationStatus`），“优化事件”页显示的就是它，最新在前。排查“回调到底跑没跑”时看这份记录最快：文件里没有对应命令名的行 = 回调没触发；有 `Failed` 且目标为空 = 回调跑了但被整体拒绝——环境结构性拒绝（如超过 64 逻辑处理器）与配置不可读（CFG-01）两种形态同形（逐条原因仍要看 `worker.log`，事件记录刻意不含中文消息）。轮转备份是 `.1` / `.2`，与日志同一口径。

将日志片段发到公开 Issue 前，请检查是否含用户名、安装路径、进程 ID 或其他机器信息（“优化事件”页的“隐藏 PID”开关用于就地脱敏后再截图）。

## 常见症状

| 症状 | 检查项 | 下一步 |
| --- | --- | --- |
| App 或操作提示拒绝访问 | 确认 App 通过管理员 UAC 启动；查看 `gui.log` | 处理账户 / UAC 问题后刷新状态并重试 |
| 开关一直处于“检测中”或禁用 | 系统状态可能尚未读取成功，或本页有操作正在运行 | 点击刷新；查看 `gui.log` 中对应状态错误；未知状态不能理解为关闭 |
| WMI 看似已启用但没有触发 | 检查三个对象、Filter 查询和 Consumer 命令；确保在启用后再启动目标进程 | 查看 `worker.log`；已运行的进程不会再产生新建进程事件。适用时使用页面的即时优化入口 |
| Worker 回调没有界面 | Worker 按设计无界面并在 Session 0 运行 | 查看 `worker.log`；检查 Consumer 指向安装目录的 Worker 绝对路径和预期工作目录 |
| 反作弊优先级或亲和性未改变 | 确认配置进程名、进程是否在启用后启动、逻辑处理器数量是否受支持 | 查看 `worker.log` 里的逐进程跳过 / 失败原因；末核绑定在超过 64 个逻辑处理器时拒绝执行 |
| 日志或界面显示"进程枚举失败" | 查询进程列表本身失败（访问受阻），此时无法判定目标是否在运行 | 按 ERR-01 口径它不是"未找到进程"，不要据此判断游戏 / 反作弊没在跑；以管理员身份重试并检查系统进程枚举是否受限 |
| 游戏亲和性被跳过 | 游戏可能未运行，或它当前只允许核心 0 | 查看跳过原因；只绑定核心 0 时会有意保持不变 |
| IFEO 优先级未影响已打开游戏 | IFEO 优先级在进程启动时读取 | 关闭并重新启动游戏，再检查状态 |
| 游戏电源计划激活或移除失败 | 检查返回的 `powercfg` 错误和当前活动方案 | 运行下方只读命令；无法确认当前活动方案时会取消删除 |
| 退出游戏后电源计划没有自动还原 | 第三开关未开启；退出事件漏触发（崩溃 / 强杀）；还有已配置游戏在运行；当前不是本工具游戏方案；原方案记录不可用 | **自动优化**页确认"游戏退出自动还原电源计划"已开启；**优化事件**页看"游戏退出还原"记录（无记录 = 订阅未触发或未回调，有"跳过" = 判定无事可做）；手动关闭游戏电源计划同样会恢复原方案；记录不可用时会回退内置“平衡”，可在状态页核对当前方案 |
| 没有探测到 Cross 缓存路径 | 检查英雄联盟安装路径及预期 `Cross` 目录是否存在 | 手动填写游戏安装目录后重试；不要用更宽泛的游戏目录代替目标目录 |
| Cross 清理提示"目标不是英雄联盟安装目录" | 父级目录里没有 `LeagueClient.exe` 或 `Game\League of Legends.exe`：填的可能是更上层的游戏库目录、同名但无关的 `Cross` 目录，或某个缺少这些文件的改动版安装 | 手动填写真正的客户端目录（例如 `D:\WeGameApps\英雄联盟` 或 `C:\Riot Games\League of Legends`）后重新预览；工具**不会**在缺少这些标记的目录上删除任何文件 |
| Cross 清理提示目标"是链接（reparse point）" | 目标 `Cross` 本身是 junction / symlink，递归删除会被引到别的目录 | 不清理该目录，或先确认链接指向并自行处理链接；工具只清理真实的 `Cross` 目录 |
| Cross 清理预览里出现"另跳过 N 个链接" | `Cross` 目录内存在 junction / symlink 条目 | 这是设计行为：链接不跟随、不删除，只清理真实文件与目录；需要时手工处理这些链接 |
| Cross 清理提示游戏正在运行 | 清理器在保护被游戏进程占用的文件 | 先关闭游戏再试。只有 UI 提供“忽略占用并重试”时才使用，并确认已了解风险；忽略占用后仍需点"确认清理"才会删除 |
| 游戏列表变回默认 | 查看设置文件是否缺失、无效或没有可用条目 | 还原或编辑前先复制 `games.json` 和 `*.Invalid-*.bak`；在 `gui.log` 查看回退原因。只有文件**不存在**时内置默认才是正常基线；文件在但读不到 / 损坏时自动优化会暂停，见下一行 |
| 界面提示“配置不可读，自动优化已暂停” | 配置存在但本次读不到（安全软件占用 / 权限）或内容损坏；事件列表里每次游戏启动只有一条“回调整体失败” | 看 `gui.log` / `worker.log` 里的结局（读取失败 / 配置损坏）与原因；修复或重新保存配置后下一次回调 / 启动自动恢复。损坏文件已被备份为 `games.json.Invalid-<时间戳>.bak` |
| 升级提示 WMI 迁移失败 | 安装器在删除旧入口文件前迁移失败 | 保留旧脚本，查看 `worker.log`；找明原因后再重试 / 修复升级，不要手动删除旧回调脚本 |
| 卸载提示"系统状态清理未全部完成，卸载已中止" | 某项 WMI、IFEO 或电源计划清理失败（卸载器退出码 `1`）。卸载会**保留全部程序文件与 Worker**，避免残留订阅指向被删除的回调程序 | 先保留 `worker.log`，按下面几行定位（常见：WMI 服务被停用、权限不足、电源计划读不到）；修好后**重新运行卸载**即可（清理步骤幂等）。确认要放弃修复能力才用 `"<安装目录>\Uninstall.exe" /FORCE`，它会连同 `HKLM\SOFTWARE\GameOptimizer` 的 IFEO 备份一起删除 |
| 安装 / 升级 / 卸载提示"检测到 GameOptimizer 正在运行" | 门禁发现 `GameOptimizer.App.exe` 或 `GameOptimizer.Worker.exe` 在运行 | 交互模式关闭工具后点"重试"；静默模式以退出码 `3` 中止（不会强制结束进程）——关闭工具后重新运行即可。只有后台 Worker 回调时通常等几秒会自动继续 |
| 注册表里找不到 `Software\GameOptimizer` | 本版本安装器写 64 位视图（`HKLM\SOFTWARE\GameOptimizer`），旧版写 `WOW6432Node` | 覆盖升级后旧 32 位键会被按精确名清理；核对时请分别查看 32 / 64 位视图，卸载后两个视图都应不存在 |
| 安全软件拦截安装包 | 当前用户文档说明发行版尚未 Authenticode 签名 | 确认安装包来自可信项目发布页并核对源码；不要只为消除未知告警就添加宽泛杀软排除 |

### 超过 64 个逻辑处理器

处理器组策略已定案（SYS-01）：反作弊“绑定末核”的掩码由逻辑处理器总数构造，无法跨处理器组表达，超过 64 个逻辑处理器时保守拒绝且不改动进程；游戏亲和性只清除进程当前主组掩码的 bit 0（写回值始终是系统已授予掩码的严格子集），在任何处理器数量下都允许。掩码读取失败会以逐进程异常如实报告，不会静默写错。策略依据与边界见[Windows 系统集成](system-integration.md)。

## 只读诊断

### 一键自检诊断报告（App 内）

“其他工具”页的“一键自检诊断报告”一次生成覆盖全部检查面的只读报告：版本 / 运行身份 / 系统能力（含 >64 逻辑处理器判定）/ 两类订阅三要素与内容归属（内容不是当前配置写入的标为外部）/ IFEO 备份与逐游戏归属（外部值 / 漂移）/ 电源计划 / Worker 可达性 / 数据目录 ACL / 配置来源与警告。任一分节失败只影响该节并在报告中如实标注原因，全程不修改任何系统状态、不写盘；报告可勾选“脱敏”隐藏用户名与路径后复制（仅进剪贴板）。不想逐条跑下面的手工命令时，先用这份报告定位问题面，再回到对应小节深查。

### 健康中心 / 一键修复（App 内）

报告定位到可自动修复的问题面后，“其他工具”页的“健康中心 / 一键修复”可以直接收敛：点“诊断并生成修复计划”，可修复项（订阅三要素缺失 / 内容指向旧路径、数据目录 ACL 漂移）会逐项列出目标、问题、将执行的动作、影响与回滚方式；逐项勾选并点“执行所选修复”后立即自动复检，最新状态刷新到上方报告区。不会自动执行任何修复；Worker 缺失（需重新安装）、配置不可读（在游戏优先级页重新保存或导入）、同名但 GUID 不同的电源计划（不属于本工具）等问题只给手工处置建议，不会写系统。

### 检查永久 WMI 对象

在 PowerShell 中运行以下命令，只读取 `root\subscription`：

```powershell
$ns = 'root\subscription'
Get-CimInstance -Namespace $ns -ClassName __EventFilter |
    Where-Object Name -in 'SGuardProcessCreated', 'GameProcessCreated'
Get-CimInstance -Namespace $ns -ClassName CommandLineEventConsumer |
    Where-Object Name -in 'SGuardOptimizerConsumer', 'GameAffinityOptimizerConsumer'
Get-CimInstance -Namespace $ns -ClassName __FilterToConsumerBinding
```

确认 Filter、Consumer 和 Binding 都存在；检查 `Query` 指向预期进程，Consumer 命令指向 Worker 绝对路径和固定命令。不要按子串或通配符删除对象；附近可能有其他工具拥有的订阅。只存在一部分（链路不完整）时不需要手工拼装：下次启动 App 的核对会按当前配置补齐，结局（已补齐 / 已重建 / 已禁用 / 失败）写入 `gui.log`；列表为空时订阅按设计被禁用。

### 检查电源计划

```powershell
powercfg /list
powercfg /getactivescheme
```

命令只读取方案列表和当前活动 GUID。除了显示名称，也要按 GUID 辨认产品方案。原方案状态未知时，不要手动删除当前活动方案。

### 检查 IFEO 值

读取一个配置进程的目标值（把示例替换成实际可执行文件名）：

```powershell
$process = 'ExampleGame.exe'
$path = "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\$process\PerfOptions"
Get-ItemProperty -LiteralPath $path -ErrorAction SilentlyContinue |
    Select-Object CpuPriorityClass, IoPriority
```

备份记录位于 `HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup`。应通过 GameOptimizer 的所有权恢复逻辑还原；不要删除整个进程 IFEO 键，因为其他工具可能在同一键写了数据。

## 恢复提示

- **设置文件**：编辑前复制一份。`JsonGameSettingsStore` 先写同目录临时文件再替换；旧格式和损坏 JSON 分别有 `.Legacy` / `.Invalid` 备份。除非确定要覆盖权威配置，不要用每用户旧文件直接替换机器级文件。
- **WMI**：收集错误后通过 App / 安装器重试。管理器验证 Filter、Consumer、Binding 全套并使用精确标识；通配符删除可能损坏其他订阅。
- **IFEO**：使用 GameOptimizer 的还原或卸载清理。没有本工具备份的进程不属于本工具；不要递归删除其 IFEO 键。
- **电源计划**：通过 App 关闭产品方案。当前方案无法读取时会拒绝删除；恢复系统查询权限后再重试。
- **升级回退**：安装期迁移失败时，安装器设计上会保留旧回调脚本 / 订阅。先保留文件和日志，确认原因后再操作。
- **卸载**：若可能重装或需要诊断，请保留 ProgramData。系统清理失败时卸载器已**自动保留**程序文件与 Worker，请先保存 Worker 日志、修好原因后重新运行卸载；确实要强行删除才加 `/FORCE`（会放弃残留订阅的修复能力，并删除 `HKLM\SOFTWARE\GameOptimizer` 下的 IFEO 备份）。

## 提交问题时提供的信息

提供 App 和 Worker 版本、Windows build、处理器数量、受影响页面 / 操作、简短复现步骤和经过检查的日志片段。系统行为问题需注明是否在隔离 VM 复现，以及使用了哪一条验收场景。上传完整日志或设置文件前，先检查个人路径和机器信息（“一键自检诊断报告”生成时勾选“脱敏”可就地隐藏用户名与路径）。
