# AGENTS.md

This file provides guidance to Agents when working with code in this mono repository.

## Project Overview

**GameOptimizer** is a Windows gaming-performance tool that reduces game stutter and improves LOW frames by adjusting the **CPU priority, I/O priority and CPU affinity of game / anti-cheat processes**, creating a **dedicated game power plan**, and providing a **League of Legends Cross cache cleanup** helper.

Unattended auto-optimization is the core mechanism: **WMI permanent event subscriptions** (`root\subscription`) fire on process creation and invoke a headless Worker in the system context, so optimizations apply the moment an anti-cheat or game process starts — no app needs to be running. An opt-in third subscription (`__InstanceDeletionEvent`, default off) fires when configured game processes exit and restores the pre-game power plan (FEAT-08).

```
WMI process-created event → CommandLineEventConsumer → GameOptimizer.Worker.exe (Session 0)
                                                      → priority / affinity applied
```

The tool **never modifies game memory or files** — it only adjusts system scheduling rules: registry IFEO `PerfOptions`, WMI permanent subscriptions, running-process priority/affinity, and power plans.

Tech stack: **.NET 10 + WinUI 3 (unpackaged) + C#** (the PowerShell/WPF implementation was fully rewritten in 2026-10; the legacy `.ps1`/`.psm1`/`.bat` sources and WPF shell were deleted in refactor phase P6 — see `docs/archive/refactor-p6-report.md`).

**Core principle**: the UI never touches the system. Pages and ViewModels call **Core use-case interfaces only**; all registry/WMI/powercfg/process/file access lives in **GameOptimizer.Windows adapters that implement Core interfaces**; **Core has zero Windows dependencies** (plain `net10.0`).

## Architecture Constraints (Frozen)

These are hard boundaries that must never be violated:

1. **Dependency direction is one-way**: `App / Worker → Core + Windows`, `Windows implements Core interfaces`, and `Core references no WinUI / WMI / registry / PowerShell`. Business logic belongs in Core (use cases / domain) or Windows (adapters) — never in ViewModels or XAML code-behind.

2. **Ownership & precise restore**: before first write, the original IFEO `PerfOptions` values (value, registry kind, existence) are snapshotted under `HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup`; restore/removal touches **only the two values this tool wrote** (`CpuPriorityClass`, `IoPriority`) and never recurses into process keys (other tools may own `Debugger` etc.). The per-game IFEO status separates "values exist" from "this tool owns them": the adapter reports live facts (value presence / actual values / backup existence) and Core classifies `Missing / Owned / Drift / Foreign` against the current configuration (IFEO-01) — a Foreign value (present without a backup) is never shown as written by this tool, never deleted (`NotOwned`), and writing over it is a takeover whose snapshot records and later restores the foreign originals. The game power plan is owned and identified by its **fixed GUID** only (the display name is used for creation, renaming back to the canonical name and same-name conflict reporting — a same-name plan with a different GUID is reported as a conflict and never modified or deleted); it records the previously active scheme before activation and restores it on delete; deletion is cancelled when the active scheme cannot be read. Creation is multi-step and a failure deletes the plan it just duplicated (a failed compensation names the residual GUID), while per-setting write failures are downgraded to item-by-item warnings instead of failing the whole plan. The settings matrix itself lives in Core (`GamePowerPlanSettings`, PWR-04): 11 settings with explicit AC and DC values — AC keeps the performance-first values, DC degrades 10 of them to the Windows Balanced battery defaults (the heterogeneous-thread policy stays identical because hybrid semantics are unverified). Both columns are always written, unconditionally; Windows selects the column by supply state, so an unknown supply never skips a column and the writer never branches on the current power source. Settings application and activation go through the **in-process Power API** (`PowerWriteACValueIndex` / `PowerWriteDCValueIndex` / `PowerSetActiveScheme`) instead of 22 `powercfg` process launches (PWR-02); every remaining `powercfg` invocation's exit code is checked, its stderr is drained alongside stdout (a full stderr pipe must never deadlock the child), a run exceeding 30 s is killed as an entire process tree and reported as a structured error (never a post-timeout `ExitCode` exception), and output is decoded with the **system** OEM code page (`GetOEMCP`), never the user culture's.

3. **WMI three-part completeness and transactional replace (WMI-01)**: every subscription operation must verify the complete filter + consumer + binding combination. Creating a subscription is a **transaction, never a blind delete-then-create**: snapshot the live three-part set → pre-create the new filter / consumer under temporary names to prove the new WQL and callback command line are accepted (the live subscription is still untouched) → delete only this tool's exact-named objects → rebuild from the validated content → verify the combination. Any failure restores the snapshot, and the failure text states whether that restore succeeded — a broken chain must never be reported as success. The same conclusion is carried structurally as `WmiSubscriptionRestoreOutcome` (WMI-04: `NotAttempted` / `Restored` / `RestoreFailed` / `VerifyMismatch`) through `WmiOperationResult` → enable / refresh results → repair-plan results, so consumers never parse localized text to tell an intact chain from a broken one (WMI-04). A subscription whose content and binding already match the request is left alone (zero writes). Removal verifies that the binding is gone as well, not only the filter / consumer. Deletion matches only exact object names and exact `__RELPATH` references — **substring-based cleanup is forbidden**. Locking is two-level with a single direction — the in-process `SemaphoreSlim` first, then the cross-process mutex `Global\GameOptimizer.SystemState` (see constraint 8) — and `Inspect` deliberately takes only the in-process gate, so the status page keeps reading live state while another process holds the write lock. **Completeness is classified, never inferred from a boolean (WMI-02)**: `WmiSubscriptionCompleteness` separates `Absent` (no part exists), `Partial` (some parts exist) and `Complete` (the stored `ContentCompleteness` slot — FEAT-07 — carries the diagnostics report's content-ownership verdict, `Foreign` included, without changing the structural semantics; consumers treat null as unclassified), and `Classify` adds `Foreign` when a complete set's WQL / callback command line is not what the current configuration generates (a failed query is `Unknown` and must not drive a write). Reconciliation therefore repairs `Partial` and rebuilds `Foreign` instead of reporting "not enabled" — a half-broken chain must never be silently left alone — and an **empty target list means the subscription must not exist**: `Enable` returns the structured `DisableRequired` outcome without writing, `WmiQueryBuilder` rejects an empty collection instead of emitting a query that can never fire, and the reconciliation disables a live subscription (zero writes when there is none). Never write an empty-target subscription, and never treat "insufficient parts" as "off".

4. **Upgrade migration contract (MIG-01)**: the installer-phase `migrate-wmi` is a **safety gate, not the authoritative migration** — it keeps the Worker callback chain alive across the upgrade and gates the deletion of legacy entry files; its WQL may be built from built-in defaults when the machine-level `games.json` does not exist yet. The canonical convergence sequence is fixed and cannot be reordered — import legacy user settings → migrate legacy WMI subscriptions → reconcile enabled subscriptions against the final configuration — and runs at **every App launch**: the reconciliation compares the live WQL and callback command line with the values the current configuration generates and rebuilds **only on divergence** (read-only when consistent), so the final WQL always matches the final configuration. The NSIS installer deletes legacy entry files **only after** `migrate-wmi` succeeds (on failure the old subscriptions and scripts stay intact so the previous version remains usable) and never touches `games.json`.

5. **Machine-level data & ACL**: all machine configuration and logs live in `%ProgramData%\GameOptimizer` (`games.json`, `profiles.json` (FEAT-11, GUI-only), `logs\gui.log`, `logs\worker.log`, `logs\optimize-events.jsonl`) with hardened ACLs — SYSTEM / Administrators full control, Users read-only, inheritance disabled (installer `icacls` with SID notation; `DataDirectoryProvisioner` validates and repairs the same baseline on **every** App / Worker start — it creates the directory with the security descriptor in one step, rewrites a drifted DACL down to the baseline, restores `games.json` to inherit from the directory, keeps **every** Deny ACE untouched (explicit ones are carried over verbatim; inherited ones, e.g. from a parent GPO, are re-materialized as explicit rules because disabling inheritance would otherwise drop them — removing a Deny, explicit or inherited, would loosen access, while inherited Allow ACEs are still replaced by the baseline), logs every repair with its pre-repair drift, and never reports a not-hardened directory as hardened). The baseline itself (the three principals plus their `(OI)(CI)` child-inheritance declaration) has a single source of truth, `DataDirectoryAclBaseline`, shared by the provisioner and the ACL inspector (ACL-02) so the two cannot drift apart. Both ACL paths declare inheritance for **child objects** as well (`(OI)` / `ObjectInherit`), so a file first written later — like the optimization-event record — is expected to inherit the same ACL instead of needing per-file hardening (declared behaviour; the real-machine check is open-risk registry item 11). The Worker reads and writes this same directory in Session 0, so the GUI and the callbacks always see one configuration.

