# GameOptimizer 文档导航

> 状态：现行文档索引；本文是项目文档的唯一导航入口。

本文是项目文档的**唯一索引**：`AGENTS.md`、`CONTRIBUTING.md` 只链接本文，不再各自维护文档地图。了解当前行为时，应优先查阅源码与下列现行说明；`archive/` 下的报告保留各阶段的历史决策和验证快照，不替代当前代码核对。

> 最后核对：2026-12-20（核对当前轮计划、INDEX、事实来源登记、MAINT-32～34 / DOC-11 / REL-05 记录与文档门禁；任务状态以各轮 INDEX 为准）。

## 按目的查找

文档事实来源由 [`doc-facts.json`](doc-facts.json) 声明；本地可运行 `pwsh ../scripts/check-doc-facts.ps1`，CI 会生成可下载的 `doc-facts/summary.md`。该检查验证事实路径、计划 / INDEX / 任务档案状态、轮次任务数量、导航状态及当前基线日期与历史索引；历史档案的时间戳提示不会把历史内容改写成当前事实。

- 安装和使用软件 → [README](../README.md)、[使用指南](使用指南.md)
- 参与开发 → [AGENTS.md](../AGENTS.md)、[CONTRIBUTING.md](../CONTRIBUTING.md)、[开发规格](dev-spec.md)、[架构总览](architecture.md)
- 修改注册表、WMI、进程或电源计划行为 → [Windows 系统集成](system-integration.md)、[数据与迁移](data-and-migrations.md)、[测试与 VM 验收](testing-and-vm-acceptance.md)
- 执行隔离 VM 验收 → [测试与 VM 验收](testing-and-vm-acceptance.md)、[VM 验收工具说明](../scripts/vm-acceptance/README.md)
- 排查安装或运行问题 → [故障排查](troubleshooting.md)
- 修改 WinUI 界面 → [DESIGN.md](../DESIGN.md)

## 现行文档

