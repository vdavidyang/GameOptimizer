# 开放风险登记表

> 建立日期：2026-10-07（2026-10-06 工程 Review 轮收口后建立）。
> 初稿来源：[2026-10-06 轮计划 §9 剩余风险](../archive/engineering-review-execution-plan-2026-10-06.md)
> 与 [VM-01 验收记录](../vm-acceptance-2026-10-07.md)"未验收项"的逐条提取与分诊。
> 当前测试计数：[dev-spec 当前测试基线](../dev-spec.md#当前测试基线)。

## 用途与维护规则

- 本表是跨任务档案的**统一检索面**：每条登记的语义以「档案」列指向的任务档案 / 验收记录为准
  （任务档案写完即冻结），登记表不复制执行证据，只保留条目 / 触发条件 / 处置方向 / 责任面 / 档案链接。
- **新任务的剩余风险在任务收口时同步登记**：仍需后续动作或条件触发的条目进「条件触发表」；
  评估后维持原判、无需处理的条目进「已接受表」作为只读参考（不转为待办）。
- 条件触发条目**不立项**：仅在触发条件成立时按当轮工程 Review 流程重新评估立项，登记表条目本身不携带承诺。
- 条目新增 / 状态变化时须与档案链接逐一核对（不允许凭空增删语义）；条目闭环时从条件触发表移除
  或移入已接受表并注明，同时在所属任务档案留痕。

## 条件触发表

| # | 条目 | 触发条件 | 处置方向 | 责任面 | 档案 |
| --- | --- | --- | --- | --- | --- |
| 1 | >64 逻辑处理器环境未验证实际掩码行为（SYS-01 定案路径已由 Core 测试锁定） | 获得 >64 逻辑处理器的隔离 VM / 机器时 | 用 `scripts/vm-acceptance/` 批次 4 在该机器记录游戏亲和性实际掩码（应仅清主组 bit 0）与反作弊末核拒绝行为 | Windows 适配器（进程亲和性）+ Core | [SYS-01](review-tasks/2026-10-06/SYS-01.md)、[VM-01](review-tasks/2026-10-06/VM-01.md) |
| 2 | 重启后 WMI 订阅持久性未执行（VM-01 验收矩阵"Worker 会话行为"后半） | 重启验收机或 VM 后 | 再次触发回调，核对订阅三件套仍存在、Worker 正常写 `worker.log` | WMI 订阅 | [VM-01](review-tasks/2026-10-06/VM-01.md)、[验收记录](../vm-acceptance-2026-10-07.md) |
| 3 | 一次性隔离 VM 复跑（开发机验收的既有状态耦合排除） | 正式发行前 | 在可还原快照的干净 VM 复跑安装 / 升级 / 卸载矩阵 | 安装器 + 验收流程 | [VM-01](review-tasks/2026-10-06/VM-01.md)（未验收项 5） |
| 4 | 真实游戏 / 反作弊进程实测（合成链路批次 4 已闭环，属可选验证） | 用户愿意在验收机启动真实游戏 / 对局时 | 用真实 SGuard / 游戏进程复跑批次 4 观测回调行为 | 回调链路 | [VM-01](review-tasks/2026-10-06/VM-01.md)（未验收项 2） |
| 5 | 卸载后 64 位视图注册表键壳残留（发现 ③：32 位 NSIS 卸载器只删 WOW6432Node；`HKLM\SOFTWARE\GameOptimizer` 空壳残留，内容为空、无功能影响） | 排期卸载行为改动时 | Worker `uninstall` 末尾删除自身键壳，或安装器对该键改用 `SetRegView 64`；修复后以卸载后注册表核对验收 | Worker / 安装器 | [VM-01](review-tasks/2026-10-06/VM-01.md)、[验收记录](../vm-acceptance-2026-10-07.md) |
| 6 | 静默卸载不提示"删除用户数据"（观察 ④：无 `/SD` 的 MessageBox 静默模式直接取默认"否"；当前行为与推荐默认"保留"一致，仅交互式卸载弹窗） | 产品决定静默卸载需要提示时 | 固化 `/SD` 语义并写入文档，或改为 Worker 卸载命令内交互；写入使用说明 | 安装器 | [VM-01](review-tasks/2026-10-06/VM-01.md)、[验收记录](../vm-acceptance-2026-10-07.md) |
| 7 | 高权限发行版的来源可信度（未做 Authenticode 签名，release workflow 无签名 / 哈希步骤） | 签名证书 / 托管签名服务可用时 | 立项 SEC-01：workflow 最小权限发布 job 签名 Setup.exe + 附 SHA-256 清单 + 权限审查；同步收敛 README / 使用指南的杀软排除项建议 | 发布流程 | [SEC-01](review-tasks/2026-10-06/SEC-01.md) |
| 8 | UI 交互式人工检查未执行（1040 × 720 默认 / 窄窗 / 高对比度 / 200% 文本缩放；无裁切由自适应列构造保证，未做人工核验；FEAT-01 新增的"优化事件"页同在此项内——表头与行的列边界由 ItemsControl 构造保证对齐，但未在真机看过） | 存在可交互 UI 会话时（当前构建 requireAdministrator 且无交互会话） | 按 [DESIGN.md](../../DESIGN.md) 清单完成人工验收，再评估真机 UI 自动化是否纳入 Windows CI/VM | App UI | [UI-01](review-tasks/2026-10-06/UI-01.md) |
| 9 | `AutoOptimizeViewModel` 编排治理（MAINT-01 ViewModel 部分，条件触发跟踪观察中） | MAINT-01 档案登记的条件 ①②③ 任一成立：无功能需求的持续增长 / 结果文案出现第二消费方 / 同类变更频繁冲突 | 按档案方向拆分辅助类型，以 App 交互用例锁定绑定与操作结果语义；届时合并 `StatusViewModel.Describe` 的近似 WMI 状态文案实现 | App ViewModel | [MAINT-01](review-tasks/2026-10-06/MAINT-01.md) |
| 10 | Core 用例返回的 `Message` 即中文用户文案，展示文案未与 Core 隔离（COPY-01 条件触发项；2026-10-08 触发评估：条件未成立，任务未执行） | [COPY-01 档案](review-tasks/2026-10-07/COPY-01.md)登记的再触发判据任一条成立：① 候选落地时需读结构化结局（**FEAT-01 已于 2026-10-08 按形态 B 落地：Worker 另写结构化事件、界面不解析中文日志行；FEAT-04 亦于同日落地：诊断报告消费纯结构化模型、分节失败的 `Error` 是技术详情而非文案、呈现文本由 App / Worker 侧自行渲染——判据①的全部半边均不成立，维持挂起**） ② 出现第二语言真实需求（须同时在 App 建资源机制，单改 Core 无收益）③ 消息成为跨进程契约（导出格式、UI 之外的消费方；**新增：`logs\optimize-events.jsonl` 的五个字段已是机器级契约，但它不含文案，故不构成判据**） | 用例返回结构化错误码 / 枚举 + 技术详情，呈现层映射文案；**开工第一步是分类而非移动**——三类不可外提项（`KnownIdentifiers.PowerPlanName` 冻结系统名 / `DefaultSettings` 条目名属用户数据 / `PriorityNames` 属 Core 职责）、实测规模与断言重切成本见 [COPY-01 档案](review-tasks/2026-10-07/COPY-01.md)（现成落点：ERR-01 的 `OperationStatus.IsFailure` 单点、MAINT-02 的 `ViewModelText.cs`） | Core 用例 + App / Worker 呈现层 | [COPY-01 档案](review-tasks/2026-10-07/COPY-01.md)、[FEAT-01 档案](review-tasks/2026-10-07/FEAT-01.md)、[dev-spec 评审定案索引](../dev-spec.md#评审定案索引) |
| 11 | 优化事件记录（`logs\optimize-events.jsonl`）是新增的机器级**写入**面，隔离 VM 真机证据未采集：SYSTEM 上下文首次创建该文件、ACL 继承、5 MB 轮转与卸载保留 / 删除路径 | 下一次隔离 VM 验收批次执行时（`GAMEOPTIMIZER_ITEST=1` 或批次 4 回调端到端） | 用 `scripts/vm-acceptance/batch4-callbacks.ps1` §6b 断言：文件由回调生成、字段恰为五个结构化项、两条命令各写自己的命令名、`Skipped` 逐条存在、并打印文件 ACL 与目录加固口径比对；随后批次 1 确认卸载"保留数据"路径下文件仍在、"删除数据"路径下随目录一并删除 | Worker 回调 + 机器级数据目录 + 安装器 | [FEAT-01 档案](review-tasks/2026-10-07/FEAT-01.md)、[测试与 VM 验收](../testing-and-vm-acceptance.md) |
| 12 | 配置导入改写机器级 `games.json` 且（订阅开启时）触发 WMI 重建，隔离 VM 真机证据未采集；另外 WinUI 文件选择器在**提升权限**下的真实可用性未在真机点过（API 选择有官方文档依据，但本应用 `requireAdministrator`） | 下一次隔离 VM 验收批次执行时；存在可交互 UI 会话时（当前无可交互会话） | ① 用 `scripts/vm-acceptance/batch3-subs-ifeo-power-cross.ps1` §5 与 harness 的 `config-export` / `config-preview` / `config-import` 子命令断言：导出文件与 `games.json` 同格式且 UTF-8 无 BOM、预览前后 `games.json` 哈希不变且无 `.bak`、导入生成 `games.json.Import-<时间戳>.bak` 且内容 = 覆盖前原文件（打印备份 ACL）、同名覆盖与新条目并入、导入文件外的现有条目保持不变、导入后相关性订阅 WQL 按新列表收敛且三件套完整；② 在有交互会话的机器上点一次"导出配置"与"导入配置"，确认两个选择器在提权下能正常弹出并返回路径（失败时的表现应是"取消且不写任何数据"并留日志） | Core 配置用例 + App 页面 / 选择器 + 机器级数据目录 | [FEAT-03 档案](review-tasks/2026-10-07/FEAT-03.md)、[数据与迁移 · 配置导出 / 导入](../data-and-migrations.md)、[测试与 VM 验收](../testing-and-vm-acceptance.md) |
| 13 | 一键自检诊断报告（FEAT-04）的**报告内容**未在真实机器手工核对（真实订阅三要素、IFEO 备份名单、电源计划激活态、真实 DACL 加固口径与报告分节的逐项对照；全程只读、无系统写入面，故不属隔离 VM 验收行） | 与本轮顺延的 WMI / IFEO 真机复跑（条目 1 / 2 / 11）合并执行时 | 按 [测试与 VM 验收](../testing-and-vm-acceptance.md) 验收矩阵"自检诊断报告内容核对"行执行：工具页"生成报告" + Worker `selfcheck` 逐节行对照，七分节与机器真实状态一致、分节失败只标注该节、脱敏后用户名与路径不出现在文本、复制内容与页面一致 | Core 诊断聚合 + Windows ACL 检查 + Worker selfcheck 留痕 + App 工具页 | [FEAT-04 档案](review-tasks/2026-10-07/FEAT-04.md)、[系统集成 · Worker 命令契约](../system-integration.md)、[dev-spec 评审定案索引](../dev-spec.md#评审定案索引) |
| 14 | 配置不可读时的新行为（CFG-01）只经确定性测试与真实文件共享冲突覆盖：① "配置不可读，自动优化已暂停"与"上次读取成功的配置"文案未在交互式会话人工核验；② 杀软扫描窗口下的重试时长（3 次 × 40 ms）未在真实安全软件环境下计时；③ 导入 / 保存路径在配置不可读时仍以兜底列表为编辑 / 合并起点（写前有 `.Import-*.bak` / `.Invalid-*.bak` 备份、界面已提示暂停），未改为强阻断 | ① 存在可交互 UI 会话时；③ SET-02（导入 / 备份边界）开工时；② 用户反馈"偶发自动优化不生效"时 | ① 按 [DESIGN.md](../../DESIGN.md) 清单核对状态页与工具页的来源行文案，确认与诊断报告一致且不误导为"用户没有配置"；② 用杀软实时扫描压测 `games.json` 读写，确认回调不会因一次占用被降级为暂停（必要时按任务档案调整重试次数 / 间隔，不改门禁语义）；③ SET-02 定案时决定是否在配置不可读时拒绝导入 / 保存，并同步 `data-and-migrations.md` | App 呈现层 + Core 配置用例 + 机器级数据目录 | [CFG-01 档案](review-tasks/2026-10-24/CFG-01.md)、[数据与迁移 · 读取、写入和备份行为](../data-and-migrations.md#读取写入和备份行为) |
| 15 | WMI 订阅替换事务（WMI-01）的真实 WMI 语义未在隔离 VM 取证：`__EventFilter` / `CommandLineEventConsumer` 同名 `Put` 的更新语义、`<稳定名>.staging` 预创建对象的创建与回收、绑定删除的真实失败形态，以及"替换失败并恢复后旧订阅仍能触发回调" | 下一次隔离 VM 验收批次执行时（`GAMEOPTIMIZER_ITEST=1`，或批次 3 的订阅场景复跑） | 用 `scripts/vm-acceptance/batch3-subs-ifeo-power-cross.ps1` 的订阅场景：① 记录一次成功替换的对象创建 / 删除顺序；② 受控注入让替换中途失败（例如临时停 WMI 服务 / 收紧权限），断言旧三件套仍在且文案含"旧订阅已按快照恢复"；③ 让绑定建不起来，断言报失败且文案含"需人工处理"；④ 替换成功后启动一次已配置进程，断言回调仍触发；⑤ 确认无 `<稳定名>.staging` 残留 | Windows 适配器（WMI 订阅事务） | [WMI-01 档案](review-tasks/2026-10-24/WMI-01.md) |
| 16 | WMI 订阅完整度收敛（WMI-02）的真机语义未取证：partial 残留被补齐时的对象创建 / 删除顺序、空列表禁用订阅后回调确实不再触发、只剩一端的悬空绑定在状态模型里不可观测 | 下一次隔离 VM 验收批次执行时（可与条目 15 同一批执行） | 在干净 VM 上：① 手工删掉一条订阅的 binding（保留 filter / consumer），启动 App 后断言核对结果为"已补齐"且三要素重新齐全；② 配置只剩一个游戏并开启订阅，删除该游戏后保存，断言订阅三件套被移除、页面提示"已禁用"且再启动该进程不再触发 `worker.log` 回调；③ 只删掉 filter 后启动，断言状态页显示链路不完整、启动核对补齐并清理悬空绑定 | Windows 适配器（WMI 订阅事务）+ Core 核对用例 + App 提示 | [WMI-02 档案](review-tasks/2026-10-24/WMI-02.md) |
| 17 | 单实例 / 跨进程写入锁 / 关闭保护（LIFECYCLE-01）只有确定性证据：① 两个 App 实例并发启动的真实时序；② "启动后立刻关窗"的实际延迟关闭与维护完整性；③ App 订阅核对与安装器 `migrate-wmi` 并发执行后的三要素完整性；④ 两个 Worker 回调并发追加 `optimize-events.jsonl` 不丢行；⑤ `Global\` 命名互斥量在 App（管理员）与 Worker（SYSTEM）之间的默认 DACL 是否双方都能打开（打不开时按"未写入 / 无保护"如实失败并留痕，不会静默写） | 下一次隔离 VM 验收批次执行时（可与条目 15 / 16 同一批执行） | 按 [测试与 VM 验收](../testing-and-vm-acceptance.md) 矩阵"并发与生命周期"行执行：双重启动第二个实例必须提示后退出且 `games.json` 无第二次导入痕迹；启动维护进行中关窗应延迟并最终自动关闭、`gui.log` 有"后台维护完成"；手工触发 `Worker.exe migrate-wmi` 与 App 启动维护重叠，断言 `worker.log` 不出现交错或"等待锁超时"以外的异常、最终三要素齐全；同时触发两条回调后核对事件文件行数与完整性 | Windows 适配器（命名互斥量）+ App 启动路径 + Worker 回调 | [LIFECYCLE-01 档案](review-tasks/2026-10-24/LIFECYCLE-01.md) |
| 18 | 电源计划按固定 GUID 识别后的真机语义（PWR-01）未取证：同名不同 GUID 方案的冲突判定、被改名方案的认领与改回名称、`/changename` / `/setactive` / 单条设置项失败的补偿结果，以及真实 `powercfg /duplicatescheme {模板} {固定 GUID}` 是否稳定接受目标 GUID（孤儿防护依赖该假定）；另：`powercfg` 仍是 22 次进程启动（Power API 迁移归 PWR-02） | 下一次隔离 VM 验收批次执行时（可与条目 15 / 16 / 17 同一批执行，用批次 3 的电源计划场景） | 在干净 VM 上：① 手工复制一份内置"高性能"并改名为 `游戏专用高性能`（GUID 不同），在 App 启用电源计划 → 断言零写入、失败文案含对方 GUID 且对方方案未被改名；② 把本工具方案改名后启用 → 断言复用同一 GUID、名称改回标准名称、状态页与诊断报告同步；③ 用非管理员上下文或受控失败注入让 `/changename`、`/setactive` 与单条 `/setacvalueindex` 失败 → 断言复制出的方案被删除（或残留 GUID 如实打印）与设置项的逐项警告；④ 关闭电源计划 → 断言恢复记录的原方案（记录不可用时回退"平衡"）；⑤ 连续启用 / 关闭两次，断言方案数量与 `PreviousActiveSchemeGuid` 记录不累积 | Windows 适配器（powercfg / 检查器）+ Core 电源计划用例 + App 呈现 | [PWR-01 档案](review-tasks/2026-10-24/PWR-01.md) |

## 已接受表

（评估后维持原判、无需处理的条目，只读参考，不转为待办。暂无条目。）
