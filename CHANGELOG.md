# Changelog

All notable changes to the GameOptimizer project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

> 本节同时记录用户可见变化与工程 / 发布维护；版本发布时请以对应 Release 说明和发布检查单为准。

本节的用户可见功能以 `FEAT-*` / `UI-*` / `CFG-*` 条目标识；工程、测试、文档和发布维护以
`MAINT-*` / `TEST-*` / `DOC-*` / `CI-*` / `REL-*` 等标识。发布前按这两类分别核对，避免把内部维护项误当作产品承诺。

### Added

- FEAT-48：App 新增中文 / 英文资源集和确定性缺失键回退，About 页与共享状态、配置门禁、导出、电源、拓扑、快照和备份文本统一从资源键生成；Core 结果补充稳定 OutcomeCode、ReasonCode 与参数访问，Worker JSON 的机器字段保持固定。

- FEAT-47：关于页新增用户确认的下载并安装流程。更新器下载 Setup、SHA256SUMS.txt 和 SBOM，在唯一临时目录中校验哈希与 Authenticode 签名后才启动安装器，取消、校验失败和安装器失败均保留当前版本。

- FEAT-49：游戏优先级页新增签名规则包导入。规则包在确认前只生成结构化预览，校验 schema / 版本 / RSA-SHA256 签名 / 进程准入 / 安装目录与重复项，确认后只经 games.json 写入单元保存并使用 RulePackage 写前备份；配置变化、签名失败、路径不安全、受保护进程和备份失败均零写入。

- FEAT-46：显式 HybridAware 策略支持多处理器组运行时优化。按进程主组读写 GROUP_AFFINITY，游戏使用当前掩码与 P 核掩码交集，反作弊使用同组 E 核掩码；Standard 默认路径零拓扑查询，未知拓扑和空掩码保持结构化回退。

- FEAT-45：游戏条目可绑定场景配置档。Worker 启动 / 退出回调复用既有场景切换、电源计划和订阅路径，持久化参与进程快照以支持多游戏并发与目标档案覆盖配置后的安全恢复；配置、状态或进程事实不可确认时保持系统不变。

- MAINT-34：Core 结果新增统一的 `Succeeded` / `Degraded` / `Failed` / `Unavailable` / `Skipped` 状态投影；Worker JSON 信封和系统日志、App IFEO 操作日志、安装清单脚本与 NSIS 安装门均消费结构化状态，原退出码和结果字段保持兼容。

- FEAT-44 / INS-07：发布阶段生成 `schemaVersion: 1` 安装清单并在安装 / 升级时合并到 `%ProgramData%\GameOptimizer\install-manifest.json`；卸载先清理系统状态，再按清单校验、预检占用并逐项删除登记文件，外来文件和目录保留并在 JSON `foreign` 中报告。清单损坏、缺失、篡改、路径穿越、重解析点、占用或安装期 ACL / 发布文件校验失败均以退出码 `6` fail-closed；`/FORCE` 不扩大清单边界。`install-manifest.ps1` 同时兼容 Windows PowerShell 5.1 与 pwsh，支持 `Verify` / `Repair`。
- FEAT-43：Worker 新增只读 JSON 自动化接口——`status --json`、`diagnose --json`、`reconcile --dry-run --json` 与 `verify-state --json <快照路径>` 各自向标准输出写一个版本化信封（`schemaVersion` / `command` / `outcomeCode` / `reasonCode` / `warnings` / `details` / `generatedAt`，路径、用户名与 PID 脱敏），stdout 不混日志；`reconcile` 明确 `writePerformed=false`，坏配置与 WMI 查询失败零写入。退出码补充 `3`（锁 / 权限 / 文件 / 外部依赖不可用），不新增系统写入语义。
- FEAT-42：处理器组安全切片——拓扑事实按处理器组保存 P / E 掩码（绝不把多组 OR 成单个 64 位掩码），新增单组 `GROUP_AFFINITY` 读写适配器且默认策略不调用；默认行为、>64 反作弊拒绝与 FEAT-15 回退保持不变，运行时启用仍待 SYS-01 复审与实机 / VM 验证。
- FEAT-41：低权限 UI + 高权限 Broker 首个切片——Core 增加版本化请求 / 响应合同与校验器，Windows 增加一次性命名管道客户端，Worker 增加 `broker` 固定命令（单次 `apply-ifeo-priority`，校验协议版本、时效、请求 ID、进程名字符集与优先级枚举后走既有 IFEO 所有权 / 快照语义）；非提升启动直接失败，App 管理员清单暂不变，低权限实机验证待完成。

