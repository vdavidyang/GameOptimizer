# Contributing to diagram-cli

感谢参与 GameOptimizer。本文档描述当前仓库的开发、测试、提交和评审约定。

## 项目边界



## 开发环境



## 获取、构建与测试



## Golden 与集成测试



## 修改流程

每项变更按以下顺序执行：



## 文档与待办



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

- 建议每个阶段独立提交,避免把 Parser 迁移、Backend 重构、行为修复和目录删除混在一个不可回滚的提交中

- 提交前检查

  - 一次 `scripts/run-tests.ps1`（默认 Release）在待提交的代码状态上通过——这次运行同时覆盖"构建无警告"与确定性测试；代码未变化时不必为提交重复运行

  - 目标机 COM 结果单独记录（仅 COM 相关改动需要；COM-free 改动写"不适用"及原因）

  - 没有意外的 `bin/`、`obj/`、VSDX、EA Repository 或临时日志

  - 文档和 CHANGELOG 已同步

  - 文档链接检查通过（`pwsh -NoProfile -File scripts/check-doc-links.ps1`，CI 门禁同步执行）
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
- 已在最终代码状态上跑过一次门禁（`scripts/run-tests.ps1`），失败与 flaky 处理如实记录
- Golden 变更已人工审查
- 没有违反 IR / Core / COM 边界
- Stable ID、删除保护和诊断行为已验证
- 文档、待办和 CHANGELOG 已更新

## Development Workflow

基于 `main` 的短生命周期分支：feature / fix / docs / refactor 分支从
`main` 拉出，完成后合回 `main`（分支命名见上文，提交信息使用
Conventional Commits）。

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
