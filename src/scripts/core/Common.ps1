function Import-GameList {
    <#
    .SYNOPSIS
        从 games.json 加载游戏列表并校验，失败时回退内置默认列表。
    .DESCRIPTION
        读取与模块同目录的 games.json（外置游戏列表），逐条校验必填字段与
        优先级取值范围；解析失败或无有效项时回退 $script:GameListDefault，
        确保工具在缺文件/坏文件情况下仍可运行。
    #>
    if (-not (Test-Path -Path $script:GameListFile)) {
        # 数据目录来自环境变量（安装/只读场景）时，若模块同目录存在 games.json，
        # 自动复制过来作为首次运行的单一事实来源，避免“环境变量指向空目录却静默
        # 回退默认列表”的隐性不一致（GUI 宿主也会做同样复制，此处为防御性兜底）。
        if ($env:GameOptimizerDataDir -and $script:DataDir -eq $env:GameOptimizerDataDir) {
            $fallback = Join-Path -Path $PSScriptRoot -ChildPath "games.json"
            if (Test-Path -Path $fallback) {
                try {
                    Copy-Item -Path $fallback -Destination $script:GameListFile -Force -ErrorAction Stop
                    Write-Log -Message "已从模块目录复制 games.json 到数据目录: $($script:GameListFile)" -Level "INFO"
                }
                catch {
                    Write-Log -Message "数据目录 games.json 缺失且复制失败，使用内置默认列表: $_" -Level "WARN"
                    return $script:GameListDefault
                }
            }
            else {
                Write-Log -Message "游戏列表配置文件不存在: $($script:GameListFile)，使用内置默认列表" -Level "WARN"
                return $script:GameListDefault
            }
        }
        else {
            Write-Log -Message "游戏列表配置文件不存在: $($script:GameListFile)，使用内置默认列表" -Level "WARN"
            return $script:GameListDefault
        }
    }
    try {
        $jsonText = Get-Content -Path $script:GameListFile -Raw -Encoding UTF8 -ErrorAction Stop
        if ([string]::IsNullOrWhiteSpace($jsonText)) { throw "配置文件内容为空" }
        $items = $jsonText | ConvertFrom-Json -ErrorAction Stop
        if ($null -eq $items) { throw "解析结果为空" }
        if ($items -isnot [System.Collections.IEnumerable] -or $items -is [System.Collections.IDictionary]) {
            $items = @($items)
        }

        $cpuRange = 1..6
        $ioRange  = 0..3
        $result   = @()
        foreach ($item in $items) {
            $name = [string]$item.Name
            $proc = [string]$item.Process
            $cpu  = $item.Cpu
            $io   = $item.Io
            if ([string]::IsNullOrWhiteSpace($name) -or [string]::IsNullOrWhiteSpace($proc)) {
                Write-Log -Message "跳过无效游戏项：缺少 Name 或 Process" -Level "WARN"
                continue
            }
            if ($null -eq $cpu -or $null -eq $io -or $cpu -notin $cpuRange -or $io -notin $ioRange) {
                Write-Log -Message "跳过游戏项 '$name'：Cpu($cpu)/Io($io) 超出合法范围(1-6 / 0-3)" -Level "WARN"
                continue
            }
            $result += [PSCustomObject]@{
                Name    = $name
                Process = $proc
                Cpu     = [int]$cpu
                Io      = [int]$io
            }
        }
        if ($result.Count -eq 0) { throw "解析后无有效游戏项" }
        Write-Log -Message "已从 $($script:GameListFile) 加载 $($result.Count) 个游戏" -Level "INFO"

        # 反作弊进程列表：优先使用 games.json 的 AntiCheat 数组（支持增删新反作弊），
        # 数组缺失/为空/全部非法时回退内置默认列表。
        $ac = $null
        if ($items -is [System.Collections.IDictionary] -and $items.ContainsKey('AntiCheat')) {
            $ac = $items.AntiCheat
        }
        elseif ($items -is [System.Collections.ICollection] -and $items.Count -gt 0 -and $items[0] -is [System.Collections.IDictionary] -and $items[0].ContainsKey('AntiCheat')) {
            $ac = $items[0].AntiCheat
        }
        if ($null -eq $ac) {
            $script:AntiCheatProcessSettings = $script:AntiCheatProcessDefault.Clone()
            Write-Log -Message "games.json 无 AntiCheat 段，使用内置默认反作弊列表" -Level "INFO"
        }
        else {
            $acResult = @{}
            foreach ($entry in $ac) {
                $proc = [string]$entry.Process
                $pri  = [string]$entry.Priority
                if ([string]::IsNullOrWhiteSpace($proc) -or [string]::IsNullOrWhiteSpace($pri)) {
                    Write-Log -Message "跳过无效反作弊项：缺少 Process 或 Priority" -Level "WARN"
                    continue
                }
                if ($script:PriorityMap.Keys -notcontains $pri) {
                    Write-Log -Message "跳过反作弊项 '$proc'：Priority($pri) 非法（应为 Idle/BelowNormal/Normal/AboveNormal/High）" -Level "WARN"
                    continue
                }
                $acResult[$proc] = @{ Priority = $pri; Name = [string]$entry.Name }
            }
            if ($acResult.Count -eq 0) {
                $script:AntiCheatProcessSettings = $script:AntiCheatProcessDefault.Clone()
                Write-Log -Message "games.json 的 AntiCheat 段无有效项，使用内置默认反作弊列表" -Level "WARN"
            }
            else {
                $script:AntiCheatProcessSettings = $acResult
                Write-Log -Message "已从 games.json 加载 $($acResult.Count) 个反作弊进程" -Level "INFO"
            }
        }

        return $result
    }
    catch {
        $script:AntiCheatProcessSettings = $script:AntiCheatProcessDefault.Clone()
        Write-Log -Message "解析游戏列表失败: $($_.Exception.Message)；使用内置默认列表" -Level "ERROR"
        return $script:GameListDefault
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