6. **>64 logical processors**: a single affinity mask cannot span processor groups — affinity operations must never **construct** a mask from the logical processor count. The anti-cheat last-core binding therefore **conservatively refuses** beyond 64 logical processors and reports structurally — never silently succeeds or fails. The one frozen exception is the game affinity optimization: it only clears bit 0 of the process's current (primary-group) mask — a strict subset of the affinity the OS already granted — skips a process bound only to that core, and reports read/write failures per process (SYS-01 decision, see the [SYS-01 task record](docs/development/review-tasks/2026-10-06/SYS-01.md)). The hardware facts behind that decision are now **presented read-only** (PWR-04): `ISystemHardwareInspector` reports the current supply state, battery facts, physical / logical core counts, EfficiencyClass (P/E split), processor groups and the current process affinity to the status page, the diagnostics report and `selfcheck`. A failed query is shown as unknown, never guessed as AC or non-hybrid; CCD count has no public Windows API and is explicitly unknown. This presentation does not feed any core-selection path — changing the last-core rule still requires a SYS-01 review, and no mask may ever be constructed from the logical processor count.

7. **Readability of the configuration gates every system write (CFG-01)**: `games.json` loads carry a `SettingsLoadOutcome` (`Ok` / `Missing` / `Corrupt` / `Transient`), and **only `Ok` and `Missing` may drive IFEO, WMI or power-plan writes** — `SettingsLoadResult.CanApplyToSystem` is the single gate. `Missing` means the built-in list *is* the machine baseline; `Corrupt` / `Transient` mean the file exists but is unusable, so the built-in list is only a display fallback: Worker callbacks skip the optimization and exit `1`, the App's startup reconciliation and `migrate-wmi` leave the live subscriptions untouched, and the UI says automation is paused. Every consumer that turns settings into system state must check the gate instead of reading `Settings` directly; a transient read failure must never silently rewrite live WQL to the default list (see the [CFG-01 task record](docs/development/review-tasks/2026-10-24/CFG-01.md)).

8. **One instance, one writer, no truncated writes (LIFECYCLE-01)**: the App takes the single-instance mutex `Global\GameOptimizer.App` before it builds the container — a second instance says "already running" and exits, and an unavailable mutex is logged and does not block the user (no protection is never pretended). Every `root\subscription` write (the transactional replace **and** the legacy-stray cleanup that bypasses the manager) runs under the cross-process mutex `Global\GameOptimizer.SystemState`, shared with the Worker so installer `migrate-wmi` / `uninstall` cannot interleave with the App; **a write that cannot take the lock must not happen** — it returns a failure carrying the reason, and `migrate-wmi` exits `1` so the installer keeps the old scripts and subscriptions. Lock order is fixed (in-process gate → global mutex) with no path acquiring them in reverse. Startup maintenance (migration + reconciliation) registers with `UiBusyTracker` **before** its task starts, so closing the window is deferred instead of cutting a WMI replace in half. The optimization-event log serializes its appends across processes through the file handle's sharing mode (writer opens `FileShare.Read`, retries a bounded window, reads stay `FileShare.ReadWrite`) rather than a named mutex — Core keeps zero Windows dependencies. Deliberately outside this lock: IFEO values (single-value, snapshotted, idempotent), `games.json` — which has its **own configuration write unit (SET-03)** instead of sharing this mutex: a cross-process file-handle lock on the same-directory `games.json.lock` (exclusive handle, bounded wait, "no lock → no write"), held only around the optional pre-write backup → unique temp file (`<path>.<pid>-<guid>.tmp`, never the shared `games.json.tmp`) → atomic replace sequence, with bounded retries only for sharing / lock conflicts and the writer's own temp cleaned up on every outcome; the lock is never nested with this mutex (subscription / power-plan writes run after the settings write returns) — power plans (compensation is PWR-01) and `powercfg` process handling (PWR-02). A forcibly killed process is still outside the guard; the WMI transaction's snapshot restore and the next launch's reconciliation are what converge it (see the [LIFECYCLE-01 task record](docs/development/review-tasks/2026-10-24/LIFECYCLE-01.md)).