- FEAT-40：工具页新增兼容性与诊断知识库——消费现有只读诊断事实，按版本化内置条目输出 Supported / Conditional / Unsupported / Unknown 和稳定 `reasonCode`；预览、脱敏和保存共用同一文本，未知查询不猜测，不联网、不上传、不写系统。
- FEAT-39：工具页新增脱敏支持包导出——预览并聚合诊断、可应用配置摘要、GUI / Worker 日志尾部和优化事件尾部；用户名、机器标识、绝对路径、Worker 路径、PID 与 token / secret / password 统一脱敏，预览与最终 UTF-8 无 BOM 文件逐字一致，取消 / 不可读 / 写入失败零写入，不联网、不上传。
- FEAT-38：工具页新增 WMI / Worker 恢复中心——只读显示四条订阅三要素完整性、Foreign / Partial / Absent / Unknown、staging 残留、悬空 binding 和 Worker 回调尾部；确认后暂停或按当前配置重建，复用既有 WMI 事务、恢复结局与全局锁，并在动作后复检。
- FEAT-37：状态页新增"自动优化心跳"卡——从 `optimize-events.jsonl` 已读尾部（500 条）聚合反作弊 / 游戏相关性 / 退出还原 / 启动激活四条回调命令的最近一次成功回调，按"正常 / 长期未触发 / 回调过但从未成功 / 未启用"逐条呈现；开关与 7 天阈值存机器级偏好 `HKLM\SOFTWARE\GameOptimizer\Heartbeat`（默认开，关闭 = 零事件记录读取），长期未触发或回调从未成功经既有健康提醒通道提示（从未触发不提醒）。事件 v2 增加可选"进程启动 → 动作写入"时延（仅成功动作记录、0–30 天校验、启动时间读不到如实省略），事件详情与会话导出透出；心跳是纯派生事实，不新增订阅、轮询、写盘或系统写入。
- FEAT-35：工具页新增"配置急救与备份管理"卡——列出 `games.json` 的既有备份（保存 / 导入 / 配置档切换 / 快照恢复 / 旧格式迁移 / 损坏副本），只读预览与当前配置的增 / 减 / 变 / 同差异，经配置写入工作单元两阶段恢复（恢复前再备份当前文件，恢复后自动核对两段订阅），并支持按原因保留最近 10 份与手动清理；清理只删备份、绝不触碰现网配置。
- FEAT-36：游戏优先级页新增"运行中进程核对（只读）"区——按当前配置读取运行中游戏 / 反作弊进程的实时优先级类、主处理器组亲和性掩码、内存优先级与电源节流状态，与运行时优化的配置期望逐项并列呈现"已生效 / 未生效 / 未运行 / 读取失败 / 不支持 / 跳过"；可隐藏 PID，刷新走页面忙碌门控，不轮询、不修改任何设置；配置不可读时只提示门禁、不枚举进程
- FEAT-34：优化事件兼容扩展来源、独立调用关联、稳定原因、策略来源／回退与单调动作耗时；事件页支持展开详情、筛选与一致的 Markdown / CSV 导出，历史记录明确未采集，写入和尾读均有界。
- **Deployment check wizard with a controlled callback drill (engineering review FEAT-33)**
- **Opt-in IFEO drift self-repair in startup maintenance (engineering review FEAT-32)**
- **Opt-in process scheduling hints (power-throttling opt-out and memory priority) in the optimization callbacks (engineering review FEAT-31)**
- **Session summary lines and Markdown / CSV session report export on the optimization-events page (engineering review FEAT-30)**
- **Read-only system health check on the Tools page (engineering review FEAT-29)**
- **Release integrity: SBOM, Authenticode signing access point and SECURITY.md (engineering review REL-03)**
- **Risk registry triaged with severity levels and an S1 release gate (engineering review DOC-06)**
- **App coverage joins the enforced ratchet and UI smoke gates releases (engineering review TEST-07)**
- **Doc gate validates scripts/ paths inside fenced code blocks (engineering review DOC-07)**
- **Composition root split with container resolvability tests (engineering review MAINT-15)**
- **Nightly repetition gate for race-sensitive tests (engineering review TEST-06)**
- **Automated guard for the frozen dependency direction (engineering review MAINT-14)**
- **Log-page level and keyword filtering (engineering review FEAT-26)**
- **Optimization-event session notifications (engineering review FEAT-25)**
- **Dismissible health-attention reminder card on the status page (engineering review FEAT-24)**
- **Battle.net and GOG scan sources (engineering review FEAT-23)**
- **Optimization-effect summary card on the Events page (engineering review FEAT-22)**
- **Opt-in "report-only" policy for foreign subscriptions (engineering review FEAT-21)**
- **"Restore to pre-one-click baseline" entry on the Auto-Optimize page (engineering review FEAT-20)**
- **Single-operation result envelope convention (engineering review MAINT-10)**
- **Per-game policy inheritance and override (engineering review FEAT-19)**
- **Optional per-entry process identity constraints (engineering review FEAT-18)**
- **Subscription reconciliation after every configuration change (engineering review RECON-01)**
- **Regular push/PR quality gate (engineering review CI-04)**
- **Hybrid-architecture affinity policy, P-core binding option (engineering review FEAT-15)**
- **Automatic baseline snapshot before the first system write (engineering review FEAT-14)**
- **Diagnostics report export and prefilled feedback issue (engineering review FEAT-17)**
- **Local game discovery with one-click add (engineering review FEAT-16)**
- **Automatic power-plan activation when configured games launch (engineering review FEAT-13)**
- **Interactive UI smoke: dialog paths, dark theme, no-clip probes and a CI channel (engineering review UI-03)**
- **Security static analysis and dependency-update automation (engineering review CI-03)**
- **Code coverage measurement and ratchet gate (engineering review TEST-05)**
- **GUI state snapshot and rollback center (engineering review FEAT-12)**
- **Interactive UI automation smoke and accessibility contract tests (engineering review UI-02)**
- **Scenario profiles for one-click game / daily switching (engineering review FEAT-11)**
- **Read-only update checker on the About page (engineering review FEAT-10)**
- **Session view for the optimization-event log (engineering review FEAT-09)**
- **Automatic power-plan restore when configured games exit (engineering review FEAT-08)**
- **Conflict detection in the read-only diagnostics report (engineering review FEAT-07, detection half)**
- **Full system-state snapshot export / restore / verify with a CLI (engineering review FEAT-06)**
- **Health center / one-click repair (engineering review FEAT-05)**
- **Session coverage duration on the optimization-events page (engineering review FEAT-28)**

