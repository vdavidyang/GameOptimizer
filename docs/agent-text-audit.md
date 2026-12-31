# Agent 文本审计

本报告把仓库内的 agent-facing 文本分成三类，并记录可以由代码、类型、测试、脚本或 CI 直接承担的部分。字节数按 UTF-8 文件字节测量，近似 token 数按 bytes / 4 计算，用于比较上下文占用，不宣称对应某个特定模型的精确 tokenizer。下表字节列是审计时点的历史快照（“审计时 bytes”，逐文件等于 2026-12-30 提交 `1a8b83d` 的 `git ls-tree -r -l` 实测字节），仅供追溯比较，不再由脚本逐字节对账。

审计基线是 2026-12-21 的 HEAD。claim unit 定义为一个段落、列表项或表格行。产品使用说明、安全披露和 VM 取证步骤仍属于人类需要的内容，它们不会因为有测试就自动消失。

## 范围

- 发现 1 个根 agent 规则文件：AGENTS.md。
- 发现 0 个仓库内 SKILL.md、Cursor 规则、Windsurf 规则、Cline 规则或 Copilot instruction 文件。
- 被忽略的临时 / scratch 文件（例如工作区 `temp/` 目录下的历史复制品与第三方工具文档）不属于产品仓库合同，不纳入下面的 Markdown 清单。
- 纳入清单的 Markdown 文件包括根目录文档、`docs/` 分域文档（含 `development/open-risks.md`）、本报告和 `scripts/vm-acceptance/README.md`，共 18 个。
- `scripts/check-agent-text.ps1` 每次运行通过 `git -c core.quotepath=off ls-files --cached --others --exclude-standard` 读取已跟踪与未跟踪但未忽略的文件（UTF-8 解码，中文路径不乱码；新增文档在 `git add` 前就会进入实时清单），实时打印当前字节数与近似 tokens（仅信息展示，不与下表快照做逐字节相等对账），并继续强制机控三项合同：`AGENTS.md` 不超过 4096 bytes、`AGENTS.md` 标题白名单不新增、拒绝未登记的 agent 规则文件（如仓库内 `SKILL.md`、`.cursorrules`、`.cursor/` 规则等）。

## 文件清单与分类

“删除”表示内容直接重复源码或类型。“转换”表示应由编译器、测试、脚本或 CI 负责。“保留”表示涉及外部机器状态、人工取证或产品取舍，短文仍有价值。“混合”表示同一文件同时包含两类内容。

| 文件 | 基线 bytes | 审计时 bytes | 分类 | 处理 |
| --- | ---: | ---: | --- | --- |
| AGENTS.md | 16249 | 2264 | 混合 | 删除源码清单、架构复述和命令重复，保留工作判断与可执行入口 |
| CONTRIBUTING.md | 10592 | 7743 | 混合 | 删除重复项目表和设计规则，保留贡献流程 |
| DESIGN.md | 11348 | 11441 | 混合 | 删除仅面向 agent 的 prompt，保留视觉和交互取舍 |
| README.md | 13766 | 16288 | 保留 | 用户安装、使用和边界说明 |
| SECURITY.md | 3547 | 3871 | 保留 | 漏洞披露渠道与威胁模型 |
| CHANGELOG.md | 7742 | 10441 | 保留 | 历史记录 |
| docs/README.md | 3048 | 3984 | 转换 | 导航保留，删除不存在的 CLAUDE.md 链接并加入审计报告 |
| docs/agent-text-audit.md | — | — | 保留 | 本报告为审计时点快照；字节数随编辑变化，以脚本实时输出为准，不做自指核对 |
| docs/architecture.md | 63335 | 33964 | 混合 | 删除逐符号源码清单与重复页面细节，保留项目和导航摘要、跨进程流程与边界 |
| docs/system-integration.md | 72995 | 76406 | 混合 | 稳定标识和行为由测试约束，Windows 对象与失败取舍保留 |
| docs/data-and-migrations.md | 56620 | 59405 | 混合 | schema 和写入规则有类型/测试，迁移与恢复语义保留 |
| docs/testing-and-vm-acceptance.md | 31264 | 29403 | 混合 | 删除重复 CI 命令和项目清单，保留 VM 证据矩阵 |
| docs/dev-spec.md | 3233 | 3766 | 混合 | 测试计数作参考基线（套件对齐 slnx），覆盖率基线归 JSON 单源，规则由 CI 执行 |
| docs/development/open-risks.md | 25957 | 24214 | 保留 | 风险证据和接受判断无法由编译器替代 |
| docs/release-checklist.md | 4126 | 5265 | 混合 | CI 已执行的步骤可删除，发布人工结论保留 |
| docs/troubleshooting.md | 30477 | 33176 | 保留 | 用户症状、恢复路径和诊断判断 |
| docs/使用指南.md | 42860 | 46679 | 保留 | 用户操作说明 |
| scripts/vm-acceptance/README.md | 5580 | 7684 | 保留 | 真实机器验收步骤与人工证据 |

## claim 分类与执行映射

### AGENTS.md

