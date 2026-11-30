# VM-01 全链路验收记录（2026-10-07）

> 历史快照：本记录描述 2026-10-07 的验收结果，不是当前行为规范；当前验收口径见
> [testing-and-vm-acceptance.md](testing-and-vm-acceptance.md)。

本记录对应 [VM-01 任务档案](development/review-tasks/2026-10-06/VM-01.md)与
[testing-and-vm-acceptance.md](testing-and-vm-acceptance.md) 的验收矩阵。验收在 **开发机（本机）** 上执行——
这是任务负责人明确授权的替代方案（"为了方便测试，直接在本机进行测试"），**不等同于一次性隔离 VM**；
所有未执行项在 [§ 未验收项](#未验收项) 中如实列出。

## 环境与产物

| 项 | 值 |
| --- | --- |
| 日期 / 执行者 | 2026-10-07 / 验收任务代理（用户在场协助两处人工弹窗应答） |
| 机器 / OS | VDAVIDYANG，Windows 10 22H2（build 19045.7417），zh-CN |
| 逻辑处理器 | 16（单处理器组，全掩码 0xFFFF，末核掩码 0x8000） |
| 安装包 | `GameOptimizer-1.0.0-Setup.exe`（`scripts/build-winui.ps1` 全流程产物，含本次两项缺陷修复） |
| App / Worker 版本 | 1.0.0（Worker `--version` 退出码 0） |
| 基线活动电源方案 | b3700455-1a40-4754-9352-fc99a63055db（用户自建"高性能游戏电源计划"） |

## 验收期间发现并修复的缺陷

### 缺陷 ①：电源计划解析在 Win10 zh-CN 下失配（已修复）

- **现象**：本机 `powercfg /list` 输出为 `(名称) *` 形式（活动星号在括号外、名称带全角括号）。
  `PowerPlanInspector.ParseSchemes` 未剥离包裹名称的括号与尾部星号，导致 `FindByName` 严格相等失配——
  电源计划重复启用时误判"不存在"（可重复创建重复条目路径），关闭时按名称找不到方案（删除路径损坏）。
- **修复**：`ParseSchemes` 增加活动标记剥离（Win10 尾部星号 / Win11 括号内星号）与名称括号剥离，
  保留 GUID 与状态语义不变。
- **回归测试**：`PowerPlanOutputParserTests` 新增 2 个用例，输入取自本机捕获的真实输出格式
  （`ParseSchemes_Win10ZhCnParenthesizedNames_StripsParensAndActiveAsterisk`、
  `ParseSchemes_Win11ZhCnAsteriskInsideParens_StripsToBareName`）。此前测试用合成格式，恰好是该缺陷盲区。
- **证据**：批次 3 电源计划段修复前 FAIL，安装包重建后复跑全 PASS（见批次 3 记录）。

### 缺陷 ②：WMI 服务不可用时 migrate-wmi 异常逃逸、不留日志（已修复）

- **现象**：禁用并停止 WinMgmt 后执行覆盖安装，`WmiSubscriptionInspector.Inspect` 在 WMI 基础设施
  不可用时直接抛异常，`migrate-wmi` 崩溃退出且不写 worker.log——违反"迁移失败必须如实记录"的契约。
- **修复**：`Inspect` 捕获异常折算为 `WmiSubscriptionState.Failed`；迁移用例按 `QuerySucceeded=false`
  走"如实失败、旧订阅原样保留"分支并写入日志。
- **证据**：批次 5 注入段——WMI 停服安装后 worker.log 出现"旧 WMI 订阅迁移失败 /
  订阅状态查询失败：无法启动服务"，安装器门禁保留全部旧入口文件；服务恢复后重试迁移成功。

### 发现 ③：卸载后 64 位视图注册表键壳残留（未修复，低危，待跟进）

32 位 NSIS 卸载器的 `DeleteRegKey HKLM "Software\GameOptimizer"` 只命中 WOW6432Node；
64 位进程（App / Worker）以 64 位视图写下的 `HKLM\SOFTWARE\GameOptimizer`
（`PerfOptionsBackup` / `PowerPlan` 空壳）在卸载后残留。内容为空、无功能影响，但不干净。
跟进建议：Worker `uninstall` 命令（64 位进程）末尾删除自身键壳，或安装器对该键改用
`SetRegView 64`。本轮未改动，避免扩大卸载行为变更面。

> 2026-11-08 批注：发现 ③ 已由 INS-01（2026-10-24）闭环——安装 / 卸载注册表统一写 64 位视图
> （`SetRegView 64`），旧 32 位 `InstallDir` / 卸载键在安装成功与卸载时按精确名清理，两个视图都不再留空壳；
> 见 [INS-01 任务档案](development/review-tasks/2026-10-24/INS-01.md) 与[开放风险登记表](development/open-risks.md)（条目 5，已闭环）。

### 观察 ④：静默卸载不显示"删除数据"弹窗（行为澄清，需产品决策）

`GameOptimizer.nsi` 卸载段的 `MessageBox MB_YESNO|MB_DEFBUTTON2 ...` 未带 `/SD`。实测
（批次 6g，120 秒全程窗口观察）：`/S` 静默卸载期间 NSIS **不创建**该对话框，直接取默认按钮
"否"——即静默卸载永远保留用户数据；只有交互式卸载会显示弹窗。对 NSIS 临时副本
（`%TEMP%\~nsu*.tmp\Un.exe`）的窗口自动应答因此无效。若期望静默卸载也提示，需要显式设计
（如 `/SD IDNO` 语义固化 + 文档写明，或改为 Worker 卸载命令内完成交互）；当前行为与
"默认保留（推荐）"一致，本轮不改。

> 2026-11-21 批注：已由 [VM-03](development/review-tasks/2026-11-20/VM-03.md)（2026-11-20）闭环——
> 卸载数据对话框显式固化 `/SD IDNO`，静默卸载恒保留用户数据，不再依赖 `MB_DEFBUTTON2` 按钮顺序
> 这一隐式事实；语义见 [system-integration.md](system-integration.md)"用户数据保留语义"条目与
> [使用指南](使用指南.md)卸载节。开放风险条目 6 已移入登记表已接受表；`/SD` 变更的批次复核随条目 54。

## 批次执行记录（对应验收矩阵）

可复跑工具已收编进仓库：`scripts/vm-acceptance/`（AcceptanceHarness 驱动 CLI 与批次 1-5 / 6g
脚本，用法与机器可调项见其 [README](../scripts/vm-acceptance/README.md)；被 6g 取代的早期
卸载迭代脚本未收编，结论均在本记录内）。证据 transcript 为本地不跟踪产物：
`scratch/vmevidence/batch*.log`（PowerShell transcript，UTF-16；2026-11-08 MAINT-06 清理时核实——
VM-01 批次日志的实际存放位置为 `scratch/vmevidence/`，`temp/vmevidence/` 现存同名 batch3 / batch4
日志属 2026-11-07 VM-02 轮取证）。

| 矩阵场景 | 结果 | 覆盖内容（批次） | 证据 |
| --- | --- | --- | --- |
| 全新安装 | 通过 | 批次 1（25 项）：安装目录（WOW64 探测）、ProgramData 数据目录 + ACL 三条（SYSTEM/Admin 完全控制、Users 只读、关闭继承）、快捷方式仅指向 App、卸载注册表键、Worker `--version` / `selfcheck` = 0 / 未知命令 = 2、干净机器安装期迁移 NotPresent×2、App 启动冒烟（gui.log 状态页首刷） | batch1 |
| 旧版升级成功 | 通过 | 批次 2（MIG-01 全链路）：预置旧版 PowerShell 订阅 + 双来源旧配置（LocalAppData / 安装目录，混合数组格式）→ 安装期 `migrate-wmi` Migrated×2、散落旧订阅精确清理、门禁放行删除旧入口文件、安装后 WQL 为内置默认；首次启动导入两来源配置并改名 `.bak` 备份，WQL 收敛为导入配置（不再含内置默认）、三件套完整 | batch2 |
| 旧版升级失败 | 通过 | 批次 5：WMI 服务停用注入 → 安装器仍完成、迁移如实失败且写明"订阅状态查询失败"、旧脚本 / 模块 / bat / 快捷方式 / 旧订阅 / 绑定全部保留（旧版可回退）；服务恢复后重装迁移成功、门禁放行；直接运行 `migrate-wmi` 幂等（AlreadyCurrent×2） | batch5 |
| 订阅完整性 | 通过 | 批次 3 §1：两类订阅启用三件套齐全、回调命令行 = Worker 绝对路径 + 固定命令；停用只删本工具三件；预置第三方 filter / consumer / binding 全程未被误删 | batch3 |
| 反作弊进程回调 | 通过 | 批次 4 §3：合成反作弊进程（goacc-anti-target.exe）启动 ~15s 后 Idle + 末核 0x8000；worker.log 逐进程结果；**Session 0 直接证据**：观察者捕获 `OBSERVED Worker PID=… SessionId=0 Domain=NT AUTHORITY User=SYSTEM` | batch4 |
| 游戏亲和性回调 | 通过 | 批次 4 §4-5：全掩码 0xFFFF → 0xFFFE（仅清 bit 0）；仅绑定核心 0（0x1）的进程被跳过未改动；worker.log 记录跳过原因 | batch4 |
| App 控件 | 部分（见说明） | 批次 1 §6 / 批次 2 §5：App 启动、状态页首刷、启动后台导入 + 核对收敛（gui.log / worker.log）。交互控件级行为未做真机人工点击验收；等价确定性覆盖由 `GameOptimizer.App.Tests`（46 用例，TEST-02）锁定：开关三态回填、忙碌门控、一键步骤与撤销、游戏编辑校验等 | batch1、batch2、App.Tests |
| IFEO 精确还原 | 通过 | 批次 3 §2：异构原始类型（CpuPriorityClass 原为 REG_SZ "7"）快照后精确还原为原类型；IoPriority 原不存在则还原为删除；无关值 Debugger / GlobalFlag 保留；备份键随还原清除；无备份进程报告 NotOwned 且不动他人值 | batch3 |
| 电源计划 | 通过 | 批次 3 §3（缺陷 ① 修复后）：创建 + 激活 + 原方案记录；重复启用复用单一方案（出现次数=1）；关闭删除并恢复原方案 b3700455；状态存储记录清除 | batch3 |
| Worker 会话行为 | 通过（重启项未执行） | 批次 4：回调进程 SessionId=0、SYSTEM 上下文（GetOwner 直证）；无窗口 / 控制台交互；结果进 worker.log。**重启后订阅持久性未执行**（需重启机器） | batch4 |
| Cross 缓存清理 | 通过 | 批次 3 §4：手动路径清理后目录保留；非法路径拒绝且目标未受影响；受控假游戏进程运行时清理被阻断、文件保留，退出后清理成功 | batch3 |
| 卸载和用户数据 | 通过 | 保留路径：批次 1 §7 与批次 6g（无人值守静默卸载）数据完整保留——并澄清静默模式不弹删除确认（观察 ④）；删除路径：批次 6d 交互式卸载中用户应答"是"后 `%ProgramData%\GameOptimizer` 整体删除（games.json + logs 全部消失，事态核查确认）；worker.log 四步卸载清理序列（订阅×2 / IFEO 恢复 / 电源计划）逐项"完成" | batch1、batch6d、batch6f、batch6g、worker-log-final-uninstall.log |
| DPI 和无障碍 | 未执行 | 交互式人工检查（窄窗 / 高对比度 / 200% 文本缩放）属 UI-01 已列剩余风险，本机无交互 UI 会话，未执行 | — |

批次 6 系列共 6 份运行 transcript（batch6 / 6c / 6d / 6e / 6f / 6g；batch6 脚本调试期的前两轮 FAIL 未单独留存），期间定位了两类测试脚手架问题并如实区分：
NSIS 卸载器自复制 `%TEMP%\~nsu*.tmp\Un.exe` 后原进程立即退出（进程监视失配 → 两轮 FAIL 为假阴性），
以及静默模式不弹删除确认（观察 ④）。产品行为在两个卸载路径上均验证正确。

## 未验收项

1. **重启后订阅持久性**（矩阵"Worker 会话行为"后半）：需重启机器，本轮未执行。
2. **真实游戏 / 反作弊进程回调**：矩阵允许合成进程覆盖，批次 4 已闭环；真实 SGuard 进程实测留作
   后续可选验证（用户曾主动提出可启动真实游戏协助，因合成链路已闭环未采用）。
3. **>64 逻辑处理器**：本机 16 LP 无法覆盖；SYS-01 定案路径已由 Core 测试锁定，实际掩码记录待大核 VM。
4. **DPI / 高对比度 / 文本缩放交互检查**：归 UI-01 剩余风险，本轮未执行。
5. **一次性隔离 VM 复跑**：本验收为用户明确授权的本机执行；正式发行前建议在可还原快照的干净 VM
   复跑安装 / 升级 / 卸载矩阵，以排除本机既有状态（如旧版 InstallDir 遗留值）带来的耦合。

## 验收后基线恢复

全部测试工件已清理并核对：WMI 无本工具对象、IFEO 测试键清除、64 位与 32 位视图 `GameOptimizer`
注册表键删除、`%ProgramData%\GameOptimizer` 删除、LocalAppData 导入备份删除、临时进程与测试宿主目录删除、
活动电源方案复位为基线 b3700455。机器回到验收前状态（唯一不可逆变更：无）。
