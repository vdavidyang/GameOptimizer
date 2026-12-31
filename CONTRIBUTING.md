# 参与 GameOptimizer

感谢参与 GameOptimizer。本文档说明如何准备环境、定位改动、运行验证、提交变更和更新文档。产品边界见 [README.md](README.md)，冻结工程规则见 [AGENTS.md](AGENTS.md)，文档导航见 [docs/README.md](docs/README.md)。

## 项目边界

项目分层、入口和依赖方向以 [架构总览](docs/architecture.md)、`GameOptimizer.slnx` 和各项目文件为准。`GameOptimizer.Architecture.Tests` 会阻止新的反向依赖，本文不复制项目职责表。

## 开发环境

- Windows 10/11 x64
- .NET SDK 10.0.400（由 global.json 约束最低版本，`rollForward` 为 `latestFeature`，允许更高的 10.0.x feature band）
- PowerShell
- NSIS 只在打包安装器时需要
- 涉及 WMI、IFEO、电源计划、安装和卸载的改动，准备一台可回滚的隔离 VM

## 获取代码和基本验证

```powershell
git clone https://github.com/vdavidyang/GameOptimizer.git
cd GameOptimizer

dotnet build GameOptimizer.slnx -c Release --nologo -p:Platform=x64
dotnet test GameOptimizer.slnx -c Release --nologo -p:Platform=x64
pwsh scripts/check-repo-hygiene.ps1
pwsh scripts/check-doc-links.ps1
pwsh scripts/check-agent-text.ps1
```

本地构建可以显示警告，CI 的代码变更构建与发布构建会使用 `-warnaserror`。Release 构建和测试必须使用 x64 平台，避免产生未被仓库卫生门禁接受的 platform-less 输出目录。

## 测试套件

测试项目清单和类别由 scripts/test-projects.ps1 从 GameOptimizer.slnx 派生。确定性测试使用 Release x64，真实系统测试由 `GAMEOPTIMIZER_ITEST=1` 门控，UI 冒烟经 `scripts/ui-smoke.ps1` 单独运行。聚焦迭代时直接传入目标项目路径，收尾运行解决方案测试与仓库门禁。

## 修改流程

1. 先判断改动属于 Core 用例、Windows 适配器、Worker 命令、App UI、安装器还是脚本。
2. 使用代码知识图谱或源码阅读确认调用方、依赖方和对应测试。
3. 阅读相应的分域文档。WMI、IFEO、电源计划、进程组和卸载行为先读 [Windows 系统集成](docs/system-integration.md)。配置、快照、备份和迁移先读 [数据与迁移](docs/data-and-migrations.md)。UI 改动先读 [DESIGN.md](DESIGN.md)。
4. 复用已有接口、结果类型、写入单元、忙碌门和文本辅助，不为单次需求创建第二套语义。
5. 实现后运行最小聚焦测试。收尾时在最终代码状态上运行一次 Release 构建和确定性测试。
6. 同步用户文档、工程文档和 CHANGELOG。涉及系统行为时记录隔离 VM 验收结果，未运行时说明原因。
7. 检查仓库卫生、文档链接和 git diff，再提交。

## 不能绕过的设计规则

能由编译器、测试或脚本检查的约束不在本文重复。依赖方向由 Architecture.Tests 检查，仓库卫生、Markdown 和 agent 文本预算分别由 scripts/check-repo-hygiene.ps1、scripts/check-doc-links.ps1 和 scripts/check-agent-text.ps1 检查。WMI、IFEO、电源计划、配置、迁移和卸载的系统语义见对应分域文档，新增行为必须复用已有 Core 用例和结果类型。

## UI 改动

UI 视觉和交互取舍以 DESIGN.md 为准。交互语义变更更新 App.Tests，具备交互提升会话时运行 pwsh scripts/ui-smoke.ps1 并记录结果。页面系统操作必须经过现有 ViewModel、Core 用例和共享忙碌门。

## 文档和 CHANGELOG

`README.md` 和 `docs/使用指南.md`、`docs/troubleshooting.md` 面向用户；`architecture.md`、`system-integration.md`、`data-and-migrations.md` 和 `testing-and-vm-acceptance.md` 分别维护对应分域的工程事实；`dev-spec.md` 只维护测试参考基线（套件清单对齐 `slnx`）与事实来源归属；覆盖率基线数值只在 `scripts/coverage-baseline.json` 维护。新增长期文档登记到 `docs/README.md`（有明确机器核对归属时同步登记到 `dev-spec.md` 的事实来源表）。行为变更在 `CHANGELOG.md` 的 `Unreleased` 小节记录。

