# GameOptimizer 开发规格

> 本文维护当前测试基线和长期文档事实来源。架构与运行时行为见 [architecture.md](architecture.md)、[system-integration.md](system-integration.md) 和 [data-and-migrations.md](data-and-migrations.md)。工程约束见 [AGENTS.md](../AGENTS.md)。
>
> 最后核对：2026-12-30。当前计数对应仓库确定性测试基线。

## 当前测试基线

本表维护当前确定性门禁计数。当前基线更新于 2026-12-30，本机 Release x64 构建和解决方案测试通过 **2407** 项，跳过 **14** 项。测试代码或产品代码变更后，应重新运行相关测试并在这里更新计数。

| 测试项目 | 通过 | 说明 |
| --- | ---: | --- |
| GameOptimizer.Core.Tests | 1251 | Core 业务规则、编排和数据格式 |
| GameOptimizer.Architecture.Tests | 11 | 依赖方向、项目引用和 x64 平台守卫 |
| GameOptimizer.App.Tests | 484 | ViewModel、XAML 契约和页面行为 |
| GameOptimizer.Windows.Tests | 510 | Windows 适配器和系统互操作 |
| GameOptimizer.Worker.Tests | 151 | Worker 命令、回调和协议 |
| 合计 | 2407 | 上述确定性项目合计 |

测试项目 `GameOptimizer.UiSmoke` 是交互式 UI 冒烟工程，不计入确定性测试合计。真实系统集成检查（13 例 `Integration` 用例）由 `GAMEOPTIMIZER_ITEST=1` 控制，跳过表示当前环境未运行；另有 1 例 Cross 真实符号链接测试按进程提升权限单独门控，默认合计跳过 14 项。

代码覆盖率由 `pwsh scripts/coverage.ps1` 按层采集并输出到 `artifacts/coverage/summary.md` 和 `summary.json`。提交的 `scripts/coverage-baseline.json` 记录 2026-12-23 的四层行与分支覆盖率（与下表一致）。门禁允许行覆盖率最多下降 0.10 个百分点、分支覆盖率最多下降 0.25 个百分点（`tolerance` / `branchTolerance`），超出时覆盖率命令失败并在摘要中记录差值。需要调整基线时，先重新采集并审查结果，再更新该文件中的日期和数值及下表。

| 层 | 基线行覆盖 | 基线分支覆盖 |
| --- | ---: | ---: |
| Core | 92.85% | 82.21% |
| Windows | 67.10% | 62.65% |
| App | 74.85% | 67.55% |
| Worker | 76.80% | 71.35% |

## 文档事实来源

| 事实域 | 唯一来源 |
| --- | --- |
| 架构与项目职责 | [architecture.md](architecture.md) |
| Windows 系统行为 | [system-integration.md](system-integration.md) |
| 配置、迁移、ACL 和快照 | [data-and-migrations.md](data-and-migrations.md) |
| 测试与隔离 VM 验收 | [testing-and-vm-acceptance.md](testing-and-vm-acceptance.md) |
| 当前测试计数 | 本文当前测试基线 |
| 开放风险 | [development/open-risks.md](development/open-risks.md) |
| 用户操作说明 | [使用指南.md](使用指南.md) |
| UI 设计规范 | [DESIGN.md](../DESIGN.md) |
| 文档导航 | [README.md](README.md) |
| 版本变更 | [CHANGELOG.md](../CHANGELOG.md) |

## 维护规则

- 本文只维护确定性测试计数、覆盖率基线摘要和文档事实来源归属；测试层级、环境门控与验收矩阵只在 [testing-and-vm-acceptance.md](testing-and-vm-acceptance.md) 维护。
- 新增长期维护的工程文档时，在 [docs/README.md](README.md) 索引表中增加一行；若其事实域需要单一归属，再在本页事实来源表中补一行。
- 覆盖率命令生成当次摘要并与提交的 `scripts/coverage-baseline.json` 比较；CI 上传和本地忽略的 `artifacts/coverage/` 摘要只描述当次运行，不回写进文档。
- agent-facing 文本清单和 `AGENTS.md` 字节预算由 `scripts/check-agent-text.ps1` 实时检查（字节台账见 [agent-text-audit.md](agent-text-audit.md)），不能在本文复制一份静态清单。
