# Contributing to GameOptimizer

感谢参与 GameOptimizer。本文档描述当前仓库的开发、测试、提交和评审约定。

## 项目边界

产品为 Windows 桌面工具（.NET 10 + WinUI 3 unpackaged + C#），按分层组织：

- `src/GameOptimizer.App` — WinUI 界面（MVVM、DI 组合根）；只经 Core 接口访问系统
- `src/GameOptimizer.Core` — 领域模型、用例、接口、日志；不依赖 WinUI / WMI / 注册表
- `src/GameOptimizer.Windows` — 注册表 / WMI / 电源计划 / 进程 / 文件系统适配器
- `src/GameOptimizer.Worker` — 无界面内部命令入口（WMI 回调 + 维护命令）
- `src/Installer` — NSIS 安装脚本（唯一分发形式）

依赖方向必须保持单向：`App / Worker → Core + Windows`，`Windows 实现 Core 接口`。

## 开发环境

- Windows 10/11 x64
- .NET SDK 10.0.400（`global.json` 固定，`dotnet --version` 应输出 `10.0.400`）
- 打包安装包需 NSIS（`makensis.exe` 在 PATH 或 `D:\NSIS\`，见 `scripts/build-winui.ps1`）
- 建议在具备虚拟化的环境准备隔离 VM 做破坏性系统验收（WMI / IFEO / 电源计划）

## 获取、构建与测试

```powershell
git clone https://github.com/vdavidyang/GameOptimizer.git
cd GameOptimizer

dotnet build GameOptimizer.slnx -c Release        # 必须零警告零错误
dotnet test  GameOptimizer.slnx -c Release        # Core + Windows 测试
pwsh scripts/build-winui.ps1                     # build + test + publish + NSIS 全链路
pwsh scripts/check-repo-hygiene.ps1              # 仓库卫生门禁
```

## Golden 与集成测试

- `tests/GameOptimizer.Core.Tests` 为纯 .NET 单元测试，任何机器可运行，是提交门禁的主体。
- `tests/GameOptimizer.Windows.Tests` 中只读的解析/文件系统测试默认运行；触碰真实 WMI / 注册表 / `powercfg` 的集成测试仅在设置 `GAMEOPTIMIZER_ITEST=1` 时执行，须在隔离 VM 上进行。
- 不涉及 COM 的改动在提交说明中写"目标机 COM 结果：不适用"及原因；涉及 COM（快捷方式）的改动需单独记录目标机结果。

## 修改流程

每项变更按以下顺序执行：

1. 从 `main` 拉出短生命周期分支（命名见下文）
2. 实现改动并补充/更新测试；系统级行为改动先在隔离 VM 验证
3. 在最终代码状态上跑一次 `dotnet build` + `dotnet test`（Release，零警告零错误）
4. 同步文档（`README.md`、`docs/使用指南.md`、`AGENTS.md`）与 `CHANGELOG.md`
5. 按 Conventional Commits 提交（内容使用英文），完成后合并回 `main` 并删除分支

## 文档与待办

- `README.md`：面向用户的产品说明与构建指引
- `docs/使用指南.md`：面向用户的使用教程
- `AGENTS.md`：面向 AI/新维护者的架构地图与踩坑约束（改动破坏性系统行为时必须更新）
- `docs/refactor-*.md`：重构执行计划与各阶段报告（历史记录，P0~P6）
- `CHANGELOG.md`：Keep a Changelog 格式，新条目写入 `[Unreleased]`

## Branch 规范

分支名使用清晰的短前缀，e.g.:

```text
feature/parser-json-boundary
feature/visio-sync
fix/ea-diagram-delete
docs/follow-up-spec
```

常见分支命名:

|  类型   |        示例        |
| :-----: | :----------------: |
| 新功能  | feature/user-login |
| Bug修复 |      fix/crash     |
|  文档   |     docs/readme    |
|  重构   | refactor/database  |

## Commit 规范

- 使用 Conventional Commits:

Commit 消息格式:`<type>(<scope>): <subject>`
e.g.:

```text
feat(scope): add capability
fix(scope): correct stable id mapping
refactor(scope): move parser boundary
test(scope): add backend contract test
docs(scope): update execution specification
chore(scope): clean build artifacts
```

常用类型:

|   类型   |   含义    |
| :------: | :-------: |
|   feat   |  新功能   |
|   fix    |  Bug修复  |
|   docs   |   文档    |
|  style   | 格式调整  |
| refactor |   重构    |
|   perf   | 性能优化  |
|   test   |   测试    |
|  chore   | 构建/工具 |

- 保持 Commit 小而清晰,一个 Commit 做一件任务或事情,且 Commit 内容使用英文

- 建议每个阶段独立提交（例如"配置迁移 / 系统操作迁移 / 删除旧入口"分开），避免把不相关的重构、行为修复与目录删除混在一个不可回滚的提交中

- 提交前检查

  - 一次 `dotnet build GameOptimizer.slnx -c Release` 与 `dotnet test GameOptimizer.slnx -c Release` 在待提交的代码状态上通过（构建零警告零错误）；代码未变化时不必为提交重复运行

  - 触及 WMI / 注册表 / 电源计划的改动：隔离 VM 验收结果单独记录（未做时如实说明"留待隔离 VM"及原因）

  - 没有意外的 `bin/`、`obj/`、`artifacts/`、`temp/` 或临时日志（`pwsh scripts/check-repo-hygiene.ps1` 校验）

  - 文档和 CHANGELOG 已同步

  - 推荐流程:

```
git status

git diff

git add .

git commit

git push
```

## Pull Request 规范

- 已说明变更范围和对应执行阶段
- 已补充或更新测试
- 已在最终代码状态上跑过一次 `dotnet build` + `dotnet test`，失败与 flaky 处理如实记录
- 未违反分层边界（Core 不引用 WinUI/WMI/注册表；界面不直接触碰系统 API）
- 系统对象所有权语义（WMI 三要素与精确名称、IFEO 快照/精确恢复、电源计划原方案恢复）未被破坏
- 文档与 CHANGELOG 已更新

## Development Workflow

基于 `main` 的短生命周期分支：feature / fix / docs / refactor 分支从
`main` 拉出，完成后合回 `main`（分支命名见上文，提交信息使用 Conventional Commits）。

## Version Specification

Use `Semantic Versioning`

格式:

```
MAJOR.MINOR.PATCH
```

含义:

|  部分  |   意义   |
| :----: | :------: |
| MAJOR  |  大版本  |
| MINOR  | 新增功能 |
| PATCH  | Bug修复  |