### Changed

- **UI refresh**：重构 WinUI 3 界面壳和主要页面布局，加入统一的品牌标识、页面标题层级、工具栏表面、状态徽章和响应式滚动区域；保留现有导航、绑定、命令和系统操作边界。
- **UI redesign**：重新设计状态总览和自动优化页面，增加英雄区、能力网格、关键指标和分组操作，让页面在桌面宽度下更接近清晰的系统控制台。
- **UI refinement**：移除顶栏工作台标签；状态页能力卡改为双列，游戏清单仅显示每款游戏的优先级状态；游戏优先级页统一表头与列表列宽并简化进程核对标题；事件页增加今天 / 近 7 天 / 近 30 天筛选，以简洁卡片展示 7 / 30 天结局统计。
- **UI polish**：缩小并允许心跳状态指标换行；把心跳与 Foreign 订阅策略改为原生开关；事件摘要的 7 天与 30 天卡片在常见窗口宽度下并排显示。
- REL-05：发布版本校验脚本分别捕获 Worker stdout / stderr，检查 `--version` 的单行版本号及 `status --json` 的单行 JSON 信封、结构化结局与退出码；本地和 CI 发布链复用该门禁。
- 修正文档、Worker 日志与健康中心中配置不可读时“重新保存即可恢复”的错误指引，统一配置备份文件的唯一命名示例；缩短 README 的功能与页面说明，补入 VM 验收工具导航，并注明 2026-12-04 评审基线的快照时间。
- MAINT-19：测试分类与工作流 / 清单结构整理 —— 新增 `Unit`（未标记）/ `Process` / `Integration` 类别语义（13 个类补 Trait，`Concurrency` 保持正交；Integration 仍由 `GAMEOPTIMIZER_ITEST=1` 门控），发布链在跑完全部套件后按项目声明的类别各过滤执行一次；测试项目清单收敛为 `scripts/test-projects.ps1`（从 `GameOptimizer.slnx` 派生项目与类别，`build-winui.ps1` / `build-release.yml` / `coverage.ps1` / `concurrency-repeat.yml` / `quality.yml` 共用，新增测试项目只改解决方案）；两条 UI 冒烟通道的步骤收敛为 `.github/actions/ui-smoke` composite action；`AppTestHarness` 增加临时目录清理（实例释放 / 进程退出兜底），Worker.Tests 改用按进程唯一的临时根。
- MAINT-18：ViewModel 与机器级偏好的重复样板收敛（纯重构，行为零变化）——程序化回填的"抑制标志 + 同值强制 INPC"收敛为 `BackfillGuard`（6 处）；偏好保存的"后台写入 + 失败留痕"收敛为 `PreferenceSave.TrySaveAsync`（6 处，日志与用户文案逐字不变）；六份手工命令刷新清单收敛为 `CommandRefresh.Notify`（通知顺序不变）；四个页面的执行器构造行收敛为 `new ExclusiveOperationRunner(tracker, logger, this)`（`IOperationHost`，`LogContent` / 状态卡两类不同消息汇保留显式委托）；八个 `Registry*Preferences` 适配器的 DWORD 读写 try/catch 收敛为 `RegistryDwordPreference`（键名、默认值与三种"开启"语义原样保留）；`FormatSize` 仅两处，按"只合并 3 处以上调用"规则不合并。
- CFG-04：配置损坏 / 暂不可读时，新增、编辑、删除、批量添加与整包保存全部零写盘并返回带恢复指引的结构化错误（不再以"内置默认 ± 本次编辑"覆盖原文件）；替换既有 `games.json` 的写入默认先生成写前备份，备份失败即取消写入。
- CFG-05：`games` 与 `antiCheat` 都是显式空数组时按合法空配置加载（`Ok`，可驱动系统写入），已开启订阅按既有"空目标列表"规则禁用；只有"条目存在但全部无效"、段缺失或语法损坏仍判为配置损坏。
- 工程文档修正内存优先级、启动顺序、发布版本语法与安全导入边界；VM 事件验收兼容 FEAT-34 v2 扩展，卸载批次核对四条订阅。
- 现行工程文档对齐五套确定性测试、四层行 / 分支覆盖率门禁与 UI 发布条件（DOC-08）；文档检查直接对账解决方案测试项目和覆盖率 JSON，拦截数值 / 强制层 / 清单漂移；按 TRX 逐条结果纠正本轮 skipped 汇总并追加历史勘误。
- Windows 层在固定代码连续采集稳定后纳入行 / 分支覆盖率强制门禁（CI-10）；基线上移至 67.43% / 63.08%，其他层基线与既有容差保持不变，行 / 分支失败注入均已阻断。
- MAINT-17：工具页部署体检与自检演练独立为 DeploymentPanelViewModel，继续共用页面忙碌门、关闭保护与脱敏语义。
- Align CI Worker publishing with the local ReadyToRun settings and verify the native RTR header before packaging; official release artifact validation remains pending (REL-04).
- Add independent Win32 payload layout assertions and expand target admission, baseline ordering and unusable-configuration matrices across IFEO, startup maintenance and all Worker callbacks.
- Run release UI smoke for product behavior and shared dependency changes; unavailable history or a failed diff conservatively requires smoke, with a regular selector regression matrix (CI-09).
- Execute architecture boundary tests in regular quality builds, release builds and the local packaging workflow, preserving failure exit codes and TRX evidence (CI-08).
- **Event log reads the tail block instead of the whole file (engineering review PERF-03)**
- **Game scanner split by source, cancellable with progress (engineering review SCAN-02)**
- **Version formatting has a single implementation (engineering review MAINT-16)**
- **Atomic writes flush to disk before the replace (engineering review SET-05)**
- **Uninstall exit codes now reach the caller (engineering review INS-04)**
- **AGENTS.md feature constraints 11–15 collapsed to index form (documentation audit 2026-11-22; direction A of the DOC-04 follow-up decision, registered in dev-spec)**
- **The installer's /FORCE uninstall now warns about the IFEO takeover backup (engineering review INS-03)**
- **Startup maintenance orchestration extracted to a testable service (engineering review MAINT-11)**
- **Risk-register housekeeping (docs maintenance)**
- **The uninstaller's keep-data silent semantics are now explicit (engineering review VM-03)**
- **Coverage ratchet now judges branch coverage (engineering review CI-06)**
- **GamePriorityPage's every-navigation reload is now a pinned decision (engineering review UI-04)**
- **Page and dialog presentation boilerplate converged onto base classes (engineering review UI-03)**
- **Five overlong methods split stepwise into private methods (engineering review MAINT-09)**
- **Four WMI subscriptions collapsed onto one descriptor implementation (engineering review MAINT-06)**
- **games.json codec extracted from the settings store (engineering review MAINT-08)**
- **File I/O retry pipeline converged into one shared implementation (engineering review MAINT-07)**
- **CI action versions unified (engineering review CI-05)**
- **First analyzer rule batch enabled (engineering review CI-07)**
- **Documentation index and doc-gate governance tightened (docs maintenance)**
- **AGENTS.md restructured into "frozen constraints + current red lines + a specialized-doc index" (engineering review DOC-04)**
- **Local scratch / temp residue removed and the VM-acceptance tooling is now a single copy (engineering review MAINT-06)**
- **The main window has a minimum size**
- **Game power plan renamed and its processor ceiling pinned to 100%**
- **Second-round UI copy polish**
- **Cleaner primary UI copy and a Chinese desktop shortcut name**
- **The update check is asynchronous end to end and can be cancelled (engineering review NET-01)**
- **Battery-aware game power plan and read-only hardware awareness (engineering review PWR-04)**
- **CI pipeline hardening (engineering review CI-02)**
- **`StateSnapshotService` split into capture / verify / restore collaborators (engineering review MAINT-05)**
- **`CommandRouter` split into a command table and two collaborators (engineering review MAINT-04)**
- **One binding-query surface and an honest deletion name (engineering review WMI-03)**
- **A structured restore outcome, not just localized failure text (engineering review WMI-04)**
- **The three documented promises are contract-pinned and the 2026-10-24 review round is fully closed (engineering review DOC-03)**
- **The consolidated VM acceptance batch is ready and its environment boundary recorded (engineering review VM-04, partial)**
- **The release pipeline's remote first run (engineering review REL-02 rehearsal)**
- **The published Worker is ReadyToRun-compiled (engineering review PERF-02)**
- **Hardware topology probe hardening (engineering review MAINT-13)**
- **The uninstall-registry enumeration in the game scanner is single-sourced (engineering review MAINT-12)**
- **Corrected two comments that contradicted the implementation (engineering review DOC-05, comment-only)**
- **All four WMI subscriptions are now covered by the diagnostics report, selfcheck and health repair (engineering review FEAT-27)**

