<##
.SYNOPSIS
    Creates and validates the versioned installation manifest used by INS-07 / FEAT-44.

.DESCRIPTION
    The manifest records only files produced by the installer. It is kept outside the
    installation directory by the NSIS entry points, so an uninstall can remove registered
    files while preserving files added by the user. Every operation rejects rooted or escaping
    paths, reparse points, malformed manifests and modified registered files before it writes or
    deletes anything.

    Output is one compact JSON object on stdout. Exit code 0 means the requested operation
    completed; exit code 1 is a rejected manifest or operation.
##>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('New', 'Merge', 'Register', 'Verify', 'Remove', 'Repair')]
    [string] $Action,

    [Parameter(Mandatory = $true)]
    [string] $Root,

    [Parameter(Mandatory = $true)]
    [string] $ManifestPath,

    [string] $SourceManifestPath,
    [string] $AppRoot,
    [string] $WorkerRoot,
    [string] $LauncherPath,
    [string] $ScriptPath,
    [string] $RegisterPath,
    [string] $Component = 'generated',
    [string] $SkipRelativePath,
    [string] $SourceRoot,
    [string] $Version = '1.0.0'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Get-FullPath([string] $Path) {
    if ([string]::IsNullOrWhiteSpace($Path)) { throw 'path is empty' }
    return [IO.Path]::GetFullPath($Path)
}

