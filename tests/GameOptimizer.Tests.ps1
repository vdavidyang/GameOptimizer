<#
    GameOptimizer 单元测试（Pester 5/6 兼容）
    运行：powershell -NoProfile -Command "Invoke-Pester -Path tests"
    注：这些测试只覆盖“纯函数 / 配置派生逻辑”，不依赖管理员权限，也不触碰 WMI/注册表。
#>

# 顶层导入：Pester 6 在发现(Discovery)阶段就会执行 InModuleScope，
# 必须在 Describe 之前加载模块，否则报 “No modules named ... are currently loaded”。
$modulePath = Resolve-Path (Join-Path $PSScriptRoot '..\src\scripts\GameOptimizer.Core.psm1')
Import-Module $modulePath -Force

Describe 'GameOptimizer.Core 模块' {
    # 模块清理统一放在本文件最后一个 Describe 的 AfterAll（避免中途 Remove-Module 影响后续 Describe）

    It 'New-WmiProcessCreationQuery：反作弊 WQL 包含配置中的所有进程名（避免硬编码漂移）' {
        InModuleScope GameOptimizer.Core {
            $query = New-WmiProcessCreationQuery -ProcessNames ($script:AntiCheatProcessSettings.Keys | ForEach-Object { $_ + '.exe' })
            foreach ($name in $script:AntiCheatProcessSettings.Keys) {
                $query | Should -BeLike "*$($name).exe*"
            }
            $query | Should -BeLike '*__InstanceCreationEvent*'
        }
    }

    It 'New-WmiProcessCreationQuery：游戏 WQL 包含 GameList 中所有进程名' {
        InModuleScope GameOptimizer.Core {
            $query = New-WmiProcessCreationQuery -ProcessNames $script:GameList.Process
            foreach ($p in $script:GameList.Process) {
                $query | Should -BeLike "*$p*"
            }
        }
    }

    It 'New-WmiProcessCreationQuery：多进程用 OR 连接且被 AND (...) 包裹' {
        InModuleScope GameOptimizer.Core {
            $query = New-WmiProcessCreationQuery -ProcessNames @('a.exe', 'b.exe')
            $query | Should -BeLike "*AND (TargetInstance.Name = 'a.exe' OR TargetInstance.Name = 'b.exe')*"
        }
    }

    It 'Find-GamePowerPlanGuid：未找到时返回 $null 而非假定 GUID' {
        InModuleScope GameOptimizer.Core {
            Mock powercfg { return @() }
            Find-GamePowerPlanGuid | Should -BeNullOrEmpty
        }
    }

    It 'Test-LoLCrossFolder：不存在的路径返回 $null' {
        InModuleScope GameOptimizer.Core {
            Test-LoLCrossFolder -Path "C:\NonExistentPath_xxx_$(Get-Random)" | Should -BeNullOrEmpty
        }
    }

    It 'Get-DisplayWidth：中文按 2 宽度计算' {
        InModuleScope GameOptimizer.Core {
            Get-DisplayWidth -Text '中文' | Should -Be 4
        }
    }

    It 'Get-DisplayWidth：ASCII 按 1 宽度计算' {
        InModuleScope GameOptimizer.Core {
            Get-DisplayWidth -Text 'ab' | Should -Be 2
        }
    }

    It 'Get-DisplayWidth：中英文混合宽度相加' {
        InModuleScope GameOptimizer.Core {
            Get-DisplayWidth -Text 'a中' | Should -Be 3
        }
    }

    It 'GameList：模块加载后从 games.json 加载到 12 个游戏' {
        InModuleScope GameOptimizer.Core {
            $script:GameList | Should -Not -BeNullOrEmpty
            $script:GameList.Count | Should -Be 12
        }
    }

    It 'GameList：每个游戏含必填字段且优先级在合法范围' {
        InModuleScope GameOptimizer.Core {
            foreach ($g in $script:GameList) {
                $g.Name    | Should -Not -BeNullOrEmpty
                $g.Process | Should -Not -BeNullOrEmpty
                $g.Cpu     | Should -BeGreaterOrEqual 1
                $g.Cpu     | Should -BeLessOrEqual 6
                $g.Io      | Should -BeGreaterOrEqual 0
                $g.Io      | Should -BeLessOrEqual 3
            }
        }
    }

    It 'GameList：games.json 缺失时回退内置默认列表（仍 12 个）' {
        InModuleScope GameOptimizer.Core {
            $orig = $script:GameListFile
            try {
                $script:GameListFile = Join-Path $PSScriptRoot 'nonexistent_games.json'
                $fallback = Import-GameList
                $fallback.Count | Should -Be 12
            }
            finally {
                $script:GameListFile = $orig
            }
        }
    }

    It 'AntiCheat：模块加载后从 games.json 的 AntiCheat 段加载到反作弊进程' {
        InModuleScope GameOptimizer.Core {
            $script:AntiCheatProcessSettings | Should -Not -BeNullOrEmpty
            $script:AntiCheatProcessSettings.Keys | Should -Contain 'SGuard'
            $script:AntiCheatProcessSettings.Keys | Should -Contain 'SGuard64'
            $script:AntiCheatProcessSettings.Keys | Should -Contain 'SGuardSvc64'
            $script:AntiCheatProcessSettings['SGuard'].Priority | Should -Be 'Idle'
        }
    }

    It 'AntiCheat：games.json 缺失 / 无 AntiCheat 段时回退内置默认列表' {
        InModuleScope GameOptimizer.Core {
            $orig = $script:GameListFile
            $acOrig = $script:AntiCheatProcessSettings
            try {
                $script:GameListFile = Join-Path $PSScriptRoot 'nonexistent_games.json'
                Import-GameList | Out-Null
                $script:AntiCheatProcessSettings.Keys | Should -Contain 'SGuard'
                $script:AntiCheatProcessSettings.Count | Should -Be 3
            }
            finally {
                $script:GameListFile = $orig
                $script:AntiCheatProcessSettings = $acOrig
            }
        }
    }

    It 'Test-WmiSubscriptionExists：函数为可用命令' {
        InModuleScope GameOptimizer.Core {
            Get-Command Test-WmiSubscriptionExists -ErrorAction SilentlyContinue | Should -Not -BeNullOrEmpty
        }
    }

    It 'Invoke-LogRotation：函数为可用命令（日志轮转支持）' {
        InModuleScope GameOptimizer.Core {
            Get-Command Invoke-LogRotation -ErrorAction SilentlyContinue | Should -Not -BeNullOrEmpty
        }
    }

    It 'Optimize-RunningProcess：未找到目标进程时返回 $false（不优化）' {
        InModuleScope GameOptimizer.Core {
            Mock Get-Process { throw [Microsoft.PowerShell.Commands.ProcessCommandException]::new() }
            $result = Optimize-RunningProcess -Silent
            $result | Should -BeFalse
        }
    }
}