### Fixed

- M30-R01～M30-R10：收口 2026-11-30 复核清单的未完成子探查——配置档案与状态快照统一使用耐久原子写入，日志轮转允许读者句柄并执行有界重试，电源方案活动标记与 WeGame JSON 路径解析覆盖实际格式，部署体检按最严重状态聚合，旧配置候选探测保持纯读，页面耗时操作统一经过忙碌门，默认 Windows.Tests 保持系统写入门控，配置保存成功后更新最近可用状态，稳定文件错误不再进入重试窗口。
- INS-06：安装器 / 卸载器不再通过 `tasklist | findstr` 的管道退出码推断进程状态，直接验证 `tasklist` 查询成功并匹配输出；查询失败时安装、升级和卸载统一 fail-closed，以退出码 `3` 保留文件不覆盖。
- CFG-06 / CFG-07：`games.json` 缺少 `games` / `antiCheat` 数组或可选策略字段类型错误时统一判为不可应用；只有字段缺失才继承默认策略，显式空数组仍是合法空配置。
- PWR-06 / PWR-07：`powercfg` 只使用系统 `GetOEMCP` 解码，编码无法确认时不启动子进程；超时进程树终止返回可确认结局，杀树失败或状态未知不再报告为已清理。
- SET-08：配置写前备份改用毫秒时间戳 + GUID，使用不覆盖复制并保留旧秒级命名的读取兼容性，连续保存不会覆盖旧恢复点。
- UI-06：配置结局与操作反馈可见性 —— 导出预览携带配置来源（`SettingsExportContent.Source`，不进入导出文本）：配置损坏 / 读取失败时**拒绝导出**并在提示条给出修复指引（界面列表只是内置默认的展示兜底，不能伪装成已保存的配置），文件不存在时允许导出但预览对话框以警告样式与提示条同时标注"内置默认列表、不是已保存的本机配置"；忙碌期间被拒绝的操作不再静默——`ExclusiveOperationRunner` 把拒绝语统一写入页面提示条（返回值仍供对话框 / 日志使用）；新增文案进 `ViewModelText` 单源。
- INS-05：安装器目录门禁与快捷方式 Shell 上下文 —— 交互目录页与静默安装（`/S` + `/D=`）都拒绝盘符根、UNC 服务器 / 共享根、主要系统根目录与"非空且非本工具安装"的目录（标记含新栈 App / Worker 与旧版 `SetAntiCheatOptimizer.ps1` / `GuiHost.exe`，旧版就地升级不受影响；静默退出码 `5`，零写入），杜绝装进共享目录（如 `D:\Games`）后卸载递归删除用户文件；快捷方式改为 all-users 上下文（公共桌面 / 所有用户开始菜单，安装 / 卸载对称，旧"当前用户"残留一并清理），跨账户 UAC 提权时快捷方式出现在实际用户可见位置；卸载的递归删除前重跑同一根目录守卫并复核本工具标记（卸载器被复制到磁盘根目录运行、含 `/FORCE` 时拒绝整目录删除），卸载启动器收尾由 `rmdir /s` 改为非递归清理（只删自身文件、目录已空才移除）。残余边界登记为开放风险条目 60。
- CI-12：发布工作流安全加固 —— 版本输入与步骤输出经 `env:` 传入 pwsh（自由文本不再进入 shell 解析，非法版本在解析步骤以校验失败退出）；权限改为逐 job 声明（顶层只读，仅发布 job `contents: write`）；全部 GitHub Actions 钉到提交 SHA（Dependabot 周更继续覆盖）；新增按 ref 的 `concurrency` 组，串行化同一 ref 的发布。
- CI-11：构建输出树统一为单一口径 —— `GameOptimizer.slnx` 只声明 x64 平台并逐项目映射，所有 build / test / publish 入口显式传 `-p:Platform=x64`，产物恒在 `bin\x64\<Configuration>\`（不再出现 `bin\Release` 与 `bin\x64\Release` 双树、`--no-build` 读到陈旧程序集）；卫生门新增平台无关 `bin\Debug` / `bin\Release` 树的断言，UI 冒烟默认应用路径同步为 `bin\x64`。
- SET-07：配置条目的语义相等（导入预览的"同名同值 / 覆盖"、`verify-state` 的配置核对）收敛为 `GameSettingsSemantics` 单点并比较全部生效字段（含 `InstallRoot` 与 FEAT-19 覆盖），只差策略字段的导入不再被误报"完全相同"；进程名去重统一按归一化名（缺省 `.exe`），`game` 与 `game.exe` 在新增 / 编辑 / 导入合并 / 本机发现中视为同一映像，WQL 目标构造也归一化去重。
- SNAP-01：快照读取层按与配置校验同源的范围校验 IFEO 值（`CpuPriorityClass` 1–6 / `IoPriority` 0–3），越界条目在恢复时跳过、核对时按无法核对（`SnapshotUnknown`）呈现，非法值不再进入恢复写入面；`settings.outcome` / `ifeo.ownership` 增加 `Enum.IsDefined` 闭合，`"99"` 之类的数字字符串不再被当作合法枚举接受。
- SEC-07：非法安装目录约束（非法字符 / 通配符 / 引号 / 超长 / 相对路径，可经快照或手工条目绕过保存校验）在运行时不再放行，而是一律按不匹配跳过并留痕（`IdentityRejected`）；合法约束还必须是绝对路径，既有匹配行为不变。
- ONECLICK-01：一键全开的 IFEO 步骤先逐条读取现网归属并与目标值比对，一键前已处于目标值（本工具写入且有备份）的游戏归为"已应用"；撤销计划只携带本次真正改变的游戏子集，撤销不再把一键前已设置的游戏回滚到更早状态。
- WMI-06：WMI 枚举（`searcher.Get()`）、对象写入（`Put`）与删除（`Delete`）也显式使用共享的 30 秒操作超时（此前只有连接阶段受 `ConnectionOptions.Timeout` 约束）；WinMgmt 停止或提供程序挂起时订阅查询 / 启用 / 禁用不再有无限等待窗口。
- PWR-05：`powercfg` 无法启动时，电源方案改名与删除和其他命令一样折算为结构化失败（不再向用例层抛异常）；`PowerPlanService` 的删除 / 既有方案更新入口同样把适配器契约外异常折算为失败结果，错误文案与运行层失败一致。
- MIG-03：`migrate-wmi` 对目标列表为空的订阅不再生成空查询（此前会抛参数异常使整次迁移崩溃），改以 `SkippedEmptyTargets` 结构化跳过并由散落清理移除旧订阅；单条订阅的契约外异常折算为该条 `Failed` 且不影响另一条，迁移失败与终验残留同时进 `Error`。
- ERR-05：Worker 未处理异常（命令处理函数抛出的契约外异常、入口与分发前的异常）折算为退出码 `1` 并以 Critical 写入 `worker.log`；退出码集合仍只有 `{0, 1, 2}`，日志设施不可用时退回标准错误且不改变退出码。
- Probe power throttling and memory priority independently through their interfaces; cache capability failures separately and report access errors without blocking optimization.
- Clean Cross cache entries bottom-up without recursive directory deletion; preserve and report nested links, unreadable entries and their parent directories.
- Reject malformed JSON entry and priority types through the shared settings codec, preserving valid entries and preventing invalid profile content.
- Classify games.json from actual read failures: only confirmed file absence enables defaults; access denial, directories, invalid or unavailable paths stay transient.
- Correct the Win32 memory priority Normal value to 5; preserve normal processes and independently verify the result on an owned child process (SYS-02).
- **`migrate-wmi` no longer deletes the stable-named legacy subscriptions it failed to migrate (engineering review MIG-02)**
- **Documentation audit fixes (2026-11-22)**
- **IFEO values are snapshotted and restored verbatim for REG_EXPAND_SZ (engineering review IFEO-03, commissioned as a supplementary task)**
- **WMI subscription restore verification now compares the filter's event namespace and query language (engineering review WMI-05)**
- **The installer no longer accepts silently failed file copies (engineering review INS-02)**
- **Removed the last two UI-thread system writes (engineering review UI-05)**
- **Fixed a process-crash race in the optimization-event notification watcher (engineering review LIFECYCLE-03)**
- **Auto-optimize page now honors the CFG-01 configuration gate (engineering review CFG-02)**
- **profiles.json writes use a unique temp file (engineering review SET-04)**
- **Status page now flows through the shared exclusive-operation runner (engineering review LIFECYCLE-02)**
- **Feedback page outbound disclosure (engineering review PRIV-01, carried over from the 2026-11-17 round)**
- **The UI smoke script now runs the binary it actually builds**
- **Game scanner per-item and per-source exception boundaries completed (engineering review SCAN-01)**
- **Log rotation now happens inside a cross-process critical section (engineering review LOG-02)**
- **Diagnostics-report and settings exports are now atomic (engineering review FILE-01)**
- **Release-tag version now reaches the App / Worker binaries (engineering review REL-01)**
- **Documentation consistency pass after the 2026-11-07 round closed**
- **Three silent exception swallows that disabled their traceability channels (engineering review ERR-04)**
- **Stale assertion in the gated WMI migration integration test (VM-02 finding F-1)**
- **Acceptance-script baseline for the import backup (VM-02 finding F-2)**
- **Unhandled UI exceptions are triaged instead of silently swallowed (engineering review ERR-03)**
- **File-log appends no longer fail silently or collide across processes (engineering review LOG-01)**
- **`games.json` writes are serialized across processes and no longer share a fixed temp path (engineering review SET-03)**
- **Protected system processes are rejected at every configuration entry and at runtime (engineering review SEC-05)**
- **A non-numeric `schemaVersion` no longer escapes as an exception**
- **IFEO empty-key cleanup no longer misreports a concurrent rebuild as a restore failure (engineering review IFEO-02)**
- **Consistent power-plan error channel, argument passing and startup path (engineering review PWR-03)**
- **ACL repair keeps every Deny ACE; one hardened-baseline source (engineering review ACL-02)**
- **Bounded `root\cimv2` reads on the anti-cheat callback path (engineering review RES-02)**
- **Resource lifetime and a bounded subscription-gate wait (engineering review RES-01)**
- **Config import boundaries and import-result counts (engineering review SET-02)**
- **Batch result aggregates now follow the `OperationStatus.IsFailure` presentation rule (engineering review ERR-02)**
- **Environment-gated integration tests now report as skipped instead of falsely passing (engineering review TEST-04)**
- **Diagnostics report masking now covers all free text, not just the fixed fields (engineering review DIAG-01)**
- **Preset batch adds now write the configuration once and converge enabled subscriptions immediately (engineering review SET-01)**
- **One-click revert now restores only what the one-click run itself created (engineering review OC-01)**
- **IFEO priority status no longer confuses "a value exists" with "this tool wrote it" (engineering review IFEO-01)**
- **The power-plan runner no longer deadlocks on stderr, no longer orphans a timed-out child, decodes output with the system OEM code page, and applies settings in-process (engineering review PWR-02)**
- **Data-directory ACLs are now validated and repaired on every start (engineering review ACL-01)**
- **Cross cache cleanup is preview-first and only inside a real League install (engineering review CROSS-01)**
- **Legacy-settings import trust boundary (engineering review SEC-02)**
- **Uninstall/installer safety gates and 64-bit registry view (engineering review INS-01)**
- **Power-plan ownership by fixed GUID, with compensation when creation fails (engineering review PWR-01)**
- **One instance, one writer, and a close that cannot truncate a write (engineering review LIFECYCLE-01)**
- **Incomplete WMI subscriptions are repaired and an empty target list disables the subscription (engineering review WMI-02)**
- **Rebuilding a WMI subscription is a guarded transaction, not a blind delete-then-create (engineering review WMI-01)**
- **A configuration that cannot be read no longer acts as an empty one (engineering review CFG-01)**

### Security

- IFEO drift repair now shares process target admission and ensures the initial baseline before its first write, reporting rejected targets and snapshot failures.
- **Every P/Invoke declaration is source-generated and resolves only from System32 (engineering review SEC-04)**
- **Release checksum manifest and a documented privilege boundary (engineering review SEC-03)**

## [1.0.0] - 2026-10-24

> 首个 .NET 10 + WinUI 3 版本（2026-10-24）；逐条历史见 git 提交记录。

