# VM 验收工具（scripts/vm-acceptance）

本目录提供全链路验收矩阵的可执行实现。
按 [testing-and-vm-acceptance.md](../../docs/testing-and-vm-acceptance.md) 的验收政策，凡改动
WMI / IFEO / 电源计划 / 迁移 / 卸载行为，都可复用本目录在隔离 VM 或授权机器上重跑矩阵。

## 结构

```text
scripts/vm-acceptance/
├── README.md                        # 本文件
├── EventContract.ps1                # 优化事件基础字段与 v2 可选扩展的纯校验
├── AcceptanceHarness/               # 验收驱动 CLI（不进解决方案、不参与 CI 构建）
│   ├── AcceptanceHarness.csproj     #   引用 Core + Windows，net10.0-windows10.0.19041.0 x64
│   └── Program.cs
├── batch1-install-uninstall.ps1     # 全新安装：目录/ACL/快捷方式/Worker 自检退出码/App 启动冒烟 + 静默卸载（保留数据）
├── batch2-upgrade.ps1               # 旧版升级成功：安装期迁移 + 首次启动导入 + WQL 收敛
├── batch3-subs-ifeo-power-cross.ps1 # 订阅三要素与第三方保护 / IFEO 精确还原 / 电源计划生命周期 / Cross 清理 / §5 配置导出导入
├── batch4-callbacks.ps1             # WMI 回调端到端：Idle+末核 / 清 bit 0 / 仅核 0 跳过 / Session 0 证据 / §6b 优化事件记录
├── batch5-failure-injection.ps1     # 升级失败注入：WMI 停服 → 门禁保留旧文件 → 重试成功 → 幂等
├── batch6g-observer.ps1             # 交互式卸载决定性观察：监视 Un* 进程与弹窗，自动应答 IDYES（选“是”删除数据）
└── batch7-install-uninstall-gate.ps1 # 运行中程序门禁 / 卸载失败保留 Worker / 双视图清理 / /FORCE
```

被 6g 取代的早期卸载迭代脚本（batch6 / 6c / 6d / 6e / 6f）未收编。旧观察记录基于 NSIS 两进程卸载器
（外层复制到 `%TEMP%\~nsu*.tmp\` 后原进程立即退出）与旧版默认按钮推断；现行卸载器是自包含单进程启动器
`Uninstall.exe`，它把 `UninstallCore.exe` 复制到 `$PLUGINSDIR` 并追加 `_?=$EXEDIR` 原地运行（退出码可直接传播）。
静默卸载因 `/SD IDNO` 仍固定保留数据且不弹窗；`batch6g` 因此改用**不带 `/S` 的交互式卸载**并自动回答“是”来覆盖删除数据路径。

## 使用

```powershell
# 1. 构建安装包（dist\GameOptimizer-<version>-Setup.exe）并以显式 x64 平台构建 harness
pwsh scripts/build-winui.ps1
dotnet build scripts/vm-acceptance/AcceptanceHarness/AcceptanceHarness.csproj -c Release -p:Platform=x64

