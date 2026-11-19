# GameOptimizer 文档导航

本文是项目文档的**唯一索引**：`AGENTS.md`、`CONTRIBUTING.md` 只链接本文，不再各自维护文档地图。了解当前行为时，应优先查阅源码与下列现行说明；`archive/` 下的报告保留各阶段的历史决策和验证快照，不替代当前代码核对。

## 按目的查找

- 安装和使用软件 → [README](../README.md)、[使用指南](使用指南.md)
- 参与开发 → [AGENTS.md](../AGENTS.md)、[CONTRIBUTING.md](../CONTRIBUTING.md)、[开发规格](dev-spec.md)、[架构总览](architecture.md)
- 修改注册表、WMI、进程或电源计划行为 → [Windows 系统集成](system-integration.md)、[数据与迁移](data-and-migrations.md)、[测试与 VM 验收](testing-and-vm-acceptance.md)
- 排查安装或运行问题 → [故障排查](troubleshooting.md)
- 修改 WinUI 界面 → [DESIGN.md](../DESIGN.md)

## 文档索引

| 文档 | 内容 | 状态 |
| --- | --- | --- |
| [README](../README.md) | 产品介绍、安装、界面说明、数据路径、构建与测试、FAQ | 现行 |
| [使用指南](使用指南.md) | 中文逐步操作手册（FAQ 与 README 单源，见文内指针） | 现行 |
| [CONTRIBUTING](../CONTRIBUTING.md) | 开发环境、修改流程、分支与评审约定 | 现行 |
| [AGENTS](../AGENTS.md) | 冻结的架构约束、现行工程红线、Agent 工作流与专文索引（领域常量表在 [system-integration](system-integration.md)） | 现行 |
| [DESIGN](../DESIGN.md) | WinUI 视觉与交互规范（英文） | 现行 |
| [架构总览](architecture.md) | 项目职责、依赖方向、App 与 Worker 流程、关键入口 | 现行 |
| [Windows 系统集成](system-integration.md) | 权限、IFEO 所有权、WMI 订阅、亲和性、电源计划、安装与卸载 | 现行 |
| [数据与迁移](data-and-migrations.md) | `games.json` / `profiles.json`、ProgramData 路径与 ACL、旧配置导入、状态快照、迁移顺序和备份 | 现行 |
| [测试与 VM 验收](testing-and-vm-acceptance.md) | 确定性测试、环境门控集成检查、安装与系统行为验收清单 | 现行 |
| [VM-01 全链路验收记录（2026-10-07）](vm-acceptance-2026-10-07.md) | 开发机全链路验收矩阵结果、验收期间修复的缺陷、未验收项 | 历史快照 |
| [故障排查](troubleshooting.md) | 症状、日志位置、只读诊断和后续处理 | 现行 |
| [开发规格（dev-spec）](dev-spec.md) | 当前测试基线、文档事实来源归属、评审定案索引 | 现行 |
| [测试基线历史](development/test-baseline-history.md) | 各次变更后的测试计数、构建门禁与"行为不变"证据 | 历史记录 |
| [任务档案](development/review-tasks/README.md) | 工程评审任务定义与执行记录（按轮次索引） | 历史记录 |
| [任务档案 2026-11-17](development/review-tasks/2026-11-17/INDEX.md) | 本轮 9 项任务（P1 2 + P2 5 + 功能候选 2）全部完成（8 项于 2026-11-18；并入的 PRIV-01 于 2026-11-20 按 [2026-11-20 计划](engineering-review-execution-plan-2026-11-20.md)执行完成）；逐项状态以索引表为准 | 历史记录（已收口） |
| [任务档案 2026-11-07](development/review-tasks/2026-11-07/INDEX.md) | 本轮 12 项任务（P0 2 + P1 3 + P2 2 + 功能候选 5）全部完成，已收口；逐项状态以索引表为准 | 历史记录 |
| [任务档案 2026-10-31](development/review-tasks/2026-10-31/INDEX.md) | 本轮 8 项任务（P1 3 + P2 4 + 功能候选 1）全部完成，已收口；逐项状态以索引表为准 | 历史记录 |
| [任务档案 2026-10-25](development/review-tasks/2026-10-25/INDEX.md) | 该轮 15 项任务（P1 2 + P2 9 + 功能候选 4）全部完成；完成状态以索引表为准 | 历史记录 |
| [任务档案 2026-10-24](development/review-tasks/2026-10-24/INDEX.md) | 该轮 23 项任务全部完成；完成状态以索引表为准 | 历史记录 |
| [任务档案 2026-10-07](development/review-tasks/2026-10-07/INDEX.md) | 该轮任务与状态（P1 / P2 全部完成，COPY-01 维持挂起） | 历史记录 |
| [任务档案 2026-10-06](development/review-tasks/2026-10-06/INDEX.md) | 该轮任务与状态（10 项；VM-01 验收见验收记录） | 历史记录 |
| [开放风险登记表](development/open-risks.md) | 条件触发与已接受风险的统一检索面 | 现行 |
| [工程评审执行计划 2026-11-20](engineering-review-execution-plan-2026-11-20.md) | 本轮评审结论、14 项问题任务（P2 3 + P3 11）与 7 项功能候选（FEAT-20 ~ FEAT-26）的轮次骨架与执行顺序；PRIV-01 自 2026-11-17 轮并入 | 当前计划 |
| [工程评审执行计划 2026-11-17](engineering-review-execution-plan-2026-11-17.md) | 本轮评审结论、7 项问题任务（P1 2 + P2 5）与 2 项功能候选（FEAT-18 / FEAT-19）的轮次骨架与执行顺序 | 已并入（PRIV-01 由 [2026-11-20 计划](engineering-review-execution-plan-2026-11-20.md)执行完成，本轮 9/9 收口） |
| [工程评审执行计划 2026-11-07](archive/engineering-review-execution-plan-2026-11-07.md) | 本轮评审结论、7 项问题任务（P0 2 + P1 3 + P2 2）与 5 项功能候选（FEAT-13 ~ FEAT-17）的轮次骨架；执行明细见[任务档案 2026-11-07](development/review-tasks/2026-11-07/INDEX.md) | 已归档 |
| [工程评审执行计划 2026-10-31](archive/engineering-review-execution-plan-2026-10-31.md) | 本轮评审结论、7 项问题任务与 1 项功能候选（P1 3 + P2 4）的轮次骨架；执行明细见任务档案 2026-10-31 | 已归档 |
| [工程评审执行计划 2026-10-25](archive/engineering-review-execution-plan-2026-10-25.md) | 本轮评审结论、验收矩阵与剩余风险（轮次骨架；执行明细见任务档案 2026-10-25） | 已归档 |
| [工程评审执行计划 2026-10-24](archive/engineering-review-execution-plan-2026-10-24.md) | 评审结论、优先级矩阵、执行顺序与剩余风险（轮次骨架） | 已归档 |
| [工程评审执行计划 2026-10-07](archive/engineering-review-execution-plan-2026-10-07.md) | 评审结论、优先级矩阵、执行顺序与剩余风险（轮次骨架） | 已归档 |
| [工程评审执行计划 2026-10-06](archive/engineering-review-execution-plan-2026-10-06.md) | 评审结论、优先级矩阵、候选功能与剩余风险（轮次骨架） | 已归档 |
| [重构执行计划](archive/refactor-execution-plan.md) | P0–P6 的重构方案与阶段划分（文内路径为归档前布局） | 已归档 |
| [P0 基线](archive/refactor-p0-baseline.md) / [P1](archive/refactor-p1-report.md) / [P2](archive/refactor-p2-report.md) / [P3](archive/refactor-p3-report.md) / [P4](archive/refactor-p4-report.md) / [P5](archive/refactor-p5-report.md) / [P6](archive/refactor-p6-report.md) | 各阶段的实现、验证与验收快照（文内路径为归档前布局） | 已归档 |
| [CHANGELOG](../CHANGELOG.md) | 版本变更（Keep a Changelog；新条目写入 `[Unreleased]`） | 现行 |
| [CLAUDE.md](../CLAUDE.md) | 指向 `AGENTS.md` 的指针 | 现行 |

## 文档维护约定

- 当前实现以源码为准。若代码注释、`AGENTS.md` 和实现互相冲突，应记录差异并先定案，再描述为保证行为。
- 用户操作说明放在 README 或使用指南；实现契约和验收流程放在工程文档。
- 会随开发演进的事实（当前测试计数等）只在 [dev-spec](dev-spec.md) 单点维护；逐次基线快照写在 [测试基线历史](development/test-baseline-history.md)，其他文档引用而不复制。
- 轮次任务的逐项完成状态只在该轮 `INDEX.md` 与任务档案正文维护；本索引表只写轮次级摘要（任务总数 + 是否收口），不复制逐项进度，避免收口后状态漂移。
- 新增长期维护的文档时，在本文索引表中添加一行并标注状态；不要在 `AGENTS.md`、`CONTRIBUTING.md` 等处复制文档地图。
- 带日期的评审计划在收口前保留在本目录并由此索引为当前计划；收口后骨架归档至 `archive/`，任务定义与执行记录拆分至 `development/review-tasks/<轮次>/`。
