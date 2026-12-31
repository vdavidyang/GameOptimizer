# detect-code-changes.ps1
# Classifies the change set of a push / pull_request event as "code changed"
# versus "docs-only" for the quality.yml gate (CI-04): the zero-warning Release
# build only runs when code changed, while the hygiene and docs checks never
# depend on this classification and always run.
#
# "Docs-only" means every changed file is Markdown, lives under docs/, or is the
# LICENSE file. Any other file (source, project files, scripts, workflows,
# global.json, ...) counts as code. This drives only quality.yml's job-level `if:`
# on its build job (a skipped job reports conclusion=skipped, which satisfies
# branch protection); coverage.yml intentionally has NO workflow-level
# paths-ignore so its required check always runs and reports.
#
# Fail-safe direction: the classification must never silently skip the build
# gate. Anything undecidable — manual dispatch, missing / unreachable base or
# before commit, empty diff, unknown event — answers "code changed": an
# unnecessary build costs minutes, a skipped gate costs the zero-warning policy.
# A hard git failure (broken working tree / object database) throws and exits 1
# so the job is red instead of pretending to classify.
#
# Usage (inside GitHub Actions, quality.yml changes job):
#   ./scripts/detect-code-changes.ps1 -EventName "$env:GO_EVENT_NAME" `
#     -BaseRef "$env:GO_BASE_REF" -Before "$env:GO_BEFORE"
# The result is appended to $GITHUB_OUTPUT as `code=true|false` and echoed;
# outside Actions (no GITHUB_OUTPUT) it is only echoed, for local dry runs.
# The repository must be checked out with enough history for the event's diff
# (quality.yml uses fetch-depth: 0).
#
# Exit codes:
#   0  classification produced (see the echoed code=true|false)
#   1  git failed outside the absorbed fail-safe paths (uncaught throw)

[CmdletBinding()]
param(
    # github.event_name: push | pull_request | workflow_dispatch | ...
    [Parameter(Mandatory = $true)][string]$EventName,
    # github.base_ref — the pull request's target branch (empty otherwise).
    [string]$BaseRef,
    # github.event.before — the push's previous head SHA
    # (all-zero on new branches / force-push resets).
    [string]$Before
)

$ErrorActionPreference = 'Stop'
# git emits UTF-8; without this, pwsh decodes native output with the console
# codepage (e.g. GB2312) and non-ASCII paths (docs/使用指南.md) become mojibake
# that could survive the path checks only by accident. Same pattern as
# check-doc-links.ps1.
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$ZeroSha = '0000000000000000000000000000000000000000'

function Get-ChangedFiles {
    # Returns the changed file list (git path form, forward slashes), or $null
    # when the change set cannot be determined (caller fails safe).
    switch ($EventName) {
        'pull_request' {
            # HEAD is the PR's merge commit; the merge-base diff is exactly
            # what the pull request changes, independent of base movement.
            # checkout@v4 with fetch-depth: 0 has all remote branches, so
            # origin/<base_ref> exists; a missing ref stays fail-safe.
            if (-not $BaseRef) { return $null }
            $mergeBase = @((git merge-base "origin/$BaseRef" HEAD))
            if ($LASTEXITCODE -ne 0 -or $mergeBase.Count -eq 0) { return $null }
            $files = @((git -c core.quotepath=off diff --name-only "$($mergeBase[0])" HEAD))
            if ($LASTEXITCODE -ne 0) { throw "git diff failed (exit $LASTEXITCODE); cannot classify the change set." }
            return $files
        }
        'push' {
            if (-not $Before -or $Before -eq $ZeroSha) { return $null } # new branch / force-push reset
            git cat-file -e "$Before^{commit}"
            if ($LASTEXITCODE -ne 0) { return $null } # unreachable before commit
            $files = @((git -c core.quotepath=off diff --name-only $Before HEAD))
            if ($LASTEXITCODE -ne 0) { throw "git diff failed (exit $LASTEXITCODE); cannot classify the change set." }
            return $files
        }
        default {
            # workflow_dispatch and anything unknown: no event diff to consult.
            return $null
        }
    }
}

function Test-DocsOnly([string[]]$Files) {
    if (-not $Files -or $Files.Count -eq 0) { return $false } # empty diff: fail safe
    foreach ($file in $Files) {
        if ($file -match '\.md$') { continue }  # Markdown anywhere (any path segment)
        if ($file -match '^docs/') { continue } # anything under docs/
        if ($file -ieq 'LICENSE') { continue }  # the license file
        return $false
    }
    return $true
}

# $null (undecidable) and an empty list both fold to "code changed" below;
# the pwsh pipeline unrolls them to the same shape on the way out.
$changed = Get-ChangedFiles
$code = -not (Test-DocsOnly $changed)
$result = if ($code) { 'true' } else { 'false' }
$changedInfo = if ($null -eq $changed) { 'undecidable (fail-safe)' } else { "$($changed.Count) file(s)" }
Write-Host "detect-code-changes: event=$EventName changed=$changedInfo -> code=$result"

if ($env:GITHUB_OUTPUT) {
    Add-Content -Path $env:GITHUB_OUTPUT -Value "code=$result"
}
exit 0