Describe 'P1 数据格式与安全边界' {
    AfterAll {
        Remove-Module GameOptimizer.Core -Force -ErrorAction SilentlyContinue
    }

    It '迁移：旧数组格式（AntiCheat 在末尾）加载后保留自定义游戏与反作弊配置，并写入新格式' {
        InModuleScope GameOptimizer.Core {
            $dir = Join-Path ([System.IO.Path]::GetTempPath()) ("go-p1-" + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
            $file = Join-Path $dir 'games.json'
            try {
                $legacy = @'
[
  { "Name": "我的游戏", "Process": "mygame.exe", "Cpu": 2, "Io": 1 },
  { "AntiCheat": [ { "Name": "自定义AC", "Process": "CustomAC", "Priority": "BelowNormal" } ] }
]
'@
                [System.IO.File]::WriteAllText($file, $legacy, [System.Text.UTF8Encoding]::new($false))
                $orig = $script:GameListFile
                try {
                    $script:GameListFile = $file
                    $games = Import-GameList
                    $games.Count | Should -Be 1
                    $games[0].Name | Should -Be '我的游戏'
                    $games[0].Cpu | Should -Be 2
                    $games[0].Io | Should -Be 1
                    $script:AntiCheatProcessSettings['CustomAC'].Priority | Should -Be 'BelowNormal'

                    # 迁移后的文件为新根对象格式（schemaVersion + games + antiCheat）
                    $obj = Get-Content $file -Raw -Encoding UTF8 | ConvertFrom-Json
                    $obj.schemaVersion | Should -Be 1
                    @($obj.games).Count | Should -Be 1
                    @($obj.games)[0].Process | Should -Be 'mygame.exe'
                    @($obj.antiCheat).Count | Should -Be 1
                    @($obj.antiCheat)[0].Process | Should -Be 'CustomAC'

                    # 原文件已备份
                    @(Get-ChildItem $dir -Filter 'games.json.Legacy-*.bak').Count | Should -Be 1
                }
                finally {
                    $script:GameListFile = $orig
                }
            }
            finally {
                Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    }

    It '迁移：单元素旧数组迁移后 games 仍为数组（不被 ConvertTo-Json 展开为对象）' {
        InModuleScope GameOptimizer.Core {
            $dir = Join-Path ([System.IO.Path]::GetTempPath()) ("go-p1-" + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
            $file = Join-Path $dir 'games.json'
            try {
                $legacy = @'
[
  { "Name": "唯一游戏", "Process": "only.exe", "Cpu": 3, "Io": 2 }
]
'@
                [System.IO.File]::WriteAllText($file, $legacy, [System.Text.UTF8Encoding]::new($false))
                $orig = $script:GameListFile
                try {
                    $script:GameListFile = $file
                    $games = Import-GameList
                    @($games).Count | Should -Be 1
                    $obj = Get-Content $file -Raw -Encoding UTF8 | ConvertFrom-Json
                    $obj.schemaVersion | Should -Be 1
                    @($obj.games).Count | Should -Be 1
                }
                finally {
                    $script:GameListFile = $orig
                }
            }
            finally {
                Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    }

    It '迁移：解析失败时备份原文件、不覆盖原内容并回退内置默认列表' {
        InModuleScope GameOptimizer.Core {
            $dir = Join-Path ([System.IO.Path]::GetTempPath()) ("go-p1-" + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
            $file = Join-Path $dir 'games.json'
            try {
                [System.IO.File]::WriteAllText($file, '{ broken json!!!', [System.Text.UTF8Encoding]::new($false))
                $orig = $script:GameListFile
                try {
                    $script:GameListFile = $file
                    $games = Import-GameList
                    @($games).Count | Should -Be 12
                    $script:AntiCheatProcessSettings.Keys | Should -Contain 'SGuard'
                    # 原文件内容原样保留（不静默覆盖）
                    (Get-Content $file -Raw -Encoding UTF8) | Should -Be '{ broken json!!!'
                    @(Get-ChildItem $dir -Filter 'games.json.Invalid-*.bak').Count | Should -Be 1
                }
                finally {
                    $script:GameListFile = $orig
                }
            }
            finally {
                Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    }

    It '新格式：根对象加载游戏与自定义反作弊，且不产生迁移备份' {
        InModuleScope GameOptimizer.Core {
            $dir = Join-Path ([System.IO.Path]::GetTempPath()) ("go-p1-" + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
            $file = Join-Path $dir 'games.json'
            try {
                $content = @'
{
  "schemaVersion": 1,
  "games": [ { "Name": "G1", "Process": "g1.exe", "Cpu": 4, "Io": 0 } ],
  "antiCheat": [ { "Name": "AC1", "Process": "ac1", "Priority": "High" } ]
}
'@
                [System.IO.File]::WriteAllText($file, $content, [System.Text.UTF8Encoding]::new($false))
                $orig = $script:GameListFile
                try {
                    $script:GameListFile = $file
                    $games = Import-GameList
                    @($games).Count | Should -Be 1
                    $games[0].Cpu | Should -Be 4
                    $games[0].Io | Should -Be 0
                    $script:AntiCheatProcessSettings['ac1'].Priority | Should -Be 'High'
                    @(Get-ChildItem $dir -Filter '*.bak').Count | Should -Be 0
                }
                finally {
                    $script:GameListFile = $orig
                }
            }
            finally {
                Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    }

    It '新格式：根对象缺少 schemaVersion 时按版本 1 接受（警告日志，不回退）' {
        InModuleScope GameOptimizer.Core {
            $dir = Join-Path ([System.IO.Path]::GetTempPath()) ("go-p1-" + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
            $file = Join-Path $dir 'games.json'
            try {
                $content = '{"games": [ { "Name": "G1", "Process": "g1.exe", "Cpu": 3, "Io": 3 } ]}'
                [System.IO.File]::WriteAllText($file, $content, [System.Text.UTF8Encoding]::new($false))
                $orig = $script:GameListFile
                try {
                    $script:GameListFile = $file
                    $games = Import-GameList
                    @($games).Count | Should -Be 1
                }
                finally {
                    $script:GameListFile = $orig
                }
            }
            finally {
                Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    }

    It '优先级映射：Cpu 1..6 与 Windows IFEO CpuPriorityClass 语义严格一致' {
        InModuleScope GameOptimizer.Core {
            $script:CpuPriorityNames[1] | Should -Be 'Idle'
            $script:CpuPriorityNames[2] | Should -Be 'Normal'
            $script:CpuPriorityNames[3] | Should -Be 'High'
            $script:CpuPriorityNames[4] | Should -Be 'Realtime'
            $script:CpuPriorityNames[5] | Should -Be 'BelowNormal'
            $script:CpuPriorityNames[6] | Should -Be 'AboveNormal'
        }
    }

    It '优先级映射：Io 0..3 与 Windows IoPriority 语义严格一致' {
        InModuleScope GameOptimizer.Core {
            $script:IoPriorityNames[0] | Should -Be 'VeryLow'
            $script:IoPriorityNames[1] | Should -Be 'Low'
            $script:IoPriorityNames[2] | Should -Be 'Normal'
            $script:IoPriorityNames[3] | Should -Be 'High'
        }
    }

    It '优先级映射：反作弊优先级名可映射到 .NET ProcessPriorityClass（Realtime 不开放）' {
        InModuleScope GameOptimizer.Core {
            foreach ($name in @($script:PriorityMap.Keys)) {
                $parsed = $null
                [Enum]::TryParse([System.Diagnostics.ProcessPriorityClass], $name, [ref]$parsed) | Should -BeTrue
            }
            $script:PriorityMap.Keys | Should -Not -Contain 'Realtime'
        }
    }

    It 'WQL：进程名中的单引号被转义为两个单引号' {
        InModuleScope GameOptimizer.Core {
            $query = New-WmiProcessCreationQuery -ProcessNames @("evil'name.exe")
            $query | Should -BeLike "*TargetInstance.Name = 'evil''name.exe'*"
        }
    }

    It '状态 DTO：包含 antiCheatWmi/gameAffinityWmi/powerPlan 字段且可序列化为 JSON' {
        InModuleScope GameOptimizer.Core {
            $status = [PSCustomObject]@{
                AntiCheatWmi    = $true
                GameAffinityWmi = $false
                PowerPlanGuid   = '12345678-1234-1234-1234-123456789012'
                GameListCount   = 12
            }
            $json = (ConvertTo-StatusDto -Status $status) | ConvertTo-Json -Compress -Depth 4
            $parsed = $json | ConvertFrom-Json
            $parsed.antiCheatWmi | Should -BeTrue
            $parsed.gameAffinityWmi | Should -BeFalse
            $parsed.powerPlan.exists | Should -BeTrue
            $parsed.powerPlan.guid | Should -Be '12345678-1234-1234-1234-123456789012'
            $parsed.PSObject.Properties['gamePriority'] | Should -BeNullOrEmpty
        }
    }

    It '状态 DTO：带 GamePriority 成员时输出 gamePriority 字段' {
        InModuleScope GameOptimizer.Core {
            $status = [PSCustomObject]@{
                AntiCheatWmi    = $false
                GameAffinityWmi = $false
                PowerPlanGuid   = $null
                GameListCount   = 12
            }
            $status | Add-Member -NotePropertyName GamePriority -NotePropertyValue $true
            $json = (ConvertTo-StatusDto -Status $status) | ConvertTo-Json -Compress -Depth 4
            $parsed = $json | ConvertFrom-Json
            $parsed.gamePriority.on | Should -BeTrue
            $parsed.powerPlan.exists | Should -BeFalse
        }
    }

    It 'Write-TextFileAtomic：写入内容正确、支持覆盖且不残留临时文件' {
        InModuleScope GameOptimizer.Core {
            $dir = Join-Path ([System.IO.Path]::GetTempPath()) ("go-p1-" + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
            try {
                $file = Join-Path $dir 'a.txt'
                Write-TextFileAtomic -Path $file -Content 'hello-中文'
                (Get-Content $file -Raw -Encoding UTF8) | Should -Be 'hello-中文'
                Write-TextFileAtomic -Path $file -Content 'second'
                (Get-Content $file -Raw -Encoding UTF8) | Should -Be 'second'
                @(Get-ChildItem $dir).Count | Should -Be 1
            }
            finally {
                Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    }

    It 'Get-SafeRegistryKeyName：替换注册表键名非法字符' {
        InModuleScope GameOptimizer.Core {
            Get-SafeRegistryKeyName -Name 'a\b:c?.exe' | Should -Be 'a_b_c_.exe'
            Get-SafeRegistryKeyName -Name 'cs2.exe' | Should -Be 'cs2.exe'
        }
    }
}
