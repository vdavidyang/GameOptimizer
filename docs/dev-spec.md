# GameOptimizer 开发规格（当前事实维护）

> 本文只维护**会随开发演进、需要单一维护点的事实**：当前测试基线、文档事实来源归属，以及历史决策 / 测量记录的导航入口。
> 架构与运行时行为见 [architecture.md](architecture.md) / [system-integration.md](system-integration.md)，
> 工程约束与冻结规则见 [AGENTS.md](../AGENTS.md)，任务定义与执行记录见 [任务档案](development/review-tasks/README.md)。
> 历史快照不在这里改写——任务档案与归档计划中的计数和结论是当时快照，不随本文回写。
> 最后核对：2026-12-20（Phase 4 FEAT-45～49 收口复核；Release x64 构建、解决方案测试与 coverage ratchet 证据见本轮测试基线历史）。

## 快速导航

| 事实 | 位置 |
| --- | --- |
| 当前测试基线 | 本文 [当前测试基线](#当前测试基线) |
| 代码覆盖率基线 | 本文 [覆盖率基线](#覆盖率基线) |
| 文档事实来源归属 | 本文 [文档事实来源](#文档事实来源) |
| 评审定案索引 | 本文 [评审定案索引](#评审定案索引) |
| 架构、入口与运行时流程 | [architecture.md](architecture.md) |
| WMI / IFEO / 电源计划 / 安装卸载行为 | [system-integration.md](system-integration.md) |
| 测试层级、门禁与验收矩阵 | [testing-and-vm-acceptance.md](testing-and-vm-acceptance.md) |
| 开发 / 提交流程 | [CONTRIBUTING.md](../CONTRIBUTING.md) |

## 当前测试基线

维护规则：本表是唯一维护当前确定性门禁计数的地方。当前基线更新于 2026-12-20（Phase 4 FEAT-45～49 收口后，本机 Release x64 构建、解决方案测试与 coverage ratchet 通过；全库 **2397 通过 + 14 skipped**，总计 2411，较 MAINT-34 基线净增 +46）。本轮新增场景编排、处理器组运行时、显式更新、资源化结果和规则包导入回归覆盖 Core、App、Windows 与 Worker。逐次证据见[测试基线历史](development/test-baseline-history.md)；交互式 UI 冒烟与门控系统检查单列，跳过不等于通过。

| 测试项目 | 用例数 | 说明 |
| --- | --- | --- |
| `GameOptimizer.Core.Tests` | 1245 | 纯 .NET 确定性单元测试，任何机器可运行；逐任务的用例构成见各轮任务档案。 |
| `GameOptimizer.Architecture.Tests` | 9 | 冻结依赖方向的守卫（MAINT-14）：IL 元数据断言（NetArchTest）+ csproj 包 / 项目引用断言，违规注入三例转红；不进覆盖率分层。 |
| `GameOptimizer.App.Tests` | 484 | ViewModel 交互回归：内存假件驱动真实 Core 用例装配页面 ViewModel，不实例化 XAML、不触碰系统；逐任务用例见各轮任务档案。 |
| `GameOptimizer.Windows.Tests` | 510 | 适配器解析、受控文件系统与进程间原语测试（MAINT-19 起按 `Category=Process` / `Integration` 可过滤）；另有 `GAMEOPTIMIZER_ITEST=1` 门控的真实系统集成检查 13 例（IFEO-03 起含 1 例真实注册表写入判别；FEAT-36 起含 1 例自建子进程的运行态读回），未设置时报告为 skipped；另有 1 例真实 symlink 用例因非提升会话跳过，合计 14 skipped，均不计入通过数。 |
| `GameOptimizer.Worker.Tests` | 149 | Worker 命令路由与退出码矩阵：假用例注入真实命令 handler，不触碰系统状态。 |
| **合计** | **2397** | 1245 + 9 + 484 + 510 + 149；另有 14 skipped（不计入通过数），交互式 UI 冒烟不计入本表。 |

> 逐任务的用例构成、构建门禁与“行为不变”证据统一记录在[测试基线历史索引](development/test-baseline-history.md)及其[完整原文归档](archive/test-baseline-history-detail-2026-11-30.md)；本表只维护当前门禁计数，避免与任务档案重复维护。

- 逐次基线记录（WORKER-01 起的计数、构建门禁与"行为不变"证据）见 [测试基线历史索引](development/test-baseline-history.md)与[完整原文归档](archive/test-baseline-history-detail-2026-11-30.md)；本表只维护当前计数。
- 只读集成检查与隔离 VM 验收政策、环境门控说明见 [testing-and-vm-acceptance.md](testing-and-vm-acceptance.md)。

构建输出口径（CI-11）：`GameOptimizer.slnx` 只声明 x64 平台（每个项目显式映射到 x64），所有
build / test / publish 入口都显式传 `-p:Platform=x64`，产物统一落在 `bin\x64\<Configuration>\...`
（解决方案级与项目级一致；`--no-build` 消费点因此可定位）。`check-repo-hygiene.ps1` 额外扫描工作区：
出现平台无关的 `bin\Debug` / `bin\Release` 树（旧口径或漏传参数的入口）即失败并要求删除。

### 覆盖率基线

维护规则：覆盖率与测试计数同步更新（门禁运行后随代码变更更新并注明日期）。机器判据是
[coverage-baseline.json](development/coverage-baseline.json)。`coverage.ps1` 生成采集摘要，`-UpdateBaseline` 显式重录 JSON；下表同步 JSON 中的判定下限，由 `check-doc-links.ps1` 校验数值、程序集、行计数及强制标记。CI-10 按固定代码复测只上移 Windows 记录，其他层下限保留；不得将最近实测值误写为未经评审的新基线。

采集口径：coverlet.collector（中央包管理登记版本）经 `dotnet test --collect:"XPlat Code Coverage"`
为四组确定性测试各产出一份 cobertura，再按「程序集 + 源文件绝对路径 + 行号」取并集——同一行被多组
命中只算一次，分支按已覆盖数取最大（对跨组并集是保守下界）。`tests/GameOptimizer.UiSmoke` 不引用
采集器，不进分母；`GAMEOPTIMIZER_ITEST=1` 门控的 Windows 集成检查默认 skipped，不贡献覆盖命中，相关产品代码不会因跳过而从分母排除。Architecture.Tests 验证依赖方向，不参与这四组采集。
TEST-07 起 App 层分母排除 XAML / WinRT 源生成器产物（`obj/` 下的生成文件——任务边界"不追求 XAML
生成代码的覆盖率"），手写 code-behind（`*.xaml.cs`）保留在分母。

| 层 | 程序集 | 基线行覆盖（ratchet 下限） | 已覆盖 / 有效行 | 基线分支覆盖（ratchet 下限） | ratchet |
| --- | --- | --- | --- | --- | --- |
| Core | `GameOptimizer.Core` | 92.85% | 8250 / 8885 | 82.24% | **强制** |
| Windows | `GameOptimizer.Windows` | 67.10% | 2186 / 3258 | 62.65% | **强制** |
| App | `GameOptimizer.App` | 74.85% | 4053 / 5415 | 67.55% | **强制** |
| Worker | `GameOptimizer.Worker` | 76.80% | 937 / 1220 | 71.35% | **强制** |

> 上表数值是 `coverage-baseline.json` 的 ratchet 下限，不是最近一次实测值；最近实测值见下方收口记录与各轮任务档案。

2026-11-28（CI-10）：Windows 纳入双 ratchet，固定代码五次实测行 67.43% / 分支 63.08%、极差均为 0.00 百分点；各一次行 / 分支失败注入均返回 1，未下调任何基线或扩大容差。完整证据见 [CI-10 档案](development/review-tasks/2026-11-28/CI-10.md)。

2026-12-02（2026-11-30 轮收口）：覆盖率随最终代码用 `-UpdateBaseline` 显式重录。Core / Windows / App 三层行与分支均上升；Worker **行覆盖由 86.27% 降至 84.41%**（分支由 81.97% 升至 84.03%）——ERR-05 为 `Program.cs` 增加顶层异常兜底（`Main` / `Run` / `TryLogFatal` 等约 61 行入口代码，进程入口在单元测试内不可执行），已覆盖绝对行数由 484 升至 590（+106），比例下降来自不可测入口代码拉大分母。这是本轮唯一的基线下调，其余层下限同步上移；不得再以"最近实测"为由继续下调。

2026-12-02（FEAT-37 收口）：三项功能落地后的最终代码再次用 `-UpdateBaseline` 重录：Core 行 94.66% / 分支 85.17%、Windows 69.58% / 64.77%、App 77.00% / 69.40%，三层均上升；Worker 保持 84.41% / 84.03% 不变。新增覆盖来自心跳聚合与状态编排、注册表偏好适配器、事件时延校验与 App 心跳卡文本用例。

2026-12-04（FEAT-38 / FEAT-39 收口）：最终代码用 `-UpdateBaseline` 显式重录。新增恢复中心与支持包聚合路径扩大了 Core、Windows、App 的有效分母；新增确定性用例覆盖了主要成功、门禁、读取失败和原子导出路径，但页面选择器 / 真实 WMI 适配器分支只能在交互式或隔离环境验证，因此下限按最终采集值更新：Core 行 94.19% / 分支 84.68%（6999 / 7431，2686 / 3172）、Windows 行 69.58% / 分支 64.32%（1889 / 2715，714 / 1110）、App 行 75.36% / 分支 68.36%（3723 / 4940，1441 / 2108）；Worker 保持 84.41% / 84.03%。这是对新增代码分母变化的显式基线调整，不是扩大容差或跳过 ratchet；下一轮继续只允许持平或上升。

2026-12-05（MAINT-20 ～ MAINT-26 收口）：最终代码用 `pwsh scripts/coverage.ps1` 复测，四层 ratchet 全部通过：Core 行 94.44% / 分支 84.63%（7132 / 7552，2720 / 3214）、Windows 行 70.05% / 分支 64.97%（1976 / 2821，742 / 1142）、App 行 76.88% / 分支 69.09%（3840 / 4995，1473 / 2132）、Worker 行 88.92% / 分支 85.90%（634 / 713，323 / 376）。新增覆盖来自 Worker 全部组合工厂解析和 App 恢复面板的成功、预览门控、失败与结构化结果呈现；没有下调任何 ratchet 基线。

2026-12-06（FEAT-40 收口）：Release x64 零警告构建、解决方案测试和覆盖率棘轮通过；全库 2307 通过 + 14 skipped（1190 + 9 + 474 + 496 + 14 skipped + 138）。新增 3 个 Core 兼容性报告映射测试；覆盖率实测为 Core 行 94.54% / 分支 84.66%（7325 / 7748，2814 / 3324）、Windows 行 70.05% / 分支 64.97%（1976 / 2821，742 / 1142）、App 行 77.01% / 分支 68.80%（4000 / 5194，1519 / 2208）、Worker 行 88.97% / 分支 85.90%（637 / 716，323 / 376）。覆盖率 ratchet 未下降，未更新基线下限。

2026-12-08（FEAT-41～FEAT-44 收口）：Release x64 零警告构建、解决方案测试和覆盖率棘轮通过；全库 2323 通过 + 14 skipped（1201 + 9 + 476 + 497 + 14 skipped + 140）。新增 Broker 协议、处理器组亲和性、Worker JSON CLI 与安装清单脚本确定性验证；覆盖率基线用 `-UpdateBaseline` 显式重录：Core 行 94.55% / 分支 84.59%（7389 / 7815，2844 / 3362）、Windows 行 66.94% / 分支 62.88%（1992 / 2976，747 / 1188）、App 行 77.03% / 分支 68.80%（4004 / 5198，1519 / 2208）、Worker 行 74.17% / 分支 70.02%（761 / 1026，355 / 507）。Windows / Worker 下限下降来自新增未由确定性测试覆盖的系统 / CLI 入口路径，非扩大容差；WMI、IFEO、处理器组实机、低权限 Broker、Session 0 与真实安装证据仍待隔离环境验证。

2026-12-19（RISK-05 收口）：本机 Release x64 零警告构建、完整确定性测试、coverage ratchet、仓库卫生和文档门禁通过；本机全库 2326 通过 + 14 skipped（1201 + 9 + 478 + 497 + 14 skipped + 141）。coverage 实测为 Core 94.51% / 84.56%、Windows 66.94% / 62.88%、App 77.00% / 68.81%、Worker 74.37% / 70.60%，均通过既有 ratchet。远端 run 50501115615 的 UI Smoke、发布构建、类别过滤、ReadyToRun、NSIS、artifact 和版本一致性通过；远端 Windows runner 计数为 2328 通过 + 13 skipped。重启后 WMI 持久性、干净隔离 VM、低权限 Broker、Session 0 安装轮次和正式 tag / GitHub Release 继续按任务边界待验证。

2026-12-20（Phase 4 FEAT-45～49 收口）：本机 Release x64 构建零错误零警告，解决方案测试 2397 通过 + 14 skipped，coverage ratchet 通过并用 `pwsh scripts/coverage.ps1 -UpdateBaseline` 显式重录。新增生产路径扩大了各层分母，当前基线为 Core 行 / 分支 92.85% / 82.24%（8250 / 8885，3361 / 4087）、Windows 67.10% / 62.65%（2186 / 3258，827 / 1320）、App 74.85% / 67.55%（4053 / 5415，1530 / 2265）、Worker 76.80% / 71.35%（937 / 1220，406 / 569）。下调来自 FEAT-45～49 新增的场景、处理器组、更新、资源和规则包路径进入覆盖率分母，未扩大容差；真实多语言 UI、签名产物、规则包机器公钥、多处理器组和隔离 VM 验收仍按任务档案开放。

#### 历史测量说明

历史测量与容差决策已迁至 [覆盖率历史测量说明](development/coverage-history.md)；历史记录中的“当前”指记录当时。

## 文档事实来源

每类事实只有一个维护位置；行为变更的 PR 必须同步下表对应文档与 `CHANGELOG.md`（流程见 [CONTRIBUTING.md](../CONTRIBUTING.md)），同口径的数字不重复维护（测试计数在本文，验收结论在验收记录）。

| 事实 | 维护位置 |
| --- | --- |
| 架构约束、冻结规则与现行工程红线 | [AGENTS.md](../AGENTS.md) |
| 项目分层、入口与运行时流程 | [architecture.md](architecture.md) |
| WMI 订阅、IFEO 所有权、电源计划、安装与卸载行为 | [system-integration.md](system-integration.md) |
| 配置格式、迁移顺序与备份语义 | [data-and-migrations.md](data-and-migrations.md) |
| 测试层级、门禁命令与验收矩阵 | [testing-and-vm-acceptance.md](testing-and-vm-acceptance.md) |
| 当前测试计数与覆盖率基线 | 本文 [当前测试基线](#当前测试基线) / [覆盖率基线](#覆盖率基线)（机器判据为 [coverage-baseline.json](development/coverage-baseline.json)） |
| 用户功能介绍与安装说明 | [README.md](../README.md) |
| 用户操作教程 | [使用指南](使用指南.md)（FAQ 与 README 单源，见文内指针） |
| UI 视觉与交互规范 | [DESIGN.md](../DESIGN.md) |
| 故障症状、日志位置与只读诊断 | [troubleshooting.md](troubleshooting.md) |
| 任务定义与执行记录（按轮次） | [任务档案](development/review-tasks/README.md) |
| 开放风险（条件触发与已接受） | [开放风险登记表](development/open-risks.md) |
| 行为变更记录 | [CHANGELOG.md](../CHANGELOG.md)（`[Unreleased]`） |

## 评审定案索引

评审定案已迁至 [决策历史账本](development/decision-history.md)。本页只保留兼容导航入口，不再维护历史决策表；现行行为规范见下表。

| 现行规范入口 | 位置 |
| --- | --- |
| 架构约束、冻结规则与工程红线 | [AGENTS.md](../AGENTS.md) |
| 系统集成行为 | [system-integration.md](system-integration.md) |
| 数据格式、迁移与备份语义 | [data-and-migrations.md](data-and-migrations.md) |
| 测试层级、门禁与验收矩阵 | [testing-and-vm-acceptance.md](testing-and-vm-acceptance.md) |
| 当前覆盖率 | 本文 [覆盖率基线](#覆盖率基线)（机器判据为 [coverage-baseline.json](development/coverage-baseline.json)） |
