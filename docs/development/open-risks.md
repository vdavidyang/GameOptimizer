# 开放风险登记表

> 最后核对：2026-12-03（文档审计：INS-05 已接受条目改号 60，消除与 SET-05 的编号冲突；编号全表唯一改由 check-doc-links.ps1 校验）。
>
> 建立日期：2026-10-07（2026-10-06 工程 Review 轮收口后建立）。
> 初稿来源：[2026-10-06 轮计划 §9 剩余风险](../archive/engineering-review-execution-plan-2026-10-06.md)
> 与 [VM-01 验收记录](../vm-acceptance-2026-10-07.md)"未验收项"的逐条提取与分诊。
> 当前测试计数：[dev-spec 当前测试基线](../dev-spec.md#当前测试基线)。

## 用途与维护规则

- 本表是跨任务档案的**统一检索面**：每条登记的语义以「档案」列指向的任务档案 / 验收记录为准
  （任务档案写完即冻结）。本表保留编号 / 标题 / 严重度 / 当前状态或触发条件 / 责任面 /
  触发窗口 / 档案链接；完整触发条件与处置方向见[详细取证步骤索引](open-risk-evidence.md)。
- **新任务的剩余风险在任务收口时同步登记**：仍需后续动作或条件触发的条目进「开放风险主表」；
  评估后维持原判、无需处理的条目进「已接受表」作为只读参考（不转为待办）。
- 条件触发条目**不立项**：仅在触发条件成立时按当轮工程 Review 流程重新评估立项，登记表条目本身不携带承诺。
- **严重度分诊（DOC-06，2026-11-28）**：条件触发条目按「风险成真时的最坏后果 × 证据缺口」评定严重度
  与取证窗口（「目标版本 / 触发窗口」列——本产品尚无既定版本节律，以窗口表述、不承诺版本号；
  新增条目在收口登记时按同一标尺评定），严重度只排取证与评审的优先序，不改变「不立项」原则：
  - **S1（发布门禁）**：核心自动化链路可能静默失效或用户数据 / 系统面可能受损，且现有证据无法在
    开发机确定性排除。**S1 条目未闭环、且未在发布评审记录中显式豁免并留痕时，不得打发布 tag**
    （核对项见[发布检查单](../release-checklist.md)）。
  - **S2（下批次优先）**：系统写入面 / 安全边界 / 发布信任面的真实环境取证缺口，失败后果是特定功能
    失效或修复 / 恢复路径不可信；确定性证据已覆盖主路径。下一次隔离 VM / 授权会话批次按 S2 → S3 排序。
  - **S3（随缘取证）**：可选功能、人工因素验证、度量与流程证据，失败后果限于体验或流程效率，不触及
    系统状态正确性；取证条件成立时顺带执行。
- 已接受表条目已闭环或维持原判、不再跟踪，其严重度与触发窗口两列以「—」占位（结论列即终局判定）。
- 条目新增 / 状态变化时须与档案链接逐一核对（不允许凭空增删语义）；条目闭环时从开放风险主表移除
  或移入已接受表并注明，同时在所属任务档案留痕。


## 开放风险主表

> **历史状态（2026-11-07 VM-02 批次，仅供追溯；当前逐条状态以下方主表为准）**（执行记录见 [VM-02 档案](review-tasks/2026-11-07/VM-02.md)）：
> 本表中 23 条"下一次隔离 VM 验收批次"的条目已统一取证——本机无本地虚拟化，按用户授权以开发机
> 替代一次性隔离 VM（同 VM-01 先例），因此**没有快照回滚**，破坏性最强的安装 / 卸载轮次未执行。
> - **闭环**（已移入已接受表）：17、22、26。
> - **部分取证，剩余子项需可交互提升会话**：12（文件选择器 / 差异预览界面）、18（`/changename` 与激活失败的单点补偿注入）、
>   21（真实英雄联盟两种布局、页面两步确认）、23（Power API 错误码注入、`powercfg` 进程计数、30 s 杀树）、
>   24（界面外部写入 / 漂移文案）、29（卸载 → 重装 → 恢复端到端）、33（启动致命错误 `MessageBoxW`）、
>   38（配置档切换过滤）、39（App 页面保存并发、新旧版本并发）、40（失败计数回执、新旧版本并发）。
> - **部分取证，剩余子项需受控失败注入**：15（替换中途失败回滚与"需人工处理"）、16（空列表禁用需 UI 保存路径）。
> - **部分取证，剩余子项需安装轮次**：11（卸载"保留 / 删除数据"路径）。
> - **本次仍未覆盖**（需干净 VM / 隔离 VM 快照 / 可交互会话）：19、20、25、28、32、35、37。
> - 产品侧缺陷 1 项（F-1：门控集成测试的陈旧断言，已修复，复跑 267/267 通过）；
>   验收脚本缺陷 2 项（F-2 已修、F-3 登记待修）。逐条结论与未覆盖原因见档案。


条目按等待的主要取证环境分入下列五张分表（以触发条件指向的主要取证环境为准）；条目编号是稳定标识（跨文档按编号引用）、可跨分表跳号，分表内按编号升序排列。

### 隔离 VM 与真实环境取证

| # | 标题 | 严重度 | 当前状态 / 触发条件 | 责任面 | 目标窗口 | 档案 | 取证详情 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 1 | >64 逻辑处理器环境未验证实际掩码行为 | S3 | 获得 >64 逻辑处理器的隔离 VM / 机器时 | Windows 适配器（进程亲和性）+ Core | 获得 >64 逻辑处理器机器时 | [SYS-01](review-tasks/2026-10-06/SYS-01.md)、[VM-01](review-tasks/2026-10-06/VM-01.md) | [取证详情](open-risk-evidence.md#risk-1) |
| 2 | 重启后 WMI 订阅持久性未执行 | S1 | 重启验收机或 VM 后 | WMI 订阅 | 下一次重启验收机 / VM 时 | [VM-01](review-tasks/2026-10-06/VM-01.md)、[验收记录](../vm-acceptance-2026-10-07.md)；2026-11-28 [VM-05](review-tasks/2026-11-28/VM-05.md) 按用户要求暂缓，等待安装 Windows 客户机，S1 门禁保持 | [取证详情](open-risk-evidence.md#risk-2) |
| 3 | 一次性隔离 VM 复跑 | S1 | 正式发行前 | 安装器 + 验收流程 | 正式发行前 | [VM-01](review-tasks/2026-10-06/VM-01.md)（未验收项 5）；2026-11-28 [VM-05](review-tasks/2026-11-28/VM-05.md) 按用户要求暂缓，等待安装 Windows 客户机，S1 门禁保持 | [取证详情](open-risk-evidence.md#risk-3) |
| 4 | 真实游戏 / 反作弊进程实测 | S3 | 用户愿意在验收机启动真实游戏 / 对局时 | 回调链路 | 用户授权真实对局实测时 | [VM-01](review-tasks/2026-10-06/VM-01.md)（未验收项 2） | [取证详情](open-risk-evidence.md#risk-4) |
| 11 | 优化事件记录 | S3 | 部分闭环（2026-11-22 VM-04）：SYSTEM 回调创建、ACL 与交互卸载删除路径已取证；现行格式为五个基础字段 + FEAT-34 v2 可选扩展，待验证基础字段、合法扩展及新旧行混读；5 MB 轮转真实竞争窗口仍未注入 | Worker 回调 + 机器级数据目录 + 安装器 | 下一次隔离 VM 验收批次 | [FEAT-01 档案](review-tasks/2026-10-07/FEAT-01.md)、[测试与 VM 验收](../testing-and-vm-acceptance.md) | [取证详情](open-risk-evidence.md#risk-11) |
| 12 | 配置导入与提升权限文件选择器 | S2 | 下一次隔离 VM 验收批次执行时；存在可交互 UI 会话时（当前无可交互会话） | Core 配置用例 + App 页面 / 选择器 + 机器级数据目录 | 下一次隔离 VM 批次与可交互会话 | [FEAT-03 档案](review-tasks/2026-10-07/FEAT-03.md)、[数据与迁移 · 配置导出 / 导入](../data-and-migrations.md)、[测试与 VM 验收](../testing-and-vm-acceptance.md) | [取证详情](open-risk-evidence.md#risk-12) |
| 13 | 一键自检诊断报告内容核对 | S3 | 与本轮顺延的 WMI / IFEO 真机复跑（条目 1 / 2 / 11）合并执行时 | Core 诊断聚合 + Windows ACL 检查 + Worker selfcheck 留痕 + App 工具页 | 与条目 1 / 2 / 11 的真机复跑同批 | [FEAT-04 档案](review-tasks/2026-10-07/FEAT-04.md)、[FEAT-07 档案](review-tasks/2026-10-24/FEAT-07.md)、[系统集成 · Worker 命令契约](../system-integration.md)、[dev-spec 评审定案索引](../dev-spec.md#评审定案索引) | [取证详情](open-risk-evidence.md#risk-13) |
| 15 | WMI 订阅替换事务 | S2 | 部分闭环（2026-11-22 VM-04）：事务链已真机取证；替换失败并恢复的注入形态仍未做 | Windows 适配器（WMI 订阅事务） | 下一次隔离 VM 验收批次 | [WMI-01 档案](review-tasks/2026-10-24/WMI-01.md) | [取证详情](open-risk-evidence.md#risk-15) |
| 16 | WMI 订阅完整度收敛 | S2 | 部分闭环（2026-11-22 VM-04）：漂移重建已取证；手工 partial 补齐与空列表禁用未做 | Windows 适配器（WMI 订阅事务）+ Core 核对用例 + App 提示 | 下一次隔离 VM 验收批次 | [WMI-02 档案](review-tasks/2026-10-24/WMI-02.md) | [取证详情](open-risk-evidence.md#risk-16) |
| 18 | 电源计划固定 GUID 真机语义 | S2 | 部分闭环（2026-11-22 VM-04）：全生命周期已取证；同名不同 GUID、改名认领与单设置失败补偿未注入 | Windows 适配器（powercfg / 检查器）+ Core 电源计划用例 + App 呈现 | 下一次隔离 VM 验收批次 | [PWR-01 档案](review-tasks/2026-10-24/PWR-01.md) | [取证详情](open-risk-evidence.md#risk-18) |
| 19 | 安装器 / 卸载器门禁 | S2 | 部分闭环（2026-11-22 VM-04）：③④⑤与静默安装退出已取证，Worker 退出码正确；剩余 30 s 超时退出 3 与交互弹窗点验 | 安装器（NSIS）+ Core 卸载用例 + Windows 适配器（WMI / IFEO / 电源计划） | 下一次安装轮次批次 | [INS-01 档案](review-tasks/2026-10-24/INS-01.md) | [取证详情](open-risk-evidence.md#risk-19) |
| 20 | 旧配置导入信任边界 | S2 | 部分闭环（2026-11-22 VM-04）：当前用户双来源导入已取证；另一本地用户边界与界面确认入口未做 | Core 配置用例 + App 启动路径 / 页面 + Windows 探测 | 下一次隔离 VM 验收批次 | [SEC-02 档案](review-tasks/2026-10-24/SEC-02.md) | [取证详情](open-risk-evidence.md#risk-20) |
| 21 | Cross 清理 | S2 | 部分闭环：合成目录目标验证已覆盖；2026-11-28 实测顶层 / 深层 junction 与 symlink 均保留，外部哨兵保留、正常项清理；属性 / 枚举 / 测量失败与计划后替换有回归 | Core Cross + App 工具页 + Windows 探测 | Windows VM 就绪后（VM-05 暂缓不解除本项） | [CROSS-01](review-tasks/2026-10-24/CROSS-01.md)、[CROSS-02](review-tasks/2026-11-28/CROSS-02.md) | [取证详情](open-risk-evidence.md#risk-21) |
| 23 | PWR-02 Power API 与运行器语义 | S2 | 部分闭环（2026-11-22 VM-04）：Power API 写入与激活已生效；缺失设置 GUID 错误码与 DC 列切电场景未触发 | Windows 适配器（PowerCfgRunner / PowerApi / 电源计划适配器）+ Core 电源计划用例 | 下一次隔离 VM 验收批次 | [PWR-02 档案](review-tasks/2026-10-24/PWR-02.md) | [取证详情](open-risk-evidence.md#risk-23) |
| 24 | IFEO 所有权分类 | S3 | ①②已闭环（2026-11-22 VM-04 与 IFEO-03）；③ UI 文案人工核验仍待交互会话 | Windows 适配器（IfeoPriorityStore）+ Core 状态用例 + App 呈现 | 可交互会话可用时（③） | [IFEO-01 档案](review-tasks/2026-10-24/IFEO-01.md) | [取证详情](open-risk-evidence.md#risk-24) |
| 25 | 一键撤销的 pre-state 保留 | S2 | 2026-11-22 VM-04 未覆盖，维持待下一次隔离 VM / 授权会话 | Core 一键用例 + App 自动优化页 + Windows 适配器（WMI / 电源计划） | 下一次隔离 VM 验收批次 | [OC-01 档案](review-tasks/2026-10-24/OC-01.md) | [取证详情](open-risk-evidence.md#risk-25) |
| 28 | 健康中心真实修复全序列 | S2 | 2026-11-22 VM-04 未覆盖，维持待下一次隔离 VM / 授权会话 | Core 修复用例 + App 工具页 + Windows 适配器（WMI 订阅 / 供应器） | 下一次隔离 VM 验收批次 | [FEAT-05 档案](review-tasks/2026-10-24/FEAT-05.md) | [取证详情](open-risk-evidence.md#risk-28) |
| 29 | 全量状态快照真实恢复 | S2 | 2026-11-22 VM-04 未覆盖，维持待下一次隔离 VM / 授权会话 | Core 快照用例 + Worker 快照命令 + Windows 适配器（WMI / IFEO / 电源计划） | 下一次隔离 VM 验收批次 | [FEAT-06 档案](review-tasks/2026-10-24/FEAT-06.md) | [取证详情](open-risk-evidence.md#risk-29) |
| 32 | PERF-01 隔离 VM 度量 | S3 | 2026-11-22 VM-04 未做度量，维持待下一次隔离 VM / 授权会话 | Worker ACL 供应 + Worker 回调 | 下一次隔离 VM / 授权会话 | [PERF-01](review-tasks/2026-10-25/PERF-01.md) | [取证详情](open-risk-evidence.md#risk-32) |
| 33 | P/Invoke 硬化 | S3 | 下一次隔离 VM 验收批次执行时；有交互会话时人工触发一次启动失败 | Windows 适配器（P/Invoke）+ App 启动路径 | 下一次安装轮次批次与可交互会话 | [SEC-04 档案](review-tasks/2026-10-25/SEC-04.md)、[VM-02 档案](review-tasks/2026-11-07/VM-02.md) | [取证详情](open-risk-evidence.md#risk-33) |
| 35 | 游戏退出还原与启动激活联动 | S2 | 2026-11-22 VM-04 未覆盖两条 opt-in 电源订阅，维持待下一次隔离 VM / 授权会话 | Worker 回调 + Core 还原用例 + Windows 电源计划适配器 | 下一次隔离 VM 验收批次 | [FEAT-08](review-tasks/2026-10-25/FEAT-08.md) | [取证详情](open-risk-evidence.md#risk-35) |
| 37 | 场景配置档 | S2 | 2026-11-22 VM-04 未覆盖，维持待下一次隔离 VM / 授权会话 | Core 场景配置档用例 + Windows 适配器（WMI / 电源计划）+ App 自动优化页 | 下一次隔离 VM 验收批次 | [FEAT-11](review-tasks/2026-10-25/FEAT-11.md) | [取证详情](open-risk-evidence.md#risk-37) |
| 38 | 关键系统进程准入 | S2 | 2026-11-22 VM-04 未覆盖，维持待下一次隔离 VM / 授权会话 | Core 准入策略 + Core 配置用例 + Windows 适配器（WMI / IFEO）+ App 页面 | 下一次隔离 VM 验收批次 | [SEC-05 档案](review-tasks/2026-10-31/SEC-05.md) | [取证详情](open-risk-evidence.md#risk-38) |
| 39 | 配置写入工作单元并发 | S2 | 部分闭环（2026-11-22 VM-04）：② 锁文件与卸载路径已取证；① App UI 保存与 Worker `restore-state` 真实并发仍待 | Core 配置写入单元 + App 保存路径 + Worker 快照命令 + 数据目录 ACL | 下一次隔离 VM 验收批次 | [SET-03 档案](review-tasks/2026-10-31/SET-03.md)、[数据与迁移 · 读取、写入和备份行为](../data-and-migrations.md#读取写入和备份行为) | [取证详情](open-risk-evidence.md#risk-39) |
| 40 | 日志写入可靠性 | S3 | 2026-11-22 VM-04 未覆盖，维持待下一次隔离 VM / 授权会话 | Worker 回调 + 共享追加器 + 数据目录 ACL | 下一次隔离 VM / 授权会话 | [LOG-01 档案](review-tasks/2026-10-31/LOG-01.md)、[数据与迁移 · 读取、写入和备份行为](../data-and-migrations.md#读取写入和备份行为) | [取证详情](open-risk-evidence.md#risk-40) |
| 42 | 电源 AC / DC 与供电 / 拓扑呈现 | S3 | 获得混合架构硬件 / 可拔电场景 / 可交互 UI 会话时；2026-11-22 AMD 5800H 单 EfficiencyClass 冻结规则已取证，混合硬件仍待 | Windows 适配器（Power API / 硬件探针）+ App 状态页 | 获得混合架构硬件 / 可拔电场景时 | [PWR-04 档案](review-tasks/2026-10-31/PWR-04.md)、[Windows 系统集成 · 电源计划所有权](../system-integration.md#电源计划所有权) | [取证详情](open-risk-evidence.md#risk-42) |
| 46 | 游戏自动发现 | S3 | 2026-11-22 VM-04 未覆盖，维持待下一次隔离 VM / 授权会话 | Core 折算用例 + Windows 扫描器 + App 游戏优先级页 | 下一次隔离 VM 验收批次 | [FEAT-16](review-tasks/2026-11-07/FEAT-16.md) | [取证详情](open-risk-evidence.md#risk-46) |
| 47 | 首次写入前自动基线快照 | S2 | 2026-11-22 VM-04 未取得“全新创建”序列，维持待下一次隔离 VM / 授权会话 | Core 基线闸 + App 一键 / 快照卡片 + Worker 快照命令 + 数据目录 ACL | 下一次隔离 VM 验收批次 | [FEAT-14](review-tasks/2026-11-07/FEAT-14.md) | [取证详情](open-risk-evidence.md#risk-47) |
| 49 | 配置变更后订阅核对协调器 | S3 | 部分闭环（2026-11-22 VM-04）：漂移重建与 CFG-01 拒绝分支已取证；拒绝时旧订阅保留的例外见已接受条目 55 | Core 协调器 + App 游戏优先级页（真实 WMI 适配器） | 下一次隔离 VM 验收批次 | [RECON-01 档案](review-tasks/2026-11-17/RECON-01.md) | [取证详情](open-risk-evidence.md#risk-49) |
| 51 | 进程身份约束 | S3 | 部分闭环（2026-11-22 VM-04）：① 映像名匹配语义已取证；发布者 / 签名主体立项仍待 | Core 门 + Windows 适配器 + Worker 回调 | 下一次隔离 VM 验收批次（②） | [FEAT-18 档案](review-tasks/2026-11-17/FEAT-18.md) | [取证详情](open-risk-evidence.md#risk-51) |
| 54 | VM-03 两项取证待办 | S3 | ①已闭环（2026-11-22 VM-04）；② runner 接线仍待，停服下的回报能力以本机证据为准 | 安装器（GameOptimizer.nsi 卸载段）+ CI runner | 远端 runner / 隔离 VM 可用时（②） | [VM-03 档案](review-tasks/2026-11-20/VM-03.md) | [取证详情](open-risk-evidence.md#risk-54) |
| 57 | 四个原子写断电行为 | S3 | 获得可模拟断电的隔离 VM / 存储环境，或下一次隔离 VM 验收批次愿意加入断电注入项时 | Core.IO（`DurableFile` + 四个写入者） | 获得可模拟断电的环境时 | [SET-05 档案](review-tasks/2026-11-24/SET-05.md) | [取证详情](open-risk-evidence.md#risk-57) |
| 58 | Worker R2R | S3 | REL-04 实现完成、正式产物待验证（2026-11-28） | CI 工作流 + Worker 发布 | 下一次正式发布 | [REL-04](review-tasks/2026-11-28/REL-04.md)、[REL-03](review-tasks/2026-11-24/REL-03.md) | [取证详情](open-risk-evidence.md#risk-58) |
| 59 | FEAT-29 只读系统体检 | S3 | 下一次隔离 VM / 真机验收批次愿意加入只读体检核对项时；或收到真实机器的体检输出反馈时 | Core.Health（归类映射）+ Windows.Health（键值路径） | 下一次隔离 VM / 真机验收批次时 | [FEAT-29 档案](review-tasks/2026-11-24/FEAT-29.md) | [取证详情](open-risk-evidence.md#risk-59) |

### 可交互 UI 会话与人工点验

| # | 标题 | 严重度 | 当前状态 / 触发条件 | 责任面 | 目标窗口 | 档案 | 取证详情 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 8 | UI 人工视觉与辅助技术验收 | S3 | 存在可交互 UI 会话时；非 100% DPI 机器 / 可改缩放环境；远端 Actions 首跑时 | App UI | 可交互 UI 会话或远端 runner 可用时 | [UI-01](review-tasks/2026-10-06/UI-01.md)、[UI-02](review-tasks/2026-10-31/UI-02.md)、[UI-03](review-tasks/2026-11-07/UI-03.md) | [取证详情](open-risk-evidence.md#risk-8) |
| 14 | 配置不可读时的新行为 | S2 | ① 可交互 UI 会话；③ 下一次配置写入面评审；② 用户反馈“偶发自动优化不生效”时 | App 呈现层 + Core 配置用例 + 机器级数据目录 | 可交互会话（①）；下一次配置写入面评审（③） | [CFG-01 档案](review-tasks/2026-10-24/CFG-01.md)、[数据与迁移 · 读取、写入和备份行为](../data-and-migrations.md#读取写入和备份行为) | [取证详情](open-risk-evidence.md#risk-14) |
| 36 | 更新检查器交互与网络取证 | S3 | 存在可交互 UI 会话时；发布侧打 `vX.Y.Z` tag 后；具备正常系统代理的环境时 | App 关于页 + Windows 适配器（HTTP / 注册表偏好）+ 发布流程 | 可交互会话；正式 vX.Y.Z 发布后（②） | [FEAT-10](review-tasks/2026-10-25/FEAT-10.md)、[NET-01 档案](review-tasks/2026-10-31/NET-01.md) | [取证详情](open-risk-evidence.md#risk-36) |
| 41 | UI 未处理异常分类与可见出口 | S3 | 存在可交互的提升 UI 会话时；仍需独立的受控异常注入通道 | App 全局异常处理器 + `MainWindow` 页面重载 + 组合根 | 可交互提升会话可用时 | [ERR-03 档案](review-tasks/2026-10-31/ERR-03.md)、[架构总览 · 交互式启动](../architecture.md#交互式启动) | [取证详情](open-risk-evidence.md#risk-41) |
| 43 | GUI 快照库 | S2 | 存在可交互的提升 UI 会话时；快照 ACL 与真实恢复序列随条目 29 的隔离 VM 批次 | Core 快照库门面 + App 工具页快照卡片 + 数据目录 ACL | 可交互提升会话；随条目 29 的隔离 VM 批次 | [FEAT-12 档案](review-tasks/2026-10-31/FEAT-12.md)、[数据与迁移 · 状态快照](../data-and-migrations.md#全量状态快照feat-06--feat-12) | [取证详情](open-risk-evidence.md#risk-43) |
| 52 | 每游戏策略继承与覆盖 | S2 | 2026-11-22 VM-04 未覆盖，维持待下一次隔离 VM / 授权会话 | Core 订阅服务 + 退出还原用例 + Worker 回调 | 下一次隔离 VM 验收批次 | [FEAT-19 档案](review-tasks/2026-11-17/FEAT-19.md) | [取证详情](open-risk-evidence.md#risk-52) |

### 远端流水线取证

| # | 标题 | 严重度 | 当前状态 / 触发条件 | 责任面 | 目标窗口 | 档案 | 取证详情 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 34 | CI-02 托管流水线验收 | S3 | 工作流可在与本机历史一致的远端运行后（首次触发填充缓存，第二次验证命中） | CI 工作流 | 远端流水线可用时 | [CI-02 档案](review-tasks/2026-10-25/CI-02.md) | [取证详情](open-risk-evidence.md#risk-34) |
| 45 | CI-03 远端取证 | S3 | 工作流推送远端后：① CodeQL 首扫完成时；② Dependabot 首周 PR 到达时 | CI 工作流（codeql.yml + dependabot.yml） | 远端流水线可用时 | [CI-03 档案](review-tasks/2026-11-07/CI-03.md) | [取证详情](open-risk-evidence.md#risk-45) |
| 48 | 常规 push / PR 质量门禁 | S3 | 2026-11-22 演练阻断：远端 main 仍是旧历史、dispatch 404；新历史进入默认分支后按原方向执行 | CI 工作流（quality.yml + scripts/detect-code-changes.ps1） | 新历史进入默认分支后 | [CI-04 档案](review-tasks/2026-11-17/CI-04.md) | [取证详情](open-risk-evidence.md#risk-48) |
| 50 | 发布版本单一入口 | S3 | 2026-11-22 演练已取证①③④；② 手动触发缺版本输入与正式发布仍待，受远端 main 历史阻断 | CI 工作流（build-release.yml + scripts/resolve-release-version.ps1 + scripts/verify-release-version.ps1） | 正式发布演练 / 打 tag 时 | [REL-01 档案](review-tasks/2026-11-17/REL-01.md)、[REL-02 档案](review-tasks/2026-11-22/REL-02.md) | [取证详情](open-risk-evidence.md#risk-50) |
| 53 | CI-05 action 版本统一 | S3 | 2026-11-22 部分达成：build-release.yml 已首跑、actionlint 全过；coverage / ui-smoke 面仍受远端 main 历史阻断 | CI 工作流（build-release.yml / coverage.yml / ui-smoke.yml） | 远端流水线可用时 | [CI-05 档案](review-tasks/2026-11-20/CI-05.md)、[REL-02 档案](review-tasks/2026-11-22/REL-02.md) | [取证详情](open-risk-evidence.md#risk-53) |

### 发布签名与产品决策

| # | 标题 | 严重度 | 当前状态 / 触发条件 | 责任面 | 目标窗口 | 档案 | 取证详情 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 7 | 高权限发行版 Authenticode 签名 | S2 | 签名证书 / 托管签名服务可用时 | 发布流程 | 签名证书 / 托管签名服务可用时 | [SEC-01](review-tasks/2026-10-06/SEC-01.md)、[SEC-03](review-tasks/2026-10-24/SEC-03.md) | [取证详情](open-risk-evidence.md#risk-7) |
| 27 | App 全进程提权 | S3 | 立项架构改进轮 / 决定收敛提权攻击面时 | App 进程模型 | 架构改进轮立项时 | [SEC-03 档案](review-tasks/2026-10-24/SEC-03.md) | [取证详情](open-risk-evidence.md#risk-27) |
| 30 | 自动更新器 / WinGet 分发签名校验 | S3 | 签名证书 / 托管签名服务可用（条目 7 闭环）且产品决定引入自动更新或 WinGet 分发时 | 发布流程 + 安装器 + （如立项）更新器 | 条目 7 闭环且产品决定引入更新器 / WinGet 时 | [FEAT-07 档案](review-tasks/2026-10-24/FEAT-07.md)、[SEC-03 档案](review-tasks/2026-10-24/SEC-03.md) | [取证详情](open-risk-evidence.md#risk-30) |

### 条件再评估与治理观察

| # | 标题 | 严重度 | 当前状态 / 触发条件 | 责任面 | 目标窗口 | 档案 | 取证详情 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 9 | `AutoOptimizeViewModel` 编排治理 | S3 | MAINT-01 条件①②③任一成立：持续增长 / 第二消费方 / 同类变更频繁冲突 | App ViewModel | MAINT-01 再触发判据成立时 | [MAINT-01](review-tasks/2026-10-06/MAINT-01.md) | [取证详情](open-risk-evidence.md#risk-9) |
| 10 | Core 用户文案隔离 | S3 | COPY-01 再触发判据任一成立时；FEAT-01 / FEAT-04 已覆盖判据①，维持挂起 | Core 用例 + App / Worker 呈现层 | COPY-01 再触发判据成立时 | [COPY-01 档案](review-tasks/2026-10-07/COPY-01.md)、[FEAT-01 档案](review-tasks/2026-10-07/FEAT-01.md)、[dev-spec 评审定案索引](../dev-spec.md#评审定案索引) | [取证详情](open-risk-evidence.md#risk-10) |
| 44 | 代码覆盖率度量与远端证据 | S3 | 现行行 / 分支 ratchet 下限以 [dev-spec 覆盖率基线](../dev-spec.md#覆盖率基线) 为单一来源，四层均强制行 + 分支 ratchet；剩余：按现行逐文件数据补测实际低覆盖文件，并取得远端 coverage workflow 首跑 / 缓存 / 产物 / 摘要 / 覆盖率下降红灯证据 | Core / Windows / App / Worker 测试 + CI 工作流 | 补测试立项；远端流水线可用时（⑤） | [TEST-05 档案](review-tasks/2026-11-07/TEST-05.md) | [取证详情](open-risk-evidence.md#risk-44) |

## 已接受表

评估后维持原判、无需处理的条目，以及**已闭环并留痕**的条目（只读参考，不转为待办、不再跟踪）。

| # | 条目 | 严重度 | 结论 | 目标版本 / 触发窗口 | 档案 |
| --- | --- | --- | --- | --- | --- |
| 5 | 卸载后 64 位视图注册表键壳残留（32 位 NSIS 卸载器只删 WOW6432Node，`HKLM\SOFTWARE\GameOptimizer` 空壳残留） | — | **已闭环（INS-01，2026-10-24）**：安装器统一用 `SetRegView 64` 写 `InstallDir` / 卸载项（与 App / Worker 的 `PerfOptionsBackup` / `PowerPlan` 同视图），安装成功后按精确名清理旧版 32 位键，卸载时两个视图各清一次；断言写在 `batch1` §2/§7 与 `batch7` §2/§5，真机注册表核对与条目 19 同一批执行 | — | [VM-01](review-tasks/2026-10-06/VM-01.md)、[INS-01](review-tasks/2026-10-24/INS-01.md) |
| 31 | Worker 回调路径每次全套 ACL 校验的成本（PERF-01；AGENTS.md 约束 5 冻结"每次 App / Worker 启动校验并修复"） | — | **已接受（2026-10-25）**：开发机两种布局（真实 ProgramData 无 `games.json`；含 `games.json` 的临时已安装布局）各 200 次热路径 + 100 次冷启动，真实 Worker 两回调各 100 次；冷启动 p50 22.6 / 23.0 ms、p95 29.2 / 36.7 ms，占回调端到端 p50 4.7% / 4.8%、p95 4.5% / 5.7%，未达 50 ms / 10% 分诊线；"只校验不修复"无收益（冷 inspect 26.3 ms ≈ 冷 provision 23.0 ms），时间戳跳过最多省 23–37 ms 但使回调路径失去 ACL 漂移收敛——维持原行为，不立项窄化；VM 组未采见条目 32 | — | [PERF-01](review-tasks/2026-10-25/PERF-01.md) |
| 17 | 单实例 / 跨进程写入锁 / 关闭保护（LIFECYCLE-01）只有确定性证据：① 两个 App 实例并发启动的真实时序；② "启动后立刻关窗"的实际延迟关闭与维护完整性；③ App 订阅核对与安装器 `migrate-wmi` 并发执行后的三要素完整性；④ 两个 Worker 回调并发追加 `optimize-events.jsonl` 不丢行；⑤ `Global\` 命名互斥量在 App（管理员）与 Worker（SYSTEM）之间的默认 DACL 是否双方都能打开 | — | **已闭环（VM-02，2026-11-07）**：本机（用户授权以开发机替代隔离 VM）实测——① 第二个实例不执行启动维护、以模态提示阻塞后可正常结束；② 启动后立刻关窗，进程 45 s 内自行退出、未挂死；③ App 启动维护与 3 个 `migrate-wmi` 并发，三者退出码 `0`、`worker.log` 无未处理异常、结束后三件套完整；④ 三条回调并发追加 34 条事件行全部可解析、日志无半行；⑤ SYSTEM 计划任务可打开 `Global\GameOptimizer.SystemState` 并完成 `migrate-wmi`。弹窗文案本身未人工核对（与条目 8 / 41 同批） | — | [LIFECYCLE-01](review-tasks/2026-10-24/LIFECYCLE-01.md)、[VM-02](review-tasks/2026-11-07/VM-02.md) |
| 22 | 数据目录 ACL 的校验与修复（ACL-01 / ACL-02）只有确定性证据：① "普通用户不可写"未在真实标准账户上取证；② `icacls` 失败 → App 首启修复的完整时序未复跑；③ 阻拦基线主体的显式 Deny 不被检查发现；④ 修复会移除管理员手工加的额外授权；⑤ 上级 GPO / 手工继承 Deny 在禁用继承后回填为显式规则的真实环境去留与子对象传播未取证 | — | **已闭环（VM-02，2026-11-07）**：注入 Everyone 授权后目录与 `games.json` 恢复基线、`worker.log` 记录修复前漂移；已加固时二次启动零修复（`icacls` 无变化）；临时标准用户写数据目录被拒绝、读配置与日志成功；额外授权（`S-1-3-0`、`Users:Write`）被移除并留痕；上级继承 Deny 在禁用继承后回填为**显式** Deny、基线三条 Allow 保留、子文件按继承声明传播。`icacls` 失败的首启时序仍在安装轮次复跑 | — | [ACL-01](review-tasks/2026-10-24/ACL-01.md)、[ACL-02](review-tasks/2026-10-25/ACL-02.md)、[VM-02](review-tasks/2026-11-07/VM-02.md) |
| 26 | 门控集成检查（TEST-04）的完整 VM 批次执行与计数记录未采集：10 例 `GAMEOPTIMIZER_ITEST` 门控用例中 8 例只读已在开发机执行，2 例 WMI 写入验证未执行 | — | **已闭环（VM-02，2026-11-07）**：`GAMEOPTIMIZER_ITEST=1` 下 10 例门控检查全部真实执行、0 skipped（含 2 例 WMI 写入验证，自建对象在批次后无残留）。首轮 9 通过 + 1 失败，失败项为该用例自身的陈旧断言（F-1，产品行为正确），修复后复跑 267/267 通过；确定性用例与门控检查分开计数 | — | [TEST-04](review-tasks/2026-10-24/TEST-04.md)、[VM-02](review-tasks/2026-11-07/VM-02.md) |
| 6 | 静默卸载不提示"删除用户数据"（观察 ④：无 `/SD` 的 MessageBox 静默模式直接取默认"否"；当前行为与推荐默认"保留"一致，仅交互式卸载弹窗） | — | **已闭环（VM-03，2026-11-20）**：卸载数据对话框显式固化 `/SD IDNO`——静默卸载（`/S`）恒保留 `%ProgramData%\GameOptimizer` 的配置与日志，不再依赖 `MB_DEFBUTTON2` 按钮顺序这一隐式事实；处置方向的"写入文档"半边由 [system-integration.md](../system-integration.md)"用户数据保留语义"条目与[使用指南](../使用指南.md)卸载节覆盖。产品若未来决定静默卸载需要交互提示，再行立项；`/SD` 变更的 batch1 §7 / batch6g 场景复核随条目 54 的隔离 VM 复跑执行 | — | [VM-01](review-tasks/2026-10-06/VM-01.md)、[VM-03](review-tasks/2026-11-20/VM-03.md)、[验收记录](../vm-acceptance-2026-10-07.md) |
| 55 | migrate-wmi 的散落清理在 CFG-01 拒绝 / 创建失败时移除稳定命名旧订阅（VM-04 执行轮发现） | — | **已闭环（2026-11-24 MIG-02，见 [MIG-02 档案](review-tasks/2026-11-24/MIG-02.md)）**：`CleanResidual` 按迁移结局跳过 `Failed` 的稳定命名消费者，只清非稳定散落副本，终验如实失败 | — | [MIG-02](review-tasks/2026-11-24/MIG-02.md)、[VM-04 档案](review-tasks/2026-11-22/VM-04.md) |
| 56 | NSIS 两进程卸载器不向 Uninstall.exe 传播退出码（VM-04 执行轮发现） | — | **已闭环（2026-11-25 INS-04，见 [INS-04 档案](review-tasks/2026-11-24/INS-04.md)）**：`Uninstall.exe` 改为可传播退出码的启动器（核心 `UninstallCore.exe` 承载原卸载段），本机实机验收失败返回 1、`/FORCE` 返回 0；隔离 VM 的 batch7 停 WinMgmt 批次未重跑 | — | [INS-04](review-tasks/2026-11-24/INS-04.md)、[VM-04 档案](review-tasks/2026-11-22/VM-04.md) |
| 60 | 卸载的递归删除边界：安装完成之后被放入安装目录的外来文件仍会随 `RMDir /r "$INSTDIR"` 删除；覆盖升级不清理"上一版本发布中已移除"的文件（两者都在经门禁证明为空或本工具专属的目录内） | — | **已接受（INS-05，2026-12-01）**：安装门禁（盘符根 / UNC 根 / 系统根 / 非空非专属目录拒绝，静默退出码 5）与卸载前根目录 + 自有标记复核已消除"装进共享目录后卸载删用户文件"的主风险；"按安装清单删除"需要编译期文件清单（NSIS 无运行时清单原语），对约 670 个发布文件引入清单会员判定不成比例，且无提升会话无法在本机做强验证——维持现状。升级残留只含本工具历史发布过的程序文件（.NET / WinUI 按 deps.json / pri 显式解析，不会被旧文件劫持），卸载时随目录整体移除 | — | [INS-05](review-tasks/2026-11-30/INS-05.md) |
