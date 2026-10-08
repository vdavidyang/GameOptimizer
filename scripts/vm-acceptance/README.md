# VM-01 验收工具（scripts/vm-acceptance）

[VM-01 任务档案](../../docs/development/review-tasks/2026-10-06/VM-01.md)全链路验收矩阵的
可执行实现，2026-10-07 验收（[记录](../../docs/vm-acceptance-2026-10-07.md)）后收编保留。
按 [testing-and-vm-acceptance.md](../../docs/testing-and-vm-acceptance.md) 的验收政策，凡改动
WMI / IFEO / 电源计划 / 迁移 / 卸载行为，都可复用本目录在隔离 VM 或授权机器上重跑矩阵。

## 结构

```
scripts/vm-acceptance/
├── README.md                       # 本文件
├── AcceptanceHarness/              # 验收驱动 CLI（不进解决方案、不参与 CI 构建）
│   ├── AcceptanceHarness.csproj    #   引用 Core + Windows，net10.0-windows10.0.19041.0 x64
│   └── Program.cs
├── batch1-install-uninstall.ps1    # 全新安装：目录/ACL/快捷方式/Worker 自检退出码/App 启动冒烟 + 静默卸载
├── batch2-upgrade.ps1              # 旧版升级成功：安装期迁移 + 首次启动导入 + WQL 收敛（MIG-01）
├── batch3-subs-ifeo-power-cross.ps1# 订阅三件套与第三方保护 / IFEO 精确还原 / 电源计划生命周期 / Cross 清理 / §5 配置导出导入（FEAT-03）
├── batch4-callbacks.ps1            # WMI 回调端到端：Idle+末核 / 清 bit 0 / 仅核 0 跳过 / Session 0 证据 / §6b 优化事件记录（FEAT-01）
├── batch5-failure-injection.ps1    # 升级失败注入：WMI 停服 → 门禁保留旧文件 → 重试成功 → 幂等
└── batch6g-observer.ps1            # 卸载决定性观察：NSIS 临时副本监视 + 静默卸载弹窗行为取证
```

被 6g 取代的早期卸载迭代脚本（batch6 / 6c / 6d / 6e / 6f）未收编；其结论写在验收记录里
（NSIS 卸载器自复制 `%TEMP%\~nsu*.tmp\Un.exe` 后原进程立即退出；静默卸载不显示"删除数据"弹窗）。

## 使用

```powershell
# 1. 构建安装包（dist\GameOptimizer-<version>-Setup.exe）并构建 harness
pwsh scripts/build-winui.ps1
dotnet build scripts/vm-acceptance/AcceptanceHarness/AcceptanceHarness.csproj -c Release

# 2. 提权运行批次（会写 WMI / 注册表 / powercfg / 安装卸载；先做快照！）
pwsh scripts/vm-acceptance/batch1-install-uninstall.ps1   # 依批次顺序 1 → 6g
```

- 批次脚本自动把 transcript 写到 `temp\vmevidence\batch*.log`（本地不跟踪证据），以
  `FAILURES=<n>` 收尾、退出码 = 失败数；仓库根与 harness 路径均由脚本位置推导，无需改路径。
- harness 命令（独立使用）：`inspect` / `enable-anticheat` / `disable-anticheat` /
  `enable-affinity` / `disable-affinity` / `worker-callback <worker> <command>` /
  `ifeo-set|ifeo-remove|ifeo-state <process>` / `powerplan-create` / `powerplan-remove` /
  `cross-clean` / `add-test-processes` / `remove-test-processes` / `print-games-json` /
  `config-export <path>` / `config-preview <path>` / `config-import <path>`（配置导出 / 导入走
  App 页按钮同一条 Core 用例路径：`config-preview` 只算差异不写盘，`config-import` 备份现文件后
  按进程名合并写回并按新列表核对两类订阅）。

## 机器可调项

| 项 | 位置 | 说明 |
| --- | --- | --- |
| `$baselinePlanGuid` | `batch3` 顶部 | 验收前快照的活动电源方案 GUID（2026-10-07 验收机为 b3700455-…）；换机器/VM 先改为实际值 |
| 掩码 / 逻辑处理器 | `batch4` 动态计算 | 末核 / 全掩码按 `ProcessorCount` 推导；>64 逻辑处理器矩阵行仍需专用机器 |
| 安装目录 / 数据目录 | 动态探测 | 32 位视图注册表 `InstallDir` 优先，回退 Program Files (x86) 等候选 |

## 卸载双路径的运行方式（对应矩阵"卸载和用户数据"）

- 保留数据：`batch6g` 全自动（静默卸载 + 弹窗行为观察），或 `batch1` §7。
- 删除数据：静默模式不弹确认（NSIS 无 `/SD` 的 MessageBox 行为，见验收记录"观察 ④"），
  需以**交互式卸载**人工应答"是"，随后核对 `%ProgramData%\GameOptimizer` 整体删除——
  该行没有全自动脚本，属已知限制。
