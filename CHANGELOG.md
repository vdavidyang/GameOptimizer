# Changelog

All notable changes to the GameOptimizer project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

> 本节按 Keep a Changelog 维护每类单一小节（Added / Changed / Fixed / Security 等）；新条目追加到对应类型小节，不再新增重复的类型小节。

### Added

- **Opt-in IFEO drift self-repair in startup maintenance (engineering review
  FEAT-32)**: a new machine-level switch on the Auto-optimize page (default
  off, `HKLM\SOFTWARE\GameOptimizer\IfeoDriftRepair\Enabled`) lets the last
  step of startup maintenance (import → WMI migration → WMI reconcile →
  repair) rewrite the priority values of configured games whose IFEO
  `PerfOptions` are `Drift` or `Missing`, reusing the existing snapshot /
  write path (snapshot before the first write, an existing backup is never
  overwritten). Foreign values written by other tools are reported only and
  never taken over — not even a write attempt; after each write the value is
  re-read (a failed re-read never re-classifies a successful write, a
  remaining mismatch is a warning note, not a retry). The CFG-01 gate runs
  first: with an unreadable configuration the repair refuses with zero
  writes, and per-item failures are isolated. Every rewrite attempt appends
  one event row with the new `ifeo-drift-repair` operation (registered in
  `KnownIdentifiers`, not a Worker command; before/after values stay in
  `gui.log`), and the Status page's read-only card, the diagnostics report's
  `[IFEO ownership]` section and `selfcheck` share the same "last repair"
  aggregation. Switch off (default) = zero queries and zero writes during
  startup maintenance, byte-identical to previous behavior.
- **Opt-in process scheduling hints (power-throttling opt-out and memory
  priority) in the optimization callbacks (engineering review FEAT-31)**: two
  new machine-level switches on the Auto-optimize page (default off) let the
  two optimization callbacks append two advisory hints to every process they
  just optimized successfully: disable Windows power throttling
  (`SetProcessInformation(ProcessPowerThrottling)` with the explicit opt-out
  state - guarding game threads against EcoQoS background down-clocking) and
  raise the memory priority to the system default Normal (read before write -
  processes already at Normal are skipped with zero writes). The policy lives
  in `HKLM\SOFTWARE\GameOptimizer\ProcessSchedulingPolicy` (`Enabled` /
  `ApplyToAntiCheat`, default off; missing / unreadable / unknown values fold
  to off = zero calls, not even a capability probe; anti-cheat needs the
  explicit sub-switch). Hints are advisory only: unsupported capabilities are
  structured skips, a per-process failure stays in `worker.log` and never
  changes the callback outcome, exit code or event record; hints vanish when
  the process exits, so there is no persisted restore object. The Status page
  mirrors the resolved policy as a read-only card.
- **Session summary lines and Markdown / CSV session report export on the
  optimization-events page (engineering review FEAT-30)**: the session card
  summary now carries the involved-process count (distinct non-zero PIDs) and
  the enumeration-failed distribution - the only structurally recorded "reason"
  in the event record - next to the existing outcome counts and coverage window
  (the same wording feeds the statistics card's last-session line). Two header
  buttons export the currently loaded tail as Markdown or CSV evidence files:
  a file header (generation time, record source, totals, grouping caveat),
  one section per session in chronological order with a per-event table
  (Markdown) and one row per event with session number / range columns (CSV,
  RFC 4180 escaping). Content mirrors the page wording with the PID mask
  toggle applied; writes go through the shared atomic text-file writer
  (Markdown UTF-8 without BOM, CSV with BOM so spreadsheet apps decode it
  correctly); with no events loaded nothing is written and the page says so.
  Zero system writes, record format untouched, grouping rules stay v1; the
  Core aggregate (`OptimizationEventSessions.Summarize`) is a pure function
  verified by 17 new deterministic tests (Core +10 / App +7).
- **Read-only system health check on the Tools page (engineering review
  FEAT-29)**: a new "系统体检" card probes, without touching anything, Game
  Mode, Game Bar background recording, hardware-accelerated GPU scheduling,
  virtualization-based security / memory integrity, pending-reboot markers,
  Defender real-time protection and scan exclusions (counts only - no paths),
  same-name power-plan conflicts and the hybrid topology. Each item renders as
  state + one-sentence impact + a manual-adjustment pointer (plain text, no
  auto-fix buttons - the whole surface is zero-write by contract, locked by
  reflection tests on the probe interface and constructor). Facts live in the
  Windows adapter (`WindowsSystemHealthProbe`, per-read failure folding, never
  throws), classification lives in the Core use case
  (`SystemHealthCheckService`, including the documented Windows-default
  mapping for unset values, always marked as "default" in the detail; read
  failures never become on/off). The same report feeds the diagnostics
  report's [系统体检] section and the Worker `selfcheck` log (attention items
  as Warning, the rest as Information). Verified by 42 new deterministic tests
  across Core / Windows / App / Worker suites; real-machine registry-shape
  verification is registered as open-risk entry 59 and the interactive UI smoke
  was not run this round.

- **Release integrity: SBOM, Authenticode signing access point and
  SECURITY.md (engineering review REL-03)**: `build-release.yml` now signs
  App, Worker, the INS-04 uninstall launcher and Setup.exe via the new
  `scripts/sign-release.ps1` (Set-AuthenticodeSignature, SHA-256 + RFC3161
  timestamp) and verifies every executable with Get-AuthenticodeSignature
  (Valid + timestamp) before the checksum manifest; the certificate arrives
  as base64 SIGNING_CERT secrets, is decoded to a temp file and removed
  after signing - nothing is stored in the repo, and with no certificate
  configured the pipeline honestly marks "接入完成、签名待证书" and ships
  unsigned (never faking a signature). A CycloneDX SBOM (dotnet tool
  `CycloneDX` 6.3.2) is generated per App/Worker project from the existing
  assets file (no restore, project references included, per-package hashes,
  root component version = release version) and uploaded as release assets
  after signing. `SECURITY.md` lands at the repo root (supported versions,
  private vulnerability reporting, threat-model summary covering the
  elevated App, the JSON config input surface, the WMI callback command
  line and the installer) and joins the docs index; the release checklist
  gains the signature-conclusion and SBOM items. Verified locally
  end-to-end with a throwaway self-signed code-signing certificate (sign +
  timestamp + Valid, HashMismatch refusal on a flipped byte, honest no-cert
  marker, full store/temp cleanup); a CI Worker publish divergence (missing
  PublishReadyToRun, registry entry 58) was found during the CI-05 sync
  check and registered instead of silently fixed.

- **Risk registry triaged with severity levels and an S1 release gate
  (engineering review DOC-06)**: the open-risk registry gains severity
  (S1/S2/S3) and target-version/trigger-window columns on every row of its
  five conditional tables and the accepted table. S1 (release gate: no
  release tag while open and not explicitly waived with a recorded reason)
  covers the two core-chain risks (post-reboot WMI subscription
  persistence, the one-shot isolated-VM rerun); S2 covers 20
  real-environment verification gaps on system-write, security-boundary and
  release-trust surfaces; S3 covers 27 optional-feature, human-factor and
  process-evidence items. The two entries closed by MIG-02/INS-04 move into
  the accepted table per the registry's own closure rule (entry text and
  verdicts kept verbatim, closure archive links added). Existing columns
  are untouched and conditional entries remain non-committed;
  `docs/release-checklist.md` gains the matching S1 gate section.

- **App coverage joins the enforced ratchet and UI smoke gates releases
  (engineering review TEST-07)**: measurement showed 67% of the App layer's
  10989-line denominator was XAML / WinRT source-generator output (`obj/`,
  0.13% covered) — the plan's 30% line target was mathematically unreachable
  with it included (full coverage of all addressable code would reach 27.2%),
  and the task boundary says not to chase generated-code coverage. The App
  denominator therefore excludes `obj/` generator sources in
  `scripts/coverage.ps1` (merge and per-suite table both filtered; hand-written
  code-behind stays in), and App enters the enforced ratchet at **73.10% line
  (2641/3613) / 64.06% branch (916/1430)** via an explicit `-UpdateBaseline`
  rerun. The real command-matrix gaps were filled with 27 App.Tests cases
  (`RepairPlanText` full category wording matrix — 22, About page presentation
  facts and release-page guard — 3, Log page tail truncation and read-failure
  folding — 2); genuinely untestable paths (browser/explorer launches, a
  defensive catch unreachable through the public path) are recorded honestly
  rather than force-covered. `build-release.yml` gains a `ui-smoke` job that
  runs the interactive smoke only when the UI surface changed since the
  previous release tag (same `scripts/ui-smoke.ps1` as the weekly/manual
  workflow) and gates the build on it (failure blocks the release, a skip
  passes); `docs/release-checklist.md` is established with the UI-smoke
  conclusion item. This round's interactive smoke was not run (recorded).

- **Doc gate validates scripts/ paths inside fenced code blocks (engineering
  review DOC-07)**: AGENTS.md's repository-layout scripts listing said
  `vm-acceptance`, which is actually a directory
  (`scripts/vm-acceptance/` with the seven acceptance batches) — the listing
  now names it as such and the gate gained an 11th check: fenced code blocks
  in live documents may not reference a `scripts/<path>` that does not exist.
  The misreport surface was evaluated first: references to deleted legacy
  scripts live only in `docs/archive/*` and `CHANGELOG.md` (frozen history,
  same exemptions as the stamp-freshness check), and bare listing names
  without a `scripts/` prefix stay out of scope as the archive's recorded
  residual gap. Red-proof: injecting a nonexistent script path into a
  CONTRIBUTING.md fence turned the gate red; reverting restored the OK
  summary (20 fenced references all resolve).

- **Composition root split with container resolvability tests (engineering
  review MAINT-15)**: the App's `BuildServices` was a single method with 77
  `AddSingleton` registrations (the plan snapshot counted 83 by a wider
  measure; both counts registered in the archive). The registration body now
  lives in `Composition/AppComposition.cs` as five layer-scoped extension
  methods (`AddWindows` for Core-interface adapters, `AddCore` for use cases
  and machine-level data, `AddAppServices` for App-layer orchestration, plus
  `AddViewModels` / `AddPages`) with every registration line and comment
  carried over verbatim; `BuildServices` keeps only data-directory
  provisioning (still ahead of the container), the split calls, the logger
  factory and the startup log. A line-by-line diff of the extracted
  registration sets (77 = 77) plus new container resolvability tests
  (App.Tests, 4 cases: every non-XAML registration resolves to the same
  singleton over a temp data directory with NullLogger, every page and the
  main window asserted as registered descriptors — XAML types cannot be
  constructed in a test host, every ViewModel truly resolves, key Core
  interfaces resolve) lock the equivalence. The resolvability test caught a
  real dropped registration during the split itself
  (`IDiagnosticsService`), and removing a page registration turns the
  descriptor test red. No `ValidateOnBuild` in the production startup;
  resolution semantics unchanged.

- **Nightly repetition gate for race-sensitive tests (engineering review
  TEST-06)**: all 35 `Thread.Sleep` call sites in the test projects are now
  classified in the task archive (3 in the deterministic suites are deliberate
  simulated-external-blocking fixtures from the earlier flakiness fixes and
  now say so in their comments; 32 in the interactive UI-smoke driver are
  automation pacing with a file-header rationale and stay untouched; the 5
  production sites are the bounded-retry windows themselves and are out of
  scope). The 10 genuinely race-sensitive cases — config-write-lock release
  races, replace-retry window races, event-log concurrent appenders, the
  three-process rotation race and the once-flaky startup update-check
  preference test — now carry `Trait("Category", "Concurrency")`, and a new
  `concurrency-repeat.yml` workflow (nightly + manual, not part of the
  commit / release gates) repeats them 20× on a windows runner with trx
  upload on failure. Local evidence: the filtered set (Core 9 / App 1) ran
  20/20 green. `TimeProvider` was evaluated and deliberately not introduced:
  rotation is byte-based, snapshot retention is count-based, the update-check
  cache is per-process — no test seam currently waits on wall-clock
  semantics.

