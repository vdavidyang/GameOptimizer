# GameOptimizer UI Design System

This document defines the visual language and interaction rules for the GameOptimizer desktop UI. Use it when adding pages, revising existing screens, or generating UI code. The goal is to make the product easier to read and to make system-operation results clear while preserving a native WinUI 3 experience.

> Last reviewed: 2026-12-19 against the current seven-page WinUI shell.

The section structure is informed by [VoltAgent/awesome-design-md](https://github.com/voltagent/awesome-design-md). The guidance below is specific to GameOptimizer; it does not copy a web brand or another product's visual identity.

## Product Character and Principles

- **Native, restrained, and trustworthy.** GameOptimizer is a Windows system utility. Use familiar Fluent controls and a clear information hierarchy. Explain machine-level changes before adding decoration.
- **A performance utility is not a game HUD.** Avoid neon RGB, glowing outlines, scoreboards, and FPS figures the application has not measured. Show only data the product actually reads or measures.
- **Make every result understandable.** Distinguish enabled, disabled, checking, unavailable, and failed states. Unknown state must never look like disabled state.
- **Explain impact before action.** For cleanup, deletion, writes, and restore operations, describe the target, impact, and result. Promise rollback only when the implementation can guarantee it.
- **Prefer content over decoration.** Organize information with headings, short descriptions, native cards, and clear actions. Avoid duplicate headings, decorative charts, and nested cards without meaning.
- **Keep primary labels free of implementation jargon.** Card titles, buttons, and switch labels state what the user controls, not how it is implemented (no “WMI subscription”, “filter / consumer / binding”, or “read-only” parentheticals). Put diagnostic detail in the report or log, and show a detail line only when it carries data, a warning, or an error.

## Current UI Baseline

- The WinUI 3 shell uses a left `NavigationView` with seven pages: Status, Auto-optimize, Optimization events, Game priority, Tools, Logs, and About.
- The Optimization-events page groups callback records into approximate per-launch sessions using a 2-minute idle gap. The page header shows the source filename and visible event / session counts. Text search and all-time / today / 7-day / 30-day filters apply to the visible sessions and exports. Two metric cards show 7-day and 30-day event totals with success, skipped, and failed counts. Session summaries retain target, outcome, involved-process, and coverage details. Expand an event for source, action, stable reason, policy origin / fallback, action duration, invocation ID, and optional process-start-to-action latency. These are observations, not play time or performance gains. Historical data explicitly says it was not collected, and the two-minute grouping remains approximate. Markdown / CSV reports retain the full record path. The page does not write system state. FEAT-32 startup maintenance is the separate writer of ifeo-drift-repair rows.
- The Auto-optimize page also hosts the scenario-profile block (FEAT-11): a named profile list with the active profile marked, plus save / switch / delete actions, all behind the page's exclusive busy gate. The About page hosts the read-only update check (FEAT-10) with an in-flight cancel.
- The game-edit dialog carries the optional install-root constraint (FEAT-18) and three per-game override dropdowns (FEAT-19, default "follow global") with inline rejection reasons; export / import use preview dialogs before any write.
- The Tools page's health-repair card follows the same plan → per-item confirm → execute → re-check pattern as the snapshot card. The read-only system health-check card (FEAT-29) uses one accent button and one line per check item (state mark + fact + one-sentence impact + manual-adjustment pointer) in a selectable wrapped ItemsControl — no auto-fix buttons by design (zero system writes).
- The Auto-optimize page adds two opt-in scheduling-hint toggles (FEAT-31, default off, refused while states are unknown or busy); the Status page mirrors the resolved policy as a read-only three-state card ("off (default) / games only / games and anti-cheat").
- The Auto-optimize page adds the opt-in IFEO drift-repair toggle (FEAT-32, default off, same refusal rules); the Status page adds a read-only card showing the last repair (time with rewritten / failed counts, "no repair record", or a record-read-failure note).
- The Tools page adds the deployment-check card (FEAT-33): a first-run InfoBar (dismissable via a machine-level preference), one accent button for the read-only four-facet check rendered as grouped lines (verdict + facts + remedy), and a separate "自检演练…" button that always opens an explicit confirmation ContentDialog (four-step explanation, cancel = zero operations) before running the controlled drill; step results use the same selectable wrapped-ItemsControl pattern as the health card.
- The Tools page adds the configuration first-aid and backup card (FEAT-35): a backup list (file name, reason, time, size — never absolute paths), one preview button that renders the diff against the current configuration without writing, a confirm button that appears only after a preview (selection changes revoke it), two-step delete, and a two-step "clean old backups (keep the latest N per reason)" action; all commands sit behind the page's exclusive busy gate, and an unreadable data directory is reported instead of being shown as "no backups".
- The Tools page adds the WMI / Worker recovery center (FEAT-38): a read-only four-subscription evidence view with complete / partial / foreign / absent / unknown states, staging residue, dangling bindings, callback-tail read outcome, and last recovery result; pause and rebuild require explicit confirmation, reuse existing subscription transactions and the global system lock, and always re-inspect after the action.
- The Tools page adds the sanitized support-package card (FEAT-39): preview-only aggregation of diagnostics, configuration counts, log tails and optimization-event tails; the preview text is the exact text written after a user-selected save path, uses one redactor for paths, identities, PIDs and secrets, and reports cancellation or failure without creating output.
- The Tools page adds the compatibility-and-diagnostics knowledge card (FEAT-40): a read-only preview maps the existing diagnostics facts to versioned support findings, preserves Unknown for failed probes, and enables export only from the current preview. Preview and saved text share the same masking context; changing the masking switch invalidates the preview. The card adds no system query or write path beyond the existing diagnostics service and atomic text exporter.
- The Game priority page adds a collapsed-by-default runtime-verification Expander above the list (FEAT-36). One refresh reads the live priority class, primary-group affinity mask, memory priority, and power-throttling state of configured running games / anti-cheat processes and shows the results beside their expected settings. A PID-hiding toggle re-renders cached text, the report is selectable, and nothing is polled or written.
- The Status page adds the auto-optimization heartbeat card (FEAT-37): a default-on heartbeat toggle, one summary line (normal / needs attention (N) / disabled / unavailable / waiting for first callback), and one wrapped selectable line per callback command stating its last successful callback time and relative age. Stale and "callbacks but never succeeded" are visibly distinct from "not enabled (subscription off or no targets)"; never-triggered commands are listed but not alarmed. Turning the toggle off states that no event record is read; a failed preference save reverts the toggle and explains the failure in the card. A read failure is shown as unavailable with its reason, never as "never triggered".
- The Status page presents the heartbeat summary at a compact wrapping size so long state labels remain fully visible. The heartbeat and Foreign-subscription reporting preferences use native ToggleSwitch controls with clear on / off labels.
- The Status page lays its six system capabilities out in a two-column card grid. Its game-priority list shows each configured game with a concise enabled / disabled / unavailable state, leaving process names and configured priority values to the detailed Game priority page.
- The Optimization-events page keeps its 7-day and 30-day outcome summaries side by side in the available content width, then wraps them only when the window is too narrow for both cards.
- The default client area is 1240 × 820. The window keeps the existing 820 × 640 physical-pixel minimum so the UI smoke narrow layout remains available. The refreshed shell uses larger page rhythm, 10 px card corners, and a 14 px hero surface for stronger grouping.
- A project-level style dictionary (`src/GameOptimizer.App/Styles/AppStyles.xaml`, merged in `App.xaml`) defines the navigation brand mark, shell header, page / section / card title, secondary text, card surface, toolbar surface, status badge, and page scroll-viewer styles. Pages reference these styles instead of re-declaring theme attributes or opacity-based text hierarchy inline.
- List and table text columns are weighted star columns that shrink and ellipsize, while switches and row actions are `Auto` so they never clip at any window width or text scale; the navigation pane keeps the adaptive default `PaneDisplayMode` (expanded above its threshold, compact icon pane below).
- The app uses native Fluent controls and theme brushes. New styling must preserve light, dark, and high-contrast behavior and must not force a fixed theme.
- Layout and hierarchy may improve, but keep the current information architecture unless a request explicitly changes navigation.

## Color Roles

Use color by semantic role, not by page or individual control. Prefer WinUI theme resources so colors respond to the system theme, user accent color, and high-contrast mode.

| Role | Use | WinUI resource direction |
| --- | --- | --- |
| Page background | Main page canvas | System page-background theme brush |
| Card surface | Status rows, settings groups, result areas | `CardBackgroundFillColorDefaultBrush` |
| Border | Card outlines and input boundaries | `CardStrokeColorDefaultBrush` |
| Primary text | Headings, action names, key values | Default primary text theme brush |
| Secondary text | Descriptions, paths, supporting detail | Secondary text theme brush; do not rely on very low opacity for hierarchy |
| Accent | Primary action, current selection, emphasis | `AccentButtonStyle`, `AccentTextFillColorPrimaryBrush` |
| Success / caution / error | Operation results and exceptional states | Corresponding system Success / Caution / Critical theme brushes, paired with text |

Do not hard-code red, green, or orange values for the light theme. Never communicate a state through color alone. Keep logs, code, and process identifiers neutral rather than tinting entire screens with the accent color.

## Typography and Text Hierarchy

- Use the Windows default UI typeface (Segoe UI / system theme font). Do not download or embed a brand font.
- Page title: 28 px, Semibold. Section heading: 18 px, Semibold. Card heading: 15 px, Semibold.
- Body text: 13–14 px. Supporting descriptions and status detail: 12–13 px. Do not shrink key action descriptions to fit a layout.
- Use Cascadia Mono or Consolas for logs and technical text that benefits from a monospaced face. Do not use monospace for ordinary forms or descriptions.
- Use complete verb phrases in action labels, such as “Restore original priority.” Avoid labels such as “Apply” or “Optimize” without an object.
- Respect system text scaling. Except for glyphs and compact status markers, do not use text below 12 px.

## Spacing, Layout, and Hierarchy

- Base spacing scale: 4, 8, 12, 16, 20, 24, 32, and 40 px. Use 8–12 px between related controls and 16–24 px between groups.
- Use the shared 32 px horizontal and 28 px vertical page padding on reading-oriented pages. Constrain settings pages to a readable maximum width and let tables and logs use the available width.
- Use a single border and 8–16 px padding for a card (current cards use 12–14 px horizontal and 8–10 px vertical). Keep card styling consistent within a page. A card should express one clear group; do not wrap every field in its own card.
- Put primary actions beside the content they affect. Place page-level refresh near the page title; separate broad or destructive actions from routine actions.
- Prefer natural content flow and scrolling. Avoid fixed heights that clip text. Long process names and paths may be elided, but users must have a way to inspect the full value.
- Let dense page toolbars wrap into semantic action rows when text scaling or narrow windows would crowd controls. Keep refresh with the page title, group export actions together, and keep switches / progress indicators visible instead of forcing every control onto one line.
- Use tables only when users need to compare repeated data across rows. At narrower widths, collapse secondary columns or switch to vertical rows; never crop switches, edit, or delete actions to fit.

## Depth and Shape

- Preserve native WinUI focus, pressed, hover, and disabled states. Do not create a separate hand-built shadow system for each state.
- Use surface and a subtle border to separate ordinary cards. Let system controls provide depth for menus, dialogs, and other overlays.
- Keep the current 10 px card radius; compact status labels may use 6 px. Use native shapes for buttons, inputs, and navigation items.
- Do not use large gradients, glow effects, or decorative separators as a substitute for information hierarchy.

## Components and Interaction States

### Navigation and Page Headers

- Use the Fluent `NavigationView` and semantically clear icons. An icon must not replace a page label.
- Keep page title, refresh action, and current-task status in consistent positions and hierarchy across pages. The title must not compete with the primary action.

### Settings Cards and Toggles

- Place the setting name, short description, and actual system state next to each toggle. Explain why a toggle is unavailable.
- While the system state is being read, show progress and disable the toggle. Do not show a default value as if it were the actual system state.
- Show success, skipped, and failed outcomes in text. A failure should include a practical next step; keep detailed exceptions in the log.

### Read-only Capability Cards

- Read-only hardware facts — current power supply (AC / battery / unknown, battery charge) and processor topology (physical / logical cores, EfficiencyClass, processor groups, current affinity) — use the same card surface and status severity as toggles. A failed query or an undefined native value is explicitly labelled unknown (Caution) or failed (Error); never render it as AC or non-hybrid by default.
- The power plan card states which AC / DC column is currently in effect and, on battery, how many settings fall back to the Windows energy-saving defaults. Battery-mode degradation is expected behavior, not a failure.
- Topology is presentation-only by default: the UI must not imply that it changes the frozen anti-cheat last-core binding or the game clear-bit-0 rule. CCD count has no public Windows API and must be shown as unknown rather than inferred.
- The one exception is the affinity-policy card (FEAT-15) placed directly below the topology card: a compact ComboBox ("current rules (default)" / "hybrid-aware") plus an applicability line. Selection is enabled only when the topology proves a hybrid P/E machine; non-hybrid / unknown / failed topologies render "not applicable (reason)" with the control disabled, and the stored preference is displayed but never activated. Saving happens on selection change behind the page's busy gate; a failed save reverts the selection to the previously stored value and explains the failure in place. Programmatic backfill after refresh must never register as a user edit (same rule as toggles).

### Actions, Progress, and Undo

- Give each page one visually primary action. Use clear labels for broad actions such as “Write all” or “Restore all,” distinct from per-item controls.
- For longer operations, show inline progress and prevent duplicate submissions. Offer Cancel only when the operation supports cancellation.
- Show one-click results step by step as succeeded, skipped, or failed. Offer undo only for steps that actually changed state in that operation.
- Before irreversible actions such as deletion or cache cleanup, explain the actual target and consequence. Afterward, describe what was processed instead of showing a generic “Done.”
- Snapshot restore and delete are two-phase: “Preview restore (no writes)” renders the per-item plan and is the only way to enable “Confirm restore”; selecting another snapshot or changing “Include foreign” invalidates the pending confirmation and requires a new preview. Delete needs its own explicit second confirmation. A dry-run must never be labelled or presented as a restore, and nothing is restored on startup.
- Export / share actions on a report stay secondary to the report's primary action and stay disabled until the report exists (the diagnostics card's “Save to file” and “Open feedback page”). A canceled save writes nothing and says so; the feedback link only opens the browser with the prefilled issue — the tool never submits anything on the user's behalf, and the prefilled body follows the same masking state the user sees.

