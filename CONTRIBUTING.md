# 参与 GameOptimizer

感谢参与 GameOptimizer。本文档说明如何准备环境、定位改动、运行验证、提交变更和更新文档。产品边界见 [README.md](README.md)，冻结工程规则见 [AGENTS.md](AGENTS.md)，文档导航见 [docs/README.md](docs/README.md)。

## 项目边界

GameOptimizer 是 .NET 10、WinUI 3、C# 编写的 Windows 10/11 x64 工具。项目使用以下分层：

| 项目 | 责任 |
| --- | --- |
| src/GameOptimizer.Core | 领域模型、配置格式、校验、用例、状态结果和接口。不得引用 WinUI、WMI、注册表、PowerShell 或其他 Windows API。 |
| src/GameOptimizer.Windows | Core 接口的 Windows 实现，包括 WMI、IFEO、进程、处理器组、电源计划、ACL、文件、更新和安装相关适配器。 |
| src/GameOptimizer.App | WinUI 3 组合根、页面、ViewModel 和对话框。系统操作必须经过 Core 接口。 |
| src/GameOptimizer.Worker | WMI 回调、维护命令、快照命令、JSON CLI 和一次性 Broker 入口。Worker 没有用户界面。 |
| src/Installer | NSIS 安装和卸载脚本。 |

依赖方向固定为 App/Worker → Core + Windows，Windows → Core。Architecture.Tests 会阻止新的反向依赖。

## 开发环境

- Windows 10/11 x64
- .NET SDK 10.0.400，版本由 global.json 固定，允许同一 feature band 的兼容补丁版本
- PowerShell
- NSIS 只在打包安装器时需要
- 涉及 WMI、IFEO、电源计划、安装和卸载的改动，准备一台可回滚的隔离 VM

## 获取代码和基本验证

    git clone https://github.com/vdavidyang/GameOptimizer.git
    cd GameOptimizer

    dotnet build GameOptimizer.slnx -c Release --nologo -p:Platform=x64
    dotnet test GameOptimizer.slnx -c Release --nologo -p:Platform=x64
    pwsh scripts/check-repo-hygiene.ps1
    pwsh scripts/check-doc-links.ps1

本地构建可以显示警告，CI 的代码变更构建会使用 warnaserror。Release 构建和测试必须使用 x64 平台，避免产生未被仓库卫生门禁接受的 platform-less 输出目录。

## 测试套件

| 项目 | 覆盖范围 | 环境 |
| --- | --- | --- |
| GameOptimizer.Core.Tests | 配置、领域语义、用例编排、结果和文件行为 | 纯 .NET，默认运行 |
| GameOptimizer.Architecture.Tests | IL 和工程引用依赖方向 | 默认运行，独立于产品覆盖率 |
| GameOptimizer.App.Tests | ViewModel 交互、忙碌门、状态回填和文本合同 | 不实例化真实 XAML，不访问系统 |
| GameOptimizer.Windows.Tests | Windows 适配器、解析、文件系统和受控系统集成 | 真实系统测试由 GAMEOPTIMIZER_ITEST=1 开启 |
| GameOptimizer.Worker.Tests | CommandRouter、退出码、JSON CLI 和回调分支 | 使用假用例，不改系统 |
| GameOptimizer.UiSmoke | 真实 WinUI 窗口、导航、缩放、主题和 UI Automation | 独立于 GameOptimizer.slnx，需要无人操作的提升会话 |

聚焦迭代时可以运行单个项目：

    dotnet test tests/GameOptimizer.Core.Tests/GameOptimizer.Core.Tests.csproj -c Release --nologo -p:Platform=x64
    dotnet test tests/GameOptimizer.Windows.Tests/GameOptimizer.Windows.Tests.csproj -c Release --nologo -p:Platform=x64
    dotnet test tests/GameOptimizer.App.Tests/GameOptimizer.App.Tests.csproj -c Release --nologo -p:Platform=x64
    dotnet test tests/GameOptimizer.Worker.Tests/GameOptimizer.Worker.Tests.csproj -c Release --nologo -p:Platform=x64
    dotnet test tests/GameOptimizer.Architecture.Tests/GameOptimizer.Architecture.Tests.csproj -c Release --nologo -p:Platform=x64

测试或产品代码变更时，运行一次覆盖率摘要：

    pwsh scripts/coverage.ps1

覆盖率结果写入 artifacts/coverage。确定性测试、覆盖率和隔离 VM 的职责统一记录在 [测试与 VM 验收](docs/testing-and-vm-acceptance.md)。

