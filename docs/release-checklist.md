# 发布检查单

> 状态：现行发布规范；每次 Release 的实际结论记录在对应发布说明中。

> 逐项核对后发布（推 `v*` tag 触发 [`build-release.yml`](../.github/workflows/build-release.yml)）。
> 每次发布的实际结论记录在对应 Release 说明或发布记录中，不回写本文。

> 发布工作流同时上传 `artifacts/release-evidence/release-evidence.json` 与
> `release-evidence.md`。六类证据的状态只能是 `passed`、`skipped`、`not-run` 或 `blocked`；
> JSON 作为机器依据，Markdown 用于人工核对。`skipped` / `not-run` 不计入通过数。`uiSmoke` 取 `needs.ui-smoke` job 的真实结论（运行成功记 `passed`、选择器判定跳过记 `skipped`）；`deterministic` 解析 TRX XML（`outcome=Completed`、`failed=0`、`total>0` 且全部预期套件的 `<label>-tests.trx` 齐全才记 `passed`，不全记 `not-run`，显式失败记 `blocked`）；`remoteWorkflow` 来自 GitHub Actions 运行环境（无环境记 `not-run`）。

## 1. 确定性门禁（CI 机控，人工核对结论）

- [ ] `dotnet build GameOptimizer.slnx -c Release -p:Platform=x64`（CI 为 `-warnaserror`）0 警告 0 错误。
- [ ] 五套确定性测试全绿（Core / Architecture / App / Windows / Worker；`GAMEOPTIMIZER_ITEST=1` 集成组按声明执行或如实注明跳过）。
- [ ] `pwsh scripts/check-repo-hygiene.ps1`、`pwsh scripts/check-doc-links.ps1` 与 `pwsh scripts/check-agent-text.ps1` 均通过（前两项与 agent 文本检查在 CI 也有对应门禁）。
- [ ] `pwsh scripts/coverage.ps1` 在本地或独立的 `coverage.yml` 工作流中通过并生成当前运行的覆盖率摘要（App 分母排除生成代码；该脚本对照 `scripts/coverage-baseline.json` 做回退门禁，`coverage.yml` 在所有 push main / PR（含文档变更，无 workflow 级 `paths-ignore`，保证必需检查状态始终产生）与手动触发时运行，不在 `build-release.yml` 内执行）。

## 2. UI 冒烟结论

- [ ] **结论 = 已通过 / 未运行（如实说明原因）**，二者必居其一，不允许留空：
      - **已通过**：`scripts/ui-smoke.ps1` 最近一次运行（本地交互会话、`ui-smoke.yml` 周期 / 手动触发、
        或 `build-release.yml` 的 `ui-smoke` job）在该发布 tag 对应代码上通过；给出运行时间与 report.json 摘要。
      - **未运行（skipped）**：`build-release.yml` 的 `ui-smoke` job 中，影响范围选择器步骤始终运行并输出确定的布尔值 `smoke`；仅当非手动事件（`push` / `tag`）且选择器判定“自上一发布 tag 起 UI 面无变更”时冒烟执行步骤因 `if: steps.ui_changes.outputs.smoke != 'false'` 为假而跳过（触发面包括产品 `src/`、`tests/GameOptimizer.App.Tests` / `GameOptimizer.UiSmoke`、`.github/actions/`、根共享 props / targets / `global.json` / `NuGet.Config` / `slnx` 及冒烟脚本和工作流；手动 `workflow_dispatch` 即使指向 tag 或重打 tag 也一律 `smoke=true`），下游 `build` job 接受 `success` 或 `skipped` 并在发布证据中记为 `skipped`；或运行环境不可用（此时**必须**注明原因，且自上次通过的冒烟以来不允许有 UI 行为变更记录）。
- [ ] 冒烟失败（或未运行且存在 UI 行为变更）时：不发布，先修复 / 补跑。

## 3. 风险台账 S1 门禁

- [ ] 发布工作流检查 [开放风险登记表](development/open-risks.md)。存在开放 S1 时，
      `docs/release-waivers/<版本>.md` 必须包含与发布版本完全匹配的 `# Release risk waivers for <版本>` 标题，并为每个开放 S1 条目各有一个 `## Risk <id>` 小节和非空 `Reason:` 行。检查器将理由附到自动生成的 Release notes。
      缺少任一条目、理由为空、重复 `Risk` 小节或列出非开放 S1 的编号时，`scripts/check-release-risk-gate.ps1` 会让发布构建在开始打包前失败。
- [ ] 没有开放 S1 时，Release notes 中记录门禁结果为无开放 S1 风险。

豁免文件格式如下，编号须与开放风险表中的 S1 条目一致：

```markdown
# Release risk waivers for 1.2.3

## Risk 3
Reason: 说明本版本发布该风险的具体理由。
```

## 4. 系统行为变更验收（VM 矩阵）

- [ ] 本轮涉及 WMI / IFEO / 电源计划 / 卸载清理 / ACL 的变更已按
      [测试与 VM 验收](testing-and-vm-acceptance.md) 矩阵记录验收结果；未执行的逐条如实注明原因。

## 5. 发布链（CI 机控，人工核对产物）

- [ ] 版本与 stdout 契约：`verify-release-version.ps1` 通过（App / Worker / 安装器版本资源与 `Worker --version` 匹配；`status --json` 向 stdout 输出单个合法信封，结构化状态与结局代码一致，stderr 不混入输出）。
- [ ] 签名结论 = **已签名**（`Get-AuthenticodeSignature` 对 App / Worker / Uninstall.exe /
      Setup.exe 逐项 Valid 且带时间戳，GitHub Release `prerelease: false`）/ **未签名**（`SIGNING_CERT_PFX` secrets 未配置，
      GitHub Release **强制 `prerelease: true`**），二者必居其一。未签名时流水线必须核对：Release 带 `prerelease` 标记；
      Release 正文含 `check-release-risk-gate.ps1` 写入的中文《未签名构建说明》段落（说明仅供人工核对验证的 prerelease、
      不提供应用内自动更新——`GitHubReleaseFeed` 跳过 prerelease 且安装器强制验签、手动安装需自行核对 `SHA256SUMS.txt`
      且理解哈希不能替代签名来源认证）；确认应用内“下载并安装”不会向任何旧版本客户端推送该 Release。
- [ ] 产物齐备：`GameOptimizer-<version>-Setup.exe` + `SHA256SUMS.txt` + CycloneDX SBOM
      （App / Worker 各一份，签名后生成——`GameOptimizer-<version>-{app,worker}-sbom.json`）已随
      Release 上传；SBOM 组件构成与发布版本一致。
- [ ] [CHANGELOG.md](../CHANGELOG.md) 的 `[Unreleased]` 条目已手工并入新建的 `[<版本>]` 版本小节（自动化门禁只检查 `[Unreleased]` 标题唯一与内部 `###` 小节不重复，不代替人工搬运条目；搬运后在 `[Unreleased]` 下保留空的小节结构或按现有 Keep a Changelog 格式整理）。

- [ ] 同一发布 tag 的 Worker 通过 `scripts/verify-worker-readytorun.ps1`；记录 R2R 产物体积、版本与新进程启动样本。正式远端证据未具备前，开放风险 58 保持待验证。
