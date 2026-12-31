[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Version,
    [string]$RiskPath = (Join-Path $PSScriptRoot '..\docs\development\open-risks.md'),
    [string]$WaiverDirectory = (Join-Path $PSScriptRoot '..\docs\release-waivers'),
    [string]$OutputPath = (Join-Path $PSScriptRoot '..\artifacts\release-notes\release-risk-notes.md'),
    # Fail-safe default is 'unsigned' so a caller that omits signing state never publishes
    # an unsigned build with notes implying a normal signed release.
    [ValidateSet('signed', 'unsigned')]
    [string]$SigningStatus = 'unsigned',
    [switch]$GitHubOutput
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Release version must be X.Y.Z: $Version" }
$riskFullPath = [IO.Path]::GetFullPath($RiskPath)
$waiverFullPath = [IO.Path]::GetFullPath((Join-Path $WaiverDirectory ($Version + '.md')))
$outputFullPath = [IO.Path]::GetFullPath($OutputPath)
if (-not (Test-Path -LiteralPath $riskFullPath -PathType Leaf)) { throw "Open-risk registry not found: $riskFullPath" }

$openRiskIds = [System.Collections.Generic.List[int]]::new()
foreach ($line in [IO.File]::ReadAllLines($riskFullPath)) {
    if ($line -notmatch '^\s*\|') { continue }
    $cells = @($line.Trim().Trim('|').Split('|') | ForEach-Object { $_.Trim() })
    if ($cells.Count -ge 3 -and $cells[0] -match '^\d+$' -and $cells[2] -eq 'S1') {
        $openRiskIds.Add([int]$cells[0])
    }
}
if (@($openRiskIds | Select-Object -Unique).Count -ne $openRiskIds.Count) { throw 'Open-risk registry contains a duplicate S1 risk ID' }

$waivers = @{}
if ($openRiskIds.Count -gt 0) {
    if (-not (Test-Path -LiteralPath $waiverFullPath -PathType Leaf)) {
        throw "Open S1 risk(s) $($openRiskIds -join ', ') require a versioned waiver at $waiverFullPath"
    }

    $waiverText = [IO.File]::ReadAllText($waiverFullPath)
    if ($waiverText -notmatch ('(?m)^# Release risk waivers for ' + [regex]::Escape($Version) + '\s*$')) {
        throw "Waiver file must start with '# Release risk waivers for $Version'"
    }
    $sections = [regex]::Matches($waiverText, '(?m)^## Risk (?<id>\d+)\s*$')
    for ($index = 0; $index -lt $sections.Count; $index++) {
        $section = $sections[$index]
        $sectionId = [int]$section.Groups['id'].Value
        if ($waivers.ContainsKey($sectionId)) { throw "Waiver file repeats risk #$sectionId" }
        $bodyStart = $section.Index + $section.Length
        $bodyEnd = if ($index + 1 -lt $sections.Count) { $sections[$index + 1].Index } else { $waiverText.Length }
        $body = $waiverText.Substring($bodyStart, $bodyEnd - $bodyStart)
        if ($body -notmatch '(?m)^Reason:\s*(?<reason>\S.*)$') { throw "Waiver for risk #$sectionId must include a non-empty Reason line" }
        $waivers[$sectionId] = $matches['reason'].Trim()
    }

    foreach ($riskId in $openRiskIds) {
        if (-not $waivers.ContainsKey($riskId)) { throw "Open S1 risk #$riskId has no reason in $waiverFullPath" }
    }
    foreach ($waivedRiskId in $waivers.Keys) {
        if ($openRiskIds -notcontains [int]$waivedRiskId) { throw "Waiver references risk #$waivedRiskId, which is not an open S1 risk" }
    }
}

$notes = [System.Collections.Generic.List[string]]::new()
if ($openRiskIds.Count -eq 0) {
    $notes.Add("## S1 risk gate for $Version")
    $notes.Add('No open S1 risks were listed in the release risk registry.')
}
else {
    $notes.Add("## S1 risk waivers for $Version")
    $notes.Add('The following open S1 risks are waived for this release. The versioned waiver records the release-specific rationale.')
    foreach ($riskId in $openRiskIds) {
        $notes.Add("### Risk #$riskId")
        $notes.Add('')
        $notes.Add(('Reason: ' + $waivers[$riskId]))
    }
}

if ($SigningStatus -eq 'unsigned') {
    $notes.Add('')
    $notes.Add('## 未签名构建说明（Unsigned prerelease）')
    $notes.Add('')
    $notes.Add('- 本构建未配置 `SIGNING_CERT_PFX` 签名证书，App / Worker / Uninstall.exe / Setup.exe **均未做 Authenticode 签名与 RFC3161 时间戳**。')
    $notes.Add('- 因此本 Release 仅以**预发布（prerelease）**形式提供，仅供人工核对与测试验证，不作为正式稳定版分发。')
    $notes.Add('- **不提供应用内自动更新**：应用内更新源（`GitHubReleaseFeed`）会跳过 prerelease 版本，且应用内“下载并安装”强制校验 Authenticode `Valid` 签名与有效时间戳。旧客户端不会被推送本版本，也不会反复提示一个无法通过签名校验安装的包。')
    $notes.Add('- **手动安装与 SHA-256 校验边界**：如确需手动测试，请先用 `Get-FileHash -Algorithm SHA256 <Setup.exe>` 对照附件 `SHA256SUMS.txt` 核对哈希。SHA-256 只证明下载字节与本次发布清单一致，**不能替代签名提供的来源认证**；未签名安装包可能触发 SmartScreen 警告，请仅在确认 CI 构建来源可信时手动安装。')
}

$outputDirectory = Split-Path -Parent $outputFullPath
if ($outputDirectory -and -not (Test-Path -LiteralPath $outputDirectory -PathType Container)) {
    New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
}
[IO.File]::WriteAllText($outputFullPath, (($notes -join [Environment]::NewLine) + [Environment]::NewLine), [System.Text.UTF8Encoding]::new($false))

if ($GitHubOutput) {
    if ([string]::IsNullOrWhiteSpace($env:GITHUB_OUTPUT)) { throw 'GITHUB_OUTPUT is required when -GitHubOutput is set' }
    $repoRootFull = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path.TrimEnd('\', '/')
    $prefix = $repoRootFull + [IO.Path]::DirectorySeparatorChar
    # Portable relative path: [IO.Path]::GetRelativePath is unavailable on .NET Framework (PS 5.1).
    $relativeOutputPath = if ($outputFullPath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        $outputFullPath.Substring($prefix.Length).Replace('\', '/')
    } else {
        $outputFullPath.Replace('\', '/')
    }
    [IO.File]::AppendAllText($env:GITHUB_OUTPUT, "notes_path=$relativeOutputPath$([Environment]::NewLine)", [System.Text.UTF8Encoding]::new($false))
}

if ($openRiskIds.Count -eq 0) {
    Write-Host 'Release S1 risk gate passed: no open S1 risks.'
}
else {
    Write-Host "Release S1 risk gate passed with waiver(s): $($openRiskIds -join ', ')."
}
if ($SigningStatus -eq 'unsigned') {
    Write-Host 'Signing status: unsigned — release notes carry the unsigned prerelease notice; publish as prerelease (no in-app update offered).'
}
