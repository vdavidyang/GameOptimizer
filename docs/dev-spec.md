# GameOptimizer 开发规格

> 架构与运行时行为见 [architecture.md](architecture.md)、[system-integration.md](system-integration.md) 和 [data-and-migrations.md](data-and-migrations.md)。工程判断见 [AGENTS.md](../AGENTS.md)。

## 文档事实来源

| 事实域 | 唯一来源 |
| --- | --- |
| 架构与项目职责 | [architecture.md](architecture.md) |
| Windows 系统行为 | [system-integration.md](system-integration.md) |
| 配置、迁移、ACL 和快照 | [data-and-migrations.md](data-and-migrations.md) |
| 测试与隔离 VM 验收 | [testing-and-vm-acceptance.md](testing-and-vm-acceptance.md) |
| 确定性测试套件与执行结果 | [GameOptimizer.slnx](../GameOptimizer.slnx) 与 CI 运行产物 |
| 覆盖率基线 | [scripts/coverage-baseline.json](../scripts/coverage-baseline.json) |
| 开放风险 | [development/open-risks.md](development/open-risks.md) |
| 用户操作说明 | [使用指南.md](使用指南.md) |
| UI 设计规范 | [DESIGN.md](../DESIGN.md) |
| 文档导航 | [README.md](README.md) |
| 版本变更 | [CHANGELOG.md](../CHANGELOG.md) |

## 维护规则

- 本文维护文档事实来源归属；项目与测试项目集合从 `GameOptimizer.slnx` 派生，覆盖率基线数值只在 `scripts/coverage-baseline.json` 维护，环境门控与验收矩阵只在 [testing-and-vm-acceptance.md](testing-and-vm-acceptance.md) 维护。
- 新增长期维护的工程文档时，在 [docs/README.md](README.md) 索引表中增加一行；若其事实域需要单一归属，再在本页事实来源表中补一行。
- 覆盖率命令生成当次摘要并与提交的 `scripts/coverage-baseline.json` 比较；CI 上传和本地忽略的 `artifacts/coverage/` 摘要只描述当次运行，不回写进文档。
- agent-facing 文本清单、`AGENTS.md` 4096 字节预算和未登记 agent 规则文件由 `scripts/check-agent-text.ps1` 实时检查（[agent-text-audit.md](agent-text-audit.md) 记录审计时点快照与结论，不再逐字节对账），不能在本文复制一份静态清单。
