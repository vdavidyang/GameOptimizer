# 批次6g：交互式卸载删除数据路径的决定性观察 —— 弹窗出现后自动应答 IDYES（选“是”删除数据），全程记录进程与窗口变化
$ErrorActionPreference = 'Continue'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$evd  = "$repo\temp\vmevidence"
Start-Transcript -Path "$evd\batch6g-observer.log" -Force | Out-Null

$script:failures = 0
function Check([string]$name, [bool]$ok, [string]$detail = '') {
    if (-not $ok) { $script:failures++ }
    $mark = if ($ok) { 'PASS' } else { 'FAIL' }
    Write-Output "[$mark] $name $detail"
}
function Section([string]$t) { Write-Output "`n========== $t ==========" }

Add-Type -Namespace W3 -Name U3 -MemberDefinition @'
[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam);
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
'@

$setup = Get-ChildItem "$repo\dist\GameOptimizer-*-Setup.exe" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$data = "$env:ProgramData\GameOptimizer"
$inst = (Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\GameOptimizer' -ErrorAction SilentlyContinue).InstallDir
if (-not $inst -or -not (Test-Path "$inst\GameOptimizer.App.exe")) {
    foreach ($c in @("$env:ProgramFiles\GameOptimizer", "${env:ProgramFiles(x86)}\GameOptimizer")) {
        if (Test-Path "$c\GameOptimizer.App.exe") { $inst = $c; break }
    }
}

Section '1. 重装 + selfcheck'
$p = Start-Process $setup.FullName -ArgumentList '/S' -Wait -PassThru
Check '重装退出码 0' ($p.ExitCode -eq 0)
# 重装后再定位安装目录：脚本可能在未安装状态下启动（顶部探测先于重装执行，会得到空值）。
$inst = (Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\GameOptimizer' -ErrorAction SilentlyContinue).InstallDir
if (-not $inst -or -not (Test-Path "$inst\GameOptimizer.App.exe")) {
    foreach ($c in @("$env:ProgramFiles\GameOptimizer", "${env:ProgramFiles(x86)}\GameOptimizer")) {
        if (Test-Path "$c\GameOptimizer.App.exe") { $inst = $c; break }
    }
}
Write-Output "重装后安装目录：$inst"
& "$inst\Worker\GameOptimizer.Worker.exe" selfcheck
Start-Sleep -Milliseconds 800
Write-Output "games.json 存在：$(Test-Path "$data\games.json")；logs 存在：$(Test-Path "$data\logs")"

Section '2. 交互卸载 —— 120 秒全程观察（记录所有 Un* 进程与 #32770 窗口变化）'
# 不能带 /S：静默卸载按 /SD IDNO 固化语义直接保留数据（见 GameOptimizer.nsi 中 MB_YESNO /SD IDNO 弹窗段），
# 「删除数据」路径只在交互模式出现对话框时可达 —— 本批次用观察器自动应答 IDYES（VM-03）。
Start-Process "$inst\Uninstall.exe" | Out-Null
$answered = 0
$seen = @{}
$deadline = (Get-Date).AddSeconds(120)
while ((Get-Date) -lt $deadline) {
    if ($answered -gt 0 -and -not (Test-Path "$data\logs")) { break }
    $state = @()
    $unProcs = Get-CimInstance Win32_Process | Where-Object { $_.Name -like 'Un_*' -or $_.Name -eq 'Uninstall.exe' -or ($_.ExecutablePath -and $_.ExecutablePath -like '*~nsu*') }
    foreach ($up in $unProcs) { $state += "PROC pid=$($up.ProcessId) name=$($up.Name) path=$($up.ExecutablePath) cmd=$($up.CommandLine)" }
    $h = [IntPtr]::Zero
    do {
        $h = [W3.U3]::FindWindowEx([IntPtr]::Zero, $h, '#32770', $null)
        if ($h -eq [IntPtr]::Zero) { break }
        $wpid = [uint32]0
        [void][W3.U3]::GetWindowThreadProcessId($h, [ref]$wpid)
        $ownerProc = Get-CimInstance Win32_Process -Filter "ProcessId=$wpid" -ErrorAction SilentlyContinue
        $oname = if ($ownerProc) { $ownerProc.Name } else { '(gone)' }
        $opath = if ($ownerProc) { $ownerProc.ExecutablePath } else { '' }
        $vis = [W3.U3]::IsWindowVisible($h)
        $state += "DLG hwnd=$h pid=$wpid owner=$oname path=$opath visible=$vis"
        $isUn = ($oname -like 'Un_*') -or ($oname -eq 'Uninstall.exe') -or ($opath -like '*~nsu*') -or ($opath -like '*GameOptimizer*')
        if ($isUn -and $vis) {
            [void][W3.U3]::PostMessage($h, 0x0111, [IntPtr]6, [IntPtr]::Zero)  # WM_COMMAND IDYES
            $answered++
            Write-Output ">>> 已向 hwnd=$h（pid=$wpid / $oname）发送 IDYES（第 $answered 次）"
        }
    } while ($true)
    $sig = $state -join "`n"
    if (-not $seen.ContainsKey($sig) -and $sig) { $seen[$sig] = $true; Write-Output "[$(Get-Date -Format 'HH:mm:ss.fff')] 状态变化：`n$sig" }
    Start-Sleep -Milliseconds 500
}
Start-Sleep -Seconds 2
Write-Output "自动应答次数：$answered"

Section '3. 终态验证'
Check '安装目录已删除' (-not (Test-Path $inst))
Check '数据目录整体删除（logs）' (-not (Test-Path "$data\logs"))
Check '数据目录整体删除（目录）' (-not (Test-Path $data))
Write-Output "ProgramData\GameOptimizer 残留："
Get-ChildItem $data -Recurse -ErrorAction SilentlyContinue | Select-Object FullName | Out-String

Section '批次6g 结束'
Write-Output "FAILURES=$script:failures"
Stop-Transcript | Out-Null
exit $script:failures
