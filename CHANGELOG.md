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

- Source-generated native interop resolves system libraries from System32 and keeps unsafe code limited to interop stubs.
- ProgramData provisioning and inspection share one ACL baseline. Explicit and inherited Deny ACEs are preserved during repair.
- Process identity constraints verify an executable path before runtime optimization when an install root is configured.
- WMI, IFEO, power-plan and installer operations use fixed identifiers, exact ownership and structured restore outcomes.
- The release pipeline publishes a checksum manifest and documents the privilege boundary and signature verification path.

## [1.0.0] - 2026-10-24

The first .NET 10 and WinUI 3 release. It replaced the legacy PowerShell/WPF shell with the layered App, Core, Windows and Worker architecture, introduced the NSIS installer, machine-level ProgramData configuration, WMI callback automation, IFEO priority ownership, game power-plan management, diagnostics, logging and deterministic test suites.

[Unreleased]: https://github.com/vdavidyang/GameOptimizer/compare/v1.0.0...HEAD
[1.0.0]: https://github.com/vdavidyang/GameOptimizer/releases/tag/v1.0.0