| 文档 | 内容 | 状态 |
| --- | --- | --- |
| [README](../README.md) | 产品介绍、安装、界面说明、数据路径、构建与测试、FAQ | 现行 |
| [使用指南](使用指南.md) | 中文逐步操作手册（FAQ 与 README 单源，见文内指针） | 现行 |
| [CONTRIBUTING](../CONTRIBUTING.md) | 开发环境、修改流程、分支与评审约定 | 现行 |
| [AGENTS](../AGENTS.md) | 冻结的架构约束、现行工程红线、Agent 工作流（领域常量表在 [system-integration](system-integration.md)） | 现行 |
| [DESIGN](../DESIGN.md) | WinUI 视觉与交互规范（英文） | 现行 |
| [SECURITY](../SECURITY.md) | 支持版本、漏洞披露渠道与威胁模型摘要（高权限 App / JSON 输入面 / WMI 回调 / 安装器与发布物，REL-03） | 现行 |
| [架构总览](architecture.md) | 项目职责、依赖方向、App 与 Worker 流程、关键入口 | 现行 |
| [Windows 系统集成](system-integration.md) | 权限、IFEO 所有权、WMI 订阅、亲和性、电源计划、安装与卸载 | 现行 |
| [数据与迁移](data-and-migrations.md) | `games.json` / `profiles.json`、ProgramData 路径与 ACL、旧配置导入、状态快照、迁移顺序和备份 | 现行 |
| [测试与 VM 验收](testing-and-vm-acceptance.md) | 确定性测试、环境门控集成检查、安装与系统行为验收清单 | 现行 |
| [VM 验收工具说明](../scripts/vm-acceptance/README.md) | 隔离 VM 验收批次、驱动 CLI 与运行条件 | 现行工具说明 |
| [发布检查单](release-checklist.md) | 发布前置逐项核对清单（确定性门禁 / UI 冒烟结论 / 风险台账 S1 门禁 / VM 验收 / 发布链产物）；TEST-07 建立并承载 UI 冒烟结论项，DOC-06 追加 S1 门禁项，REL-03 追加 SBOM 与签名结论项，REL-04 追加 Worker R2R 结论项 | 现行 |
| [故障排查](troubleshooting.md) | 症状、日志位置、只读诊断和后续处理 | 现行 |
| [开发规格（dev-spec）](dev-spec.md) | 当前测试基线、文档事实来源归属与现行规范入口（历史定案已迁至 [决策历史账本](development/decision-history.md)） | 现行 |
| [开放风险登记表](development/open-risks.md) | 条件触发与已接受风险的统一检索面（条件条目带严重度 S1–S3 与取证窗口，S1 为发布门禁——DOC-06） | 现行 |
| [工程评审执行计划 2026-12-19](engineering-review-execution-plan-2026-12-19.md) | 当前轮次的具体问题、Phase 3 维护任务和 FEAT-45～FEAT-49 立项；Phase 2 低权限账户与安装器隔离 VM 验收仍开放 | 执行中 |
| [工程评审执行计划 2026-12-08](archive/engineering-review-execution-plan-2026-12-08.md) | 本轮全仓结构评审实现记录；未完成任务已迁移到 2026-12-19 计划 | 已归档（实现记录保留，验收跟进已迁移） |
| [工程评审执行计划 2026-12-06](engineering-review-execution-plan-2026-12-06.md) | 本轮 5 项主要问题与风险及 FEAT-40「兼容性与诊断知识库」；实现记录保留，未完成验收已迁入 2026-12-08 计划 | 已迁移 |
| [工程评审执行计划 2026-12-04](archive/engineering-review-execution-plan-2026-12-04.md) | 6 项确认问题、MAINT-20～MAINT-26 及 FEAT-38 / FEAT-39；实现已完成，未完成验收已迁移到 2026-12-06 轮 | 已归档（实现项完成，验收跟进已迁移） |
| [CHANGELOG](../CHANGELOG.md) | 版本变更（Keep a Changelog；新条目写入 `[Unreleased]`） | 现行 |
| [CLAUDE.md](../CLAUDE.md) | 指向 `AGENTS.md` 的指针 | 现行 |
| [工程评审执行计划 2026-11-30](archive/engineering-review-execution-plan-2026-11-30.md) | 16 项问题与工程任务（P1 2 + P2 8 + P3 6）的定义、验收矩阵与执行顺序；3 项直接立项功能（FEAT-35 / FEAT-36 / FEAT-37）经 2026-12-02 用户指示纳入执行范围；未完成验收已迁移到 2026-12-04 计划 | 已归档（实现 19 / 19，验收跟进已迁移） |
| [工程评审执行计划 2026-11-28](engineering-review-execution-plan-2026-11-28.md) | 14 项问题与工程任务（P1 3 + P2 11）的证据、修复方向与验收，以及唯一直接立项功能 FEAT-34「可解释的优化时间线」 | 已迁移（13 / 15 完成；VM-05 / REL-04 验收迁入 2026-12-08 计划） |
| [工程评审执行计划 2026-11-24](archive/engineering-review-execution-plan-2026-11-24.md) | 本轮 13 项问题任务（P0 2 + P1 3 + P2 8）与 5 项直接立项功能（FEAT-29 ～ FEAT-33）的定义、验收矩阵与执行顺序 | 已归档（已收口 18 / 18，2026-11-28） |

## 任务档案

