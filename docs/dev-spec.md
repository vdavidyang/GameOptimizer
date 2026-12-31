# GameOptimizer 开发规格

> 本文维护当前测试基线和长期文档事实来源。架构与运行时行为见 [architecture.md](architecture.md)、[system-integration.md](system-integration.md) 和 [data-and-migrations.md](data-and-migrations.md)。工程约束见 [AGENTS.md](../AGENTS.md)。
>
> 最后核对：2026-12-31。下表计数为最近一次本地 Release 实测参考快照，非门禁逐字节对账值。

## 当前测试基线

下表列出确定性门禁套件及其最近一次本地 Release 实测参考计数（当前快照更新于 2026-12-31（本地 Release x64 通过 2531、跳过 14），日常新增用例不要求逐次改表）。套件集合必须与 `GameOptimizer.slnx` 中确定性测试项目一致且第二列为非负整数，由 `scripts/check-doc-links.ps1` 机控；磁盘 `tests/**/*.Tests.csproj` 与解决方案的双向一致性由 `scripts/test-projects.ps1` 机控。准确通过数以 CI Release / 本地 Release 实跑结果为准。

| 测试项目 | 通过 | 说明 |
| --- | ---: | --- |
| GameOptimizer.Core.Tests | 1308 | Core 业务规则、编排和数据格式（2026-12-31 参考快照） |
| GameOptimizer.Architecture.Tests | 11 | 依赖方向、项目引用和 x64 平台守卫 |
| GameOptimizer.App.Tests | 501 | ViewModel、XAML 契约和页面行为（2026-12-31 参考快照） |
| GameOptimizer.Windows.Tests | 546 | Windows 适配器和系统互操作（另有门控跳过，2026-12-31 参考快照） |
| GameOptimizer.Worker.Tests | 165 | Worker 命令、回调和协议（2026-12-31 参考快照） |
| 合计 | 2531 | 上述确定性项目参考快照合计（当次跳过 14 项） |

测试项目 `GameOptimizer.UiSmoke` 是交互式 UI 冒烟工程，不计入确定性测试套件清单。真实系统集成检查（`Integration` 用例）由 `GAMEOPTIMIZER_ITEST=1` 控制，Cross 真实符号链接测试按进程提升权限门控，默认跳过项数以当次运行摘要为准。

代码覆盖率由 `pwsh scripts/coverage.ps1`（Release 配置）按 Core / Windows / App / Worker 四层采集并输出到 `artifacts/coverage/summary.md` 和 `summary.json`（App 分母排除生成代码）。基线数值的唯一来源是仓库内提交的 [scripts/coverage-baseline.json](../scripts/coverage-baseline.json)（含 `measuredOn`、`tolerance`、`branchTolerance` 与四层 `lineRate` / `branchRate`），本文不再复制数值表。回退门禁 `scripts/check-coverage-baseline.ps1` 按基线中的容差比较；`summary.json` 含 `configuration` 字段时强制要求为 `Release`（Debug 覆盖率不得对照 Release 基线）。需要调整基线时，先重新采集并审查结果，只更新 `scripts/coverage-baseline.json` 中的日期和数值。

## 文档事实来源

| 事实域 | 唯一来源 |
| --- | --- |
| 架构与项目职责 | [architecture.md](architecture.md) |
| Windows 系统行为 | [system-integration.md](system-integration.md) |
| 配置、迁移、ACL 和快照 | [data-and-migrations.md](data-and-migrations.md) |
| 测试与隔离 VM 验收 | [testing-and-vm-acceptance.md](testing-and-vm-acceptance.md) |
| 确定性测试套件清单 | [GameOptimizer.slnx](../GameOptimizer.slnx)（计数参考快照见上表） |
| 覆盖率基线 | [scripts/coverage-baseline.json](../scripts/coverage-baseline.json) |
| 开放风险 | [development/open-risks.md](development/open-risks.md) |
| 用户操作说明 | [使用指南.md](使用指南.md) |
| UI 设计规范 | [DESIGN.md](../DESIGN.md) |
| 文档导航 | [README.md](README.md) |
| 版本变更 | [CHANGELOG.md](../CHANGELOG.md) |

## 维护规则

- 本文维护确定性测试套件的参考基线（套件集合对齐 slnx，计数为参考快照）和文档事实来源归属；覆盖率基线数值只在 `scripts/coverage-baseline.json` 维护，测试层级、环境门控与验收矩阵只在 [testing-and-vm-acceptance.md](testing-and-vm-acceptance.md) 维护。
- 新增长期维护的工程文档时，在 [docs/README.md](README.md) 索引表中增加一行；若其事实域需要单一归属，再在本页事实来源表中补一行。
- 覆盖率命令生成当次摘要并与提交的 `scripts/coverage-baseline.json` 比较；CI 上传和本地忽略的 `artifacts/coverage/` 摘要只描述当次运行，不回写进文档。
- agent-facing 文本清单、`AGENTS.md` 4096 字节预算和未登记 agent 规则文件由 `scripts/check-agent-text.ps1` 实时检查（[agent-text-audit.md](agent-text-audit.md) 记录审计时点快照与结论，不再逐字节对账），不能在本文复制一份静态清单。
