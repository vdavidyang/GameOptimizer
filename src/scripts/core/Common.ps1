# ---------- JSON 文件原子写入与备份 ----------

# 原子写入 UTF-8(无 BOM) 文本：先写临时文件，再原子替换目标，避免写一半被读到损坏内容。
function Write-TextFileAtomic {
    param(
        [Parameter(Mandatory = $true)] [string] $Path,
        [Parameter(Mandatory = $true)] [string] $Content
    )
    $dir = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $dir)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    $tmp = "$Path.tmp"
    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    [System.IO.File]::WriteAllText($tmp, $Content, $utf8NoBom)
    try {
        # Move-Item -Force 底层走 MoveFileEx(REPLACE_EXISTING)，同卷替换为原子操作；
        # 不用 [IO.File]::Replace（实测部分环境抛"路径的形式不合法"）。
        Move-Item -LiteralPath $tmp -Destination $Path -Force -ErrorAction Stop
    }
    catch {
        Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
        throw
    }
}

# 备份 games.json（解析失败 / 迁移前），返回备份路径；失败仅告警不阻断。
function Backup-GameListFile {
    param(
        [Parameter(Mandatory = $true)] [string] $Path,
        [Parameter(Mandatory = $true)] [ValidateSet('Invalid', 'Legacy')] [string] $Reason
    )
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    try {
        $stamp = Get-Date -Format "yyyyMMdd-HHmmss"
        $bak = "$Path.$Reason-$stamp.bak"
        Copy-Item -LiteralPath $Path -Destination $bak -Force -ErrorAction Stop
        Write-Log -Message "已备份原 games.json 到: $bak（原因: $Reason）" -Level "INFO"
        return $bak
    }
    catch {
        Write-Log -Message "备份 games.json 失败（不影响主流程）: $_" -Level "WARN"
        return $null
    }
}

# ---------- games.json 校验（PS 与 GUI 共享同一规则） ----------

# 校验规则（与 GUI GameListManager 一致）：
#   Name / Process 非空；Cpu ∈ 1..6（IFEO 语义 1=Idle 2=Normal 3=High 4=Realtime 5=BelowNormal 6=AboveNormal）；
#   Io ∈ 0..3（0=VeryLow 1=Low 2=Normal 3=High）。非法项记日志跳过，不阻断其余项。
function Get-ValidGameEntries {
    param($RawEntries)
    $valid = @()
    if ($null -eq $RawEntries) { return ,$valid }
    foreach ($item in @($RawEntries)) {
        if ($null -eq $item) { continue }
        $name = [string]$item.Name
        $proc = [string]$item.Process
        $cpu = $item.Cpu
        $io = $item.Io
        if ([string]::IsNullOrWhiteSpace($name) -or [string]::IsNullOrWhiteSpace($proc)) {
            Write-Log -Message "跳过无效游戏项：缺少 Name 或 Process" -Level "WARN"
            continue
        }
        if ($null -eq $cpu -or $null -eq $io -or $cpu -notin 1..6 -or $io -notin 0..3) {
            Write-Log -Message "跳过游戏项 '$name'：Cpu($cpu)/Io($io) 超出合法范围(1-6 / 0-3)" -Level "WARN"
            continue
        }
        $valid += [PSCustomObject]@{
            Name    = $name
            Process = $proc
            Cpu     = [int]$cpu
            Io      = [int]$io
        }
    }
    return ,$valid
}

function Get-ValidAntiCheatEntries {
    param($RawEntries)
    $valid = @()
    if ($null -eq $RawEntries) { return ,$valid }
    foreach ($item in @($RawEntries)) {
        if ($null -eq $item) { continue }
        $name = [string]$item.Name
        $proc = [string]$item.Process
        $pri = [string]$item.Priority
        if ([string]::IsNullOrWhiteSpace($proc) -or [string]::IsNullOrWhiteSpace($pri)) {
            Write-Log -Message "跳过无效反作弊项：缺少 Process 或 Priority" -Level "WARN"
            continue
        }
        if ($script:PriorityMap.Keys -notcontains $pri) {
            Write-Log -Message "跳过反作弊项 '$proc'：Priority($pri) 非法（应为 Idle/BelowNormal/Normal/AboveNormal/High）" -Level "WARN"
            continue
        }
        $valid += [PSCustomObject]@{
            Name     = $name
            Process  = $proc
            Priority = $pri
        }
    }
    return ,$valid
}