| 轮次 | 内容 | 状态 |
| --- | --- | --- |
| [任务档案总索引](development/review-tasks/README.md) | 工程评审任务定义与执行记录的总入口（按轮次索引） | 现行（索引） |
| [2026-12-19](development/review-tasks/2026-12-19/INDEX.md) | 当前源码评估问题、Phase 2 / 3 任务状态、FEAT-45～FEAT-49 立项与上一轮未完成验收 | 执行中 |
| [2026-12-08](development/review-tasks/2026-12-08/INDEX.md) | 本轮全仓结构评审的实现记录；未完成任务已迁移到 2026-12-19 计划 | 已迁移 |
| [2026-12-06](development/review-tasks/2026-12-06/INDEX.md) | 本轮 5 项主要问题与风险 + FEAT-40；实现记录保留，待验收事项已迁入 2026-12-08 计划 | 已迁移 |
| [2026-12-04](development/review-tasks/2026-12-04/INDEX.md) | 6 项确认问题 + FEAT-38 / FEAT-39 + MAINT-20～MAINT-26；实现项已完成，未完成验收已迁移 | 历史记录（已归档） |
| [2026-11-30](development/review-tasks/2026-11-30/INDEX.md) | 本轮 16 项问题与工程任务 + 3 项功能（FEAT-35 / FEAT-36 / FEAT-37）全部收口（19 / 19，2026-12-02）；逐项证据与未验证面见档案 | 历史记录（已收口） |
| [2026-11-28](development/review-tasks/2026-11-28/INDEX.md) | 本轮 15 项；当前已建档案 15，逐项证据与未验证面见档案 | 已迁移（13 / 15 完成；VM-05 / REL-04 验收迁入 2026-12-08 计划） |
| [2026-11-24](development/review-tasks/2026-11-24/INDEX.md) | 本轮 18 / 18 已收口（2026-11-28）：13 项问题任务与功能 FEAT-29 / FEAT-30 / FEAT-31 / FEAT-32 / FEAT-33 全部完成；Phase 7 的隔离 VM 取证与签名证书按机会触发顺延（见各档案与计划 Phase 7 行）；逐项状态以索引表为准 | 历史记录（已收口） |
| [2026-11-22](development/review-tasks/2026-11-22/INDEX.md) | 本轮 14 项问题任务（P1 1 + P2 4 + P3 9，含补充立项 IFEO-03）+ 功能候选 2（FEAT-27 / FEAT-28）全部收口（16 / 16，2026-11-22）；逐项状态以索引表为准 | 历史记录（已收口） |
| [2026-11-20](development/review-tasks/2026-11-20/INDEX.md) | 本轮 21 项任务（P2 3 + P3 11 + 功能候选 7，FEAT-20 ~ FEAT-26）全部完成；逐项状态以索引表为准 | 历史记录（已收口） |
| [2026-11-17](development/review-tasks/2026-11-17/INDEX.md) | 本轮 9 项任务（P1 2 + P2 5 + 功能候选 2）全部完成（8 项于 2026-11-18；并入的 PRIV-01 于 2026-11-20 完成）；逐项状态以索引表为准 | 历史记录（已收口） |
| [2026-11-07](development/review-tasks/2026-11-07/INDEX.md) | 本轮 12 项任务（P0 2 + P1 3 + P2 2 + 功能候选 5）全部完成；逐项状态以索引表为准 | 历史记录（已收口） |
| [2026-10-31](development/review-tasks/2026-10-31/INDEX.md) | 本轮 8 项任务（P1 3 + P2 4 + 功能候选 1）全部完成；逐项状态以索引表为准 | 历史记录（已收口） |
| [2026-10-25](development/review-tasks/2026-10-25/INDEX.md) | 该轮 15 项任务（P1 2 + P2 9 + 功能候选 4）全部完成；完成状态以索引表为准 | 历史记录（已收口） |
| [2026-10-24](development/review-tasks/2026-10-24/INDEX.md) | 该轮 23 项任务全部完成；完成状态以索引表为准 | 历史记录（已收口） |
| [2026-10-07](development/review-tasks/2026-10-07/INDEX.md) | 该轮任务与状态（P1 / P2 全部完成，COPY-01 维持挂起） | 历史记录 |
| [2026-10-06](development/review-tasks/2026-10-06/INDEX.md) | 该轮任务与状态（10 项；VM-01 验收见验收记录） | 历史记录 |

## 历史快照与归档

