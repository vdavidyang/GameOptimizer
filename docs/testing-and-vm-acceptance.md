# 测试与隔离 VM 验收

> 状态：现行规范；测试门禁与环境验收口径以本文为准。

GameOptimizer 同时包含确定性 .NET 逻辑和机器级 Windows 状态。常规门禁应与真实注册表 / WMI / 电源计划写入隔离；安装及系统行为须在一次性 Windows VM 中验证。

> 最后核对：2026-12-20（同步 MAINT-34 结构化 JSON 结局字段、REL-05 发布 stdout 检查和 DOC-11 文档门禁；测试项目与环境验收边界已复核）。

## 测试层级

| 层级 | 项目 / 路径 | 默认行为 |
| --- | --- | --- |
| Core 单元测试 | `tests/GameOptimizer.Core.Tests` | 确定性运行，不要求 Windows 系统状态；含优化事件记录的格式 / 尾部读取 / 5 MB 轮转 / 残行容错（用例自建临时目录，不碰 `%ProgramData%`）、配置导出 / 导入的 schema 逐字节同形 / 差异四类 / 确认前不写盘 / 写前必备份 / 合并语义 / 导入后订阅核对（同样用例自建临时目录） |
| 架构守卫测试 | `tests/GameOptimizer.Architecture.Tests` | 冻结依赖方向的自动化守卫（MAINT-14，AGENTS.md 冻结约束 1）：IL 元数据断言（NetArchTest，编译产物）——Core 不触碰 Windows API 类型、App 的 ViewModel 与页面 / 对话框代码后置不依赖 `GameOptimizer.Windows`、Worker 不依赖 App、Windows 不依赖 App / Worker；csproj 断言——Core 的包引用不含 Windows API 包、项目引用只允许既定方向。全绿为基线态；违规注入（Core 加 `System.Management` 包、ViewModel 引用 Windows 适配器）实测三例转红。不做源码正则扫描；不进覆盖率分层（对产品程序集的覆盖已由各自套件计入分母） |
| App ViewModel 交互回归 | `tests/GameOptimizer.App.Tests` | 引用 WinUI App 工程但不实例化 XAML：内存假件驱动真实 Core 用例装配 ViewModel，确定性锁定状态回填、忙碌门控、订阅开关、一键全开/撤销、游戏编辑校验、优化事件面板的映射 / 排序 / 脱敏 / 只读边界、配置导出 / 导入的门控 / 结果文案 / 导入后订阅重建，以及自检诊断报告的渲染 / 脱敏只重画不重读 / 门控 / 零系统写（不触碰 WMI / 注册表 / powercfg）。csproj 设 `CopyLocalLockFileAssemblies=true`：`UseWinUI=true` 使测试工程保持 Library、包运行时资产默认不复制（testhost 启动即崩），显式开启后复制 |
| Windows 适配器测试 | `tests/GameOptimizer.Windows.Tests` | 解析、受控文件系统 / 自建进程与进程间原语（命名互斥量：跨进程锁 / 单实例，每例独立名字、不触 WMI / 注册表 / powercfg）测试默认运行 |
| Worker 命令路由测试 | `tests/GameOptimizer.Worker.Tests` | 确定性运行：假 `IWorkerUseCases` 与假 `IOptimizationEventLog` 注入真实 `CommandRouter`，锁定命令 × 关键分支的退出码矩阵（含三个快照命令、四个只读 JSON CLI 入口与 `broker` 固定命令的参数形态与旗标）与固定命令约定，并锁定回调结局 → 事件字段的折算（不触碰 WMI / 注册表 / powercfg / 真实进程）；另含 `SelfCheckReportLogger` 的直接渲染用例（注入结构化诊断报告断言日志行，MAINT-04） |
| Windows 集成检查 | `tests/GameOptimizer.Windows.Tests` | 检查当前 Windows 环境的测试要求 `GAMEOPTIMIZER_ITEST=1`；未设置时在测试报告中显示为 skipped（`IntegrationFactAttribute` 发现期置 `Skip`，不混入通过数——TEST-04），设置后 13 例真实执行：`SystemIntegrationTests` 9 例是只读冒烟检查（FEAT-16 起含本机游戏安装扫描的真机只读冒烟），`WmiMigrationIntegrationTests` 2 例含 WMI 写入（自建唯一命名对象并清理），`IfeoExpandSzRestoreIntegrationTests` 1 例含真实注册表写入（IFEO-03 判别：外部 REG_EXPAND_SZ 接管 → 还原 → 未展开原文逐字写回；专用测试进程名 + finally 确定性清理），`WindowsRunningProcessInspectorTests` 1 例自建子进程做运行态读回（FEAT-36：优先级 / 亲和性 / 电源节流状态；子进程自行退出，不残留系统状态）；均不等于完整安装 / 升级验收 |
| 交互式 UI 自动化冒烟 | `tests/GameOptimizer.UiSmoke`（经 `pwsh scripts/ui-smoke.ps1`） | **需无人操作的可交互提升会话，不在解决方案与默认计数中**；CI / VM 触发通道为 `.github/workflows/ui-smoke.yml`（手动 + 每周，交互式 windows runner，不混入确定性门禁），另由 `build-release.yml` 按 CI-09 变更范围在发布前运行。FlaUI / UIA3 只读驱动真实 App：七页 × 1040×720 / 800×600、200% 文本缩放、深色主题、高对比度，断言导航 / 标题 / 可访问名称 / 键盘焦点 / 关键控件水平边界 / 刷新后开关状态可读 / 忙碌禁用 / 错误 InfoBar、只读对话框路径（编辑 / 预设 / 导出 / 导入取消、快照两阶段门控与 dry-run 预览）与“关键说明文本不得裁切 / 不得被挤成竖排”探测点，截图与结构化节点证据写入被忽略的 `artifacts/ui-smoke/`；不改系统显示缩放（非 100% 会话用 `--expect-dpi-percent` 断言），文本缩放 / 主题 / 高对比度含崩溃标记还原。覆盖范围与未覆盖项见 [UI-03 档案](development/review-tasks/2026-11-07/UI-03.md)；讲述人端到端朗读与人工视觉走查仍属人工 / 后续工作（开放风险条目 8） |
| 安装与系统行为 | 隔离 Windows 10/11 x64 VM | 更改 WMI、IFEO、电源计划、迁移、ACL 或卸载行为时需要验证 |

