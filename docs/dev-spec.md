# GameOptimizer 开发规格

> 本文维护当前测试基线和长期文档事实来源。架构与运行时行为见 [architecture.md](architecture.md)、[system-integration.md](system-integration.md) 和 [data-and-migrations.md](data-and-migrations.md)。工程约束见 [AGENTS.md](../AGENTS.md)。
>
> 最后核对：2026-12-21。当前计数来自本地 Release x64 构建和确定性测试记录。

## 快速导航

| 事实 | 位置 |
| --- | --- |
| 当前测试基线 | 本文 [当前测试基线](#当前测试基线) |
| 文档事实来源归属 | 本文 [文档事实来源](#文档事实来源) |
| 测试层级与验收矩阵 | [testing-and-vm-acceptance.md](testing-and-vm-acceptance.md) |
| 当前开放风险 | [development/open-risks.md](development/open-risks.md) |
| agent 文本清单与预算 | [agent-text-audit.md](agent-text-audit.md) |

## 当前测试基线

本表维护当前确定性门禁计数。当前基线更新于 2026-12-21，本机 Release x64 构建和解决方案测试通过 **2399** 项，跳过 **14** 项。测试代码或产品代码变更后，应重新运行相关测试并在这里更新计数。

| 测试项目 | 通过 | 说明 |
| --- | ---: | --- |
| GameOptimizer.Core.Tests | 1245 | Core 业务规则、编排和数据格式 |
| GameOptimizer.Architecture.Tests | 11 | 依赖方向、项目引用和 x64 平台守卫 |
| GameOptimizer.App.Tests | 484 | ViewModel、XAML 契约和页面行为 |
| GameOptimizer.Windows.Tests | 510 | Windows 适配器和系统互操作 |
| GameOptimizer.Worker.Tests | 149 | Worker 命令、回调和协议 |
| 合计 | 2399 | 上述确定性项目合计 |

测试项目 GameOptimizer.UiSmoke 是交互式 UI 冒烟工程，不计入确定性测试合计。真实系统集成检查由 GAMEOPTIMIZER_ITEST=1 控制，跳过表示当前环境未运行。

代码覆盖率由 pwsh scripts/coverage.ps1 按层采集并输出到 artifacts/coverage/summary.md 和 summary.json。覆盖率摘要是每次运行的测量结果，仓库不再提交历史基线文件或逐次测量档案。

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

- 当前实现以源码为准。文档只描述可由源码、测试或明确运行结果核对的事实。
- 测试计数只在本文维护，测试层级和环境门控只在 testing-and-vm-acceptance.md 维护。
- 新增长期维护的工程文档时，在 docs/README.md 增加索引行，并在本文的事实来源表中指定归属。
- 覆盖率命令只生成当次摘要。若需要比较历史结果，应在外部 CI artifact 或发布记录中保存摘要。
- agent-facing 文本清单和 AGENTS.md 字节预算由 scripts/check-agent-text.ps1 实时检查，不能在本文复制一份静态清单。