### Forms and Lists

- Keep field labels visible; do not use placeholder text as a label. Put validation errors next to the relevant field and explain how to fix them.
- Give game-list columns clear headings or equivalent labels for display name, process name, priority, state, and row actions. At narrow widths, use stacked row cards rather than hiding toggles or actions.
- Keep technical values such as process names, GUIDs, and file paths easy to identify and copy. If a value is elided, provide a way to inspect the full value.
- Discovery candidate lists (local game scan, FEAT-16) show each candidate's source and install location, keep “addable / already listed / rejected” counts separate in the page result text, open the selection dialog only when there is something to confirm, and report “nothing found” honestly instead of inventing candidates.

### Feedback, Empty States, and Logs

- Use the right `InfoBar` or status severity, a short title, a specific result, and any needed follow-up action. Do not render errors as ordinary unmarked text.
- Unhandled UI exceptions are the only surface that falls back to a system-modal Win32 dialog (it must work when XAML itself is suspect and while no page can render): state that the page state may be inconsistent, show the exception message and the `gui.log` path, and offer two explicit choices — exit and restart, or reload the current page. Repeated identical exceptions collapse into an exit-only notice. Page-level expected failures still belong in the page's own `InfoBar` / result text, never in this dialog.
- Empty states such as no configured games, no detected install path, no snapshot files, or no logs should explain why and offer a useful action instead of leaving a large blank area. The snapshot card distinguishes “no snapshots yet” (offer “Create snapshot”) from “the list could not be read” (show the error and a retry), and never claims there are no snapshots when the read failed.
- Use a monospaced face in the log area and clearly show the log source and file path. Scroll long logs independently so they do not force the whole page to scroll.