设置 `GAMEOPTIMIZER_ITEST=1` 前，先检查集成测试源码，并只在适合的测试机上运行。修改系统状态的验收使用可还原快照的 VM。隔离 VM 批次运行 `dotnet test` 时把确定性用例与 13 例集成检查**分开计数**（报告中的 `skipped` 不混入通过数，未设置环境变量的运行不得记为"集成检查已执行"）。

Windows 的 Cross symlink 用例另按提升身份门控，与 `GAMEOPTIMIZER_ITEST` 无关；缺少权限时报告 skipped。汇总时按 TRX 的逐条 `UnitTestResult outcome` 计数，不能仅依赖可能与条目不一致的 `Counters.notExecuted`。

## 仓库门禁

依赖：Windows 10/11 x64、由 `global.json` 选择的 SDK（10.0.400 及其 roll-forward 设置）、PowerShell；打 NSIS 安装包还需要 NSIS。

```powershell
# Release 构建：零警告、零错误（本地宽松；CI 构建步骤另加 -warnaserror 机控）
# CI-11：所有 build / test 入口统一传 -p:Platform=x64，产物恒在 bin\x64\<cfg>；
# check-repo-hygiene.ps1 会拒绝平台无关的 bin\Release / bin\Debug 树。
dotnet build GameOptimizer.slnx -c Release --nologo -p:Platform=x64

# 确定性测试项目（清单单一来源：GameOptimizer.slnx；脚本派生项目路径与已声明类别）
pwsh scripts/test-projects.ps1
$projects = @(& ./scripts/test-projects.ps1)
foreach ($project in $projects) {
    dotnet test $project.Path -c Release --nologo -p:Platform=x64
}

# 真实系统集成检查（9 例只读 + 2 例 WMI 写入验证 + 1 例真实注册表写入判别 + 1 例运行态读回，共 13 例），仅在隔离 VM 运行；
# 未设置环境变量时报告为 skipped，不计入通过数
$env:GAMEOPTIMIZER_ITEST = '1'
dotnet test tests/GameOptimizer.Windows.Tests/GameOptimizer.Windows.Tests.csproj -c Release --nologo -p:Platform=x64
Remove-Item Env:GAMEOPTIMIZER_ITEST

# 代码覆盖率：四组 cobertura + 分层并集摘要 + ratchet（强制层 Core / Worker / App / Windows，行 + 分支双口径）
# 产物：artifacts/coverage/summary.md、summary.json 与四份 coverage.cobertura.xml
# 基线：docs/development/coverage-baseline.json（用 -UpdateBaseline 显式重定）
pwsh scripts/coverage.ps1

# 完整本机构建 / 测试 / 发布 / 安装包流程
pwsh scripts/build-winui.ps1

# 竞争 / 时序敏感用例的夜间重复门（TEST-06：Category=Concurrency 标记用例 × 20 次，
# 失败上传 trx；不属于提交 / 发布门禁，CI 通道 concurrency-repeat.yml；
# 含该标记的项目集合由 scripts/test-projects.ps1 -ConcurrencyOnly 派生）
dotnet test tests/GameOptimizer.Core.Tests/GameOptimizer.Core.Tests.csproj -c Release --nologo -p:Platform=x64 --filter "Category=Concurrency"
dotnet test tests/GameOptimizer.App.Tests/GameOptimizer.App.Tests.csproj -c Release --nologo -p:Platform=x64 --filter "Category=Concurrency"

# 交互式 UI 自动化冒烟（自提升；不在解决方案 / 确定性计数；CI 通道 ui-smoke.yml）
# 只读交互；桌面需无人操作；证据写入被忽略的 artifacts/ui-smoke/<时间戳>/
# 非 100% 缩放会话加 -ExpectDpiPercent <N> 断言渲染 DPI（套件不改系统缩放）
pwsh scripts/ui-smoke.ps1

# 已跟踪文件卫生检查
pwsh scripts/check-repo-hygiene.ps1

# 文档链接 / 锚点 / 代码围栏检查（CI 同步执行）
pwsh scripts/check-doc-links.ps1
```