## 修改流程

1. 先判断改动属于 Core 用例、Windows 适配器、Worker 命令、App UI、安装器还是脚本。
2. 使用代码知识图谱或源码阅读确认调用方、依赖方和对应测试。
3. 阅读相应的分域文档。WMI、IFEO、电源计划、进程组和卸载行为先读 [Windows 系统集成](docs/system-integration.md)。配置、快照、备份和迁移先读 [数据与迁移](docs/data-and-migrations.md)。UI 改动先读 [DESIGN.md](DESIGN.md)。
4. 复用已有接口、结果类型、写入单元、忙碌门和文本辅助，不为单次需求创建第二套语义。
5. 实现后运行最小聚焦测试。收尾时在最终代码状态上运行一次 Release 构建和确定性测试。
6. 同步用户文档、工程文档和 CHANGELOG。涉及系统行为时记录隔离 VM 验收结果，未运行时说明原因。
7. 检查仓库卫生、文档链接和 git diff，再提交。

## 不能绕过的设计规则

- Core 不得引用 Windows 或 UI。ViewModel 和 XAML code-behind 不得访问系统 API。
- WMI 操作必须把 filter、consumer 和 binding 作为一个事务处理。精确名称匹配，禁止子串清理。
- IFEO 只恢复本工具拥有的 CpuPriorityClass 和 IoPriority。外部值要保留。
- 电源计划以固定 GUID 识别，创建失败要补偿，删除要确认当前活动方案可读。
- games.json 的 Corrupt 和 Transient 结局不允许驱动系统写入。显式空数组是合法空配置。
- 设置文件使用同目录锁、唯一临时文件、落盘和原子替换。WMI 使用 Global\GameOptimizer.SystemState。
- 超过 64 个逻辑处理器时不能构造跨处理器组的反作弊掩码。
- Cross 清理必须预览、确认、重验证，不能跟随重解析点。
- Worker 保持无界面、无快捷方式、无交互输入。

详细约束以 [AGENTS.md](AGENTS.md) 和分域文档为准。

## UI 改动

UI 改动需要同时检查：

- 页面仍通过 ViewModel 和 Core 用例访问系统。
- 每个耗时操作都经过 ExclusiveOperationRunner，忙碌拒绝可见。
- 真实状态回填不会触发用户编辑。
- 解释文本在窄窗口、200% 文本缩放、深色主题和高对比度下不裁切。
- 交互语义变更有 App.Tests 覆盖。具备交互提升会话时运行 pwsh scripts/ui-smoke.ps1，并在提交说明中记录是否运行。

## 文档和 CHANGELOG

文档职责如下：

- README.md 面向用户，提供安装、快速开始、命令和常见边界。
- docs/使用指南.md 面向逐步操作。
- docs/architecture.md 维护项目、入口和执行流程。
- docs/system-integration.md 维护 Windows 对象的所有权和失败契约。
- docs/data-and-migrations.md 维护文件格式、ACL、备份、快照和迁移。
- DESIGN.md 维护 WinUI 视觉和交互规则。
- CHANGELOG.md 在 Unreleased 下记录用户可见和工程维护变化。
- docs/dev-spec.md 是测试基线的唯一来源，不要把测试数量复制到其他文档。

新增长期文档时，只在 docs/README.md 增加索引项。

## 分支和提交

仓库由单一维护者维护时可以直接提交 main。需要隔离实验、风险较高或准备外部审查的改动使用短生命周期分支，完成后合并并删除。分支名应说明目的，例如：

    feature/game-discovery
    fix/wmi-restore
    docs/readme-refresh
    refactor/core-settings

提交信息使用英文 Conventional Commits：

    feat(core): add game affinity refresher
    fix(windows): restore IFEO value kinds exactly
    refactor(app): split the composition root
    test(worker): cover JSON CLI failures
    docs(readme): describe the recovery center
    chore(ci): pin the release action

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
- [ ] scripts/check-repo-hygiene.ps1 和 scripts/check-doc-links.ps1 通过。

## 版本和发布

项目使用 Semantic Versioning，版本格式为 MAJOR.MINOR.PATCH。发布版本只通过 scripts/resolve-release-version.ps1 解析，接受 X.Y.Z 或带 v 前缀的版本。解析后的版本贯穿 App、Worker、安装器、关于页和发布校验。

发布前运行：

    pwsh scripts/build-winui.ps1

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
