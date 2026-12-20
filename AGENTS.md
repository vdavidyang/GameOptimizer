# AGENTS.md

This file is the repository contract for coding agents and maintainers. It describes the boundaries that must hold while changing GameOptimizer. The implementation and the linked domain documents are the final source of truth. If a document and the code disagree, verify the code, record the discrepancy, and update the affected document.

## Project at a glance

GameOptimizer is a Windows 10/11 x64 desktop utility built with .NET 10, WinUI 3 and C#. It changes process scheduling rules and power plans for configured games and anti-cheat processes. It never edits game memory or game binaries.

The runtime has four product projects:

| Project | Target | Responsibility |
| --- | --- | --- |
| src/GameOptimizer.Core | net10.0 | Domain models, validators, use cases, result types, file formats and interfaces. It has no Windows API dependency. |
| src/GameOptimizer.Windows | net10.0-windows10.0.19041.0 | WMI, IFEO, process, processor-group, power-plan, ACL, file and update adapters. |
| src/GameOptimizer.App | net10.0-windows10.0.19041.0, win-x64 | Unpackaged self-contained WinUI 3 shell, composition root, seven pages and ViewModels. |
| src/GameOptimizer.Worker | net10.0-windows10.0.19041.0, win-x64 | Headless Session 0 callback and maintenance entry point. |

Dependency direction is fixed:

    App and Worker -> Core and Windows
    Windows -> Core
    Core -> no UI, WMI, registry, PowerShell or Win32 dependency

The solution is x64-only. SDK and package baselines are in global.json, Directory.Build.props and Directory.Packages.props.

## How to work in this repository

1. Start with the narrowest relevant source and test files. Use the repository code graph when you need callers, dependents or execution paths.
2. Read the matching domain document before changing system behavior. Use architecture.md for boundaries and entry points, system-integration.md for Windows objects, data-and-migrations.md for files and migration, and testing-and-vm-acceptance.md for verification.
3. State assumptions in the change description when the request leaves a real choice. Prefer the smallest implementation that satisfies the requested behavior.
4. Keep system access in Core use cases and Windows adapters. ViewModels and XAML code-behind are presentation code.
5. Update the nearest tests and the affected documents when behavior changes. Docs-only changes do not need a product test run.
6. Before handing off, run the smallest focused check that catches the change. For a final code state, run the Release build and deterministic tests once. Record skipped VM or UI checks honestly.

## Frozen architecture constraints

### 1. Layer boundaries

App pages and ViewModels call Core interfaces and use cases. They do not call WMI, registry, powercfg, Win32 process APIs or file-system adapters directly. Windows implements Core interfaces. Architecture.Tests enforces the project references and IL namespace rules.

### 2. Ownership and precise restore

Every system object has an ownership boundary.

- IFEO writes snapshot the original value, registry kind and existence before the first write. Restore touches only CpuPriorityClass and IoPriority written by this tool. Foreign values without this tool's backup are reported as Foreign or NotOwned and are never deleted silently.
- The game power plan is identified by its fixed GUID. The display name is for creation, rename and conflict reporting. A same-name plan with another GUID is a conflict and is not modified or deleted. Activation records the previous scheme and delete restores it when the fact is available.
- Power-plan creation compensates a failed multi-step operation by deleting the duplicated plan. A compensation failure identifies the residual GUID. Per-setting failures are item warnings.
- Both AC and DC columns are written unconditionally through the in-process Power API. The current power source never decides which column to write.

See system-integration.md for stable identifiers and restore details.

### 3. WMI is a three-part transaction

A subscription is the filter, consumer and binding together.

- Inspect classifies Absent, Partial, Complete, Foreign and Unknown. A boolean is not enough.
- Create snapshots the live set, validates temporary objects, deletes only exact owned names, rebuilds the set and verifies all three parts. Failure restores the snapshot and reports whether restoration succeeded.
- Remove verifies that the binding and both objects are gone. Matching is exact name and exact reference only. Substring cleanup is forbidden.
- An already matching subscription is left alone. An empty target list means the subscription must not exist. Partial chains are repaired. Query failures are Unknown and must not trigger a write.
- ReportForeignOnly is an opt-in machine policy for reconciliation only. Manual repair and uninstall still handle Foreign objects according to their explicit paths.
- Writes use the in-process gate first and Global\GameOptimizer.SystemState second. Inspect deliberately uses only the in-process gate.

### 4. Upgrade convergence

The canonical startup sequence is fixed:

    import legacy settings -> migrate legacy WMI -> reconcile enabled subscriptions -> optional IFEO drift repair

The App runs the sequence on every launch. Reconciliation is read-only when the live WQL and callback command line already match the final configuration. The installer calls migrate-wmi as a safety gate before deleting legacy entry files. Migration failure preserves the old scripts and subscriptions.

