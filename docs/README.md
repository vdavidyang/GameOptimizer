# GameOptimizer 文档导航

本文是项目文档索引。了解当前行为时，应优先查阅源码与下列现行说明；P0–P6 报告保留各阶段的历史决策和验证快照，不替代当前代码核对。

## 按读者查找

| 读者 / 目的 | 建议阅读 |
| --- | --- |
| 安装和使用软件 | [README](../README.md)、[使用指南](使用指南.md) |
| 参与开发 | [AGENTS.md](../AGENTS.md)、[CONTRIBUTING.md](../CONTRIBUTING.md)、[架构总览](architecture.md) |
| 修改注册表、WMI、进程或电源计划行为 | [Windows 系统集成](system-integration.md)、[数据与迁移](data-and-migrations.md)、[测试与 VM 验收](testing-and-vm-acceptance.md) |
| 排查安装或运行问题 | [故障排查](troubleshooting.md) |
| 修改 WinUI 界面 | [DESIGN.md](../DESIGN.md) |

## 当前工程文档

| 文档 | 范围 |
| --- | --- |
| [架构总览](architecture.md) | 项目职责、依赖方向、App 与 Worker 流程、关键入口 |
| [Windows 系统集成](system-integration.md) | 权限、IFEO 所有权、WMI 订阅、亲和性、电源计划、安装与卸载 |
| [数据与迁移](data-and-migrations.md) | `games.json`、ProgramData 路径与 ACL、旧配置导入、迁移顺序和备份 |
| [测试与 VM 验收](testing-and-vm-acceptance.md) | 确定性测试、环境门控集成检查、安装与系统行为验收清单 |
| [VM-01 全链路验收记录（2026-10-07）](vm-acceptance-2026-10-07.md) | 开发机全链路验收矩阵结果、验收期间修复的缺陷、发现与未验收项 |
| [故障排查](troubleshooting.md) | 症状、日志位置、只读诊断和后续处理 |
| [工程评审执行计划（2026-10-06，进行中）](engineering-review-execution-plan-2026-10-06.md) | 评估结论、优先级、后续任务、候选功能和验收条件 |

## 现有说明

| 文档 | 范围 |
| --- | --- |
| [README](../README.md) | 产品介绍、安装、用户行为、构建与测试 |
| [使用指南](使用指南.md) | 中文用户指南、日常操作、升级、还原和 FAQ |
| [CONTRIBUTING](../CONTRIBUTING.md) | 开发环境、修改流程、分支和评审约定 |
| [AGENTS](../AGENTS.md) | 仓库规则、冻结的架构约束、项目结构与 Agent 工作流 |

## 重构阶段报告

- [P0 基线](archive/refactor-p0-baseline.md)
- [P1 报告](archive/refactor-p1-report.md)
- [P2 报告](archive/refactor-p2-report.md)
- [P3 报告](archive/refactor-p3-report.md)
- [P4 报告](archive/refactor-p4-report.md)
- [P5 报告](archive/refactor-p5-report.md)
- [P6 报告](archive/refactor-p6-report.md)

这些报告记录各阶段当时的实现和验证（报告内引用的 `docs/refactor-*` 路径为归档前布局，现均位于本目录 `archive/` 下）。当前安装、升级与系统行为验收见[测试与 VM 验收](testing-and-vm-acceptance.md)；P6 报告明确将隔离 VM 验收列为待完成。

## 文档维护约定

- 当前实现以源码为准。若代码注释、`AGENTS.md` 和实现互相冲突，应记录差异并先定案，再描述为保证行为。
- 用户操作说明放在 README 或使用指南；实现契约和验收流程放在工程文档。
- 新增长期维护的文档时，在本文索引中添加链接。带日期的评审计划在任务闭环前保留在本目录并由此索引为当前计划；收口后归档至 `archive/` 作为评审快照。