该门禁同时校验页内与跨文件锚点（按 GitHub slug 规则：小写、去标点与 emoji、空格转 `-`）、HTML `id` / `name` 显式锚点、代码围栏配平、每份文档唯一 H1 与标题层级不跳级；`{#id}` 不是 GitHub 锚点语法，会被判为断链。脚本还会扫描尚未 `git add` 的新文档，并对 README / 使用指南 / 故障排查三份用户文档点查易漂移计数 / 已废止行为短语（如"四个开关 / 三张系统状态卡 / 拓扑只用于呈现 / Windows 节能默认值"）——这三份文档只描述当前形态，出现即失败。2026-11-20 起，门禁还会校验表格分隔行（表头后直接跟数据行会失败）、每轮 `review-tasks/<轮次>/INDEX.md` 是否在 [docs/README.md](README.md) 登记、已收口计划是否移入 `archive/`，以及任务编号是否跨轮重复（历史重号 `MAINT-06` / `UI-03` 已在[任务档案总索引](development/review-tasks/README.md)登记，新增重号失败）。2026-11-22 起，门禁还会校验 docs/README.md 轮次行状态与对应计划状态头的一致性（轮次行标记进行中而计划已收口即失败）、archive/ 计划行的状态列必须是“已归档”；现行文档的「最后核对 / 更新于」日期戳早于该文件最后一次提交时打印非失败提示（刷新戳或复核内容即消除）。2026-12-03 起，门禁还校验[开放风险登记表](development/open-risks.md)的风险编号在全表（主表与已接受表合计）唯一。

### UI 冒烟影响范围选择

[`detect-ui-changes.ps1`](../scripts/detect-ui-changes.ps1) 定义发布前的保守影响范围；[`test-ui-change-selector.ps1`](../scripts/test-ui-change-selector.ps1) 在隔离 Git 夹具验证代码 / 依赖 / 文档、首次发布及差异失败矩阵，quality 每次运行。

### 测试类别（MAINT-19）

确定性用例可用 `Trait("Category", ...)` 过滤，分类不改变用例本身、也不把任何一类移出默认套件：

| 类别 | 含义 | 过滤表达式 |
| --- | --- | --- |
| （未标记） | 内存假件 / 临时目录上的纯逻辑与 ViewModel 用例 | `Category!=Process&Category!=Integration` |
| `Process` | 触碰真实操作系统原语但使用独立名字：真实注册表测试键（HKCU）、子进程、命名互斥量、原生自进程查询、临时 symlink | `Category=Process` |
| `Integration` | 真实机器状态（WMI / powercfg / 真实 IFEO 写入），仍由 `GAMEOPTIMIZER_ITEST=1` 在发现期门控（未设置时整类 skipped） | `Category=Integration` |

`Category=Concurrency` 与上述正交，只用于夜间重复门。项目清单与"每个项目声明了哪些类别"由
`scripts/test-projects.ps1` 从 `GameOptimizer.slnx` 与测试源码派生（`build-winui.ps1`、`coverage.ps1`、
`build-release.yml`、`concurrency-repeat.yml`、`quality.yml` 共用；新增测试项目只需加入解决方案）；
`build-release.yml` 在跑完全部套件后按每个项目声明的类别各过滤执行一次，作为类别过滤可用的发布链证据。

```powershell
# 类别过滤（任意测试项目；示例为 Windows 套件）
dotnet test tests/GameOptimizer.Windows.Tests/GameOptimizer.Windows.Tests.csproj -c Release --nologo -p:Platform=x64 --filter "Category=Process"
dotnet test tests/GameOptimizer.Windows.Tests/GameOptimizer.Windows.Tests.csproj -c Release --nologo -p:Platform=x64 --filter "Category=Integration"
dotnet test tests/GameOptimizer.Windows.Tests/GameOptimizer.Windows.Tests.csproj -c Release --nologo -p:Platform=x64 --filter "Category!=Process&Category!=Integration"
```

DOC-08 起文档门禁还核对 dev-spec 的当前测试项目清单与 `GameOptimizer.slnx`、段落和表格总数与各套件合计，以及覆盖率表的程序集、行 / 分支百分比、行计数和强制标记与 `coverage-baseline.json`；缺失、重复或漂移均失败，历史快照不回写。DOC-11 起门禁同时核对当前计划、轮次 `INDEX.md`、任务档案与两处文档导航的执行状态和任务数量；当前测试基线日期必须与测试基线历史最新条目一致。`check-doc-links.ps1` 还要求 `[Unreleased]` 唯一，且该段内的变更小节和带任务编号 / 标题的条目不能重复。

`scripts/build-winui.ps1` 会构建、运行由 `GameOptimizer.slnx` 派生的全部测试项目（Core / Architecture / App / Windows / Worker）、自包含发布 App 和 Worker 的 `win-x64` 目录，并在未跳过时调用 NSIS。REL-05 发布门禁使用分离的 stdout / stderr 捕获，验证 Worker `--version` 为单行版本号、`status --json` 为单行有效信封且结构化状态与结局码一致。CI 也会执行构建、测试、发布和安装包打包。门禁规则见 [AGENTS.md](../AGENTS.md)，开发流程见 [CONTRIBUTING.md](../CONTRIBUTING.md)。

