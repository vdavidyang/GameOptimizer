# AGENTS.md

This file provides guidance to Agents when working with code in this mono repository.

> **Scope (DOC-04, 2026-11-08)**: this file carries the **frozen architecture constraints**, the
> **current engineering red lines**, the minimal build / verify workflow, and a per-topic index into
> the specialized documents. Module internals, system-behavior detail, data formats, Worker command
> semantics, the stable-identifier table and historical pitfall narratives live in the specialized
> docs — this file indexes them instead of duplicating them.
> [`docs/README.md`](docs/README.md) is the single documentation map; do not duplicate it here.

## Project Overview

**GameOptimizer** is a Windows gaming-performance tool that reduces game stutter and improves LOW frames by adjusting the **CPU priority, I/O priority and CPU affinity of game / anti-cheat processes**, creating a **dedicated game power plan**, and providing a **League of Legends Cross cache cleanup** helper.

Unattended auto-optimization is the core mechanism: **WMI permanent event subscriptions** (`root\subscription`) fire on process creation and invoke a headless Worker in the system context, so optimizations apply the moment an anti-cheat or game process starts — no app needs to be running. An opt-in third subscription (`__InstanceDeletionEvent`, default off) fires when configured game processes exit and restores the pre-game power plan (FEAT-08), and an opt-in fourth subscription (`__InstanceCreationEvent`, default off) fires when a configured game starts and auto-activates the game power plan (FEAT-13).

```
WMI process-created event → CommandLineEventConsumer → GameOptimizer.Worker.exe (Session 0)
                                                      → priority / affinity applied
```

The tool **never modifies game memory or game binaries** — it only adjusts system scheduling rules: registry IFEO `PerfOptions`, WMI permanent subscriptions, running-process priority/affinity, and power plans. The only file-deletion feature is the user-initiated, preview-first League of Legends `Cross` cache cleanup (constraint 10), which deletes only the validated `Cross` directory contents.

Tech stack: **.NET 10 + WinUI 3 (unpackaged) + C#** (the PowerShell/WPF implementation was fully rewritten in 2026-10; the legacy `.ps1`/`.psm1`/`.bat` sources and WPF shell were deleted in refactor phase P6 — see `docs/archive/refactor-p6-report.md`).

**Core principle**: the UI never touches the system. Pages and ViewModels call **Core use-case interfaces only**; all registry/WMI/powercfg/process/file access lives in **GameOptimizer.Windows adapters that implement Core interfaces**; **Core has zero Windows dependencies** (plain `net10.0`).

## Architecture Constraints (Frozen)

These are hard boundaries that must never be violated:

1. **Dependency direction is one-way**: `App / Worker → Core + Windows`, `Windows implements Core interfaces`, and `Core references no WinUI / WMI / registry / PowerShell`. Business logic belongs in Core (use cases / domain) or Windows (adapters) — never in ViewModels or XAML code-behind. The direction is machine-guarded by `tests/GameOptimizer.Architecture.Tests` (MAINT-14): IL-level namespace assertions plus project-file package / project-reference checks, so Core gaining a Windows API package or a ViewModel referencing a Windows adapter turns CI red.

2. **Ownership & precise restore**: before first write, the original IFEO `PerfOptions` values (value, registry kind, existence) are snapshotted under `HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup`; restore/removal touches **only the two values this tool wrote** (`CpuPriorityClass`, `IoPriority`) and never recurses into process keys (other tools may own `Debugger` etc.).
   - The per-game IFEO status separates "values exist" from "this tool owns them": the adapter reports live facts (value presence / actual values / backup existence) and Core classifies `Missing / Owned / Drift / Foreign` against the current configuration (IFEO-01) — a Foreign value (present without a backup) is never shown as written by this tool, never deleted (`NotOwned`), and writing over it is a takeover whose snapshot records and later restores the foreign originals.
   - The game power plan is owned and identified by its **fixed GUID** only (the display name is used for creation, renaming back to the canonical name and same-name conflict reporting — a same-name plan with a different GUID is reported as a conflict and never modified or deleted); it records the previously active scheme before activation and restores it on delete; deletion is cancelled when the active scheme cannot be read.
   - Creation is multi-step and a failure deletes the plan it just duplicated (a failed compensation names the residual GUID), while per-setting write failures are downgraded to item-by-item warnings instead of failing the whole plan.
   - The settings matrix itself lives in Core (`GamePowerPlanSettings`, PWR-04): 12 settings with explicit AC and DC values — AC keeps the performance-first values, DC degrades 10 of them to the Windows Balanced battery defaults (maximum processor state and the heterogeneous-thread policy stay identical — the former must not be capped by an OEM/third-party template, the latter because hybrid semantics are unverified).
   - Both columns are always written, unconditionally; Windows selects the column by supply state, so an unknown supply never skips a column and the writer never branches on the current power source.
   - Settings application and activation go through the **in-process Power API** (`PowerWriteACValueIndex` / `PowerWriteDCValueIndex` / `PowerSetActiveScheme`) instead of 24 `powercfg` process launches (PWR-02); every remaining `powercfg` invocation's exit code is checked, its stderr is drained alongside stdout (a full stderr pipe must never deadlock the child), a run exceeding 30 s is killed as an entire process tree and reported as a structured error (never a post-timeout `ExitCode` exception), and output is decoded with the **system** OEM code page (`GetOEMCP`), never the user culture's.

