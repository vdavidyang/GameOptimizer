# 发布检查单

> 状态：现行发布规范；每次 Release 的实际结论记录在对应发布说明中。

> 逐项核对后发布（推 `v*` tag 触发 [`build-release.yml`](../.github/workflows/build-release.yml)）。
> 每次发布的实际结论记录在对应 Release 说明或发布记录中，不回写本文。

> 发布工作流同时上传 `artifacts/release-evidence/release-evidence.json` 与
> `release-evidence.md`。六类证据的状态只能是 `passed`、`skipped`、`not-run` 或 `blocked`；
> JSON 作为机器依据，Markdown 用于人工核对。`skipped` / `not-run` 不计入通过数。`uiSmoke` 取 `needs.ui-smoke` job 的真实结论（运行成功记 `passed`、选择器判定跳过记 `skipped`）；`deterministic` 解析 TRX XML（`outcome=Completed`、`failed=0`、`total>0` 且全部预期套件的 `<label>-tests.trx` 齐全才记 `passed`，不全记 `not-run`，显式失败记 `blocked`）；`remoteWorkflow` 来自 GitHub Actions 运行环境（无环境记 `not-run`）。

## 1. CI 结果核对

- [ ] 核对本次 tag 的发布证据和工作流运行。确定性门禁须成功；跳过或未运行的证据须带有实际原因。

## 2. UI 冒烟结论

- [ ] 记录该 tag 的 UI 冒烟结论和运行证据。跳过时核对选择器结论；环境不可用时写明原因和自上次成功冒烟以来的 UI 变更情况。
- [ ] 冒烟失败或 UI 行为变更仍未验证时，不发布。

## 3. 风险台账 S1 门禁

- [ ] 阅读 [开放风险登记表](development/open-risks.md) 和本次 release evidence，逐项判断开放 S1 的发布理由是否成立。检查器会校验 waiver 文件结构并把获准理由附入 Release notes。

## 4. 系统行为变更验收（VM 矩阵）

- [ ] 本轮涉及 WMI / IFEO / 电源计划 / 卸载清理 / ACL 的变更已按
      [测试与 VM 验收](testing-and-vm-acceptance.md) 矩阵记录验收结果；未执行的逐条如实注明原因。

## 5. 发布链（CI 机控，人工核对产物）

- [ ] 签名产物有效时发布为正式 Release；未签名产物带 prerelease 标记和生成的说明。SHA256 清单只用于完整性核对，不能证明发布来源。
- [ ] 人工核对 Setup、SHA256 清单、App / Worker SBOM 与 release evidence 均已上传且对应同一版本。
- [ ] 将 [CHANGELOG.md](../CHANGELOG.md) 的 `[Unreleased]` 条目整理到新版本小节。

- [ ] 同一发布 tag 的 Worker 通过 `scripts/verify-worker-readytorun.ps1`；记录 R2R 产物体积、版本与新进程启动样本。正式远端证据未具备前，开放风险 58 保持待验证。
