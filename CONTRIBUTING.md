# Contributing to GameOptimizer

感谢参与 GameOptimizer。本文档描述本仓库的开发、测试、提交与评审约定。冻结约束与现行工程红线见 [AGENTS.md](AGENTS.md)，文档总索引见 [docs/README.md](docs/README.md)。

## 项目边界

产品为 Windows 桌面工具（.NET 10 + WinUI 3 unpackaged + C#），按分层组织：

- `src/GameOptimizer.App` — WinUI 界面（MVVM、DI 组合根）；只经 Core 接口访问系统
- `src/GameOptimizer.Core` — 领域模型、用例、接口、日志；不依赖 WinUI / WMI / 注册表
- `src/GameOptimizer.Windows` — 注册表 / WMI / 电源计划 / 进程 / 文件系统适配器
- `src/GameOptimizer.Worker` — 无界面内部命令入口（WMI 回调 + 维护命令）
- `src/Installer` — NSIS 安装脚本（唯一分发形式 Setup.exe）

依赖方向必须保持单向：`App / Worker → Core + Windows`，`Windows 实现 Core 接口`。

## 开发环境

- Windows 10/11 x64
- .NET SDK 10.0.400（`global.json` 固定，`rollForward: latestFeature`，同特性带的更高补丁版本也可）
- 打包安装包需 NSIS（`makensis.exe` 在 PATH 或 `D:\NSIS\`，见 `scripts/build-winui.ps1`）
- 建议在具备虚拟化的环境准备隔离 VM 做破坏性系统行为验收（WMI / IFEO / 电源计划 / 卸载清理）

## 获取、构建与测试

```powershell
git clone https://github.com/vdavidyang/GameOptimizer.git
cd GameOptimizer

