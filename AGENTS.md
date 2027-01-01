# AGENTS.md

## Working loop

1. Read the relevant implementation and nearest tests. Use the code graph first for callers and dependencies when available.
2. Reuse existing ports, result types and write paths. For behavior changes, update focused tests, the owning document and `CHANGELOG.md`.
3. Run focused checks. State any unrun UI or VM verification with its reason.
4. State material assumptions when a request leaves a choice.

## Human decisions

- Preserve ownership, restore and zero-write behavior. Use the existing structured failure for uncertain system state.
- Keep the change narrow. Report the actual result and any user-visible recovery path.
