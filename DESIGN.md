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

The current navigation and page responsibilities are documented in the user-facing [README](README.md#界面和运行方式). Navigation labels describe user tasks. Implementation terms such as WMI filter, consumer and binding belong in diagnostic details, not primary buttons.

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

- Use a page title and grouped content. Add a short purpose statement only when it clarifies scope or helps users choose an action.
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

Toggle switches reflect the latest system fact. A programmatic refresh must not appear as a user edit.

## Components and interaction rules

### Navigation and page headers

Page headers use a title and the page's main action surface. Add a short context line only when it clarifies information the title and layout cannot show. Keep titles stable across reloads. A page reload after an unexpected UI error must preserve the navigation item and restore the ViewModel through the composition root.

### Settings cards and switches

A card that changes system state contains a clear label, a short effect description, the current result, and the action control. Explain why a control is disabled or unavailable. Never show a default value as if it were the live state.

System actions expose progress and prevent duplicate requests while the active operation runs.

### Read-only fact cards

Unavailable hardware facts remain visibly unknown. Topology policy controls explain when HybridAware applies, and report a failed preference save beside the control.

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

## Implementation guidance

Prefer existing resource keys and shared text helpers before adding copy. Keep diagnostic detail in the report or log when it does not help the immediate decision. Compiler and architecture checks enforce the XAML and layer boundaries.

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

UI smoke covers the baseline and narrow layouts, theme variants and enlarged text. Display DPI and screen-reader behavior need a real interactive check when those surfaces change.