# 2. 提权运行批次（会写 WMI / 注册表 / powercfg / 安装卸载；务必先做 VM 快照！）
pwsh scripts/vm-acceptance/batch1-install-uninstall.ps1
```

- harness 固定输出在 `AcceptanceHarness\bin\x64\Release\net10.0-windows10.0.19041.0\`（`AcceptanceHarness.csproj` 声明 `<Platforms>x64</Platforms>`，批次脚本也已固定到该路径；不带 `bin\Release\...` 的平台无关旧产物不会被使用）。`batch2` / `batch3` / `batch4` / `batch5` / `batch7` 在任何安装或系统写入前先做 `Test-Path` 前置检查：找不到 `bin\x64\Release` 下的 `AcceptanceHarness.exe` 立即报错并提示先运行上面的 `dotnet build ... -c Release -p:Platform=x64`，不会静默运行旧二进制。源码更新后请重新执行该构建命令刷新 harness。
- 批次脚本把 transcript 写到仓库根下的 `temp/vmevidence/batch*.log`（本地未跟踪目录，需确保目录已存在），以
  `FAILURES=<n>` 收尾、退出码 = 失败数；仓库根与 harness 路径均由脚本位置推导，无需改路径。
  各批次**不能简单按 1 → 7 无间断连跑**：`batch1` §7 结束时会执行 `Uninstall.exe /S` 把工具卸载掉；`batch3`、`batch4` 启动时若找不到已安装目录会直接抛“批次前置条件失败”，需先重新静默安装（`Setup.exe /S`）或先跑自带安装步骤的 `batch2`；`batch5` / `batch7` 围绕门禁做安装卸载（`batch7` 自身也先探测已安装路径，建议在已安装状态下启动）；`batch6g` 会先 `/S` 重装，再做交互式卸载并自动选“是”删除数据。按目标矩阵挑选批次并在必要时在批次间恢复快照或重装。
- harness 命令（独立使用）：`inspect` / `enable-anticheat` / `disable-anticheat` /
  `enable-affinity` / `disable-affinity` / `worker-callback <worker> <command>` /
  `ifeo-set|ifeo-remove|ifeo-state <process>` / `powerplan-create` / `powerplan-remove` /
  `cross-clean` / `add-test-processes` / `remove-test-processes` / `print-games-json` /
  `config-export <path>` / `config-preview <path>` / `config-import <path>`（配置导出 / 导入走
  App 页按钮同一条 Core 用例路径：`config-preview` 只算差异不写盘，`config-import` 备份现文件后
  按进程名合并写回，并按实际导入分节核对关联订阅（反作弊、游戏亲和性、游戏退出还原与游戏启动激活；两条电源计划订阅未开启时只读无操作）。
  注意 `inspect` 命令只打印两条创建事件订阅；游戏退出还原与游戏启动激活的开关和回调需在 App 页面或单独核对。

## 机器可调项

| 项 | 位置 | 说明 |
| --- | --- | --- |
| `$baselinePlanGuid` | `batch3` 顶部 | 验收开始前 VM 当前活动电源方案的 GUID；运行前核对并填写 |
| 掩码 / 逻辑处理器 | `batch4` 动态计算 | 末核 / 全掩码按 `ProcessorCount` 推导；>64 逻辑处理器矩阵行仍需专用机器 |
| 安装目录探测 | 各批次 `Get-InstalledDir` | `batch1` / `batch2` / `batch5` / `batch7`：先读 64 位视图 `HKLM\SOFTWARE\GameOptimizer` 的 `InstallDir`（当前安装器写入位置），再回退 32 位视图与 Program Files 候选；`batch3` / `batch4`：只读 32 位视图（`Registry32`），未命中即回退 `%ProgramFiles%\GameOptimizer`、`%ProgramFiles(x86)%\GameOptimizer`、`D:\GameOptimizer`；`batch6g`：只读 `WOW6432Node` 下的 `InstallDir` 后回退 Program Files 候选。因此自定义安装到非上述默认路径时，`batch3` / `batch4` / `batch6g` 可能定位不到安装目录，需先核对实际安装路径 |

## 卸载双路径的运行方式（对应矩阵“卸载和用户数据”）

- **保留数据**：`batch1` §7 或任何 `Uninstall.exe /S`（静默卸载由 NSIS `/SD IDNO` 固定选“否”，保留整个 `%ProgramData%\GameOptimizer` 目录）。`batch6g` **不是**保留数据用例。
- **删除数据**：`batch6g` 自动执行（不带 `/S` 启动 `Uninstall.exe`，观察卸载进程与 `#32770` 弹窗并对“是否同时删除用户配置与日志？”对话框自动发送 `IDYES`），预期整个 `%ProgramData%\GameOptimizer`（含 `logs`）被递归删除；或手工运行交互式 `Uninstall.exe` 显式选“是”。注意选“是”会删除数据目录里所有内容（含快照与基线快照），不只是配置和日志。

## 门禁（batch7）

安装器 / 卸载器的两侧门禁都有自动化证据，`batch7` 一次跑完：

- 运行中程序：静默模式下安装器请求 App 正常退出（`taskkill` 不带 `/F`，走 App 自己的关闭保护）
  后继续；交互模式改为"请关闭后重试"弹窗，**弹窗本身无法自动断言**，属真机人工核对项。
  静默模式在 30 秒内等不到退出即以退出码 `3` 中止，绝不强制结束用户程序。
- 卸载清理失败（停 WMI 注入）：卸载器以退出码 `1` 中止并**保留全部安装文件与 Worker**，
  卸载注册表项与快捷方式同样保留（用户可"程序和功能"重试）；WMI 恢复后两条创建事件订阅仍完整
  （batch7 只启用这两条；退出还原订阅默认关闭，不在该批次内）。
- 卸载后校验：再次卸载退出码 `0`，四条订阅名均确认不存在（含未启用的退出还原与启动激活），32 / 64 位注册表视图均无残留壳。
- `/FORCE`：同一注入下跳过清理失败门禁，退出码 `0` 并删除安装文件（放弃残留订阅的修复能力），收尾按精确名移除测试订阅。无论 `/FORCE` 还是清理成功后进入注册表清理段，卸载器都会删除整个 `HKLM\SOFTWARE\GameOptimizer`（含未还原的 `PerfOptionsBackup` IFEO 备份）与卸载注册表项。