## Window Adaptation and Accessibility

- Use the adaptive behavior of WinUI navigation. Keep page actions available when the window narrows; avoid fixed columns and overly wide inputs that force one window size.
- Treat the current 1180 × 780 window as the normal desktop baseline and check narrow windows, resizing, and high DPI. When content becomes tight, collapse secondary columns, wrap the action row, then switch table rows to a vertical layout.
- Key explanation text (card titles, page summaries) must never clip or be squeezed into a near-vertical column: card titles beside switches wrap (`TextWrapping="Wrap"`) instead of trimming, and the interactive smoke suite asserts registered probe texts stay readable, horizontally inside the client, and never taller than twice their width (UI-03).
- Support light, dark, high-contrast, and at least 200% text scaling. Prefer theme brushes and do not embed text in images.
- Make every action keyboard-accessible with a logical focus order. Give switches, icon-only buttons, and status controls names a screen reader can understand.
- Do not use color as the only cue. Keep disabled states readable.

## Do / Don't

**Do**

- Reuse WinUI 3 controls and theme resources to retain native appearance and accessibility behavior.
- Show actual state, operation target, scope, and available restore behavior.
- Give asynchronous system operations clear loading, success, skipped, failure, and cancellation states.
- Adapt layouts to window width and inspect pages at enlarged text sizes.
- Reuse existing ViewModel commands and Core use cases; keep UI code out of the Windows system adapters.