- **Automated guard for the frozen dependency direction (engineering review
  MAINT-14)**: a new `tests/GameOptimizer.Architecture.Tests` suite (in the
  solution, 9 cases) turns the one-way layering rule (AGENTS.md frozen
  constraint 1) into a CI red light instead of a code-review convention.
  IL-metadata assertions (NetArchTest.Rules, test-only dependency) verify
  Core never touches Windows API types (`System.Management`, `Microsoft.Win32`,
  WinUI / WindowsAppSDK / `Windows.*` projections), App ViewModels and page /
  dialog code-behind never depend on `GameOptimizer.Windows`, Worker never
  depends on App and Windows never depends on App / Worker; project-file
  assertions parse the csproj reference lists so even an unused Windows API
  package added to Core fails. Injection evidence recorded in the task
  archive: adding `System.Management` + a type use to Core and a Windows
  adapter reference to a ViewModel turned exactly the three corresponding
  tests red (assembly IL, project file, ViewModels), reverting restored
  green. No source-text scanning; the guard package never reaches the
  product runtime; the suite is not a coverage ratchet layer (the product
  assemblies' coverage stays measured by their own suites).

- **Log-page level and keyword filtering (engineering review FEAT-26)**: the
  log page gains a minimum-level selector (all levels / [INFO] and above /
  [WARN] and above / [ERROR] and above), a case-insensitive whole-line
  keyword filter and a "copy filtered results" button. Filtering is a pure
  client-side redraw over the already-read tail (Core pure function
  `LogLineFilter`; the level tag is parsed from the line header's second
  bracket segment per the unified file-logger line format, and continuation
  lines such as exception stacks belong to their header block so a level
  filter never cuts an ERROR line's stack off). Switching filters never
  re-reads the file and never touches the log format, rotation or read path;
  the filter state line reports "showing N / M lines" with the active
  conditions honestly. The sentinel lines for a missing or empty file bypass
  the filter and stay visible. Copy feedback uses the same presentation-layer
  clipboard pattern as the tools page. Core +11 / App +4 tests.

- **Optimization-event session notifications (engineering review FEAT-25)**:
  an opt-in toggle (default off, machine-level
  `HKLM\SOFTWARE\GameOptimizer\EventNotification`, reads degrade to off =
  zero watching) on the events page. When enabled, the App shows a shell-level
  notice bar whenever the event record gains a new session while the App runs
  — the in-app form was chosen at the start-of-work review over a system
  toast, because unpackaged-app toasts need an application-identity (AUMID)
  registration that conflicts with the task's zero-system-write acceptance
  line and silently fails when unregistered. The watcher (App layer)
  coalesces file changes with a debounce and reuses the existing tail read +
  session grouping + a pure Core watermark tracker (session identity =
  StartedAt; the baseline read raises the watermark without notifying; the
  same session's later appends never re-notify; rotated / truncated history
  is not replayed). Notification text carries operation / outcome granularity
  only (command-name mapping single-sourced in Core; no PIDs or targets) and
  the bar never executes any repair. The watcher is deliberately not
  registered with `UiBusyTracker` (NET-01 precedent), read failures skip a
  round with a trace, and a watcher error stops watching silently with a
  trace. Worker, WMI subscriptions and the event-record format are untouched
  — no third write semantic. Core +12 / App +6 tests.

- **Dismissible health-attention reminder card on the status page (engineering
  review FEAT-24)**: when the status refresh finds repairable health items
  (subscription Partial / content drift, data-directory ACL drift), a
  reminder card appears at the top of the status page naming the subjects
  (stable labels only — no paths, user names or PIDs) and pointing to the
  health center on the Tools page; it never executes a repair itself. The
  judgment is produced inside the existing status orchestration
  (`OptimizerStatusService`) — no second diagnostic entry: one extra read-only
  ACL check plus Worker callback expectations; the full diagnostics report is
  not re-run. Conditions mirror `HealthRepairService.BuildPlan` with two
  deliberate differences (query failure / unusable configuration folds to
  "unavailable, no card"; the empty-list "should be disabled" case is
  excluded — startup reconciliation converges it). Dismissal writes
  `HKLM\SOFTWARE\GameOptimizer\HealthReminder` (Dismissed flag + dismissed
  subject set — a new subject re-reminds; machine-level preference key,
  removed by the uninstaller's whole-key delete) and happens only on the
  explicit dismiss click through the exclusive-operation runner with
  close-deferral protection; a failed dismiss keeps the card visible and
  retryable. Core +8 / App +6 tests; the FEAT-05 / FEAT-07 presentation
  matrices are untouched.

- **Battle.net and GOG scan sources (engineering review FEAT-23)**: the
  local game scanner (FEAT-16) gains two sources — candidates appear in
  the same confirm dialog with their source label and flow through the
  existing admission / dedup / batch-add pipeline. Both sources are
  uninstall-registry publisher markers: entries with Publisher
  "Blizzard Entertainment" (excluding the Battle.net Agent itself) and
  Publisher "GOG.com". The publisher marker IS the game confirmation, so
  these entries skip the preset-catalog name gate the generic uninstall
  source applies; the Agent's SQLite product database and Galaxy's game
  library were rejected at the start-of-work review because parsing them
  needs a new runtime dependency (MAINT-01 red line) — no new packages.
  The marked sources sit after the preset-gated uninstall source, so
  cross-source dedup keeps the first occurrence's priority. Entry folding
  reuses the shared directory scan (noise filter, depth and per-root
  caps, reparse points not followed). SCAN-01 per-source isolation and
  structured source errors unchanged; read-only, zero writes. Windows
  +17 tests; the existing 71 scanner tests and the SCAN-01 boundary
  matrix pass zero-modification; the gated real-machine seven-source
  scan smoke ran read-only and passed.

- **Optimization-effect summary card on the Events page (engineering
  review FEAT-22)**: the events page gains a stats card quantifying how
  the unattended automation is doing — callback counts for the last
  7 / 30 days broken down by callback command (anti-cheat optimization /
  game affinity / exit restore / launch activation) with success / skip /
  fail counts, plus a last-session summary. The numbers share the same
  source as the session cards (the same read tail, capped at 200 entries).
  Core adds a read-only pure aggregation (`OptimizationEventStatistics
  .Summarize`) that reuses the FEAT-09 session grouping for the last
  session and applies the ERR-02 failure accounting (enumeration failure
  counts as failed); window boundaries are inclusive at the cutoff. The
  card appears only after a successful read; a failed read keeps it
  hidden (the failure is reported in the page message — "cannot read" is
  never disguised as "no events"). For screenshot-friendly feedback the
  card carries only counts and command names — PIDs and target details
  stay in the session-card layer. Read-only over the existing
  `optimize-events.jsonl`: no new files, no new fields, zero system
  writes. Core +5 / App +4 tests; existing FEAT-01 / FEAT-09 matrices
  pass zero-modification.

- **Opt-in "report-only" policy for foreign subscriptions (engineering
  review FEAT-21)**: WMI-02 rebuilds a complete subscription whose WQL /
  callback command line diverge from the current configuration (Foreign).
  When the user suspects such a subscription belongs to another management
  tool or enterprise policy, a machine-level opt-in setting
  (`HKLM\SOFTWARE\GameOptimizer\SubscriptionPolicy\ReportForeignOnly`,
  default off) now folds the Foreign verdict into a structured report-only
  skip (`ForeignReported` outcome: zero writes, `Succeeded` true /
  `ChangedSystem` false, wording states that turning the switch off
  converges on the next reconcile). The policy gates only the Foreign
  verdict — Partial repair, the empty-target disable, and the query-failure
  zero-write rules are never gated; manual repair (FEAT-05) explicitly
  bypasses it (user-confirmed per item, so the policy is not even read);
  uninstall cleanup (INS-01) removes all four subscriptions regardless of
  the policy. The default-off behavior is byte-identical to the frozen
  WMI-02 semantics. The conditional relaxation is registered first in
  dev-spec's decision index and AGENTS.md constraints 3 / 4. The status
  page gains a "Foreign subscription handling" card that persists the
  toggle through the exclusive operation runner (backfill never registers
  as a user edit; a failed HKLM write reverts the toggle and explains it).
  Core +8 / App +4 tests; existing WMI-02 / MIG-01 / FEAT-05 / INS-01
  matrices pass zero-modification.

- **"Restore to pre-one-click baseline" entry on the Auto-Optimize page
  (engineering review FEAT-20)**: the one-click result panel gains a second,
  full-state restore entry beside the existing "undo applied steps" (OC-01)
  — it consumes the FEAT-14 baseline snapshot (`state-baseline-*.json`,
  latest one) through the existing `StateSnapshotRestorer` paths only (IFEO
  exact restore, WMI-01 transactional replace, PWR-01 power plan, SET-03
  settings write unit). Core adds just two thin members on
  `StateSnapshotLibraryService` (`FindBaselinePath`, `RestoreBaseline`) with
  no third restore semantic. Two-stage confirmation mirrors the FEAT-12
  snapshot card: the preview is a dry-run (itemized plan, zero system
  writes), and the confirm is the only real write — a baseline path change
  between preview and confirm invalidates the pending confirmation. A
  missing or corrupt baseline is a structured failure with zero writes; the
  entry's wording states the difference from "undo applied steps" (which
  only reverts what this run actually created) and that the restore target
  is whatever the baseline snapshot recorded. Existing OC-01 / FEAT-12 /
  FEAT-14 matrices pass zero-modification (Core +4 / App +6 tests).

- **Single-operation result envelope convention (engineering review
  MAINT-10)**: Core use cases return result envelopes rather than throwing,
  but 10+ shapes grew without a written rule for how warnings travel. The
  convention is now documented in architecture.md as the mandatory rule for
  **future** result types: `Succeeded` + `Error` as the two mandatory elements
  (Error exactly null on success, the single failure-reason channel),
  `Message` for the success summary, and degradations that do not block
  success carried as a structured `IReadOnlyList<string> Warnings` list
  (never null, never flips success) with one of two documented display shapes
  — composed into the display text (`PowerPlanOperationResult` style) or
  list-only with each consumer rendering it (`GameExitPowerPlanResult` style).
  Existing envelopes are deliberately not bulk-migrated. A reflection-based
  `ResultEnvelopeAssertions` helper plus 7 direct cases in Core.Tests pin the
  two-element invariant, both warning shapes, the "skip is not failure"
  outcome semantics, and the helper's own loud failure on malformed probes;
  App.Tests pass zero-modification.

- **Per-game policy inheritance and override (engineering review FEAT-19)**:
  game entries in `games.json` gain three optional override fields —
  `AffinityPolicyOverride` (`Inherit` / `Standard` / `HybridAware`) and
  `ExitRestoreParticipation` / `LaunchActivationParticipation` (`Inherit` /
  `Exclude`). Defaults inherit the global selections, so old files read with
  byte-identical effective behavior; the fields are omitted when default
  (schemaVersion stays 1, old files round-trip unchanged) and an unknown
  value makes the whole entry invalid (same fail-closed rule as FEAT-18).
  The affinity override resolves per entry ("entry override → global
  default") using only the two existing policies — the topology probe is
  read at most once per optimization call, no new mask-construction
  algorithm, no bypass of the >64 refusal or the FEAT-15 fallback rules.
  Excluded games stay in runtime optimization and the game-affinity
  subscription; they leave only the exit-restore / launch-activation
  subscription WQL (an all-excluded list is a structured "should be
  disabled" with its own message, never a never-firing query), and the
  exit-restore "all games exited" judgment now waits only for
  participating games so an excluded-but-running game can no longer block
  the restore. The game edit dialog exposes the three choices in a
  "policy override" group with explicit follow-global defaults. Overrides
  carry no machine-local information: the settings export keeps them
  (only FEAT-18's `InstallRoot` path is stripped); profiles and snapshots
  keep them unchanged.

- **Optional per-entry process identity constraints (engineering review
  FEAT-18)**: game and anti-cheat entries in `games.json` gain an optional
  `InstallRoot` constraint. When set, the two runtime optimizations
  (anti-cheat priority/affinity callback and game-affinity callback, plus
  the App's "optimize now") verify each found process's image path through
  a new Core port (`IProcessIdentityVerifier`, Windows adapter using
  `QueryFullProcessImageName`) before changing it: only processes whose
  image lives inside the configured directory (subtrees included, directory
  boundary aligned, case-insensitive) are optimized; a path that cannot be
  read (process already exited, access denied) or does not match skips that
  process with a recorded reason — the gate is fail-closed and never
  silently degrades to name-only optimization. Entries without a constraint
  behave byte-for-byte as before (zero extra queries). The constraint value
  is validated at every save entry (absolute path, explicit invalid
  character set, 512-character bound; one normalization shared by
  validation and matching in `ProcessIdentityPolicy`), an invalid
  constraint in the file makes the whole entry invalid, and the game edit
  dialog exposes the field with an explicit boundary notice: Windows IFEO
  applies per image name, so the constraint cannot scope IFEO — it only
  gates runtime optimization. The same-name publisher / signer verification
  is deferred as a second-phase candidate per the review plan. For privacy,
  the settings export strips the constraint (machine-local paths must not
  travel in shared files); profiles and snapshots keep it unchanged. The
  `schemaVersion` stays 1 — the field is optional and omitted when unset, so
  old files round-trip unchanged.

- **Subscription reconciliation after every configuration change
  (engineering review RECON-01)**: saving the game list (add / edit /
  remove), preset & scan batch adds, configuration import and App startup
  reconciliation now share one Core coordinator
  (`SubscriptionReconciliationCoordinator`) that reconciles the enabled
  subscriptions selected by the changed sections — a games change covers the
  game-affinity, game-exit-restore and game-launch-activate subscriptions
  (all three consume the game list); an anti-cheat change covers the
  anti-cheat subscription. Previously the page-save path reconciled only the
  game-affinity subscription and batch adds only affinity + anti-cheat, so
  enabled exit-restore / launch-activate subscriptions kept the stale WQL
  until the next App start. Convergence semantics are unchanged (WMI-01 /
  WMI-02): not-enabled and already-consistent subscriptions are zero-write,
  drifted content is rebuilt, an empty game list disables the enabled game
  subscriptions, and a save never enables a subscription. Per-subscription
  failures are reported item by item without rolling back the written
  configuration, and an unusable configuration (CFG-01 `Corrupt` /
  `Transient`) is rejected with zero writes instead of rewriting WQL from
  the built-in defaults. Scenario-profile switching keeps its own
  enable/disable switch path (a profile switch must disable subscriptions
  the profile turns off, which reconciliation deliberately does not do).

- **Regular push/PR quality gate (engineering review CI-04)**: a new
  `.github/workflows/quality.yml` closes the gap where docs-only changes
  bypassed every gate (`coverage.yml`'s `paths-ignore` covers Markdown /
  `docs/**` / `LICENSE`) and warnings could merge through regular commits
  (the `-warnaserror` machine control lived only in the tag-driven release
  pipeline). The workflow runs the repository-hygiene and
  docs-link/title/fence checks unconditionally on every push to `main` and
  every pull request; when the change set touches anything outside those
  doc-only paths — classified by the new `scripts/detect-code-changes.ps1`
  (the exact inverse of `coverage.yml`'s `paths-ignore`; undecidable cases —
  manual dispatch, unreachable base, empty diff — fail safe to "code
  changed") — it additionally runs the Release `-warnaserror` build with the
  same command and `$LASTEXITCODE` guard as the release pipeline. The four
  test suites and coverage stay exclusive to `coverage.yml` (no duplicated
  test time), and `build-release.yml` remains the tag-time full gate — both
  are untouched, and the zero-warning policy itself is unchanged (local
  builds stay permissive, no warning-suppression allowlist). The remote
  first run is not observable from this machine — registered as open-risk
  item 48.

- **Hybrid-architecture affinity policy, P-core binding option (engineering
  review FEAT-15)**: the status page gains an "affinity policy" selector next
  to the processor-topology card (default: the frozen rules; optional:
  hybrid-aware) — selectable only when the topology probe detects a hybrid
  P/E machine (more than one EfficiencyClass); non-hybrid, unknown or failed
  topologies show "not applicable". When selected (persisted as
  `HKLM\SOFTWARE\GameOptimizer\AffinityPolicy\Policy`, removed with the
  uninstaller's whole-key delete; a missing / unreadable / unknown value folds
  back to the default), the two runtime optimizations select cores from the
  topology probe's per-core `GROUP_AFFINITY` facts: games are restricted to
  `current mask ∩ performance-core mask` (always a strict subset of what the
  OS granted; an empty intersection skips instead of writing 0) and
  anti-cheat is set to the efficiency-core mask. Masks are only ever built
  from **group 0** on single-group machines — multi-group machines fall back
  to the frozen rules because a 64-bit mask cannot span groups and the
  process's primary group is unknowable to Core. Every non-applicable
  condition (topology query failure, incomplete topology, non-hybrid,
  multi-group, empty class masks) falls back with the reason carried
  structurally (`RuntimeOptimizationResult.PolicyNote`), surfaced in the
  immediate-optimization message and logged as a Worker warning; the default
  path is byte-identical to pre-FEAT-15 behavior and never queries the
  topology, and the >64-logical-processor conservative refusal is unchanged.
  The constraint amendment was made through the mandated SYS-01 re-review
  (see the [FEAT-15 task record](docs/development/review-tasks/2026-11-07/FEAT-15.md));
  real-hybrid verification rides open-risk item 42. (1385 deterministic tests:
  Core +16 / Windows +3 / Worker +3 / App +7.)

- **Automatic baseline snapshot before the first system write (engineering
  review FEAT-14)**: the first time any system write happens — subscription
  creation, an IFEO write, game power-plan creation, or one-click optimize —
  the write-path use cases run a thin gate (`BaselineSnapshotGuard.Ensure`)
  that captures a one-time baseline snapshot
  (`%ProgramData%\GameOptimizer\snapshots\state-baseline-<timestamp>.json`)
  recording the machine state **before** this tool changed anything. The gate
  reuses the FEAT-06 capture pipeline and the frozen snapshot file store (no
  new write semantics), is a zero-write no-op once a baseline file exists,
  and its structured outcome (`Created` / `AlreadyPresent` / `Failed`) rides
  on the existing result objects (`OneClickResult`,
  `WmiSubscriptionEnableResult` / `RefreshResult`,
  `PowerPlanOperationResult`, batch / item results). Capture failure is
  surfaced in the one-click summary and the toggle / game-priority prompt
  strips ("自动创建基线快照失败（不影响本次操作）…") and never blocks the
  original operation; startup reconciliation logs the outcome. Baseline
  snapshots are exempt from the keep-latest-10 retention, appear in the GUI
  snapshot list like any other snapshot (so they can be verified with a
  dry-run and restored through the usual preview → confirm flow), and
  restore / removal paths (IFEO restore, subscription disable, power-plan
  removal) and zero-write paths (empty target lists, same-name power-plan
  conflicts) never trigger it. Worker callbacks are deliberately not gated —
  they only fire once subscriptions exist, which on a fresh install happens
  after a GUI write (baseline already in place). Isolated-VM acceptance of
  "fresh install → one-click → baseline exists and dry-run verifies" is
  deferred to the next VM batch (open-risk item 47). Full deterministic gate:
  1356 passed + 11 skipped.

- **Diagnostics report export and prefilled feedback issue (engineering review
  FEAT-17)**: the Tools page diagnostics card gains two buttons next to
  “Copy report” — “Save to file” and “Open feedback page” — enabled only after
  a report has been generated. “Save to file” opens the same
  elevated-permission file save picker as the config export (suggested name
  `diagnostics-<timestamp>.txt`) and writes through a new Core use case
  (`DiagnosticsReportExporter`) in UTF-8 without BOM — the same encoding as the
  logs and the config export — so the file is exactly the text shown on the
  page, masking state included; canceling the picker or a failed write
  produces no file and an honest message (the exclusive operation template
  folds the failure into the page info bar, and an unwritable target path
  means no partial file). “Open feedback page” builds a GitHub new-issue URL
  with a version-stamped title and the current report as the body
  (`DiagnosticsFeedbackLink`, a pure function) and opens it in the default
  browser — the tool itself sends nothing; the user reviews and submits in the
  browser, and the prefill follows the page's masking toggle. Because
  percent-encoded CJK reports quickly exceed browser URL limits, the body is
  proportionally shrunk until the link stays under a 6,000-character cap, with
  a marker pointing to “Save to file” for the full text. Nine new App tests:
  exported content equals the page text byte-for-byte with a no-BOM
  assertion, masking follows the toggle without re-querying, cancel/blank
  paths and a no-report state write nothing, a missing target directory folds
  into a message with zero writes, a busy rejection writes nothing, and the
  link builder round-trips title/body, truncates oversized bodies inside the
  cap, and still yields an openable link for an empty report; the XAML
  accessibility contract pins the two new automation IDs. Alongside the
  coverage gate run, `scripts/coverage.ps1` no longer runs its tests with
  `--no-build`: the solution-level build lands in the non-x64 output path
  (the `Directory.Build.props` x64 remap only takes effect at project level),
  so on a clean workspace — and therefore on a fresh CI runner — the test step
  could not find the test assemblies; each suite now builds itself and
  collection uses that same output. The interactive browser-jump check rides
  the open-risk item 8 / 36 batch.

- **Local game discovery with one-click add (engineering review FEAT-16)**: the
  game-priority page gains a “扫描本机游戏” (scan local games) action that
  read-only probes installed games and offers a checkbox dialog — scan and
  confirmation write nothing; the actual add goes through the existing batch
  entry (`GameSettingsService.AddGamesAndAntiCheats`, same validation,
  dedup, single atomic save and enabled-subscription reconciliation as
  “添加预设”, with High/High defaults). The Windows adapter
  `WindowsGameInstallationScanner` scans five sources in priority order — Epic
  manifests (`LaunchExecutable`), Steam libraries
  (`libraryfolders.vdf` + `appmanifest_*.acf`), WeGame / Riot directory
  conventions (`rail_apps` library layout expanded one level, infrastructure
  directories such as `common_apps` skipped), and the uninstall registry —
  the latter gated to process names present in the built-in preset catalog
  (conservative: it cannot tell ordinary software from games). Directory scans
  recurse up to depth 4 (LoL `Game\`, UE `Binaries\Win64\`, VALORANT
  `live\ShooterGame\Binaries\Win64\`), keep at most 8 largest executables per
  game root, skip reparse points, and filter installer / runtime / anti-cheat
  helper noise (empirical prefix list plus versioned-filename and “卸载”
  suffix rules, locked by tests and tuned against real Steam / WeGame
  installs). The Core use case `GameDiscoveryService` folds raw candidates
  through the shared `ProcessTargetPolicy` admission, dedups by process name
  case-insensitively (first occurrence wins, source order = priority), splits
  already-configured processes out, and refuses the whole fold (zero scanning)
  when the configuration is unusable (CFG-01). No-scan-result states are
  reported honestly; the page message separates addable / already-listed /
  rejected counts. Tests: Core +9, Windows +71 (parsers, noise filter,
  directory scan, uninstall gating, temp-dir end-to-end) plus one
  `GAMEOPTIMIZER_ITEST=1`-gated real-machine read-only smoke (gated skips
  10 → 11), App +7 plus accessibility-contract IDs for the new button and
  dialog; deterministic totals 1196 → **1283 passed + 11 skipped**, coverage
  ratchet green (Core 92.28%, Worker 83.83%). `scripts/coverage.ps1` now builds
  the four test projects instead of the solution — the slnx build passes a
  global `Any CPU` platform that Directory.Build.props cannot override, so the
  per-project `dotnet test --no-build` evaluation resolved `bin/x64/...` and
  missed the freshly built assemblies. Real-machine scan evidence (read-only)
  on a machine with Steam (CS2) and WeGame (NBA2KOL / CrossFire / Delta Force /
  VALORANT) put the actual main executables at the top of the candidate list.
  End-to-end on an isolated VM with seeded fake install info and manual dialog
  verification remain deferred (open-risk item 46 / item 8).

- **Automatic power-plan activation when configured games launch (engineering
  review FEAT-13)**: a fourth, independent WMI permanent subscription
  (`GameProcessLaunched` / `GameLaunchPowerPlanConsumer`, callback
  `activate-power-plan`) watches process **creation** for the configured games
  (`__InstanceCreationEvent WITHIN 5`, same `ProcessTargetPolicy` admission,
  `.exe` normalization, quote escaping and empty-list rejection as the other
  creation queries). It is **off by default**, has its own toggle on the
  Auto-Optimize page next to the exit-restore switch, and its lifecycle reuses
  the WMI-01 transactional replacement and WMI-02 completeness dispatch without
  touching the other three subscriptions; startup and post-import
  reconciliation plus scenario-profile switches cover it through the same
  paths, uninstall now precisely removes and re-verifies all four, and
  snapshots capture / restore it on the existing ownership rules. The callback
  is the minimal write per game launch: the game plan is activated only when it
  exists (fixed GUID) and is not already active — a missing plan is a
  `Skipped` (plan creation stays the power-plan switch's job), an
  already-active scheme writes nothing (the exit-restore's just-recorded
  previous scheme is never overwritten, so the two callbacks converge as
  "restore only when all exited, activate on any launch"), and the previous
  scheme is recorded with best-effort persistence before activation (a record
  failure degrades to a warning and still activates — exit-restore then falls
  back to the built-in "Balanced" plan). Enumeration / active-scheme query
  failures write nothing; an activation failure is logged and recorded and the
  next launch event retries — a failed activation never blocks the game. The
  Worker command shares the CFG-01 gate, maps "skipped = nothing to do" to exit
  code `0` and failed checks / writes to `1`, and appends one callback-wide
  (`target` empty, PID 0) row to `optimize-events.jsonl` rendered as
  "游戏启动激活 / 已激活" on the events page; the status page gains a row for
  the new subscription and the diagnostics report covers it (the exit-restore
  subscription stays outside the status page and the diagnostics /
  health-repair scope as previously recorded). Covered by 44 net new cases
  (Core 29 / App 6 / Worker 9); deterministic suite 1196 passed + 10 skipped →
  1240 passed + 10 skipped.

- **Interactive UI smoke: dialog paths, dark theme, no-clip probes and a CI
  channel (engineering review UI-03)**: the FlaUI / UIA3 suite in
  `tests/GameOptimizer.UiSmoke` now also drives the read-only dialog interaction
  paths — the game edit / preset / export / import dialogs and the Tools-page
  snapshot two-phase gating (confirm hidden before preview, invalidated by a
  selection or option change, two-phase delete of the suite-created snapshot
  only). The import path goes through the real file picker: after an on-machine
  probe established that the picker is a `#32770` child of the main window whose
  filename combo reports an empty UIA `ValuePattern` even when text is present,
  the suite fills the classic common dialog through its Win32 control IDs
  (`WM_SETTEXT` on the Edit under combo 1148, verified by `WM_GETTEXT`, then
  `WM_COMMAND IDOK`), keeping the UIA triple-filter as fallback. A fourth
  `dark-theme` scenario switches `AppsUseLightTheme` for the whole session and
  restores it, and the suite asserts nine “key explanation text must not clip /
  must not be squeezed vertical” probes (four auto-optimize card titles, four
  Tools card titles, the game-priority settings summary) in both window sizes;
  the auto-optimize card titles now wrap and carry stable automation IDs pinned
  by the XAML accessibility contract. Suite robustness fixes found by the runs:
  app-attach retries the `ERROR_PARTIAL_COPY` race, crashed scenarios no longer
  leave orphan processes, offscreen text probes scroll before measuring (the
  200%-scale Tools page footer previously measured 0x0 forever), ESC closes a
  dialog with bounded retries and a failed close skips subsequent dialog opens
  (prevents the app-level “Only a single ContentDialog” cascade), and the preset
  list / Tab-focus checks tolerate render races. `--expect-dpi-percent <N>` turns
  any real non-100% session into a hard DPI assertion (the suite never changes
  the system scale itself — the registry override was probed and does not reach a
  fresh PerMonitorV2 process without signing out). A new
  `.github/workflows/ui-smoke.yml` runs the suite on an interactive windows
  runner (manual + weekly schedule, evidence uploaded even on failure) without
  touching the default deterministic counts or the other workflows. Final
  four-scenario run on this machine: **382 + 342 + 383 + 344 = 1451 checks,
  0 failures**; non-100% DPI remains deferred on an appropriate machine
  (open-risk item 8).

- **Security static analysis and dependency-update automation (engineering review
  CI-03)**: a new `.github/workflows/codeql.yml` runs CodeQL over the C# sources
  (manual build mode with an explicit `dotnet build GameOptimizer.slnx -c Release`)
  on pushes to `main`, pull requests, a weekly schedule and manual dispatch, and
  uploads the SARIF to the Security tab — deliberately not a PR gate: the first
  scan's alerts are triaged there first (fixed / false-positive labeled per
  finding), and a gate upgrade is only considered after that baseline is cleared.
  The default query suite starts the baseline; enabling `security-extended` is
  deferred until that triage. A new `.github/dependabot.yml` opens update PRs for
  two ecosystems — NuGet (weekly; minor and patch grouped into one PR, majors
  separately) and GitHub Actions (weekly, all grouped) — against the centrally
  managed versions in `Directory.Packages.props`; Dependabot only raises the PRs,
  version bumps still follow the explicit-review rule (MAINT-01). The existing
  `build-release.yml` and `coverage.yml` are untouched. The remote first scan and
  the first week of Dependabot PR behavior are not yet observable from this
  machine (local commits are ahead of the remote) — registered as open-risk
  item 45.

- **Code coverage measurement and ratchet gate (engineering review TEST-05)**:
  `coverlet.collector` (central package management, `PrivateAssets=all`) is now
  referenced by the four deterministic test projects, so
  `dotnet test --collect:"XPlat Code Coverage"` produces one cobertura file per
  suite without changing the default run or its counts. `pwsh scripts/coverage.ps1`
  builds, collects, and merges the four files by `assembly + absolute source file +
  line` (a line hit by any suite counts once, branches take the maximum covered
  count) into per-layer coverage for Core / Windows / App / Worker, writes
  `artifacts/coverage/summary.md` + `summary.json`, and enforces a ratchet against
  `docs/development/coverage-baseline.json`: enforced layers (Core, Worker) may
  only hold or rise (tolerance 0.1 percentage points) and the script exits 1
  otherwise. Windows and App are recorded only, `tests/GameOptimizer.UiSmoke` never
  enters the denominator, and the `GAMEOPTIMIZER_ITEST=1` checks stay outside the
  deterministic denominator. First baseline (Release, local): Core 92.21%
  (4191/4545 lines, branches 80.31%), Windows 63.08% (1085/1720), App 21.58%
  (1845/8550), Worker 83.83% (425/507). A new `.github/workflows/coverage.yml` runs
  the gate on pushes to `main`, pull requests and manual dispatch and uploads
  `artifacts/coverage/` even on failure; `build-release.yml` is untouched. No
  product code or test was modified — the existing passed / skipped counts and
  assertions are unchanged. Blind spots (App page code-behind and XAML-generated
  code, gated Windows branches, branch-rate jitter across runs) are registered as
  open-risk item 44.

- **GUI state snapshot and rollback center (engineering review FEAT-12)**: the
  Tools page now has a snapshot card that creates, lists, inspects and verifies
  snapshots, previews a restore with `DryRun`, and only applies it after an
  explicit second confirmation; deleting a snapshot is likewise two-phase.
  Selecting another snapshot or changing “Include foreign” invalidates the
  pending confirmation, foreign IFEO values stay skipped by default, and the
  preview writes nothing. The App uses Core directly through
  `StateSnapshotLibraryService` over the existing `StateSnapshotService` / file
  store — it never launches the Worker process, and restore still runs only
  through the existing `StateSnapshotRestorer` paths (callback command lines are
  regenerated from the current Worker installation). The managed snapshot
  directory lists/deletes direct children only, gives same-second default names
  a numeric suffix, uses GUID-unique temporary files, and keeps the latest 10
  snapshots — the just-written file is never pruned, and pruned paths / pruning
  failures are logged by the App and Worker. Like the Worker commands (which now
  log their retention pruning), snapshots stay `schemaVersion: 1` and contain no
  user name or PID. Nothing is restored at startup and nothing is captured
  automatically before one-click / import / profile switch. The interactive
  full-path UI run and the isolated-VM restore / ACL evidence remain open
  (open-risk items 43 and 29).

- **Interactive UI automation smoke and accessibility contract tests (engineering
  review UI-02)**: a separate, elevated FlaUI / UI Automation suite
  (`tests/GameOptimizer.UiSmoke`, launched by `pwsh scripts/ui-smoke.ps1`) drives
  the real WinUI window through all seven pages at the default 1040×720 and narrow
  800×600 client sizes, then at 200% text scale and high contrast. It asserts
  navigation and page titles, accessible names, keyboard focus, key-control
  bounds (no horizontal clipping), toggle-state readability after refresh, busy
  disabling, the error InfoBar on an invalid preview path, and writes structured
  node evidence + screenshots under `artifacts/ui-smoke/` (never tracked). The
  suite is read-only, is deliberately not part of `GameOptimizer.slnx`, the
  deterministic test counts or CI, and restores the user's text scale / high
  contrast even if a previous run was force-terminated. The pages and navigation
  shell now expose stable automation IDs and accessible names, and deterministic
  XAML contract tests in `GameOptimizer.App.Tests` pin those IDs / names and the
  per-row accessible names for the priority and repair lists. Screen-reader
  narration, non-100% display DPI, dialog flows, dark theme and human visual
  design review remain manual.

- **Scenario profiles for one-click game / daily switching (engineering review
  FEAT-11)**: the Auto-optimize page can now save the current configuration as a
  named profile — the game / anti-cheat list plus the four switches (anti-cheat
  subscription, game-affinity subscription, exit-restore subscription, game power
  plan) — and switch between them in one click. Profiles live in a separate
  machine-level `%ProgramData%\GameOptimizer\profiles.json` (`schemaVersion: 1`)
  that only the GUI reads; each profile's snapshot is a `games.json`-shaped
  document written and parsed by the same store implementation, so there is still
  exactly one game-list schema. Switching is deliberately conservative: it first
  captures the live state into a built-in "previous" slot and backs `games.json`
  up as `games.json.Profile-<ts>.bak` (a failed backup cancels the switch), then
  applies the profile only through the existing paths — atomic settings save, the
  subscription `Enable` / `Disable` switches (an empty list still disables instead
  of writing an empty query) and the power plan's create / remove — and never
  writes IFEO values (IFEO stays driven by the game-priority page). A failure
  before the first system write leaves the system untouched; a failure afterwards
  is reported per step as a half switch with a retry button (the retry is
  idempotent), and the "current profile" marker is only recorded when every step
  succeeded. Profiles are capped (20), named (≤ 32 characters, no duplicate
  names), never switched on a timer, and a corrupt / unreadable `profiles.json`
  pauses switching instead of being treated as an empty catalog.

- **Read-only update checker on the About page (engineering review FEAT-10)**:
  a manual "check for updates" button and an opt-in (default off) once-per-process
  startup check compare the running version with the highest `vX.Y.Z` tag in the
  public GitHub Releases list. The check is a single unauthenticated `GET` with a
  10-second timeout that honors the system proxy and sends no machine identifiers
  (the `User-Agent` carries only the product name and version); drafts,
  prereleases, unparseable tags and non-`github.com` URLs are ignored, and
  network failure / timeout / unusable response degrade to a plain "cannot check"
  message without blocking startup or window close. It never downloads, installs,
  runs a background loop, or changes system state. The new-version text points to
  the release page and repeats the SEC-03 SHA-256 verification instructions
  (`SHA256SUMS.txt` + `Get-FileHash`). The startup preference is one machine-level
  app setting under `HKLM\SOFTWARE\GameOptimizer\UpdateCheck` (removed by the
  uninstaller's existing whole-key delete); a failed save reverts the toggle with
  a message.

- **Session view for the optimization-event log (engineering review FEAT-09)**:
  the read-only Events page now groups the tail of
  `logs\optimize-events.jsonl` into approximate "one game launch" session cards
  instead of a flat list. Grouping is a pure Core function
  (`OptimizationEventSessions`, rule version 1) that sorts events by timestamp
  (write order kept for ties), splits when the idle gap exceeds 120 s, and
  clusters targets *inside* each session; callback-wide rows (empty target)
  join the session they fall into. Each card shows the time range, the target
  names with success / skipped / failed counts computed from structured fields,
  and its rows newest-first. The page states the approximation in plain words
  ("about 2 minutes", rule version) and never parses Chinese messages, infers a
  game-end, or writes anything — no new system-write surface, no backfill of
  history beyond the read tail.

- **Automatic power-plan restore when configured games exit (engineering review
  FEAT-08)**: a third, independent WMI permanent subscription
  (`GameProcessExited` / `GameExitPowerPlanRestoreConsumer`, callback
  `restore-power-plan`) watches process **deletion** for the configured games
  (`__InstanceDeletionEvent WITHIN 10`, same `.exe` normalization, quote
  escaping and empty-list rejection as the creation queries). It is **off by
  default**, has its own toggle on the Auto-Optimize page, and its lifecycle
  reuses the WMI-01 transactional replacement and WMI-02 completeness dispatch
  without touching the two creation subscriptions. The callback only writes when
  **all** configured game processes are gone *and* the active scheme is this
  tool's fixed game GUID: it restores the scheme recorded before the game plan
  was activated, and falls back to the built-in "Balanced" plan when that record
  is missing, equal to the game GUID, deleted, or fails to switch (PWR-01
  semantics); process-enumeration, active-scheme-query and scheme-list failures
  are treated as "cannot confirm" and write nothing (keeping the game plan is
  safer than switching to an unknown scheme). The previous-scheme record is
  deliberately not cleared. No exact session tracking: crashes / forced kills
  that miss the event converge on the next game-start callback or a manual
  toggle. The Worker command shares the CFG-01 gate, maps "skipped = nothing to
  do" to exit code `0` and failed safety checks / writes to `1`, and appends one
  callback-wide (`target` empty, PID 0) row to `optimize-events.jsonl`. Startup
  and post-import reconciliation cover the third subscription, uninstall now
  precisely removes and re-verifies all three, and snapshots capture / restore
  it on the existing ownership rules. Covered by 55 net new cases (Core 39 /
  App 4 / Worker 12); deterministic suite 880 passed + 10 skipped → 935 passed
  + 10 skipped.

- **Conflict detection in the read-only diagnostics report (engineering review
  FEAT-07, detection half)**: the shared self-check report now classifies the
  content ownership of both WMI subscriptions against the current
  configuration — a structurally complete subscription whose WQL or callback
  command line was not written by this tool (a same-named foreign subscription,
  a stale version, or a callback pointing at a non-current Worker install) is
  reported as `Foreign` — and adds an **IFEO ownership section** that
  classifies every configured game process as Owned / Drift / Foreign / Missing
  (IFEO-01 semantics), listing conflict entries per process. The Worker
  `selfcheck` logs the same classifications (foreign subscriptions at Warning
  with their live single-line WQL and callback command line) and now also logs
  a same-name foreign power plan (PWR-01 fact) instead of reporting only
  "not created". **Conflicts are report-only**: nothing is taken over, renamed
  or deleted, and the repair plan (FEAT-05) keeps re-classifying against the
  live configuration instead of trusting a report's stored verdict. Unreadable
  configurations (CFG-01) skip classification explicitly instead of comparing
  against the fallback list. The signing / updater half of FEAT-07 stays
  registered as an open risk until a signing certificate exists (the SHA-256
  release manifest and verification instructions shipped with SEC-03). Covered
  by 16 net new cases (Core 7 / App 5 / Worker 4); deterministic suite
  822 passed + 10 skipped → 838 passed + 10 skipped.

- **Full system-state snapshot export / restore / verify with a CLI (engineering
  review FEAT-06)**: the Worker gains three subcommands around a versioned
  snapshot of every object this tool owns — `export-state [path]` captures the
  configuration load outcome (with the embedded `games.json` content when it is
  readable), the IFEO per-process value facts and ownership classification
  (including processes known only through `PerfOptionsBackup`), both WMI
  subscriptions' three-part completeness with their WQL and callback command
  lines, and the power plan's existence / name / active-scheme record; it writes
  a `schemaVersion: 1` JSON file (default
  `%ProgramData%\GameOptimizer\snapshots\state-<timestamp>.json`, inheriting the
  hardened directory ACL) atomically and read-only. `restore-state <path>
  [--dry-run] [--include-foreign]` re-applies the snapshot **only through the
  existing convergence paths** (IFEO set / remove with their ownership
  semantics, the WMI-01 transactional replace, power-plan create-or-update /
  remove, the atomic settings save): one item's failure never blocks the
  others, an item already matching the snapshot is a zero-write skip, unknown
  states on either side (snapshot-unknown or a failed live query) are
  conservatively skipped, foreign IFEO values are skipped unless
  `--include-foreign` is given, a settings restore backs the current file up as
  `games.json.Restore-<timestamp>.bak` first (a failed backup cancels the
  restore), and — the load-bearing decision — **the subscription callback
  command line is always regenerated from the current Worker installation while
  the WQL comes from the snapshot**, so a restore after upgrade / reinstall can
  never point a subscription at a deleted binary. `--dry-run` produces the full
  per-item `Planned` preview without calling any write interface, and
  `verify-state <path>` compares live state against the snapshot per section
  and exits `1` when anything differs or cannot be compared (the scriptable
  "did the machine return to the snapshot" check). The commands are not WMI
  callbacks: they write only `worker.log` and never touch
  `optimize-events.jsonl`. Covered by 47 net new Core cases (format / store
  round trip and the capture / verify / restore service incl. dry-run zero
  writes, foreign handling, old-callback non-resurrection and per-section
  failure isolation) and 23 net new Worker routing cases (argument shapes,
  flags, exit-code matrix); deterministic suite 752 passed + 10 skipped → 822
  passed + 10 skipped. Real-machine read-only evidence collected (export /
  verify / dry-run exit codes, mutated-snapshot divergence, usage errors); the
  real uninstall / reinstall restore sequence stays with the isolated VM
  (open-risk entry 29).

- **Health center / one-click repair (engineering review FEAT-05)**: the
  Tools page gains a closed loop around the read-only diagnostics report —
  diagnose → repair plan → per-item confirmation → execute → automatic
  re-check. "诊断并生成修复计划" re-runs the diagnostics fresh and derives a
  structured plan read-only; repairable findings (partial / drifted WMI
  subscriptions, data-directory ACL drift) map onto the existing convergence
  paths only — subscription repair goes through the two subscription
  refreshers (the WMI-01 transactional replace and WMI-02 completeness
  dispatch, including disabling a stale subscription whose target list has
  been emptied), ACL repair goes through a new `IDataDirectoryAclRepairer`
  port that delegates to the ACL-01 provisioner's validate → repair →
  re-inspect pass. Nothing is repaired automatically: plan rows ship
  unchecked, the execute command requires at least one explicit selection,
  every row shows the target, the problem, the intended action, the impact
  and the rollback story, and each item's outcome is reported verbatim (a
  failure never blocks the remaining selected items and a "still not
  hardened" re-inspection is never reported as success). Problems that
  cannot be auto-repaired — a missing Worker, an unreadable configuration
  (CFG-01), query-failed states, a same-name foreign power plan — become
  manual-guidance notes instead of repair items. A stale plan is safe by
  construction: execution re-verifies live state per item and writes nothing
  when the target is already consistent. 30 net new deterministic cases
  (Core 21 / Windows 3 / App 6); suite 722 passed + 10 skipped → 752 passed
  + 10 skipped. Real-partial-subscription and real-ACL-drift end-to-end
  sequences are pending isolated-VM evidence (open-risks entry 28).

- **Session coverage duration on the optimization-events page (engineering
  review FEAT-28)**: session cards and the statistics card's last-session
  line now show "覆盖约 N 分钟" — the honest "callback coverage window"
  (first-to-last event time delta of the session; FEAT-08's "no exact session
  tracking" boundary extends here: this is never presented as play time).
  Core exposes the delta as the read-only derived fact
  `OptimizationEventSession.CoverageDuration` (grouping sorts by timestamp so
  the value is structurally non-negative — clock rollback needs no negative
  handling); minutes are floored (never overstated), spans under a minute say
  "覆盖不足 1 分钟", and single-event sessions show nothing (kickoff decision:
  a lone callback carries no window information, so no misleading "约 0 分钟").
  Grouping rules are unchanged, so the FEAT-09 rules version stays 1. The
  event record, its writer and the file format are untouched — read-only
  presentation over the already-read tail. Core +3 / App +2 tests.

### Changed

- **Event log reads the tail block instead of the whole file (engineering
  review PERF-03)**: `JsonOptimizationEventLog.ReadRecent` walked the file
  from the start line by line keeping a queue of the last N lines (5 MB
  cap) and never looked at the rotated backup. It now reads backwards in
  8 KB blocks from the end, stops once it has maxCount+1 newlines (the +1
  guarantees that after discarding the truncated first segment enough
  complete line slots remain), decodes the accumulated bytes as one UTF-8
  string (multibyte characters spanning block boundaries stay intact),
  and splits lines with the same semantics as `StreamReader.ReadLine`
  (lone `\r` is no longer a line boundary — the writer only emits JSON
  lines, where control characters are escaped; recorded in the archive).
  When the current file holds fewer than maxCount line slots, the tail of
  the `.1` rotated backup is read to fill the request (`.2` and older stay
  out of scope for the recent-events panel). Parsing, the event model and
  the old-to-new order are untouched; the optional in-memory cache from
  the plan was deliberately not built (the tail read already costs
  O(window + one block) and cache invalidation would add cross-process
  freshness concerns). Timing on a ~5 MiB / 37000-line file:
  16 ms before, 1 ms after. Core.Tests +5 tail-read cases with three
  red-proof injections (relaxing the stop rule, decoding blocks
  independently, removing the `.1` supplement each turned the matching
  cases red; restored green).

- **Game scanner split by source, cancellable with progress (engineering
  review SCAN-02)**: the 784-line `WindowsGameInstallationScanner` is now a
  source-aggregating coordinator plus five per-source partial files (Epic,
  Steam, WeGame/Riot launcher directories, uninstall registry with the
  Battle.net/GOG vendor-marked sources, and the shared game-directory walk
  with the noise filter), every member carried over verbatim. The Core
  interface gains `Scan(CancellationToken = default,
  IProgress<GameScanProgress>? = null)` — cancellation is honored between
  sources and per directory inside the walk, an `OperationCanceledException`
  propagates (it is neither recorded as a source error nor swallowed by the
  per-item fallbacks), and progress is reported once per completed source in
  the fixed source order, including failed sources (0 candidates, no gaps).
  The Core call surface (`GameDiscoveryService`) compiles and behaves
  unchanged via the default parameters, `GameScanResult` / candidate
  validation / dedup are untouched, and the existing scanner matrix passes
  zero-modification (SCAN-01 boundary tests only mechanically move their
  source lambdas to accept the token). Windows.Tests +8 cancellation /
  progress cases with three red-proof injections (removing the OCE rethrow,
  the OCE filter in the walk, or the between-source check each turned the
  matching cases red; restored green). Timing record on a synthetic tree
  (60 game roots, ~960 directories / 2160 executables): 725 ms for the full
  walk. Streaming the discovered items into the App UI is deliberately not
  done in this behavior-preserving round (left for a feature task).

- **Version formatting has a single implementation (engineering review
  MAINT-16)**: `ProductVersion` gains `ResolveFor(Assembly?)` as the only
  holder of the three-part format rule and fallback chain; `Resolve()` is a
  thin shell over it. Six same-shaped copies converged onto it — Worker
  `--version` (`CommandRouter.GetVersion` via `ResolveFor`, pinning the
  Worker-assembly semantics the plan reserved), the App startup log line,
  the update-check User-Agent, the About page's current version, and the
  tools-page feedback URL version. Each site keeps its own assembly as the
  version source (unchanged), only the formatting is shared; the About /
  tools pages' unreachable `null → "未知"` branch (compiled assemblies always
  have versions) is folded into the shared chain. `Worker --version` output
  still equals `ProductVersion.Resolve()` in production and the release
  chain's stdout comparison semantics are untouched. Worker.Tests version
  assertion now targets the single source; Core.Tests adds three
  ProductVersionTests. Version sources and release scripts untouched.

- **Atomic writes flush to disk before the replace (engineering review
  SET-05)**: the four atomic writers — `games.json` (SET-03 write unit),
  `profiles.json` (SET-04), the state-snapshot file store and the external
  text exporter (`AtomicTextFileWriter`, FILE-01) — created their unique temp
  file with plain `File.Create` and replaced the target without any
  flush-to-disk call. NTFS only journals metadata, so a power-loss window
  could leave a new directory entry whose content is zero bytes or truncated
  — exactly the machine-level config, scenario profile or recovery snapshot a
  later read would choke on. All four writers now share one Core.IO primitive
  (`DurableFile`): the temp stream is opened with `FileOptions.WriteThrough`
  and `Flush(flushToDisk: true)` (FlushFileBuffers) completes before the
  handle closes and the replace begins, so the temp file's content is on disk
  before it can become the target. Lock / backup semantics (SET-03), temp
  naming, retry windows and cleanup-on-every-outcome are unchanged; the
  existing atomic-write / config-write-lock / snapshot matrices stay green.
  Actual power-loss behavior cannot be proven deterministically — the claim
  is limited to "the flush call exists before the replace" and stays a
  conditional item in the open-risk register.

- **Uninstall exit codes now reach the caller (engineering review INS-04)**:
  `$INSTDIR\Uninstall.exe` is a separately compiled NSIS launcher
  (`src/Installer/GameOptimizer.UninstallLauncher.nsi`) instead of the
  uninstaller NSIS writes. The default two-process uninstaller copies itself to
  `%TEMP%` and its outer process always exits 0, so a failed cleanup
  (`Worker uninstall` exit 1) was reported as success to scripts and silent
  uninstalls. The real uninstall logic is unchanged and still generated by
  `WriteUninstaller` as `$INSTDIR\UninstallCore.exe`; the launcher forwards
  `/S` / `/FORCE`, runs the core in place with `_?=<install dir>`, propagates
  its exit code, and only after a successful core run removes the directory
  that is left with the launcher itself (single-process mode cannot delete the
  running launcher). A failed cleanup keeps every program file, the uninstall
  registration and the shortcuts (INS-01 semantics untouched). The local build
  and CI compile the launcher before the main installer. Verified end-to-end on
  this machine: install → injected Worker failure → `/S` returns 1 with all
  files kept → retry returns 0 with the directory removed; `/FORCE` returns 0
  and removes the directory; install paths containing spaces included.

- **AGENTS.md feature constraints 11–15 collapsed to index form (documentation
  audit 2026-11-22; direction A of the DOC-04 follow-up decision, registered in
  dev-spec)**: each feature constraint (FEAT-08 / FEAT-11 / FEAT-10+NET-01 /
  FEAT-12 / FEAT-13) now carries a one-sentence conclusion, the decision IDs and
  links to the specialized document that owns the full contract, making
  system-integration.md / data-and-migrations.md / architecture.md the single
  normative home; the two facts that lived only in AGENTS.md (non-`github.com`
  release URLs are dropped from the update check, and `StateSnapshotFileStore`
  is the only snapshot-file writer) migrated into those documents first. Frozen
  core constraints 1–10 stay verbatim and the file shrinks from 46,662 to
  41,197 bytes. CONTRIBUTING's suite-role restatement collapsed to a pointer on
  the same decision. The doc gate gained two checks: a hard reconciliation of
  docs/README.md round-row status against the round plan's own status header
  (archived plan rows must say 已归档), and a non-fatal hint when a live
  document's 最后核对 / 更新于 stamp is older than its last commit.

- **The installer's /FORCE uninstall now warns about the IFEO takeover
  backup (engineering review INS-03)**: both the silent DetailPrint trail and
  the interactive cleanup-failure MessageBox now state that
  `HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup` is destroyed along with the
  registry key, so externally owned IFEO values (including their original
  types) can no longer be restored. The two-step data-directory hardening
  keeps its shape with the provisioner-convergence rationale documented at the
  site (NSIS has no create-directory-with-descriptor primitive and the
  installer window has no concurrent writer), and the NSIS SID literals are
  pinned against the `DataDirectoryAclBaseline` single source via a new
  constant-comparison assertion in the batch1 acceptance script (executed with
  VM-04). Text/comment-only change; makensis compiles clean.
- **Startup maintenance orchestration extracted to a testable service
  (engineering review MAINT-11)**: the ~130 lines of import/migrate/reconcile
  folding that lived as private static methods on the `Application` class moved
  to an App-layer `StartupMaintenanceService` (constructor-injected use cases +
  a candidate-probe delegate seam); the composition root keeps only wiring, the
  MIG-01 ordering and the pre-window synchronous import (decision kept and
  honestly reworded: the import can wait up to the SET-03 bounded 5 s lock
  window, now visible as an elapsed-time log line). The reconciliation outcome
  wording is single-sourced from the coordinator's `FailureNotes()` /
  `ChangedNotes()` (failures moved to Error level with the same wording as the
  page paths; the per-subject "unchanged" lines and the startup prefix remain
  registered deliberate differences). App +7 folding-matrix tests.
- **Risk-register housekeeping (docs maintenance)**: open-risks entry 6
  (silent uninstall keeps user data) moved to the accepted table — closed by
  VM-03's explicit `/SD IDNO` semantics, with its "document it" disposition
  now complete (the user guide gains a silent-uninstall keep-data note, and
  the acceptance record's observation 4 and the VM-03 archive are annotated);
  entry 52's ui-smoke part is satisfied by UI-03's unlocked-session rerun
  (exit 0, all four scenario groups, dialog paths included — FEAT-19 archive
  annotated), leaving only the isolated-VM dual-game evidence; entry 14's
  stale "when SET-02 starts" trigger is corrected (SET-02 closed 2026-10-24
  without covering the unreadable-config import/save question —
  re-evaluation now rides the next config-write-surface review); entry 33's
  part ① records VM-02's SYSTEM-context evidence (`migrate-wmi` and the two
  optimize callbacks exit 0 with no DLL-load exceptions), leaving the SYSTEM
  uninstall path and `MessageBoxW` open. Docs-only.

- **The uninstaller's keep-data silent semantics are now explicit (engineering
  review VM-03)**: the uninstaller's final "also delete user configuration
  and logs?" dialog had no `/SD` switch, so silent uninstallation (`/S`)
  implicitly answered "No" through the `MB_DEFBUTTON2` button order — the
  semantics depended on a button-position detail that a future re-ordering
  could silently flip. The dialog now carries `/SD IDNO`: silent uninstall
  always keeps user data (`%ProgramData%\GameOptimizer`), matching the
  interactive default and the copy's recommendation; interactive mode is
  unaffected (deletion still requires an explicit "Yes") and `/FORCE` still
  only overrides the failed-cleanup file retention. The installer compiles
  with the same warnings as before (compile-verified against HEAD). The
  batch1 §7 / batch6g scenario re-verification runs with the next isolated-VM
  acceptance round (destructive batches stay off the dev machine — open-risk
  entry 54), and the CI-runner evaluation is on record: batch1 (silent
  install → selfcheck → silent uninstall) is runner-feasible pending a
  first remote run, batch5/7's WMI-service-stop injection stays manual for
  now (runner-agent reporting risk), and runner batches would never substitute
  for the isolated-VM snapshot acceptance.

- **Coverage ratchet now judges branch coverage (engineering review CI-06)**:
  the pipeline collected `branchRate` into the baseline but only judged
  `lineRate`, so branch regression was invisible. Three back-to-back runs on
  one commit tree measured the real jitter: Core branch coverage swings
  ±0.14 pp (1741↔1744 of 2105) because race-dependent tests (LOG-02
  three-process append, SET-03 concurrent saves, LIFECYCLE-01 lock timing)
  decide whether individual branch arms execute — line coverage has no such
  jitter. Enforced layers (Core / Worker) are now judged on **both** metrics:
  line tolerance stays 0.1 pp, branch tolerance is set to the measured value
  0.25 pp (~1.8× the observed spread). The baseline was re-recorded via an
  explicit `-UpdateBaseline` (Core rose on both metrics; Worker's line rose
  and its branch floor was manually kept at the recorded 81.02 so no enforced
  value was lowered). Red-path drills verified exit 1 with distinct
  line / branch messages; the collector and merge algorithm are untouched.
  Windows admission was evaluated and declined for now — jitter is zero and
  its suite runs by default, but its current line/branch rates sit below the
  recorded 2026-11-07 values (the layer grew 22%), so enforcement would
  require a baseline downshift; revisit when it recovers. App stays
  recorded-only (XAML-generated code denominator unchanged).

- **GamePriorityPage's every-navigation reload is now a pinned decision
  (engineering review UI-04)**: the game-priority page re-queries the full
  status (six status cards plus per-game IFEO facts) on every navigation,
  while the status and tools pages deliberately refresh only on first load.
  The divergence was undocumented; the decision is now explicit — the
  priority page's reload stays, because external drift (IFEO values,
  subscriptions and power plans can be changed by games, other tools or the
  user) is exactly what the page exists to reflect, and the reload serializes
  through the ViewModel's exclusive-operation runner so there is no
  concurrency risk. A three-line intent comment documents this at the Loaded
  wiring, and a source-contract test (2 cases, same evidence style as the
  XAML accessibility contract) locks both sides: the priority page without a
  guard and with the pinned intent, the other two pages keeping their guard.
  No query semantics changed.

- **Page and dialog presentation boilerplate converged onto base classes
  (engineering review UI-03)**: `ToVisibility` existed as three byte-identical
  private copies across pages and `ShowError` as four same-shaped copies
  across dialogs (each setting the dialog's ErrorText). All seven pages now
  inherit `AppPageBase` and all five dialogs inherit `AppDialogBase`: the
  boolean-to-visibility fold lives once as a protected instance member (an
  x:Bind function binding requires an instance method), and `ShowError` lives
  once while each dialog wires its XAML-generated private ErrorText field to
  the base with a one-line `AttachErrorText(ErrorText)` call (an unattached
  dialog fails loudly with a descriptive exception instead of a null
  reference). Two mechanical constraints are pinned in the base-class docs
  and the task record: the XAML root element must be the base type itself
  (otherwise the generated `.g.i.cs` base clause conflicts, CS0263), and the
  base classes stay in the root `GameOptimizer.App` namespace (P2 red line).
  No binding behavior, copy or layout changed — App.Tests pass
  zero-modification (267) and the interactive ui-smoke passed all four
  scenario groups (exit 0, dialog paths included).

- **Five overlong methods split stepwise into private methods (engineering
  review MAINT-09)**: five Core methods of 97–128 lines each mixed several
  responsibilities in one body — the legacy-settings import pipeline (discover
  → trust-split → merge → save → backup), the running-game affinity
  orchestration (per-game policy resolution interleaved with per-process mask
  writes), the scenario-profile switch (a ten-step orchestration with three
  repeated result constructions), the game-exit power-plan restore and the
  one-click optimization (five step closures inlined). Each is now an
  orchestration body plus verbatim-moved private methods (import:
  `SplitByTrust` / `CollectPendingSources` / `MergeCandidates` / `BackupConsumed`;
  affinity: `ResolvePolicyForGame` / `FindRunningProcesses` / `ApplyMaskToProcess`;
  switch: `SavePreviousSlot` plus a `SwitchOutcome` factory; exit restore:
  `ConfirmAllGamesExited` / `RestorePreviousSchemeOrFallback`; one-click: five
  step methods). Shared accumulators pass as parameters (the hybrid-resolution
  cache by `ref`), "already reported and skipped" is expressed as a null-return
  sentinel, and no judgment order, warning text or return semantics changed —
  the untouched SEC-02 / FEAT-15 / FEAT-19 / FEAT-11 / FEAT-08 / OC-01 contract
  matrices lock the equivalence. No new types, no public-API change; the
  SET-03 / WMI-01 / PWR-01 call sites stay in the orchestration layers.

- **Four WMI subscriptions collapsed onto one descriptor implementation
  (engineering review MAINT-06)**: the anti-cheat, game-affinity, game-exit
  (FEAT-08) and game-launch (FEAT-13) subscription services exposed identical
  Enable / Disable / Inspect / BuildQuery / BuildExpectedQuery / SelectTargets
  shapes differing only in fixed names, query event kind, target predicate
  (± FEAT-19 participation) and message text — and the four refreshers plus
  ScenarioProfileService's four apply methods were line-for-line clones. All
  variation points now live in a statically-registered `SubscriptionDescriptor`
  per subscription, consumed by one generic
  `DescriptorSubscriptionService` / `DescriptorSubscriptionRefresher`; the
  four service/refresher pairs become thin façades and the four apply methods
  one-liners over one shared toggle implementation. Public signatures and every
  user-facing string are byte-identical — the untouched WMI-02 / FEAT-08 /
  FEAT-13 / FEAT-19 / FEAT-14 / FEAT-11 contract matrices and App toggle cases
  lock the equivalence, and a fake-subscription smoke suite (8 cases) proves a
  fifth subscription needs only a descriptor registration plus a façade. No
  runtime-dynamic registration, no config data, no FEAT-21 policy bits.

- **games.json codec extracted from the settings store (engineering review
  MAINT-08)**: `JsonGameSettingsStore` was Core's only god-class candidate
  (856 lines at review time). The pure codec face — schemaVersion reading,
  entry mapping/validation, legacy-array parsing and serialization — now lives
  in the internal `GameSettingsJsonCodec`; the store keeps only the SET-03
  write unit (lock / backup / replace), migration orchestration and
  load-outcome folding. Method bodies moved verbatim with signatures unchanged
  (only internal visibility widened where the store still calls in), and every
  caller keeps referencing `JsonGameSettingsStore`'s unchanged members through
  thin forwarders — FEAT-03 export/import, FEAT-11 embedded profiles and
  FEAT-12 snapshots see no difference, locked by the unmodified
  `JsonGameSettingsStoreTests` and all reuse-face matrices.

- **File I/O retry pipeline converged into one shared implementation (engineering
  review MAINT-07)**: the bounded-retry read, atomic replace, sharing-conflict
  classification, own-temp-file cleanup and product-version resolution each
  existed as private byte-identical copies across six files
  (`JsonGameSettingsStore`, `JsonScenarioProfileStore`, `AtomicTextFileWriter`,
  `ReliableFileAppender`, `DiagnosticsService`, `StateSnapshotCapture`). They
  now delegate to the shared `RetryableFile` (Core, `GameOptimizer.Core.IO`)
  and `ProductVersion.Resolve` (Core root). Retry windows, the conflict
  classification (Win32 sharing / lock violations via the low 16 bits of
  `HResult`) and failure semantics are unchanged — locked by the untouched
  SET-03 / FILE-01 / LOG-01 / LOG-02 contract matrices, including the
  three-process race test. `games.json.lock`, rotation / backup / `.Invalid`
  naming contracts stay untouched; no generic "file transaction framework" is
  introduced. The shared piece gained 13 direct tests (retry-window bounds,
  non-conflict failures never retried, source- vs target-held direction
  verified with a Win32 probe, self-cleanup).

- **CI action versions unified (engineering review CI-05)**: `build-release.yml`,
  `coverage.yml` and `ui-smoke.yml` moved to `checkout@v7` / `setup-dotnet@v6` /
  `cache@v6`, the same generation `quality.yml` / `codeql.yml` already use —
  the two-generation drift inside one repository is gone. `upload-artifact@v4`
  stays (it is the only version used anywhere, no drift). The release-chain
  command sequence stays maintained side by side with `build-winui.ps1` by
  decision: CI needs per-project trx naming, warn-as-error, step-output version
  passing and root-level setup artifacts that would force a rewrite of the local
  script; `build-release.yml` now documents the sync responsibility explicitly.

- **First analyzer rule batch enabled (engineering review CI-07)**: 27 curated
  CA18xx performance/correctness rules are elevated to warnings in
  `.editorconfig` and therefore flow into the CI `-warnaserror` gate —
  analyzer diagnostics are now machine-enforced, not only compiler warnings.
  Batch 1 contains only rules whose fix is behavior-equivalent in every
  context (const-ification, `Array.Empty`, property-instead-of-LINQ-count,
  char overloads, `TryGetValue`, …); non-equivalent fixes (CA1822 conflicts
  with the x:Bind instance-method red line, CA1848 logger restructuring,
  CA1851/1852/1859, CA1862 culture semantics) are deliberately left for
  later batches. The stray `java` file-extension entry in `.editorconfig`
  was removed. No warning-suppression allow-list entries exist.

- **Documentation index and doc-gate governance tightened (docs maintenance)**:
  the two closed review-round plans moved to `docs/archive/`, and
  `docs/README.md` now presents three grouped tables (current documents / task
  records / history and archive). The duplicate document map in `AGENTS.md`
  was removed in favour of a single pointer, and its ACL line now reads
  `Users read + execute (no write)`. `dev-spec`'s test-baseline table regained
  its missing separator row and the 11-K-character single line became per-suite
  counts plus a total; the coverage columns now state they are ratchet floors,
  not measured values. Cross-round duplicate task identifiers (`MAINT-06`,
  `UI-03`) are registered in the task-record index with a per-file note instead
  of renaming closed records. The Defender guidance lives once in the user
  guide (README keeps a summary and a link). `check-doc-links.ps1` additionally
  fails on a table header without a separator row, a review round whose
  `INDEX.md` is not listed in `docs/README.md`, a closed plan left in `docs/`,
  and any new cross-round identifier reuse. No product code, configuration or
  system behavior changed.


- **AGENTS.md restructured into "frozen constraints + current red lines + a specialized-doc
  index" (engineering review DOC-04)**: the file shrinks from 90,076 to 41,140 bytes
  (−54.3 %) while the 14 frozen architecture constraints, the Wide Exception Catch norm and the
  change-completeness rules are kept verbatim. The sections the specialized documents already
  own are dropped instead of duplicated — module architecture, the project-structure detail
  tree, the Worker quick reference, the domain-constants table, the git workflow and the
  historical pitfall narratives — and every removed fact now has exactly one authoritative
  home: the stable-identifier (`KnownIdentifiers`) table moved to system-integration.md, which
  also gains the CONC-01 / RES-01 / TEST-03 adapter-seam facts and the "snapshot commands are
  maintenance commands and never write the event log" rule; architecture.md gains the App
  packaging facts, the multi-file publish layout rationale, the toggle-backfill rule, the
  DI-container disposal note and the missing key-file rows; data-and-migrations.md gains the
  elevated-app file-picker note; testing-and-vm-acceptance.md gains the
  `CopyLocalLockFileAssemblies` note. The XAML / UI-thread pitfalls stay in AGENTS.md as
  one-line current red lines linking the archived P2 / P5 reports. Docs-only change; the
  per-item zero-loss mapping lives in the [DOC-04 task record](docs/development/review-tasks/2026-11-07/DOC-04.md).
- **Local scratch / temp residue removed and the VM-acceptance tooling is now
  a single copy (engineering review MAINT-06)**: the superseded pre-migration
  copy of the VM-acceptance tooling (`scratch/vm-acceptance` — the authoritative
  copy lives in `scripts/vm-acceptance`, whose README documents the deliberately
  un-adopted early batch6 / 6c–6f uninstall iterations) and all stale local
  `temp/` residue (the 322 MB pre-reinit WPF layout backup, the PERF-01 and
  SET-03 probe projects, the RyTuneX third-party clone, the legacy PowerShell /
  WPF-era scripts, registry and powercfg dumps, and the superseded user-guide
  PDF / PNG) were deleted from the local workspace — none of it was ever
  tracked by git, so the repository content is unchanged and no hygiene-gate or
  `.gitignore` rule needed to be added (verified: full scan + self-test pass).
  The only-evidence directories `scratch/vmevidence/` (VM-01 batch transcripts)
  and `temp/vmevidence/` (VM-02 raw evidence, still the live output directory
  of the batch scripts) are kept untouched, and the VM-01 acceptance record's
  evidence pointer now names the actual location. The acceptance harness was
  rebuilt with 0 warnings / 0 errors at the cleaned single-copy path and its
  read-only `inspect` subcommand ran successfully (exit 0, no system writes).

- **The main window has a minimum size**: the default overlapped presenter now
  enforces `PreferredMinimumWidth` / `PreferredMinimumHeight` of
  820 × 640 physical pixels — about an 800 × 600 client area at 100% scale, the
  narrow layout covered by the UI smoke — so the window can no longer be
  shrunk to an unreadable size.

- **Game power plan renamed and its processor ceiling pinned to 100%**: the plan
  is now called `鱼腥味的游戏专用电源计划`. Ownership is unchanged — the fixed
  GUID `af527407-532b-4391-90c8-5e943dd66c90` identifies the plan, and the name
  is used only for creation, renaming back and the same-name conflict report.
  The AC / DC matrix grows from 11 to 12 settings: maximum processor state is
  now written as `100 / 100`, closing the one real gap against the installed
  `Driver Booster Power Plan`. The plan is duplicated from the built-in High
  Performance template, whose maximum processor state is 99% on this machine
  (registry AC / DC `0x63`), which disables Turbo; the other Driver Booster
  deviations (never sleeping / turning the display off, 100% brightness,
  gentler USB suspend and processor thresholds) are power / display trade-offs
  rather than gaming performance and were deliberately not absorbed. Both
  columns are still written unconditionally and per-item failures stay
  best-effort warnings.

- **Second-round UI copy polish**: the status settings summary is a single line
  without parentheses and no longer repeats “games.json 不存在（已回退内置默认列表）”
  when the file is simply missing; the empty snapshot list relies on its own
  empty-state text instead of duplicating it in the status line; the
  Auto-optimize action now reads “立即优化游戏相关性” (matching the documented
  “游戏 CPU 相关性” wording instead of the jargon “亲和性”); the About author
  line reads “鱼腥味 / vdavidyang”; and the Optimization-events header is
  shortened while keeping the approximate idle-window grouping note.

- **Cleaner primary UI copy and a Chinese desktop shortcut name**: the Status,
  Auto-optimize, Game-priority, Tools, Log and About pages no longer repeat
  implementation jargon in labels and descriptions — parentheticals such as
  “WMI 订阅”, “交流 / 电池”, “只读” and the filter / consumer / binding
  completeness details are gone, WMI cards only surface a query failure reason,
  and the Auto-optimize cards rely on their switch state instead of a duplicate
  status paragraph. The About page drops the top “打开 GitHub 主页” button (the
  project link is now a hyperlink under the disclaimer), hides “取消检查” unless
  a check is actually running, and shortens the unchecked-update text. The
  installer creates the desktop shortcut as “鱼腥味的游戏优化工具箱” (the old
  `GameOptimizer.lnk` is removed on upgrade, and both names are cleaned on
  uninstall).

- **The update check is asynchronous end to end and can be cancelled
  (engineering review NET-01)**: `IReleaseFeed` / `UpdateCheckService` now expose
  `Task`-returning ports with a `CancellationToken` instead of a synchronous call
  that blocked a thread-pool thread on `SendAsync(...).GetAwaiter().GetResult()`.
  The GitHub adapter uses the native async path with `HttpClient.Timeout`
  disabled and a 10 s deadline linked to the caller's token, so a caller
  cancellation is reported as the new `Canceled` outcome while the deadline stays
  `Timeout`; a pre-cancelled token sends no request at all. The About page awaits
  the use case directly (no `Task.Run` for I/O) and gains a "取消检查" button that
  is enabled only while a check is running; cancelling restores the buttons and
  shows "已取消更新检查" as a non-failure message, while the startup check stays
  opt-in, once per process and deliberately not registered with
  `UiBusyTracker` (a check can never defer window close). The `HttpClient` is
  built over its handler with `disposeHandler: true`, so disposing the feed also
  disposes the handler. No `.GetAwaiter().GetResult()` / `.Result` / `.Wait()`
  remains on the update path. Covered by 7 net new deterministic cases
  (Core 3 / App 1 / Windows 3); deterministic suite 1148 passed + 10 skipped →
  1155 passed + 10 skipped. A real unauthenticated GET against the public
  Releases API (5.9 s, mapped to `InvalidResponse` because the only published
  release is tagged `main`) and a real mid-flight cancellation (208 ms) were
  observed on this machine; the interactive cancel button / window close and the
  offline / proxy paths are unevidenced (open-risks entry 36).

- **Battery-aware game power plan and read-only hardware awareness (engineering
  review PWR-04)**: the game power plan's 11 settings now have separate AC and DC
  values with a single Core-owned matrix (`GamePowerPlanSettings`). The AC column
  keeps the previous performance-first values; the DC column uses the Windows
  Balanced battery defaults for 10 of the 11 settings (the heterogeneous-thread
  policy stays identical on both columns because hybrid semantics are still
  unverified), so a laptop on battery no longer pins the maximum processor state
  or turns USB power saving off. Both columns are always written unconditionally —
  Windows selects the column by supply state, so an unknown supply never skips a
  column, and per-setting failures remain warnings that do not prevent the plan
  from being created or activated. A new read-only `ISystemHardwareInspector`
  (`GetSystemPowerStatus`, `GetLogicalProcessorInformationEx`,
  `GetActiveProcessorCount` / `GetActiveProcessorGroupCount`,
  `GetProcessAffinityMask`) feeds the status page (two new cards: AC / battery
  supply and processor topology), the diagnostics report (`[供电状态]` with the
  AC / DC matrix summary and `[核心拓扑]`) and `selfcheck` (`selfcheck[供电状态]` /
  `selfcheck[核心拓扑]`); AC / battery / unknown, battery charge, P/E core counts,
  EfficiencyClass, processor groups and the current affinity are shown as facts,
  a failed query shows "unknown" instead of guessing AC or non-hybrid, and CCD
  count is explicitly reported as unknown because Windows has no public query API.
  The frozen SYS-01 behavior is untouched: the anti-cheat last-core binding,
  the game clear-bit-0 rule and the conservative >64 logical-processor refusal
  are unchanged, and topology is presentation-only. Verified on this machine
  (AMD Ryzen 7 5800H, 16 logical processors, one EfficiencyClass, laptop on AC):
  the probes matched the hardware, and a real `PowerPlanAdapter` run against a
  temporary duplicated scheme wrote and read back all 9 writable AC / DC values
  as expected; the two core-parking DC values (25 / 0) are rejected by this AMD
  firmware with Power API error 13 and are reported as per-setting warnings.
  Hybrid hardware, an actual battery discharge and the new cards' visual
  appearance are pending (open-risks entry 42).

- **CI pipeline hardening (engineering review CI-02)**: the release workflow now
  caches `~/.nuget/packages` with a key derived from `global.json` and
  `Directory.Packages.props` content hashes (OS-prefixed `restore-keys` keep the
  cache useful after version bumps; a miss still restores fully, so correctness
  never depends on the cache), caps the build job at 60 minutes, and writes one
  trx per test project, uploading `test-results` as a 7-day artifact only when the
  job fails. NSIS is pinned to Chocolatey `3.13.0` (`--no-progress`) so upstream
  package upgrades cannot silently change installer output; the installed
  directory is deliberately not cached, and coverlet coverage was evaluated and
  not adopted (no consumer or threshold yet). The workflow passes `actionlint
  1.7.12`; locally the exact CI commands keep the suite at 880 passed + 10 skipped
  and produce four `Completed` trx files, while a temporary failing probe produced
  a `Failed` trx and exit code 1 before being removed. The GitHub-hosted
  `workflow_dispatch` verification (cache hit, artifact upload, duration
  comparison) is pending: the configured origin tracks an unrelated 2025 history
  and git transport is unavailable (open-risks entry 34).

- **`StateSnapshotService` split into capture / verify / restore collaborators
  (engineering review MAINT-05)**: the 1,066-line class becomes a 90-line facade
  whose constructor and six public methods keep their exact signatures (the Worker
  snapshot commands and every caller stay untouched). Capture, verification and
  restore move to the internal `StateSnapshotCapture`, `StateSnapshotVerifier` and
  `StateSnapshotRestorer` classes; the live-state reads shared by verify and restore
  (IFEO facts, fact comparison, power-scheme enumeration) and the embedded-settings
  parser move to `SnapshotLiveState` and `SnapshotSettingsContent`. `Verify` and
  `Restore` can now be exercised independently for FEAT-05 rechecks / FEAT-11
  reuse. `StateSnapshotServiceTests` passes with zero modifications (35 cases,
  including the three FEAT-06 invariants: callback regenerated from the current
  install, conservative skips on unknown states, settings backup failure cancels
  the restore), the full suite stays at 861 passed + 10 skipped, and a string-literal
  comparison shows no runtime text change.

- **`CommandRouter` split into a command table and two collaborators (engineering
  review MAINT-04)**: `CommandRouter.cs` drops from 811 to 327 lines. Diagnostic
  report rendering moves to `SelfCheckReportLogger`, which consumes the structured
  `DiagnosticsReport`, writes the same eight sections at the same levels, and can be
  tested directly (4 new Worker tests cover branches the router tests did not). The
  FEAT-06 snapshot commands move to `StateSnapshotCommandRunner`; the six fixed
  commands are now a command-name → handler table whose single `RunFixedCommand`
  guard validates "the command only", replacing five duplicated `args.Count` checks.
  `WorkerExitCodes`, `IWorkerUseCases`, `WorkerCommands` (frozen literals) and
  `WorkerLogFormat` live in their own files. The exit-code contract is unchanged
  (0 / 1 / 2, including the multiple meanings of 1): the existing 71 Worker tests
  and the exit-code matrix pass with zero modifications, and the original log
  literals were compared verbatim against the extracted renderer. No VM evidence
  item was added; the local CLI exit-code matrix passed against the Release build.

- **One binding-query surface and an honest deletion name (engineering review
  WMI-03)**: every `__FilterToConsumerBinding` enumeration — the inspector's
  exact-pair existence check, the legacy finder's bound-filter resolution and
  "still referenced" check, and the transaction path's binding cleanup — now
  goes through `WmiSubscriptionBindings` (one `SELECT`, one `__RELPATH`
  suffix-ignoring-case match, one disposal discipline; callers still supply the
  30-second `WmiNamespaces` scope). The raw store no longer calls back into the
  orchestration layer: `WmiSubscriptionOperations` keeps composing the store,
  but `WmiSubscriptionStore` uses the shared helper directly, so the dependency
  stays one-way. `IWmiSubscriptionStore.DeleteBinding` is renamed to
  `DeleteBindingsReferencing`, matching what its four production call sites
  actually need — delete every binding referencing **either** object; the
  exact-pair question is now answered only by `WmiSubscriptionBindings.Exists`.
  Behaviour is unchanged: the existing WMI-01 failure-injection matrix and all
  Windows cases pass with assertions untouched (only the in-memory store double
  follows the renamed member and its real "either reference" semantics), one
  real-WMI read-only inspector check and a deleted one-off read-only probe
  resolved live subscriptions through the new helper, and 4 direct cases pin the
  match rules (suffix-only, case-insensitive, pair-vs-either). Suite 846 passed
  + 10 skipped → 850 passed + 10 skipped (Windows +4). WMI-write integration
  cases still require an elevated isolated-VM run (open-risks entry 26).

- **A structured restore outcome, not just localized failure text (engineering
  review WMI-04)**: a failed subscription replace already said in Chinese
  whether the snapshot was restored, but programmatic consumers had no way to
  tell an intact chain from a broken one without parsing that text. Every
  failure now also carries `WmiSubscriptionRestoreOutcome` —
  `NotAttempted` (nothing was mutated, including the removal path),
  `Restored` (snapshot re-applied and verified, or this create's objects
  cleaned when there was no old subscription), `RestoreFailed` (restore step
  failed, or the rebuilt chain could not be re-read) and `VerifyMismatch`
  (restore completed but the re-read differs) — through `WmiOperationResult`,
  both enable / refresh results and `SystemRepairItemResult`. The Chinese texts
  are unchanged; the App's failed-repair summary consumes the enum instead of
  claiming "targets stayed as they were" when the restore is unconfirmed.
  Existing WMI-01 injection cases gained outcome assertions without changing
  any text assertion; 3 new Windows cases pin the empty-snapshot restore,
  the unverifiable restore and the restore-verification mismatch, and a
  4-value Core theory pins propagation. Suite 850 passed + 10 skipped → 857
  passed + 10 skipped (Core +4, Windows +3); the 8 read-only real-system
  integration checks pass. WMI-write integration cases still require an
  elevated isolated-VM run (open-risks entries 15 / 26).

- **The three documented promises are contract-pinned and the 2026-10-24 review
  round is fully closed (engineering review DOC-03)**: the round's last item
  verified the "documented promise ↔ implementation ↔ contract test" triangle
  for the three drifts named at review time — power plans resolved by the fixed
  GUID ("方案解析使用 GUID，不依赖本地化显示名称"), the installer's data-directory
  ACL message ("应用启动时会校验并修复") actually backed by a provisioner that
  validates and repairs on every start, and "the final WQL matches the final
  configuration after every App launch". All three implementations had already
  been fixed and their docs rewritten by PWR-01 / ACL-01 / WMI-02; DOC-03 mapped
  each promise to its implementation and to the named regression tests that pin
  it (5 Core + 2 Windows cases for GUID resolution incl. renamed-plan claim and
  same-name conflict, 7 Windows cases for ACL repair / zero-write / audit
  logging, and the reconciler + refresher case sets for startup convergence incl.
  "an unreadable configuration never rebuilds toward defaults"), re-ran the
  directly pinning cases green (62 Core + 17 Windows), and made **zero code
  changes** — deterministic counts unchanged at 722 passed + 10 skipped. The
  anti-drift mechanism is registered in the dev-spec decision index: every
  behavioral promise in the docs must be traceable to a contract test or an
  implementation reference, re-checked per review round; a doc-text-scanning
  gate was deliberately rejected, since a scanner over shifting prose would
  itself become the drift source. The composition-root "on every launch" wiring
  stays untested by design (same policy as ACL-01 / WMI-02), with real-system
  convergence evidence still tracked by open-risk items 15 / 16 / 18 / 22.


- **The consolidated VM acceptance batch is ready and its environment
  boundary recorded (engineering review VM-04, partial)**: no virtualization
  platform and a non-elevated session (the VM-02 precedent) — the destructive
  install/uninstall batches stay excluded by the plan boundary and the
  elevated batches are deferred with an explicit run checklist. Delivered:
  all seven batch scripts parse clean (including the new INS-02 failure
  injection and INS-03 SID assertions), the acceptance harness builds, the
  `GAMEOPTIMIZER_ITEST=1` gated run executes 375 checks with only the two
  elevation-gated real-WMI-write checks failing (documented access-denied
  environment behavior, not regressions), and the machine state is pre-tuned
  and archived read-only (active power-scheme GUID; the live foreign
  `SGuard*` subscription chain as the real third-party baseline). No VM-risk
  register entries were closed by this partial run.
- **The release pipeline's remote first run (engineering review REL-02
  rehearsal)**: temporary test tags exercised `build-release.yml` on the real
  GitHub runners — an illegal tag failed red at the version-parse step with
  the build never starting, a full green run (5m03s) carried one `-p:Version`
  through build/publish/NSIS with the consistency assertions passing before
  the SHA-256 manifest and Release creation, and the released `SHA256SUMS.txt`
  verified byte-for-byte against a downloaded installer (the README's
  verification guidance matches the real pipeline end to end). The rehearsal
  exposed and fixed two scheduling-dependent Core tests on loaded runners
  (retry-conflict release starved past its budget; a log-race child hitting
  the default 500 ms lock-wait bound during a Defender-slowed rotation chain)
  plus two same-shaped release fixtures — dedicated-thread releases and
  wider budgets, product defaults untouched. actionlint 1.7.12 now passes all
  five workflows. The rehearsal release and tags were revoked after
  evidence collection; the first official `vX.Y.Z` tag awaits the remote-main
  divergence decision (the rewritten local history has no common ancestor
  with the legacy remote history). Test-only changes; no product behavior.
- **The published Worker is ReadyToRun-compiled (engineering review
  PERF-02)**: every WMI callback cold-starts a self-contained .NET process
  exactly at game-launch time, and the Worker publish step did not precompile
  anything — the JIT cost was paid on the product's user-perceivable path.
  `build-winui.ps1` now publishes the Worker with
  `-p:PublishReadyToRun=true` (the App publish is deliberately unchanged —
  WinUI window subclassing is sensitive to publish shape, to be evaluated
  separately with real evidence). Back-to-back published-layout measurement
  (PERF-01 methodology, n=100 per command): callback end-to-end p50/p95 drop
  a consistent 19-21% (`optimize-anticheat` 278→224 ms p50,
  `optimize-game-affinity` 238→193 ms p50, `--version` 162→128 ms p50); the
  publish size grows 102.5→134.3 MB (+31%), a registered keep-decision
  tradeoff with the rollback procedure documented in the task archive.
  selfcheck and all four callback commands exit 0 on both layouts (zero
  regression), the REL-01 version-consistency gate passes, and NativeAOT /
  trimming are explicitly not evaluated.
- **Hardware topology probe hardening (engineering review MAINT-13)**: the
  performance-core count no longer re-walks the raw
  `SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX` buffer with magic offsets — it
  reuses the core list `ParseProcessorCores` already produced (equivalent
  refactor; the duplicated parse logic is gone). The size-probe call now
  guards its return value: a hypothetical `TRUE` from a null-buffer probe
  (previously the code only checked `length == 0`) and a zero reported length
  both throw into the structured-failure mapping, so the topology reports
  honestly unknown instead of continuing on a stale length (PWR-04). A new
  internal constructor seam injects the buffer query, making "probe failure →
  structured unknown" end-to-end testable without real API calls. The two
  independent "64" constants (the frozen >64 refusal line in Core and the
  per-group presentation cap in the inspector) gain cross-reference comments
  declaring them numerically coincidental and semantically independent — no
  merged abstraction, values unchanged. PWR-04 / FEAT-15 matrices pass
  zero-modification; Windows +4 tests.
- **The uninstall-registry enumeration in the game scanner is single-sourced
  (engineering review MAINT-12)**: the preset-name source and the FEAT-23
  Battle.net / GOG publisher-marked source each carried their own ~90-line copy
  of the three-view enumeration (64-bit view + both WOW6432Node Uninstall
  roots), per-entry value reads and view/entry failure isolation — a second
  copy left by FEAT-23 that would drift independently. Both sources now consume
  one private `EnumerateUninstallEntries` yielding a four-value record
  (DisplayName / InstallLocation / DisplayIcon / Publisher); each source keeps
  its own gate predicate (preset-name check vs publisher mark) and no
  source-plug-in abstraction was added. One registered read-surface difference:
  the preset source now also reads the `Publisher` value per entry without
  consuming it (candidate output byte-identical). FEAT-16 / FEAT-23 scanner
  matrices (93 tests) pass zero-modification.
- **Corrected two comments that contradicted the implementation (engineering
  review DOC-05, comment-only)**: `MainWindow.OnTrackerChanged` claimed the
  busy-tracker `Changed` event fires on the UI thread, but startup maintenance
  releases the last in-flight count on a thread-pool thread
  (`TrackedBackgroundWork` disposes its scope inside `Task.Run`) — the callback
  is not guaranteed to be on the UI thread, and the
  `DispatcherQueue.TryEnqueue` it already uses is exactly the right marshal.
  The `WmiSubscriptionManager.GateWaitTimeout` doc derived the value as if it
  covered the gate holder's worst-case occupancy, while one `Inspect` /
  `Create` issues several serial scope queries (each with the 30 s per-operation
  cap), so the holder can legitimately hold the gate for 90 s or more — the
  60 s wait cap is a bounded-wait choice whose timeout is a structured
  by-design failure, not evidence of a hung holder (kickoff decision: comment
  only, the value stays). A stale "(30 seconds)" bound in the same class doc
  now references `GateWaitTimeout` instead of pinning seconds. Timeout values,
  lock semantics and behavior are unchanged.
- **All four WMI subscriptions are now covered by the diagnostics report,
  selfcheck and health repair (engineering review FEAT-27)**: a registered
  relaxation of constraints 11 / 15 (decision registered in dev-spec before
  implementation) — the diagnostics report gains the exit-restore subscription
  section (three-part state + content-ownership classification, same shape as
  the other three; the App report text and Worker selfcheck render all four
  lines now, the selfcheck previously rendered only the two creation
  subscriptions), and health repair converges the exit-restore and
  launch-activation subscriptions through their existing descriptor refresher
  paths (WMI-01 / WMI-02 semantics unchanged; the FEAT-24 health-attention
  judgment extends from two subscription segments to four). A disabled opt-in
  subscription with an Absent chain remains a normal state and produces no
  repair item (FEAT-05's "Absent produces no repair item" rule holds
  structurally); the status-page exclusion of the exit-restore subscription is
  unchanged; the FEAT-21 report-only policy is untouched (manual repair still
  bypasses it per item). Core +11 / Worker +2 tests; presentation matrices in
  the FEAT-05 / 07 / 08 / 13 / 24 docs updated as the registered behavior
  change.

### Fixed

- **`migrate-wmi` no longer deletes the stable-named legacy subscriptions it
  failed to migrate (engineering review MIG-02)**: the stray cleanup matched
  legacy-script references regardless of the consumer name, so a CFG-01 refusal
  (unreadable / corrupt `games.json`) or a create failure whose WMI-01
  transaction had just restored the snapshot also removed the two fixed-name
  subscriptions — the fallback chain the refusal was meant to protect. Cleanup
  now skips a stable-named consumer whose migration outcome is `Failed` and
  removes only non-stable stray copies; the post-cleanup verification is
  unchanged and still fails honestly (non-zero exit, old entry files kept) when
  a stable-named legacy subscription remains. Core +4 tests (two failure
  injections, success path, mixed case).

- **Documentation audit fixes (2026-11-22)**: docs/README.md's 2026-11-22 round
  row and plan row now reflect the closed 16 / 16 round (the close-out commit
  re-based the archive link but left the stale "执行中 / 当前计划" status cells);
  the test-gate comment counts all 12 gated integration checks (the IFEO-03
  registry-write example was missing from the 9 + 2 breakdown); the user guide's
  self-check description covers all four subscriptions (FEAT-27) and its
  one-click step list now includes the IFEO write step; CONTRIBUTING's
  round-plan path accounts for the docs/archive/ location; the fragile
  "条目 169" line-number references in the archived 2026-11-22 plan and the
  FEAT-27 record were replaced with dev-spec anchors; stale "last verified"
  stamps were refreshed to their content dates.
- **IFEO values are snapshotted and restored verbatim for REG_EXPAND_SZ
  (engineering review IFEO-03, commissioned as a supplementary task)**: the
  real registry handle read values with the single-argument `GetValue`, which
  silently expands `REG_EXPAND_SZ` environment-variable references into
  literal values — a Foreign takeover snapshot and the backup read-back lost
  the unexpanded original, and restore wrote the expanded literal back,
  breaking constraint 2's precise-restore contract. The single read seam now
  uses the three-argument `GetValue(name, null,
  RegistryValueOptions.DoNotExpandEnvironmentNames)` (the two-argument form
  binds the enum as `defaultValue` — the trap is pinned in a seam comment).
  A caller-semantics inventory settled the decision: the snapshot needs the
  verbatim original, fact reads consume ints only, and presentation never
  receives string values, so no caller needs the expanded form and the fix
  stays in one seam. Ownership classification (IFEO-01) and snapshot fields
  are unchanged. The discriminator is a new `GAMEOPTIMIZER_ITEST=1`-gated
  real-registry integration test (preset foreign `REG_EXPAND_SZ` → takeover
  → restore → kind and unexpanded original asserted verbatim), raising the
  gated ITEST count from 11 to 12 (deterministic counts unchanged at
  1661 passed).


- **WMI subscription restore verification now compares the filter's event
  namespace and query language (engineering review WMI-05)**:
  `WmiSubscriptionTransaction.FilterEquals` compared only the WQL text (the
  consumer side separately compared command line / working directory), so a
  snapshot carrying a non-standard `EventNamespace` / `QueryLanguage` was
  judged equal to the standard-valued object written back during restore, and
  the outcome reported `Restored` while the trigger semantics had silently
  changed. The two fields now join the comparison — every real writer emits
  the standard `root\cimv2` / WQL values, so ordinary paths are unchanged and
  only the restore re-check surfaces the difference (structured
  `VerifyMismatch` per WMI-04). The idempotency gate and the Core completeness
  `Classify` comparison sets are deliberately unchanged (registered as a
  boundary in the task archive). Windows +2 discriminating tests via the store
  seam (a faithful non-standard restore still reports `Restored`; a write-back
  that drops the namespace reports `VerifyMismatch`); the WMI-01 transaction
  matrix passes zero-modification.
- **The installer no longer accepts silently failed file copies (engineering
  review INS-02)**: both `File /r` copy steps (GUI publish directory, Worker
  publish directory) ran without any error check — NSIS sets the error flag and
  continues, so an upgrade whose copy failed (e.g. the old Worker got launched
  by a WMI callback during the copy and locked its exe) was delivered as a
  mixed old/new install directory with exit code 0. Both copy steps now check
  the error flag and abort with exit code 2 (`EXIT_COPY_FAILED`) before any
  uninstall registration is written, with an honest notice that the target
  directory may already be mixed and retry guidance (interactive MessageBox /
  silent DetailPrint). In-place copy stays deliberately (evaluation recorded):
  the live WMI subscription points at the Worker's absolute path throughout the
  upgrade, and NSIS has no atomic directory-swap primitive. Copy-failure
  injection scenarios added to the batch1 (fresh install) and batch7 (upgrade)
  VM acceptance scripts and the acceptance matrix, to be executed with VM-04;
  makensis compiles clean.
- **Removed the last two UI-thread system writes (engineering review
  UI-05)**: the single-game add/update/remove path ran the SET-03 settings
  write unit (bounded `games.json.lock` wait + pre-write backup + atomic
  replace) synchronously inside the exclusive runner's lambda before its first
  await, freezing the UI for seconds under cross-process contention, and the
  About page persisted the start-up-update-check preference to HKLM on the UI
  thread. Both now run through `Task.Run` like every other system operation in
  the app; the preference write's failure rollback stays in the same async flow
  and lands back on the UI thread. App-layer audit: no UI-thread system write
  remains (read-only directory/serialization helpers exempted; the pre-window
  legacy import in the composition root stays with MAINT-11's decision).
  App +3 injection-style thread-identity discriminating tests; the two About
  preference tests converted from immediate sync asserts to awaited converges
  with assertions unchanged (deviation registered in the task archive).
- **Fixed a process-crash race in the optimization-event notification watcher
  (engineering review LIFECYCLE-03)**: `EventNotificationWatcher.Stop` disposed
  the debounce timer while an in-flight file-change handler could still hold
  the pre-dispose reference, and the subsequent `Timer.Change` threw
  `ObjectDisposedException` on a thread-pool thread with no catch — terminating
  the whole process (felt as "the app occasionally crashes when closing the
  window"). `Stop` now stops event delivery first and disposes under the same
  gate the handler takes, so the change and dispose sequences are mutually
  exclusive; an `ObjectDisposedException` defense with a log trace remains as
  belt-and-braces. Notification semantics, watermark detection, debounce
  merging and the silent-disable-on-error behavior are unchanged. App +2
  injection-style discriminating tests (manual concurrent signals, no real
  filesystem flake source).
- **Auto-optimize page now honors the CFG-01 configuration gate (engineering
  review CFG-02)**: the page consumed the raw settings list and discarded the
  load outcome, so with a corrupt or unreadable `games.json` any subscription
  toggle, one-click run or immediate optimization would rebuild live WMI
  subscriptions / apply optimizations from the built-in default list — the
  exact shape constraint 7 forbids. The page now holds the full
  `SettingsLoadResult`: toggles, immediate optimization and one-click are
  disabled while the configuration is unreadable (with the status-page wording
  "配置不可读，自动优化已暂停" plus the actual outcome and fallback reason), and
  every write path re-checks the gate at operation time so no write can slip
  through between a refresh and a click. Kickoff decision registered: immediate
  optimization is inside the gate (constraint 7's general clause already covers
  it) and the power-plan toggle joins too (the constraint names power-plan
  writes literally). `Ok` / `Missing` behavior is byte-identical to before.
  App +6 tests.
- **profiles.json writes use a unique temp file (engineering review SET-04)**:
  `JsonScenarioProfileStore.Save` used the fixed name `profiles.json.tmp` —
  the last machine-level data writer outside the SET-03 unique-temp-file
  convention. The temp file is now `profiles.json.<pid>-<guid>.tmp` (same
  shape as `games.json`, exports and snapshots), the writer's own temp file
  is cleaned up on every outcome, and a held legacy `profiles.json.tmp` no
  longer affects a concurrent save (clock-independent discriminating test
  following the SET-03 template; exclusive-held target fails honestly with
  byte-identical original and zero temp residue). No schema, timing or lock
  semantics changed — profiles.json still has no cross-process lock by
  design.

- **Status page now flows through the shared exclusive-operation runner
  (engineering review LIFECYCLE-02)**: `StatusViewModel` was the last ViewModel
  with hand-written `IsBusy` try/finally boilerplate, and its affinity-policy
  save (an HKLM registry write) was not registered with `UiBusyTracker`, so a
  window close during the write was not deferred. Refresh and policy save both
  run through `ExclusiveOperationRunner` now: busy rejection, in-flight
  registration (window close deferral) and exception folding work exactly as
  on every other page; the backfill anti-echo semantics
  (`_suppressPolicySelectionWrite` + forced INPC notification) are untouched
  and refresh failure still lands on the six status cards while save failure
  still lands on the policy card note. `ExclusiveOperationRunner` itself and
  the page's query semantics are unchanged.

- **Feedback page outbound disclosure (engineering review PRIV-01, carried over
  from the 2026-11-17 round)**: opening the prefilled GitHub issue page used to
  silently send the diagnostic report as a URL query string the moment the
  browser navigated — before the user commits anything. The Tools page now
  shows a confirmation dialog first that states this explicitly ("opening the
  page sends the title and body to GitHub as a URL query string, possibly into
  browser history, without waiting for your submission"). The default choice
  always sends the masked report text regardless of the on-page mask toggle;
  the explicit "open with unmasked text" option appears only while the page is
  currently rendered unmasked. Cancel (or a stale choice after the toggle
  changed) sends nothing — no browser launch, no clipboard writes. The URL
  builder's encoding, truncation and length-cap semantics are byte-identical;
  the user guide and the Tools card copy now describe the outbound-at-open
  semantics instead of only "the tool itself sends no requests".


- **The UI smoke script now runs the binary it actually builds**: the
  default app path pointed at `bin\x64\Release\...` while the script's own
  project-level `dotnet build` outputs `bin\Release\...` — on a fresh clone
  the script could never find the app it just built, and after only an x64
  solution build it silently ran a stale binary (the 2026-11-18 smoke rounds
  tested a pre-FEAT-19 dialog because of exactly this gap). The default now
  matches the script's build output; explicit `-AppPath` overrides are
  unchanged.

- **Game scanner per-item and per-source exception boundaries completed
  (engineering review SCAN-01)**: the local game scanner's per-manifest
  `try/catch` covered JSON parsing only — the `Path.Combine` /
  `Path.GetFullPath` / existence checks ran outside it, so a syntactically
  valid manifest with an illegal path field (e.g. an embedded NUL) aborted
  the entire Epic source and every source after it; the same gap let a bad
  Steam `installdir` abort a whole library scan. Per-manifest path
  resolution is now folded into the per-item boundary (invalid fields skip
  exactly that entry), the `Scan()` aggregation isolates each of the five
  sources — a failing source is reported as a structured source error in
  the new `GameScanResult` / `GameDiscoveryResult.SourceWarnings` and the
  other four still return their candidates ("scan failed" is no longer
  disguised as "not found"; the page summary shows source warnings
  separately) — and the two `OpenSubKey(...)?.GetValue(...)` registry
  probes now release their key handles deterministically via `using`
  (matching the uninstall-registry scanner's existing pattern).
  Candidate ordering, dedup and admission semantics are unchanged.

- **Log rotation now happens inside a cross-process critical section
  (engineering review LOG-02)**: the shared appender's size check and
  rotation ran before the append handle was opened, so the rotation was
  outside the handle-based cross-process serialization — two independent
  Worker processes (or a callback plus a maintenance command) that hit the
  5 MB threshold around the same time could both pass the size check and
  rotate, producing duplicate rotations, overwritten `.1` / `.2`
  generations or out-of-order sequences in the authoritative unattended
  troubleshooting record. The whole "size check → rotate → append"
  sequence is now covered by a dedicated lock file next to the log
  (`<log>.lock`, exclusive handle, bounded wait ≈ the existing ~500 ms
  retry budget) — Core keeps zero Windows-specific primitives. A writer
  that cannot take the lock within the budget fails explicitly and the
  failure is counted in the existing visible statistics
  (`[WARN]` receipt + `selfcheck[日志写入]`); it never blocks a callback
  indefinitely. The lock file is long-lived, never rotated and never
  deleted, and is a leaf lock (never held together with the SET-03
  `games.json.lock` or the WMI `Global\GameOptimizer.SystemState` mutex).
  File names, rotation counts, the 5 MB threshold, the UTF-8 no-BOM
  encoding and the event-record contract are unchanged. A real
  three-process rotation race (via a new test-only helper executable that
  drives the real appender) pins the invariants: every line complete,
  exactly once, valid generations.

- **Diagnostics-report and settings exports are now atomic (engineering
  review FILE-01)**: both external text exports — the diagnostics report
  save (FEAT-17) and the settings-export file (FEAT-03) — previously wrote
  with `File.WriteAllText`, which truncates an existing target before the
  new content is complete: a disk-full or mid-write device error could leave
  a broken file where the user's previous export / report used to be, so the
  "failure produces no file" promise only held when the target could not be
  opened at all. Both paths now share one small Core unit
  (`GameOptimizer.Core.IO.AtomicTextFileWriter`): the content is written to
  a unique same-directory temp file (process ID + GUID name, never a shared
  name) and only after that write is fully closed is the target atomically
  replaced. A failed replace leaves the existing target byte-for-byte
  unchanged and no temp file of this attempt is left behind; a target that
  did not exist gets no empty file; an unwritable directory fails at temp
  creation without touching anything. Cancellation still never reaches the
  writer (zero writes), the UTF-8 no-BOM encoding and the
  preview-then-confirm export flow are unchanged, and the `games.json`
  SET-03 configuration write unit is untouched (no lock nesting).

- **Release-tag version now reaches the App / Worker binaries (engineering
  review REL-01)**: the release pipeline derived the installer version from
  the `vX.Y.Z` tag only at the NSIS step, while the App / Worker `dotnet
  publish` ran without any version property — the installer (and its
  `DisplayVersion` registry value) showed the tag version while the About
  page, the update check, the diagnostics report, the feedback link and the
  snapshots kept reporting the SDK default `1.0.0`, so a freshly installed
  release could still be reported as outdated. The version now has a single
  entry: `scripts/resolve-release-version.ps1` accepts exactly three numeric
  segments with an optional leading `v` (prerelease suffixes, two- /
  four-segment input, leading zeros and junk fail **before the build
  starts**; the CI manual trigger requires an explicit version input), and
  the resolved version is passed as the same `-p:Version` to the Release
  build and both publishes (Core / Windows inherit it through the
  ProjectReference, so every shipped assembly shares it) and as `/DVERSION`
  to NSIS — which now also stamps a version resource onto `Setup.exe`
  (`VIProductVersion`). A packaging-time gate,
  `scripts/verify-release-version.ps1`, reads the App / Worker / installer
  version resources and the published Worker's `--version` stdout (the
  command now emits one machine-readable line; the worker-log line and exit
  code are unchanged) and fails the release before any checksum or
  `Setup.exe` attachment when anything disagrees. Plain local builds without
  a tag keep the explicit `1.0.0` default and must not be used for a
  release; no new release channel or auto-update path was introduced. Two
  deterministic tests pin the wiring (Worker + App suites: the four product
  assemblies must share one version source; Worker `--version` stdout
  equals the assembly version), and two same-second flaky snapshot-name
  tests were de-raced test-only (bounded retry to a common second, no
  product change) after the gate run hit the default-path one.

- **Documentation consistency pass after the 2026-11-07 round closed**: with all
  twelve round tasks completed and the plan skeleton archived, the round-status
  bookkeeping that had been frozen at the FEAT-13 commit was refreshed
  (`docs/README.md`, the task-archive index table, and the round INDEX header),
  and the FEAT-13 / FEAT-15 count drift was swept from the user-facing docs —
  the Auto-Optimize page has five switches (README and the user guide, which
  previously contradicted itself), the status page has four system-state cards,
  the diagnostics report covers the launch-activation subscription, the
  uninstall registry-key list includes the affinity-policy preference, and the
  troubleshooting WMI sample now lists all four filter / consumer names;
  `profiles.json` is described as carrying five switch fields
  (data-and-migrations). The testing doc's gated-integration count was
  reconciled with dev-spec (10 → 11: the FEAT-16 real-machine scan smoke), its
  "three subscriptions / three callbacks" wording was updated to the
  four-subscription reality, its DPI row no longer claims dark theme and dialog
  paths are both automated and manual, and an acceptance-matrix row now points
  the FEAT-13..17 features at their task records and open-risk items. dev-spec
  gained the 2026-11-07 round rows in the decision index (VM-02 / TEST-05 /
  CI-03 / ERR-04 / UI-03 / DOC-04 / FEAT-13..17), its SYS-01 row notes the
  FEAT-15 re-review, the powercfg 22-vs-24 figures carry their temporal
  context, the coverage table notes the latest measured values (Core 92.61% /
  Worker 85.53%, baseline deliberately un-refreshed), and its links to
  AGENTS.md sections removed by DOC-04 were re-pointed at existing sections.
  The 2026-10-07 VM acceptance record's finding ③ carries a closure annotation
  (fixed by INS-01), the test-baseline history gained the missing FEAT-14
  entry plus a note explaining the parallel FEAT-13/16/17 branch counts, and
  the Added section of this changelog was re-sorted newest-first. The remaining
  AGENTS.md ↔ specialized-doc duplication is deliberately left for a future
  round; the deferral and its re-trigger criteria are recorded in the dev-spec
  decision index. Docs-only.
- **Three silent exception swallows that disabled their traceability channels
  (engineering review ERR-04)**: the full audit of all 153 `catch (Exception)`
  sites across 49 source files classified every site (124 fully compliant,
  26 confirmed-benign degradations documented in code, 3 needing repair) and
  found the catches in `PowerPlanService` / `GameExitPowerPlanService` that turn
  a state-store failure into a warning were dead code: `PowerPlanStateStore`
  swallowed registry exceptions internally, silently treating a read failure as
  "no record" and falling back to the built-in Balanced plan with zero trace.
  The store now lets those failures propagate (a missing key is still "no
  record"; only real failures throw), so the existing warning path writes the
  cause into `worker.log` / the GUI message while the degradation outcome is
  unchanged. `IfeoPriorityStore.ReadValue` no longer guesses `String` when
  `GetValueKind` fails between the value read and the kind read: the write has
  not started at that point, so `SetPriority` now fails whole with zero
  modifications instead of persisting a wrong registry kind into the backup
  that exact-restore depends on. Each fixed site has a deterministic
  failure-injection test (5 new cases; the IFEO kind-race test was mutation-
  verified to fail against the old implementation), the compensation paths of
  `WmiSubscriptionTransaction` and `JsonGameSettingsStore` were reviewed and
  confirmed to leave no half-state, and the 10 `async void` handlers were
  audited as gated by the page runners / ERR-03. A new convention in AGENTS.md
  and CONTRIBUTING.md requires every new `catch` to leave a trace.
- **Stale assertion in the gated WMI migration integration test (VM-02 finding
  F-1)**: `WmiMigrationIntegrationTests.LegacyFinder_FindsAndPreciselyRemovesScriptReferencingSubscription`
  asserted that the found consumer command line contains a script name the test
  never used (`gameoptimizer-itest-fake.ps1`), so the check could never pass — it
  stayed invisible because the case only runs under `GAMEOPTIMIZER_ITEST=1`. The
  assertion now checks `KnownIdentifiers.LegacyPowerShellScriptName`, the script
  the created consumer actually references. With `GAMEOPTIMIZER_ITEST=1` the
  Windows suite now passes 267/267 with 0 skipped (was 266 passed + 1 failed).
- **Acceptance-script baseline for the import backup (VM-02 finding F-2)**:
  `batch3` compared the `config-import` backup against a snapshot taken before the
  batch injected its test processes, so "the backup equals the pre-overwrite file"
  could only pass on a machine that had no `games.json`. The comparison now uses a
  snapshot captured immediately before the import; on a machine with an existing
  configuration the batch reports 59/59.
- **Unhandled UI exceptions are triaged instead of silently swallowed
  (engineering review ERR-03)**: the global `UnhandledException` handler no
  longer sets `Handled = true` unconditionally. A new testable policy
  (`UnhandledExceptionPolicy`) classifies every exception in a fixed order —
  startup fatal while the main window does not exist yet, known recoverable
  (user cancellation only), or unknown / state-uncertain — and a repeated
  unknown exception (same type + message + throwing member, 3 times within a
  one-minute sliding window) escalates to "exit only". Startup keeps the existing
  visible `MessageBox` and exit code `1` verbatim; recoverable exceptions log a
  warning and continue; unknown exceptions show a system-modal error dialog
  offering **exit and restart** (relaunches the current executable) or **reload
  the current page** (the page is detached and re-attached, keeping the
  composition-root singleton and its ViewModels) — a failed restart or reload
  reports that failure visibly and exits instead of pretending to recover. The
  handler itself never throws: a failing classification is treated as unknown,
  a failing recovery path is logged critically before exiting, and duplicate
  exceptions arriving while the dialog is open are only logged so dialogs never
  stack. Page-level expected failures stay where they were (the per-page
  `ExclusiveOperationRunner` gate and startup maintenance still fold their own
  errors). Covered by 8 net new App test cases; deterministic suite 1117 passed
  + 10 skipped → 1125 passed + 10 skipped. The visible dialog, restart timing
  and page reload were not observed in an interactive elevated session
  (open-risks entry 41).

- **File-log appends no longer fail silently or collide across processes
  (engineering review LOG-01)**: `gui.log`, `worker.log` and
  `optimize-events.jsonl` now append through one shared `ReliableFileAppender`.
  Every append takes a per-path gate, opens with `FileShare.Read` (readers keep
  their `FileShare.ReadWrite` handle and never observe partial lines), and does
  rotation (5 MB, `.1` / `.2`) and the whole batch inside the same critical
  section, so two processes can no longer rotate past each other. Only
  `ERROR_SHARING_VIOLATION (32)` / `ERROR_LOCK_VIOLATION (33)` are retried
  (bounded at 20 attempts × 25 ms); deterministic failures return immediately
  instead of spinning, and appending never throws. Failures that were previously
  swallowed are now counted and surfaced: the next successful write first emits
  a `[WARN] [GameOptimizer.Log]` notice with the failure / rotation counts and
  the last error, `selfcheck` prints a `selfcheck[日志写入]` section (or a
  warning when writes failed), and a rotation that fails while the append still
  succeeds is reported rather than lost. File names, UTF-8 without BOM, the
  5 MB cap / two backups and the optimization-event fields and result types are
  unchanged. Covered by 8 net new cases (Core 7 / Worker 1); deterministic
  suite 1109 passed + 10 skipped → 1117 passed + 10 skipped. Antivirus / backup
  tools holding the file for long periods, cross-process rotation races and a
  permanently unwritable log directory (no external fallback) stay unevidenced
  on a hardened machine (open-risks entry 40).

- **`games.json` writes are serialized across processes and no longer share a
  fixed temp path (engineering review SET-03)**: the store wrote to a fixed
  `games.json.tmp`, and the App plus the Worker (which builds its own store
  instance for `restore-state`, outside the App single-instance mutex) could
  interleave on that same file; the pre-write backups of config import, profile
  switching and snapshot restore were also taken outside any lock. Every save is
  now one configuration write unit: it takes an exclusive cross-process handle
  on `games.json.lock` in the data directory (bounded 5 s wait — no lock means
  no write), then inside the lock performs the optional pre-write backup (a
  backup failure returns `BackupFailed` and cancels the write) and replaces the
  target through a unique `<path>.<pid>-<guid>.tmp` (the old shared temp path is
  never used) with bounded retries only for sharing / lock conflicts; its own
  temp file is cleaned up on every outcome. Legacy-format migration goes through
  the same unit with a `Legacy` backup, and the import / profile-switch /
  snapshot-restore backups moved into it, so no other writer can slip between
  backup and write. The lock only spans that one write and is never held
  together with the WMI `SystemState` mutex. Deterministic tests cover racing
  writers, a held target / lock file, backup failure and the bounded wait; on a
  real machine two independent processes each saved 40 times with zero failures
  (final file parseable, no `.tmp` left), and a held lock failed explicitly after
  ~5.1 s without writing. Core +9, suite 1100 → 1109 passed + 10 skipped; the
  real App-save + Worker `restore-state` race is pending isolated-VM evidence
  (open-risks entry 39).
- **Protected system processes are rejected at every configuration entry and at
  runtime (engineering review SEC-05)**: the "never optimize key system
  processes" rule previously lived only in the legacy-config import
  (`LegacySettingsImportPolicy`); manual add / edit, batch presets, config
  import, snapshot restore and profile switching bypassed it, so `lsass.exe` /
  `csrss.exe` could reach IFEO writes and the WMI startup callbacks. The rule is
  now a single Core policy (`ProcessTargetPolicy`, the same 12 names plus the
  process-name shape checks) that every entry point calls: `GameSettingsService`
  (add / edit / anti-cheat add / batch), import classification
  (`SettingsTransferService` marks them invalid without disturbing the rest of
  the file), snapshot restore (filters the embedded settings, skips the section
  when nothing is writable and leaves a note) and scenario profile switching
  (all-rejected profiles are not applied; partial ones write only the filtered
  copy). Runtime defense-in-depth re-applies the policy where a hand-edited
  `games.json` would otherwise reach the system: the three subscription services
  build queries only from eligible targets and return `DisableRequired` when the
  list is non-empty but nothing is eligible (refreshers, diagnostics and the
  health center share the same helpers, so filtered entries are not reported as
  drift), and IFEO writes plus the priority / affinity callbacks fail the
  protected target with a specific reason. Removing this tool's own IFEO values
  is deliberately not gated, so historic writes still converge. Rejections
  surface a specific UI reason ("关键系统进程不得写入配置或作为优化目标…" /
  "进程名不合法…") instead of a generic invalid entry, and nothing is saved.
  The legacy import matrix and its counts are unchanged (the implementation only
  delegates to the shared policy). Suite 1035 passed + 10 skipped → 1100 passed
  + 10 skipped (Core +62, App +3, zero deletions); the 3 new App cases pin the
  rejection text and that the save does not reach disk.
- **A non-numeric `schemaVersion` no longer escapes as an exception**: a
  hand-written `"schemaVersion": "1"` (or an object) made the version probe throw
  from the JSON reader, so a file that should have been reported as corrupt /
  unsupported could crash the caller instead. The probe now requires a JSON
  number and folds anything else to "missing", which the existing load-outcome
  handling already reports honestly. Found while adding the FEAT-11 profile store,
  which shares the same probe for its embedded settings.
- **IFEO empty-key cleanup no longer misreports a concurrent rebuild as a
  restore failure (engineering review IFEO-02)**: `IfeoPriorityStore` deleted an
  empty `PerfOptions` shell by checking it and then deleting it in a separate
  registry call. If another writer created a subkey in between,
  `RegistryKey.DeleteSubKey` rejects the delete with
  `InvalidOperationException`, which the top-level catch turned into an overall
  "restore failed" even though both values had already been restored correctly.
  The delete now catches that rejection and returns a structured
  `EmptyShellCleanupOutcome` (`Deleted` / `AlreadyAbsent` / `NotEmpty` /
  `RebuiltByOthers`), so a key rebuilt by others is skipped, its contents are
  preserved, and `RemovePriority` still reports `Removed`. The cleanup path list
  also no longer adds `PerfOptions` twice when both keys were created by this
  tool; each path is attempted once (the duplicate pass had no locked semantics
  and no additional effect). Covered by 2 new Windows.Tests cases (a subkey
  created between check and delete: the outcome is a skip and the restore still
  reports success, with the foreign subkey and shell preserved; the four
  cleanup outcomes are asserted individually), and the existing IFEO-01
  takeover / restore matrix is unchanged. Deterministic suite 878 → 880 passed
  + 10 skipped. The `InvalidOperationException` contract was re-verified against
  the real registry API on a disposable HKCU key; the concurrent window itself
  is covered by the in-memory registry fake (no real IFEO writes on the
  development machine).

- **Consistent power-plan error channel, argument passing and startup path
  (engineering review PWR-03)**: the power-plan inspector now returns a
  structured `QuerySucceeded = false` status for a failed `powercfg /list` or
  `/getactivescheme` (non-zero exit, timeout, or a process that cannot start)
  instead of throwing `InvalidOperationException` — the same channel the
  adapter already used, so status aggregation and the diagnostics report no
  longer need a power-plan-specific try/catch. Failure classification is
  defined once in `PowerCfgRunner.DescribeFailure` (run-layer failures and
  non-zero exits share one message shape, stderr folded in) instead of four
  hand-written copies. `powercfg` now starts from its full
  `%WINDIR%\System32\powercfg.exe` path rather than a bare file name resolved
  through PATH, and arguments are passed item-by-item through `ArgumentList`,
  so a scheme name containing `"` reaches `/changename` intact (the manual
  quoting is gone). After a timeout the process tree is killed, the runner
  waits for the exit **and** for the async output callbacks to drain before
  returning, so the tail of stdout/stderr produced before the kill is
  preserved. `SetActiveScheme` and `ApplyOptimizationSettings` validate the
  GUID first and return a structured failure without any Power API call.
  Covered by 17 new Windows.Tests cases (inspector 8 / adapter 6 / runner 3);
  deterministic suite 861 → 878 passed + 10 skipped. The only observable text
  change is the step-result failure suffix ("退出码 N" instead of "失败（退出码
  N）"); nothing parses it. Real `/changename` with a quoted name,
  SYSTEM-context startup and a hung `powercfg` remain on open-risk items 18 /
  23 for the isolated VM.

- **ACL repair keeps every Deny ACE; one hardened-baseline source (engineering
  review ACL-02)**: the data-directory repair (`DataDirectoryProvisioner`) now
  reads explicit **and** inherited ACEs and re-materializes every Deny rule as
  an explicit rule before inheritance is disabled — a parent GPO's inherited
  Deny therefore still restricts the directory and its children after a repair,
  where the previous code silently dropped it and loosened access. Inherited
  Allow ACEs are still replaced by the hardened baseline (tighten-only), and
  explicit Deny rules are carried over verbatim; identical explicit/inherited
  duplicates collapse into one rule. The baseline itself (SYSTEM /
  Administrators full control, Users read-only, all three declaring `(OI)(CI)`)
  is now defined once in `DataDirectoryAclBaseline` and shared by the
  provisioner and the ACL inspector, removing the two-copy drift surface. Two
  Windows.Tests cases on real temporary directories lock the behaviour (an
  inherited Deny becomes an explicit Deny with the same principal, rights and
  inheritance/propagation flags; an explicit Deny survives the repair); the
  inherited-Deny case fails against the old explicit-only repair. Deterministic
  suite 844 → 846 passed (Windows 206 → 208), 10 integration checks still
  skipped by default; real-GPO inherited-Deny evidence stays in open-risk item
  22.
- **Bounded `root\cimv2` reads on the anti-cheat callback path (engineering
  review RES-02)**: `WindowsSystemInformation` no longer opens an unbounded
  `ManagementScope`; the processor count now comes through the new
  `WmiNamespaces.OpenCimV2()` factory with the shared 30 s operation timeout,
  and the whole read is additionally capped at that timeout on a background
  thread, so a hung WMI provider can never leave a Worker callback (one per
  optimized process launch) blocked indefinitely. Timeout, query failure and
  non-positive readings still fall back to `Environment.ProcessorCount`, so the
  SYS-01 >64-logical-processor rejection is unchanged. The new
  timeout-injection case (a hanging reader substitute returns at the injected
  bound) and the shared timeout of both namespace factories are locked by six
  Windows.Tests cases (838 → 844 total, 10 integration checks still skipped by
  default).
- **Resource lifetime and a bounded subscription-gate wait (engineering review
  RES-01)**: the IFEO store's two existence probes (`OpenSubKey(...) is not
  null` in the write-time snapshot and the backup-key check) leaked one
  registry handle per probe — both now release the handle deterministically;
  every `ManagementObject` enumerated or returned across the WMI subscription
  surfaces (inspector, transactional store, legacy finder) and every
  `ManagementObjectCollection` behind a query is disposed instead of waiting
  for finalizers. The WMI subscription manager's in-process gate wait is now
  bounded at 60 seconds (the cross-process lock wait plus one WMI operation
  timeout, so a writer legitimately waiting for the installer to release the
  global lock never trips it): a caller that cannot acquire the gate gets a
  structured failure without the operation running (writes) or a
  query-failed state (status reads) instead of hanging forever behind a
  stuck WMI call. The App's DI container — with its logger factory and file
  logger provider — is disposed when the main window closes instead of
  relying on process teardown, and the two global exception handlers no
  longer touch a disposed container. Two of the six review facts needed no
  change: the power-plan state store keeps throwing (the PWR-01 Core use
  case already converts the throw into a visible warning; swallowing it in
  the adapter would silence that report), and the unused
  `JsonGameSettingsStore.JsonOptions` field no longer exists. Covered by 4
  net new Windows cases (a registry-handle leak regression — verified to
  fail against the old probe code with exactly 2 live handles — and the two
  gate-timeout cases); deterministic suite 718 passed + 10 skipped → 722
  passed + 10 skipped. No successful-path system-write semantics changed.
- **Config import boundaries and import-result counts (engineering review
  SET-02)**: the import diff preview shared one "seen process names" set
  between the `games` and `antiCheat` segments, so a candidate file
  containing the same process name as both a game and an anti-cheat entry —
  which is legal machine state, the CRUD path deduplicates the two lists
  independently — misreported the second entry as an in-file duplicate and
  refused to import it; the two segments now classify independently.
  Import candidates are structurally gated before any preview: a file above
  5 MB is rejected before it is read into memory, a `schemaVersion` that is
  not the current one (a missing or non-integer value included) is rejected
  whole instead of being parsed by the current rules, and a `games` /
  `antiCheat` segment above 1000 entries is rejected (the diff preview
  renders one row per entry and needs a bounded shape). The import result no
  longer reports the merged configuration totals under a name that reads
  like "imported this run" — `SettingsImportResult` now carries the entries
  this import actually **added** and **overwrote** (counted at merge time,
  normally the same numbers the user confirmed in the preview), and the page
  message says "added X, overwrote Y" instead of per-kind totals. The
  corrupt-file `.Invalid-<timestamp>.bak` backup is written once per corrupt
  content — an existing backup with identical content short-circuits the
  copy and a changed content replaces the stale backup — so Worker callbacks
  re-reading a corrupt `games.json` every second no longer accumulate
  timestamped backups in the data directory (at most one `.Invalid` backup
  exists at any time; the corrupt file itself stays byte-for-byte untouched,
  unchanged from CFG-01). Covered by 8 net new Core cases (three of them
  clock-independent discriminating cases verified to fail against the old
  implementations) and one updated App assertion; deterministic suite
  710 passed + 10 skipped → 718 passed + 10 skipped.
- **Batch result aggregates now follow the `OperationStatus.IsFailure`
  presentation rule (engineering review ERR-02)**:
  `BatchOperationResult.FailedCount` counted only `Failed` items, so a batch
  containing `EnumerationFailed` (the "could not look the processes up at
  all" outcome) would have been silently presented as a success —
  `HasFailures` derived from that same count, and `OneClickResult.HasFailures`
  had the same flaw. `FailedCount` now counts items whose status `IsFailure()`
  (a new `EnumerationFailedCount` carries the subset breakdown),
  `OneClickResult.HasFailures` uses the same rule, and the one-click
  game-priority step's failure detail list is filtered by the same predicate
  as the `FailedCount` its message embeds, so the count and the listed items
  can no longer disagree. No current producer emits `EnumerationFailed` into
  a batch (IFEO writes, config writes and the import path only produce
  Succeeded/Failed/Skipped), so every existing UI message stays
  byte-identical; the Worker's `worker.log` aggregation and the
  presentation-layer failure details already followed `IsFailure` (ERR-01) —
  this change brings the Core records themselves in line with them. Covered
  by 3 net new Core cases with reverse verification against the old counting
  (deterministic suite 707 passed + 10 skipped → 710 passed + 10 skipped).
- **Environment-gated integration tests now report as skipped instead of
  falsely passing (engineering review TEST-04)**: the ten
  `GAMEOPTIMIZER_ITEST`-gated tests in `GameOptimizer.Windows.Tests` (eight
  read-only system checks plus two WMI-write migration checks) used to
  `return` immediately when the gate variable was unset — the runner counted
  them as passed, so the reported `0 skipped` never reflected that the real
  WMI / registry / `powercfg` paths had not executed. A new
  `IntegrationFactAttribute` (a custom xUnit `FactAttribute`) sets `Skip` at
  discovery time when `GAMEOPTIMIZER_ITEST` is not `1`, so the report shows
  the ten cases as skipped with the reason, and they run normally when the
  variable is set on an isolated VM. No new package dependency (the xUnit v3
  `Assert.Skip` route would require migrating the runner stack to
  `xunit.v3`). The green count drops from 717 to 707 passed plus 10 skipped —
  an accounting correction, not a coverage regression; isolated-VM batch runs
  must set the variable and count the integration checks separately instead
  of mixing skips into the passed total.
- **Diagnostics report masking now covers all free text, not just the fixed
  fields (engineering review DIAG-01)**: the settings section of the copyable
  self-check report rendered `FallbackReason` and every parse `Warning`
  verbatim regardless of the "mask sensitive info" switch, and every failed
  section embeds the raw exception message — both can carry absolute paths and
  the running user name (for example a denied-read exception on `games.json`),
  so a report the user believed was safe to paste into a public issue could
  leak machine details. All free text now goes through one masking pass: the
  data directory is replaced exactly (keeping the tail such as `\games.json`
  so "which file failed" stays readable), remaining drive-letter and UNC
  absolute paths are replaced whole (the path body stops at whitespace,
  quotes, invalid-filename characters and common full-width punctuation), and
  a standalone user name is replaced last (masking inside a path first would
  leave a double replacement and a truncated tail around full-width
  parentheses). Structured facts (counts, booleans, IFEO backup process names,
  `SID:rights` grant strings) are untouched — process names cannot contain
  path separators by validation, and the SID strings carry no drive paths.
  With masking off everything stays verbatim, and the copy button still copies
  the same text the page renders. Covered by 3 net new App cases (warnings
  with absolute paths, every section-error channel, the file-ACL error
  channel; deterministic suite 714 → 717). Also fixes a pre-existing red
  `-warnaserror` build on main (xUnit1031 in the SET-01 no-blocking test: the
  `Wait(200ms)` observation became `await Task.Delay` + `IsCompleted` with
  the same semantics).
- **Preset batch adds now write the configuration once and converge enabled
  subscriptions immediately (engineering review SET-01)**: adding presets went
  through the per-item use cases, so a 30-preset selection performed 30 loads
  and 30 atomic replaces, the whole batch ran on the UI thread inside the page
  runner's synchronous section, and the preset path deliberately never touched
  the subscriptions — an anti-cheat preset added while auto-optimization was
  enabled stayed outside the live WQL until the next launch. The two per-list
  batch forms are replaced by one use case, `AddGamesAndAntiCheats`, that loads
  once, validates and deduplicates every entry in memory (same validator and
  case-insensitive duplicate rule as the single-item path, including
  intra-batch duplicates), and performs at most one atomic save — per-entry
  outcomes fold as before (invalid → failed, duplicate → skipped), and a
  failed save reports every would-be-added entry as failed instead of claiming
  success (the atomic replace leaves the original file untouched, so no extra
  backup semantics are introduced). `AddPresetsAsync` moves the file I/O and
  the reconciliation onto worker threads (a test pins that the call returns
  while the store's load gate is closed), and after any entry was added it
  reconciles both subscriptions under the "only if enabled" rule — zero writes
  when the live content already matches or the subscription is off (presets
  still never enable anything), rebuild on drift, and a failed reconciliation
  is reported as a note without rolling back the written configuration.
  Covered by 4 net new deterministic cases (Core: 30 presets → one load + one
  save, failed save reports every added entry as failed; App: one write plus
  immediate rebuild of both enabled subscriptions, no WMI writes when nothing
  is enabled, no caller-thread blocking). Real-WMI convergence rides the next
  isolated-VM run of open-risk items 15/16.
- **One-click revert now restores only what the one-click run itself created
  (engineering review OC-01)**: the revertable-step list collected every
  succeeded step, so reverting disabled WMI subscriptions and deleted the game
  power plan that had *already* been enabled before the run, and `Revert` took
  the *current* game list, making the restore scope depend on the configuration
  at revert time rather than at one-click time. `Enable` now reads each
  object's pre-state first (subscription three-part chain via a read-only
  `Inspect` on both subscription use cases, power-plan existence by the fixed
  GUID via `PowerPlanService.GamePlanExists`) and classifies each step as
  `Changed` or `AlreadyApplied`: an already-complete subscription or an
  already-existing plan stays out of the revert set (rebuilding drifted content
  toward the current configuration and re-activating an existing plan are
  convergence, not creation — restoring foreign/old content would be
  re-converged by the next startup reconciliation anyway). A failed pre-state
  query counts as "possibly pre-existing" and is never reverted (better to
  under-revert, which the toggle can still do, than to disable the user's
  existing automation), and failed/skipped steps never enter the revert set.
  The result carries a captured `OneClickRevertPlan` (revertable steps plus a
  snapshot of the Enable-time game list), `Revert` accepts only that plan, and
  the page no longer re-reads settings at revert time — games added after the
  run are outside the restore scope by construction; per-value IFEO snapshots
  (full "back to pre-one-click" state) remain with the snapshot/restore feature
  candidate. Covered by 7 net new deterministic cases (Core: pre-existing
  subscriptions / plan not reverted including foreign content and unknown
  pre-state, failed/skipped steps excluded, plan carries the Enable-time list;
  App: revert keeps a pre-existing subscription and plan, games added after the
  run are not restored). No system-write path changed, so real-WMI /
  real-power-plan revert evidence rides the next isolated-VM batch (open-risk
  item 25). The same batch also widened the retry window of one load-retry
  timing test (CFG-01) that intermittently mis-reported under full-suite load —
  first-fail-then-recover semantics unchanged. (2026-10-24)
- **IFEO priority status no longer confuses "a value exists" with "this tool wrote
  it" (engineering review IFEO-01)**: the per-game status returned `On=true`
  whenever either `CpuPriorityClass` or `IoPriority` existed — including values
  written by other tools or by hand — while the restore path correctly returned
  `NotOwned` for exactly those values, so the UI showed "written" and the switch
  silently did nothing. The adapter now reports live facts only (presence and
  actual value of the two target values — non-integer values report presence
  without a comparable value — plus whether a `PerfOptionsBackup` snapshot
  exists), and the Core status use case classifies every game against the
  current configuration as `Missing` / `Owned` / `Drift` / `Foreign`: a value
  present without a backup is `Foreign` even when it numerically matches the
  configuration, is displayed as "外部写入（非本工具）" with the switch off, and is
  never deleted (the `NotOwned` semantics are unchanged). A tool-written value
  that no longer matches the configuration (or only partly exists, or is not an
  integer) is `Drift` and is labelled "与当前配置不一致"; converging it reuses the
  existing switch and "write all" actions. Flipping the switch over a foreign
  value is a takeover — the pre-write snapshot records the foreign originals
  (value and registry kind) and restore puts them back byte-exact, after which
  the state returns to Foreign — and the page message says so. Covered by 20
  net new deterministic cases (Windows: fact reporting, foreign/removed-value
  `On=false`, non-integer presence, the takeover snapshot-restore round trip;
  Core: the ten-row classification matrix plus service-level classification;
  App: foreign rendering, takeover wording, takeover-restore loop, drift
  rendering, status-page labels); real-registry takeover and foreign-value
  evidence stays with the isolated VM (open-risk item 24). (2026-10-24)
- **The power-plan runner no longer deadlocks on stderr, no longer orphans a
  timed-out child, decodes output with the system OEM code page, and applies
  settings in-process (engineering review PWR-02)**: `PowerCfgRunner` read only
  stdout while stderr was redirected-but-never-read (a chatty stderr fills the
  pipe buffer and deadlocks both sides), ignored the `WaitForExit(30_000)`
  return value (after a timeout it then read `ExitCode`, which throws, and left
  the child running with a half-created plan), and derived the decoding code
  page from the *user* culture (`CurrentCulture...OEMCodePage` — under SYSTEM or
  an en-US user culture Chinese plan names decoded to mojibake, and on .NET the
  required code-pages provider was never registered, so the OEM path silently
  fell back to the console encoding). The runner now drains both pipes with
  async line readers, kills the entire process tree on timeout and returns a
  structured error (partial output still attached, child PID recorded), and
  decodes with the system OEM page (`GetOEMCP` + `CodePagesEncodingProvider` +
  replacement fallback). Settings application and scheme activation moved to the
  in-process Power API (`PowerWriteACValueIndex` / `PowerWriteDCValueIndex` /
  `PowerSetActiveScheme` via powrprof.dll): applying the 11 optimization
  settings (AC + DC) no longer launches 22 `powercfg` processes (enabling the
  plan now spawns about 4 in total), per-item failures are still reported item
  by item with their Win32 error codes and never abort the remaining settings,
  and enumeration / duplicate / rename / delete keep using `powercfg` with exit
  codes checked and stderr appended to failure details. Covered by 13 net new
  deterministic cases (stderr flood and dual-pipe flood complete and stay
  separated, timeout kills the tree with no leftover process, exit-code /
  output fidelity, system-OEM-page encoding with an exact Chinese decode on
  936 systems, the 22-write in-process matrix with per-item error folding and
  activation error propagation); the real powrprof semantics (writes take
  effect on re-activation, missing-setting error codes, SYSTEM-context decode)
  stay with the isolated VM (open-risk item 23). (2026-10-24)
- **Data-directory ACLs are now validated and repaired on every start (engineering
  review ACL-01)**: the provisioner only hardened the data directory when it did
  not exist, so a failed installer `icacls` (or any later drift) left
  `%ProgramData%\GameOptimizer` writable by ordinary users — the very directory
  the SYSTEM Worker reads its configuration from — and nothing ever noticed.
  The App and the Worker now validate the hardened baseline on every start and
  repair it when it drifted: the directory is created with its security
  descriptor in one step (no "create first, harden later" window), an existing
  directory is compared against the baseline and rewritten only when it differs
  (zero writes when it already matches), and the key configuration file
  `games.json` is checked as well — it must still inherit from the directory,
  otherwise a protected / explicitly granted DACL (for example an Everyone write
  ACE added after the fact) is restored to inheritance. Allow grants outside the
  frozen three-SID baseline and baseline ACEs missing their `(OI)(CI)`
  propagation are enumerated as structured findings in the diagnostics report
  and in `worker.log` / `gui.log`, every repair is logged together with the
  pre-repair drift, and a repair that fails or leaves the directory unhardened
  is reported as such instead of being swallowed; explicit Deny ACEs are kept
  (removing one would widen access). Covered by 16 net new deterministic cases
  (Windows 9 for repair / zero-write / write-failure / unprovidable paths and 7
  for the whitelist + file evaluation, Core 5 for the hardened verdict, App 1
  for the report wording, Worker 1 for the selfcheck lines); the ordinary-user
  write-denial and the real-machine repair sequence stay with the isolated VM
  (open-risk item 22). (2026-10-24)
- **Cross cache cleanup is preview-first and only inside a real League install
  (engineering review CROSS-01)**: the cleaner accepted any directory that was
  absolute, existed and was named `Cross`, then recursively deleted its contents
  as administrator on a single click — a wrong manual path (or a junction
  pointing elsewhere) was enough to delete unrelated data. A target now has to
  clear four checks before anything is touched: absolute path with the leaf
  directory named `Cross`, the directory exists, **the target itself is not a
  reparse point** (a junction there would redirect the recursive delete), and
  **the parent carries the League install markers** `LeagueClient.exe` or
  `Game\League of Legends.exe` — the marker check is exact-name, not a "path
  mentions League" guess, because a loose match would reopen exactly this hole;
  drive roots and UNC share roots are rejected as well. Deletion became two
  phases: a call without `Confirmed` is a dry run that resolves and validates the
  target, enumerates the top-level entries and sums their size, and returns
  `RequiresConfirmation` + `EntryCount` + `TotalBytes` **without deleting
  anything**; only the confirmed call re-resolves, re-validates, re-enumerates and
  deletes. Reparse points inside the directory are never followed and never
  deleted (the second attributes check at delete time catches an entry swapped
  for a link between preview and confirm) and are reported as
  `SkippedReparsePoints`, separately from `FailedItems`; an entry whose
  attributes cannot be read is not deleted either and is listed in
  `UnreadableItems`. The tools page therefore shows the target, entry count and
  size first and deletes only on the new "确认清理（不可恢复）" button; "ignore
  running processes" releases the process block only and no longer doubles as the
  delete confirmation, and editing the manual path drops the pending
  confirmation. File-system access moved behind an `ICrossFileSystem` seam (BCL
  implementation in Core) so reparse points, unreadable entries and delete
  failures are injectable — Core keeps zero Windows dependencies. Covered by 14
  net new deterministic cases (Core 9 incl. the marker matrix, a reparse target,
  a skipped reparse entry and the preview/confirm split; App 5 incl. the non-LoL
  rejection, the two-phase wording and the stale-preview invalidation), with
  three reverse-verification rounds (weakened marker check, removed confirm gate,
  reparse flag forced off) failing 1 / 3 / 3 cases respectively before being
  restored. Real League installs, real junctions and the two-step click still
  need the isolated VM / a real machine (open-risk item 21). (2026-10-24)
- **Legacy-settings import trust boundary (engineering review SEC-02)**: the
  upgrade import enumerated `C:\Users\*` and merged every
  `AppData\Local\GameOptimizer\games.json` it found into the machine-level
  configuration, so any local user could plant that file before an
  administrator's first launch and have their process list (and priorities)
  handed to the SYSTEM Worker and to IFEO writes. Only the current user
  (including a roaming profile outside `C:\Users`) and the old install directory
  are auto-imported now; other profiles are discovered as metadata only
  (path / owner / timestamp) and are neither read nor merged until an explicit
  opt-in — the startup import never passes it and lists the pending sources in
  `gui.log` instead, while an administrator who really wants such a file uses
  the game-priority page's "import configuration" (file picker + per-item
  preview + confirmation). Entries are admitted one by one: system-critical
  processes (`smss`, `csrss`, `wininit`, `winlogon`, `services`, `lsass`,
  `lsaiso`, `svchost`, `system`, `idle`, `registry`, `memory compression`;
  case-insensitive, with or without `.exe`) and path-shaped or over-long process
  names are rejected with a per-entry note that records the source, without
  discarding the rest of the file; every merged entry records owner + source,
  and a candidate with no accepted entry no longer writes the machine store or
  renames its original. Covered by 11 net new deterministic cases (Core 8,
  Windows 3); no system-write path was added, so the multi-user real-machine
  scenario stays open (open-risk item 20).
- **Uninstall/installer safety gates and 64-bit registry view (engineering review
  INS-01)**: an uninstall whose cleanup failed still deleted the Worker, leaving
  the surviving WMI subscriptions pointing at a binary that no longer existed —
  a permanent broken chain with no UI entry left to repair it. `Worker uninstall`
  now ends with an independent re-read of the live state: a subscription that is
  still present *or one it cannot confirm* fails the command (the removal call's
  own success report is no longer accepted as proof), and the installer keeps
  **every program file — including the Worker — plus the uninstall registration
  and shortcuts** on a non-zero exit, prints the log path, the usual causes and
  how to retry (the cleanup is idempotent), and only deletes them when the user
  passes an explicit `/FORCE` (which says what is being given up). Installation,
  upgrade and uninstallation now check for a running `GameOptimizer.App.exe` /
  `GameOptimizer.Worker.exe` first (image-name detection, independent of display
  language): interactive mode shows a "close it, then retry" prompt, silent mode
  requests a graceful close (`taskkill` without `/F`, so the App's own close
  guard still defers until maintenance finishes) and waits up to 30 s before
  aborting with exit code `3` — a running executable is never overwritten and
  never force-killed. Registry writes moved to the **64-bit view**
  (`SetRegView 64`), the same view the App/Worker keep `PerfOptionsBackup` and
  `PowerPlan` in, so `HKLM\SOFTWARE\GameOptimizer` no longer splits across
  `WOW6432Node`; in-place upgrades still read the legacy 32-bit `InstallDir`
  (via `.onInit`, since `InstallDirRegKey` runs before any `SetRegView`), and the
  old keys are removed by exact name on install and on uninstall, closing
  open-risk item 5 (no empty shell in either view). Covered by 2 net new Core
  cases (subscription surviving removal, and an inconclusive query reported as
  "cannot confirm" instead of success); the installer (`makensis`) compiles, and
  the VM-side evidence is scripted in `scripts/vm-acceptance/batch7-install-uninstall-gate.ps1`
  (open-risk item 19).
- **Power-plan ownership by fixed GUID, with compensation when creation fails
  (engineering review PWR-01)**: the game scheme was resolved by its localized
  display name, so a user who renamed the plan could no longer re-enable it (and
  the status page reported "not created"), while a same-named plan created by
  another tool could be renamed, rewritten and activated as if it were ours.
  Ownership is now decided by the fixed `af527407-…` GUID only; the name is used
  for creation, renaming back to the canonical name (a failed rename is a
  warning, not a failure) and same-name conflict reporting. A same-name plan with
  a different GUID is reported as a conflict with **zero writes** on enable and is
  never deleted on disable — it is only explained as "not owned by this tool".
  Creation is a multi-step write (duplicate → rename → settings → record the
  previous active scheme → activate) that now deletes the plan it duplicated on
  any failure, including adapter exceptions and a `/duplicatescheme` result whose
  GUID is not the fixed one (an unidentifiable orphan); when that compensation
  delete fails, the failure text names the GUID that may remain, and an already
  existing plan is never deleted when activation fails. Settings became
  best-effort: a setting missing on the current Windows build is reported item by
  item instead of failing the whole plan, so "the plan exists" no longer implies
  "every setting was written". Reading or recording the previous active scheme no
  longer fails silently (warning; delete falls back to Balanced), and clearing
  the record after a successful delete is a warning too. Covered by 22 net new
  deterministic cases (Core 15: renamed plan reused by GUID and renamed back,
  rename / set-active / unexpected-GUID / adapter-throw compensation, failed
  compensation names the residual GUID, settings and state-store failures
  downgraded to warnings, remove-by-GUID keeps a foreign same-name plan and
  reports it; App 7: one shared note formatter plus the Auto-optimize and Status
  surfaces; Windows net 0: the dead name-based parser lookup was replaced by
  GUID-resolution cases). Replacing the 22 `powercfg` launches with the Power API
  stays in PWR-02, so the process model is unchanged.
- **One instance, one writer, and a close that cannot truncate a write
  (engineering review LIFECYCLE-01)**: nothing serialized machine-level state
  across processes — two App launches each ran the startup import and
  reconciliation against the same `games.json` (sharing the `games.json.tmp`
  atomic-replace path), the installer's `migrate-wmi` / `uninstall` could
  interleave a subscription replace with the App's, and the startup maintenance
  was fire-and-forget, so closing the window right after launch killed the
  process in the middle of a WMI replace (the `UiBusyTracker` close guard only
  covered ViewModel operations). Three layers now exist. **Single instance**: the
  App takes `Global\GameOptimizer.App` before it builds the container; a second
  instance shows "already running" and exits, and an unavailable mutex is logged
  as a warning and does not lock the user out (no protection is never pretended).
  **Cross-process write lock**: every `root\subscription` write — the
  transactional replace *and* the legacy-stray cleanup that bypasses the manager
  — runs under `Global\GameOptimizer.SystemState`, shared with the Worker, so no
  process can treat another's half-replaced state as the live snapshot; a write
  that cannot take the lock returns a failure carrying the reason and touches
  nothing (`migrate-wmi` therefore exits `1`, and the installer keeps the old
  scripts and subscriptions). Lock order is fixed (in-process gate → global
  mutex) with no reverse path, and the read-only `Inspect` deliberately takes
  only the in-process gate so the status page keeps working while another process
  writes. **Close protection**: startup maintenance registers with
  `UiBusyTracker` before its task starts, so the existing "defer the close" path
  now covers it. Deliberately out of this lock: IFEO values (single-value,
  snapshotted, idempotent), `games.json` (atomic replace; single instance
  removes the shared temp path), power plans (compensation is PWR-01) and
  `powercfg` process handling (PWR-02) — pushing 22 `powercfg` launches inside
  the global lock would only widen the timeout surface. WMI scopes now carry a
  30 s operation timeout (`WmiNamespaces.OpenSubscription`), so a stopped WMI
  service no longer hangs the startup maintenance or the installer command. The
  optimization-event log serializes appends across processes through the write
  handle's sharing mode (writer `FileShare.Read`, bounded retry ≈ 500 ms, reads
  stay `FileShare.ReadWrite`) instead of a named mutex, keeping Core free of
  Windows-only APIs. Covered by 16 net new deterministic cases (Core 3: another
  writer blocks the append and leaves the file byte-identical, a competitor that
  finishes within the retry window still lands, two instances appending
  concurrently keep all 80 lines; Windows 11: lock denied while another thread
  holds it and reacquirable after release, the given timeout is respected, an
  abandoned mutex from a crashed holder is acquired, the second instance is
  rejected and reacquirable, and — through the manager seam — an unavailable
  lock fails `Create` / `Remove` while calling the write implementation **zero**
  times, with `Inspect` never touching the global lock; App 2: the in-flight
  registration exists before the task starts and drops on completion or on a
  thrown work item). Two reverse-verification rounds are recorded in the task
  record: restoring the old `FileShare.ReadWrite` writer fails the two append
  cases, and letting the manager write without the lock fails both lock cases.
  A forcibly killed process is still outside the guard — the WMI transaction's
  snapshot restore plus the next launch's reconciliation are what converge it.
  Real concurrency timing and the `Global\` mutex ACL between the App and the
  SYSTEM Worker still need the isolated VM (open-risk item 17). (2026-10-24)

- **Incomplete WMI subscriptions are repaired and an empty target list disables
  the subscription (engineering review WMI-02)**: both subscription refreshers
  used to answer `!state.IsComplete` with success, so a half-deleted chain (only
  the filter, only the consumer, a missing binding) was classified as "off" and
  never repaired — the status page kept saying "parts missing" while every
  reconciliation wrote nothing. Conversely, when the user deleted the last game
  the expected query no longer matched the live one, the rebuild was refused
  because `Enable` rejects an empty list, and the old subscription happily kept
  monitoring deleted entries — with `WmiQueryBuilder` producing a literal
  `AND ()` for an empty collection if a caller ever got that far. Live state is
  now classified as `Absent` (no part exists → zero writes, reconciliation does
  not enable anything), `Partial` (some parts exist → **repaired** against the
  current configuration, with the missing parts reported), `Complete` (matches
  the current configuration → zero writes) or `Foreign` (complete but written by
  a previous version / the legacy script / another tool → rebuilt, as the
  MIG-01 convergence promise requires); a failed query is `Unknown` and never
  drives a write. `WmiQueryBuilder` rejects an empty collection instead of
  emitting an event query that can never fire, `Enable` returns a structured
  `DisableRequired` outcome without touching the system, and the reconciliation
  disables the subscription when the target list is empty (zero writes when
  nothing exists), so saving after deleting the last game removes the stale
  subscription and says so on the page. One-click "enable all" maps the empty
  list to *skipped* rather than a failure (an empty list is a valid
  configuration, not an error), and an import only adds a note when it actually
  disabled something. Covered by 37 net new deterministic cases (Core 35:
  completeness model incl. `Classify` drift, the shared reconciliation rules with
  every failure path, both refreshers' partial-repair / empty-list-disable
  wiring, the structured `Enable` outcome, the empty-collection rejection;
  App 2: the save message after deleting the last game, and the toggle refusing
  to "enable" an empty list). 15 of the refresher / rule cases failed against the
  previous algorithm. Real-WMI behaviour of the repair and disable sequences and
  "the callback really stops firing after the subscription is disabled" still
  need the isolated VM (open-risk item 16). (2026-10-24)

- **Rebuilding a WMI subscription is a guarded transaction, not a blind
  delete-then-create (engineering review WMI-01)**: creating a subscription used
  to delete this tool's live filter, consumer and binding first and then rebuild
  them; when any later step failed, only the objects created in that attempt were
  rolled back — the working subscription was simply gone, and since the Worker
  callback chain lives in those objects, auto-optimization stopped silently
  (a UI toggle, a settings import, a startup reconciliation or a one-click
  "enable all" could all hit it). Creation now runs as a transaction: snapshot
  the live three-part set (a failed read fails the operation instead of writing
  on top of an unknown state) → return with **zero writes** when the live WQL,
  callback command line, working directory and binding already match → pre-create
  the new filter and consumer under temporary names (`<name>.staging`) to prove
  the new content is accepted by WMI while the live subscription is still running
  → delete only this tool's exact-named objects → rebuild from the validated
  content → re-read and verify the complete combination → reclaim the staging
  objects. Any failure restores the snapshot (touching only the elements that
  actually diverge) and the failure text says whether that restore succeeded, so
  a broken chain is never reported as success. Removal now verifies that the
  binding is gone too — it used to report success while a dangling
  `__FilterToConsumerBinding` remained — and retries the binding deletion once
  before failing. Because the transaction owns restore, `migrate-wmi` no longer
  rebuilds the legacy subscription itself after a failed migration (the second
  delete-and-create aborted the subscription the transaction had just restored
  and dropped the consumer's working directory); it passes the transaction's
  verdict through. Serialization is still in-process only; cross-process writes
  remain LIFECYCLE-01. Covered by 19 net new deterministic cases against an
  in-memory `IWmiSubscriptionStore` (per-step failure injection, zero-write
  idempotency, partial repair, restore failure reported honestly, binding
  leftover reported); 14 of them failed against the previous algorithm. Real-WMI
  behaviour of the staged replace and "the subscription still fires after a
  failed refresh" still need the isolated VM (open-risk item 15). (2026-10-24)

- **A configuration that cannot be read no longer acts as an empty one (engineering
  review CFG-01)**: `JsonGameSettingsStore.Load` used to answer *any* failure —
  a sharing violation, an antivirus lock, a truncated file — with the built-in
  default list, and both the Worker callbacks and the App's startup
  reconciliation consumed that answer as if it were the user's configuration. A
  single transient IO failure could therefore keep optimizing games the user had
  deleted and rebuild the live WMI subscriptions against the 12 built-in
  entries. Every load now carries a `SettingsLoadOutcome`: `Ok` (read and
  parsed), `Missing` (no file — the built-in list *is* the machine baseline),
  `Corrupt` (file present but malformed / unsupported root / no valid entries)
  and `Transient` (file present but unreadable). `CanApplyToSystem` is the single
  gate and is true only for `Ok` / `Missing`; consumers no longer read
  `Settings` directly when they are about to write system state. Read failures
  are retried three times (40 ms apart) to ride out scanner / atomic-replace
  windows, and a still-unreadable file falls back to the in-process
  last-known-good snapshot so the UI keeps showing the user's real list instead
  of jumping to the built-in one — flagged `Source=LastKnownGood` and still
  blocked from system writes. Refusals are explicit on every path: the Worker
  callback logs the outcome and reason, writes one callback-wide `Failed` event
  and exits `1` without calling the optimization use case; the two subscription
  refreshers fail before even inspecting WMI (their `SettingsLoadResult`
  overloads are the gate, used by the App's startup reconciliation);
  `migrate-wmi` keeps the legacy subscription instead of building a query from
  defaults; `LegacyUserSettingsImporter` only accepts candidates it actually
  read. The status page and the diagnostic report say "configuration unreadable,
  automation paused" and distinguish `LastKnownGood` from the built-in list, so
  "source: built-in defaults" can no longer be read as "the user configured
  nothing". Covered by 20 net new deterministic cases (Core 15: outcome matrix,
  corrupt/missing/transient, locked-file injection, last-known-good, retry
  recovery, both refreshers' gate at zero WMI calls, migrator keeping the legacy
  subscription, status/diagnostics pass-through; Worker 2: both callback
  commands refuse without touching a process and record one failure event; App 3:
  summary and report wording for an unreadable configuration). No new system
  write was introduced, so no isolated-VM row applies; the user-visible wording
  still needs one manual pass on an interactive session (open-risk item 14).
  (2026-10-24)

### Security

- **Every P/Invoke declaration is source-generated and resolves only from
  System32 (engineering review SEC-04)**: the five hand-written `[DllImport]`
  declarations — `PowerWriteACValueIndex` / `PowerWriteDCValueIndex` /
  `PowerSetActiveScheme` (powrprof.dll), `GetOEMCP` (kernel32.dll) and
  `MessageBoxW` (user32.dll) — are now `[LibraryImport]` source-generated
  imports carrying an explicit
  `[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]`. The Worker runs
  at SYSTEM integrity and the App at `requireAdministrator`, so the default DLL
  search order (current directory, PATH, and so on) was a latent search-order
  hijacking surface; both processes now resolve these system DLLs from
  `%WINDIR%\System32` only. The migration is declaration-only: signatures,
  entry points, `SetLastError` and error-code handling are unchanged, `in Guid`
  parameters are pinned as pointers and `MessageBoxW` keeps UTF-16
  (`StringMarshalling.Utf16`, equivalent to the former `CharSet.Unicode`)
  marshalling, and every call site is untouched. The two projects now enable
  `AllowUnsafeBlocks` because the generated stubs marshal through `unsafe`
  pointers (the only unsafe code in the product). The repository contains zero
  bare `[DllImport]` declarations; the 22-case Power API write matrix and the
  936-codepage console-encoding cases pass without modification, proving the
  marshalling semantics did not change. Real powrprof writes and the
  `MessageBoxW` startup-failure dialog stay deferred to the isolated-VM batch
  (open-risk item 23) and static verification respectively; no system write was
  performed on the development machine.

- **Release checksum manifest and a documented privilege boundary (engineering
  review SEC-03)**: tag releases now publish a `SHA256SUMS.txt` manifest —
  generated by CI right after the NSIS package is built and attached to both
  the workflow artifact and the GitHub Release — in the standard sha256sum
  format (lowercase digest, two-space separator, LF endings). The generator,
  `scripts/build-release-checksums.ps1`, is shared with
  `scripts/build-winui.ps1`, so locally built installers carry the same
  manifest; it never hashes its own previous output into a fresh manifest and
  writes nothing when the glob matches nothing or spans directories. README
  and the user guide document how to verify a downloaded installer with
  `Get-FileHash`, and state the honest scope plainly: a hash proves integrity
  (detects a corrupted or swapped download), not origin — the manifest ships
  in the same Release it describes, so origin verification still needs
  Authenticode signing, which stays an open item pending a certificate or
  hosted signing service (open-risk item 7, now narrowed to signing alone).
  The elevated-process boundary is written down in
  [system-integration.md](docs/system-integration.md): the whole App process
  (rendering, JSON parsing, file pickers) runs at high integrity under
  `requireAdministrator` — that is the current, honest architecture — while
  every privileged write stays behind Core use cases and Windows adapters;
  the long-term medium-integrity UI + broker rework is registered as a
  separate conditional item (open-risk item 27). Import file-size and source
  limits were already delivered by SET-02 (5 MB / entry caps / schemaVersion
  gate) and SEC-02 (import trust boundary), so no product code changed in
  this task and the deterministic test counts are unchanged.

## [1.0.0] - 2026-10-24

> First release after the WinUI 3 / .NET 10 rewrite. Entries are newest-first
> (older entries appear further down); engineering detail (acceptance evidence,
> test counts, defect localisation) lives in the task records under
> `docs/development/review-tasks/` and `docs/archive/`.

### Added

- **Documentation single-source cleanup and a stricter docs gate (2026-10-24)**:
  `docs/README.md` is now the only documentation map (`AGENTS.md` and
  `CONTRIBUTING.md` link to it instead of keeping their own copies), the
  per-change test baseline history moved to
  `docs/development/test-baseline-history.md`, and `scripts/check-doc-links.ps1`
  additionally validates `#fragment` anchors against GitHub heading slugs and
  HTML ids, balanced code fences, one H1 per document, and heading levels.
  `.gitignore` now whitelists `docs/assets/**` so documentation screenshots and
  donation QR codes can be committed.
- **One-click self-check diagnostic report (engineering review FEAT-04)**: the
  tools page gains a "generate report" action that runs one read-only health
  check and renders the result as copyable text — version, run identity,
  system capability (logical processor count with the >64 structural verdict),
  both WMI subscriptions' three-part state, IFEO backup names, power plan
  state, Worker executability and the data directory's ACL hardening
  (checked against the same baseline the installer and the provisioner write:
  SYSTEM / Administrators full control, Users read-only, inheritance
  disabled). The aggregation lives in a single Core use case
  (`DiagnosticsService`) that both the Worker `selfcheck` command (now behind
  the `IWorkerUseCases` seam, logging one `selfcheck[<section>]` line per
  section) and the App share; any section's failure isolates to that section —
  the report is still produced in full with the failure reason attached — and
  the use case performs zero writes, so no isolated-VM row applies. The report
  is a pure structured model (no presentation strings in Core, per COPY-01);
  the Tools page renders it, a copy button transfers it to the clipboard
  (the report is **never written to disk**, and the masking switch hides the
  user name and absolute paths while re-rendering without re-querying), and
  `selfcheck` keeps exit code 0 whenever the report is produced — it is a
  diagnostic, not a repair. The Windows adapter's new read-only ACL inspector
  evaluates ACEs with primitive rights only: composite values (`Modify` /
  `FullControl`) carry the `Synchronize` bit, which had misjudged icacls's
  standard read-only entry ("ReadAndExecute, Synchronize") as writable — caught
  by a test that aligns the evaluation directly with `CreateHardenedSecurity`.
  Covered by 31 net new deterministic cases (Core 11 fault isolation / >64
  verdict / read-only boundary, Windows 6 ACL evaluation aligned with the
  hardening baseline, Worker 2 selfcheck cases added in place of 1 seam-less
  case (+1 net), App 13 rendering / masking / gating / zero system writes);
  one pre-existing Events-panel test had a wait race (it used the
  synchronously-set `IsBusy` as its synchronization point) that the added
  parallel load exposed — fixed
  by waiting on the read having started, per the flaky policy, not by
  re-running to green. The report's content still needs one manual real-machine
  verification against live subscriptions / backups / DACLs, registered as
  open-risk item 13 alongside the deferred WMI / IFEO re-checks. (2026-10-08)

- **Configuration export / import (engineering review FEAT-03)**: the game
  priority page can now take the machine-level game list out to a file and
  bring it back. Export shows the complete text first and only writes after the
  user confirms (the preview dialog, then the WinUI save picker); the file has
  the exact `games.json` schema — the same writer as the store, so the two
  cannot drift — is UTF-8 without BOM, and contains only name / process /
  priority (no PID, user name, path or machine identifier). Import reads the
  candidate file, validates every entry through the **same** mapping the store's
  `Load` uses (`MapGame` / `MapAntiCheat`, now internal seams, plus
  `GameSettingsValidator`) and produces a **difference preview** before writing
  anything: new, overwrite (same process name with a different value),
  identical (no change needed — counted separately so the summary does not
  overstate what will change) and invalid (skipped with the reason, located by
  name / process / index). Two safety properties cannot be bypassed: nothing is
  written before the user confirms, and the current `games.json` is **backed up
  first** (`games.json.Import-<timestamp>.bak`, the same naming family as the
  existing `*.Legacy-*.bak` / `*.Invalid-*.bak`) — if the backup fails the
  import is cancelled instead of leaving an unrollbackable overwrite. The merge
  is **by process name, not a replacement**: entries absent from the imported
  file stay untouched, same-name entries take the imported value, and the write
  still goes through the atomic save path. After a successful import both WMI
  subscriptions are reconciled against the new lists (the same path the page's
  own saves use: rebuild only when the subscription is enabled and drifted); a
  failed reconciliation is reported as a note and never rolls back the written
  configuration — the next launch's existing reconciliation converges. Covered
  by 23 Core cases (byte-identical schema, export round-trip, the four
  difference kinds, duplicate process names inside the file, "no write before
  confirmation", backup content / naming / cancellation-on-backup-failure /
  save-failure, merge semantics, subscription reconciliation, export→import
  restore) and 8 App cases (preview writes nothing, busy gating, result text,
  import rebuilds both subscriptions with their own lists, backup failure keeps
  the dialog open); five reverse-verification rounds confirmed the new
  assertions discriminate. The export format is the existing `games.json`
  schema, so COPY-01 stays suspended (data crosses the process boundary, not
  the Core use-case messages). The isolated-VM evidence is **not collected** (an
  import rewrites machine-level configuration) — the assertions are recorded in
  `vm-acceptance` batch 3 §5 alongside new `config-export` / `config-preview` /
  `config-import` harness commands, the pickers' behaviour under elevation is
  registered as open-risk item 12, and the WinUI surface was not smoke-tested
  (no interactive session). (2026-10-08)

- **Game / anti-cheat preset library (engineering review FEAT-02)**: the game
  priority page gains an "add preset" dialog listing a built-in catalog
  (`GamePresetCatalog`, 30 games + 8 anti-cheat entries) so a list entry no
  longer has to be typed in by hand. Selecting entries writes them through the
  existing Core use cases — each entry goes through the same
  `GameSettingsValidator` check, case-insensitive process-name de-duplication
  and atomic `games.json` save as the manual "add game" path — and the outcome
  is folded per entry: newly added, skipped as already present (with the target
  names echoed in the page message, not silently dropped) or failed (invalid
  entry / save failure, with the reason). Because anti-cheat entries previously
  had no CRUD use case at all (they only came from the built-in fallback and
  the legacy import), `GameSettingsService` gained `AddAntiCheat` in exactly
  the `AddGame` shape plus the batch forms `AddGames` / `AddAntiCheats`. The
  catalog is **independent of `DefaultSettings`** — the fallback list is what
  the tool runs on when `games.json` is missing, the catalog is what the user
  may choose from; every fallback entry is also available as a preset (so a
  deleted default can be added back), the fallback file itself is untouched,
  and a test pins that. Adding presets deliberately **writes only the
  configuration**: no WMI subscription is enabled or reconciled on this path
  (the subscription's monitored list converges through the existing startup
  reconciliation), no power plan is touched — pinned by an App test asserting
  zero WMI calls (reverse verification confirmed the assertion discriminates).
  Covered by 13 Core cases (catalog self-consistency and the batch three-state
  folding, including "empty batch writes nothing" and "save failure never
  claims success") and 5 App cases (the Core-only path with no subscription
  writes, duplicate echo, invalid entry keeping the dialog open, empty
  selection, busy rejection). The UI itself was not smoke-tested on a real
  machine (the build is `requireAdministrator` and no interactive session was
  available) — visibility evidence is the App interaction regression, same
  handling as MAINT-02 / FEAT-01. (2026-10-08)

- **Optimization-events panel (engineering review FEAT-01, form B)**: the
  unattended WMI callbacks now leave a machine-level **structured** outcome
  record next to the logs —
  `%ProgramData%\GameOptimizer\logs\optimize-events.jsonl`, one JSON line per
  target with `timestamp` / `operation` (the callback command name) / `target` /
  `processId` / `status` (`OperationStatus`), deliberately **without** the
  Chinese message the Core use cases return, so presentation text stays in the
  App and `worker.log` remains the authoritative record. A seventh navigation
  page ("优化事件") reads it read-only: newest first, columns mapped from the
  structured fields, a `隐藏 PID` masking switch, refresh on page visibility plus
  a manual refresh, all gated by the existing `ExclusiveOperationRunner` /
  `UiBusyTracker` machinery — the page has no way to write system state, and a
  test pins that it never calls `Append`. The record sits in the already
  hardened `logs` directory (whose ACLs are declared with `(OI)` /
  `ObjectInherit`, so child files are expected to inherit them — that
  inheritance is not yet verified on a real machine and is registered as
  open-risk item 11), rolls over at the same 5 MB / `.1` `.2` policy as the
  logger, is opened with `FileShare.ReadWrite` on both sides so a callback
  appending and a panel reading cannot exclude each other,
  and its reader skips lines it cannot parse (torn tail, rotation residue,
  unknown `status`) instead of guessing an outcome — while a file it cannot
  open fails loudly ("cannot read" is not "no events", ERR-01). A failed append
  only warns in `worker.log` and never changes a callback's exit code. A
  structural refusal now also records one callback-wide row (empty target) so
  the panel can tell "the callback never ran" from "it ran and was refused" —
  previously only an exit-code-1 line in the log distinguished them. Covered by
  25 Core (format / tail read / rotation / rotation-blocked / tolerance), 10 Worker (field mapping,
  per-command names, refusal row, non-callback commands write nothing, append
  failure keeps the exit code) and 11 App (mapping, ordering including
  same-timestamp ties, capacity, masking, busy gating, failure folding,
  read-only boundary) deterministic cases; `vm-acceptance` batch 4 gained a
  section that inspects the generated file and its ACL when that batch is run
  (the batch itself has not been re-run — no isolated VM was available, and the
  WinUI surface was not smoke-tested either).
  Choosing form B is what keeps COPY-01 suspended (form A, parsing the existing
  Chinese log lines, would have made the message a programmatic consumer
  surface); the decision is recorded in `docs/dev-spec.md`. (2026-10-08)

- Worker command routing is now a testable seam with a locked exit-code matrix
  (engineering review WORKER-01): `Program.Main` only provisions the data
  directory and creates the logger, then hands the arguments to the new
  internal `CommandRouter`, which performs the dispatch and maps every
  command's result object to `0` / `1` / `2`; the Core use cases and Windows
  adapters it used to construct inline now live behind the replaceable
  `IWorkerUseCases` seam (`WorkerUseCases` is the real composition, built per
  command exactly as before). The new `GameOptimizer.Worker.Tests` project
  (28 deterministic cases, registered in the solution, CI and
  `scripts/build-winui.ps1`) injects a fake seam and pins the matrix for all
  six commands — argument-count and unknown-command usage errors, the two
  callback branches, the `migrate-wmi` path guard and uninstall step failures —
  without touching WMI, the registry, `powercfg` or real processes. (2026-10-08)

- Deterministic unit coverage for `IfeoPriorityStore`, the highest-risk
  system module (engineering review TEST-03): the registry access surface
  moved behind an internal `IIfeoRegistryRoot` / `IRegistryKeyHandle` seam
  (the real `IfeoRegistryAccess` adapter delegates verbatim to
  Microsoft.Win32) and the decision points were extracted as internal
  static pure functions — snapshot keep-first-record, persisted
  value/kind mapping, empty-shell detection, backed-up-name resolution
  and the two-values-only key cleanup scope — with all logic moved
  verbatim and the `PerfOptionsBackup` format unchanged. 62 new
  deterministic cases (Windows.Tests baseline 69 → 131) drive the full
  write → snapshot → restore → backup-cleanup chain on an in-memory
  registry: frozen backup format (5-value and full 9-value shapes),
  no-backup-no-touch (`NotOwned`), foreign values like `Debugger`
  preserved, exact-kind restore, empty-shell scope, idempotent
  re-removal, external-deletion robustness and backup enumeration; the
  pure-function matrix also pins that the two-argument `Enum.TryParse`
  is case-sensitive while `Unknown` is a defined `RegistryValueKind`
  member. No system-behavior change; real-registry behavior stays
  covered by the `GAMEOPTIMIZER_ITEST=1` gated read-only checks and the
  2026-10-07 VM-01 acceptance record. (2026-10-07)

- Engineering review execution plan for the 2026-10-07 round
  (`docs/engineering-review-execution-plan-2026-10-07.md`, indexed as the
  current plan in `docs/README.md` at the time; the 2026-10-06 plan stays
  archived — note: this plan was itself archived on 2026-10-08 as
  `docs/archive/engineering-review-execution-plan-2026-10-07.md` with its
  task definitions split into `docs/development/review-tasks/2026-10-07/`):
  static-review findings registered as a problem/acceptance matrix — P1:
  CONC-01 (serialize concurrent access to the shared WMI subscription
  manager singleton), TEST-03 (unit-testable seams and coverage for the
  untested `IfeoPriorityStore`), WORKER-01 (symmetric Worker exit-code
  semantics plus a testable command router); P2: CI-01 (machine-enforce
  the zero-warning gate in CI), ERR-01 (distinguish process-enumeration
  failure from "not found"), MAINT-02 (converge the five duplicated
  ViewModel exclusive-execution templates, inheriting the MAINT-01
  observation), MAINT-03 (split the longest methods); condition-triggered:
  COPY-01 (extract user-facing copy from Core use cases). Includes the
  review baseline, priority definitions, recommended execution order,
  four feature candidates (live optimization-event panel, game preset
  library, config export/import, one-click self-check report) and risk
  triage. (2026-10-07)

- Documentation audit fixes and new fact-maintenance docs
  (2026-10-07): `docs/dev-spec.md` now owns the mutable engineering facts —
  the current deterministic test baseline (the single maintenance point for
  test counts; `AGENTS.md` no longer carries inline numbers), the
  documentation source-of-truth map, and the settled review-decision index —
  and `docs/development/open-risks.md` is the unified open-risk registry
  (nine condition-triggered entries distilled from the review plan §9 and
  the VM acceptance record). Audit fixes: `docs/troubleshooting.md` now
  states the settled >64-logical-processor policy (SYS-01) instead of the
  pre-decision "difference under review" wording; the VM acceptance record's
  batch-6 run count now matches the retained transcripts; `docs/README.md`
  no longer describes VM acceptance as pending; README / CONTRIBUTING now
  mention the `App.Tests` project alongside Core / Windows; the user
  guide's FAQ section was consolidated into README's FAQ as the single
  source (the guide links to it); and the duplicated WMI inspection command
  block in `AGENTS.md` was replaced by pointers to the canonical listing in
  `docs/system-integration.md` (troubleshooting keeps its tool-scoped
  filtered variant).

- App/UI core-interaction regression coverage in a new
  `tests/GameOptimizer.App.Tests` project (engineering review TEST-02):
  46 xUnit cases wire the three page ViewModels (status overview,
  auto-optimize, game priority) plus `UiBusyTracker` to the real Core use
  cases backed by in-memory fakes of every system-port interface, mirroring
  the `App.xaml.cs` composition root — no XAML is instantiated and no real
  WMI / registry / powercfg state is touched. Locked behaviors include the
  status cards' Pending / Normal / Caution / Error wording and per-section
  failure isolation, settings-source and fallback summaries, the auto-optimize
  toggles' three states (unknown → backfilled → busy-rejected) with exact
  Worker callback command lines, immediate optimization wording (including
  the >64-logical-processor unsupported path), one-click step progress /
  cancellation / revert semantics, per-game IFEO toggle and
  Removed / NotOwned / Error outcomes, game add / update / remove validation
  (duplicate process, empty values, missing target), and the
  save-then-reconcile affinity-subscription rebuild. The only test seam is
  `CopyLocalLockFileAssemblies=true` in the test csproj (`UseWinUI=true`
  keeps the test project a Library where the .NET SDK does not copy package
  runtime assets, which crashed testhost at startup); no product code
  changed. Solution, CI workflow, `build-winui.ps1` and docs now run the
  project as part of the deterministic gate. (2026-10-07)

- Deterministic behavior tests for the LoL install-path prober
  (engineering review TEST-01): the pure parsing / candidate-ordering logic
  was extracted from `LoLPathProber.CollectCandidates` into internal static
  functions — WeGame library two-level candidate expansion (parent before
  child), `config.json` WeGameApps-root parsing, the config-file read with
  its swallow-failures behavior, the WeGameApp registry value-name and
  uninstall-entry display-name filters, and the six-source priority merge
  with case-insensitive first-occurrence dedup. 40 new test cases in
  `LoLPathProberTests` lock these behaviors on temp directories without
  touching the real registry or install state; the probing sources and
  their ordering are unchanged and the `GAMEOPTIMIZER_ITEST=1`-gated
  read-only smoke test remains in place. (2026-10-07)

- Refactor P6: legacy user-settings import on upgrade — `LegacyUserSettingsImporter`
  (Core) merges the old per-user and install-directory `games.json` copies
  into the machine-level store by process name (newest file wins, every
  conflict recorded), writes atomically and renames each consumed original
  to `games.json.migrated-<owner>-<timestamp>.bak` without deleting it;
  it is a no-op once the machine-level file exists, and a failure leaves
  every original untouched. `LegacyUserSettingsLocator` (Windows) discovers
  the candidates (`%LocalAppData%\GameOptimizer` per profile plus the
  current user and the old install directory) and skips inaccessible
  profiles. (P6)
- Refactor P6: `AntiCheatSubscriptionRefresher` (Core) mirrors the
  game-affinity refresher, so App startup can converge an upgraded install
  to subscriptions whose WQL matches the imported settings (import →
  subscription migration → refresh). (P6)
- Refactor P6: the installer removes the legacy entry files only after
  `migrate-wmi` succeeds — on failure the old script and subscriptions stay
  in place so the previous version can still be restored — and keeps the
  old install-directory `games.json` for the importer; uninstall also
  removes the legacy shortcuts and the per-user `GameOptimizerDataDir`
  environment variable. (P6)
- Refactor P5: full WinUI page set behind a navigation shell — the main
  window hosts status overview (home), auto-optimize, game priority,
  tools, log and about pages as DI singletons, wiring every P3 use case
  registered in the composition root to its user-facing surface.
  (P5)
- Refactor P5: one-click optimization orchestration as a Core use case —
  `OneClickOptimizationService` applies the same step sequence as the
  legacy `Enable-AllOptimizations` (anti-cheat subscription, immediate
  optimization, IFEO priorities, game affinity subscription, power plan),
  reports per-step success/failure/skip, streams progress, honours
  cancellation only between steps and reverts exactly the steps that
  changed system state; the auto-optimize page renders the planned step
  list up front and offers a "revert applied steps" entry regardless of
  failures. Each subscription receives its own worker callback command
  (optimize-anticheat vs optimize-game-affinity). (P5)
- Refactor P5: subscription refresh after settings changes —
  `GameAffinitySubscriptionRefresher.RefreshIfEnabled` rebuilds the game
  affinity subscription from the saved game list whenever it is enabled,
  keeping the live WQL in sync with the configuration; inspection
  failures are reported instead of silently skipped. (P5)
- Refactor P5: honest toggle semantics — switches show the real system
  state with loading presented separately (disabled "detecting" until the
  query returns, programmatic backfill never triggers a modification);
  game add/edit/delete go through a dialog with client-side and
  server-side validation (duplicate process names, empty values,
  out-of-range priorities stay in the dialog until fixed). (P5)
- Refactor P5: busy-aware window lifecycle — every long-running
  operation runs on the thread pool under a per-page exclusive gate
  (re-entrancy rejected) and registers with a UI busy tracker; closing
  the window while operations are in flight is deferred with an InfoBar
  notice and replayed automatically once they finish. The tools page
  covers Cross cache cleaning (auto probe, manual path, explicit
  user-confirmed ignore-running retry) and shortcut creation; the log
  page shows the tail of gui.log / worker.log. (P5)

- Refactor P4: Worker as the WMI permanent-subscription callback target —
  `GameOptimizer.Worker.exe optimize-anticheat` / `optimize-game-affinity`
  replace the legacy `SetAntiCheatOptimizer.ps1` `-Silent` callbacks; the
  worker loads machine-level settings from the ACL-protected data directory
  (no user-profile reliance), logs per-process outcomes to `worker.log` and
  keeps the exit-code contract 0/1/2 while accepting only fixed commands.
  (P4)
- Refactor P4: subscription callbacks point at the Worker with an absolute,
  quoted executable path and an explicit `WorkingDirectory` on the
  `CommandLineEventConsumer` (no PATH / user-environment dependence); the
  anti-cheat subscription service mirrors the game-affinity one and both
  build their WQL from current settings, normalizing missing `.exe`
  suffixes on hand-edited entries. (P4)
- Refactor P4: legacy subscription migration — the migrator identifies
  subscriptions whose consumer command line references
  `SetAntiCheatOptimizer.ps1` (covering the stable-named pair and stray
  copies), verifies the Worker executable before touching anything,
  replaces each subscription in place, restores the legacy subscription
  from a snapshot when creation fails, precisely cleans up remnants
  (bindings by exact `__RELPATH` reference, then consumer, then filters
  only when no binding references them) and finally re-scans so no
  consumer still references the legacy script. It runs from the NSIS
  install section (`migrate-wmi`) and again idempotently at first App
  launch. (P4)
- Refactor P4: defined uninstall policy — the Worker `uninstall` command
  (invoked by NSIS before file removal) always removes both tool-owned WMI
  subscriptions, restores every IFEO process recorded in the tool's backup
  (backups now persist the original process name; the legacy PowerShell
  `PerfOptionsExists` flag is honoured on read), and deletes the game power
  plan with previous-active-scheme restoration; user data under
  `%ProgramData%\GameOptimizer` is kept unless the user opts in during
  uninstall. Two `GAMEOPTIMIZER_ITEST=1`-gated WMI integration tests cover
  legacy subscription discovery/removal and WorkingDirectory persistence
  for isolated VMs. (P4)

- Refactor P3: settings persistence and migration — `games.json` is saved
  atomically (temp file + replace, UTF-8 no BOM, canonical property names,
  non-ASCII unescaped for hand editing); the legacy mixed-array format now
  auto-migrates on load with the original backed up (`*.Legacy-<ts>.bak`,
  corrupt files are backed up as `*.Invalid-<ts>.bak` and left untouched); a
  `GameSettingsService` use case adds/updates/removes games with shared
  validation and duplicate-process rejection. (P3-1)
- Refactor P3: IFEO priority store — original `PerfOptions` values, registry
  kinds and existence are snapshotted under `HKLM\SOFTWARE\GameOptimizer\
  PerfOptionsBackup` before first write; removal restores only the two
  tool-owned values with their exact kinds, deletes tool-created keys only
  when empty, never recurses into foreign IFEO subtrees and reports
  `NotOwned` (not failure) when nothing was set. (P3-1)
- Refactor P3: immediate process optimization — anti-cheat runtime priority
  and last-core CPU affinity, and game affinity that clears only core 0;
  >64-logical-processor machines refuse the anti-cheat last-core binding
  (single mask cannot span processor groups), process exit / access denied /
  not-running outcomes are reported per process. A shared operation-result
  vocabulary (Succeeded/Failed/Skipped + batch counts) keeps failures
  observable. (P3-2, P3-3; the >64 policy was settled for both paths by
  SYS-01 — see Changed)
- Refactor P3: WMI permanent subscription manager — create / inspect / exact
  remove with three-part (filter + consumer + binding) verification, precise
  name matching, rollback on partial failure and idempotent re-runs; the
  game-affinity subscription use case builds its WQL from the current game
  list and keeps the consumer command line a parameter for P4's Worker
  callback. (P3-3)
- Refactor P3: game power plan service — creation from the built-in high
  performance template with a fixed GUID, idempotent update of an existing
  plan, every `powercfg` invocation's exit code checked (per-setting failure
  collection), the previously active scheme recorded before activation and
  restored on delete with the built-in Balanced fallback; deletion is
  cancelled when the active scheme cannot be determined. (P3-4)
- Refactor P3: LoL Cross cache cleaner with probing (WeGame / Riot defaults,
  registry, config.json, uninstall entries) separated from deletion; only
  existing `Cross` directories may be cleaned, running League client
  processes block until confirmed, and locked items are reported one by one.
- Refactor P3: desktop shortcut service (WScript.Shell COM via IDispatch) for
  the App executable; 90 automated tests (Core 79 + Windows 11) cover the
  migrated behavior; read-only integration probes are gated behind
  `GAMEOPTIMIZER_ITEST=1` for isolated VMs. (P3)

- Refactor P2: .NET 10 solution skeleton (`GameOptimizer.slnx`, SDK pinned to
  10.0.400 via `global.json`, x64-only via `Directory.Build.props`) with four
  new projects — `GameOptimizer.Core` (domain model, use cases, interfaces,
  unified file logger), `GameOptimizer.Windows` (WMI / power plan / IFEO
  adapters, `%ProgramData%\GameOptimizer` data locations with minimal-ACL
  provisioning), `GameOptimizer.Worker` (headless WinExe entry for the future
  WMI callback, `selfcheck` / `--version` commands, documented exit codes) and
  `GameOptimizer.App` (WinUI 3 unpackaged shell, `requireAdministrator`
  manifest, MVVM status page with busy-state-gated refresh command and a DI
  composition root). System access is confined to the Windows adapters;
  ViewModels and XAML code-behind only see Core interfaces. (P2)
- Refactor P2: read-only status query vertical slice — status page → Core use
  case (`OptimizerStatusService`) → Windows inspectors (WMI subscription
  three-part check, power plan via `powercfg` with locale-safe GUID parsing,
  read-only IFEO `PerfOptions` lookup) → structured status result. Any
  inspector failure isolates to its own section. (P2)
- Refactor P2: NSIS installer for the new stack (`src/Installer/GameOptimizer.nsi`)
  plus `scripts/build-winui.ps1` (build → test → publish → package). Deployment
  strategy: self-contained Windows App SDK runtime (no bootstrapper, no runtime
  install); the WinUI split package is referenced instead of the meta package to
  skip the AI/ML payload. Installer writes `EstimatedSize`/uninstall keys,
  installs the Worker into its own subdirectory (future absolute WMI callback
  target) and hardens `%ProgramData%\GameOptimizer` ACLs via `icacls` (SYSTEM and
  Administrators full control, Users read-only, inheritance disabled). (P2)
- 39 .NET tests: settings validation/priority-enum locks, JSON settings store
  (new format, corrupt file, legacy array explicit fallback, per-item
  skip-with-warning), status use-case orchestration with fake inspectors,
  powercfg output parsing (zh-CN and en-US samples). Real-system integration
  tests are gated behind `GAMEOPTIMIZER_ITEST=1` for isolated VMs. (P2)

- Refactor P1: versioned root-object format for `games.json`
  (`{ "schemaVersion": 1, "games": [...], "antiCheat": [...] }`) with an automatic
  migrator for the legacy mixed-array format; user-customized games, priorities and
  anti-cheat entries are preserved, the original file is backed up before any write,
  and corrupt files are reported instead of silently overwritten. (P1)
- Structured status DTO: the entry script now emits a single-line JSON status document
  (`-QueryStatus` / existing query switches) that the GUI parses with System.Text.Json,
  replacing the ad-hoc `OK|MISSING|ON|OFF` stdout text markers. (P1)
- Ownership tracking for system state written by GameOptimizer: original IFEO
  `PerfOptions` values (value, type, existence) are recorded before first write under
  `HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup`, and the previously active power
  scheme is recorded under `HKLM\SOFTWARE\GameOptimizer\PowerPlan` before activation. (P1)
- 14 new Pester tests covering legacy-format migration, priority name mappings,
  WQL quote escaping, the status DTO and atomic file writes. (P1)

### Changed

- The four feature candidates of the 2026-10-07 plan were chartered as execution
  items (engineering review, documentation only — no source, test or behavior change).
  The plan's "推荐新功能" candidate table is gone: each candidate now carries a task
  definition in §4.4 in the same shape as the defect tasks — status, value and user
  scenario, source-verified landing facts, direction, acceptance and boundaries — as
  FEAT-01 (live optimization-event panel), FEAT-02 (game preset library), FEAT-03
  (config export/import) and FEAT-04 (one-click self-check diagnostic report). All four
  were chartered only at that moment — each was implemented later the same day (see the
  Added entries above); §5 Phase 5 and the §4.6 task index now point at them, and the
  section deletion shifted the top-level numbering (不纳入本轮的事项 §7→§6, 完成定义 §8→§7,
  剩余风险分诊 §9→§8, 阶段汇报模板 §10→§9) with the in-document pointers repaired to match.
  The landing facts are current-code checks, not candidate-table restatements: `selfcheck`
  today writes two log lines and is not behind `IWorkerUseCases`, the log tail is read by
  direct file IO inside `LogViewModel`, `GameSettingsService.AddGame` already rejects
  duplicate process names case-insensitively, and `OptimizerStatusService` already
  aggregates per-section read-only inspectors — so FEAT-01 names a form decision
  (parse the existing Chinese message lines versus have the Worker write structured
  events) and records that only the first choice would establish COPY-01's trigger.
  Chartering alone does not: `docs/dev-spec.md`, the open-risks registry entry 10 and the
  plan's §4.3 were updated to state that the gate is "the candidate needs structured
  outcomes when built", not "the candidate is listed". The 2026-10-06 round's two
  candidates that were never carried forward (per-game profile, before/after measurement
  wizard) stay explicitly unchartered in §4.5. (2026-10-08)

- The conditional COPY-01 item was re-measured and re-gated (engineering review
  COPY-01, documentation only — no source, test or behavior change). The plan gates
  Core display-text externalization on a second-language need or on messages being
  consumed programmatically, and the 2026-10-08 assessment confirmed neither: the
  source tree carries no `.resx`, satellite assembly, resource manager or
  `NeutralResourcesLanguage` attribute (the four `.pri` files under
  `artifacts/publish/` are WinUI runtime resource indexes, not localization
  resources), the only `CultureInfo` reference in `src/` is the OEM-codepage decode in
  `PowerCfgRunner`, and none of the four §6 feature candidates has been opened. The
  round's original estimate was replaced with measurements — all 39 Core files contain
  Chinese, but 347 of the 503 CJK lines are comments and the runtime string literals
  live in only 20 files / 156 lines, against 45 `Message` / `Error` reference sites in
  App and Worker. Three carve-outs were registered as **not** presentation text, so a
  future pass cannot sweep them up: `KnownIdentifiers.PowerPlanName` (the game power
  plan name, byte-identical to the legacy PowerShell implementation and frozen for
  upgrade migration), the `DefaultSettings` entry names (user data persisted to
  `games.json`) and `PriorityNames` (a documented Core responsibility, and the one
  place Core composes display text straight into a runtime message —
  `RuntimeOptimizationService.cs:90`). The task index, risk-triage table and the
  open-risks registry now record explicit re-trigger criteria instead of a bare
  "conditional". (2026-10-08)

- The three longest methods in the repository were split into single-purpose
  units (engineering review MAINT-03, structural only — no behavior change).
  `LoLPathProber.CollectCandidates` (149 lines of six-source probing) became six
  `ProbeXxx` methods plus a 9-line composition that binds each source to its
  merge parameter by name; every probe still returns a materialized list, so
  with C#'s left-to-right argument evaluation the probing order, the registry
  paths / value filters and each source's own failure containment are exactly
  what they were. `JsonGameSettingsStore.Load` (101 lines mixing parsing, the
  migration decision and warning collection) became a root-kind dispatch above
  `ParseRootObject` (with `ReadSchemaVersion` / `ReadGames` / `ReadAntiCheat`),
  and the legacy path split the same way — `LoadLegacyArray` keeps the migrate
  decision, `ReadLegacyArrayEntries` parses without writing; the `try` scope,
  the warning order, the unsupported-root fallback and the
  `*.Legacy-*.bak` / `*.Invalid-*.bak` backup semantics are unchanged. In
  `AutoOptimizeViewModel`, `RunOneClickAsync` (61 lines) handed request building,
  step seeding and outcome rendering to three helpers. The dependency-grouping
  evaluation for that ViewModel settled on *keeping* the 11 injections: five of
  the eight system use cases it calls are consumed only by this page (a facade
  would be single-consumer), the multi-step aggregation already exists in Core
  (`OneClickOptimizationService`) and the subscription mirror pairs stay separate,
  so the concern was method size, not layering — recorded as a settled decision in
  [`docs/dev-spec.md`](docs/dev-spec.md). Behavior-unchanged evidence: the 19 + 13
  + 19 pre-existing cases covering the probe helpers, the settings store and the
  page pass unmodified, and 10 reverse-verification rounds re-broke the moved code
  one piece at a time. Four new deterministic cases (Core.Tests 146 → 149,
  App.Tests 69 → 70) close two gaps a reverse-verification round exposed as
  previously silent: the one-click request wiring each subscription to its own
  Worker callback command and its own process list, and the settings loader's
  unsupported-root fallback plus the missing / newer `schemaVersion` warnings.
  Registry / drive / file reads, the `games.json` format and every system-write
  path are untouched, so no isolated-VM row is added; the six probes keep their
  previous coverage level (the `GAMEOPTIMIZER_ITEST=1` gated probe smoke test),
  since probing cannot be tested deterministically without a registry seam —
  that gated read-only test was executed on a real machine and still resolves an
  installed WeGame library end to end.

- The ViewModel exclusive-execution template now has a single implementation
  (engineering review MAINT-02, closing the MAINT-01 orchestration
  observation): the `IsBusy` check → `UiBusyTracker.Begin()` → try/catch →
  `LastMessage` → `finally` reset → command-requery sequence was written out
  five times (three near line-for-line copies in the Auto-optimize, Game
  priority and Tools ViewModels plus two inline variants), and the
  `GamePriorityViewModel` wrapper `_ = await RunExclusiveCoreAsync(...)` threw
  away the error message that wrapper was specifically designed to return.
  Both moved into the new internal `ExclusiveOperationRunner`
  (`src/GameOptimizer.App/ExclusiveOperationRunner.cs`), which owns the busy
  gate, the in-flight registration, the exception folding and the command
  refresh; each ViewModel keeps its own observable `IsBusy` / `LastMessage`,
  so no XAML binding changed, the requery callback is passed per call site
  (the two places that never refreshed command availability still do not), and
  page-specific failure wording is preserved through an override. The discarded
  return value is gone — the toggle path fires the runner and reads the folded
  message from `LastMessage`, while the game-save path returns it to the edit
  dialog as before; the `CanModify_` underscore workaround for the
  property/method name clash is now `CanModifyAll()`. Shared presentation text
  also collapsed to one place (`ViewModels/ViewModelText.cs`): the WMI
  three-part detail line existed twice (Auto-optimize and Status pages, with
  divergent query-failure fallbacks that are unreachable under the
  `WmiSubscriptionState` contract), the settings-source summary twice (with
  each page's own prefix kept as a parameter), and the
  `"<target>: <message>"` failure join twice. Net: the six ViewModels went
  from 1361 to 1167 lines and the two new shared files add 111, so the source
  is 83 lines smaller with one implementation where there were five. Visible
  behavior and wording are unchanged — the 47 pre-existing App cases pass
  unmodified; 22 new deterministic cases (App.Tests 47 → 69) cover the runner,
  the shared formatters and the Tools / Log pages, which had no coverage at
  all. The read-only Status-page refresh deliberately stays inline (it does
  not register in-flight work, since the tracker exists to keep window close
  from cutting a system *write* in half, and it folds exceptions into
  per-card state rather than a message). UI-layer change only: no WMI / IFEO /
  power-plan / process / file semantics touched, so no isolated-VM entry;
  the app UI itself was not smoke-run on a desktop session. (2026-10-08)

- Restructured the engineering review documentation to the per-round
  task-record layout: the closed 2026-10-06 round now stores each task's
  definition and execution record in its own file under
  `docs/development/review-tasks/2026-10-06/` (`INDEX.md` plus one file per
  task — SYS-01, MIG-01, VM-01, TEST-01, TEST-02, UI-01, SEC-01, DOC-01,
  DOC-02, MAINT-01), with a round router at
  `docs/development/review-tasks/README.md`; the plan itself moved to
  `docs/archive/engineering-review-execution-plan-2026-10-06.md` keeping only
  the round skeleton (conclusion, baseline, priority matrix, execution order,
  completion definition, residual risks) without duplicating execution
  evidence. Cross-references in `AGENTS.md`, `CONTRIBUTING.md`,
  `docs/README.md`, `docs/architecture.md`, `docs/system-integration.md`,
  `docs/vm-acceptance-2026-10-07.md` and `scripts/vm-acceptance/README.md`
  now point at the new locations. Docs-only change. (2026-10-07)

- Centralized NuGet package versions (engineering review MAINT-01): a new
  root-level `Directory.Packages.props` (`ManagePackageVersionsCentrally=true`)
  is the single source for all ten package versions, and the seven project
  files declare `PackageReference` by id only — upgrading a dependency now
  edits one file instead of the places where each duplicated version string
  previously lived (`Microsoft.Extensions.Logging` 10.0.11 in App / Core /
  Worker; the Test.Sdk / xunit / runner trio in all three test projects).
  Versions were copied verbatim and the resolved graph is unchanged: a
  `dotnet list package --include-transitive` snapshot of all 104 top-level
  and transitive packages taken before the change diffed identical against a
  clean re-restore after it, including the explicit
  `Microsoft.WindowsAppSDK.InteractiveExperiences` 2.1.9 pin that avoids
  NU1603. The auto-optimize ViewModel orchestration stays under observation
  per the review plan: `AutoOptimizeViewModel` (489 lines) has not changed
  since the TEST-02 interaction tests landed, so its extraction trigger has
  not fired. (2026-10-07)

- Converged the unbacked performance and safety wording in user-facing copy
  (engineering review DOC-01): README and the user guide no longer promise
  unconditional safety ("绝对安全") or a measured "10–20 FPS" gain — the ban /
  FPS FAQ answers now state that the tool only adjusts system scheduling
  rules (IFEO / WMI subscriptions / power plan) without touching game memory
  or files, that the author's long-term personal use found no issues but that
  is not a guarantee (anti-cheat policies may change, evaluate on your own),
  and that there is no universal FPS number: results depend on hardware, game
  and background load, so judge by toggling the optimizations on and off on
  your own machine. The intro, feature list, optimization-principle notes and
  preconditions now describe the scheduling mechanism, its limits and the
  revert boundary instead of promising outcomes, and the About page separates
  the product description from an actual disclaimer (new
  `AboutViewModel.Disclaimer` consistent with the docs); the NSIS welcome
  text already described mechanics only. (2026-10-07)

- Converged the app's shared visual rules and made the fixed-width layouts
  adaptive (engineering review UI-01): a new project-level style dictionary
  `src/GameOptimizer.App/Styles/AppStyles.xaml` (merged in `App.xaml`) is the
  single source for the card surface (theme card background / stroke / 6 px
  radius), page and card titles, and secondary text (theme
  `TextFillColorSecondaryBrush` instead of per-label 0.6–0.75 opacity, so text
  hierarchy survives high contrast); the nine cards, six page titles and all
  secondary labels across the pages reference these styles instead of
  re-declaring inline `ThemeResource` attributes. The game priority and
  status game tables replace fixed pixel columns with weighted star columns
  that shrink and ellipsize gracefully while switches and per-row
  edit / delete actions stay `Auto`, so they are never clipped at any window
  width or text scale; the tools page path input stretches with the window
  instead of its 380 px minimum; header and button-row captions moved into
  star columns that wrap; the one-click step name column is `Auto` (its
  120 px fixed width clipped at 200 % text scale). `MainWindow` drops the
  pinned `PaneDisplayMode="Left"` so the navigation pane adapts to window
  width again (expanded above the default 1008 px threshold — the 1040 × 720
  baseline is unchanged — compact icon pane below), freeing content width on
  narrow windows. Interactive visual acceptance (default / narrow /
  high-contrast / 200 % text scale) remains a manual check on a real UI
  session; no clipping is possible by construction because only the toggle /
  actions columns are `Auto` and every text column can shrink to zero.
  (2026-10-07)

- `UiBusyTracker.Changed` now fires only when the in-flight count
  transitions 0 → 1 or 1 → 0, as its documentation always stated; it
  previously fired on every Begin/Dispose, producing redundant
  notifications for nested operation scopes. The only subscriber
  (`MainWindow.OnTrackerChanged`) re-reads `IsBusy` on each event, so the
  window close-guard behavior is unchanged. (2026-10-07)

- Settled the upgrade migration contract (engineering review MIG-01): the
  installer-phase `migrate-wmi` is defined as a **safety gate, not the
  authoritative migration** — it keeps the Worker callback chain alive across
  the upgrade and gates the deletion of the legacy entry files, while its WQL
  may be built from the built-in defaults when the machine-level `games.json`
  does not exist yet. The App startup sequence (import → migrate → reconcile)
  is the authoritative convergence and now runs at **every launch**: the two
  subscription refreshers compare the live filter query and the Worker callback
  command line against the values the current configuration generates and
  rebuild only on divergence (read-only when consistent), so the final WQL
  always matches the final settings even if an earlier convergence failed.
  `AGENTS.md` constraint 4, the data-and-migrations / system-integration docs
  and the VM acceptance matrix state the decided contract; the NSIS install
  section documents the gate semantics. Six new Core tests lock the reconcile
  behavior (consistent skip, query divergence rebuild, command-line divergence
  rebuild). No installer logic change; the migrate-failure rollback guarantee
  (legacy scripts and subscriptions stay in place) is unchanged. (2026-10-07)
- Settled the processor-group affinity policy (engineering review SYS-01):
  the frozen >64-logical-processor rule now keys the conservative refusal on
  masks **constructed** from the logical processor count — the anti-cheat
  last-core binding keeps refusing beyond 64 — and explicitly allows the game
  affinity optimization on any machine as the single frozen exception: it only
  clears bit 0 of the process's current (primary-group) mask, a strict subset
  of the affinity the OS already granted, with an empty-mask skip and
  per-process failure reporting (Win32 `Get/SetProcessAffinityMask` interpret
  the 64-bit mask over the primary group on Windows 10 and 11 alike, so no
  cross-group mask is ever written). `AGENTS.md` constraint 6, the
  system-integration doc and the VM acceptance matrix state the decided
  policy; use-case doc comments record it; a Core test locks that a full
  64-bit wide mask loses only bit 0 and the use case never reports the
  environment as unsupported. No runtime behavior change. (2026-10-07)
- Docs overhaul (2026-10-07): added the engineering documentation set —
  `docs/README.md` (index), `docs/architecture.md`, `docs/system-integration.md`,
  `docs/data-and-migrations.md`, `docs/testing-and-vm-acceptance.md`,
  `docs/troubleshooting.md` and `DESIGN.md` (WinUI UI guidelines, English) —
  and moved the refactor history into `docs/archive/` (P0–P6 reports and the
  refactor execution plan, now tracked instead of gitignored). The dated
  engineering review plan was brought to the shared review-plan format:
  status header, gate-run baseline record, closed
  DOC-02 task entry and a versioned footer. Fixed the resulting stale
  cross-references in `AGENTS.md` / `CONTRIBUTING.md` / `docs/README.md`
  (30 broken links), and aligned user-facing copy with the implementation: the
  actual button labels ("全部写入", "立即优化反作弊进程"), the undocumented
  "立即优化游戏亲和性" action, the pre-main-window scope of the startup error
  MessageBox, the WMI deletion-order description, and the >64-logical-processor
  statement (the anti-cheat last-core path refuses; the game-affinity path only
  clears core 0, pending SYS-01). The user guide title now carries the full
  product name (鱼腥味的游戏优化工具箱).
- Added `scripts/check-doc-links.ps1` and a CI step that runs it right after
  the hygiene gate: every relative Markdown link in tracked docs must resolve,
  every `#fragment` must match a GitHub heading slug or an HTML `id`/`name`
  (`{#id}` is rejected), and fenced code blocks must balance.
- `scripts/check-repo-hygiene.ps1` now also flags tracked `artifacts/`, `out/`
  and `scratch/` paths, so the CI gate covers everything the pre-commit
  checklist documents; self-test samples updated accordingly.
- Docs overhaul: `AGENTS.md` rewritten in English with a source-verified
  file map and notes that `docs/refactor-execution-plan.md` is untracked
  and the zero-warning build is a review-enforced policy;
  `CONTRIBUTING.md` drops examples carried over from another project and
  unifies its structure; the `[Unreleased]` section headers are merged to
  one per type (all entries preserved); `scripts/check-repo-hygiene.ps1`
  no longer carries Visio/EA rules, header text and self-test samples
  over from another project. (2026-10-06)
- Refactor P6: the app icon moved from the deleted WPF project into
  `src/GameOptimizer.App/Assets/AppIcon.ico`; the App project owns it as
  `<ApplicationIcon>` and publishes it to the application root, `MainWindow`
  sets the window icon via `AppWindow.SetIcon` from that absolute path, and
  the NSIS `MUI_ICON`/`MUI_UNICON` follow. (P6)
- Refactor P6: `Directory.Build.props` dropped the `GameOptimizer.GuiHost`
  exclusion (every project in the repository is now a `GameOptimizer.*` one);
  README, `docs/使用指南.md`, `AGENTS.md` and `CONTRIBUTING.md` now describe
  the WinUI 3 / C# architecture, the machine-level data directory, the
  upgrade path and the uninstall behavior. (P6)
- Refactor P1: silent operations now return real exit codes (0 success / 1 failure)
  instead of always exiting 0; the one-click optimization reports per-step failures
  honestly. (P1)
- Refactor P1: GUI game list displays named CPU/I/O priorities (Idle/Normal/High/Realtime/…)
  instead of raw numbers; the priority input dialog order now matches the Windows IFEO
  semantics. (P1)
- Data and log directory resolution now points to the module root
  (`src/scripts`), fixing a regression introduced by the `core/` split where the
  repository `games.json` was silently ignored. (P1)

### Removed

- The in-app "create desktop shortcut" tool migrated from the legacy
  PowerShell implementation: the NSIS installer already creates the
  desktop shortcut, so the Core use case (`DesktopShortcutService`), the
  `IShortcutService` port, the `WindowsShortcutService` adapter
  (WScript.Shell COM), the tools-page card, the `ToolsViewModel` command
  and the DI registrations were removed, and the affected docs were
  synced. Installer-created desktop / start-menu shortcuts and the
  legacy-shortcut cleanup during uninstall are unaffected. (2026-10-07)
- Refactor P6: the legacy implementation is gone — `src/scripts`
  (PowerShell core module, `core/` fragments, entry script, in-tree
  `games.json`), the script entry point `src/启动优化工具.bat`, the WPF
  shell `src/GuiHost`, the old `scripts/GameOptimizer.nsi`,
  `scripts/build.ps1`/`build.bat`/`run-tests.ps1`/`run-tests.bat` and the
  Pester suite `tests/GameOptimizer.Tests.ps1`. Normal user workflows no
  longer depend on PowerShell in any way: the interactive CLI/TUI and the
  WPF GUI are superseded by `GameOptimizer.App`, and WMI callbacks already
  target `GameOptimizer.Worker.exe`. (P6)
- Refactor P6: the CLI-era CI published Full/GUI/Scripts zips and ran
  PSScriptAnalyzer/Pester over sources that no longer exist; the release
  workflow now builds, tests, publishes and packages the .NET solution and
  ships the single `Setup.exe`. The outdated `docs/使用指南.pdf` (a guide
  for the removed batch scripts) is replaced by the rewritten markdown
  guide. (P6)

### Fixed

- A process-enumeration failure is no longer reported as "process not found"
  (engineering review ERR-01): `RuntimeOptimizationService.SafeFindByName` caught
  every exception from the process lookup and returned an empty list, so an
  access failure surfaced as `Skipped` with "未找到进程" and pointed
  troubleshooting at a process that might well have been running. `OperationStatus`
  gains an `EnumerationFailed` member, now used by both callback use cases (the
  affinity branch previously folded the lookup exception into a per-process
  `Failed`), and the presentation rule — an enumeration failure counts as a
  failure, while `Skipped` stays reserved for "confirmed nothing to do" — lives
  in one place (`OperationStatus.IsFailure`). The distinct copy reaches every
  consumer: `worker.log` records the item at warning as
  "进程枚举失败：<reason>" and counts it under 失败 instead of 跳过, the
  Auto-optimize page reports "优化失败 1 项（进程枚举失败：…）" instead of
  "当前无运行中的目标进程", and the one-click immediate step fails rather than
  claiming no anti-cheat process is running. Per-target semantics are unchanged:
  one failed lookup does not stop the other targets and does not change the
  Worker exit code (the callback flow still completes → `0`). Seven new
  deterministic cases (Core 142 → 146, App 46 → 47, Worker 28 → 30) cover both
  branches, and two reverse checks — restoring the swallow, and reverting the
  Worker / UI consumer conditions — confirmed they discriminate (the reverted
  router showed the item vanishing from all three summary counts). (2026-10-08)

- The CI zero-warning gate can now actually fail the pipeline (engineering
  review CI-01): `dotnet build` exits `0` however many warnings it prints, so
  the build step's "zero warnings" claim was enforced by reviewers alone. The
  step now passes `-warnaserror` and guards the result with
  `if ($LASTEXITCODE -ne 0) { exit 1 }`; the guard is not decoration — a
  dot-sourced pwsh step script does not turn a native command's exit code into
  the step's exit code, so the flag on its own would still have left the step
  green. Local builds and `scripts/build-winui.ps1` stay permissive
  (`TreatWarningsAsErrors` remains deliberately unset in
  `Directory.Build.props`) and no warning-suppression list was introduced: a
  branch with warnings goes red instead of being excused. Measured on this
  tree — a from-scratch Release rebuild (empty `bin/` and `obj/`, full restore)
  reports 0 warnings so there was no backlog to clear first, and a deliberately
  injected unused-field warning makes the simulated step exit `1` reporting
  `error CS0169`, where the previous command exited `0` on the same tree.
  (2026-10-08)

- The two Worker WMI callback commands now share one exit-code mapping
  (engineering review WORKER-01): `optimize-game-affinity` returned `0`
  unconditionally, so a structural refusal — a result that reports nothing was
  touched — was reported as success while `optimize-anticheat` returned `1`
  for the same shape of outcome. Both branches now map
  `EnvironmentSupported == false` to `1` and log the refusal reason to
  `worker.log`, while keeping the frozen "a single process failing is only
  logged, completing the flow exits 0" callback-race semantics; the callback
  log lines are now produced from one shared template. `GameAffinityService`
  never reports an unsupported environment today, so no observable behavior
  changes on current machines, the WMI `CommandLineEventConsumer` does not
  read exit codes, and the installer's `migrate-wmi` deletion gate is
  untouched. Two theory cases in `GameOptimizer.Worker.Tests` fail against the
  previous always-zero mapping. A collecting `ILogger` double pins the failure
  trail alongside the codes: the refusal reason, the per-process outcome levels,
  the migration notes / items / stray count / error and the uninstall step
  details, so deleting those log loops can no longer pass the suite silently.
  Two reverse checks (restore-the-old-mapping and strip-the-log-loops mutations)
  confirmed the cases discriminate. (2026-10-08)

- The CI test step could not fail on the last project's red run: the trailing
  `dotnet test` had no `if ($LASTEXITCODE -ne 0) { exit 1 }` guard, and PowerShell
  does not turn a native command's exit code into the step's exit code. All four
  test projects are now guarded individually (verified with a minimal pwsh probe).
  Found while doing WORKER-01; the `-warnaserror` part of the zero-warning gate
  stays open as CI-01. (2026-10-08)

- Concurrent access to the shared WMI subscription manager singleton is now
  serialized (engineering review CONC-01): `WmiSubscriptionManager` guards its
  `Inspect` / `Create` / `Remove` methods with a `SemaphoreSlim(1,1)` gate
  inside the Windows adapter, so the app-startup background migration /
  refresher can no longer race UI subscription toggles on the non-thread-safe
  `System.Management` objects or interleave the three-part create/rollback
  sequence. The raw WMI operation bodies moved verbatim into an internal
  `WmiSubscriptionOperations` seam (ownership semantics, exact `__RELPATH`
  matching and the public interface unchanged); five deterministic concurrency
  tests lock the mutual-exclusion semantics via that seam (Windows.Tests
  baseline 64 → 69). Isolated-VM acceptance deferred to the next WMI-touching
  task — no system-behavior change. (2026-10-07)

- Documentation: repaired 23 broken relative links in the 2026-10-06
  review-task archive and the open-risks registry — the targets live in
  `docs/` or the repo root, one or two `../` levels deeper than written,
  so `scripts/check-doc-links.ps1` failed on `main`; all links now resolve
  and the gate is green. (2026-10-07)
- Worker: `WmiSubscriptionInspector.Inspect` escaped raw exceptions when the WMI
  infrastructure was unavailable (service stopped, access denied), so `migrate-wmi` crashed
  without writing worker.log and the installer's migration gate lost its failure record.
  Inspect now folds infrastructure failures into a `Failed` state; the migrator reports the
  failure honestly in worker.log and leaves legacy subscriptions untouched (old scripts and
  shortcuts stay in place, so the previous version remains usable). Found by the VM-01
  acceptance failure-injection batch. (2026-10-07)
- Power plan: `PowerPlanInspector.ParseSchemes` kept the parenthesized display name and
  the active-scheme marker from `powercfg /list` output ("(游戏专用高性能) *" on Win10 zh-CN,
  asterisk inside the parentheses on Win11), so strict name matching failed — re-enabling the
  game power plan misjudged it as absent and disabling could not find the plan it created
  (delete path broken). The parser now strips the active asterisk and the wrapping parentheses;
  two regression tests lock both real output formats captured during VM-01 acceptance.
  (2026-10-07)
- App: fresh installs could not launch — the navigation items in
  `MainWindow.xaml` used the UWP-style string shorthand `Icon="Info"`,
  which the XAML compiler does not check; at runtime the parser threw
  `XamlParseException` ("Failed to create a 'IconElement' from the text
  'Info'") because the `Symbol` enum has no `Info` member, the main window
  was never created and the process exited silently ("double-click does
  nothing"). The icons are now explicit, compile-checked
  `SymbolIcon`/`FontIcon` elements. (2026-10-06)
- App: unhandled UI exceptions raised before the main window exists
  are no longer swallowed silently (which presents as "double-click does
  nothing"); the app now shows a visible error MessageBox with the gui.log
  path and exits with a non-zero code. (2026-10-06)
- Refactor P3: pin `Microsoft.WindowsAppSDK.InteractiveExperiences` 2.1.9
  explicitly so the WinUI split package's transitive drift (NU1603 on the
  NuGet feed) no longer breaks the zero-warning build. (P3)
- Refactor P1: anti-cheat configuration in `games.json` was only read from the first
  array item (and silently dropped by GUI saves); it is now read from any array item in
  the legacy format and from the `antiCheat` root property in the new format. (P1)
- Refactor P1: removing a game priority deleted the whole process IFEO key (including
  values owned by other tools such as `Debugger`); removal now restores/removes only the
  two values this tool wrote and never recurses into the process key. (P1)
- Refactor P1: WMI subscription checks now require the complete
  filter + consumer + binding combination, and deletion matches only exact names and
  exact references instead of substring patterns. (P1)
- Refactor P1: removing the game power plan restores the previously active power scheme
  recorded at creation time instead of always switching to the built-in Balanced plan. (P1)
- Refactor P1: WQL process-name conditions escape single quotes. (P1)
- Refactor P1: silent Cross-folder cleanup no longer risks hanging on a hidden
  `Read-Host` prompt when the League of Legends install path is not found. (P1)
- Refactor P1: logging works again (`optimizer.log` + rotation) after the log constants
  were lost in the `core/` split. (P1)

[unreleased]: https://github.com/vdavidyang/GameOptimizer/compare/v1.0.0...HEAD
[1.0.0]: https://github.com/vdavidyang/GameOptimizer/releases/tag/v1.0.0