| claim group | 分类 | 执行位置 | 处理 |
| --- | --- | --- | --- |
| 项目职责、目标框架、依赖方向、x64-only | 删除 + 转换 | .csproj、GameOptimizer.slnx、FrozenDependencyDirectionTests | 根文件只链接测试 |
| “先读哪些文件、如何缩小改动、如何报告假设” | 保留 | 人类工作判断 | 保留为 Working loop |
| Core / Windows / App / Worker 边界 | 转换 | Architecture.Tests 的 IL 和项目引用断言 | 详细段落删除 |
| IFEO、电源计划、WMI、ACL、亲和性、配置门禁 | 转换 | Core/Windows/Worker 测试与结构化结果类型 | 根文件删除重复语义，分域文档保留简短外部语义 |
| 启动迁移顺序、单实例、跨进程锁、原子写 | 转换 | 启动维护测试、锁测试、耐久文件测试、脚本门禁 | 根文件删除逐项说明 |
| 安装器、卸载器、Cross、快照、场景档、更新检查 | 混合 | 产品测试和 VM 矩阵承担机械部分，人工文档承担外部步骤 | 根文件删除实现清单 |
| WinUI/XAML 命名空间和 x:Bind 限制 | 转换 | C# 编译器、XamlAccessibilityContractTests、App.Tests | 根文件删除红线列表 |
| UI busy、异常、可观测性 | 混合 | UiBusyTrackerTests、ViewModel 测试、日志结果类型 | 根文件只保留复用现有门的判断 |
| 仓库布局、命令清单、文档地图 | 删除 | git、slnx、scripts、docs/README.md | 根文件删除 |

### 架构与规格文档

| 文档/段落 | 分类 | 处理 |
| --- | --- | --- |
| architecture.md 的项目职责表、导航摘要和逐符号入口清单 | 摘要保留 + 转换 | 项目职责与导航保留短摘要；精确行为由项目文件、XAML、代码图谱和测试承担。已删除逐符号清单，并将页面行为细节归回 README 与分域文档 |
| architecture.md 的交互启动、Worker 回调和跨层流程 | 保留 | 这些是跨多个程序集和 Windows 对象的执行顺序，单个类型不能完整表达 |
| architecture.md 的 Core 设计原则 | 混合 | 接口和结果类型由源码承担，跨用例取舍保留短摘要 |
| system-integration.md 的稳定名称、命令和对象所有权 | 混合 | KnownIdentifiers、Worker.Tests、Windows.Tests 约束机械部分，保留系统对象的操作语义 |
| system-integration.md 的 WMI/IFEO/电源计划/卸载失败叙述 | 混合 | 结构化结果和测试负责可执行部分，外部系统的恢复取舍和人工处理保留 |
| data-and-migrations.md 的 JSON schema、备份、ACL、快照 | 混合 | codec、模型、存储测试负责格式和写入，迁移来源优先级与恢复选择保留 |
| testing-and-vm-acceptance.md 的 CI 命令、项目清单、类别派生 | 转换 | scripts/test-projects.ps1、quality.yml、coverage.yml 是单一执行来源。已删除重复命令块 |
| testing-and-vm-acceptance.md 的 VM 验收矩阵与人工证据要求 | 保留 | 真实机器状态、UAC、视觉和安装器结果不能由确定性测试替代 |
| DESIGN.md 的 agent prompt | 删除 | 与设计规则和测试重复，已删除 |
| dev-spec.md 的测试计数 | 保留 | 作为人工参考基线；check-doc-links.ps1 核对套件与 GameOptimizer.slnx 一致且计数单元格为非负整数，不核对实测总数或表格合计 |
| release-checklist.md 的 CI 通过条件 | 转换 | 工作流已经执行，清单保留需要人工确认的发布结论 |

## 可执行改动

- `scripts/check-agent-text.ps1` 扫描已跟踪及未跟踪未忽略的 Markdown / rule 文件，实时打印当前 bytes 和近似 tokens（信息展示，不对账本报告字节列），拒绝未知 agent 规则文件，拒绝 `AGENTS.md` 超过 4096 bytes，并拒绝未登记的标题。
- Architecture.Tests 新增解决方案仅有 x64 平台、每个项目映射 x64，以及四个产品项目目标框架的断言。
- `quality.yml` 和 `build-release.yml` 均已运行 `check-agent-text.ps1`，防止根指令重新膨胀或出现未审计规则文件。
- docs/architecture.md 不再维护逐符号源码目录。需要关系、调用方和影响范围时使用代码图谱与测试。

## 上下文预算的实测结果

以下数值是 2026-12-30 审计时点快照（非实时门禁值）。对 agent-facing 维护文档集合（AGENTS、CONTRIBUTING、DESIGN、architecture、system-integration、data-and-migrations、dev-spec、testing、docs/README、release-checklist、open-risks 和 VM README）测得：

| 指标 | 基线 | 当前 | 变化 |
| --- | ---: | ---: | ---: |
| UTF-8 bytes | 304347 | 265539 | -38808 |
| bytes / 4 近似 tokens | 76087 | 66385 | -9702 |

仅 `AGENTS.md` 从 16249 bytes 降到 2264 bytes，释放约 3497 个近似 tokens。architecture.md 的逐符号清单删除释放 29949 bytes，约 7488 个近似 tokens。剩余文本集中在跨进程顺序、外部 Windows 状态、人工验收和产品取舍，这些内容不能由一个 C# 类型或单个测试完整替代。

脚本每次 CI 运行都会重算并打印当前各文档字节数（信息展示），但只有 `AGENTS.md` 超过 4096 bytes、`AGENTS.md` 出现白名单外标题或出现新的未登记 agent 规则文件时质量门禁才失败。这给出了一个可重复的经验标准：能被执行检查承担的文本不占用根上下文，只有人类判断和外部证据要求进入根合同；具体 Markdown 字节数变化不再触发循环台账同步。

最后核对：2026-12-31。
