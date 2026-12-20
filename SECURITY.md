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
3. **WMI 回调命令行**：四个 WMI 永久订阅的 `CommandLineEventConsumer` 以固定对象名调用已安装
   由 `GameOptimizer.Worker.exe` 执行；订阅写入收敛在跨进程互斥量与事务化替换（失败恢复快照）之下，
   删除只匹配精确对象名。
4. **安装器与发布物**：NSIS Setup.exe 以管理员权限安装。发布附件附带 `SHA256SUMS.txt`
   （哈希仅证完整性，不证来源）；Authenticode 签名接入点已在发布流水线落地（SHA-256 + RFC3161
   时间戳，签名后逐项验证），正式签名待签名证书——未签名期间发布说明会如实注明（见
   [发布检查单](docs/release-checklist.md)）。各 Release 的第三方组件构成以随附的 CycloneDX
   SBOM（App / Worker 各一份）为准。
5. **不触碰的游戏面**：本工具从不修改游戏内存或游戏二进制文件；唯一的文件删除功能是用户发起、
   预览先行、结构校验的 League `Cross` 缓存清理（不跟随 reparse 点）。

## 范围

- **在范围内**：本仓库的产品代码（App / Worker / Core / Windows）、NSIS 安装器、CI 发布链。
- **不在范围内**：运行环境自身的漏洞（Windows / WMI / 驱动）、依赖第三方组件的既有 CVE
  （请向上游报告）、针对最终用户的社会工程。