| 文档 | 内容 | 状态 |
| --- | --- | --- |
| [VM-01 全链路验收记录（2026-10-07）](archive/vm-acceptance-2026-10-07.md) | 开发机全链路验收矩阵结果、验收期间修复的缺陷、未验收项 | 历史快照 |
| [测试基线历史](development/test-baseline-history.md) | 各次变更后的测试计数、构建门禁与“行为不变”证据索引；逐条完整原文见归档 | 历史索引 |
| [覆盖率测量历史](development/coverage-history.md) | 按日期保留的覆盖率测量、容差决策与重录背景；现行基线见 dev-spec | 历史记录 |
| [评审定案历史](development/decision-history.md) | 各轮历史决策及后续替代指针；不作为现行行为规范 | 历史记录 |
| [测试基线完整历史原文（2026-11-30 归档）](archive/test-baseline-history-detail-2026-11-30.md) | 逐条构建命令、用例构成与“行为不变”论证；当前索引见 [测试基线历史](development/test-baseline-history.md) | 已归档 |
| [工程评审执行计划 2026-11-22](archive/engineering-review-execution-plan-2026-11-22.md) | 14 项问题任务（P1 1 + P2 4 + P3 9）与 2 项功能候选（FEAT-27 / FEAT-28，直接立项）的轮次骨架与执行顺序；16 / 16 收口后归档 | 已归档 |
| [工程评审执行计划 2026-11-20](archive/engineering-review-execution-plan-2026-11-20.md) | 14 项问题任务（P2 3 + P3 11）与 7 项功能候选（FEAT-20 ~ FEAT-26）的轮次骨架与执行顺序；21/21 收口后归档 | 已归档 |
| [工程评审执行计划 2026-11-17](archive/engineering-review-execution-plan-2026-11-17.md) | 7 项问题任务（P1 2 + P2 5）与 2 项功能候选（FEAT-18 / FEAT-19）的轮次骨架与执行顺序；9/9 收口后归档 | 已归档 |
| [工程评审执行计划 2026-11-07](archive/engineering-review-execution-plan-2026-11-07.md) | 7 项问题任务（P0 2 + P1 3 + P2 2）与 5 项功能候选（FEAT-13 ~ FEAT-17）的轮次骨架；执行明细见[任务档案 2026-11-07](development/review-tasks/2026-11-07/INDEX.md) | 已归档 |
| [工程评审执行计划 2026-10-31](archive/engineering-review-execution-plan-2026-10-31.md) | 7 项问题任务与 1 项功能候选（P1 3 + P2 4）的轮次骨架；执行明细见任务档案 2026-10-31 | 已归档 |
| [工程评审执行计划 2026-10-25](archive/engineering-review-execution-plan-2026-10-25.md) | 评审结论、验收矩阵与剩余风险（轮次骨架；执行明细见任务档案 2026-10-25） | 已归档 |
| [工程评审执行计划 2026-10-24](archive/engineering-review-execution-plan-2026-10-24.md) | 评审结论、优先级矩阵、执行顺序与剩余风险（轮次骨架） | 已归档 |
| [工程评审执行计划 2026-10-07](archive/engineering-review-execution-plan-2026-10-07.md) | 评审结论、优先级矩阵、执行顺序与剩余风险（轮次骨架） | 已归档 |
| [工程评审执行计划 2026-10-06](archive/engineering-review-execution-plan-2026-10-06.md) | 评审结论、优先级矩阵、候选功能与剩余风险（轮次骨架） | 已归档 |
| [重构执行计划](archive/refactor-execution-plan.md) | P0–P6 的重构方案与阶段划分（文内路径为归档前布局） | 已归档 |
| [P0 基线](archive/refactor-p0-baseline.md) / [P1](archive/refactor-p1-report.md) / [P2](archive/refactor-p2-report.md) / [P3](archive/refactor-p3-report.md) / [P4](archive/refactor-p4-report.md) / [P5](archive/refactor-p5-report.md) / [P6](archive/refactor-p6-report.md) | 各阶段的实现、验证与验收快照（文内路径为归档前布局） | 已归档 |

## 文档维护约定

- 当前实现以源码为准。若代码注释、`AGENTS.md` 和实现互相冲突，应记录差异并先定案，再描述为保证行为。
- 用户操作说明放在 README 或使用指南；实现契约和验收流程放在工程文档。
- 会随开发演进的事实（当前测试计数等）只在 [dev-spec](dev-spec.md) 单点维护；逐次基线快照写在 [测试基线历史](development/test-baseline-history.md)，其他文档引用而不复制。
- 轮次任务的逐项完成状态只在该轮 `INDEX.md` 与任务档案正文维护；本索引表只写轮次级摘要（任务总数 + 是否收口），不复制逐项进度，避免收口后状态漂移。
- 每轮新增 `development/review-tasks/<轮次>/INDEX.md` 时必须同时在本索引补一行；计划收口后必须移入 `archive/` 并把本索引状态改为“已归档”。`scripts/check-doc-links.ps1` 会校验这两条对账，并额外校验轮次行状态与计划状态头一致（轮次行标记进行中而计划已收口即失败）；现行文档的「最后核对 / 更新于」日期戳早于该文件最后一次提交时，门禁会打印非失败提示（刷新戳或复核内容即消除）。
- 任务编号在轮次内唯一。历史跨轮重号（`MAINT-06`、`UI-03`）已在[任务档案总索引](development/review-tasks/README.md)登记，正文引用必须带轮次；新增重号会被 `scripts/check-doc-links.ps1` 直接判为失败。
- 开放风险编号在[开放风险登记表](development/open-risks.md)全表（主表与已接受表合计）唯一；重复编号会被 `scripts/check-doc-links.ps1` 判为失败。风险条目的当前状态与任务档案链接以登记表为准。
- 新增长期维护的文档时，在本文索引表中添加一行并标注状态；不要在 `AGENTS.md`、`CONTRIBUTING.md` 等处复制文档地图。
- DOC-11 起，`check-doc-facts.ps1` 对账当前计划、轮次 INDEX、任务档案与两处导航的状态、任务数量和测试基线日期；`check-doc-links.ps1` 检查 CHANGELOG 只含一个 `[Unreleased]` 标题，并拦截该段内重复的小节标题、任务编号与显式变更标题。
