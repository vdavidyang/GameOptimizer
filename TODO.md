# TODO

本文件记录已确认、但尚未执行的维护项；条目完成或转为长期风险后删除，并在提交说明中引用。产品行为风险不在此登记（见[开放风险登记表](docs/development/open-risks.md)）。

> 最后核对：2026-11-20（文档审计后遗留三项优化，均因需要发布决策或大范围内容迁移而未随当次提交执行）。

## 文档维护

- [ ] **合并 CHANGELOG `[Unreleased]` 的重复小节**：`[Unreleased]` 下 `Changed` / `Fixed` / `Added` 因多次收口而重复出现，发布切版时按 Keep a Changelog 合并为每版本单一小节。属发布决策，日常改动只追加，不重排历史条目。
- [ ] **拆分超长表格**：`docs/development/open-risks.md` 与 `docs/development/test-baseline-history.md` 的表格列数 / 行宽过大（单行可达数 KB），按主题拆分并保留原有锚点；属大范围内容迁移，需单独提交。
- [ ] **重排 `AGENTS.md` 的超长约束行**：6 条超过 2000 字符的冻结约束段落按子项分行；纯格式调整、diff 大，需独立提交，且不得改动任何约束语义。
