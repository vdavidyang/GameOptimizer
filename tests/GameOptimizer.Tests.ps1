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
    AfterAll {
        Remove-Module GameOptimizer.Core -Force -ErrorAction SilentlyContinue
    }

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