function Test-ReparsePoint($Item) {
    return (($Item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)
}

function Assert-Root([string] $Path) {
    $full = Get-FullPath $Path
    $item = Get-Item -LiteralPath $full -Force -ErrorAction Stop
    if (-not $item.PSIsContainer) { throw "root directory does not exist: $full" }
    if (Test-ReparsePoint $item) { throw "root directory is a reparse point: $full" }
    return $full.TrimEnd('\')
}

function Assert-NoReparsePoints([string] $RootPath) {
    $root = Assert-Root $RootPath
    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($root)
    while ($pending.Count -gt 0) {
        $current = $pending.Pop()
        $item = Get-Item -LiteralPath $current -Force -ErrorAction Stop
        if (Test-ReparsePoint $item) { throw "reparse point is not allowed: $($item.FullName)" }
        foreach ($child in @(Get-ChildItem -LiteralPath $current -Force -ErrorAction Stop)) {
            if (Test-ReparsePoint $child) { throw "reparse point is not allowed: $($child.FullName)" }
            if ($child.PSIsContainer) { $pending.Push($child.FullName) }
        }
    }
}

function Assert-SafeRelativePath([string] $RelativePath) {
    if ([string]::IsNullOrWhiteSpace($RelativePath) -or [IO.Path]::IsPathRooted($RelativePath)) {
        throw "manifest path is empty or rooted: $RelativePath"
    }

    $normal = $RelativePath.Replace('/', '\')
    if ($normal.Contains(':')) { throw "manifest path contains a drive or ADS separator: $RelativePath" }
    $segments = $normal.Split('\', [StringSplitOptions]::RemoveEmptyEntries)
    if ($segments.Count -eq 0 -or $segments -contains '.' -or $segments -contains '..') {
        throw "manifest path escapes the installation root: $RelativePath"
    }

    return ($segments -join '/')
}

function Get-TargetPath([string] $RootPath, [string] $RelativePath) {
    $root = Assert-Root $RootPath
    $safe = Assert-SafeRelativePath $RelativePath
    $target = Get-FullPath (Join-Path $root ($safe.Replace('/', '\')))
    $rootWithSlash = $root.TrimEnd('\') + '\'
    if (-not $target.StartsWith($rootWithSlash, [StringComparison]::OrdinalIgnoreCase)) {
        throw "manifest path is outside the installation root: $RelativePath"
    }
    return $target
}

function Test-ReparseChain([string] $RootPath, [string] $TargetPath) {
    $root = Get-FullPath $RootPath
    $current = Get-FullPath $TargetPath
    while ($true) {
        $item = Get-Item -LiteralPath $current -Force -ErrorAction SilentlyContinue
        if ($null -ne $item -and (Test-ReparsePoint $item)) {
            throw "reparse point is not allowed: $($item.FullName)"
        }
        if ([StringComparer]::OrdinalIgnoreCase.Equals($current, $root)) { break }
        $parent = [IO.Path]::GetDirectoryName($current)
        if ([string]::IsNullOrEmpty($parent) -or [StringComparer]::OrdinalIgnoreCase.Equals($parent, $current)) { break }
        $current = $parent
    }
}

function Get-RelativePath([string] $Base, [string] $Path) {
    # NSIS invokes this script through Windows PowerShell 5.1 on supported machines.
    # [IO.Path]::GetRelativePath is unavailable there, so calculate the relative
    # path with the portable Path API after checking containment explicitly.
    $baseFull = Get-FullPath $Base
    $baseWithSlash = $baseFull.TrimEnd('\') + '\'
    $pathFull = Get-FullPath $Path
    if (-not $pathFull.StartsWith($baseWithSlash, [StringComparison]::OrdinalIgnoreCase)) {
        throw "path is outside the base directory: $Path"
    }
    $relative = $pathFull.Substring($baseWithSlash.Length).Replace('\', '/')
    return Assert-SafeRelativePath $relative
}

function Get-Hash([string] $Path) {
    $stream = $null
    $algorithm = $null
    try {
        $stream = [IO.File]::OpenRead($Path)
        $algorithm = [Security.Cryptography.SHA256]::Create()
        return ([BitConverter]::ToString($algorithm.ComputeHash($stream))).Replace('-', '').ToLowerInvariant()
    }
    finally {
        if ($null -ne $algorithm) { $algorithm.Dispose() }
        if ($null -ne $stream) { $stream.Dispose() }
    }
}

function New-Entry([string] $BaseRoot, [string] $Path, [string] $EntryComponent, [string] $RelativeOverride = '') {
    $item = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
    if ($item.PSIsContainer) { throw "manifest input is a directory: $Path" }
    Test-ReparseChain $BaseRoot $item.FullName
    $relative = if ($RelativeOverride) { Assert-SafeRelativePath $RelativeOverride } else { Get-RelativePath $BaseRoot $item.FullName }
    return [pscustomobject]@{
        relativePath = $relative
        sizeBytes = [int64]$item.Length
        sha256 = Get-Hash $item.FullName
        component = $EntryComponent
    }
}

function Read-Manifest([string] $Path) {
    $full = Get-FullPath $Path
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { throw "manifest does not exist: $full" }
    Test-ReparseChain ([IO.Path]::GetPathRoot($full)) $full

    try {
        $raw = Get-Content -LiteralPath $full -Raw -Encoding UTF8 -ErrorAction Stop
        $manifest = $raw | ConvertFrom-Json -ErrorAction Stop
    }
    catch { throw "manifest JSON is invalid: $($_.Exception.Message)" }

    if ($null -eq $manifest -or [int]$manifest.schemaVersion -ne 1 -or $null -eq $manifest.files) {
        throw 'manifest schemaVersion or files is invalid'
    }

    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $entries = [Collections.Generic.List[object]]::new()
    foreach ($entry in @($manifest.files)) {
        if ($null -eq $entry -or $null -eq $entry.relativePath -or $null -eq $entry.sizeBytes -or $null -eq $entry.sha256) {
            throw 'manifest entry is incomplete'
        }
        $relative = Assert-SafeRelativePath ([string]$entry.relativePath)
        if (-not $seen.Add($relative)) { throw "manifest contains duplicate path: $relative" }
        $size = [int64]$entry.sizeBytes
        if ($size -lt 0) { throw "manifest size is negative: $relative" }
        $hash = [string]$entry.sha256
        if ($hash -notmatch '^[0-9a-fA-F]{64}$') { throw "manifest hash is invalid: $relative" }
        $componentValue = if ($null -eq $entry.component -or [string]::IsNullOrWhiteSpace([string]$entry.component)) { 'unknown' } else { [string]$entry.component }
        $entries.Add([pscustomobject]@{
            relativePath = $relative
            sizeBytes = $size
            sha256 = $hash.ToLowerInvariant()
            component = $componentValue
        })
    }

    return [pscustomobject]@{
        schemaVersion = 1
        version = if ($null -eq $manifest.version) { 'unknown' } else { [string]$manifest.version }
        generatedAt = if ($null -eq $manifest.generatedAt) { '' } else { [string]$manifest.generatedAt }
        files = @($entries | Sort-Object relativePath)
    }
}

function Write-Manifest([string] $Path, $Manifest) {
    $full = Get-FullPath $Path
    $directory = [IO.Path]::GetDirectoryName($full)
    if ([string]::IsNullOrEmpty($directory)) { throw "manifest directory is invalid: $Path" }
    if (-not (Test-Path -LiteralPath $directory -PathType Container)) { New-Item -ItemType Directory -Force -Path $directory | Out-Null }
    Test-ReparseChain ([IO.Path]::GetPathRoot($directory)) $directory
    $temp = "$full.$PID.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        $json = $Manifest | ConvertTo-Json -Depth 8 -Compress
        [IO.File]::WriteAllText($temp, $json, [Text.UTF8Encoding]::new($false))
        Move-Item -LiteralPath $temp -Destination $full -Force -ErrorAction Stop
    }
    finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue }
    }
}

function Add-Entry([Collections.Generic.List[object]] $Entries, [Collections.Generic.HashSet[string]] $Seen, $Entry) {
    if (-not $Seen.Add($Entry.relativePath)) { throw "manifest contains duplicate path: $($Entry.relativePath)" }
    $Entries.Add($Entry)
}

function New-Manifest {
    $root = Assert-Root $Root
    Assert-NoReparsePoints $root
    $entries = [Collections.Generic.List[object]]::new()
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)

    if ($AppRoot) {
        $source = Assert-Root $AppRoot
        Assert-NoReparsePoints $source
        foreach ($file in @(Get-ChildItem -LiteralPath $source -File -Recurse -Force -ErrorAction Stop)) {
            Add-Entry $entries $seen (New-Entry $source $file.FullName 'app')
        }
    }
    if ($WorkerRoot) {
        $source = Assert-Root $WorkerRoot
        Assert-NoReparsePoints $source
        foreach ($file in @(Get-ChildItem -LiteralPath $source -File -Recurse -Force -ErrorAction Stop)) {
            $relative = "Worker/$(Get-RelativePath $source $file.FullName)"
            Add-Entry $entries $seen (New-Entry $source $file.FullName 'worker' $relative)
        }
    }
    foreach ($pair in @(@{ Path = $LauncherPath; Component = 'uninstaller' }, @{ Path = $ScriptPath; Component = 'installer' })) {
        if ($pair.Path) {
            $file = Get-Item -LiteralPath $pair.Path -Force -ErrorAction Stop
            if ($file.PSIsContainer) { throw "manifest input is a directory: $($pair.Path)" }
            Test-ReparseChain ([IO.Path]::GetPathRoot((Get-FullPath $pair.Path))) $file.FullName
            Add-Entry $entries $seen (New-Entry ([IO.Path]::GetDirectoryName($file.FullName)) $file.FullName $pair.Component $file.Name)
        }
    }

    $manifest = [pscustomobject]@{
        schemaVersion = 1
        version = $Version
        generatedAt = [DateTimeOffset]::UtcNow.ToString('O')
        files = @($entries | Sort-Object relativePath)
    }
    Write-Manifest $ManifestPath $manifest
    return [pscustomobject]@{ action = 'new'; passed = $true; schemaVersion = 1; version = $Version; fileCount = $entries.Count; manifest = (Get-FullPath $ManifestPath) }
}

function Merge-Manifests {
    if (-not $SourceManifestPath) { throw 'merge requires SourceManifestPath' }
    $source = Read-Manifest $SourceManifestPath
    $root = Assert-Root $Root
    Assert-NoReparsePoints $root
    foreach ($entry in @($source.files)) {
        $target = Get-TargetPath $root $entry.relativePath
        if (-not (Test-Path -LiteralPath $target -PathType Leaf)) { throw "installed file is missing: $($entry.relativePath)" }
        Test-ReparseChain $root $target
        $item = Get-Item -LiteralPath $target -Force -ErrorAction Stop
        if ([int64]$item.Length -ne [int64]$entry.sizeBytes -or (Get-Hash $target) -ne $entry.sha256) {
            throw "installed file does not match the build manifest: $($entry.relativePath)"
        }
    }
    $existing = if (Test-Path -LiteralPath $ManifestPath -PathType Leaf) { Read-Manifest $ManifestPath } else { $null }
    $oldPaths = if ($null -eq $existing) { @() } else { @($existing.files | ForEach-Object relativePath) }
    $byPath = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::OrdinalIgnoreCase)
    if ($null -ne $existing) { foreach ($entry in @($existing.files)) { $byPath[$entry.relativePath] = $entry } }
    foreach ($entry in @($source.files)) { $byPath[$entry.relativePath] = $entry }
    $merged = [pscustomobject]@{
        schemaVersion = 1
        version = $source.version
        generatedAt = [DateTimeOffset]::UtcNow.ToString('O')
        files = @($byPath.Values | Sort-Object relativePath)
    }
    Write-Manifest $ManifestPath $merged
    return [pscustomobject]@{ action = 'merge'; passed = $true; version = $merged.version; fileCount = $merged.files.Count; replaced = @($source.files | Where-Object { $_.relativePath -in $oldPaths }).Count; manifest = (Get-FullPath $ManifestPath) }
}

function Register-ManifestFile {
    $root = Assert-Root $Root
    $manifest = Read-Manifest $ManifestPath
    if (-not $RegisterPath) { throw 'register requires RegisterPath' }
    $file = Get-Item -LiteralPath $RegisterPath -Force -ErrorAction Stop
    if ($file.PSIsContainer) { throw "registered path is a directory: $RegisterPath" }
    $relative = Get-RelativePath $root $file.FullName
    $target = Get-TargetPath $root $relative
    if (-not [StringComparer]::OrdinalIgnoreCase.Equals((Get-FullPath $target), (Get-FullPath $file.FullName))) { throw "registered path is outside the installation root: $RegisterPath" }
    Test-ReparseChain $root $file.FullName
    $entries = [Collections.Generic.List[object]]::new()
    foreach ($entry in @($manifest.files | Where-Object { $_.relativePath -ne $relative })) { $entries.Add($entry) }
    $entries.Add([pscustomobject]@{ relativePath = $relative; sizeBytes = [int64]$file.Length; sha256 = Get-Hash $file.FullName; component = $Component })
    $manifest.files = @($entries | Sort-Object relativePath)
    Write-Manifest $ManifestPath $manifest
    return [pscustomobject]@{ action = 'register'; passed = $true; relativePath = $relative; manifest = (Get-FullPath $ManifestPath) }
}

function Get-ManifestInspection {
    $root = Assert-Root $Root
    Assert-NoReparsePoints $root
    $manifest = Read-Manifest $ManifestPath
    $missing = [Collections.Generic.List[string]]::new()
    $mismatch = [Collections.Generic.List[string]]::new()
    foreach ($entry in @($manifest.files)) {
        $target = Get-TargetPath $root $entry.relativePath
        if (-not (Test-Path -LiteralPath $target)) { $missing.Add($entry.relativePath); continue }
        if (-not (Test-Path -LiteralPath $target -PathType Leaf)) { $mismatch.Add($entry.relativePath); continue }
        Test-ReparseChain $root $target
        $item = Get-Item -LiteralPath $target -Force -ErrorAction Stop
        if ([int64]$item.Length -ne [int64]$entry.sizeBytes -or (Get-Hash $target) -ne $entry.sha256) { $mismatch.Add($entry.relativePath) }
    }
    $registered = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in @($manifest.files)) { [void]$registered.Add($entry.relativePath) }
    $ownedDirectories = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in @($manifest.files)) {
        $directory = [IO.Path]::GetDirectoryName($entry.relativePath.Replace('/', '\'))
        while (-not [string]::IsNullOrEmpty($directory) -and $directory -ne '.') {
            [void]$ownedDirectories.Add($directory.Replace('\', '/'))
            $directory = [IO.Path]::GetDirectoryName($directory)
        }
    }
    $foreign = [Collections.Generic.List[string]]::new()
    foreach ($item in @(Get-ChildItem -LiteralPath $root -Recurse -Force -ErrorAction Stop)) {
        $relative = Get-RelativePath $root $item.FullName
        if ($item.PSIsContainer) {
            if (-not $ownedDirectories.Contains($relative)) { $foreign.Add($relative) }
        } elseif (-not $registered.Contains($relative)) {
            $foreign.Add($relative)
        }
    }
    return [pscustomobject]@{ Manifest = $manifest; Missing = @($missing); Mismatch = @($mismatch); Foreign = @($foreign) }
}

function Verify-Manifest {
    $inspection = Get-ManifestInspection
    return [pscustomobject]@{
        action = 'verify'; passed = ($inspection.Missing.Count -eq 0 -and $inspection.Mismatch.Count -eq 0)
        fileCount = @($inspection.Manifest.files).Count
        missing = $inspection.Missing; mismatched = $inspection.Mismatch; foreign = $inspection.Foreign
    }
}

function Assert-FileNotLocked([string] $Path) {
    $stream = $null
    try { $stream = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None) }
    catch { throw "registered file is occupied: $Path" }
    finally { if ($null -ne $stream) { $stream.Dispose() } }
}

function Remove-ManifestFiles {
    $inspection = Get-ManifestInspection
    if ($inspection.Missing.Count -gt 0) { throw 'registered files are missing; run verify/repair before uninstall' }
    if ($inspection.Mismatch.Count -gt 0) { throw 'modified registered files require verify/repair before uninstall' }
    $root = Assert-Root $Root
    if (Test-Path -LiteralPath $ManifestPath -PathType Leaf) { Assert-FileNotLocked (Get-FullPath $ManifestPath) }
    $skip = if ($SkipRelativePath) { Assert-SafeRelativePath $SkipRelativePath } else { '' }
    $toRemove = [Collections.Generic.List[object]]::new()
    foreach ($entry in @($inspection.Manifest.files)) {
        if ($entry.relativePath -eq $skip) { continue }
        $target = Get-TargetPath $root $entry.relativePath
        if (Test-Path -LiteralPath $target -PathType Leaf) {
            Assert-FileNotLocked $target
            $toRemove.Add([pscustomobject]@{ Entry = $entry; Target = $target })
        }
    }
    # Only prune directories that contained a registered file removed above. A foreign
    # empty directory is still user content and must remain visible after uninstall.
    $prunableDirectories = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($item in $toRemove) {
        $directory = [IO.Path]::GetDirectoryName($item.Target)
        while (-not [string]::IsNullOrEmpty($directory) -and
            -not [StringComparer]::OrdinalIgnoreCase.Equals($directory, $root)) {
            [void]$prunableDirectories.Add($directory)
            $parent = [IO.Path]::GetDirectoryName($directory)
            if ([string]::IsNullOrEmpty($parent) -or [StringComparer]::OrdinalIgnoreCase.Equals($parent, $directory)) { break }
            $directory = $parent
        }
    }
    $removed = [Collections.Generic.List[string]]::new()
    foreach ($item in $toRemove) {
        Remove-Item -LiteralPath $item.Target -Force -ErrorAction Stop
        $removed.Add($item.Entry.relativePath)
    }
    foreach ($directory in @(Get-ChildItem -LiteralPath $root -Directory -Recurse -Force -ErrorAction Stop | Sort-Object { $_.FullName.Length } -Descending)) {
        if (-not $prunableDirectories.Contains($directory.FullName)) { continue }
        if ((@(Get-ChildItem -LiteralPath $directory.FullName -Force -ErrorAction Stop)).Count -eq 0) {
            Remove-Item -LiteralPath $directory.FullName -Force -ErrorAction Stop
        }
    }
    if (Test-Path -LiteralPath $ManifestPath -PathType Leaf) { Remove-Item -LiteralPath (Get-FullPath $ManifestPath) -Force -ErrorAction Stop }
    return [pscustomobject]@{ action = 'remove'; passed = $true; removed = @($removed); missing = @($inspection.Missing); skipped = if ($skip) { @($skip) } else { @() }; foreign = @($inspection.Foreign) }
}

function Assert-TargetPathIsFile([string] $Path) {
    if (Test-Path -LiteralPath $Path -PathType Container) { throw "repair target is a directory: $Path" }
}

function Copy-RepairFile([string] $SourcePath, [string] $TargetPath) {
    $parent = [IO.Path]::GetDirectoryName($TargetPath)
    New-Item -ItemType Directory -Force -Path $parent | Out-Null
    Test-ReparseChain ([IO.Path]::GetPathRoot($parent)) $parent
    $temp = "$TargetPath.$PID.$([guid]::NewGuid().ToString('N')).repair.tmp"
    try {
        Copy-Item -LiteralPath $SourcePath -Destination $temp -Force -ErrorAction Stop
        Move-Item -LiteralPath $temp -Destination $TargetPath -Force -ErrorAction Stop
    }
    finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue }
    }
}

function Repair-ManifestFiles {
    if (-not $SourceRoot) { throw 'repair requires SourceRoot with the release layout' }
    $inspection = Get-ManifestInspection
    $source = Assert-Root $SourceRoot
    Assert-NoReparsePoints $source
    $root = Assert-Root $Root
    $repairEntries = @($inspection.Manifest.files | Where-Object { $_.relativePath -in @($inspection.Missing + $inspection.Mismatch) })
    $sourcePaths = [Collections.Generic.List[object]]::new()
    foreach ($entry in $repairEntries) {
        $sourcePath = Get-TargetPath $source $entry.relativePath
        if (-not (Test-Path -LiteralPath $sourcePath -PathType Leaf)) { throw "repair source is missing: $($entry.relativePath)" }
        Test-ReparseChain $source $sourcePath
        $sourceItem = Get-Item -LiteralPath $sourcePath -Force -ErrorAction Stop
        if ([int64]$sourceItem.Length -ne [int64]$entry.sizeBytes -or (Get-Hash $sourcePath) -ne $entry.sha256) { throw "repair source hash does not match manifest: $($entry.relativePath)" }
        $target = Get-TargetPath $root $entry.relativePath
        Assert-TargetPathIsFile $target
        if (Test-Path -LiteralPath $target -PathType Leaf) { Assert-FileNotLocked $target }
        $sourcePaths.Add([pscustomobject]@{ Entry = $entry; Source = $sourcePath; Target = $target })
    }
    $repaired = [Collections.Generic.List[string]]::new()
    foreach ($item in $sourcePaths) {
        Copy-RepairFile $item.Source $item.Target
        $repaired.Add($item.Entry.relativePath)
    }
    $after = Get-ManifestInspection
    if ($after.Missing.Count -gt 0 -or $after.Mismatch.Count -gt 0) { throw 'repair completed but registered files still do not match the manifest' }
    return [pscustomobject]@{ action = 'repair'; passed = $true; repaired = @($repaired); foreign = $after.Foreign }
}

function Get-OperationOutcomeStatus($Result) {
    if ($Result.passed -ne $true) { return 'Failed' }

    switch ($Result.action) {
        'repair' {
            if (@($Result.repaired).Count -eq 0) { return 'Skipped' }
            if (@($Result.foreign).Count -gt 0) { return 'Degraded' }
        }
        'remove' {
            if (@($Result.removed).Count -eq 0 -and @($Result.missing).Count -eq 0) { return 'Skipped' }
            if (@($Result.foreign).Count -gt 0) { return 'Degraded' }
        }
    }

    return 'Succeeded'
}

try {
    $result = switch ($Action) {
        'New' { New-Manifest }
        'Merge' { Merge-Manifests }
        'Register' { Register-ManifestFile }
        'Verify' { Verify-Manifest }
        'Remove' { Remove-ManifestFiles }
        'Repair' { Repair-ManifestFiles }
    }
    $result | Add-Member -NotePropertyName outcomeStatus -NotePropertyValue (Get-OperationOutcomeStatus $result)
    $result | ConvertTo-Json -Depth 8 -Compress
    if ($Action -eq 'Verify' -and -not $result.passed) { exit 1 }
    exit 0
}
catch {
    $outcomeStatus = if ($_.Exception -is [UnauthorizedAccessException] -or $_.Exception -is [IO.IOException]) { 'Unavailable' } else { 'Failed' }
    [pscustomobject]@{ action = $Action.ToLowerInvariant(); passed = $false; outcomeStatus = $outcomeStatus; error = $_.Exception.Message } | ConvertTo-Json -Compress
    exit 1
}
