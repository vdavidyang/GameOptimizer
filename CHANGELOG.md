# Changelog

All notable changes to the GameOptimizer project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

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