3. **WMI three-part completeness and transactional replace (WMI-01)**: every subscription operation must verify the complete filter + consumer + binding combination.
   - Creating a subscription is a **transaction, never a blind delete-then-create**: snapshot the live three-part set → pre-create the new filter / consumer under temporary names to prove the new WQL and callback command line are accepted (the live subscription is still untouched) → delete only this tool's exact-named objects → rebuild from the validated content → verify the combination.
   - Any failure restores the snapshot, and the failure text states whether that restore succeeded — a broken chain must never be reported as success.
   - The same conclusion is carried structurally as `WmiSubscriptionRestoreOutcome` (WMI-04: `NotAttempted` / `Restored` / `RestoreFailed` / `VerifyMismatch`) through `WmiOperationResult` → enable / refresh results → repair-plan results, so consumers never parse localized text to tell an intact chain from a broken one (WMI-04).
   - A subscription whose content and binding already match the request is left alone (zero writes).
   - Removal verifies that the binding is gone as well, not only the filter / consumer.
   - Deletion matches only exact object names and exact `__RELPATH` references — **substring-based cleanup is forbidden**.
   - Locking is two-level with a single direction — the in-process `SemaphoreSlim` first, then the cross-process mutex `Global\GameOptimizer.SystemState` (see constraint 8) — and `Inspect` deliberately takes only the in-process gate, so the status page keeps reading live state while another process holds the write lock.
   - **Completeness is classified, never inferred from a boolean (WMI-02)**: `WmiSubscriptionCompleteness` separates `Absent` (no part exists), `Partial` (some parts exist) and `Complete` (the stored `ContentCompleteness` slot — FEAT-07 — carries the diagnostics report's content-ownership verdict, `Foreign` included, without changing the structural semantics; consumers treat null as unclassified), and `Classify` adds `Foreign` when a complete set's WQL / callback command line is not what the current configuration generates (a failed query is `Unknown` and must not drive a write).
   - Reconciliation therefore repairs `Partial` and rebuilds `Foreign` instead of reporting "not enabled" — a half-broken chain must never be silently left alone — and an **empty target list means the subscription must not exist**: `Enable` returns the structured `DisableRequired` outcome without writing, `WmiQueryBuilder` rejects an empty collection instead of emitting a query that can never fire, and the reconciliation disables a live subscription (zero writes when there is none).
   - Never write an empty-target subscription, and never treat "insufficient parts" as "off".
   - **FEAT-21 conditional relaxation (decision registered in dev-spec, 2026-11-20)**: when the machine-level opt-in `HKLM\SOFTWARE\GameOptimizer\SubscriptionPolicy\ReportForeignOnly` is set (default off), the *reconciliation* folds a `Foreign` verdict into a structured report-only skip instead of rebuilding — the default-off behavior is byte-identical to this paragraph; the policy never gates `Partial` repair, the empty-target disable, or the query-failure zero-write rules; manual repair (FEAT-05) explicitly bypasses it (user-confirmed per item); uninstall cleanup (INS-01) removes all four subscriptions regardless of the policy; and turning the switch off converges on the next reconcile.

4. **Upgrade migration contract (MIG-01)**: the installer-phase `migrate-wmi` is a **safety gate, not the authoritative migration** — it keeps the Worker callback chain alive across the upgrade and gates the deletion of legacy entry files; its WQL may be built from built-in defaults when the machine-level `games.json` does not exist yet. The canonical convergence sequence is fixed and cannot be reordered — import legacy user settings → migrate legacy WMI subscriptions → reconcile enabled subscriptions against the final configuration — and runs at **every App launch**: the reconciliation compares the live WQL and callback command line with the values the current configuration generates and rebuilds **only on divergence** (read-only when consistent), so the final WQL always matches the final configuration — with the FEAT-21 conditional relaxation of the `Foreign` verdict (see constraint 3) as the single exception, opt-in and converging when the switch is off; FEAT-32 appends a fourth, machine-level opt-in (default off = zero queries and zero writes) IFEO drift-repair step **after** reconciliation, see [system-integration.md](docs/system-integration.md). SEC-06 requires drift repair to use the shared process admission policy and ensure the baseline before its first actual write (all-skipped runs create none). The NSIS installer deletes legacy entry files **only after** `migrate-wmi` succeeds (on failure the old subscriptions and scripts stay intact so the previous version remains usable) and never touches `games.json`.

5. **Machine-level data & ACL**: all machine configuration and logs live in `%ProgramData%\GameOptimizer` (`games.json`, `profiles.json` (FEAT-11, GUI-only), `logs\gui.log`, `logs\worker.log`, `logs\optimize-events.jsonl`) with hardened ACLs — SYSTEM / Administrators full control, Users read + execute (no write), inheritance disabled (installer `icacls` with SID notation; `DataDirectoryProvisioner` validates and repairs the same baseline on **every** App / Worker start — it creates the directory with the security descriptor in one step, rewrites a drifted DACL down to the baseline, restores `games.json` to inherit from the directory, keeps **every** Deny ACE untouched (explicit ones are carried over verbatim; inherited ones, e.g. from a parent GPO, are re-materialized as explicit rules because disabling inheritance would otherwise drop them — removing a Deny, explicit or inherited, would loosen access, while inherited Allow ACEs are still replaced by the baseline), logs every repair with its pre-repair drift, and never reports a not-hardened directory as hardened). The baseline itself (the three principals plus their `(OI)(CI)` child-inheritance declaration) has a single source of truth, `DataDirectoryAclBaseline`, shared by the provisioner and the ACL inspector (ACL-02) so the two cannot drift apart. Both ACL paths declare inheritance for **child objects** as well (`(OI)` / `ObjectInherit`), so a file first written later — like the optimization-event record — is expected to inherit the same ACL instead of needing per-file hardening (declared behaviour; the real-machine check is open-risk registry item 11). The Worker reads and writes this same directory in Session 0, so the GUI and the callbacks always see one configuration.

6. **>64 logical processors**: a single affinity mask cannot span processor groups — affinity operations must never **construct a multi-group mask** from the logical processor count. The only count-derived mask is the single-group anti-cheat last-core mask, and it is constructed only after the ≤64 admission check.
   - The anti-cheat last-core binding therefore **conservatively refuses** beyond 64 logical processors and reports structurally — never silently succeeds or fails.
   - The one frozen exception is the game affinity optimization: it only clears bit 0 of the process's current (primary-group) mask — a strict subset of the affinity the OS already granted — skips a process bound only to that core, and reports read/write failures per process (SYS-01 decision, see the [SYS-01 task record](docs/development/review-tasks/2026-10-06/SYS-01.md)).
   - The hardware facts behind that decision are **presented read-only by default** (PWR-04): `ISystemHardwareInspector` reports the current supply state, battery facts, physical / logical core counts, EfficiencyClass (P/E split), processor groups and the current process affinity to the status page, the diagnostics report and `selfcheck`. The same probe is used for core selection only by the explicit FEAT-15 path below.
   - A failed query is shown as unknown, never guessed as AC or non-hybrid; CCD count has no public Windows API and is explicitly unknown.
   - **Exactly one opt-in core-selection path exists (FEAT-15, SYS-01 re-review 2026-11-08, see the [FEAT-15 task record](docs/development/review-tasks/2026-11-07/FEAT-15.md))**: when the user selects the hybrid-aware affinity policy (`HKLM\SOFTWARE\GameOptimizer\AffinityPolicy`, default = frozen rules) the two runtime optimizations select cores from the topology probe's **per-core `GROUP_AFFINITY` facts, only within a single processor group** — games are restricted to `current mask ∩ P-core mask` (still a strict subset of what the OS granted, empty intersection skips, never writes 0) and anti-cheat is set to the E-core mask (an absolute mask of the same character as the frozen last-core rule).
   - The policy falls back to the frozen rules whenever the topology is unavailable / not hybrid / multi-group / masks are empty, carries the reason structurally (`PolicyNote`), and never bypasses the >64 refusal — the default path is byte-identical to pre-FEAT-15 behavior and queries no topology.
   - Per-game policy inheritance / override (FEAT-19) selects among **these same two policies only** (`AffinityPolicyOverride` on game entries: inherit-global / Standard / HybridAware, resolved per entry with the topology probe read at most once per optimization call — no new mask-construction algorithm exists).
   - Outside this one opt-in path the presentation feeds no core-selection path, and no multi-group mask may be constructed from the logical processor count; the single-group anti-cheat last-core mask remains the only exception and keeps its ≤64 refusal.

7. **Readability of the configuration gates every system write (CFG-01)**: `games.json` loads carry a `SettingsLoadOutcome` (`Ok` / `Missing` / `Corrupt` / `Transient`), and **only `Ok` and `Missing` may drive IFEO, WMI or power-plan writes** — `SettingsLoadResult.CanApplyToSystem` is the single gate. `Missing` means the built-in list *is* the machine baseline; CFG-03 permits it only after an actual FileNotFoundException (never File.Exists=false); inaccessible directories, invalid paths and read errors stay Transient; `Corrupt` / `Transient` mean the file exists but is unusable, so the built-in list is only a display fallback: Worker callbacks skip the optimization and exit `1`, the App's startup reconciliation and `migrate-wmi` leave the live subscriptions untouched, and the UI says automation is paused. **CFG-05**: both sections as explicit empty arrays (`games: []`, `antiCheat: []`) is a *legal empty configuration* — `Ok` and applicable, with the empty-target rules (WMI-02) disabling the subscriptions instead of gating them; "entries exist but are all invalid", missing sections and a non-object root stay `Corrupt`. **CFG-04**: the same outcome also gates the *configuration write* itself — with `Corrupt` / `Transient`, every mutation entry (add / update / remove / batch add / whole-settings save) returns a structured failure carrying `DescribeUnavailable()` and writes nothing; the built-in list is never used as an "defaults ± this edit" starting point, and a write that replaces an existing file always takes a pre-write backup first (`Save` by default; import / profile switch / snapshot restore / legacy migration keep their own reasons), with a backup failure cancelling the write. Every consumer that turns settings into system state must check the gate instead of reading `Settings` directly; a transient read failure must never silently rewrite live WQL to the default list (see the [CFG-01 task record](docs/development/review-tasks/2026-10-24/CFG-01.md)).

8. **One instance, one writer, no truncated writes (LIFECYCLE-01)**: the App takes the single-instance mutex `Global\GameOptimizer.App` before it builds the container — a second instance says "already running" and exits, and an unavailable mutex is logged and does not block the user (no protection is never pretended).
   - Every `root\subscription` write (the transactional replace **and** the legacy-stray cleanup that bypasses the manager) runs under the cross-process mutex `Global\GameOptimizer.SystemState`, shared with the Worker so installer `migrate-wmi` / `uninstall` cannot interleave with the App; **a write that cannot take the lock must not happen** — it returns a failure carrying the reason, and `migrate-wmi` exits `1` so the installer keeps the old scripts and subscriptions.
   - Lock order is fixed (in-process gate → global mutex) with no path acquiring them in reverse.
   - Startup maintenance (migration + reconciliation) registers with `UiBusyTracker` **before** its task starts, so closing the window is deferred instead of cutting a WMI replace in half.
   - The optimization-event log serializes its appends across processes through the file handle's sharing mode (writer opens `FileShare.Read`; readers use `FileShare.ReadWrite | FileShare.Delete` so Windows rotation can rename an open generation; writes and rotation retry a bounded window) rather than a named mutex — Core keeps zero Windows dependencies.
   - Deliberately outside this lock: IFEO values (single-value, snapshotted, idempotent), `games.json` — which has its **own configuration write unit (SET-03)** instead of sharing this mutex: a cross-process file-handle lock on the same-directory `games.json.lock` (exclusive handle, bounded wait, "no lock → no write"), held only around the optional pre-write backup → unique temp file (`<path>.<pid>-<guid>.tmp`, never the shared `games.json.tmp`, opened with `WriteThrough` and flushed to disk before the replace — SET-05's shared `DurableFile` primitive covers all four atomic writers) → atomic replace sequence, with bounded retries only for sharing / lock conflicts and the writer's own temp cleaned up on every outcome; the lock is never nested with this mutex (subscription / power-plan writes run after the settings write returns) — power plans (compensation is PWR-01) and `powercfg` process handling (PWR-02).
   - A forcibly killed process is still outside the guard; the WMI transaction's snapshot restore and the next launch's reconciliation are what converge it (see the [LIFECYCLE-01 task record](docs/development/review-tasks/2026-10-24/LIFECYCLE-01.md)).

9. **Installer and uninstaller gates (INS-01)**: the uninstall path must never turn a half-finished cleanup into a permanent broken chain. `UninstallCleanupService` therefore re-reads the live state after removing all four subscriptions and fails when any one is still present *or when it cannot confirm* (`Inspect` failed) — `Worker uninstall` exits `1` on any failure, and NSIS then **keeps every program file, including the Worker**, plus the uninstall registration and shortcuts so the user can retry; only an explicit `/FORCE` deletes them (and says what is being given up). Installation, upgrade and uninstallation first check for a running `GameOptimizer.App.exe` / `GameOptimizer.Worker.exe` (image-name detection, language independent): interactive mode asks the user to close it and retries, silent mode requests a graceful close (`taskkill` without `/F`, so the App's own close guard still defers until maintenance finishes) and waits up to 30 s before aborting with exit code `3` — a running executable is never overwritten and never force-killed. Installer registry writes and the `HKLM\SOFTWARE\GameOptimizer` state keys live in the **64-bit view** (`SetRegView 64`); the legacy 32-bit `InstallDir` / uninstall keys are read for in-place upgrades, then removed by exact name, so neither view keeps an empty shell after uninstallation (open-risk item 5 is closed by this). The installer may not silently assume success: a failed cleanup is reported, never hidden. **INS-05 (2026-12-01)**: the directory page and the silent install path both reject drive roots, UNC server / share roots, major system roots and any non-empty directory that is not an existing GameOptimizer install (new-stack markers, or the legacy `SetAntiCheatOptimizer.ps1` / `GameOptimizer.GuiHost.exe` entries so in-place upgrades keep working; silent exit code `5`, zero writes) — the installer must never adopt a shared directory whose recursive delete on uninstall would destroy user data; shortcuts are created and removed in the **all-users** shell context (per-user leftovers from older versions are cleaned on upgrade and uninstall); the uninstaller's recursive delete first re-runs the same root guard and an ownership-marker check (`GameOptimizer.App.exe` / Worker exe — a launcher copied to a drive root deletes nothing), and the launcher's post-success cleanup is non-recursive (its own file, then the directory only when empty). See the [INS-01](docs/development/review-tasks/2026-10-24/INS-01.md) / [INS-05](docs/development/review-tasks/2026-11-30/INS-05.md) task records.

10. **Cross cleanup is preview-first and structure-gated (CROSS-01)**: the only file operation that deletes game data must never start from a directory name alone. A target passes four checks — absolute path whose leaf is `Cross`, the directory exists, the target itself is **not** a reparse point (a junction there redirects the recursive delete), and the parent is a League install (an exact-named `LeagueClient.exe` or `Game\League of Legends.exe`; a "path mentions League" match is forbidden because it reopens the hole) — with drive roots / UNC share roots rejected. Deletion is two-phase: a call without `Confirmed` resolves, validates, counts entries and sums size, and **deletes nothing** (`RequiresConfirmation`), and only the confirmed call re-validates and deletes. Reparse points inside the directory are never followed and never deleted (re-checked at delete time), and unreadable entries are not deleted either; both are reported separately from `FailedItems`. "Ignore running processes" releases the process block only — it is not a delete confirmation (see the [CROSS-01 task record](docs/development/review-tasks/2026-10-24/CROSS-01.md)).

11. **Game-exit power-plan restore is opt-in and write-conservative (FEAT-08)**: the third subscription (`restore-power-plan`, default off) is reconciled through the same WMI-01 / WMI-02 path; its callback restores the recorded pre-game scheme only when every participating game (FEAT-19 participation) has exited and the active scheme is the fixed game GUID — every uncertainty (process enumeration, scheme list, recorded scheme) means **zero writes**, the built-in Balanced plan is the only fallback (PWR-01), and there is no exact session tracking and no third write semantic. The full contract (WQL / polling, convergence, event rows) lives in [system-integration.md](docs/system-integration.md); FEAT-27 (2026-11-22) widened the read-only diagnostics / repair surface to all four subscriptions with the **status-page exclusion unchanged** (see the [FEAT-08](docs/development/review-tasks/2026-10-25/FEAT-08.md) / [FEAT-27](docs/development/review-tasks/2026-11-22/FEAT-27.md) task records).

12. **Scenario profiles are a thin layer over the machine configuration (FEAT-11)**: profiles live in the separate, Worker-never-read `profiles.json` (`schemaVersion: 1`), shape-identical to `games.json` (same writer / entry mapping / validator — never a second schema); switching adds **no third write semantic** — capture current state → back up `games.json` → atomic settings write → the existing subscription `Enable` / `Disable` switches (an empty target list stays `DisableRequired`) → the existing power-plan create / remove paths — and **never writes IFEO**; `activeProfileId` is recorded only when every step succeeded, and a half-switched state is reported per step and retried idempotently. The file format, structural gates and switch sequence live in [data-and-migrations.md](docs/data-and-migrations.md) and [system-integration.md](docs/system-integration.md) (see the [FEAT-11 task record](docs/development/review-tasks/2026-10-25/FEAT-11.md)).

13. **Read-only update check, one outbound GET (FEAT-10 / NET-01)**: the About page's update check never downloads, installs, runs a background loop or changes system state — exactly one unauthenticated `GET` against the public GitHub Releases list, mapped into structured outcomes that degrade to a plain "cannot check"; the chain is **async end-to-end** with no sync-over-async on any production path, and the startup check is a machine-level opt-in (default off, at most once per process) that is deliberately **not** registered with `UiBusyTracker`. The full contract (timeouts, system proxy, version selection, cancellation semantics, the `HKLM\SOFTWARE\GameOptimizer\UpdateCheck` key, adapter ownership) lives in [architecture.md](docs/architecture.md) (see the [FEAT-10](docs/development/review-tasks/2026-10-25/FEAT-10.md) / [NET-01](docs/development/review-tasks/2026-10-31/NET-01.md) task records).

14. **GUI snapshot library is a productization layer, never a second restore semantic (FEAT-12)**: the Tools page's snapshot card calls Core directly (`StateSnapshotLibraryService` over the frozen `StateSnapshotService` / `StateSnapshotFileStore`) — it never launches the Worker process, restore stays exclusively on the `StateSnapshotRestorer` paths with the callback command line regenerated from the current Worker installation, preview (`DryRun`) writes nothing, the confirmed call is the only real write, any context change invalidates the pending confirmation, there is no startup auto-restore, and the only automatic capture is FEAT-14's one-time baseline guard before the first system write. The managed-directory rules (retention / naming / deletion / privacy / `schemaVersion: 1`) live in [data-and-migrations.md](docs/data-and-migrations.md); real restore sequences and ACL inheritance are open-risk items 29 / 43 (see the [FEAT-12 task record](docs/development/review-tasks/2026-10-31/FEAT-12.md)).

15. **Game-launch power-plan activation is opt-in and minimal-write (FEAT-13)**: the fourth subscription (`GameProcessLaunched` / `GameLaunchPowerPlanConsumer`, callback command `activate-power-plan`, default off) mirrors the FEAT-08 shape through the same WMI-01 / WMI-02 path; each launch performs exactly one activation — a missing plan, an already-active plan or a failed active-scheme read is a structured zero-write skip or failure, the previous-scheme record is best-effort, and an activation failure is never retried in the callback nor blocks the game. Presentation asymmetry is deliberate: shown on the status page and in the diagnostics report, while the exit-restore subscription stays outside the **status page**; FEAT-27 (2026-11-22) widened the read-only diagnostics / repair surface to **all four subscriptions**. The full callback contract, exit-code folding and CFG-01 gate live in [system-integration.md](docs/system-integration.md) (see the [FEAT-13](docs/development/review-tasks/2026-11-07/FEAT-13.md) / [FEAT-27](docs/development/review-tasks/2026-11-22/FEAT-27.md) task records).

## Current Engineering Red Lines

Standing rules for code this repository touches today; the rationale and failure stories live in the
linked archive reports and task records — the rules themselves are current, not historical.

### XAML / WinUI

- **Code-behind classes must live in the root namespace `GameOptimizer.App`** — nested namespaces combined with complex `x:Bind` templates make the XAML compiler's pass-1 fail silently (0-byte `.g.cs`, no MSBuild error). Details: [P2 report §2](docs/archive/refactor-p2-report.md).
- **`x:Bind` constraints** (P5): function bindings must be instance methods (static → CS0176); referenced properties cannot be `const`; `ContentDialog` subclasses must not use `init`-only properties (XamlTypeInfo assignment → CS8852). Details: [P5 report](docs/archive/refactor-p5-report.md).
- **Fix C# errors first**: when the App project has C# errors, the XAML compiler emits misleading `WMC9999` / `WMC1509` noise on top.
- **Window icon loads by absolute path** (`AppWindow.SetIcon`), never a pack URI (parse failure → `XamlParseException`). The icon asset is published to the application root via a `Link` `Content` item (the default `Assets/**` copy is removed to avoid duplication).

### UI Thread & Lifecycle

- All system operations go through `Task.Run`; each page has an exclusive `IsBusy` gate (re-entrant operations are rejected) implemented once — in the ViewModel's shared `ExclusiveOperationRunner` (pass the requery callback only where the page refreshed commands before, and an override message only where the page's own wording differs). Pages must not re-implement the try/catch/finally sequence; mechanism detail: [architecture.md](docs/architecture.md). A busy rejection is never silent (UI-06): the runner writes the shared rejection message into the page's message line, and an export is refused with a visible reason while the configuration is unreadable (a preview of the display-only built-in fallback must never be shared as a saved configuration).
- Toggle switches backfill from real system state; when a query result differs from the control, the change is suppressed and a forced INPC notification resets the control — programmatic backfill must never register as a user edit.
- Window close is deferred by `UiBusyTracker` while operations are in flight (cancel + InfoBar notice, auto-close when done) so system writes are never cut in half (LIFECYCLE-01).
- Unhandled UI exceptions must never be swallowed by default: `App` classifies them through `UnhandledExceptionPolicy` (ERR-03) — startup (no main window) is always fatal with the visible MessageBox + exit `1`, user cancellation is the only recoverable kind, and everything else shows a recoverable **or exit** choice. Page-level expected failures belong in the page's own gate (`ExclusiveOperationRunner`) and must not be moved up to the global handler.

### System Interop & Data — the detailed rules live in the specialized docs

- WMI object ownership / exact-name deletion ordering, IFEO value ownership and `NotOwned`, power-plan GUID ownership and locale-safe parsing, `EnumerationFailed` ≠ "not found" (ERR-01): [system-integration.md](docs/system-integration.md) — also frozen constraints 2, 3, 6 and 8 above.
- Config formats, the atomic configuration write unit and backups, migration order, export / import gates, snapshot retention, event-record format: [data-and-migrations.md](docs/data-and-migrations.md) — also frozen constraints 5, 7, 11, 12 and 14.

### Wide Exception Catch

- `catch (Exception)` on callback / diagnostics / best-effort paths is a deliberate design choice ("never throw"), not a defect to be mechanically narrowed (the ERR-04 audit, 2026-11-07, classified all 153 sites: see the [ERR-04 task record](docs/development/review-tasks/2026-11-07/ERR-04.md)).
- **Every new catch must leave a trace**: a structured failure result, a warnings list, a log line, a failure counter, or a user-visible failure message — any one suffices. A silent catch is acceptable only when the degradation is documented in a comment at the catch site and provably has no correctness impact (benign residue / conservative direction / best-effort estimate).
- A catch whose reporting lives in a caller is dead code if the callee swallows first: adapters must not swallow exceptions that Core use cases convert into warnings — `PowerPlanStateStore` (read/clear now propagate; a missing key is still "no record") is the reference case, and a guessed fallback value (e.g. a registry kind) must never be persisted where exact restore depends on it.

## Build & Test

### Prerequisites

- **Windows 10/11 x64** (the product targets `net10.0-windows10.0.19041.0`)
- **.NET SDK pinned to 10.0.400** in `global.json` (`rollForward: latestFeature` — a newer patch in the same feature band also works)
- **PowerShell** (pwsh) for the build/hygiene scripts
- **NSIS** (`makensis.exe` on PATH or `D:\NSIS\`) — only needed to package the installer

### Common Commands

```powershell
# THE gate: Release build must complete with zero warnings AND zero errors.
# CI machine-enforces this with `-warnaserror` on its own build step — on every
# push / PR via `.github/workflows/quality.yml` (CI-04: hygiene + docs checks
# always run; the zero-warning build runs when code changed) and again in the
# tag-driven release pipeline (CI-only — TreatWarningsAsErrors is deliberately
# NOT set in Directory.Build.props, so the local command above stays permissive
# and warnings are simply reported).
# CI-11: every build / test entry point passes -p:Platform=x64, so all outputs
# land in bin\x64\<Configuration>\ (check-repo-hygiene.ps1 rejects platform-less
# bin\Release trees produced by a forgotten flag).
dotnet build GameOptimizer.slnx -c Release --nologo -p:Platform=x64

# All deterministic tests — current counts are maintained in docs/dev-spec.md (all green).
# Real-system integration tests auto-skip unless GAMEOPTIMIZER_ITEST=1.
dotnet test GameOptimizer.slnx -c Release --nologo -p:Platform=x64

# Iterate with a focused project instead of the full suite
dotnet test tests/GameOptimizer.Core.Tests/GameOptimizer.Core.Tests.csproj -c Release --nologo -p:Platform=x64
dotnet test tests/GameOptimizer.Architecture.Tests/GameOptimizer.Architecture.Tests.csproj -c Release --nologo -p:Platform=x64
dotnet test tests/GameOptimizer.App.Tests/GameOptimizer.App.Tests.csproj -c Release --nologo -p:Platform=x64
dotnet test tests/GameOptimizer.Windows.Tests/GameOptimizer.Windows.Tests.csproj -c Release --nologo -p:Platform=x64
dotnet test tests/GameOptimizer.Worker.Tests/GameOptimizer.Worker.Tests.csproj -c Release --nologo -p:Platform=x64

# Code coverage: per-suite cobertura + merged layer summary + ratchet gate.
# Artifacts land in artifacts/coverage/ (summary.md / summary.json); the baseline
# lives in docs/development/coverage-baseline.json (-UpdateBaseline re-records it).
pwsh scripts/coverage.ps1

# Full pipeline: build + test + publish (self-contained win-x64) + NSIS installer
pwsh scripts/build-winui.ps1
# Artifacts: artifacts/publish/app, artifacts/publish/worker, dist\GameOptimizer-<version>-Setup.exe

# Repository hygiene gate (same script CI runs)
pwsh scripts/check-repo-hygiene.ps1

# Docs gate: relative links + #anchors resolve, fences balanced, stale count
# phrases in live user docs (same script CI runs)
pwsh scripts/check-doc-links.ps1

# Interactive UI automation smoke (self-elevates; needs an unattended interactive session).
# Seven pages at 1040x720 / 800x600, 200% text scale / dark theme / high contrast,
# read-only dialog paths and explanation-text no-clip probes.
pwsh scripts/ui-smoke.ps1

# NSIS directly (build-winui.ps1 wraps this; INS-04: compile the uninstall
# launcher first — the main script embeds artifacts\publish\uninstaller\Uninstall.exe)
makensis.exe /DVERSION=x.y.z /DROOT=<repo-root> src\Installer\GameOptimizer.UninstallLauncher.nsi
makensis.exe /DVERSION=x.y.z /DROOT=<repo-root> src\Installer\GameOptimizer.nsi
```

### Test Suite Roles & Verification Policy

The five deterministic suites, the interactive UI smoke, the `GAMEOPTIMIZER_ITEST=1` gate and the
coverage pipeline are specified once in [testing-and-vm-acceptance.md](docs/testing-and-vm-acceptance.md)
— do not duplicate their role descriptions here. Verification discipline ("run the smallest thing
that can catch the mistake; re-running a green suite on unchanged code produces no new information"):

- **While editing**: focused project tests only.
- **Before committing**: one `dotnet build` + `dotnet test` (Release, zero warnings/errors) on the final code state — do not re-run on an unchanged tree.
- **System-behavior changes** (WMI, IFEO, power plans, uninstall cleanup): additionally record isolated-VM acceptance results per the matrix in [testing-and-vm-acceptance.md](docs/testing-and-vm-acceptance.md); if not run, say so explicitly with the reason.
- **UI / XAML changes**: run `dotnet test tests/GameOptimizer.App.Tests` for the deterministic XAML contract, and `pwsh scripts/ui-smoke.ps1` when an interactive elevated session is available (the desktop must be unattended during the run); if the smoke was not run, say so explicitly (it is never part of the deterministic gate).
- **Coverage ratchet**: when tests or product code change, run `pwsh scripts/coverage.ps1` (CI: [`.github/workflows/coverage.yml`](.github/workflows/coverage.yml)). Enforced layers — Core, Worker, App and Windows (CI-10) — may only hold or rise against [`docs/development/coverage-baseline.json`](docs/development/coverage-baseline.json) on **both line and branch coverage** (line tolerance 0.1 percentage points; branch tolerance 0.25 — measured: race-dependent tests make Core branch coverage jitter ±0.14 pp, CI-06); Windows joined both ratchets after stable fixed-code measurements recovered above the existing baseline (CI-10); real-system integration checks remain separately gated. The App denominator excludes XAML / WinRT source-generator output (`obj/`) per TEST-07's boundary — hand-written code (including `*.xaml.cs`) stays in it; UI smoke gates releases via `build-release.yml`'s `ui-smoke` job and the [release checklist](docs/release-checklist.md). Lowering the baseline is an explicit `-UpdateBaseline` downshift that must be justified in the commit message — never adjust the number to make a red run green.
- **Docs-only changes**: no test run needed.

## Repository Layout

```
GameOptimizer/
├── src/
│   ├── GameOptimizer.Core/        # Domain, use cases, interfaces, unified file logger (net10.0, zero Windows deps)
│   ├── GameOptimizer.Windows/     # Adapters implementing Core interfaces (WMI / registry / powercfg / process / file)
│   ├── GameOptimizer.App/         # WinUI 3 shell (unpackaged): composition root, 7 navigation pages + ViewModels, dialogs
│   ├── GameOptimizer.Worker/      # Headless Session 0 Worker: CommandRouter, exit-code contract, snapshot/selfcheck commands
│   ├── Installer/GameOptimizer.nsi # NSIS installer script (the current release entry point is Setup.exe)
│   └── Installer/GameOptimizer.UninstallLauncher.nsi # INS-04 exit-code-propagating Uninstall.exe launcher (compile before the main script)
├── tests/                         # Core / Architecture / App / Windows / Worker deterministic suites + UiSmoke (not in the solution)
├── scripts/                       # build-winui, build-release-checksums, coverage, check-repo-hygiene, check-doc-links, ui-smoke, resolve-release-version, verify-release-version, detect-code-changes, sign-release + vm-acceptance/ (isolated-VM acceptance batches)
├── docs/                          # engineering docs (map: docs/README.md), development/ (review-tasks, open-risks), archive/
└── .github/                       # workflows: build-release, coverage, quality, ui-smoke, concurrency-repeat, codeql + dependabot.yml
```

Top-level orientation only: per-project responsibilities, key entry points and per-file roles are
maintained once in [architecture.md](docs/architecture.md) (项目与职责 / 入口与关键配置).
`temp/` and `dist/` are local scratch / build-output directories — untracked and never committed
([`scripts/check-repo-hygiene.ps1`](scripts/check-repo-hygiene.ps1) gates this).

## Development Workflow

### Making Changes

1. **Scope first**: is this a Core use case, a Windows adapter, a Worker command, or App UI? UI-only changes must not reach past Core interfaces.
2. **Write/update tests alongside the change** — Core validation/orchestration logic is covered by `Core.Tests`; adapter parsing by `Windows.Tests`.
3. **Verify** per the [verification policy](#test-suite-roles--verification-policy): focused tests while editing, one full Release build + test on the final state before committing.
4. **System-behavior changes** (WMI / IFEO / power plans / uninstall): isolated-VM acceptance per the matrix in [testing-and-vm-acceptance.md](docs/testing-and-vm-acceptance.md), recorded honestly.
5. **Update docs + CHANGELOG**: behavior changes → `README.md` / `docs/使用指南.md` / this file (and the matching `docs/architecture.md` / `docs/system-integration.md` / `docs/data-and-migrations.md` section); UI changes → `DESIGN.md`; test counts only in `docs/dev-spec.md` (never copy counts into other docs); new changelog entries go under `[Unreleased]`.

### Change Completeness Rules

- **New/changed default game list** → edit only `DefaultSettings.cs` (**the fallback** when `games.json` is missing). The user's actual list lives in the machine-level data directory and never changes with code. The preset library (`GamePresetCatalog`, FEAT-02) is a **separate, independently maintained** candidate list — not a source of the fallback; the two must not be derived from each other, and every fallback entry must stay available as a preset so a deleted default can be added back (a test pins this).
- **New system-level objects** (WMI / registry / power plan) → register the exact names in `KnownIdentifiers` (table in [system-integration.md](docs/system-integration.md)) and follow the ownership / precise-restore semantics in [Architecture Constraints](#architecture-constraints-frozen).
- **Config file formats** → there is exactly one **game-list** schema: the `games.json` schema. Export reuses the store's writer and import reuses the store's entry mapping; never grow a second schema or a second validator for a feature that reads or writes the game list. The only other machine-level data file is `profiles.json` (FEAT-11), which is a *scenario catalog*, not a second list format: each profile's `settings` value **is** a `games.json` document, produced by the same writer and parsed by the same entry mapping — if a future feature needs per-profile game data, extend `profiles.json`'s envelope, never its embedded settings shape.
- **Don't remove legacy-path recognition** — `LegacyUserSettingsImporter` / `WmiLegacySubscriptionMigrator` and the `SetAntiCheatOptimizer.ps1` constant are the upgrade-compatibility key; those file names still appear on upgraded installs. The legacy *settings* import is also the only path from an untrusted file into machine-level configuration: keep `LegacySettingsImportPolicy` as the single gate (current user + install directory only, explicit opt-in for other profiles, critical-process denial) and never pass `allowOtherUserProfiles: true` from the startup import (SEC-02).
- **Worker stays headless** — never give it start-menu/desktop shortcuts, startup entries, or interactive input; it is not a user-facing program.

### Git Workflow

Branching model, Conventional Commits and the pre-commit checklist are maintained once in
[CONTRIBUTING.md](CONTRIBUTING.md). Direct commits to `main` are the single-maintainer practice;
larger, riskier or isolation-needing changes use a short-lived branch from `main`, merged back and
deleted when done (commit messages in English).

## Key Documentation

[`docs/README.md`](docs/README.md) is the single documentation map — reading paths plus one table
listing every document, its scope, and its status. Add new documents there; do not duplicate the
index in this file.

Historical review-round records live under `docs/development/review-tasks/`; the per-topic index and
reading paths are maintained only in the map above.