### 5. Machine data and ACL

Machine data and logs live under %ProgramData%\GameOptimizer. The baseline grants SYSTEM and Administrators full control and Users read/execute, with child inheritance. DataDirectoryProvisioner validates and repairs the directory and games.json on every App and Worker start. Deny ACEs are preserved. The baseline is shared with the ACL inspector. New event files inherit the same child ACL.

### 6. Processor groups and affinity

Never construct a multi-group mask from the logical processor count.

- Anti-cheat last-core binding refuses more than 64 logical processors and reports a structured result.
- The standard game rule only clears bit 0 from the process's current primary-group mask and skips a process already limited to that bit.
- The only topology-aware path is the explicit HybridAware policy. It uses per-core GROUP_AFFINITY facts within one processor group, intersects the game mask with P-core bits and applies the E-core mask to anti-cheat processes.
- Missing, failed, non-hybrid, multi-group or empty topology falls back to the standard rule with a structural policy note. The fallback never bypasses the 64-processor refusal.

### 7. Configuration readability gates writes

games.json loads as Ok, Missing, Corrupt or Transient. SettingsLoadResult.CanApplyToSystem is the single write gate.

- Missing is granted only for an actual FileNotFoundException. The built-in list is then the machine baseline.
- Corrupt and Transient files may be shown with a display fallback, but they cannot drive IFEO, WMI, power-plan or callback writes.
- Explicit games: [] and antiCheat: [] are valid empty configuration and can disable subscriptions.
- Missing sections, a non-object root, or entries that are all invalid are unusable.
- Configuration mutations also use this gate. Corrupt or Transient input causes a structured failure and no write. Replacing an existing file takes the reason-specific pre-write backup first.

Never read Settings directly for a system write without checking the load outcome.

### 8. One writer and durable files

The App takes Global\GameOptimizer.App before building services. A second instance informs the user and exits. If the mutex cannot be acquired, the run continues with a logged warning and never pretends that protection exists.

WMI writes and legacy-stray cleanup take Global\GameOptimizer.SystemState. A failed lock acquisition performs no write. The settings file has its own same-directory games.json.lock and durable atomic replace sequence. Do not nest the file lock with the system-state mutex.

The event log serializes writers through file sharing and bounded retries. It does not use a named mutex.

### 9. Installer and uninstaller gates

Installation, upgrade and uninstall detect running App and Worker images by name. Interactive mode asks the user to close them. Silent mode requests a graceful close and waits up to 30 seconds. A running executable is never overwritten or force-killed.

The uninstaller removes subscriptions first and re-inspects the machine. Any remaining or unconfirmed subscription keeps the installed files and shortcuts so the user can retry. Only explicit /FORCE changes that decision and must state the consequence. The installer uses the 64-bit registry view, all-users shortcuts, a protected install manifest and the same installation-directory ownership guard for recursive deletion.

### 10. Cross cleanup is preview-first

Cross cleanup accepts only an absolute leaf directory named Cross that exists, is not a reparse point, and belongs to a League installation containing an exact LeagueClient.exe or Game\League of Legends.exe marker. Drive roots and UNC share roots are rejected. The first call validates, counts and totals without deleting. A confirmed call revalidates, skips reparse points and unreadable entries, and reports those categories separately from failed deletions.

### 11. Exit restore is opt-in and conservative

The restore-power-plan subscription is disabled by default. Its callback writes only when every participating game has exited, the active scheme is the fixed game plan, the scheme list is readable and the recorded previous scheme is usable. Any uncertainty means zero writes. Balanced is the only fallback.

### 12. Scenario profiles are a thin layer

profiles.json is a GUI-only schemaVersion 1 envelope whose settings value uses the games.json codec and validator. Switching captures the current state, backs up games.json, writes the target settings atomically, then calls the existing subscription and power-plan paths. It never adds an IFEO write semantic. activeProfileId is changed only after every step succeeds.

### 13. Update checks are read-only by default

The About page and the optional startup check make one unauthenticated GET to the public GitHub Releases list. The operation is asynchronous and cancellable. The check never downloads, installs, runs a background loop or changes system state. Explicit installation is a separate user-confirmed flow that verifies hashes and Authenticode data before launching the installer.

### 14. Snapshots reuse restore semantics

The GUI snapshot library calls the existing StateSnapshotService and StateSnapshotFileStore. It never launches Worker and never creates a second restore implementation. Preview is dry-run only. A changed snapshot or restore option invalidates confirmation. There is no startup auto-restore. The baseline guard captures once before the first system write.

### 15. Game launch activation is minimal-write

The GameProcessLaunched subscription is disabled by default. Each callback makes one activation decision. Missing plan, already-active plan and failed active-scheme reads are structured zero-write outcomes. The previous-scheme record is best effort. A failed activation is not retried by the callback and does not block the game.

