# Changelog

All notable changes to GameOptimizer are recorded here. The format follows [Keep a Changelog 1.1.0](https://keepachangelog.com/en/1.1.0/) and the project uses [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

The Unreleased section describes the current main branch. Release notes and signed artifacts are published separately on [GitHub Releases](https://github.com/vdavidyang/GameOptimizer/releases).

## [Unreleased]

### Added

- Added a committed four-layer line and branch coverage baseline with a tolerance gate in the coverage script.
- Added a release gate for open S1 risks. Versioned waiver reasons are attached to generated Release notes.
- Added an executable agent-text audit with a 4096-byte AGENTS.md budget, Markdown/rule inventory, and CI enforcement.
- Localized App resources with deterministic fallback text, stable Core outcome and reason codes, and versioned Worker JSON envelopes.
- A read-only update check on the About page and an explicit, user-confirmed installer flow that downloads the Setup, checksum list and SBOM only after confirmation, then verifies SHA-256 and Authenticode information before launching the installer.
- Signed rule-package import with preview, schema and version validation, RSA-SHA256 verification, process admission checks, install-root checks and a write-before backup.
- An explicit HybridAware affinity policy using single-group GROUP_AFFINITY facts, P-core intersection for games and E-core masks for anti-cheat processes. Standard behavior remains the default and topology failures carry a structural fallback reason.
- Scenario profiles stored in profiles.json. A profile reuses the games.json codec and the existing subscription and power-plan paths without adding a third system-write semantic.
- A versioned JSON CLI for status, diagnostics, dry-run reconciliation and snapshot verification. stdout contains one JSON envelope and logs stay out of stdout.
- A four-subscription recovery center, diagnostics report, deployment check wizard, health center and compatibility knowledge base.
- A redacted support-package export that combines diagnostics, applicable configuration, log tails and optimization-event tails without network upload.
- Optimization heartbeat summaries, approximate sessions, event details, Markdown/CSV export and read-only runtime verification for running game and anti-cheat processes.
- Configuration backup management, state snapshots, dry-run restore, baseline snapshot protection and a GUI snapshot library that reuses the existing restore path.
- Local game discovery from supported launcher directories and uninstall metadata, with source-level errors, progress and an explicit add confirmation.
- Optional IFEO drift repair, process scheduling hints, game-launch power-plan activation and game-exit power-plan restoration.

### Changed

- Removed repeated page subtitles and toggle descriptions, and placed the one-click optimization action in the automatic optimization header.
- Unified IFEO enable, disable and batch writes in the already-elevated App onto `GamePriorityService` instead of spawning a second UAC broker only for single-item enable; scenario profile descriptions now include the fifth switch (`GameLaunchSubscription`), and profile retries explicitly pass `IsRetry = true`.
- Scenario profile concurrency now uses a cross-process `profiles.json.lock` for short CAS-checked read/write critical sections, `UpdateCatalog` for lock-time merges, and a separate `profiles.json.switch.lock` across `SwitchTo` with completion patching limited to `ActiveProfileId` / `PendingProfileId`.
- Unsigned GitHub Releases (when `SIGNING_CERT_PFX` is not configured) are now published with `prerelease: true` and an appended unsigned-build note in Release body text, so the in-app update feed never repeatedly offers an unsigned package it would reject by signature policy. Signed releases remain normal non-prerelease releases.
- Coverage baseline numbers are single-sourced in `scripts/coverage-baseline.json` instead of duplicated in `docs/dev-spec.md`; `coverage.yml` always runs without workflow-level `paths-ignore`. Root agent guidance and duplicated architecture, test-count and CI prose were reduced. The agent-text gate reports exact file bytes and requires an audit classification for every document. The document-link gate requires the Markdown index to cover every Markdown file.
- Local `build-winui.ps1` invokes the current PowerShell host executable (works on PowerShell 5.1-only machines), runs the per-project Category filter loop matching CI, and checks NSIS major.minor against `3.13` by default (override via `-ExpectedNsisVersion` or `NSIS_VERSION`).

- Extracted rule-package parsing, validation, canonicalization, and signature verification into a Core parser while retaining the public service hash helper.
- Tightened the shell title bar and aligned the optimization summary metrics. Removed default-state wording from status toggles and simplified the heartbeat not-enabled labels.
- Refined the WinUI layout for the shared shell header, status overview, optimization events summary, and game priority tool groups. The status page now uses the clearer “外部订阅处理方式” label while keeping the existing behavior and automation IDs.
- Removed the repeated in-content shell title, duplicate status summary, routine status badges, nested event summary surface and About-page support prompt. Replaced storage and system implementation terms in customer-facing labels with task language.
- Replaced the root agent contract's repeated source inventory and architecture prose with links to tests, scripts, and a measured audit report.
- Audited project documentation, clarified navigation in the Chinese user guide, and removed an unused documentation manifest.
- Reworked the WinUI 3 shell, page hierarchy, card layout, state badges, responsive behavior and resource-backed copy while keeping the Core and Windows boundaries intact.
- Split Other Tools into four navigable pages: Checks, Reports, Recovery and Cleanup, and set the supported minimum client area to 720×600 after checking the primary actions at the narrow size. Existing commands, confirmations and ViewModel contracts remain unchanged.
- Split the App composition root into Windows, Core, App service, ViewModel and page registrations. Container resolvability is covered by App.Tests.
- Made settings readability a system-write gate. Corrupt and transient games.json reads pause automation, while explicit empty games and antiCheat arrays remain valid configurations that disable their subscriptions.
- Consolidated configuration writes, imports, profile switches and snapshot restores onto a durable write unit with a same-directory lock, reason-specific backup, unique temp file, flush and atomic replace.
- Reworked WMI subscription management around exact filter, consumer and binding inspection, transactional replace, snapshot restoration, Partial and Foreign classification, and empty-target disablement.
- Reworked power-plan writes to use the in-process Power API for AC/DC values and activation, with checked powercfg exit codes, OEM decoding, bounded timeout and process-tree termination for remaining commands.
- Added fixed GUID ownership, same-name conflict reporting, AC/DC settings matrix and compensation for failed power-plan creation.
- Added installer and uninstaller gates for running executables, protected installation directories, all-users shortcuts, 64-bit registry view, install manifests and exit-code propagation.
- Moved machine data and logs to a hardened ProgramData directory with an ACL baseline shared by provisioning and inspection. New event and profile files inherit the child-object ACL.
- Made the release pipeline use one version resolver, self-contained win-x64 publishing, Worker ReadyToRun verification, install-manifest validation, release-version checks and SHA256SUMS.txt generation.
- Added routine quality, coverage, CodeQL, UI smoke, dependency update and concurrency workflows. Documentation and repository hygiene checks run for every push and pull request.

### Fixed

- 统一备份与快照面板的待确认动作状态，切换选择、刷新或更改恢复选项后旧确认立即失效；快照确认绑定预览时读取的内容版本，同路径文件被替换时零写入并要求重新预览。基线恢复沿用同一版本凭据。
- 使 Cross 预览在手动路径编辑或较新的探测请求到达后失效，并在确认时要求自动探测仍解析到预览目标，避免旧确认删除另一安装目录。
- 让更新检查与显式安装互斥，只在检查到新版本时开放安装；最新版本仍保留发布页入口。
- 让一键全开汇总分别报告成功、跳过、失败和实际取消，取消后停用重复取消入口；配置门禁拒绝时保留旧撤销计划，重复收敛也不会丢失仍有效的撤销范围。
- 让备份预览、快照捕获和快照核对使用只读配置加载，避免查看操作触发旧配置迁移或损坏配置恢复副本。
- Fixed clipped status details by giving hardware cards full-width adaptive rows and the remaining status cards independent grid rows. Game candidates, presets and configuration import differences now wrap their full values in shared two-line layouts.
- Corrected the remaining Other Tools sub-page drift: the compatibility report and deployment check are documented under Checks, the health center / repair card and snapshots / backups under Recovery, the support package and diagnostics report under Reports, and Cross cleanup under Cleanup; the architecture and README page summaries now group by those four sub-pages, and the registry inventory lists the eleven written keys (IFEO backup, previous power plan and nine machine-level preferences) plus the read-only `RulePackage` trust anchor.
- Restored a warning-free Release x64 build by using `StringBuilder.Append(char)` for constant separators in Worker diagnostics, and removed the unused privileged-broker constructor dependency and test fake after IFEO writes were unified onto `GamePriorityService`.
- Fixed permanently disabled scheduling-hints and IFEO-drift toggles on Auto Optimize by raising `PropertyChanged` for `SchedulingHintsEnabled` and `IfeoDriftRepairEnabled` when `IsBusy` or `StatesKnown` changes.
- Fixed unknown-UI-exception recovery: `ExitRequired` is now evaluated before the modal dialog re-entry guard so repeated faults during a MessageBox are not swallowed; `args.Handled` is only set for safe continuation paths; timeout / uncancelled `TaskCanceledException` instances are no longer treated as forever-recoverable; and page reload creates a fresh `Page` instance via DI (updating alias tags) rather than reattaching the same singleton.
- Fixed About-page explicit update installation passing `CancellationToken.None`: it now registers in `UiBusyTracker`, passes a cancellable token, and cancels in-flight download when the main window close is requested so DI never disposes `HttpClient` mid-download or misreports cancellation as a timeout. Corrected `IsDiskFull` HResult checks (`0x80070070` / `0x80070027` and nested exceptions) so the DiskFull outcome is reachable.
- Fixed log source switching races (`LogViewModel` can no longer pair path A with content B or overwrite a newer read with a stale failure) and changed `ReadTail` to read tail windows backwards from EOF instead of scanning from byte zero. Fixed `EventsViewModel.SaveSessionReportAsync` exporting an empty report when filters match zero sessions.
- Fixed scenario exit restoration: it restores the built-in `previous` slot capturing the real pre-switch configuration (also when `PreviousProfileId` is null), clears `scenario-state.json` on terminal paths so stale `ActiveProfileId` never blocks future different-profile launches, treats `Clear` failures as non-fatal warnings, and quarantines corrupt or zero-byte state files safely. Scenario exit failure in `WorkerUseCases` no longer skips base power-plan restoration; base restore still runs and outcomes are aggregated honestly.
- Made explicit profile retry (`ScenarioProfileSwitchOptions.IsRetry`) the only path that reuses the first `previous` slot; ordinary switches re-capture `previous` from live state, pre-write aborts clear stale `PendingProfileId`, and pre-write aborts no longer show a Retry button in the App. Fixed half-switch result contract documentation (`IsPartialSwitch`, `Error == null`) and expanded result-envelope convention tests.
- Fixed settings import and backup restore validation: preview fails when current settings `CanApplyToSystem` is false; `ApplyImport` revalidates the `Candidate` before any backup or write (1000-entry segment cap, process admission, CPU/IO/anti-cheat priority ranges, enum domains, scenario reference and install root); `Restore` validates filtered items the same way with zero-write rejection; and `GameSettingsService.SaveSettings` is now internal.
- Hardened `IfeoPriorityStore`: writes (`SetPriority` / `RemovePriority`) serialize under `GlobalSystemStateLock` with non-reentrant core paths; new snapshots write a `SnapshotComplete` marker last with read-back verification; incomplete snapshots fail closed instead of being overwritten or restored as "delete"; failed `SetPriority` rolls back and verifies prior state or returns `IFEO_COMPENSATION_INCOMPLETE` (acted on by one-click compensation and reported honestly by snapshot restore); `DeleteKeyIfEmpty` keeps its write handle open through deletion and re-verifies afterwards.
- Fixed `WorkerProcessRunner` unbounded pipe waits (`stdout.Result` / `stderr.Result` and unbounded drain `WaitForExit`) that let grandchild-inherited pipe handles hang UI close forever: it now drains asynchronously into bounded tail buffers with a 3-second grace period, kills the process tree on timeout or cancellation, and includes captured stdout/stderr tails in results.
- Hardened the one-shot named-pipe Broker server: request frame is read within timeout before impersonation (Windows disallows impersonation before data is written), client SID comes from the token without LSA lookup, elevation and High Integrity (`TokenElevation` / `TokenIntegrityLevel >= 0x3000`) are verified, identity resolution has a bounded timeout, and DACL grants only the expected client SID. Fixed Worker `CommandRouter` position-independent `--json` hijack so only the four JSON commands route to the JSON handler.
- Added an App-wide `SystemWriteCoordinator` (reentrant per async flow, used via `ExclusiveOperationRunner` `isSystemWrite: true`) so system writes from different ViewModels serialize while read-only refreshes are not blocked.
- Wired orphan `scripts/test-install-manifest.ps1` (with NSIS-identical `-ExecutionPolicy Bypass` flags and Merge/Register coverage) into CI under both Windows PowerShell 5.1 and `pwsh`. Fixed release evidence (`uiSmoke` passed via job outputs, recursive checks, TRX outcome/failed-count/expected-suite parsing, `remoteWorkflow` environment), UI smoke selector (`workflow_dispatch` always runs, `.github/actions/` triggers included, `smoke != 'false'` job condition), `read-release-contract.ps1 -GitHubOutput` writing `GITHUB_OUTPUT` directly in UTF-8 without BOM, and CI-12 `env` usage in `build-release.yml`.
- Fixed `AcceptanceHarness` default x64 platform and `bin\x64\Release` paths with build-freshness guards in VM batch scripts, and extended `check-repo-hygiene.ps1` to detect platform-less build trees under nested `scripts/` projects. Added disk-vs-`slnx` reverse parity check in `test-projects.ps1`, relaxed `check-doc-links.ps1` pass 5 to suite membership / integer cells instead of unexecuted exact counts, fixed `coverage.ps1` backslash `obj` normalization and `check-coverage-baseline.ps1` Release-configuration validation, and gave self-test coverage to previously untested scripts.
- Corrected documentation drift after the tools-page split: current UI labels, event-page header wording, test baseline counts, the HybridAware multi-group description and misplaced section headings.
- Fixed automatic scenario switching so exit restoration remains subscribed to participating games, partial profile switches retain their original recovery slot across retries, and Worker reconcile previews include all four subscriptions and classify content drift as a pending reconciliation.
- Added revision checks to ordinary games.json writes and made read-only Worker status queries avoid legacy migration or recovery backups.
- Corrected hybrid processor topology classification to treat the highest EfficiencyClass as the performance-core class, and preserved partial one-click IFEO changes in the generated revert plan.
- Corrected stale VM acceptance, affinity, power-plan, JSON example, CLI field and release-signing descriptions.
- Corrected documentation drift across README, user guide, troubleshooting, domain docs and the open-risk registry, and repaired stripped identifiers, links and Markdown formatting.
- Restored the CHANGELOG structure check in `check-doc-links.ps1` and tightened `check-agent-text.ps1` to cover untracked Markdown and stale audit rows.
- Prevented an unreadable configuration from being silently replaced by the built-in list during Worker callbacks, startup reconciliation, import, export, backup restore or profile switching.
- Prevented settings writes from using a shared games.json.tmp, losing a pre-write backup, leaving a temp file after failure or replacing a file before its contents were flushed.
- Prevented WMI operations from treating an incomplete chain as disabled, deleting by substring, ignoring the binding, or reporting a broken snapshot restore as success.
- Prevented stale or Foreign WMI content from being rebuilt when reconciliation is configured for report-only handling.
- Prevented IFEO restore from deleting values owned by another tool or from removing unrelated process-key values.
- Prevented powercfg deadlocks caused by an undrained stderr pipe, culture-dependent decoding, post-timeout ExitCode access and unchecked exit codes.
- Prevented cross-cache cleanup from following a reparse point, accepting a path that only mentioned League, deleting before confirmation or treating unreadable entries as successful deletions.
- Prevented anti-cheat affinity code from constructing a cross-group mask and made the more than 64 logical processor refusal explicit.
- Prevented the App from creating a second writer, closing during a WMI replace, or overwriting a running App or Worker during installation and uninstall.
- Prevented uninstaller success from being reported while a subscription remained or could not be inspected. Failed cleanup keeps the installation available for retry.
- Corrected startup migration order, legacy settings trust boundaries, release-version propagation and documentation links.

### Security

- Broker pipe server rejects same-user medium-integrity / non-elevated client tokens (checked after bounded request read with bounded identity timeout) and restricts pipe DACL to the expected client SID only.
- Source-generated native interop resolves system libraries from System32 and keeps unsafe code limited to interop stubs.
- ProgramData provisioning and inspection share one ACL baseline. Explicit and inherited Deny ACEs are preserved during repair.
- Process identity constraints verify an executable path before runtime optimization when an install root is configured.
- WMI, IFEO, power-plan and installer operations use fixed identifiers, exact ownership and structured restore outcomes.
- The release pipeline publishes a checksum manifest and documents the privilege boundary and signature verification path.

## [1.0.0] - 2026-10-24

The first .NET 10 and WinUI 3 release. It replaced the legacy PowerShell/WPF shell with the layered App, Core, Windows and Worker architecture, introduced the NSIS installer, machine-level ProgramData configuration, WMI callback automation, IFEO priority ownership, game power-plan management, diagnostics, logging and deterministic test suites.

[Unreleased]: https://github.com/vdavidyang/GameOptimizer/compare/v1.0.0...HEAD
[1.0.0]: https://github.com/vdavidyang/GameOptimizer/releases/tag/v1.0.0