"零警告"自工程评审 CI-01 起由流水线机控而非评审记忆：CI 构建步骤单独带 `-warnaserror`，并以
`if ($LASTEXITCODE -ne 0) { exit 1 }` 守卫退出（`dotnet build` 的警告本身不产生非零退出码，且 Actions
以点源脚本执行步骤、原生命令失败不改变步骤退出码，两者缺一门禁就是空转）。本地构建与 `build-winui.ps1`
仍不带该开关——警告照常报告、不中断迭代。CI-01 时该机控只在 tag 发布流水线（`build-release.yml`，
仅 `v*` tag / 手动触发）生效，常规 push / PR 既不跑卫生与文档检查、也不强制零警告——该空窗由
CI-04（2026-11-18）闭合：新增 `.github/workflows/quality.yml`，仓库卫生与文档检查在每次
push main / PR 无条件运行，代码变更（由 `scripts/detect-code-changes.ps1` 分类——全部变更为
Markdown / `docs/**` / `LICENSE` 时判 docs-only，判定不可定一律按代码处理）时额外执行同一款
Release `-warnaserror` 构建，带警告的常规提交自此在流水线变红。CI-08 起 quality 在代码变更时还执行
Architecture.Tests；四个产品测试项目及其覆盖率由 `coverage.yml` 执行（该工作流的 `paths-ignore` 只影响它自己，不再意味着文档变更绕过一切门禁）；tag 发布门禁仍由
`build-release.yml` 独占。怀疑某分支带警告时，对 `quality.yml` 执行一次 `workflow_dispatch`
（无 paths 过滤、分类 fail-safe 按代码处理）即可得到红/绿结论。

CI-02 起，构建 job 设 60 分钟超时；NuGet 还原缓存 `~/.nuget/packages`（键为 `global.json` +
`Directory.Packages.props` 的内容哈希，未命中或缓存损坏时照常全量还原，正确性不依赖缓存）；四段测试
逐项目写 trx，失败时上传 `test-results` 产物（保留 7 天，成功运行不上传）；NSIS 固定 Chocolatey 版本
`3.13.0`。CI-08 起发布链增加 Architecture，现为五段测试并独立保留 TRX。远端 `workflow_dispatch` 的实际缓存命中与产物上传待在可运行的远端复核（开放风险条目 34）。