9. **Installer and uninstaller gates (INS-01)**: the uninstall path must never turn a half-finished cleanup into a permanent broken chain. `UninstallCleanupService` therefore re-reads the live state after removing all three subscriptions and fails when any one is still present *or when it cannot confirm* (`Inspect` failed) — `Worker uninstall` exits `1` on any failure, and NSIS then **keeps every program file, including the Worker**, plus the uninstall registration and shortcuts so the user can retry; only an explicit `/FORCE` deletes them (and says what is being given up). Installation, upgrade and uninstallation first check for a running `GameOptimizer.App.exe` / `GameOptimizer.Worker.exe` (image-name detection, language independent): interactive mode asks the user to close it and retries, silent mode requests a graceful close (`taskkill` without `/F`, so the App's own close guard still defers until maintenance finishes) and waits up to 30 s before aborting with exit code `3` — a running executable is never overwritten and never force-killed. Installer registry writes and the `HKLM\SOFTWARE\GameOptimizer` state keys live in the **64-bit view** (`SetRegView 64`); the legacy 32-bit `InstallDir` / uninstall keys are read for in-place upgrades, then removed by exact name, so neither view keeps an empty shell after uninstallation (open-risk item 5 is closed by this). The installer may not silently assume success: a failed cleanup is reported, never hidden (see the [INS-01 task record](docs/development/review-tasks/2026-10-24/INS-01.md)).

10. **Cross cleanup is preview-first and structure-gated (CROSS-01)**: the only file operation that deletes game data must never start from a directory name alone. A target passes four checks — absolute path whose leaf is `Cross`, the directory exists, the target itself is **not** a reparse point (a junction there redirects the recursive delete), and the parent is a League install (an exact-named `LeagueClient.exe` or `Game\League of Legends.exe`; a "path mentions League" match is forbidden because it reopens the hole) — with drive roots / UNC share roots rejected. Deletion is two-phase: a call without `Confirmed` resolves, validates, counts entries and sums size, and **deletes nothing** (`RequiresConfirmation`), and only the confirmed call re-validates and deletes. Reparse points inside the directory are never followed and never deleted (re-checked at delete time), and unreadable entries are not deleted either; both are reported separately from `FailedItems`. "Ignore running processes" releases the process block only — it is not a delete confirmation (see the [CROSS-01 task record](docs/development/review-tasks/2026-10-24/CROSS-01.md)).

11. **Game-exit power-plan restore is opt-in and write-conservative (FEAT-08)**: the third subscription (`__InstanceDeletionEvent WITHIN 10` — 10 s halves the creation event's polling rate; exit latency is not user-perceivable) exists only when the user enables it (default off) and is reconciled by its own refresher (startup / import) through the same WMI-01 / WMI-02 path. The callback restores the `PowerPlanStateStore`-recorded scheme **only when every configured game process has exited and the active scheme is the fixed game GUID**; a process-enumeration failure is never read as "exited", a scheme-list failure means **zero writes** (never switch to an unverified scheme), and a missing / invalid / deleted recorded scheme falls back to the built-in Balanced plan (PWR-01 semantics). The record is kept after a restore (it still names the pre-game plan). Crashes / kills / quick restarts converge via the next creation callback or a manual switch — no exact session tracking, and no third write semantic (see the [FEAT-08 task record](docs/development/review-tasks/2026-10-25/FEAT-08.md)).

12. **Scenario profiles are a thin layer over the machine configuration (FEAT-11)**: named game / daily profiles live in `%ProgramData%\GameOptimizer\profiles.json` — a **separate versioned file** (`schemaVersion: 1`) that the Worker never reads (the hot `games.json` contract stays frozen; a missing file means "no profiles", nothing else changes). Each profile embeds a settings snapshot that is **shape-identical to `games.json`** (same writer via `JsonGameSettingsStore.Serialize`, same entry mapping / validator via `MapGame` / `MapAntiCheat` / `ReadSchemaVersion`) — never a second game-list schema and never a second validator. Switching a profile **adds no third write semantic**: capture current live state (only when `games.json` is applicable per CFG-01, all three subscriptions inspect cleanly and the scheme list is readable — otherwise refuse with **zero system writes**) → save that state into the fixed `previous` slot (never overwriting it when the target *is* `previous`) → back `games.json` up as `games.json.Profile-<ts>.bak` (a failed backup cancels the switch) → atomic settings write → each subscription through the existing `Enable` / `Disable` switches (an empty target list stays `DisableRequired` → disable, WMI-02) → the power plan through the existing create / remove path (PWR-01, same-name foreign plans never touched). It **does not write IFEO**: the profile only swaps the game list; IFEO stays driven by the game-priority page's per-row switches. `activeProfileId` is recorded **only when every step succeeded** — otherwise the half-switched state is reported per step and can be retried idempotently (no silent rollback, no scheduled / automatic switching). Reads use the same four `SettingsLoadOutcome` verdicts; `Corrupt` / `Transient` refuse the switch and the file is never overwritten. Saving / deleting a profile touches only that file (see the [FEAT-11 task record](docs/development/review-tasks/2026-10-25/FEAT-11.md)).

13. **Read-only update check, one outbound GET (FEAT-10 / NET-01)**: the About page's update check must never download, install, run a background loop, or change any system state. It performs exactly one unauthenticated `GET` against the public GitHub Releases list (10 s timeout, system proxy honored, no cookies / authorization / machine identifiers — the `User-Agent` carries only the product name and version), selects the highest parseable `vX.Y.Z` tag (drafts and prereleases excluded, non-`github.com` release URLs dropped) and maps network failure / timeout / unusable response into structured outcomes that degrade to a plain "cannot check" message. The chain is **async end-to-end**: `IReleaseFeed.QueryLatestReleaseAsync(CancellationToken)` and `UpdateCheckService.CheckAsync` return tasks, the adapter awaits `SendAsync` with a linked 10 s deadline token (the `HttpClient` uses an infinite timeout and owns / disposes its handler), caller cancellation maps to `Canceled` and is never reported as a timeout, and no production code on this path may block on the task (no `GetAwaiter().GetResult()` / `.Result` / `.Wait()`); the About page's cancel command aborts the in-flight query and restores the check button. The startup check is a machine-level app setting, opt-in and default off (`HKLM\SOFTWARE\GameOptimizer\UpdateCheck`, removed by the uninstaller's whole-key delete), runs at most once per process, and is deliberately **not** registered with `UiBusyTracker`, so it can never defer window close. Core owns the comparison via `IReleaseFeed` / `IUpdateCheckPreferences`; the HTTP and registry adapters live in the Windows layer (see the [FEAT-10 task record](docs/development/review-tasks/2026-10-25/FEAT-10.md) and [NET-01 task record](docs/development/review-tasks/2026-10-31/NET-01.md)).

## Build & Test

### Prerequisites

- **Windows 10/11 x64** (the product targets `net10.0-windows10.0.19041.0`)
- **.NET SDK pinned to 10.0.400** in `global.json` (`rollForward: latestFeature` — a newer patch in the same feature band also works)
- **PowerShell** (pwsh) for the build/hygiene scripts
- **NSIS** (`makensis.exe` on PATH or `D:\NSIS\`) — only needed to package the installer

### Common Commands

```powershell
# THE gate: Release build must complete with zero warnings AND zero errors.
# CI machine-enforces this with `-warnaserror` on its own build step (CI-only —
# TreatWarningsAsErrors is deliberately NOT set in Directory.Build.props, so the
# local command above stays permissive and warnings are simply reported).
dotnet build GameOptimizer.slnx -c Release --nologo

# All deterministic tests — current counts are maintained in docs/dev-spec.md (all green).
# Real-system integration tests auto-skip unless GAMEOPTIMIZER_ITEST=1.
dotnet test GameOptimizer.slnx -c Release --nologo

# Iterate with a focused project instead of the full suite
dotnet test tests/GameOptimizer.Core.Tests/GameOptimizer.Core.Tests.csproj -c Release --nologo
dotnet test tests/GameOptimizer.App.Tests/GameOptimizer.App.Tests.csproj -c Release --nologo
dotnet test tests/GameOptimizer.Windows.Tests/GameOptimizer.Windows.Tests.csproj -c Release --nologo
dotnet test tests/GameOptimizer.Worker.Tests/GameOptimizer.Worker.Tests.csproj -c Release --nologo

# Full pipeline: build + test + publish (self-contained win-x64) + NSIS installer
pwsh scripts/build-winui.ps1
# Artifacts: artifacts/publish/app, artifacts/publish/worker, dist\GameOptimizer-<version>-Setup.exe

# Repository hygiene gate (same script CI runs)
pwsh scripts/check-repo-hygiene.ps1

# Interactive UI automation smoke (self-elevates; needs an interactive session).
# Seven pages at 1040x720 / 800x600, 200% text scale and high contrast; read-only only.
pwsh scripts/ui-smoke.ps1

# NSIS directly (build-winui.ps1 wraps this)
makensis.exe /DVERSION=x.y.z /DROOT=<repo-root> src\Installer\GameOptimizer.nsi
```

### Test Philosophy

- **Default suite is deterministic and system-free**: `GameOptimizer.Core.Tests` is pure .NET and runs on any machine; it is the backbone of the commit gate.
- **ViewModel interaction regression lives in `GameOptimizer.App.Tests`**: it references the WinUI App project but instantiates no XAML — ViewModels are wired to real Core use cases backed by in-memory fakes of every system-port interface (assembly mirrors `App.xaml.cs` DI), locking status backfill, busy gating, subscription toggles, one-click/revert, game edit validation, the preset batch write-once with only-if-enabled subscription reconcile (SET-01) and config export / import (preview writes nothing, import rebuilds all three subscriptions, backup failure keeps the dialog open; the store fake carries a `FilePath` so the backup path is a real temp file). The csproj sets `CopyLocalLockFileAssemblies=true` because `UseWinUI=true` keeps the test project a Library, where package runtime assets are not copied by default (testhost would crash on startup).
- **Worker command routing is covered without touching the system**: `GameOptimizer.Worker.Tests` injects a fake `IWorkerUseCases` and a fake `IOptimizationEventLog` into the real `CommandRouter`, locking the exit-code matrix of all ten commands (including that all three WMI callback branches map a structural refusal to `1`, per-process failures to `0`, and the exit-restore skips to `0` / a failed safety check to `1`, and that an unusable configuration refuses before calling any use case — CFG-01), and the callback → event-record field mapping (each command writes its own command name; a refusal or exit restore writes one callback-wide row; non-callback commands write nothing; a failed append leaves the exit code alone).
- **Integration tests are environment-gated**: `GameOptimizer.Windows.Tests` runs its parsing/filesystem tests everywhere, but tests touching real WMI / registry / `powercfg` only execute when `GAMEOPTIMIZER_ITEST=1` is set — those belong on an isolated VM (8 read-only smoke checks; the 2 `WmiMigrationIntegrationTests` cases perform scoped WMI writes with cleanup). When the gate is unset, a custom `IntegrationFactAttribute` skips them at discovery time so the report shows `skipped` instead of counting the empty method bodies as passed (TEST-04); VM batch runs count them separately, never folding skips into the passed total.
- **Interactive UI smoke is a separate, elevated suite (UI-02)**: `tests/GameOptimizer.UiSmoke` (FlaUI / UIA3) drives the real WinUI window through seven-page navigation, layout at 1040×720 and 800×600, 200% text scale and high contrast, and checks accessible names, keyboard focus, key-control bounds, busy disabling and the error InfoBar, writing structured node evidence + screenshots under `artifacts/ui-smoke/`. It is deliberately **not** in `GameOptimizer.slnx` or the deterministic counts, only performs read-only interactions, and runs via `pwsh scripts/ui-smoke.ps1` (self-elevates; the harness snapshots the original text scale / high contrast and restores them even after a forced termination). `GameOptimizer.App.Tests` additionally has deterministic XAML contract tests for the automation IDs / accessible names the suite relies on.
- **Publish layout is self-contained multi-file**: `PublishSingleFile` is not used (it breaks WinUI window subclassing with `DllNotFoundException`); the installer packages the publish directories as-is.

### Verification Policy

Run the smallest thing that can catch the mistake; re-running a green suite on unchanged code produces no new information.

- **While editing**: focused project tests only.
- **Before committing**: one `dotnet build` + `dotnet test` (Release, zero warnings/errors) on the final code state — do not re-run on an unchanged tree.
- **System-behavior changes** (WMI, IFEO, power plans, uninstall cleanup): additionally record isolated-VM acceptance results; if not run, say so explicitly with the reason.
- **UI / XAML changes**: run `dotnet test tests/GameOptimizer.App.Tests` for the deterministic XAML contract, and `pwsh scripts/ui-smoke.ps1` when an interactive elevated session is available; if the smoke was not run, say so explicitly (it is never part of the deterministic gate).
- **Docs-only changes**: no test run needed.

## Project Structure

```
GameOptimizer/
├── AGENTS.md                      # This file
├── CLAUDE.md                      # Pointer to AGENTS.md
├── README.md                      # User-facing product intro (Chinese)
├── CHANGELOG.md                   # Keep a Changelog format
├── CONTRIBUTING.md                # Branch / commit / review conventions
├── DESIGN.md                      # WinUI visual & interaction spec (English)
├── GameOptimizer.slnx             # .NET 10 solution (XML format)
├── global.json                    # SDK pinned to 10.0.400
├── Directory.Build.props          # Shared GameOptimizer.* settings (x64-only, Nullable)
├── Directory.Packages.props       # Central NuGet package versions (ManagePackageVersionsCentrally)
├── .github/workflows/
│   └── build-release.yml          # CI: hygiene → doc links → NuGet cache → build (-warnaserror gate) → test (trx on failure) → publish → NSIS (pinned) → Release (v* tags / manual; 60-min job timeout)
├── src/
│   ├── GameOptimizer.Core/        # Domain, use cases, interfaces, unified file logger (net10.0, zero Windows deps)
│   │   ├── Domain/                # OptimizerSettings, priority enums + display names, KnownIdentifiers
│   │   ├── Settings/              # JsonGameSettingsStore (configuration write unit: cross-process lock + backup +
│   │   │                          #   unique temp + atomic replace; legacy migration), validation, CRUD,
│   │   │                          #   GamePresetCatalog (FEAT-02 preset candidates),
│   │   │                          #   SettingsTransferService (FEAT-03 export / import: same-schema export,
│   │   │                          #     merge-by-process-name import with pre-write backup + subscription reconcile),
│   │   │                          #   LegacyUserSettingsImporter + LegacySettingsImportPolicy (P6 upgrade import;
│   │   │                          #     trusted-source and critical-process gates — SEC-02)
│   │   ├── Optimization/          # Runtime optimization, WMI subscription use cases / migrator / refreshers,
│   │   │                          #   WQL builder (creation + exit events), worker-callback command constants
│   │   ├── Operations/            # OneClickOptimizationService + shared operation-result vocabulary
│   │   ├── Events/                # IOptimizationEventLog + JsonOptimizationEventLog (machine-level callback
│   │   │                          #   outcome record: JSONL append / tail read, 5 MB rolling — FEAT-01)
│   │   ├── PowerPlan/             # Power plan use case + game-exit restore use case (FEAT-08) +
│   │   │                          #   GamePowerPlanSettings (AC / DC matrix, PWR-04)
│   │   ├── Profiles/              # Scenario profiles (FEAT-11): profiles.json store (atomically written,
│   │   │                          #   games.json-shaped embedded settings) + switch use case (previous-slot
│   │   │                          #   capture, pre-write backup, existing convergence paths only)
│   │   ├── CrossClean/            # Cross cache use case (path probing is a Windows adapter)
│   │   ├── Status/                # OptimizerStatusService + structured DTOs + HardwareModels
│   │   │                          #   (PowerSupplyStatus / ProcessorTopology, PWR-04)
│   │   ├── Diagnostics/           # DiagnosticsService: read-only health-report aggregation with
│   │   │                          #   per-section fault isolation (FEAT-04), pure structured report model,
│   │   │                          #   WMI content-ownership classification + IFEO ownership section (FEAT-07)
│   │   ├── Repair/                # HealthRepairService + SystemChangePlan (FEAT-05 health center):
│   │   │                          #   derive a repair plan from the diagnostics report (read-only),
│   │   │                          #   execute only user-selected items via the existing convergence paths
│   │   ├── Snapshot/              # StateSnapshotService facade + capture / verify / restore collaborators (FEAT-06, MAINT-05):
│   │   │                          #   read-only capture of settings / IFEO / WMI subscriptions / power plan,
│   │   │                          #   verify against live state, restore via the existing convergence paths
│   │   ├── Maintenance/           # Uninstall cleanup use case
│   │   ├── Concurrency/           # ISystemStateLock: cross-process machine-state write lock port (LIFECYCLE-01)
│   │   ├── IO/                    # IGameDataLocations
│   │   └── Logging/               # ReliableFileAppender (shared cross-process append: per-path gate,
│   │                              #   whole-batch write with FileShare.Read, rotation + append in one
│   │                              #   critical section, bounded retry only for sharing / lock conflicts)
│   │                              #   + FileLoggerProvider (5 MB rolling, UTF-8 no BOM, failure counters) — LOG-01
│   ├── GameOptimizer.Windows/     # Adapter implementations (net10.0-windows10.0.19041.0)
│   │   ├── SystemInterop/         # IfeoPriorityStore (snapshot / exact restore), WmiSubscriptionManager + Inspector,
│   │   │                          #   LegacyWmiSubscriptionFinder, WindowsProcessController, WindowsSystemInformation,
│   │   │                          #   WindowsSystemHardwareInspector (read-only supply / topology probes, PWR-04),
│   │   │                          #   PowerPlanAdapter + PowerCfgRunner + PowerPlanInspector,
│   │   │                          #   GlobalSystemStateLock + SingleInstanceGuard (LIFECYCLE-01 named mutexes)
│   │   ├── IO/                    # ProgramDataLocations, DataDirectoryProvisioner (ACL hardening),
│   │   │                          #   DataDirectoryAclBaseline (single baseline source, ACL-02),
│   │   │                          #   DataDirectoryAclRepairer (FEAT-05 ACL-repair port; maps ProvisioningResult),
│   │   │                          #   DataDirectoryAclInspector, LegacyUserSettingsLocator, PowerPlanStateStore
│   │   └── CrossClean/            # LoLPathProber (WeGame/Riot/registry/config.json), RunningProcessScanner
│   ├── GameOptimizer.App/         # WinUI 3 shell (unpackaged): App.xaml.cs composition root / startup
│   │                              #   convergence sequence, MainWindow, 7 navigation Pages/ + dialogs,
│   │                              #   ViewModels/ (MVVM Toolkit; busy gating via the shared
│   │                              #   ExclusiveOperationRunner, shared text in ViewModels/ViewModelText.cs),
│   │                              #   Styles/AppStyles.xaml
│   ├── GameOptimizer.Worker/      # Headless Worker (WinExe): Program.cs (provisioning + logging) delegates to
│   │                              #   CommandRouter (command-name → handler table + exit-code mapping behind the
│   │                              #   IWorkerUseCases seam; real composition in WorkerUseCases); report rendering in
│   │                              #   SelfCheckReportLogger, snapshot commands in StateSnapshotCommandRunner,
│   │                              #   frozen command literals in WorkerCommands; exit codes 0/1/2
│   └── Installer/GameOptimizer.nsi # NSIS installer script (the only distribution form is Setup.exe)
├── tests/
│   ├── GameOptimizer.Core.Tests/      # Pure .NET unit tests (dotnet test anywhere)
│   ├── GameOptimizer.App.Tests/       # ViewModel interaction regression (fakes + real Core use cases, no XAML)
│   ├── GameOptimizer.Windows.Tests/   # Parsing unit tests + GAMEOPTIMIZER_ITEST=1-gated real-system tests
│   ├── GameOptimizer.Worker.Tests/    # Command routing + exit-code matrix via faked IWorkerUseCases (no system state)
│   └── GameOptimizer.UiSmoke/         # Interactive UI automation smoke (FlaUI / UIA3; NOT in the solution or CI counts)
├── scripts/
│   ├── build-winui.ps1                # build + test + publish + NSIS full pipeline
│   ├── build-release-checksums.ps1    # Release artifact SHA-256 manifest (SHA256SUMS.txt; shared by the tag-release workflow)
│   ├── check-repo-hygiene.ps1         # Repository hygiene gate (forbidden tracked files)
│   ├── check-doc-links.ps1            # Docs gate: relative links + #anchors resolve, fences balanced
│   ├── ui-smoke.ps1                   # Self-elevating launcher for the interactive UI smoke (evidence under artifacts/ui-smoke/)
│   └── vm-acceptance/                 # VM-01 acceptance harness + matrix batch scripts (see scripts/vm-acceptance/README.md)
└── docs/                              # 使用指南.md (user guide), engineering docs (architecture /
                                        #   system-integration / data-and-migrations / testing-and-vm-acceptance /
                                        #   vm-acceptance records / troubleshooting / dev-spec / README.md index),
                                        #   development/ (review-tasks/<round> task records + open-risks registry),
                                        #   archive/ (refactor P0–P6 reports + refactor execution plan +
                                        #   archived engineering-review round plans)
```

`temp/` and `dist/` are local scratch / build-output directories — untracked and never committed (`scripts/check-repo-hygiene.ps1` gates this).

### Key Files & Configs

| File/Dir | Purpose |
| --- | --- |
| `GameOptimizer.slnx` | Solution: 4 src projects + 4 test projects |
| `global.json` | Pins SDK to 10.0.400 (`rollForward latestFeature`, no prerelease) |
| `Directory.Build.props` | Shared settings for all `GameOptimizer.*` projects: x64-only platform, `Nullable` enable, `LangVersion latest` |
| `Directory.Packages.props` | Central NuGet versions (MAINT-01): introduce a package by adding a `PackageVersion` here; csproj `PackageReference` entries carry ids only, and version bumps must be reviewed explicitly (no accidental upgrades) |
| `scripts/build-winui.ps1` | Version defaults to the latest `v*` git tag, falling back to `1.0.0`; finds `makensis.exe` on PATH or `D:\NSIS\` |
| `scripts/build-release-checksums.ps1` | Release artifact SHA-256 manifest (`SHA256SUMS.txt`, sha256sum format); called by the tag-release workflow and by `build-winui.ps1` for local builds |
| `scripts/check-repo-hygiene.ps1` | CI gate scanning `git ls-files` for tracked build outputs / logs / publish dirs (mirrors `.gitignore`) |
| `scripts/check-doc-links.ps1` | CI + local gate: relative Markdown links resolve, `#fragment`s match GitHub heading slugs / HTML ids, fences balanced, one H1 per doc, no heading-level jumps (scans tracked + not-yet-added docs) |
| `scripts/ui-smoke.ps1` | Self-elevating interactive UI smoke launcher (UI-02); builds the App if missing, builds the harness, restores the user's text scale / high contrast, writes evidence under `artifacts/ui-smoke/` |
| `src/Installer/GameOptimizer.nsi` | Installs to `$PROGRAMFILES64\GameOptimizer`, Worker into `$INSTDIR\Worker\`, hardens `%ProgramData%` ACLs, runs `migrate-wmi`, defines uninstall cleanup |
| `src/GameOptimizer.App/Assets/AppIcon.ico` | exe file icon + window icon (loaded by absolute path) |
| `docs/archive/refactor-p0-baseline.md` … `refactor-p6-report.md` | Tracked refactor phase reports (history) |
| `docs/archive/refactor-execution-plan.md` | Refactor plan (tracked historical archive alongside the P0–P6 reports) |

## Module Architecture

### GameOptimizer.Core (`src/GameOptimizer.Core/`)

- **Domain**: `OptimizerSettings` (versioned root object, `schemaVersion = 1`), priority enums with localized display names, `KnownIdentifiers` (all system-object names — see table below)
- **Settings**: `JsonGameSettingsStore` (the **configuration write unit, SET-03**: every save takes the cross-process `games.json.lock` (exclusive file handle, bounded wait, a failed acquisition aborts the write), then inside the lock performs the optional pre-write backup (`games.json.<reason>-<ts>.bak`, a backup failure returns `BackupFailed` and cancels the write) → a unique temp file (`<path>.<pid>-<guid>.tmp`; the old shared `games.json.tmp` is never used) → atomic replace with bounded retries only for sharing / lock conflicts, always deleting its own temp; UTF-8 no BOM, non-ASCII unescaped, legacy array format auto-migrates through the same unit with a `Legacy` backup, corrupt files backed up as `*.Invalid-*.bak` with the original untouched, three read attempts plus an in-process last-known-good snapshot for unreadable files, and the `SettingsLoadOutcome` each load carries — CFG-01), `GameSettingsService` (CRUD + duplicate-process rejection, incl. the anti-cheat add and the preset-library batch form `AddGamesAndAntiCheats` — one load, in-memory validate/dedupe with the same validator as the single-item path, at most one atomic save, per-entry outcome folding preserved, and a failed save reports every would-be-added entry as failed; SET-01), `GamePresetCatalog` (FEAT-02: the selectable game / anti-cheat candidate list for the "add preset" dialog — **not** a source of the built-in fallback), `LegacyUserSettingsImporter` (merges old per-user/install-dir `games.json` into the machine store, renames consumed originals to `games.json.migrated-<owner>-<timestamp>.bak`; **trust boundary — SEC-02**: only the current user and the old install directory are auto-imported, other profiles are discovered as metadata only and never read or merged without an explicit opt-in, system-critical processes and path-shaped process names are rejected per entry, and every merged entry records its owner/source)
- **Optimization**: `GamePriorityService` (IFEO), `RuntimeOptimizationService` + `GameAffinityService` (running-process priority/affinity), `AntiCheatSubscriptionService` / `GameAffinitySubscriptionService` / `GameExitSubscriptionService` (create/enable; an empty target list returns the structured `DisableRequired` outcome without writing; the exit service targets `__InstanceDeletionEvent`), `AntiCheatSubscriptionRefresher` / `GameAffinitySubscriptionRefresher` / `GameExitSubscriptionRefresher` (reconcile the live subscription with the current settings through `WmiSubscriptionReconciler`: zero writes when consistent, repair `Partial`, rebuild `Foreign`, disable when the target list is empty; the exit refresher leaves an absent — default off — subscription alone), `WmiLegacySubscriptionMigrator`, `WmiQueryBuilder` (creation vs exit-event queries sharing the same name conditions, quote escaping, rejects an empty collection)
- **Power plan**: `PowerPlanService` (PWR-01/02) plus `GameExitPowerPlanService` (FEAT-08): the callback-side guard — restores only when every configured game process has exited and the active scheme is the fixed game GUID; enumeration failures mean zero writes; a missing / invalid / deleted record falls back to Balanced and the record is kept
- **Profiles** (FEAT-11): `ScenarioProfileService` (save-current / delete / switch — the switch captures the live state into the fixed `previous` slot, backs `games.json` up, writes the profile's settings and then applies the four switches **only through the existing paths**: the three subscriptions' `Enable` / `Disable`, the power plan's create / remove; preparation failures mean zero system writes, per-step failures are reported as a half switch and can be retried idempotently, and `activeProfileId` is recorded only on full success) plus `JsonScenarioProfileStore` (`profiles.json`, `schemaVersion: 1`, atomic write, four-verdict load outcome, per-entry skip + warning; the embedded settings reuse `JsonGameSettingsStore`'s writer and entry mapping, so there is still exactly one game-list schema)
- **Operations**: `OneClickOptimizationService` (applies every step in sequence, streams progress, honours cancellation between steps, reads each persistent step's pre-state first and classifies it `Changed / AlreadyApplied`, and reverts exactly the objects the run itself created — an already-complete subscription / already-existing power plan is never reverted, a failed pre-state query counts as "possibly pre-existing", and the revert scope is captured once as a `OneClickRevertPlan` holding the Enable-time game list that `Revert` alone consumes — OC-01) and the shared result vocabulary (`Succeeded / Failed / Skipped / EnumerationFailed`); `OperationStatus.IsFailure` is the single presentation rule: an enumeration failure ("could not look the processes up at all") counts as a failure, while `Skipped` stays reserved for confirmed nothing-to-do, and the batch aggregates follow the same rule (`FailedCount` counts every `IsFailure` item with `EnumerationFailedCount` as the subset breakdown; `BatchOperationResult.HasFailures` and `OneClickResult.HasFailures` derive from it — ERR-02)
- **Status**: `OptimizerStatusService` orchestrating read-only inspectors into structured DTOs — any single inspector failure isolates to its own section
- **Diagnostics** (FEAT-04): `DiagnosticsService` — the one read-only health-check aggregation shared by the Worker `selfcheck` command and the App "generate report" button; every section (version, system capability with the >64 verdict, WMI three-part state **with content-ownership classification** (FEAT-07: the stored `ContentCompleteness` — a complete-but-foreign WQL / callback, e.g. a callback pointing at a non-current Worker install, is `Foreign`; classification is skipped explicitly when the configuration is unusable per CFG-01), IFEO backup names **plus an IFEO ownership section** classifying every configured game as Owned / Drift / Foreign / Missing, power plan (same-name foreign GUID via the PWR-01 fact), Worker reachability, data-directory ACL, settings source & warnings) is individually fault-isolated, the report is a pure structured model (no presentation strings, per COPY-01), and the whole use case performs zero writes — **conflicts are report-only, never taken over**
- **Repair** (FEAT-05 health center): `HealthRepairService` — the diagnose → repair-plan → per-item-confirmation → execute → recheck loop. `BuildPlan(DiagnosticsReport)` derives a structured `SystemChangePlan` read-only; executable items only reuse existing convergence paths (the two creation-event WMI subscriptions via their refreshers — WMI-01 transaction + WMI-02 completeness dispatch; data-directory ACL via the `IDataDirectoryAclRepairer` port implemented by `DataDirectoryAclRepairer` over the ACL-01 provisioner), while problems that cannot be auto-repaired (missing Worker, unusable config per CFG-01, query-failed states, same-name foreign power plan) become manual-guidance findings that never touch the system. `Execute` runs only the user-selected items, one item's failure never blocks the others, and a stale plan is safe: execution re-verifies live state per item (zero writes when consistent). The App plan/confirm/result UI is a Tools-page card; plan items render 目标 / 问题 / 将执行 / 影响 / 回滚 and ship unchecked (nothing runs without explicit selection), and the free-text rendering reuses `DiagnosticsReportText`'s masking
- **Snapshot** (FEAT-06): `StateSnapshotService` + the versioned snapshot model / JSON / file store — a structured "machine baseline at that moment" (`schemaVersion: 1`, settings load outcome with embedded content, IFEO per-process value facts + IFEO-01 ownership, WMI subscriptions' completeness + WQL + callback command line (all three, FEAT-08 included when present), power plan + recorded active scheme). `Capture` is read-only (CFG-01: an unusable configuration narrows the IFEO coverage to the backup-key names but still records facts); `Verify` compares per section with `Match / Differs / SnapshotUnknown / LiveQueryFailed`; `Restore` re-applies only through the **existing convergence paths** (IFEO set/remove, WMI-01 transactional `Create` / `Remove`, PWR-01 create-or-update / remove, atomic settings save) with per-item failure isolation, conservative skips on unknown states, foreign IFEO values skipped unless `IncludeForeign`, a settings pre-restore backup (`games.json.Restore-<ts>.bak`, performed inside the configuration write unit — SET-03 — and cancelling the write-back on failure) — and the **callback command line always regenerated from the current Worker installation** while the WQL comes from the snapshot, so a post-reinstall restore cannot point a subscription at a deleted binary (MAINT-05: the three responsibilities live in the internal `StateSnapshotCapture` / `StateSnapshotVerifier` / `StateSnapshotRestorer` collaborators, with `SnapshotLiveState` and `SnapshotSettingsContent` shared by verify / restore; `StateSnapshotService` is the thin facade whose public signatures are frozen). The snapshot file lives in `%ProgramData%\GameOptimizer\snapshots\` (inheriting the hardened directory ACL)
- **Others**: `PowerPlanService`, `CrossCacheService` (probing separated from deletion), `UninstallCleanupService`, `ReliableFileAppender` (LOG-01: the shared append unit behind both machine-level log files — an in-process gate per path, the whole batch written with one `FileStream` opened `FileShare.Read`, rotation and append in the same critical section, rotation failure keeps appending to the original file, and a bounded retry (20 × 25 ms) **only** for `ERROR_SHARING_VIOLATION` / `ERROR_LOCK_VIOLATION` while deterministic failures return at once; it never throws and exposes success / failure / rotation-failure counters), `FileLoggerProvider` (5 MB rolling; a failed append is counted, reported as a `[WARN]` line on the next successful write and surfaced by the Worker `selfcheck[日志写入]` section), `JsonOptimizationEventLog` (FEAT-01: machine-level callback outcome record — JSONL append + tolerant tail read, same 5 MB / `.1` `.2` rolling policy as the logger; appends go through the same `ReliableFileAppender`, reads keep `FileShare.ReadWrite` — LIFECYCLE-01, LOG-01)
- **Concurrency**: `ISystemStateLock` + `SystemStateLockLease` — the port the Windows named mutex implements; a failed acquisition returns a reason instead of throwing so callers must abandon the write (LIFECYCLE-01)

**Rule**: Core defines interfaces (`IProcessPriorityStore`, `IWmiSubscriptionManager`, `IPowerPlanAdapter`, `ICrossCacheCleaner`, …) and must never reference WinUI, WMI, the registry, or `System.Management`.

### GameOptimizer.Windows (`src/GameOptimizer.Windows/`)

- **SystemInterop/**: `IfeoPriorityStore` (snapshot before write, exact-kind restore, `NotOwned` reported as non-failure; registry access behind the internal `IIfeoRegistryRoot` seam with the decision logic extracted as internal static pure functions — TEST-03), `WmiSubscriptionManager` + `WmiSubscriptionInspector` (three-part verification, rollback on partial failure, idempotent; all public manager methods serialized by an internal `SemaphoreSlim` gate — the raw WMI operations live in the internal `WmiSubscriptionOperations` seam, CONC-01; `Create` / `Remove` additionally take the cross-process `GlobalSystemStateLock` and refuse to write without it, while the read-only `Inspect` takes only the in-process gate — LIFECYCLE-01; the gate wait itself is bounded (60 s = cross-process lock wait + one WMI operation timeout) and a timed-out caller gets a structured failure without the operation running — RES-01), `GlobalSystemStateLock` + `SingleInstanceGuard` (named mutexes backing the system-state write lock and App single instance; an abandoned mutex is accepted as available), `LegacyWmiSubscriptionFinder` (discovery + precise removal of subscriptions referencing `SetAntiCheatOptimizer.ps1`; its removal path bypasses the manager and therefore takes the same cross-process lock), all `ManagementScope`s opened through the `WmiNamespaces` factories (`OpenSubscription()` / `OpenCimV2()`) with a 30 s operation timeout, `WindowsProcessController`, `WindowsSystemInformation` (>64-logical-processor detection; its `root\cimv2` read also has a hard wait bound of one operation timeout and falls back to `Environment.ProcessorCount` — RES-02 — so a hung WMI provider never leaves a Worker callback blocked indefinitely), `WindowsSystemHardwareInspector` (PWR-04: read-only `GetSystemPowerStatus` / `GetLogicalProcessorInformationEx` / group-count / affinity probes with internal pure mapping seams; 255 and other undefined supply or battery values map to unknown, and P/Invokes follow SEC-04 hardening), `PowerPlanAdapter` / `PowerCfgRunner` / `PowerPlanInspector` (exit-code checked `powercfg`, locale-safe GUID parsing; the adapter consumes Core's AC / DC matrix instead of owning one)
- **IO/**: `ProgramDataLocations` (single source of data/log paths), `DataDirectoryProvisioner` (validates and repairs the hardened ACL on every start; writes the security descriptor at creation time; internal `IAclWriter` seam makes repair failures injectable), `DataDirectoryAclInspector` (FEAT-04 / ACL-01: read-only DACL check — directory present / inheritance disabled / SYSTEM & Administrators full control / Users read-only / no Allow grant outside the three-SID baseline / `games.json` still inheriting from the directory; the ACE evaluation is an internal pure function aligned with the hardening baseline), `LegacyUserSettingsLocator` (per-profile discovery, skips inaccessible profiles), `PowerPlanStateStore` (persists the previously active scheme)
- **CrossClean/**: `LoLPathProber` (WeGame / Riot defaults, registry, `config.json`, uninstall entries), `RunningProcessScanner`

### GameOptimizer.Worker (`src/GameOptimizer.Worker/`)

- `Program.cs` only provisions the data directory and the logger, then delegates to `CommandRouter` — the command dispatch (a command-name → handler table with one `RunFixedCommand` guard for the seven fixed commands) and the exit-code mapping live there, behind the `IWorkerUseCases` seam (`WorkerUseCases` is the real composition, tests inject a fake), so the ten-command exit-code matrix is deterministically covered by `GameOptimizer.Worker.Tests` (WORKER-01; MAINT-04). Report rendering lives in `SelfCheckReportLogger` (structured `DiagnosticsReport` in, log lines out) and the FEAT-06 snapshot commands in `StateSnapshotCommandRunner`; command / flag literals are frozen in `WorkerCommands`
- The three **snapshot commands** (FEAT-06, `export-state` / `restore-state` / `verify-state`) are maintenance commands, not callbacks: they write only `worker.log`, never `optimize-events.jsonl`; `verify-state` exits `1` when live state differs from the snapshot (scriptable divergence check), and `restore-state` is zero-write under `--dry-run`
- Designed as a **LocalSystem / Session 0 non-interactive process**: no WinUI, no window, no interactive input; all output goes to `worker.log`
- **All three callback commands also append a structured outcome record** (FEAT-01): one JSON line per target into `logs\optimize-events.jsonl`, fields are the callback command name, the configured entry name, the PID and the `OperationStatus` member name — never the use case's Chinese `Message`, which stays presentation-layer text. A structural refusal has no per-target items, so it records one callback-wide line (empty target) that the panel can distinguish from "the callback never ran"; the exit-restore callback is callback-wide by nature (empty target, PID `0`) and maps `Restored / RestoredBalanced` to `Succeeded`, the three skip outcomes to `Skipped`, and `Failed` to `Failed`. The record is a **mirror of the log**: an append failure is logged as a warning and never changes the exit-code mapping.
- Loads machine-level settings from the ACL-protected data directory (no user-profile reliance); an unusable configuration (`Corrupt` / `Transient`) refuses the callback before touching any process — exit `1`, one callback-wide failure event, and the reason in `worker.log` (CFG-01)
- Commands and exit codes are a fixed contract — see [Worker Quick Reference](#worker-quick-reference)

### GameOptimizer.App (`src/GameOptimizer.App/`)

- **Composition root** (`App.xaml.cs`): `ServiceCollection` registers every Core use case and Windows adapter as DI singletons; startup failures raised before the main window exists surface a visible error MessageBox with the `gui.log` path and a non-zero exit (never a silent exit), and the DI container (with its logger factory) is disposed when the main window closes — RES-01. Unhandled UI exceptions are triaged by the pure-logic `UnhandledExceptionPolicy` (ERR-03) instead of always being marked handled: startup fatal keeps the existing MessageBox + exit code `1`, user cancellation is the only "known recoverable" kind and just logs, and everything else is unknown — a system-modal dialog offers "exit and restart" or "reload the current page", the same signature repeated 3 times within a minute only offers exit, and page-level expected failures stay folded by `ExclusiveOperationRunner`. The very first thing `OnLaunched` does is take the `Global\GameOptimizer.App` single-instance mutex — a second instance shows "already running" and exits, an unavailable mutex is logged as a warning and still launches (LIFECYCLE-01)
- **Startup migration** is idempotent fail-safe (failures are logged, never thrown): 1) `LegacyUserSettingsImporter` synchronously before the window appears (import only when the machine-level store is absent) → 2) `WmiLegacySubscriptionMigrator` → 3) `AntiCheatSubscriptionRefresher` + `GameAffinitySubscriptionRefresher` + `GameExitSubscriptionRefresher` (FEAT-08; the exit refresher leaves an absent, default-off subscription alone) — steps 2–3 run in the background at **every launch**, registered with `UiBusyTracker` through `TrackedBackgroundWork` **before** the task starts so a close in that window is deferred instead of truncating a WMI replace (LIFECYCLE-01); the refreshers reconcile against the current configuration (zero writes when consistent, repair an incomplete chain, rebuild drifted content, disable when the target list is empty) and an unreadable configuration makes them fail without touching WMI (CFG-01)
- **MainWindow**: NavigationView shell hosting seven DI-singleton pages — Status overview / Auto-optimize / Optimization events / Game priority (+ `GameEditDialog`, the `GamePresetDialog` preset picker, and `SettingsExportDialog` / `SettingsImportDialog` for config export / import) / Tools / Log / About; `UiBusyTracker` defers window close while operations are in flight
- **Config export / import** lives on the game-priority page but never past Core: `PrepareExportAsync` / `WriteExportAsync` / `PreviewImportAsync` / `ApplyImportAsync` all go through `SettingsTransferService` behind `ExclusiveOperationRunner`, and the page code-behind only owns the two WinUI pickers (`Microsoft.Windows.Storage.Pickers` — the `Windows.Storage.Pickers` ones do not work elevated, and this app is `requireAdministrator`; `WindowId` comes from `XamlRoot.ContentIslandEnvironment.AppWindowId`). Nothing is written before the user confirms in the preview dialog, and an import is cancelled when the pre-write backup fails
- **Read-only pages**: the Optimization-events page is the first page with no system write at all — it binds to `IOptimizationEventLog` (Core owns the JSONL format and file access, like `JsonGameSettingsStore`), maps every column from structured fields (`OperationStatus` → display text, callback command name → display text), sorts newest-first, and can hide PIDs behind a `MaskSensitiveInfo` switch. A test locks the boundary that the page never calls `Append`. The Tools page's self-check diagnostic report (FEAT-04) follows the same discipline: a read-only Core use case renders to copyable text on the page, the copy button is a code-behind clipboard transfer (the only "output" is the clipboard — the report is never written to disk), and the masking switch re-renders without re-querying while hiding the user name and absolute paths. The Tools page's health-center card (FEAT-05) is the page's only write path and it stays two-phase: "诊断并生成修复计划" is read-only and re-runs diagnostics fresh, plan rows ship unchecked (the execute command requires at least one selection), and execution is followed by a forced re-diagnosis so the report area immediately reflects the post-repair state
- **MVVM**: one ViewModel per page (CommunityToolkit.Mvvm 8.4.2); every system operation runs via `Task.Run` under a per-page exclusive `IsBusy` gate — the gate template (busy rejection, `UiBusyTracker` registration, exception folding into the page message, command requery) exists once as `ExclusiveOperationRunner`, and pages must not re-implement the try/catch/finally sequence; `IsBusy` / `LastMessage` stay observable properties on each ViewModel so XAML bindings never change, and text shared by two pages lives in `ViewModels/ViewModelText.cs`; toggle backfill is guarded so programmatic state never counts as a user modification. The auto-optimize page's scenario-profile card is a separate `ScenarioProfileViewModel` section that borrows the page's runner through an injected delegate, so profile switching and the four toggles/one-click stay mutually exclusive without a second gate (FEAT-11, the MAINT-01 split)
- **Styling & layout**: shared styles (card surface, page / card titles, secondary text) live in `Styles/AppStyles.xaml`, merged app-wide in `App.xaml` — pages must not re-declare card theme attributes or opacity-based secondary text inline. List/table text columns are weighted star columns with ellipsis trimming while switches and row actions stay `Auto` (nothing clips at any window width or text scale); the navigation pane keeps its adaptive default `PaneDisplayMode`
- **Packaging**: unpackaged (`WindowsPackageType=None`) + `WindowsAppSDKSelfContained`, `requireAdministrator` manifest, references the WinUI split package (`Microsoft.WindowsAppSDK.WinUI`) instead of the meta package to skip the AI/ML payload

## Development Workflow

### Making Changes

1. **Scope first**: is this a Core use case, a Windows adapter, a Worker command, or App UI? UI-only changes must not reach past Core interfaces.
2. **Write/update tests alongside the change** — Core validation/orchestration logic is covered by `Core.Tests`; adapter parsing by `Windows.Tests`.
3. **Verify** per the [verification policy](#verification-policy): focused tests while editing, one full Release build + test on the final state before committing.
4. **System-behavior changes** (WMI / IFEO / power plans / uninstall): isolated-VM acceptance per the matrix in [testing-and-vm-acceptance.md](docs/testing-and-vm-acceptance.md), recorded honestly.
5. **Update docs + CHANGELOG**: behavior changes → `README.md` / `docs/使用指南.md` / this file (and the matching `docs/architecture.md` / `docs/system-integration.md` / `docs/data-and-migrations.md` section); UI changes → `DESIGN.md`; test counts only in `docs/dev-spec.md` (never copy counts into other docs); new changelog entries go under `[Unreleased]`.

### Change Completeness Rules

- **New/changed default game list** → edit only `DefaultSettings.cs` (**the fallback** when `games.json` is missing). The user's actual list lives in the machine-level data directory and never changes with code. The preset library (`GamePresetCatalog`, FEAT-02) is a **separate, independently maintained** candidate list — not a source of the fallback; the two must not be derived from each other, and every fallback entry must stay available as a preset so a deleted default can be added back (a test pins this).
- **New system-level objects** (WMI / registry / power plan) → register the exact names in `KnownIdentifiers` and follow the ownership / precise-restore semantics in [Architecture Constraints](#architecture-constraints-frozen).
- **Config file formats** → there is exactly one **game-list** schema: the `games.json` schema. Export reuses the store's writer and import reuses the store's entry mapping; never grow a second schema or a second validator for a feature that reads or writes the game list. The only other machine-level data file is `profiles.json` (FEAT-11), which is a *scenario catalog*, not a second list format: each profile's `settings` value **is** a `games.json` document, produced by the same writer and parsed by the same entry mapping — if a future feature needs per-profile game data, extend `profiles.json`'s envelope, never its embedded settings shape.
- **Don't remove legacy-path recognition** — `LegacyUserSettingsImporter` / `WmiLegacySubscriptionMigrator` and the `SetAntiCheatOptimizer.ps1` constant are the upgrade-compatibility key; those file names still appear on upgraded installs. The legacy *settings* import is also the only path from an untrusted file into machine-level configuration: keep `LegacySettingsImportPolicy` as the single gate (current user + install directory only, explicit opt-in for other profiles, critical-process denial) and never pass `allowOtherUserProfiles: true` from the startup import (SEC-02).
- **Worker stays headless** — never give it start-menu/desktop shortcuts, startup entries, or interactive input; it is not a user-facing program.

### Git Workflow

Short-lived branches from `main`, merged back when done (Conventional Commits, **commit messages in English**):

```
feature/<name>   fix/<name>   docs/<name>   refactor/<name>

feat(core): add game affinity refresher
fix(windows): restore IFEO registry value kinds exactly
docs(readme): describe the auto-optimize page
refactor(app): extract the composition root
```

Pre-commit checklist:

- One green Release `dotnet build` + `dotnet test` on the committed code state
- No unexpected `bin/` / `obj/` / `artifacts/` / `dist/` / `temp/` / `out/` / `scratch/` / stray logs (`pwsh scripts/check-repo-hygiene.ps1`)
- Docs and `CHANGELOG.md` updated
- System-behavior changes: isolated-VM results recorded, or explicitly marked as pending with the reason

## Common Pitfalls

### XAML / WinUI

- **Code-behind classes must live in the root namespace `GameOptimizer.App`** — nested namespaces combined with complex `x:Bind` templates make the XAML compiler's pass-1 fail silently (0-byte `.g.cs`, no MSBuild error). See P2 report §2.
- **`x:Bind` constraints** (P5): function bindings must be instance methods (static → CS0176); referenced properties cannot be `const`; `ContentDialog` subclasses must not use `init`-only properties (XamlTypeInfo assignment → CS8852).
- **Fix C# errors first**: when the App project has C# errors, the XAML compiler emits misleading `WMC9999` / `WMC1509` noise on top.
- **Window icon loads by absolute path** (`AppWindow.SetIcon`), never a pack URI (parse failure → `XamlParseException`). The icon asset is published to the application root via a `Link` `Content` item (the default `Assets/**` copy is removed to avoid duplication).

### UI Thread & Lifecycle

- All system operations go through `Task.Run`; each page has an exclusive `IsBusy` gate (re-entrant operations are rejected) implemented once — in the ViewModel's shared `ExclusiveOperationRunner` (pass the requery callback only where the page refreshed commands before, and an override message only where the page's own wording differs).
- Toggle switches backfill from real system state; when a query result differs from the control, the change is suppressed and a forced INPC notification resets the control — programmatic backfill must never register as a user edit.
- Window close is deferred by `UiBusyTracker` while operations are in flight (cancel + InfoBar notice, auto-close when done) so system writes are never cut in half.
- Unhandled UI exceptions must never be swallowed by default: `App` classifies them through `UnhandledExceptionPolicy` (ERR-03) — startup (no main window) is always fatal with the visible MessageBox + exit `1`, user cancellation is the only recoverable kind, and everything else shows a recoverable **or exit** choice. Page-level expected failures belong in the page's own gate (`ExclusiveOperationRunner`) and must not be moved up to the global handler.

### System Interop Ownership

- Never enumerate-and-delete WMI objects by substring; bindings always go first, matched by exact `__RELPATH` reference (suffix-bound match). The legacy-migration cleanup then removes consumers and deletes filters only when no binding references them; the plain subscription delete removes filter then consumer after the bindings.
- IFEO restore handles only `CpuPriorityClass` / `IoPriority`; a missing backup or un-owned key reports `NotOwned` instead of failing.
- A failed process lookup is reported as `OperationStatus.EnumerationFailed` (and presented through `IsFailure`), never folded into the `Skipped` "not found" outcome: an access failure cannot prove the process is absent (ERR-01).
- Power-plan deletion is cancelled when the previously active scheme cannot be determined; `powercfg` parsing never depends on localized display names (fixed GUIDs only; ACLs use SID notation like `*S-1-5-18`).

### Data & Migration

- `games.json` is a **versioned root object** (`schemaVersion` / `games` / `antiCheat`), written atomically, UTF-8 without BOM; the legacy mixed-array format migrates on load with a `*.Legacy-<ts>.bak` backup; corrupt files are backed up as `*.Invalid-<ts>.bak` and the original is never touched.
- The migration sequence import → migrate → refresh must stay in order in both the installer (`migrate-wmi`) and the App startup.
- **Export / import (FEAT-03)** reuse the store, not a second format: export serializes with the store's own writer (so the exported file is byte-identical to `games.json` in shape) and import validates entries through the store's own mapping (`MapGame` / `MapAntiCheat`). An import **merges by process name** (entries absent from the file stay untouched — never a whole-file replacement), is **backed up first** as `games.json.Import-<ts>.bak` (a failed backup cancels the import rather than leaving an unrollbackable overwrite), writes nothing before the user confirms the diff preview, and reconciles all three subscriptions afterwards (a failed reconcile is a note, never a rollback). Import candidates are **structurally gated before any preview** (SET-02): a file above 5 MB, a non-current `schemaVersion` (missing or non-integer included), or a `games` / `antiCheat` segment above the entry cap is rejected whole; in-file duplicate process names are deduped **per segment** (a game and an anti-cheat sharing a process name is legal machine state), and the import result reports the entries this import **added / overwrote** — never the merged configuration totals. The corrupt-file `.Invalid-*.bak` backup is written **once per corrupt content** (an identical backup short-circuits the copy, a different content replaces the stale one), so Worker callbacks re-reading a corrupt file every second do not accumulate backups.
- The file pickers are the `Microsoft.Windows.Storage.Pickers` ones from WinAppSDK: `Windows.Storage.Pickers` does not work in an elevated app, and this one ships `requireAdministrator`.
- **Scenario profiles (FEAT-11)** are GUI-only data: `profiles.json` sits next to `games.json` but the Worker never reads it, and switching a profile must keep going through the existing entry points (settings store, subscription `Enable` / `Disable`, power-plan create / remove) — never a bespoke write path, and never an IFEO write. A failed preparation step means **nothing** was written; a failed step after the settings write is a real half switch, so report it per step and let the user retry instead of rolling back silently. The embedded `settings` object must stay byte-compatible with `games.json` (same writer, same mapping), and a non-current embedded `schemaVersion` is skipped per profile rather than guessed.

## Domain Constants Index (`src/GameOptimizer.Core/Domain/KnownIdentifiers.cs`)

| Constant | Value | Notes |
| --- | --- | --- |
| `AntiCheatWmiFilterName` | `SGuardProcessCreated` | Anti-cheat event filter name |
| `AntiCheatWmiConsumerName` | `SGuardOptimizerConsumer` | Anti-cheat consumer name |
| `GameAffinityWmiFilterName` | `GameProcessCreated` | Game affinity event filter name |
| `GameAffinityWmiConsumerName` | `GameAffinityOptimizerConsumer` | Game affinity consumer name |
| `GameExitWmiFilterName` | `GameProcessExited` | FEAT-08 exit-restore event filter name (opt-in) |
| `GameExitWmiConsumerName` | `GameExitPowerPlanRestoreConsumer` | FEAT-08 exit-restore consumer name |
| `PowerPlanName` | `游戏专用高性能` | Game power plan name |
| `HighPerformancePlanTemplateGuid` | `8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c` | Built-in High performance template (locale-independent) |
| `GamePowerPlanGuid` | `af527407-532b-4391-90c8-5e943dd66c90` | This tool's power plan GUID |
| `BalancedPowerPlanGuid` | `381b4222-f694-41f0-9685-ff5bb260df2e` | Built-in Balanced fallback |
| `LegacyPowerShellScriptName` | `SetAntiCheatOptimizer.ps1` | Legacy subscription recognition (keep for upgrade compatibility) |
| `WorkerCommandOptimizeAntiCheat` | `optimize-anticheat` | Worker anti-cheat callback command |
| `WorkerCommandOptimizeGameAffinity` | `optimize-game-affinity` | Worker affinity callback command |
| `WorkerCommandRestorePowerPlan` | `restore-power-plan` | FEAT-08 exit-restore callback command |

These names are byte-for-byte identical to the legacy PowerShell implementation on purpose — upgrade migration locates existing objects by them. Never rename.

## Key Documentation

[`docs/README.md`](docs/README.md) is the single documentation map — reading paths plus one table listing every document, its scope, and its status. Add new documents there; do not duplicate the index in this file.

## Worker Quick Reference

```
GameOptimizer.Worker.exe optimize-anticheat      # WMI callback: anti-cheat → Idle priority + last-core affinity
GameOptimizer.Worker.exe optimize-game-affinity  # WMI callback: game → clear core 0 affinity bit only
GameOptimizer.Worker.exe restore-power-plan     # WMI callback (FEAT-08, opt-in): all games exited + game plan active
                                                 #   → restore the recorded pre-game scheme (fallback: Balanced)
GameOptimizer.Worker.exe migrate-wmi             # NSIS install section: legacy PowerShell subscriptions → Worker callbacks
GameOptimizer.Worker.exe uninstall               # NSIS uninstall section: remove subscriptions, restore IFEO, remove power plan
GameOptimizer.Worker.exe selfcheck               # Read-only diagnostics: version, system capability, power supply + processor topology
                                                 #   (read-only, unknown shown as unknown — PWR-04), WMI subscriptions (structure +
                                                 #   content ownership — foreign content logged as a warning), IFEO backups and per-game
                                                 #   IFEO ownership (foreign / drift logged as warnings), power plan (same-name conflict
                                                 #   logged), Worker reachability, data-directory ACL, settings source
                                                 #   (one log line per section; producing the report exits 0)
GameOptimizer.Worker.exe export-state [path]     # FEAT-06: read-only state snapshot → JSON (default %ProgramData%\GameOptimizer\snapshots\)
GameOptimizer.Worker.exe restore-state <path> [--dry-run] [--include-foreign]
                                                 # FEAT-06: restore snapshot via the existing convergence paths; dry-run previews per-item
                                                 #   without writing; callbacks regenerated from the current Worker installation
GameOptimizer.Worker.exe verify-state <path>     # FEAT-06: compare live state per section; differences → exit 1 (scriptable check)
GameOptimizer.Worker.exe --version
```

Exit codes: `0` = success, `1` = execution failure, `2` = usage error (unknown command, wrong argument count, or a malformed argument shape — the seven fixed commands take no arguments; the snapshot commands take exactly the forms above). The three WMI callback commands share the same configuration gate (unusable configuration → `1` before any system write), while optimization callbacks map a structural refusal (environment unsupported, nothing touched) to `1`, and per-process failures (process already gone / access denied) plus per-target process-enumeration failures (`EnumerationFailed`, ERR-01) to `0`, because the callback-vs-process-start race is the normal case. The exit-restore callback maps "restored / confirmed nothing to do" to `0` and a failed safety check or failed scheme write to `1` (skips are confirmed no-ops, not failures). The `CommandLineEventConsumer` never reads the exit code, so this mapping is diagnostics only. For the snapshot commands, `1` additionally covers a restore with failed items and a `verify-state` that found differences or could not compare a section.

The WMI `CommandLineEventConsumer` references the Worker by **absolute quoted path with an explicit `WorkingDirectory`** (`$INSTDIR\Worker\`), so callbacks never depend on `PATH` or the user environment.

The three callback commands additionally append one structured line per target into `%ProgramData%\GameOptimizer\logs\optimize-events.jsonl` (FEAT-01) — that file is what the Optimization-events page reads. Its five fields are `timestamp` / `operation` (the callback command name above) / `target` / `processId` / `status` (`OperationStatus` member name); it never carries the use case's Chinese message, and a failed append only warns in `worker.log` instead of changing the exit code above. Format and rolling policy: [数据与迁移](docs/data-and-migrations.md).

To inspect WMI subscriptions manually (any PowerShell), use the read-only commands in
[`docs/system-integration.md`](docs/system-integration.md) (section 手动只读检查);
[`docs/troubleshooting.md`](docs/troubleshooting.md) carries a filtered variant scoped to this tool's objects.