# 判断对象是否含指定属性（兼容 PSCustomObject 与哈希表两种形态）
function Test-JsonObjectHasProperty {
    param($Object, [string]$Name)
    if ($null -eq $Object) { return $false }
    if ($Object -is [System.Collections.IDictionary]) { return $Object.Contains($Name) }
    return ($null -ne $Object.PSObject.Properties[$Name])
}

function Get-JsonObjectProperty {
    param($Object, [string]$Name)
    if ($Object -is [System.Collections.IDictionary]) { return $Object[$Name] }
    return $Object.PSObject.Properties[$Name].Value
}

function Import-GameList {
    <#
    .SYNOPSIS
        从 games.json 加载游戏列表与反作弊配置，失败时回退内置默认列表。
    .DESCRIPTION
        支持两种格式：
          1. 根对象格式（当前）：{ "schemaVersion": 1, "games": [...], "antiCheat": [...] }
          2. 旧混合数组格式：游戏项 + 最后一个含 AntiCheat 键的元素（加载时自动迁移为格式 1，
             迁移保留全部自定义游戏与反作弊项；原文件先备份为 *.legacy-<时间戳>.bak）。
        解析失败时备份原文件为 *.invalid-<时间戳>.bak 并报告错误，不静默覆盖，
        回退 $script:GameListDefault / $script:AntiCheatProcessDefault 保证工具可用。
    #>
    if (-not (Test-Path -Path $script:GameListFile)) {
        # 数据目录来自环境变量（安装/只读场景）时，若模块同目录存在 games.json，
        # 自动复制过来作为首次运行的单一事实来源，避免“环境变量指向空目录却静默
        # 回退默认列表”的隐性不一致（GUI 宿主也会做同样复制，此处为防御性兜底）。
        if ($env:GameOptimizerDataDir -and $script:DataDir -eq $env:GameOptimizerDataDir) {
            # 模块根目录下的 games.json 为发布/仓库中的初始副本（$script:ModuleDir 见 Config.ps1）
            $fallback = Join-Path -Path $script:ModuleDir -ChildPath "games.json"
            if (Test-Path -Path $fallback) {
                try {
                    Copy-Item -Path $fallback -Destination $script:GameListFile -Force -ErrorAction Stop
                    Write-Log -Message "已从模块目录复制 games.json 到数据目录: $($script:GameListFile)" -Level "INFO"
                }
                catch {
                    Write-Log -Message "数据目录 games.json 缺失且复制失败，使用内置默认列表: $_" -Level "WARN"
                    $script:AntiCheatProcessSettings = $script:AntiCheatProcessDefault.Clone()
                    return ,$script:GameListDefault
                }
            }
            else {
                Write-Log -Message "游戏列表配置文件不存在: $($script:GameListFile)，使用内置默认列表" -Level "WARN"
                $script:AntiCheatProcessSettings = $script:AntiCheatProcessDefault.Clone()
                return ,$script:GameListDefault
            }
        }
        else {
            Write-Log -Message "游戏列表配置文件不存在: $($script:GameListFile)，使用内置默认列表" -Level "WARN"
            $script:AntiCheatProcessSettings = $script:AntiCheatProcessDefault.Clone()
            return ,$script:GameListDefault
        }
    }
    try {
        $jsonText = Get-Content -Path $script:GameListFile -Raw -Encoding UTF8 -ErrorAction Stop
        if ([string]::IsNullOrWhiteSpace($jsonText)) { throw "配置文件内容为空" }
        $parsed = $jsonText | ConvertFrom-Json -ErrorAction Stop
        if ($null -eq $parsed) { throw "解析结果为空" }

        # ---- 结构识别：根对象（当前格式）或数组（旧格式）----
        # 注意：ConvertFrom-Json 会把单元素数组展开为标量对象，因此还需识别
        # "旧数组格式的单个元素"形态（仅一个游戏或仅一个 AntiCheat 元素的旧文件）。
        $gamesRaw = @()
        $acRaw = $null
        $isLegacy = $false
        $hasGamesKey = Test-JsonObjectHasProperty -Object $parsed -Name 'games'
        $hasAntiCheatKey = Test-JsonObjectHasProperty -Object $parsed -Name 'antiCheat'
        $hasSchemaKey = Test-JsonObjectHasProperty -Object $parsed -Name 'schemaVersion'
        $isList = $parsed -is [System.Collections.IList]
        $isRootObjectDocument = (-not $isList) -and ($hasGamesKey -or $hasAntiCheatKey -or $hasSchemaKey)
        if ($isList) {
            # 旧混合数组格式：游戏项 + 任意位置的 AntiCheat 元素。
            # 修复：此前仅检查数组首项，AntiCheat 在末尾时被静默忽略（见 P0 基线 §7.2）。
            $isLegacy = $true
            foreach ($el in $parsed) {
                if ($null -eq $el) { continue }
                if (Test-JsonObjectHasProperty -Object $el -Name 'AntiCheat') {
                    $acRaw = Get-JsonObjectProperty -Object $el -Name 'AntiCheat'
                }
                elseif ((Test-JsonObjectHasProperty -Object $el -Name 'Name') -and (Test-JsonObjectHasProperty -Object $el -Name 'Process')) {
                    $gamesRaw += , $el
                }
            }
        }
        elseif ($isRootObjectDocument) {
            $gamesRaw = if ($hasGamesKey) { Get-JsonObjectProperty -Object $parsed -Name 'games' } else { $null }
            $acRaw = if ($hasAntiCheatKey) { Get-JsonObjectProperty -Object $parsed -Name 'antiCheat' } else { $null }
            if (-not $hasSchemaKey) {
                Write-Log -Message "games.json 为根对象但缺少 schemaVersion，按版本 1 处理" -Level "WARN"
            }
        }
        elseif ($parsed -is [System.Management.Automation.PSCustomObject] -or $parsed -is [System.Collections.IDictionary]) {
            # 单元素旧数组被展开的标量形态：按旧格式迁移
            $isLegacy = $true
            if (Test-JsonObjectHasProperty -Object $parsed -Name 'AntiCheat') {
                $acRaw = Get-JsonObjectProperty -Object $parsed -Name 'AntiCheat'
            }
            else {
                $gamesRaw += , $parsed
            }
        }
        else {
            throw "无法识别的 games.json 结构（根既不是对象也不是数组）"
        }

        $games = Get-ValidGameEntries -RawEntries $gamesRaw
        $antiCheatEntries = Get-ValidAntiCheatEntries -RawEntries $acRaw

        if ($games.Count -eq 0 -and $antiCheatEntries.Count -eq 0) {
            throw "解析后无有效配置项"
        }

        # ---- 旧格式迁移：备份原文件后原子写入新格式（尽力而为，失败仅告警不影响本次加载）----
        if ($isLegacy) {
            Backup-GameListFile -Path $script:GameListFile -Reason 'Legacy' | Out-Null
            try {
                $document = [ordered]@{
                    schemaVersion = $script:GameListSchemaVersion
                    games         = @($games)
                    antiCheat     = @($antiCheatEntries)
                }
                # 注意：PS 5.1 管道会把单元素数组展开为单个对象，必须用 -InputObject 保留数组结构
                $migratedJson = ConvertTo-Json -InputObject $document -Depth 6
                Write-TextFileAtomic -Path $script:GameListFile -Content $migratedJson
                Write-Log -Message "已将旧数组格式 games.json 迁移为带 schemaVersion 的根对象格式（保留 $($games.Count) 个游戏 / $($antiCheatEntries.Count) 个反作弊项）" -Level "INFO"
            }
            catch {
                Write-Log -Message "迁移后的 games.json 写入失败（保留原文件，本次仅内存生效）: $_" -Level "WARN"
            }
        }

        if ($games.Count -eq 0) {
            Write-Log -Message "games.json 无有效游戏项，使用内置默认列表（反作弊配置不受影响）" -Level "WARN"
            $result = ,$script:GameListDefault
        }
        else {
            Write-Log -Message "已从 $($script:GameListFile) 加载 $($games.Count) 个游戏" -Level "INFO"
            $result = $games
        }

        # 反作弊进程列表：使用 games.json 的 antiCheat 配置（支持增删新反作弊），
        # 缺失/为空/全部非法时回退内置默认列表。
        if ($antiCheatEntries.Count -eq 0) {
            $script:AntiCheatProcessSettings = $script:AntiCheatProcessDefault.Clone()
            Write-Log -Message "games.json 无有效反作弊配置，使用内置默认反作弊列表" -Level "INFO"
        }
        else {
            $acResult = @{}
            foreach ($entry in $antiCheatEntries) {
                $acResult[$entry.Process] = @{ Priority = $entry.Priority; Name = $entry.Name }
            }
            $script:AntiCheatProcessSettings = $acResult
            Write-Log -Message "已从 games.json 加载 $($acResult.Count) 个反作弊进程" -Level "INFO"
        }

        # 返回数组用一元逗号包裹，避免 PowerShell 在函数边界展开单元素数组
        return ,$result
    }
    catch {
        # 解析失败：备份原文件并报告，不静默覆盖；回退内置默认保证可用
        Backup-GameListFile -Path $script:GameListFile -Reason 'Invalid' | Out-Null
        $script:AntiCheatProcessSettings = $script:AntiCheatProcessDefault.Clone()
        Write-Log -Message "解析游戏列表失败: $($_.Exception.Message)；已备份原文件并使用内置默认列表" -Level "ERROR"
        return ,$script:GameListDefault
    }
}