## Engineering red lines

### WinUI and XAML

- Code-behind classes and shared page/dialog base classes stay in the root namespace GameOptimizer.App.
- x:Bind function members are instance methods. Referenced properties cannot be const. ContentDialog properties assigned by XamlTypeInfo cannot be init-only.
- Fix C# errors before investigating WMC9999 or WMC1509 noise.
- MainWindow loads its icon by absolute path from the published app root.

### UI threading and lifecycle

- System operations run off the UI thread through the shared ExclusiveOperationRunner. Pages do not copy the try/catch/finally gate.
- A busy rejection is visible. Toggle backfill suppresses user-edit handlers and forces INPC notification when the value changes.
- UiBusyTracker defers window close while startup maintenance or a system write is in flight.
- Page-level expected failures stay in the page result surface. The global unhandled-exception policy is reserved for unexpected UI failures.

### Exceptions and observability

Every new catch must leave a trace through a structured result, warning, log line, failure counter or user-visible message. A silent catch needs a comment explaining why the degradation cannot affect correctness. Adapters must not swallow an exception that a Core caller needs to report.

## Repository layout

    src/
      GameOptimizer.Core/
      GameOptimizer.Windows/
      GameOptimizer.App/
      GameOptimizer.Worker/
      Installer/
    tests/
      GameOptimizer.Core.Tests/
      GameOptimizer.Architecture.Tests/
      GameOptimizer.App.Tests/
      GameOptimizer.Windows.Tests/
      GameOptimizer.Worker.Tests/
      GameOptimizer.UiSmoke/
    scripts/
    docs/
    .github/

bin, obj, artifacts, dist and temp are local build or scratch directories. They must not be committed.

## Build and verification

Prerequisites are Windows 10/11 x64, the SDK in global.json, PowerShell and NSIS for packaging.

    dotnet build GameOptimizer.slnx -c Release --nologo -p:Platform=x64
    dotnet test GameOptimizer.slnx -c Release --nologo -p:Platform=x64
    dotnet test tests/GameOptimizer.Core.Tests/GameOptimizer.Core.Tests.csproj -c Release --nologo -p:Platform=x64
    dotnet test tests/GameOptimizer.Windows.Tests/GameOptimizer.Windows.Tests.csproj -c Release --nologo -p:Platform=x64
    dotnet test tests/GameOptimizer.App.Tests/GameOptimizer.App.Tests.csproj -c Release --nologo -p:Platform=x64
    dotnet test tests/GameOptimizer.Worker.Tests/GameOptimizer.Worker.Tests.csproj -c Release --nologo -p:Platform=x64
    dotnet test tests/GameOptimizer.Architecture.Tests/GameOptimizer.Architecture.Tests.csproj -c Release --nologo -p:Platform=x64
    pwsh scripts/coverage.ps1
    pwsh scripts/check-repo-hygiene.ps1
    pwsh scripts/check-doc-links.ps1
    pwsh scripts/ui-smoke.ps1
    pwsh scripts/build-winui.ps1

CI runs the repository hygiene and documentation checks on every push and pull request. Code changes also require a Release x64 build with warnings treated as errors and the architecture guard. Real-system Windows tests require GAMEOPTIMIZER_ITEST=1. UI smoke requires an interactive elevated session and is not part of the default deterministic test set.

Docs-only work does not require a product test run. The documentation gate is still required because links, anchors, code blocks and stale phrases are checked.

## Change completeness

When changing behavior, check all of the following.

- Core use cases and interfaces, Windows adapters, App or Worker callers and the nearest tests were reviewed.
- New WMI, registry or power-plan identifiers are registered in KnownIdentifiers and documented in system-integration.md.
- Configuration changes reuse the games.json codec and validator. profiles.json stays an envelope over that format.
- Legacy names used by import and migration remain recognized.
- User-visible behavior is updated in README.md or docs/使用指南.md.
- Architecture or system contracts are updated in the relevant docs/ file.
- UI changes are checked against DESIGN.md.
- CHANGELOG.md receives a concise Unreleased entry.
- Test counts are maintained only in docs/dev-spec.md.

## Documentation map

- docs/README.md is the single index.
- docs/architecture.md describes projects, entry points and flows.
- docs/system-integration.md describes WMI, IFEO, power plans, installer gates and Cross cleanup.
- docs/data-and-migrations.md describes ProgramData files, ACLs, backups, snapshots and migration.
- docs/testing-and-vm-acceptance.md describes deterministic tests and isolated VM acceptance.
- docs/troubleshooting.md describes symptoms and recovery steps.
- DESIGN.md describes WinUI visual and interaction rules.
- CONTRIBUTING.md describes the contribution workflow.
- CHANGELOG.md records user-facing and engineering changes.
