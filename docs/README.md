# GameOptimizer 文档导航

> 本文是项目文档的唯一导航入口。当前实现以源码和下列现行说明为准。

## 按目的查找

- 安装和使用软件 → [README](../README.md)、[使用指南](使用指南.md)
- 参与开发 → [AGENTS.md](../AGENTS.md)、[CONTRIBUTING.md](../CONTRIBUTING.md)、[开发规格](dev-spec.md)、[架构总览](architecture.md)
- 审计 agent 文本与上下文预算 → [agent-text-audit.md](agent-text-audit.md)
- 修改注册表、WMI、进程或电源计划行为 → [Windows 系统集成](system-integration.md)、[数据与迁移](data-and-migrations.md)、[测试与 VM 验收](testing-and-vm-acceptance.md)
- 执行隔离 VM 验收 → [测试与 VM 验收](testing-and-vm-acceptance.md)、[VM 验收工具说明](../scripts/vm-acceptance/README.md)
- 排查安装或运行问题 → [故障排查](troubleshooting.md)
- 修改 WinUI 界面 → [DESIGN.md](../DESIGN.md)

## 现行文档

| 文档 | 内容 | 状态 |
| --- | --- | --- |
| [README](../README.md) | 产品介绍、安装、界面说明、数据路径、构建与测试、FAQ | 现行 |
| [使用指南](使用指南.md) | 中文逐步操作手册 | 现行 |
| [CONTRIBUTING](../CONTRIBUTING.md) | 开发环境、修改流程、分支与提交约定 | 现行 |
| [AGENTS](../AGENTS.md) | 仅保留不可机械检查的工作判断与可执行入口 | 现行 |
| [DESIGN](../DESIGN.md) | WinUI 视觉与交互规范 | 现行 |
| [SECURITY](../SECURITY.md) | 支持版本、漏洞披露渠道与威胁模型摘要 | 现行 |
| [架构总览](architecture.md) | 项目职责、依赖方向、App 与 Worker 流程、关键入口 | 现行 |
| [Windows 系统集成](system-integration.md) | 权限、IFEO、WMI、亲和性、电源计划、安装与卸载 | 现行 |
| [数据与迁移](data-and-migrations.md) | 配置文件、ProgramData、ACL、旧配置导入、状态快照和备份 | 现行 |
| [测试与 VM 验收](testing-and-vm-acceptance.md) | 确定性测试、环境门控、安装与系统行为验收清单 | 现行 |
| [VM 验收工具说明](../scripts/vm-acceptance/README.md) | 隔离 VM 验收批次、驱动 CLI 和运行条件 | 现行工具说明 |
| [发布检查单](release-checklist.md) | 发布前置核对清单 | 现行 |
| [故障排查](troubleshooting.md) | 症状、日志位置、只读诊断和处理建议 | 现行 |
| [开发规格](dev-spec.md) | 当前测试基线和文档事实来源归属 | 现行 |
| [开放风险登记表](development/open-risks.md) | 条件触发与已接受风险的统一检索面 | 现行 |
| [CHANGELOG](../CHANGELOG.md) | 版本变更记录 | 现行 |
| [agent-text-audit](agent-text-audit.md) | agent-facing 文本清单、分类、执行映射和字节预算 | 现行 |

## 文档维护约定

- 当前实现以源码、类型、测试和 CI 为准。若文档与实现冲突，应先确认差异，再更新说明。
- 用户操作说明放在 README 或使用指南。实现契约和验收流程放在对应的工程文档。
- 测试计数只在 [开发规格](dev-spec.md) 中维护。
- 新增长期维护的文档时，在本文索引表中添加一行。