function Invoke-LogRotation {
    if (-not (Test-Path -Path $script:LogFile)) { return }
    try {
        $size = (Get-Item -Path $script:LogFile -ErrorAction Stop).Length
        if ($size -lt $script:LogMaxBytes) { return }
        for ($i = $script:LogMaxBackups; $i -ge 1; $i--) {
            $src = if ($i -eq 1) { $script:LogFile } else { "$($script:LogFile).$($i - 1)" }
            $dst = "$($script:LogFile).$i"
            if (Test-Path -Path $src) {
                if (Test-Path -Path $dst) { Remove-Item -Path $dst -Force -ErrorAction SilentlyContinue }
                Move-Item -Path $src -Destination $dst -Force -ErrorAction SilentlyContinue
            }
        }
    }
    catch {
        # 轮转失败不应中断主流程
    }
}

function Write-Log {
    param(
        [string]$Message,
        [string]$Level = "INFO"
    )
    $timestamp = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
    $logEntry = "[$timestamp] [$Level] $Message"
    try {
        Invoke-LogRotation
        # 使用无 BOM 的 UTF8 写入，避免 PS5.1 默认 UTF8 带 BOM 影响日志可读性
        $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
        [System.IO.File]::AppendAllText($script:LogFile, $logEntry + [Environment]::NewLine, $utf8NoBom)
    }
    catch {
        # 日志写入失败不应中断主流程
    }
}

function Test-Admin {
    $currentPrincipal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    return $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Initialize-Console {
    param([string]$Title)
    try { [Console]::OutputEncoding = [System.Text.Encoding]::GetEncoding(936) } catch {}
    if ($Title) { $Host.UI.RawUI.WindowTitle = $Title }
}

function Write-Status {
    param(
        [string]$Message,
        [string]$Color = "White",
        [string]$LogLevel = "INFO",
        [switch]$Silent
    )
    Write-Log -Message $Message -Level $LogLevel
    if (-not $Silent) {
        Write-Host $Message -ForegroundColor $Color
    }
}