dotnet build GameOptimizer.slnx -c Release --nologo   # 提交门禁：必须零警告零错误（CI 用 -warnaserror 机控，见下文）
dotnet test  GameOptimizer.slnx -c Release --nologo   # 提交门禁：Core / Windows / App / Worker 测试
pwsh scripts/coverage.ps1                        # 覆盖率采集 + ratchet（强制层 Core / Worker）
pwsh scripts/check-repo-hygiene.ps1              # 仓库卫生门禁
pwsh scripts/check-doc-links.ps1                 # 文档链接 / 锚点 / 代码围栏门禁
pwsh scripts/ui-smoke.ps1                        # 交互式 UI 冒烟（自提升；不计入确定性测试；桌面需无人操作）
pwsh scripts/build-winui.ps1                     # 发版流水线：build + test + publish + NSIS（需 NSIS）
```

零警告口径：本地命令保持宽松（`Directory.Build.props` 刻意不设 `TreatWarningsAsErrors`，警告只报告不失败），
CI 的构建步骤单独带 `-warnaserror` 把警告折算为错误并以 `$LASTEXITCODE` 守卫退出——含警告的分支在流水线上变红；
自 CI-04（2026-11-18）起该机控在每次 push / PR 运行（`.github/workflows/quality.yml`：卫生与文档检查始终运行，
代码变更时执行零警告构建），不再只在 tag 发布流水线生效。
因此本地迭代时用 `dotnet build` 读警告，提交前按下面的检查清单自行确认清零；`scripts/build-winui.ps1` 只在发版前运行。

## 集成测试与隔离 VM

- `tests/GameOptimizer.Core.Tests` 为纯 .NET 单元测试，任何机器可运行，是提交门禁的主体。
- `tests/GameOptimizer.App.Tests` 为 ViewModel 交互回归：内存假件驱动真实 Core 用例装配页面 ViewModel，确定性锁定状态回填、忙碌门控与编辑校验，不实例化 XAML、不触碰 WMI / 注册表 / powercfg。
- `tests/GameOptimizer.Worker.Tests` 为 Worker 命令路由与退出码矩阵的确定性回归：假 `IWorkerUseCases` 注入真实 `CommandRouter`，不触碰 WMI / 注册表 / `powercfg` / 真实进程。
- `tests/GameOptimizer.Windows.Tests` 中只读的解析 / 文件系统测试默认运行；触碰真实 WMI / 注册表 / `powercfg` 的集成测试仅在设置 `GAMEOPTIMIZER_ITEST=1` 时执行，须在隔离 VM 上进行。
- `tests/GameOptimizer.UiSmoke` 是交互式 UI 自动化冒烟（FlaUI / UIA3）：七页导航、1040×720 / 800×600 布局、200% 文本缩放、深色主题、高对比度，检查可访问名称、键盘焦点、关键控件边界、忙碌禁用、错误提示条、只读对话框路径（编辑 / 预设 / 导出 / 导入取消、快照两阶段门控）与“关键说明文本不得裁切”探测点；只做只读交互，**不进入解决方案与默认测试计数**，通过 `pwsh scripts/ui-smoke.ps1` 在无人操作的提升会话中运行（运行期间会临时切换文本缩放 / 主题 / 高对比度并自动还原），证据写入被忽略的 `artifacts/ui-smoke/`；CI / VM 触发通道见 `.github/workflows/ui-smoke.yml`（手动 + 每周，交互式 windows runner），非 100% 缩放会话上用 `-ExpectDpiPercent` 断言。App.Tests 另有确定性的 XAML 无障碍契约测试锁定该套件依赖的自动化 ID / 名称。
- 涉及 WMI / 注册表 / 电源计划的改动：记录隔离 VM 验收结果；未做的在提交说明中如实写明"留待隔离 VM"及原因。

## 修改流程

每项变更按以下顺序执行：

1. 在 `main` 上直接修改（单人仓库的现行实践）；改动较大、有风险或需要隔离实验时，先拉短生命周期分支（命名见下文）
2. 阅读 `AGENTS.md`、相关文档和架构文档（入口见 [docs/README.md](docs/README.md)）
3. 实现改动并补充 / 更新测试；系统级行为改动先在隔离 VM 验证
4. 迭代期运行相关模块的聚焦测试；收尾时在最终代码状态上运行一次 `dotnet build` + `dotnet test`（Release，零警告零错误）。安装包与全链路（publish + NSIS）只在发版前用 `scripts/build-winui.ps1` 验证
5. 同步文档更新 `AGENTS.md`、`README.md`、`CHANGELOG.md` 和相关分域文档
6. 按 Conventional Commits 提交（提交信息使用英文）；若使用了分支，完成后合并回 `main` 并删除分支

## 评审任务收口记账

评审轮次的任务在收口（档案标记"已完成"）的同一个提交里，除任务档案本身外必须同步五处记账——漏一处就会留下中间状态快照（2026-11-17 轮后半曾连续漏记，特此清单化）：

1. 轮次计划文档的状态头（`docs/engineering-review-execution-plan-<日期>.md` 顶部引用块）——改为已收口 N / M 或归档说明
2. 该轮 [任务档案索引](docs/development/review-tasks/README.md) 的 `INDEX.md`（逐项状态行）
3. [任务档案](docs/development/review-tasks/README.md) 轮次行的"已建档案 N"计数
4. [文档导航](docs/README.md) 的文档索引（该轮 INDEX 行；计划收口后把计划行状态改为"已归档"并移入 `docs/archive/`，不再维护"当前计划"行）
5. [dev-spec](docs/dev-spec.md) 的当前测试基线段落（总数与净增）与 [测试基线历史](docs/development/test-baseline-history.md) 的追加记录——两处计数必须一致（`check-doc-links.ps1` 的基线计数一致性探针会拦截"段落总数 ≠ 套件行合计"）

任务编号在轮次内唯一，新增任务不得复用已有编号；跨轮重号必须登记在[任务档案索引](docs/development/review-tasks/README.md)。`check-doc-links.ps1` 会校验 INDEX 登记、已收口计划归档与新增重号。

## 文档地图

文档索引统一维护在 [docs/README.md](docs/README.md)（按目的查找 + 现行文档 / 任务档案 / 历史归档三张表，含每份文档的范围与状态）；本文不再复制文档地图，新增文档只改那一处。

## 分支规范

本仓库为单人维护，现行实践是**直接提交到 `main`**（历史保持线性）；Conventional Commits 与提交前检查清单是不变的要求。改动较大、有风险或需要隔离实验时，从 `main` 拉出短生命周期分支，完成后合回 `main` 并删除分支。分支名使用清晰的短前缀：

```text
feature/game-edit-dialog     # 新功能
fix/ifeo-restore             # Bug 修复
docs/user-guide              # 文档
refactor/core-settings       # 重构
```

|  类型   |      示例      |
| :-----: | :------------: |
| 新功能  | feature/xxx    |
| Bug修复 | fix/xxx        |
|  文档   | docs/xxx       |
|  重构   | refactor/xxx   |

## Commit 规范

使用 Conventional Commits，格式：`<type>(<scope>): <subject>`。提交内容使用英文，保持小而清晰——一个 Commit 只做一件事，避免把不相关的重构、行为修复与目录删除混在一个不可回滚的提交中。

```text
feat(core): add game affinity refresher
fix(windows): restore ifeo registry value kinds exactly
refactor(app): extract the composition root
test(core): cover duplicate process rejection
docs(readme): describe the auto-optimize page
chore(ci): build the winui stack only
```

常用类型与 scope：

|   类型   |   含义    | 常用 scope |
| :------: | :-------: | :--------: |
|   feat   |  新功能   | core / windows / app / worker / installer |
|   fix    |  Bug修复  | 同上，另有 ci / docs |
|   docs   |   文档    | readme / agents / changelog / guide |
|  style   | 格式调整  | — |
| refactor |   重构    | 同 feat |
|   perf   | 性能优化  | 同 feat |
|   test   |   测试    | core-tests / windows-tests |
|  chore   | 构建/工具 | ci / scripts / deps |

提交前检查：

- 一次 `dotnet build GameOptimizer.slnx -c Release` 与 `dotnet test GameOptimizer.slnx -c Release` 在待提交的代码状态上通过（目标零警告零错误；CI 用 `-warnaserror` 强制，本地可加同名参数复现）；代码未变化时不必为提交重复运行
- 触及测试或产品代码时：`pwsh scripts/coverage.ps1` 通过——强制层（Core / Worker）行覆盖不得低于 [覆盖率基线](docs/development/coverage-baseline.json)；覆盖率变化只能持平或上升，确需下调时用 `-UpdateBaseline` 并在提交说明写明理由（采集口径见 [dev-spec 覆盖率基线](docs/dev-spec.md#覆盖率基线)）
- 触及 WMI / 注册表 / 电源计划的改动：隔离 VM 验收结果单独记录（未做时如实说明"留待隔离 VM"及原因），矩阵见 [testing-and-vm-acceptance](docs/testing-and-vm-acceptance.md)
- 触及 XAML / 页面交互的改动：`dotnet test tests/GameOptimizer.App.Tests` 通过；有交互提升会话时运行 `pwsh scripts/ui-smoke.ps1`（未运行需如实说明，该套件不属于确定性门禁）
- 没有意外的 `bin/`、`obj/`、`artifacts/`、`dist/`、`temp/` 或临时日志（`pwsh scripts/check-repo-hygiene.ps1` 校验）
- 新增的 `catch` 必须留痕：结构化失败结果 / 警告列表 / 日志 / 失败计数器 / 用户可见失败消息任一即可；确需静默时在捕获点注释写明降级语义与"无正确性影响"的理由，且不得吞掉调用方准备报告的异常（口径见 `AGENTS.md` 的 Wide Exception Catch 一节，ERR-04 定案）
- 文档和 CHANGELOG 已同步；行为变更 / 功能落地时按 [dev-spec 文档事实来源](docs/dev-spec.md#文档事实来源)表同步对应分域文档——新增能力至少核对 `architecture.md`、`system-integration.md`（或 `data-and-migrations.md`）与 `troubleshooting.md`，界面 / 交互变更核对 `DESIGN.md`，用户可见行为同步 `README.md` 与 `使用指南.md`；测试计数只更新 dev-spec 基线并在 `docs/development/test-baseline-history.md` 追加记录，不把计数抄进其他文档

推荐流程：

```text
git status
git diff
git add .
git commit
git push
```

## Pull Request 检查清单

- [ ] 已说明变更范围和动机
- [ ] 已补充或更新测试
- [ ] 已在最终代码状态上跑过一次 `dotnet build` + `dotnet test`，失败与 flaky 处理如实记录
- [ ] 覆盖率 ratchet 未下降（`pwsh scripts/coverage.ps1`；强制层 Core / Worker，基线见 [coverage-baseline.json](docs/development/coverage-baseline.json)）
- [ ] 未违反分层边界（Core 不引用 WinUI/WMI/注册表；界面不直接触碰系统 API）
- [ ] 系统对象所有权语义（WMI 三要素与精确名称、IFEO 快照/精确恢复、电源计划原方案恢复）未被破坏
- [ ] 文档与 CHANGELOG 已更新

## 版本规范

采用 [Semantic Versioning](https://semver.org/)，格式 `MAJOR.MINOR.PATCH`：

|  部分  |   意义    |
| :----: | :------: |
| MAJOR  |  大版本（不兼容变更）  |
| MINOR  | 新增功能 |
| PATCH  | Bug修复  |

发布版本只有一个入口：`scripts/resolve-release-version.ps1`（REL-01）。它只接受 `vX.Y.Z` 三段数字版本（可选 `v` 前缀；预发布后缀、两段 / 四段、前导零、非数字一律在**构建前**失败），tag 构建取 tag 名，CI 手动触发必须显式输入版本。解析出的版本以同一 `-p:Version` 传给 Release 构建与 App / Worker 发布（`AssemblyVersion` / `FileVersion` 随之统一，关于页、更新检查、诊断报告与快照显示的就是它），再以 `/DVERSION` 传给 NSIS；打包后 `scripts/verify-release-version.ps1` 断言 App / Worker / 安装器的版本资源与 Worker `--version` 的标准输出全部一致，不一致不产出 SHA-256 清单、不进入发布。无 tag 的纯本地构建保留 `1.0.0` 默认（CI 手动触发没有该默认），不得用于正式发布。旧版 PowerShell / WPF 时代的 `v2.x` tag 已于 2026-10-24 移除，不代表当前产品线；tag 只为当前 WinUI 3 版本线打。
