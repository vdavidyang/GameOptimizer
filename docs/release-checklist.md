# 发布检查单

> 状态：现行发布规范；每次 Release 的实际结论记录在对应发布说明或评审记录中。

> 逐项核对后发布（推 tag 触发 [`build-release.yml`](../.github/workflows/build-release.yml)）。
> 本清单由 TEST-07（2026-11-28）建立并承载"UI 冒烟结论"项，DOC-06（2026-11-28）追加
> "风险台账 S1 门禁"节，REL-03（2026-11-28）在"发布链"节追加 SBOM 与签名结论项。
> 每项结论随发布记录（Release 说明或发布评审记录），不回写本文。

> TEST-09：发布工作流同时上传 `artifacts/release-evidence/release-evidence.json` 与
> `release-evidence.md`。六类证据的状态只能是 `passed`、`skipped`、`not-run` 或 `blocked`；
> 评审以 JSON 为机器依据，Markdown 用于人工核对。`skipped` / `not-run` 不计入通过数。

## 1. 确定性门禁（CI 机控，人工核对结论）

- [ ] `dotnet build GameOptimizer.slnx -c Release -p:Platform=x64`（CI 为 `-warnaserror`）0 警告 0 错误。
- [ ] 五套确定性测试全绿（Core / Architecture / App / Windows / Worker；`GAMEOPTIMIZER_ITEST=1` 集成组按声明执行或如实注明跳过）。
- [ ] `pwsh scripts/check-repo-hygiene.ps1` / `scripts/check-doc-links.ps1` 通过。
- [ ] `pwsh scripts/coverage.ps1` 通过：强制层（Core / Worker / App / Windows）行 + 分支覆盖率不低于基线
      （App 分母排除 XAML / WinRT 源生成器产物，见 [coverage-baseline.json](development/coverage-baseline.json)）。

## 2. UI 冒烟结论（TEST-07）

- [ ] **结论 = 已通过 / 未运行（如实说明原因）**，二者必居其一，不允许留空：
      - **已通过**：`scripts/ui-smoke.ps1` 最近一次运行（本地交互会话、`ui-smoke.yml` 周期 / 手动触发、
        或 `build-release.yml` 的 `ui-smoke` job）在该发布 tag 对应代码上通过；给出运行时间与 report.json 摘要。
      - **未运行**：`build-release.yml` 的 `ui-smoke` job 因"自上一发布 tag 起 UI 面无变更"
        （CI-09：`src/` 全部产品行为、App 测试 / UiSmoke、根共享 props / targets / global.json / NuGet.Config / slnx 及冒烟脚本和工作流均无变化；选择器见 `scripts/detect-ui-changes.ps1`，历史不可达或 diff 失败必须运行）而跳过；或运行环境不可用（此时**必须**注明原因，
        且自上次通过的冒烟以来不允许有 UI 行为变更记录）。
- [ ] 冒烟失败（或未运行且存在 UI 行为变更）时：不发布，先修复 / 补跑。

## 3. 风险台账 S1 门禁（DOC-06）

- [ ] [开放风险登记表](development/open-risks.md) 当前无未闭环的 S1 条目；若存在 S1 条目，
      本发布已在发布评审记录中**显式豁免并留痕**（条目编号 + 豁免理由）。
      S1 未闭环且未豁免时不得打 tag。

## 4. 系统行为变更验收（VM 矩阵）

- [ ] 本轮涉及 WMI / IFEO / 电源计划 / 卸载清理 / ACL 的变更已按
      [测试与 VM 验收](testing-and-vm-acceptance.md) 矩阵记录验收结果；未执行的逐条如实注明原因。

## 5. 发布链（CI 机控，人工核对产物）

- [ ] 版本与 stdout 契约：`verify-release-version.ps1` 通过（App / Worker / 安装器版本资源与 `Worker --version` 匹配；`status --json` 向 stdout 输出单个合法信封，结构化状态与结局代码一致，stderr 不混入输出；REL-01 / REL-05）。
- [ ] 签名结论（REL-03）= **已签名**（`Get-AuthenticodeSignature` 对 App / Worker / Uninstall.exe /
      Setup.exe 逐项 Valid 且带时间戳）/ **未签名**（SIGNING_CERT secrets 未配置，流水线已如实标注
      "接入完成、签名待证书"），二者必居其一；未签名时 Release 说明注明。
- [ ] 产物齐备：`GameOptimizer-<version>-Setup.exe` + `SHA256SUMS.txt` + CycloneDX SBOM
      （App / Worker 各一份，签名后生成——`GameOptimizer-<version>-{app,worker}-sbom.json`）已随
      Release 上传；SBOM 组件构成与发布版本一致（REL-03）。
- [ ] [CHANGELOG.md](../CHANGELOG.md) 的 `[Unreleased]` 条目已并入本版本小节（如有版本小节维护约定）。

- [ ] REL-04：同一发布 tag 的 Worker 通过 `scripts/verify-worker-readytorun.ps1`；记录 R2R 产物体积、版本与新进程启动样本。正式远端证据未具备前，开放风险 58 保持待验证。