**Don't**

- Promise a frame-rate improvement or “absolute safety” from system optimizations.
- Show FPS, temperature, latency, or optimization gains the code does not collect.
- Use a neon gaming theme, full-screen dashboard, decorative charts without meaning, or excessive animation.
- Bypass ViewModels and Core use cases to access the registry, WMI, processes, or power plans from XAML code-behind.
- Display “unknown / check failed” as “off / healthy,” or use color alone to distinguish success and failure.
- Solve narrow-window overflow by shrinking text, clipping explanations, or hiding primary actions.

## UI Change Checklist

1. The page uses actual system state and operation results; no UI default is presented as system state.
2. Loading, empty, success, skipped, failure, and disabled states are all represented; important failures include a next step.
3. Check the default and narrow windows, light and dark themes, high contrast, and enlarged text; explanation texts must survive all of them without clipping (the smoke suite's no-clip probes guard the registered ones).
4. Check keyboard focus, screen-reader names, text contrast, and scaling.
5. New styles use theme resources and preserve architecture boundaries; no unimplemented data or performance claim was introduced.

## Prompt for Design and Coding Agents

Design GameOptimizer screens according to this document and continue the native Windows 11 Fluent desktop experience. Keep the UI clear, restrained, and accessible. Prefer system theme resources and native WinUI controls. Emphasize actual state, explain the impact of privileged system operations, and cover loading, unknown, success, skipped, failure, and empty states. Do not invent performance data or bypass ViewModels and Core use cases to access Windows APIs.
