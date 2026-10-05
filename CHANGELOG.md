# Changelog

All notable changes to the GameOptimizer project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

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

### Added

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

- Refactor P1: silent operations now return real exit codes (0 success / 1 failure)
  instead of always exiting 0; the one-click optimization reports per-step failures
  honestly. (P1)
- GUI game list displays named CPU/I/O priorities (Idle/Normal/High/Realtime/…)
  instead of raw numbers; the priority input dialog order now matches the Windows IFEO
  semantics. (P1)
- Data and log directory resolution now points to the module root
  (`src/scripts`), fixing a regression introduced by the `core/` split where the
  repository `games.json` was silently ignored. (P1)

### Fixed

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
