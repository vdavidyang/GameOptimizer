# GameOptimizer UI Design System

This document defines the visual language and interaction rules for the WinUI 3 application. It is written for product, design and engineering changes that affect the seven pages in src/GameOptimizer.App. The product is a Windows system utility, so clarity, state accuracy and safe confirmation take priority over decoration.

## Product goals

- Make machine-level changes understandable before the user commits them.
- Show facts read from Windows separately from preferences, defaults and fallbacks.
- Make success, skipped, failed, unavailable and unknown outcomes distinguishable.
- Keep destructive actions preview-first and make the scope of every write visible.
- Preserve a native WinUI 3 and Windows 11 Fluent appearance.
- Keep the interface useful at narrow widths, 200% text scaling, dark theme and high contrast.

The application does not collect FPS, temperatures, latency or performance gains. The UI must not imply measurements that the product does not make.

## Current shell

The shell uses a left NavigationView and a content frame. The app resizes its client area to 1240 by 820 on launch and enforces a window minimum of 720 by 600. Other Tools is split into four child pages under one navigation group. The interactive smoke suite uses its own 1040 by 720 baseline and checks the 720 by 600 narrow layout, 200% text scaling, dark theme and high contrast.

| Page | Responsibility |
| --- | --- |
| Status | Read-only system facts, subscription status, power plan, topology, health attention, heartbeat and machine-level preferences. |
| Auto Optimize | Subscription switches, power-plan switch, immediate actions, one-click optimization and scenario profiles. |
| Optimization Events | Read-only callback outcomes, approximate sessions, filters and Markdown or CSV export. |
| Game Priority | Game and anti-cheat configuration, IFEO priority, presets, local discovery, import/export, signed rule packages and runtime verification. |
| Tools | Cross cleanup, diagnostics, health repair, WMI and Worker recovery, backups, snapshots, support packages and compatibility explanations. |
| Logs | GUI and Worker log tails with level and keyword filtering. |
| About | Product information, license, release link, manual/startup update check and user-confirmed download/install (which verifies SHA-256 and Authenticode signature before running Setup). |

Navigation labels describe user tasks. Implementation terms such as WMI filter, consumer and binding belong in diagnostic details, not primary buttons.

## Visual language

### Surfaces and color

Use WinUI theme resources for backgrounds, text, borders, accent and disabled states. The shell should feel restrained and native.

- Use one accent color for the primary action and selected navigation state.
- Use neutral surfaces for ordinary cards and lists.
- Use the platform success, caution and error roles for status feedback.
- Keep unknown and unavailable states visibly distinct from disabled or healthy states.
- Do not use color as the only signal. Pair it with text, an icon or a status label.
- Avoid neon gaming palettes, glow effects, scoreboards, decorative charts and animated effects that do not convey state.

### Typography

Use the existing application typography and theme resources. Keep page titles prominent, supporting text short and technical values easy to copy. Use a monospaced face for log content, JSON, process names, GUIDs and paths where it improves scanning.

Do not put important text inside images. Headings and labels must remain readable when the text scale increases.

### Layout and spacing

- Use a page title and grouped content. Add a short purpose statement when it helps users choose or complete an action.
- Keep one visually primary action per page. Secondary actions belong in the toolbar or within the relevant card.
- Do not repeat a system fact in both a summary panel and its detail section. Use plain text for routine states and badges only when a state needs attention.
- Let cards grow vertically. Do not solve narrow layouts by clipping text or hiding primary actions.
- At narrow widths, wrap action rows, collapse secondary columns and change table rows to stacked cards when needed.
- Keep technical values aligned and copyable. Provide a detail view when a path or command is elided.
- Avoid nested cards without a distinct decision or data boundary.

## State semantics

The user must be able to tell the following states apart without opening a log.

| State | Meaning | Presentation |
| --- | --- | --- |
| Checking | A read is in progress. | Progress indicator and disabled action. |
| Enabled | The requested system object exists and matches the current configuration. | Success role and a concise fact. |
| Disabled | The object is intentionally absent or the preference is off. | Neutral role and the expected reason. |
| Skipped | The operation did not need to write, such as an already-active plan. | Neutral or information role with the skip reason. |
| Unavailable | A required fact or dependency could not be read. | Caution role with a next step. |
| Unknown | The product cannot classify the state safely. | Caution or error role, never rendered as disabled. |
| Failed | A requested operation did not complete. | Error role, concise cause and recovery action. |
| Foreign | An object exists but is not owned by GameOptimizer. | Caution role, ownership detail and explicit repair action. |

Toggle switches always represent the latest system fact. During backfill, suppress the change handler and raise property notification if the displayed value changes. A programmatic refresh must never count as a user edit.

