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

本表收录除本文自身外的全部现行维护 Markdown 文档（全仓库共 18 个 Markdown 文件；链接与锚点由 `check-doc-links.ps1` 校验，`AGENTS.md` 4096 字节预算与规则文件清单由 `check-agent-text.ps1` 校验）。

| 文档 | 内容 |
| --- | --- |
| [README](../README.md) | 产品介绍、安装、界面说明、数据路径、构建与测试、安全边界 |
| [使用指南](使用指南.md) | 中文逐步操作手册（安装、初始设置、日常功能、卸载与 Defender 排除） |
| [CONTRIBUTING](../CONTRIBUTING.md) | 开发环境、修改流程、分支合并与提交约定 |
| [AGENTS](../AGENTS.md) | 工作循环、人工决策原则与可执行检查入口（≤4096 字节） |
| [DESIGN](../DESIGN.md) | WinUI 视觉与交互规范 |
| [SECURITY](../SECURITY.md) | 支持版本、漏洞披露渠道与威胁模型摘要 |
| [架构总览](architecture.md) | 项目职责、技术栈、依赖方向、App 与 Worker 流程、关键入口 |
| [Windows 系统集成](system-integration.md) | 权限、IFEO、WMI、亲和性、电源计划、Worker 契约、安装与卸载 |
| [数据与迁移](data-and-migrations.md) | 配置文件、ProgramData、ACL、日志与事件、旧配置导入、状态快照、备份与规则包 |
| [测试与 VM 验收](testing-and-vm-acceptance.md) | 测试层级、环境门控、CI 测试门禁与隔离 VM 验收矩阵 |
| [VM 验收工具说明](../scripts/vm-acceptance/README.md) | 隔离 VM 验收批次脚本、驱动 CLI 和运行前提（工具目录说明） |
| [发布检查单](release-checklist.md) | 发布前置核对清单（S1 风险门禁、UI 冒烟结论、签名与 SBOM） |
| [故障排查](troubleshooting.md) | 症状索引、日志位置、只读诊断命令和恢复提示 |
| [开发规格](dev-spec.md) | 确定性测试参考基线和文档事实来源归属（覆盖率基线数值以 scripts/coverage-baseline.json 为唯一来源） |
| [开放风险登记表](development/open-risks.md) | 开放与已闭环风险、触发条件和关联文档检索表 |
| [CHANGELOG](../CHANGELOG.md) | 版本变更记录（`[Unreleased]` 结构受 `check-doc-links.ps1` 校验） |
| [agent-text-audit](agent-text-audit.md) | agent-facing 文本审计快照与上下文预算（当前字节数由 `check-agent-text.ps1` 实时打印，不对账快照） |

## 文档维护约定

- 当前实现以源码、类型、测试和 CI 为准；文档与实现冲突时先核对源码，再修正文档，不为迁就过时文档改动产品行为。
- 每个事实域只设一个详细来源，其他文档写结论摘要并链接过去；事实域归属见 [开发规格 · 文档事实来源](dev-spec.md#文档事实来源)。
- 确定性测试参考快照在 [开发规格](dev-spec.md) 维护（套件集合与 slnx 对齐，日常增删用例无需逐次改计数）；覆盖率基线数值只在 [scripts/coverage-baseline.json](../scripts/coverage-baseline.json) 维护。agent 文本字节数以 `check-agent-text.ps1` 实时输出为准，`agent-text-audit.md` 表格只记录审计时点快照、无需随每次编辑同步字节数。
- 新增长期维护的文档时，在本文索引表中添加一行并确认通过 `check-agent-text.ps1`（无未登记 agent 规则文件）；不要为一次性过程记录新建长期文档（用提交说明、PR 描述或对应 `CHANGELOG` 条目承载）。
