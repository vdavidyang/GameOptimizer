# 安全策略（SECURITY.md）

## 支持的版本

项目处于单维护者阶段，不维护多版本分支：安全修复只进 `main` 并随下一个 Release 发布。

| 版本 | 支持状态 |
| --- | --- |
| 最新发布的 `vX.Y.Z` Release（及 `main` 最新提交） | 接收安全修复 |
| 更早版本 | 不再单独修复，请先升级到最新 Release |

## 如何报告漏洞

请使用 GitHub 的**私密漏洞报告**渠道：仓库页 → Security 标签页 → "Report a vulnerability"。
不要在公开 Issue 中描述可被利用的细节。

- 报告请尽量包含：受影响的版本 / 提交、复现步骤、影响评估（是否需要管理员交互、是否触及系统写入面）。
- 单维护者项目，无法承诺固定响应时限；通常在数天内确认并给出评估，修复随下一个 Release 发布。
- 属于依赖组件的既有 CVE 请同时向上游报告。

## 威胁模型摘要

GameOptimizer 是 Windows 高权限工具：App 全进程 `requireAdministrator` 运行，Worker 在
SYSTEM 上下文被 WMI 永久订阅回调。信任边界与已知攻击面：

1. **高权限 App**：WinUI 渲染、JSON 解析、文件选择器均运行在管理员完整性级别——UI 层被攻破即
   获得管理员上下文。这是登记在案的长期收敛方向（开放风险条目 27：UI 降权 + 经窄接口提权执行
   系统写入），现行交付不变。
2. **配置 JSON 输入面**：`games.json` / 导入文件是机器级配置的用户输入。旧版用户配置的自动导入由
   `LegacySettingsImportPolicy` 限定来源（当前用户与安装目录之外需显式确认）；手工导入则由用户选择文件，
   经 `SettingsTransferService` 的大小、schema、结构、差异预览与 `ProcessTargetPolicy` 准入校验后确认写入，
   不套用旧版导入的来源目录限制。关键系统进程由 `ProcessTargetPolicy` 拒绝——永不写入、永不监控。
   导入文件本身不受签名 / MAC 校验保护：能写 `%ProgramData%\GameOptimizer` 的本地攻击者即能影响优化目标，
   目录 ACL（Users 只读 + 继承禁用 + 每次启动校验修复）是当前防线。
3. **WMI 回调命令行**：四个 WMI 永久订阅的 `CommandLineEventConsumer` 使用固定对象名，
   命令模板固定为带引号的已安装 `GameOptimizer.Worker.exe` 绝对路径、固定回调子命令和固定工作目录；
   订阅写入收敛在跨进程互斥量与事务化替换（失败恢复快照）之下，删除只匹配精确对象名（binding 按精确 `__RELPATH`）。
4. **安装器与发布物**：NSIS Setup.exe 以管理员权限安装。Release 附件包含 SHA256SUMS.txt
   （哈希只证明完整性，不证明来源）。发布流水线在配置签名凭据时对产物进行 Authenticode 签名并验证 SHA-256 + RFC3161
   时间戳；签名结论以各 Release 的说明和[发布检查单](docs/release-checklist.md)为准。
   各 Release 的第三方组件构成以随附的 CycloneDX SBOM（App / Worker 各一份）为准。
5. **不触碰的游戏面**：本工具从不修改游戏内存或游戏二进制文件；针对游戏目录的唯一文件删除功能是
   用户发起、预览先行、结构校验的 League `Cross` 缓存清理（不跟随 reparse 点）。其余文件删除只发生在本工具自己的安装目录、
   `%ProgramData%\GameOptimizer` 数据目录内（由卸载选择、清单卸载、快照/备份管理或日志轮转触发），或写入用户显式选择的目标文件。

## 范围

- **在范围内**：本仓库的产品代码（App / Worker / Core / Windows）、NSIS 安装器、CI 发布链。
- **不在范围内**：运行环境自身的漏洞（Windows / WMI / 驱动）、依赖第三方组件的既有 CVE
  （请向上游报告）、针对最终用户的社会工程。