## 分支和提交

仓库由单一维护者维护时可以直接提交 `main`。需要隔离实验、风险较高或准备外部审查的改动使用短生命周期分支，完成后合并回 `main`（使用 `--ff-only` 保持线性单线历史）并删除开发分支。分支名应说明目的，例如：

```text
feature/game-discovery
fix/wmi-restore
docs/readme-refresh
refactor/core-settings
```

提交信息使用英文 Conventional Commits：

```text
feat(core): add game affinity refresher
fix(windows): restore IFEO value kinds exactly
refactor(app): split the composition root
test(worker): cover JSON CLI failures
docs(readme): describe the recovery center
chore(ci): pin the release action
```

常用类型包括 feat、fix、docs、refactor、perf、test、build、ci 和 chore。一次提交只表达一个可审查主题，避免把无关格式化或删除混入行为变更。

## Pull Request 检查清单

提交 PR 前确认：

- [ ] 描述了改动范围、动机和用户可见结果。
- [ ] 更新了相关测试，或说明为什么该改动不需要测试。
- [ ] 最终代码状态的 Release 构建和确定性测试通过。
- [ ] 代码或测试变更已生成并检查覆盖率摘要。
- [ ] 系统行为变更已记录隔离 VM 验收结果，或说明尚未运行及原因。
- [ ] UI 变更已运行 App.Tests，并在可用时运行 UI smoke。
- [ ] 没有违反 Core、Windows、App 和 Worker 的依赖方向。
- [ ] 没有破坏 WMI 三要素事务、IFEO 精确恢复、电源计划所有权或配置写入门禁。
- [ ] README、用户指南、分域文档、DESIGN 和 CHANGELOG 已按影响范围更新。
- [ ] `scripts/check-repo-hygiene.ps1`、`scripts/check-doc-links.ps1` 和 `scripts/check-agent-text.ps1` 通过。

## 版本和发布

项目使用 Semantic Versioning，版本格式为 MAJOR.MINOR.PATCH。发布版本只通过 scripts/resolve-release-version.ps1 解析，接受 X.Y.Z 或带 v 前缀的版本。解析后的版本贯穿 App、Worker、安装器、关于页和发布校验。

发布前运行：

```powershell
pwsh scripts/build-winui.ps1
```

脚本会构建、测试、发布自包含 win-x64 App 和 Worker、生成安装清单、编译 NSIS 安装器、检查版本资源、验证 Worker JSON CLI，并生成 SHA256SUMS.txt。正式发布的签名和发布证据见 [发布检查单](docs/release-checklist.md)。

## 安全问题

不要在公开 Issue 中粘贴凭据、完整日志、机器路径或未修复漏洞的利用细节。请先阅读 [SECURITY.md](SECURITY.md) 的披露渠道和支持版本范围。

## 参考规范

本仓库的结构参考以下公开规范和案例：

- [.NET Runtime contributing guide](https://github.com/dotnet/runtime/blob/main/CONTRIBUTING.md)
- [Microsoft PowerToys README](https://github.com/microsoft/PowerToys/blob/main/README.md)
- [Microsoft PowerToys contributing guide](https://github.com/microsoft/PowerToys/blob/main/CONTRIBUTING.md)
- [GitHub README guidance](https://docs.github.com/en/repositories/managing-your-repositorys-settings-and-features/customizing-your-repository/about-readmes)
- [GitHub contributor guidelines](https://docs.github.com/en/communities/setting-up-your-project-for-healthy-contributions/setting-guidelines-for-repository-contributors)
- [GitHub community health files](https://docs.github.com/en/communities/setting-up-your-project-for-healthy-contributions/creating-a-default-community-health-file)
- [Keep a Changelog 1.1.0](https://keepachangelog.com/en/1.1.0/)
- [Semantic Versioning 2.0.0](https://semver.org/spec/v2.0.0.html)
- [Conventional Commits 1.0.0](https://www.conventionalcommits.org/en/v1.0.0/)

新增规范时保持 README、贡献指南、设计规范、变更日志和 docs/ 分域文档的职责边界。
