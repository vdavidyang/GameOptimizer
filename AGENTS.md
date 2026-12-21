# AGENTS.md

The repository contract is executable wherever the rule can be checked. The claim inventory and the measured context budget live in [docs/agent-text-audit.md](docs/agent-text-audit.md). Treat source, types, tests and CI as the authority when prose disagrees with them.

## Working loop

1. Use the code graph to find the smallest relevant source and its callers, then read the implementation and nearest tests.
2. Reuse existing Core ports, result types, write units and UI operation gates. Keep a change narrow and record a real assumption when the request leaves a choice.
3. For behavior changes, update the nearest tests and the affected user or domain document. Add a concise `CHANGELOG.md` entry for user-visible or engineering behavior changes.
4. Run the smallest focused check while iterating. Before handoff, run the Release x64 build and deterministic tests. Report skipped VM or UI checks with the reason.

## Human decisions

- Prefer the smallest design that preserves the existing ownership, restore and zero-write semantics.
- Do not create a second implementation for a path that already has a Core use case or shared adapter.
- When system state is uncertain, choose the existing structured failure or zero-write outcome instead of inventing a fallback.
- Keep user-facing explanations short and state the actual result, scope and recovery path.

## Executable checks

- Dependency direction, API boundaries and the x64 solution contract are tested by `tests/GameOptimizer.Architecture.Tests`.
- Product behavior is covered by the Core, Windows, App and Worker test projects derived from `GameOptimizer.slnx`.
- `scripts/check-repo-hygiene.ps1` rejects tracked build output and platform-less build trees.
- `scripts/check-doc-links.ps1` checks Markdown structure, links, anchors and source-backed document facts.
- `scripts/check-agent-text.ps1` inventories agent-facing text, rejects unknown rule files and keeps this file under 4096 bytes.

Canonical commands:

```powershell
dotnet build GameOptimizer.slnx -c Release --nologo -p:Platform=x64 -warnaserror
dotnet test GameOptimizer.slnx -c Release --nologo -p:Platform=x64
pwsh scripts/check-repo-hygiene.ps1
pwsh scripts/check-doc-links.ps1
pwsh scripts/check-agent-text.ps1
```