TEST-05 起，代码覆盖率由 `pwsh scripts/coverage.ps1`（CI 为独立的 `.github/workflows/coverage.yml`，
push main / PR / 手动触发）机控：`coverlet.collector` 为四组确定性测试各产出一份 cobertura，脚本按
「程序集 + 绝对源文件 + 行号」取并集得到 Core / Windows / App / Worker 四层覆盖率，与
`docs/development/coverage-baseline.json` 比对后对**强制层（Core / Worker / App / Windows，CI-10 起）**执行 ratchet——行覆盖与
分支覆盖（CI-06）都只允许持平或上升，行下降超过 0.1、分支下降超过 0.25 百分点即退出 `1`（容差只吸收
并发 / 时钟相关用例的抖动，不用于掩盖真实下降；分支容差按实测定值——同一提交树 Core 分支存在
±0.14 百分点抖动，竞态用例走向所致，行覆盖无此现象）。Windows 在 CI-10 固定代码复测稳定后纳入行 / 分支强制门禁，基线未下调、容差未扩大；真实系统集成仍按环境门控单列。App 自
TEST-07 进入强制层：合并与分组表都排除 XAML / WinRT 源生成器产物（`obj/` 下的生成文件——
任务边界"不追求 XAML 生成代码的覆盖率"，生成代码无法被确定性 ViewModel 测试覆盖），手写
code-behind（`*.xaml.cs`）保留在分母；基线以 `-UpdateBaseline` 显式上移并说明。UI 冒烟自
TEST-07 起为发布前置：`build-release.yml` 的 `ui-smoke` job 在 UI 面变更时运行，结论进
[发布检查单](release-checklist.md)。产物 `artifacts/coverage/`（四份 cobertura +
`summary.md` / `summary.json`）在 CI 失败时也上传。
本机数字与首轮基线见 [dev-spec 覆盖率基线](dev-spec.md#覆盖率基线)。`tests/GameOptimizer.UiSmoke` 不引用
采集器，不进分母；覆盖率只作度量，不替代隔离 VM 验收。

## 历史门禁与验收记录

当前确定性门禁的测试计数统一维护在 [dev-spec 当前测试基线](dev-spec.md#当前测试基线)，逐次收口的计数与"行为不变"证据追加在 [测试基线历史](development/test-baseline-history.md)；本节只保留带日期的验收记录，其中的计数是当时快照、不随基线回写。

日期为 2026-10-06 的 P6 报告记录：Release 构建零警告 / 零错误，Core 135/135、Windows 22/22 通过，构建 / 测试 / 发布 / NSIS 全链路通过。报告同时注明环境门控集成检查未运行，隔离 VM 验收仍待完成。这些是 P6 文档中的历史结果，不是本次文档更新重新运行的结果。

2026-10-07 的 VM-01 全链路验收在开发机执行（用户明确授权以本机替代一次性隔离 VM）：验收矩阵 13 行中 11 行通过、1 行部分通过（App 交互控件由 `App.Tests` 确定性锁定）、1 行未执行（DPI / 无障碍）；"Worker 会话行为"的重启后持久性亦未执行（该行按通过计），期间发现并修复电源计划解析（Win10 zh-CN 真实输出格式）与 WMI 检查异常逃逸两个缺陷，新增 2 个解析回归测试（Windows 64/64）。完整记录见 [vm-acceptance-2026-10-07.md](archive/vm-acceptance-2026-10-07.md)，未执行项与一次性隔离 VM 复跑建议同记录。

2026-11-07 的 VM-02 批次同样在本机执行（同 VM-01 先例：本机无 Hyper-V / VMware / VirtualBox，用户明确授权以开发机替代一次性隔离 VM，因此没有快照回滚）。确定性门禁 Release 0 警告 0 错误（当时 1191 通过 + 10 skipped，见[测试基线历史](development/test-baseline-history.md)的 FEAT-12 记录）；`GAMEOPTIMIZER_ITEST=1` 的门控检查（当时 10 例，FEAT-16 起 11 例）全部真实执行——首轮 9 通过 + 1 失败为该用例自身的陈旧断言（缺陷 F-1，产品行为正确），修复后复跑 267/267、0 skipped；批次 3 首轮 58/59 为脚本基线取样缺陷（F-2，修复后 59/59）、批次 4 15/15；另有 8 组定向取证覆盖数据目录 ACL 修复、状态快照恢复、配置写锁与日志竞争、WMI 完整度收敛、单实例 / SYSTEM 上下文、受保护进程准入、电源计划 GUID 语义与 AC/DC 回读、Cross 的 junction 边界。23 条 VM 触发条目中闭环 3 条（17 / 22 / 26）、部分取证 13 条、未覆盖 7 条（19 / 20 / 25 / 28 / 32 / 35 / 37，需安装轮次、干净 VM 或可交互会话）。全部写入在收尾时还原（`games.json` 哈希、两条订阅、电源方案、IFEO 备份与 ACL 逐项核对）。完整记录见 [VM-02 档案](development/review-tasks/2026-11-07/VM-02.md)。

## 隔离 VM 准备

1. 使用可丢弃的 Win10/Win11 x64 VM，并在各场景前创建快照。
2. 记录 Windows 版本 / build、逻辑处理器数、App / Worker 版本和测试日期。
3. 使用接近正式发行的安装包，保留该安装包和对应的 `gui.log` / `worker.log` 片段。
4. 升级测试需准备旧版 PowerShell/WPF 安装、自定义的每用户配置和现有订阅。全新安装测试则使用没有 GameOptimizer 状态的快照。
5. 不要在无法还原状态的开发机或生产机器上做会写系统的验收。
6. 验收矩阵各场景的批次脚本与驱动 CLI（`scripts/vm-acceptance/` 的 batch1–batch7 与 `AcceptanceHarness`）使用说明见 [scripts/vm-acceptance/README.md](../scripts/vm-acceptance/README.md)；验收矩阵行内引用的批次编号（如 `batch1` §3.5、`batch7` §2）以该 README 的批次说明为准。

## 验收矩阵

| 场景 | 操作 | 验收证据 |
| --- | --- | --- |
| 全新安装 | 干净快照安装，接受 UAC，使用默认安装目录并启动 App | 程序位于 `$PROGRAMFILES64`（即 `C:\Program Files\GameOptimizer`）；七个页面正常；ProgramData 路径存在；ACL 为 SYSTEM/Admin 完全控制、Users 只读 / 执行、关闭继承；快捷方式仅指向 App |
| 旧版升级成功 | 安装旧版；自定义游戏与反作弊列表并启用旧订阅；覆盖安装新版 | `migrate-wmi` 成功；新 Consumer 指向 Worker；旧入口只在成功后删除；分别记录安装器执行后与首次启动后的 Filter.Query / Consumer 命令 / Binding；首次启动后旧配置导入并保留备份；最终 WQL 和配置一致（MIG-01 定案：安装期查询允许暂时基于内置默认，由 App 启动核对收敛）；日志记录冲突 |
| 旧版升级失败 | 通过受控故障注入让安装期 `migrate-wmi` 失败 | 安装器保留旧脚本、旧订阅和旧快捷方式；日志说明原因；旧版回调目标仍在 |
| 订阅完整性 | 启用 / 关闭四条订阅，逐条核对修改前后的 filter、consumer、binding | 启用时 filter、consumer、binding 齐全；关闭只删精确属于本工具的对象和引用；其他订阅不变；每个订阅开关只增删自己的三要素，不改变其余三条 |
| 反作弊进程回调 | 启用后启动已配置反作弊进程；有条件时覆盖 ≤64 和 >64 逻辑处理器环境 | Worker 日志有逐进程结果；支持环境设置了优先级和末核亲和性；处理器组不支持时明确拒绝且未改进程 |
| 游戏亲和性回调 | 启用后启动已配置游戏；覆盖核心 0 加其他核心、以及只绑定核心 0 的掩码 | 普通情况只清 bit 0；只绑定核心 0 时说明并跳过；>64 逻辑处理器机器按定案策略（SYS-01）仍只清主组 bit 0，记录实际掩码 |
| App 控件 | 使用刷新、开关、即时操作、一键执行、取消和撤销 | 开关反映实际查询状态；检测中禁用；结果区分成功 / 跳过 / 失败；撤销只还原本次更改步骤；系统操作期间窗口不被强制关闭 |
| 优化事件记录（FEAT-01 新增的系统写入面） | 批次 4 触发两条创建事件回调后读 `logs\optimize-events.jsonl`（`batch4-callbacks.ps1` §6b），并在"优化事件"页切页 / 刷新 / 开"隐藏 PID" | 文件由 SYSTEM 回调创建且 ACL 与数据目录同口径（继承 `(OI)`，Users 只读）；每目标一行，包含 `timestamp` / `operation` / `target` / `processId` / `status` 五个基础字段且不含中文消息；FEAT-34 起允许 `version: 2` 及 `source` / `correlationId` / `explanation` 可选扩展，新旧记录可混读，未知字段或缺少基础字段应失败；四条回调命令各写自己的命令名（两条电源计划回调 `restore-power-plan` / `activate-power-plan` 各为一条 `target` 为空、`processId=0` 的回调整体行）；仅绑核心 0 的进程记为 `Skipped`；面板按约 2 分钟空闲窗口归成会话卡片（会话之间最新在前、卡片内条目最新在前）、PID 可隐藏；把文件改大触发 5 MB 轮转后 `.1` 仍在；面板读不出来的行不会谎报结局 |
| 配置导出 / 导入（FEAT-03 新增的配置改写面） | 先在"游戏优先级"页导出配置（记下导出路径），再手工改几条游戏优先级，最后用导出文件导入并确认差异预览 | 导出文件与 `games.json` 同格式且为 UTF-8 无 BOM；差异预览列出新增 / 覆盖 / 同名同值 / 无效四类且此时 `games.json` 未变（哈希不变、无 `.bak`）；确认后出现 `games.json.Import-<yyyyMMdd-HHmmss-fff>-<GUID>.bak` 且内容 = 覆盖前的原文件；同名条目按导入文件覆盖、导入文件里没有的现有条目保持不变；导入后已开启的四条订阅（反作弊、游戏相关性、游戏退出还原、游戏启动激活）按新列表收敛（创建订阅可用 `batch3` §5 的 `config-*` 子命令复核，两条电源计划订阅按 FEAT-08 / FEAT-13 行复核） |
| IFEO 精确还原与所有权（IFEO-01，`batch3` §2） | 记录原 `CpuPriorityClass` / `IoPriority` 的存在、值和类型；另设 `Debugger` 或 `GlobalFlag`；启用再恢复；再覆盖外部值接管（手工预置无备份的值后 `harness ifeo-state` 核对事实字段，`ifeo-set` 接管、`ifeo-remove` 恢复），并改一次配置核对漂移口径 | 只改动 / 还原两个目标值且恢复原类型；无关值保留；无 GameOptimizer 备份的进程报告为未拥有；外部值 `ifeo-state` 显示 `OwnedBackup=False` 且界面为"外部写入"、开关为关；接管后备份记录外部原值与类型，恢复逐字还原并回到外部状态；配置变更后本工具值显示"与当前配置不一致" —— 见 [IFEO-01 任务档案](development/review-tasks/2026-10-24/IFEO-01.md)、[开放风险登记表](development/open-risks.md)条目 24 |
| 电源计划 | 记录当前方案；重复启用；再关闭；覆盖同名不同 GUID、改名方案、读取活动方案失败、已记录方案消失、单条设置项失败等情况；启用后按 `GamePowerPlanSettings` 矩阵逐项读回 AC / DC 两列（`Win32_PowerSettingDataIndex`），并在笔记本上分别用电池 / 插电观察活动方案行为 | 按固定 GUID 复用单一产品方案（改名方案改名回标准名称）；同名不同 GUID 的方案零写入报冲突、关闭时不删除；rename / setactive 失败时本次复制出的方案被删除（补偿失败打印残留 GUID）；AC 列写入性能优先值、DC 列写入平衡电池默认值，两列同一次应用无条件写入（Windows 按供电状态取值），单项失败逐项警告但方案仍激活（已知部分 AMD 机器拒绝 DC 核心停放写入，错误码 13，属该项警告）；可用时还原原方案；无法读取当前方案时取消删除；每个 `powercfg` 失败都如实报告 —— 见 [PWR-01 任务档案](development/review-tasks/2026-10-24/PWR-01.md)、[PWR-04 任务档案](development/review-tasks/2026-10-31/PWR-04.md)、[开放风险登记表](development/open-risks.md)条目 18 / 42 |
| 游戏退出自动还原（FEAT-08，隔离 VM） | 开启"游戏退出自动还原电源计划"；记录当前方案 → 启动已配置游戏 → 确认激活游戏方案 → 关闭游戏 → 等退出事件回调；另覆盖崩溃 / 强杀、双开（两个已配置游戏先后退出）、开关关闭时启动游戏、还原时记录缺失 / 方案被删除 | 游戏启动后订阅三要素齐全且回调命令为 `restore-power-plan`；游戏退出后 `worker.log` 有还原记录、活动方案回到启动前方案（记录不可用时为内置“平衡”）；`optimize-events.jsonl` 新增一条 `operation=restore-power-plan`、`target` 为空、`processId=0`、`status=Succeeded` 的回调整体行；崩溃 / 强杀漏触发时保持游戏方案且下次进程启动回调或手动关闭可收敛；双开时先退出一个不还原、全部退出才还原；开关关闭时零订阅、零电源方案写入 —— 见 [FEAT-08 任务档案](development/review-tasks/2026-10-25/FEAT-08.md) |
| Worker 会话行为 | 注销或无交互用户时触发订阅；重启后再次触发 | Worker 在 Session 0 执行；订阅在重启后仍存在；无窗口 / 控制台交互，结果进 `worker.log` |
| Cross 缓存清理（CROSS-01，`batch3` §4） | 覆盖自动发现、手动父目录、非法路径、缺英雄联盟标记的同名 `Cross`、预览 → 确认两步、游戏进程运行与忽略占用 | 只清理通过四道校验的 Cross 目标（含父级 `LeagueClient.exe` / `Game\League of Legends.exe` 标记）；非 LoL 目录与非法路径被拒绝且目标未受影响；**预览后文件仍在**，确认后才清空且 `Cross` 目录本身保留；忽略占用只解除进程阻断、仍需确认；junction / symlink 条目被跳过且目标内容未被删除 —— 见 [CROSS-01 任务档案](development/review-tasks/2026-10-24/CROSS-01.md)、[开放风险登记表](development/open-risks.md)条目 21 |
| 数据目录 ACL 修复（ACL-01，`batch1` §3.5） | 安装后注入漂移（`icacls` 给数据目录与 `games.json` 加 Everyone 授权）→ 运行 `Worker --version` 触发供应 → 复查 `icacls`；另用标准用户账户尝试写入数据目录与读取配置 / 日志 | 目录与 `games.json` 恢复基线（Everyone 授权消失、SYSTEM / Administrators (OI)(CI)(F) 与 Users (OI)(CI)(RX) 保留、继承关闭）；`worker.log` 记录"已按基线修复"及修复前漂移；标准用户写数据目录被拒绝、读取配置与日志正常；已加固时再次启动零修复（`icacls` 无变化、无修复日志）—— 见 [ACL-01 任务档案](development/review-tasks/2026-10-24/ACL-01.md)、[开放风险登记表](development/open-risks.md)条目 22 |
| 卸载和用户数据 | 分别选保留与删除 ProgramData 数据两条卸载路径 | 删除二进制前清理系统对象；配置（含 `games.json` / `profiles.json`）、日志（含 `optimize-events.jsonl`）与快照（`snapshots\`）按选择保留 / 删除——事件文件属配置与日志面，卸载用例不逐文件处理；失败出现在安装器信息和 Worker 日志 |
| 安装期文件复制失败（INS-02，`batch1` §0.7 全新安装路径、`batch7` §2.5 覆盖升级路径） | 占位锁定 Worker exe（独占句柄模拟"复制期间旧 Worker 被回调拉起"）后运行安装器（全新：预置 `$INSTDIR\Worker\GameOptimizer.Worker.exe` 占位并锁定；升级：锁定已安装的 Worker） | 静默安装退出码 `2`（`EXIT_COPY_FAILED`），不以退出码 `0` 接受混合目录；全新路径：卸载注册表项未写入、占位文件未被覆盖、`Uninstall.exe` 未生成；升级路径：旧版卸载注册表项保持、`Uninstall.exe` 未被重写；交互路径另出现"复制失败已中止 + 重试指引"弹窗（人工核对项）—— 场景随 VM-04 批次执行并取证 |
| 安装 / 升级前的运行中程序门禁（INS-01，`batch7` §2） | App 运行中执行静默覆盖安装；另以交互模式点一次安装 | 静默：安装器请求 App 正常退出（`taskkill` 不带 `/F`）后继续，退出码 `0`，App 已关闭且安装目录完整；等不到退出则以退出码 `3` 中止且不改动任何文件。交互：出现"请关闭后重试"弹窗（`取消` 中止、不改动文件），文案与 `$RunningImage` 指向正确 —— 弹窗属人工核对项 |
| 卸载清理失败（INS-01，`batch7` §3–§5） | 停 `WinMgmt` 注入清理失败后运行卸载；恢复 WMI 后重试；再以 `/FORCE` 重跑一次 | 失败：卸载器退出码 `1`，**安装文件 / Worker / 卸载注册表项 / 快捷方式全部保留**，`worker.log` 记录失败步骤；WMI 恢复后两条创建事件订阅仍完整（batch7 只启用这两条，退出还原订阅默认关闭、不在该批次内；回调链路未断）。重试：退出码 `0`、目录删除、四条订阅名均确认不存在（含默认关闭的退出还原与启动激活）。`/FORCE`：退出码 `0` 且目录删除，日志说明残留订阅的后果 |
| 注册表双视图（INS-01，`batch1` §2/§7、`batch7` §2/§5） | 全新安装 → 卸载；另做一次旧版覆盖升级 | 安装后 `InstallDir` 与卸载项在**64 位视图**，32 位视图无本工具键；卸载后两个视图都不留空壳（`HKLM\SOFTWARE\GameOptimizer` 与 `...\Uninstall\GameOptimizer`） |
| 安装目录门禁与快捷方式 Shell 上下文（INS-05，`batch1` §2/§7、`batch7` §2/§5） | ① 在含无关文件的目录上静默安装（`/S /D=<非空目录>`），另覆盖盘符根 / UNC 共享根目标；② 干净快照全新安装 → 静默卸载；③ 以另一管理员账户 UAC 提权安装 | ① 静默安装退出码 `5`，目标目录内容与注册表零变化（交互模式为留在目录页的校验弹窗，人工核对项）；② 快捷方式位于公共桌面（`%PUBLIC%\Desktop`）与所有用户开始菜单（`%ProgramData%\Microsoft\Windows\Start Menu\Programs\GameOptimizer`），卸载后删除、安装目录删除；③ 快捷方式出现在公共位置而非提权账户的个人桌面（人工核对项）—— 见 [INS-05 任务档案](development/review-tasks/2026-11-30/INS-05.md)、[开放风险登记表](development/open-risks.md)条目 60 |
| 自检诊断报告内容核对（FEAT-04，真机手工核对，非隔离 VM 验收行） | 在已启用订阅 / 有 IFEO 备份 / 已建电源计划的真实机器上：工具页"生成报告"，另在 Worker 上跑一次 `selfcheck` 对照 `worker.log` 逐节行 | 报告各分节齐全且与机器真实状态一致（系统能力、供电状态与 AC/DC 矩阵摘要、核心拓扑、反作弊 / 游戏亲和性两条创建订阅与游戏退出还原 / 启动激活两条 opt-in 订阅（FEAT-27）的三要素与内容归属、IFEO 备份名单与 IFEO 归属、电源计划激活态与同名冲突、Worker 路径、ACL 加固口径、配置来源与计数）；分节查询失败只标注该节；勾选"脱敏"后用户名与绝对路径不再出现在文本中；复制到剪贴板的内容与页面一致；全程未发生任何系统状态变化；未开启的 opt-in 订阅按"三要素均不存在 / 未开启"如实显示、不生成修复项 |
| 供电状态与核心拓扑的只读呈现（PWR-04） | 在笔记本上分别用电池 / 插电打开"状态总览"与工具页诊断并刷新；另在混合架构或 >64 逻辑处理器机器上核对同一卡片与 `selfcheck[核心拓扑]` | 供电卡片显示实际状态（交流 / 电池）与电池电量，查询失败显示"未知"而不是交流电；拓扑卡片显示物理 / 逻辑核心数、EfficiencyClass、处理器组与当前进程掩码，CCD 标注未知；混合架构卡片显示当前亲和性策略并可切换为混合架构感知（FEAT-15），非混合架构显示"不适用"；>64 逻辑处理器标注末核绑定保守拒绝；仅呈现路径全程零系统写入，切换策略的写入由 FEAT-15 行覆盖 —— 见 [PWR-04 任务档案](development/review-tasks/2026-10-31/PWR-04.md)、[开放风险登记表](development/open-risks.md)条目 42 |
| 并发与生命周期（LIFECYCLE-01，真机时序，不属隔离 VM 行） | ① 双击两次 App；② 启动后立刻关闭窗口；③ 在 App 启动维护进行中运行安装器的 `migrate-wmi`（或 `uninstall`）；④ 让四条回调命令几乎同时触发 | ① 第二个实例提示"已在运行"后退出，`games.json` 无第二次导入痕迹；② 窗口延迟关闭（InfoBar 提示），维护完成后自动关闭，`gui.log` 有"后台维护完成"且订阅三要素齐全；③ `worker.log` 里两个进程的 WMI 操作不交错，最终三要素完整或如实报"等待锁超时"；④ `optimize-events.jsonl` 行数 = 四次回调各自的条目数之和，无半行（面板读不到的行不会出现）；见 [LIFECYCLE-01 任务档案](development/review-tasks/2026-10-24/LIFECYCLE-01.md) 与[开放风险登记表](development/open-risks.md)条目 17 |
| 2026-11-07 轮功能（FEAT-13 ~ FEAT-17） | 游戏启动自动激活端到端（创建第四条订阅 → 启动已配置游戏 → 激活游戏方案 → 全部退出 → 还原）；"全新安装 → 一键全开"后核对基线快照存在且可 dry-run 核对；混合架构真机核对亲和性策略卡；预置伪安装信息后运行"扫描本机游戏"；诊断报告"保存到文件 / 打开反馈页面"交互点验 | 本机实机取证已随各自任务档案完成（FEAT-13 启动激活 E2E、FEAT-14 只读捕获、FEAT-15 非混合探针、FEAT-16 真实扫描、FEAT-17 门禁 + 浏览器点验）；隔离 VM 端到端与可交互会话点验顺延，见 [任务档案 2026-11-07](development/review-tasks/2026-11-07/INDEX.md) 与[开放风险登记表](development/open-risks.md)条目 35 / 47 / 42 / 46 / 8 |
| DPI 和无障碍 | 检查窄窗口、高 DPI、高对比度和至少 200% 文本缩放 | 核心操作仍可见可用；文字不裁切；键盘焦点和屏幕阅读器名称可用；主题资源正确切换。**UI-02 / UI-03 已在 100% DPI 下自动化覆盖**七页 × 1040×720 / 800×600、200% 文本缩放、深色主题、高对比度、只读对话框路径与"关键说明文本不得裁切"探测点（UI-02 879 项 + UI-03 四场景 1451 项检查，见 [UI-02 档案](development/review-tasks/2026-10-31/UI-02.md)、[UI-03 档案](development/review-tasks/2026-11-07/UI-03.md)）；非 100% 显示 DPI、讲述人端到端朗读与人工视觉走查仍须按本行人工验收（开放风险条目 8） |

升级场景必须同时检查安装器迁移门控和 App 启动的导入 / 核对路径（MIG-01 定案：安装期迁移是安全门，最终一致性由 App 启动的核对保证）。仅安装器退出码成功，不能证明导入的设置与 WQL 已一致。

## 验收记录模板

```text
日期 / 验收者：
VM 快照和 Windows build：
App / Worker / 安装包版本：
逻辑处理器数与处理器组：
场景：
准备状态与步骤：
预期结果：
实际结果：
gui.log / worker.log 证据：
通过 / 失败 / 阻塞：
未决问题或后续事项：
```

不要把“没运行”“被跳过”或“开发机可用”记为隔离 VM 通过。P6 作为历史报告保留；新验收结果应与当前发行或评审记录关联保存。

### 架构守卫执行通道（CI-08）

Architecture.Tests 在常规 quality 工作流的代码变更构建后、发布工作流及本地 build-winui 发布前实际执行，失败阻断后续步骤，结果保存为 TRX。coverage 工作流的四个产品层采集继续独立维护；架构守卫不进入产品覆盖率分母。