## Components and interaction rules

### Navigation and page headers

Page headers use a title, one sentence of context and the page's main action surface. Keep titles stable across reloads. A page reload after an unexpected UI error must preserve the navigation item and restore the ViewModel through the composition root.

### Settings cards and switches

A card that changes system state contains a clear label, a short effect description, the current result, and the action control. Explain why a control is disabled or unavailable. Never show a default value as if it were the live state.

Every system operation runs through the shared ExclusiveOperationRunner. Re-entrant actions are rejected with visible text. Long operations show progress and disable duplicate actions. UiBusyTracker keeps the window from closing while a system write or startup maintenance operation is active.

### Read-only fact cards

Hardware facts include power supply, battery information, physical and logical core counts, EfficiencyClass, processor groups and current process affinity. Query failures are labelled unknown. CCD count is unknown because the product has no public Windows API for it.

The topology card explains that topology is presentation-only under the standard policy. The optional HybridAware selector appears with its applicability reason. A failed preference save restores the previous selection and reports the failure beside the control.

### Destructive, restore and export actions

- Cross cleanup shows the validated target, item count and total size before confirmation.
- Snapshot restore has a preview phase. The preview does not write. Selecting another snapshot or changing the include-foreign option invalidates confirmation.
- Snapshot and backup deletion require their own explicit confirmation.
- A dry-run is labelled as a plan or preview, never as a completed restore.
- Export buttons stay disabled until a valid report exists. A canceled or failed save produces no partial file and a visible result.
- Feedback links open a prefilled browser page. The application does not submit the issue.

### Forms and lists

Keep labels visible and place validation beside the field. Game rows expose display name, process, CPU priority, I/O priority, ownership state and row actions. Discovery rows show source, install root and whether the candidate is addable, already listed or rejected.

Process names, paths and GUIDs use copyable text. Do not hide technical values solely to make a card look cleaner.

### Logs and event records

The log surface shows the source path and uses a monospaced face. Log scrolling is independent from the page. Filters redraw the already-read tail and do not trigger another system query. Optimization events expose action, target, result and reason. Missing historical fields say that they were not collected.

## Accessibility and adaptation

- Support light theme, dark theme, high contrast and at least 200% text scaling.
- Give switches, icon-only buttons, status controls and dialogs accessible names.
- Preserve a logical keyboard focus order.
- Use sufficient contrast from theme resources.
- Keep explanation text wrapped. Smoke probes fail when registered text becomes clipped, leaves the client area or forms a narrow vertical column.
- Make primary actions reachable when the window narrows.
- Do not rely on hover-only explanations.

## Implementation boundaries

- Page and dialog code-behind classes stay in the root namespace GameOptimizer.App because the XAML compiler depends on that layout.
- x:Bind function members are instance methods. Referenced properties cannot be const. ContentDialog properties assigned by generated XamlTypeInfo cannot be init-only.
- Pages and ViewModels call Core interfaces and use cases. They do not access registry, WMI, processes, power plans or file adapters directly.
- System work runs off the UI thread through the shared operation runner. Do not duplicate its gate, logging or exception conversion in a page.
- Use the existing resource keys and shared text helpers before adding new copy. Keep diagnostic detail in the report or log when it does not help the immediate decision.

## Do and do not

### Do

- Show the operation target, scope, current state and available recovery path.
- Explain why a write was skipped or why a fact is unavailable.
- Use native WinUI controls and theme resources.
- Reuse ViewModels, Core use cases, result types and shared text.
- Check the normal and narrow layouts, theme variants, text scaling and keyboard navigation.

### Do not

- Claim a frame-rate improvement, absolute safety or compatibility guarantee.
- Show a fabricated value when a Windows query failed.
- Bypass ViewModels or Core to call system APIs from XAML code-behind.
- Convert unknown into off, healthy or successful.
- Hide primary actions or clip explanations to preserve a fixed layout.

## UI change checklist

1. The page renders live facts and operation outcomes separately from preferences and defaults.
2. Loading, empty, success, skipped, unavailable, unknown, failed and disabled states have an explicit presentation.
3. System writes use the page busy gate and report a result visible in the page.
4. Destructive and restore actions have preview and confirmation semantics that match the Core use case.
5. The change works at the baseline window size, narrow sizes, dark theme, high contrast and enlarged text.
6. Keyboard focus, accessible names and contrast were checked.
7. App.Tests were updated when interaction semantics changed. UI smoke was run when an interactive elevated session was available.
8. README, the user guide, architecture documents and CHANGELOG were updated when the user-visible behavior changed.
