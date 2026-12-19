; GameOptimizer NSIS 安装脚本（WinUI 3 / .NET 10，唯一分发形式）
; 由 scripts/build-winui.ps1 / CI 通过 /DVERSION=x.y.z 与 /DROOT=<仓库根绝对路径> 传入。
; 用法： makensis.exe /DVERSION=1.0.0 /DROOT=E:\path\to\repo src\Installer\GameOptimizer.nsi
;
; 部署策略（P2 确定）：自包含 Windows App SDK Runtime（WindowsAppSDKSelfContained=true）
;   —— 安装包免装 Runtime、免引导组件；自包含 App 发布目录约 170MB，实际 Setup.exe 大小取决于发布构建与压缩结果（见 P2 报告 §3）。
; Worker 安装到 $INSTDIR\Worker 子目录：P4 的 WMI CommandLineEventConsumer 将以绝对路径引用它。
; 机器级数据目录：%ProgramData%\GameOptimizer（SYSTEM / Administrators 完全控制，Users 只读）。
;
; 升级路径（P6）：全新安装默认使用 64 位程序目录 $PROGRAMFILES64；旧版安装通过同一
; InstallDir 注册表键（Software\GameOptimizer）被沿用，因此覆盖升级
; 落在原目录、不会强制搬迁。安装段在 migrate-wmi 成功后
; 清理旧版 PowerShell / WPF 入口文件（见下），失败则原样保留以便回退。
;
; 归属与门禁（INS-01 定案）：
;   1) 注册表视图统一为 64 位（SetRegView 64）：InstallDir 与卸载项与 App / Worker 写的
;      PerfOptionsBackup / PowerPlan 同在 HKLM\SOFTWARE\GameOptimizer 的 64 位视图，不再分裂成
;      WOW6432Node 与 64 位两处；旧版 32 位安装器写的键在安装 / 卸载时按精确名清理（开放风险 5 闭环）。
;   2) 安装 / 升级 / 卸载前检测本工具的程序是否在运行：交互模式提示用户关闭并重试，
;      静默模式请求正常退出后有限等待；仍不退出则中止并返回退出码 3（不覆盖运行中的文件）。
;   3) 卸载清理失败时**保留安装文件与 Worker** 并给出恢复指引：删掉 Worker 会让残留的 WMI 订阅
;      指向不存在的回调目标（永久断链、自动优化失效且没有修复入口）。显式 "/FORCE" 才强制删除。
;   4) 卸载前由 Worker 复核四条订阅确已不存在（Core 用例的收尾校验），失败即走第 3 条。
;   5) 安装段两处 File /r 复制失败即中止（退出码 2，INS-02）：复制期间旧 Worker 可被 WMI 回调
;      拉起占住 exe，覆盖失败不检查就会以退出码 0 交付新旧混合的发布目录。
;   6) 卸载入口 $INSTDIR\Uninstall.exe 是可传播退出码的启动器（INS-04 定案，候选②）：真正的卸载
;      逻辑由 WriteUninstaller 写出的 $INSTDIR\UninstallCore.exe 承担（卸载段不变）。NSIS 卸载器
;      默认两进程模式的外层退出码恒为 0，调用方无法得知清理失败；启动器（安装器模式，退出码可传播）
;      把参数原样转发并以 _?=$EXEDIR 单进程原地运行核心，再用 ExecWait 取回并透传退出码，
;      成功后延迟删除仅剩启动器自身的安装目录。源码：GameOptimizer.UninstallLauncher.nsi。
;   7) 安装目录门禁、清单边界与 Shell 上下文（INS-05 / INS-07 / FEAT-44）：目录页离开时与静默安装段内都校验目标目录 ——
;      拒绝盘符根 / UNC 服务器或共享根 / 主要系统根目录，非空目录必须是本工具现有安装（含 App
;      或 Worker 标记），从源头杜绝装进共享目录（如 D:\Games）后卸载误删用户文件；快捷方式
;      使用 all-users 上下文（公共桌面 / 所有用户开始菜单，安装与卸载对称），跨账户 UAC 提权
;      时不再落进管理员个人 profile。卸载段先按安装目录外的 ProgramData 清单校验并逐项删除登记文件，
;      外来文件与目录保留并报告；启动器收尾为非递归清理（只删自身文件，目录非空则保留）。

Unicode true ; 以 UTF-8 处理含中文的脚本（避免 Bad text encoding）

!ifndef VERSION
  !define VERSION "1.0.0"
!endif

; REL-01：安装器自身的版本资源 —— 发布链一致性断言（scripts/verify-release-version.ps1）
; 读取 Setup.exe 的版本信息与解析出的发布版本比对；VIProductVersion 必须是四段数字。
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "GameOptimizer"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileDescription" "GameOptimizer 安装程序"
VIAddVersionKey "FileVersion" "${VERSION}"

; 安装器 / 卸载器退出码（唯一出口值，供无人值守安装与验收脚本判定）
!define EXIT_CLEANUP_FAILED 1   ; 卸载清理未完成，已保留安装文件（未删除任何程序文件）
!define EXIT_COPY_FAILED 2      ; 安装段文件复制失败（INS-02：混合版本目录不可接受，中止并如实报错）
!define EXIT_INSTANCE_RUNNING 3 ; 检测到本工具的程序仍在运行，安装 / 升级 / 卸载未开始
!define EXIT_MANIFEST_FAILED 6  ; 安装清单损坏、校验或删除失败（INS-07 / FEAT-44）
!define EXIT_INVALID_INSTALL_DIR 5 ; 静默安装的目录未通过安全校验（INS-05：未改动任何文件）

; 项目根目录：优先使用命令行传入的 /DROOT（build-winui.ps1 / CI 提供绝对路径），
; 否则回退当前工作目录（需从仓库根运行 makensis）。
!ifdef ROOT
  !define REPO "${ROOT}"
!else
  !define REPO "."
!endif
!define APP_PUBLISH "${REPO}\artifacts\publish\app"
!define WORKER_PUBLISH "${REPO}\artifacts\publish\worker"
; INS-04：卸载启动器（独立编译，见 GameOptimizer.UninstallLauncher.nsi）
!define LAUNCHER_EXE "${REPO}\artifacts\publish\uninstaller\Uninstall.exe"
!define INSTALL_MANIFEST_SCRIPT "${REPO}\scripts\install-manifest.ps1"
!define BUILD_MANIFEST "${REPO}\artifacts\publish\install-manifest.json"
!define LICENSE_FILE "${REPO}\LICENSE"
!define ICON_FILE "${REPO}\src\GameOptimizer.App\Assets\AppIcon.ico"
!define OUTFILE "${REPO}\GameOptimizer-${VERSION}-Setup.exe"

; 广播环境变量变更（卸载段清理旧版 HKCU 变量后通知已打开进程）
!define MY_WM_WININICHANGE 0x1A
!define MY_HWND_BROADCAST 0xFFFF

; ----------------------------- 头文件 -----------------------------
!include "MUI2.nsh"
!include "FileFunc.nsh" ; 解析静默 /D= 原始目标，避免 NSIS 对无效 UNC 路径静默回退到默认目录
!insertmacro GetParameters
!insertmacro GetOptions
!include "LogicLib.nsh" ; ${If} 判断 icacls 退出码与卸载清理结局
!include "StrFunc.nsh" ; ${StrStr} 用于在 tasklist 成功输出中查找映像名

Var DataDir      ; %ProgramData% 路径（安装/卸载段共用）
Var ForceMode    ; "1" = 显式 /FORCE（卸载清理失败也强制删除安装文件）
Var RunningImage ; 检测阶段发现的运行中映像名（空 = 本工具没有程序在运行）
Var ManifestOutcome ; 安装清单脚本输出的结构化结局
Var InstanceProbeStatus ; 运行中程序探测结论：0 = 未运行，1 = 运行，2 = 未知
Var InstanceProbeError  ; 探测失败的可诊断原因（仅在 InstanceProbeStatus = 2 时使用）
Var InstallDirProblem ; INS-05：安装目录校验结论（空 = 通过；否则为中文原因）
Var RequestedInstallDir ; 原始 /D= 目标，避免 NSIS 对不可解析路径静默回退到默认目录

; ----------------------------- 基本信息 -----------------------------
Name "GameOptimizer ${VERSION}"
OutFile "${OUTFILE}"
; 全新安装进入 64 位程序目录；覆盖升级沿用注册表里的原安装目录（由 .onInit 双视图解析），
; 因此旧版本安装目录保持不变，不会被强制搬迁。
InstallDir "$PROGRAMFILES64\GameOptimizer"
; NSIS 默认会把盘符根 / UNC 根的 /D= 目录回退到默认安装目录，静默安装可能因此
; 成功安装到别处。允许原始目标进入下方 ValidateInstallDir，由产品门禁统一拒绝并返回 5。
AllowRootDirInstall true
RequestExecutionLevel admin ; 写入 Program Files / HKLM / ProgramData ACL 需要管理员
SetCompressor /SOLID lzma
${Using:StrFunc} StrStr
${Using:StrFunc} UnStrStr
${Using:StrFunc} StrCase
${Using:StrFunc} UnStrCase

; ----------------------------- UI 设置 -----------------------------
!define MUI_ABORTWARNING
!define MUI_ICON "${ICON_FILE}"
!define MUI_UNICON "${ICON_FILE}"
!define MUI_WELCOMEPAGE_TEXT "GameOptimizer 是一个 Windows 游戏性能优化工具，可调整游戏 / 反作弊进程的 CPU 与 I/O 优先级、创建游戏专用电源计划等。$\r$\n$\r$\n本安装包需要管理员权限，并会将机器级配置与日志安装到 %ProgramData%\GameOptimizer（普通用户只读）。"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "${LICENSE_FILE}"
; INS-05：目录页离开时校验目标目录（盘符根 / UNC 根 / 系统根目录 / 非空非专属目录一律拒绝，
; 留在目录页让用户重选）；静默安装不显示页面，由 Section "Main" 的同一校验兜底。
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE ValidateInstallDirPage
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "SimpChinese"

; ----------------------------- 初始化 -----------------------------
Function .onInit
  ; 注册表视图统一为 64 位（INS-01）：本工具的系统状态（IFEO 备份 PerfOptionsBackup、电源计划记录
  ; PowerPlan）由 64 位的 App / Worker 写在 HKLM\SOFTWARE\GameOptimizer 的 64 位视图；InstallDir 与
  ; 卸载项也放同一视图，避免同名键分裂成 WOW6432Node 与 64 位两处（旧版 32 位安装器的后果：
  ; 卸载后 64 位视图残留空壳，见开放风险 5）。
  SetRegView 64

  ; INS-05：Shell 上下文固定为 all-users —— 快捷方式与开始菜单项写入公共位置（公共桌面 /
  ; 所有用户开始菜单），跨账户 UAC 提权安装时不再落进管理员个人 profile。卸载段是独立可执行
  ; 文件，必须自己再设置一次（对称）。
  SetShellVarContext all

  ; 覆盖升级沿用原安装目录：先认本版本的 64 位视图，再认旧版的 32 位视图；都没有（全新安装）时
  ; 保留 InstallDir 的默认值 $PROGRAMFILES64\GameOptimizer。不用 InstallDirRegKey —— 它在
  ; .onInit 之前执行，读不到这里设定的视图，旧版目录会因此丢失。
  ReadRegStr $0 HKLM "Software\GameOptimizer" "InstallDir"
  SetRegView 32
  ReadRegStr $1 HKLM "Software\GameOptimizer" "InstallDir"
  SetRegView 64
  StrCmp $0 "" 0 onInit_use_64
  StrCmp $1 "" onInit_done
  StrCpy $INSTDIR $1
  Goto onInit_done
onInit_use_64:
  StrCpy $INSTDIR $0
onInit_done:

  ; NSIS 在 /D= 指向不存在或不可解析的 UNC 路径时可能把 $INSTDIR 回退到默认目录。
  ; 重新从原始参数读取目标并交给同一目录门禁，确保用户请求的危险路径返回 5，
  ; 不会悄悄把安装落到默认目录。
  Call ApplyRequestedInstallDir

  ; 显式 /FORCE：卸载清理失败时也删除安装文件（放弃残留订阅的修复能力，只由用户主动要求）。
  Call ParseForceSwitch
FunctionEnd

; ----------------------------- 运行中程序检测 -----------------------------
; 安装 / 升级 / 卸载前确认本工具没有程序在运行（INS-01）。覆盖运行中的 exe 会失败或留下半更新；
; 在订阅仍存在时删除 Worker 会让 WMI 回调永久断链。安装器与卸载器是两个可执行文件，
; 函数必须各编译一份，因此用宏写一遍、按前缀展开两次。
!macro WriteInstanceGuardFunctions FUNCTION_PREFIX LABEL_PREFIX STRFUNC_PREFIX
  ; 解析命令行里的 "/FORCE"（大小写不敏感，只认独立的 /FORCE 开关），输出 $ForceMode = "1" / "0"。
  ; 不用 FileFunc 的 ${GetOptions}：它靠"人造函数"实现，卸载器需要 un. 版本的同一段逻辑，
  ; 手写一遍更可控，也不额外依赖头文件。
  Function ${FUNCTION_PREFIX}ParseForceSwitch
    Push $R1
    Push $R2
    Push $R3
    Push $R4
    StrCpy $ForceMode 0
    StrCpy $R1 $CMDLINE
    StrCpy $R2 ""  ; 当前按空格切出的 token
    StrCpy $R3 0   ; 字符索引
  ${LABEL_PREFIX}parse_loop:
    StrCpy $R4 $R1 1 $R3
    StrCmp $R4 "" ${LABEL_PREFIX}parse_last
    StrCmp $R4 " " ${LABEL_PREFIX}parse_flush
    StrCpy $R2 "$R2$R4"
    IntOp $R3 $R3 + 1
    Goto ${LABEL_PREFIX}parse_loop
  ${LABEL_PREFIX}parse_flush:
    StrCmp $R2 "/FORCE" 0 ${LABEL_PREFIX}parse_next
    StrCpy $ForceMode 1
    Goto ${LABEL_PREFIX}parse_done
  ${LABEL_PREFIX}parse_next:
    StrCpy $R2 ""
    IntOp $R3 $R3 + 1
    Goto ${LABEL_PREFIX}parse_loop
  ${LABEL_PREFIX}parse_last:
    StrCmp $R2 "/FORCE" 0 ${LABEL_PREFIX}parse_done
    StrCpy $ForceMode 1
  ${LABEL_PREFIX}parse_done:
    Pop $R4
    Pop $R3
    Pop $R2
    Pop $R1
  FunctionEnd

  ; 输入 $R0 = 映像名；输出 $R0 = "1" 正在运行 / "0" 未运行 / "2" 未知。
  ; tasklist 自己返回状态并把结果交给 NSIS 解析，避免 `tasklist | findstr` 只暴露
  ; findstr 的 1（未命中）而掩盖 tasklist 启动失败。成功输出包含映像名即为运行中；
  ; 本地化的"没有运行的任务"提示不含映像名，因此判定与显示语言无关。
  Function ${FUNCTION_PREFIX}IsProcessRunning
    Push $R1
    Push $R2
    Push $R3
    StrCpy $R3 $R0 ; 待查映像名（$R0 之后要放返回值）
    nsExec::ExecToStack 'tasklist /FI "IMAGENAME eq $R3" /NH'
    Pop $R1 ; tasklist 退出码（0 = 查询成功；其它 = 无法判定）
    Pop $R2 ; stdout
    StrCpy $R0 2
    StrCpy $InstanceProbeError "tasklist 退出码 $R1"
    StrCmp $R1 "0" 0 ${LABEL_PREFIX}probe_fallback
    ${${STRFUNC_PREFIX}StrCase} $R2 $R2 "L"
    ${${STRFUNC_PREFIX}StrCase} $R3 $R3 "L"
    ${${STRFUNC_PREFIX}StrStr} $R2 $R2 $R3
    StrCmp $R2 "" 0 ${LABEL_PREFIX}process_running
    StrCpy $R0 0
    StrCpy $InstanceProbeError ""
    Goto ${LABEL_PREFIX}probe_done
  ${LABEL_PREFIX}probe_fallback:
    ; tasklist 依赖 WinMgmt。卸载失败注入会主动停用该服务，因此回退到
    ; Get-Process（Process.GetProcesses，不走 WMI）来保持实例探测可用。
    StrCpy $R1 $R3 -4
    nsExec::ExecToStack 'powershell.exe -NoLogo -NoProfile -Command "if (Get-Process -Name $R1 -ErrorAction SilentlyContinue) { exit 0 } else { exit 1 }"'
    Pop $R1
    Pop $R2
    StrCmp $R1 "0" ${LABEL_PREFIX}process_running
    StrCmp $R1 "1" ${LABEL_PREFIX}process_not_running
    StrCpy $R0 2
    StrCpy $InstanceProbeError "进程回退探测退出码 $R1"
    Goto ${LABEL_PREFIX}probe_unknown
  ${LABEL_PREFIX}process_not_running:
    StrCpy $R0 0
    StrCpy $InstanceProbeError ""
    Goto ${LABEL_PREFIX}probe_done
  ${LABEL_PREFIX}process_running:
    StrCpy $R0 1
    StrCpy $InstanceProbeError ""
    Goto ${LABEL_PREFIX}probe_done
  ${LABEL_PREFIX}probe_unknown:
    ; 探测失败不能折算为"未运行"：调用方必须 fail-closed，避免覆盖运行中的文件。
    DetailPrint "错误：无法确认 $R3 是否在运行（$InstanceProbeError）。安装 / 升级 / 卸载将中止。"
  ${LABEL_PREFIX}probe_done:
    Pop $R3
    Pop $R2
    Pop $R1
  FunctionEnd

  ; 输出 $RunningImage（空 = 没有本工具的程序在运行；App 优先于 Worker，提示文案更有指向性）。
  Function ${FUNCTION_PREFIX}FindRunningInstance
    StrCpy $RunningImage ""
    StrCpy $InstanceProbeStatus 0
    StrCpy $InstanceProbeError ""
    StrCpy $R0 "GameOptimizer.App.exe"
    Call ${FUNCTION_PREFIX}IsProcessRunning
    StrCmp $R0 "1" ${LABEL_PREFIX}app_running
    StrCmp $R0 "2" ${LABEL_PREFIX}app_unknown
    StrCpy $R0 "GameOptimizer.Worker.exe"
    Call ${FUNCTION_PREFIX}IsProcessRunning
    StrCmp $R0 "1" ${LABEL_PREFIX}worker_running
    StrCmp $R0 "2" ${LABEL_PREFIX}worker_unknown
    Return
  ${LABEL_PREFIX}app_running:
    StrCpy $RunningImage "GameOptimizer.App.exe"
    StrCpy $InstanceProbeStatus 1
    Return
  ${LABEL_PREFIX}worker_running:
    StrCpy $RunningImage "GameOptimizer.Worker.exe"
    StrCpy $InstanceProbeStatus 1
    Return
  ${LABEL_PREFIX}app_unknown:
    StrCpy $RunningImage "GameOptimizer.App.exe"
    StrCpy $InstanceProbeStatus 2
    Return
  ${LABEL_PREFIX}worker_unknown:
    StrCpy $RunningImage "GameOptimizer.Worker.exe"
    StrCpy $InstanceProbeStatus 2
  FunctionEnd

  ; 请求 App 正常退出（taskkill 不带 /F = 发送 WM_CLOSE，走应用自己的关闭保护）。
  ; Worker 是无界面的短命回调进程，没有可关闭的窗口，只能等待其自然结束。
  Function ${FUNCTION_PREFIX}RequestGracefulClose
    Push $R1
    Push $R2
    nsExec::ExecToStack 'cmd /c taskkill /IM GameOptimizer.App.exe'
    Pop $R1
    Pop $R2
    DetailPrint "已请求正在运行的 App 正常退出（taskkill 退出码 $R1）。"
    Pop $R2
    Pop $R1
  FunctionEnd

  ; 保证没有本工具的程序在运行；做不到就带着退出码中止（不覆盖、不删除运行中的文件）。
  Function ${FUNCTION_PREFIX}EnsureInstancesClosed
    Call ${FUNCTION_PREFIX}FindRunningInstance
    StrCmp $InstanceProbeStatus "2" ${LABEL_PREFIX}probe_failed
    StrCmp $RunningImage "" ${LABEL_PREFIX}instances_ok

    IfSilent ${LABEL_PREFIX}silent 0

    ; 交互模式：明确提示 + 用户重试；10 次仍不退出即中止（不让无人值守的脚本无限等待）。
    StrCpy $0 0
  ${LABEL_PREFIX}prompt:
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION|MB_SETFOREGROUND "检测到 GameOptimizer 正在运行：$\r$\n$\r$\n    $RunningImage$\r$\n$\r$\n安装 / 升级 / 卸载需要替换该程序的文件，运行中继续会留下半更新或断链的 WMI 回调。请先关闭它，再点击「重试」继续；点「取消」将中止本操作（不会改动任何文件）。" /SD IDCANCEL IDRETRY ${LABEL_PREFIX}retry
    DetailPrint "已取消：$RunningImage 仍在运行，本次操作未开始。"
    SetErrorLevel ${EXIT_INSTANCE_RUNNING}
    Quit
  ${LABEL_PREFIX}retry:
    Call ${FUNCTION_PREFIX}RequestGracefulClose
    Sleep 1000
    Call ${FUNCTION_PREFIX}FindRunningInstance
    StrCmp $InstanceProbeStatus "2" ${LABEL_PREFIX}probe_failed
    StrCmp $RunningImage "" ${LABEL_PREFIX}instances_ok
    IntOp $0 $0 + 1
    IntCmp $0 10 ${LABEL_PREFIX}give_up ${LABEL_PREFIX}prompt ${LABEL_PREFIX}prompt
  ${LABEL_PREFIX}give_up:
    DetailPrint "已中止：多次请求后 $RunningImage 仍在运行。"
    SetErrorLevel ${EXIT_INSTANCE_RUNNING}
    Quit

    ; 静默模式无法交互：请求正常退出并有限等待，仍不退出则中止（绝不强制结束用户程序）。
  ${LABEL_PREFIX}silent:
    DetailPrint "检测到 $RunningImage 正在运行：已请求其退出，最多等待 30 秒。"
    Call ${FUNCTION_PREFIX}RequestGracefulClose
    StrCpy $0 0
  ${LABEL_PREFIX}wait:
    Sleep 1000
    Call ${FUNCTION_PREFIX}FindRunningInstance
    StrCmp $InstanceProbeStatus "2" ${LABEL_PREFIX}probe_failed
    StrCmp $RunningImage "" ${LABEL_PREFIX}instances_ok
    IntOp $0 $0 + 1
    IntCmp $0 30 ${LABEL_PREFIX}silent_give_up ${LABEL_PREFIX}wait ${LABEL_PREFIX}wait
  ${LABEL_PREFIX}silent_give_up:
    DetailPrint "已中止：$RunningImage 仍在运行（静默模式不会强制结束用户程序）。请关闭 GameOptimizer 后重新运行。"
    SetErrorLevel ${EXIT_INSTANCE_RUNNING}
    Quit

  ${LABEL_PREFIX}probe_failed:
    DetailPrint "已中止：无法确认 $RunningImage 的运行状态（$InstanceProbeError）。未复制、删除或覆盖任何程序文件。"
    SetErrorLevel ${EXIT_INSTANCE_RUNNING}
    Quit

  ${LABEL_PREFIX}instances_ok:
    Return
  FunctionEnd
!macroend

!insertmacro WriteInstanceGuardFunctions "" "" ""
!insertmacro WriteInstanceGuardFunctions "un." "un_" "Un"

; ----------------------------- 安装目录安全校验（INS-05） -----------------------------
; ----------------------------- 安装目录安全校验（INS-05） -----------------------------
; 卸载文件边界由安装目录外的清单负责，不再依赖 RMDir /r。两道守卫仍用于安装目录选择
; 和旧版升级兼容：
;   1) 根目录守卫（安装 / 卸载共用一份判定）：空路径、盘符根、UNC 服务器 / 共享根与主要系统
;      根目录一律拒绝 —— 安装段防 InstallDir 被篡改指向系统目录；卸载段防"卸载器被复制到磁盘
;      根目录 / 系统目录后运行"（$INSTDIR 取自 $EXEDIR，/FORCE 路径删除前同样执行本守卫）；
;   2) 所有权守卫：安装段要求非空目录必须含本工具标记（App exe 或 Worker exe），即"空目录或
;      本工具现有安装"——从源头拒绝把本工具装进共享目录（如 D:\Games）。卸载器只按
;      ProgramData 中的清单删除登记文件，外来文件不受目录归属标记影响。
; 描述函数由安装器与卸载器各展开一次（两个可执行文件各自编译）。
!macro WriteInstallDirGuardFunctions FUNCTION_PREFIX LABEL_PREFIX
  ; 输入 $R0 = 路径（调用方先去掉尾随反斜杠）；输出 $0 = ""（通过）或中文原因。
  Function ${FUNCTION_PREFIX}DescribeUnsafeInstallDirRoot
    Push $R1
    Push $R2
    Push $R3
    StrCpy $0 ""
    StrCmp $R0 "" 0 ${LABEL_PREFIX}guard_not_empty
    StrCpy $0 "安装目录为空"
    Goto ${LABEL_PREFIX}guard_done

  ${LABEL_PREFIX}guard_not_empty:
    ; 盘符根："X:"（调用方已去掉尾随反斜杠，"X:\" 收敛为 "X:"）
    StrLen $R1 $R0
    StrCmp $R1 2 0 ${LABEL_PREFIX}guard_unc
    StrCpy $R2 $R0 1 1
    StrCmp $R2 ":" 0 ${LABEL_PREFIX}guard_unc
    StrCpy $0 "不能把盘符根目录作为安装目录"
    Goto ${LABEL_PREFIX}guard_done

  ${LABEL_PREFIX}guard_unc:
    ; UNC 共享根：反斜杠总数 2（\\server）或 3（\\server\share）都是目录被共享本体的根
    StrCpy $R1 $R0 2
    StrCmp $R1 "\\" 0 ${LABEL_PREFIX}guard_known_roots
    StrCpy $R1 0 ; 反斜杠计数
    StrCpy $R2 0 ; 字符索引
  ${LABEL_PREFIX}guard_unc_loop:
    StrCpy $R3 $R0 1 $R2
    StrCmp $R3 "" ${LABEL_PREFIX}guard_unc_judge
    StrCmp $R3 "\" 0 ${LABEL_PREFIX}guard_unc_next
    IntOp $R1 $R1 + 1
  ${LABEL_PREFIX}guard_unc_next:
    IntOp $R2 $R2 + 1
    Goto ${LABEL_PREFIX}guard_unc_loop
  ${LABEL_PREFIX}guard_unc_judge:
    ; 2 个反斜杠 = UNC 服务器根，3 个 = UNC 共享根；两者都拒绝。
    IntCmp $R1 2 ${LABEL_PREFIX}guard_unc_root ${LABEL_PREFIX}guard_unc_check_share ${LABEL_PREFIX}guard_known_roots
  ${LABEL_PREFIX}guard_unc_check_share:
    IntCmp $R1 3 ${LABEL_PREFIX}guard_unc_root ${LABEL_PREFIX}guard_unc_root ${LABEL_PREFIX}guard_known_roots
  ${LABEL_PREFIX}guard_unc_root:
    StrCpy $0 "不能把 UNC 服务器 / 共享根目录作为安装目录"
    Goto ${LABEL_PREFIX}guard_done

  ${LABEL_PREFIX}guard_known_roots:
    ; 主要系统 / 用户 / 共享根目录（只比对根本身，其子目录不受影响；StrCmp 大小写不敏感）
    StrCmp $R0 "$PROGRAMFILES" ${LABEL_PREFIX}guard_known_hit
    StrCmp $R0 "$PROGRAMFILES64" ${LABEL_PREFIX}guard_known_hit
    StrCmp $R0 "$WINDIR" ${LABEL_PREFIX}guard_known_hit
    StrCmp $R0 "$SYSDIR" ${LABEL_PREFIX}guard_known_hit
    StrCmp $R0 "$COMMONFILES" ${LABEL_PREFIX}guard_known_hit
    StrCmp $R0 "$COMMONFILES64" ${LABEL_PREFIX}guard_known_hit
    StrCmp $R0 "$PROFILE" ${LABEL_PREFIX}guard_known_hit
    StrCmp $R0 "$DESKTOP" ${LABEL_PREFIX}guard_known_hit
    StrCmp $R0 "$SMPROGRAMS" ${LABEL_PREFIX}guard_known_hit
    StrCmp $R0 "$TEMP" ${LABEL_PREFIX}guard_known_hit
    Goto ${LABEL_PREFIX}guard_done
  ${LABEL_PREFIX}guard_known_hit:
    StrCpy $0 "不能把系统 / 用户 / 共享根目录作为安装目录"

  ${LABEL_PREFIX}guard_done:
    Pop $R3
    Pop $R2
    Pop $R1
  FunctionEnd
!macroend

!insertmacro WriteInstallDirGuardFunctions "" ""
!insertmacro WriteInstallDirGuardFunctions "un." "un_"

; 去掉 $R0 的尾随反斜杠（保留 "X:" 形态供盘符根判定）；标签前缀由调用点区分。
!macro TrimTrailingBackslashes LABEL_PREFIX
  ${LABEL_PREFIX}trim_loop:
    StrCpy $R1 $R0 1 -1
    StrCmp $R1 "\" 0 ${LABEL_PREFIX}trim_done
    StrCpy $R0 $R0 -1
    Goto ${LABEL_PREFIX}trim_loop
  ${LABEL_PREFIX}trim_done:
!macroend

; 从原始命令行恢复静默 /D= 目标。NSIS 要求 /D= 为最后一个参数，GetOptions 能保留其中的空格。
; 该函数只在发现 /D= 时覆盖 $INSTDIR；没有 /D= 时保留 .onInit 的注册表 / 默认目录解析。
Function ApplyRequestedInstallDir
  Push $R0
  Push $R1
  StrCpy $RequestedInstallDir ""
  ${GetParameters} $R0
  ClearErrors
  ${GetOptions} $R0 "/D=" $RequestedInstallDir
  IfErrors apply_dir_done
  StrCpy $R1 $RequestedInstallDir 1 0
  StrCmp $R1 '"' 0 apply_dir_validate
  StrCpy $RequestedInstallDir $RequestedInstallDir -1 1
apply_dir_validate:
  StrCpy $R0 $RequestedInstallDir
  !insertmacro TrimTrailingBackslashes apply_dir_
  Call DescribeUnsafeInstallDirRoot
  StrCmp $0 "" 0 apply_dir_reject
  StrCpy $INSTDIR $RequestedInstallDir
  Goto apply_dir_done
apply_dir_reject:
  DetailPrint "安装中止：安装目录未通过安全校验 —— $0（原始 /D=：$RequestedInstallDir）"
  SetErrorLevel ${EXIT_INVALID_INSTALL_DIR}
  Quit
apply_dir_done:
  Pop $R1
  Pop $R0
FunctionEnd

; 安装段专用：根目录守卫 + "空目录或本工具现有安装"；输出 $InstallDirProblem。
Function ValidateInstallDir
  StrCpy $R0 $INSTDIR
  !insertmacro TrimTrailingBackslashes vid
  Call DescribeUnsafeInstallDirRoot
  StrCpy $InstallDirProblem $0
  StrCmp $InstallDirProblem "" 0 validate_dir_done
  ; 目录不存在或为空（*.* 无匹配）时通过；非空目录必须有本工具标记（App / Worker / 旧版入口）。
  IfFileExists "$INSTDIR\*.*" 0 validate_dir_done
  IfFileExists "$INSTDIR\GameOptimizer.App.exe" 0 validate_dir_probe_worker
  Goto validate_dir_done
validate_dir_probe_worker:
  IfFileExists "$INSTDIR\Worker\GameOptimizer.Worker.exe" 0 validate_dir_probe_legacy
  Goto validate_dir_done
validate_dir_probe_legacy:
  ; 旧版 PowerShell / WPF 安装（升级兼容，MIG-01 冻结项）：旧栈稳定入口名视同本工具标记，
  ; 否则从旧版就地升级会被门禁拒绝。迁移成功后旧入口由安装段按精确名删除。
  IfFileExists "$INSTDIR\SetAntiCheatOptimizer.ps1" 0 validate_dir_probe_legacy_host
  Goto validate_dir_done
validate_dir_probe_legacy_host:
  IfFileExists "$INSTDIR\GameOptimizer.GuiHost.exe" 0 validate_dir_reject
  Goto validate_dir_done
validate_dir_reject:
  StrCpy $InstallDirProblem "目录非空且未检测到本工具安装标记（GameOptimizer.App.exe / Worker\GameOptimizer.Worker.exe，或旧版入口 SetAntiCheatOptimizer.ps1 / GameOptimizer.GuiHost.exe）；请选择空目录或本工具的现有安装目录"
validate_dir_done:
FunctionEnd

; 目录页离开校验（INS-05）：交互安装点「下一步 / 安装」时拦截非法目标并留在目录页。
Function ValidateInstallDirPage
  Call ValidateInstallDir
  StrCmp $InstallDirProblem "" validate_page_ok
  MessageBox MB_ICONSTOP|MB_OK "安装目录未通过安全校验：$\r$\n$\r$\n$InstallDirProblem$\r$\n$\r$\n当前路径：$INSTDIR$\r$\n$\r$\n请选择空目录或本工具的现有安装目录（升级），或改用默认目录。"
  Abort ; 留在目录页，不进入安装
validate_page_ok:
FunctionEnd

; ----------------------------- 文件复制错误检查（INS-02） -----------------------------
; File /r 覆盖失败时 NSIS 只置错误标志并继续 —— 不检查就会以退出码 0 交付"App 新 + Worker 旧"
; 的混合版本目录。复制期间 WMI 订阅仍指向旧 Worker（migrate-wmi 在复制完成后才执行，MIG-01
; 契约），游戏 / 反作弊进程启动会把旧 Worker 拉起占住 exe，覆盖即失败 —— EnsureInstancesClosed
; 收窄了窗口但不能消除，因此失败必须浮出：中止安装、如实说明目录可能已新旧混合，给出重试指引。
; 就地覆盖（先删后复制 / 临时目录交换的评估见 INS-02 档案）保持回调路径全程有效。
!macro AbortOnCopyFailure WHAT
  ${If} ${Errors}
    DetailPrint "安装失败：${WHAT}文件复制未完成，已中止安装（未写入卸载注册信息）。"
    ${IfNot} ${Silent}
      MessageBox MB_ICONSTOP|MB_OK "${WHAT}文件复制失败，安装已中止。$\r$\n$\r$\n常见原因：升级期间 WMI 回调拉起了旧版 Worker、或杀毒软件实时扫描占用了目标文件。$\r$\n$\r$\n注意：覆盖可能已部分发生，$INSTDIR 中的文件可能是新旧混合状态；本次安装未完成，请勿直接使用。$\r$\n$\r$\n处理步骤：$\r$\n1. 关闭正在运行的 GameOptimizer，并暂时停用安全软件的实时扫描$\r$\n2. 重新运行本安装程序覆盖安装$\r$\n3. 仍反复失败时先卸载旧版本（清理失败会保留文件，可安全重试）再安装，或查看 docs\troubleshooting.md"
    ${EndIf}
    SetErrorLevel ${EXIT_COPY_FAILED}
    Quit
  ${EndIf}
!macroend

; ----------------------------- 安装段 -----------------------------
Section "Main" SEC01
  ; 注册表视图：与 .onInit 一致（InstallDir / 卸载项 / 状态键都在 64 位视图）
  SetRegView 64

  ; INS-05：静默安装（/S + 可选 /D=）不经过目录页 —— 目录校验必须在这里再做一次；
  ; 交互模式下目录页的 leave 校验已拦截，本检查同时兜住 .onInit 解析出的升级目录。
  Call ValidateInstallDir
  StrCmp $InstallDirProblem "" main_dir_ok
  DetailPrint "安装中止：安装目录未通过安全校验 —— $InstallDirProblem（当前：$INSTDIR）"
  ${IfNot} ${Silent}
    MessageBox MB_ICONSTOP|MB_OK "安装目录未通过安全校验：$\r$\n$\r$\n$InstallDirProblem$\r$\n$\r$\n当前路径：$INSTDIR$\r$\n$\r$\n安装已中止，未改动任何文件。请改选空目录或本工具的现有安装目录（升级）。"
  ${EndIf}
  SetErrorLevel ${EXIT_INVALID_INSTALL_DIR}
  Quit
main_dir_ok:

  ; 覆盖安装 / 升级前确认没有程序在运行（INS-01）：运行中的 exe 无法被替换。
  Call EnsureInstancesClosed

  SetOutPath "$INSTDIR"
  ; GUI（WinUI 3）自包含发布产物（含 Windows App SDK Runtime，无需另装组件）
  File /r "${APP_PUBLISH}\*.*"
  !insertmacro AbortOnCopyFailure "GUI（App）发布目录的"
  ; Worker 安装到独立子目录（P4 WMI 订阅以绝对路径引用 $INSTDIR\Worker\GameOptimizer.Worker.exe）
  SetOutPath "$INSTDIR\Worker"
  File /r "${WORKER_PUBLISH}\*.*"
  !insertmacro AbortOnCopyFailure "Worker 发布目录的"
  SetOutPath "$INSTDIR"

  ; INS-04：卸载入口 Uninstall.exe 是可传播退出码的启动器（安装器模式），真正的卸载逻辑写入
  ; UninstallCore.exe（WriteUninstaller）。注册表 UninstallString 与快捷方式仍指向 Uninstall.exe。
  File "${LAUNCHER_EXE}"
  !insertmacro AbortOnCopyFailure "卸载启动器的"

  ; INS-07 / FEAT-44：清单脚本随安装文件一起登记，但清单本身放在 ProgramData 外置目录。
  ; build-winui.ps1 已从实际发布目录生成 artifacts\publish\install-manifest.json；这里复制到
  ; 安装目录仅作为运行时入口，Merge 会在写入外置清单前校验每个新条目的大小与 SHA-256。
  File "${INSTALL_MANIFEST_SCRIPT}"
  !insertmacro AbortOnCopyFailure "安装清单脚本的"
  File "${BUILD_MANIFEST}"
  !insertmacro AbortOnCopyFailure "发布安装清单的"

  ; 机器级数据目录：SYSTEM / Administrators 完全控制，Users 只读，禁用继承。
  ; 使用 SID 写法（*S-1-5-18 等），跨语言环境一致。GUI（管理员）与 Worker（SYSTEM）可写，
  ; 普通用户不可篡改 SYSTEM 回调读取的配置（计划 §3 P2）。
  ; INS-03：两步加固（先 CreateDirectory 再 icacls）存在"继承默认 ACL 的漂移窗口"—— 与供应器
  ; 一步建目录带安全描述符的纪律相反，但安装期无并发写者、实际风险低，且 NSIS 无一步带安全
  ; 描述符建目录的原语（不引入插件）；该窗口由 DataDirectoryProvisioner 在 App / Worker 每次
  ; 启动时校验并修复兜底（ACL-01）。SID 字面量与 Core 侧唯一基线 DataDirectoryAclBaseline
  ; （SYSTEM / Administrators / Users + (OI)(CI)）的一致性由 batch1 §2 的常量比对断言固化。
  ExpandEnvStrings $DataDir "%ProgramData%"
  CreateDirectory "$DataDir\GameOptimizer"
  nsExec::ExecToLog 'icacls "$DataDir\GameOptimizer" /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-32-545:(OI)(CI)RX"'
  Pop $0
  ${If} $0 != 0
    ; 清单必须先落在受保护位置；不能把后续 App / Worker 启动时的 ACL 修复当作安装期
    ; 卸载边界的替代品。失败时不写清单、不注册卸载项，返回 INS-07 专用退出码。
    DetailPrint "安装失败：数据目录 ACL 加固失败（icacls 退出码 $0），未写入安装清单或卸载注册信息。"
    SetErrorLevel ${EXIT_MANIFEST_FAILED}
    Quit
  ${EndIf}

  ; 清单操作在临时工作目录执行，避免 PowerShell 自身的当前目录句柄影响后续复制 / 卸载。
  InitPluginsDir
  ClearErrors
  CopyFiles /SILENT "$INSTDIR\install-manifest.ps1" "$PLUGINSDIR\install-manifest.ps1"
  IfErrors install_manifest_copy_failed
  ClearErrors
  CopyFiles /SILENT "$INSTDIR\install-manifest.json" "$PLUGINSDIR\install-manifest.json"
  IfErrors install_manifest_copy_failed
  Goto install_manifest_copy_ready
install_manifest_copy_failed:
  DetailPrint "安装失败：无法准备安装清单脚本或发布清单，未写入卸载注册信息。"
  SetErrorLevel ${EXIT_MANIFEST_FAILED}
  Quit
install_manifest_copy_ready:
  nsExec::ExecToStack 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PLUGINSDIR\install-manifest.ps1" -Action Merge -Root "$INSTDIR" -ManifestPath "$DataDir\GameOptimizer\install-manifest.json" -SourceManifestPath "$PLUGINSDIR\install-manifest.json"'
  Pop $R1
  Pop $R2
  ${If} $R1 != 0
    DetailPrint "安装失败：发布安装清单合并失败（退出码 $R1）。未继续写入卸载注册信息。"
    SetErrorLevel ${EXIT_MANIFEST_FAILED}
    Quit
  ${EndIf}
  ${StrStr} $ManifestOutcome $R2 '"outcomeStatus":"Succeeded"'
  ${If} $ManifestOutcome == ""
    DetailPrint "安装失败：发布安装清单合并没有报告成功结局。"
    SetErrorLevel ${EXIT_MANIFEST_FAILED}
    Quit
  ${EndIf}
  DetailPrint "安装清单合并结果（JSON）：$R2"

  ; INS-04：卸载核心由启动器转发参数并以单进程模式执行，其退出码（1 = 清理未完成）可传播给调用方。
  WriteUninstaller "$INSTDIR\UninstallCore.exe"

  ; WriteUninstaller 之后才存在 UninstallCore.exe；补登记这个运行时生成的文件。
  nsExec::ExecToStack 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PLUGINSDIR\install-manifest.ps1" -Action Register -Root "$INSTDIR" -ManifestPath "$DataDir\GameOptimizer\install-manifest.json" -RegisterPath "$INSTDIR\UninstallCore.exe" -Component generated'
  Pop $R1
  Pop $R2
  ${If} $R1 != 0
    DetailPrint "安装失败：卸载核心清单登记失败（退出码 $R1）。请重试安装；控制面板注册未完成。"
    SetErrorLevel ${EXIT_MANIFEST_FAILED}
    Quit
  ${EndIf}
  ${StrStr} $ManifestOutcome $R2 '"outcomeStatus":"Succeeded"'
  ${If} $ManifestOutcome == ""
    DetailPrint "安装失败：卸载核心清单登记没有报告成功结局。"
    SetErrorLevel ${EXIT_MANIFEST_FAILED}
    Quit
  ${EndIf}
  DetailPrint "卸载核心清单登记结果（JSON）：$R2"
  Delete "$INSTDIR\install-manifest.json"

  ; 写入卸载信息只在清单登记（包括运行时生成的 UninstallCore.exe）完成后进行；清单失败
  ; 不会留下半安装的控制面板项。
  WriteRegStr HKLM "Software\GameOptimizer" "InstallDir" "$INSTDIR"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "DisplayName" "GameOptimizer"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "UninstallString" "$\"$INSTDIR\Uninstall.exe$\""
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "DisplayIcon" "$\"$INSTDIR\GameOptimizer.App.exe$\""
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "DisplayVersion" "${VERSION}"
  WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "NoModify" 1
  WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "NoRepair" 1

  ; 旧版 32 位安装器把 InstallDir 与卸载项写在 WOW6432Node；本版本统一写 64 位视图（见 .onInit）。
  SetRegView 32
  DeleteRegValue HKLM "Software\GameOptimizer" "InstallDir"
  DeleteRegKey /ifempty HKLM "Software\GameOptimizer"
  DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer"
  SetRegView 64

  ; P4 / MIG-01：旧版（PowerShell）WMI 订阅迁移 —— 本步骤是"安全门"而非权威迁移：
  ; 把指向 SetAntiCheatOptimizer.ps1 的旧订阅替换为指向本 Worker 的回调，保证升级全程回调链路
  ; 不断，并以此作为删除旧入口文件的门禁；失败时旧订阅原样保留（回退安装旧版本仍可用），
  ; 不阻塞安装。此阶段机器级 games.json 可能尚不存在（旧配置由 App 启动时导入），查询或基于
  ; 内置默认生成；App 每次启动会按最终配置核对并仅在不一致时重建（MIG-01 定案，
  ; 详见 docs/data-and-migrations.md）。迁移结果见 %ProgramData%\GameOptimizer\logs\worker.log。
  DetailPrint "正在迁移旧版 WMI 订阅到 Worker..."
  ExecWait '"$INSTDIR\Worker\GameOptimizer.Worker.exe" migrate-wmi' $0
  ${If} $0 == 0
    ; P6：迁移成功（含"本就没有旧订阅"）才移除旧版入口文件 —— 顺序不可颠倒：
    ; 若迁移失败仍保留脚本，指向它的旧订阅不至于立即断链，回退安装旧版本也仍可用。
    ; 注意保留 $INSTDIR\games.json：新版 App 首次启动会把它合并进机器级配置目录并改名备份。
    DetailPrint "正在清理旧版 PowerShell / WPF 入口文件..."
    Delete "$INSTDIR\SetAntiCheatOptimizer.ps1"
    Delete "$INSTDIR\GameOptimizer.Core.psm1"
    ; FEAT-44：旧栈目录只清理已知的四个产品脚本，未知文件留给安装清单 / 用户处理；
    ; 不再用递归删除把升级目录中的外来文件一并移除。
    Delete "$INSTDIR\core\Config.ps1"
    Delete "$INSTDIR\core\Common.ps1"
    Delete "$INSTDIR\core\Business.ps1"
    Delete "$INSTDIR\core\Tui.ps1"
    RMDir "$INSTDIR\core"
    Delete "$INSTDIR\启动优化工具.bat"
    Delete "$INSTDIR\GameOptimizer.GuiHost.exe"
    Delete "$INSTDIR\GameOptimizer.GuiHost.dll"
    Delete "$INSTDIR\GameOptimizer.GuiHost.pdb"
    Delete "$INSTDIR\GameOptimizer.GuiHost.deps.json"
    Delete "$INSTDIR\GameOptimizer.GuiHost.runtimeconfig.json"
    Delete "$SMPROGRAMS\GameOptimizer\鱼腥味的游戏优化工具箱(脚本版).lnk"
    Delete "$DESKTOP\鱼腥味的游戏优化工具箱.lnk"
    ; INS-05：旧版本（INS-05 之前）写在"当前用户"位置的同项一并清理 —— 提权账户即原安装
    ; 账户的就地升级场景；公共位置的两项已在上方 all 上下文删除。
    SetShellVarContext current
    Delete "$SMPROGRAMS\GameOptimizer\鱼腥味的游戏优化工具箱(脚本版).lnk"
    Delete "$DESKTOP\鱼腥味的游戏优化工具箱.lnk"
    SetShellVarContext all
  ${Else}
    DetailPrint "警告：旧 WMI 订阅迁移未完成（退出码 $0）。旧订阅与旧版入口文件保持不变，请查看数据目录 logs\worker.log。"
  ${EndIf}

  ; 快捷方式（桌面使用产品中文名；升级时清掉旧英文名，避免出现两个图标）
  ; INS-05：.onInit 已固定 SetShellVarContext all —— 目录与图标都在 all-users 公共位置，
  ; 与提权时使用的管理员账户无关（跨账户 UAC 提权安装同样出现在实际用户的桌面 / 开始菜单）。
  ; 升级清理：旧版本在"当前用户"上下文写过同名快捷方式 —— 这里只清本工具自己的新栈名称
  ; （指向同一 App exe，由公共位置图标取代）；旧版脚本版入口名只在 migrate-wmi 成功分支里
  ; 清理 —— 迁移失败时旧栈仍要可用，其快捷方式必须原样保留（INS-01 语义）。
  SetShellVarContext current
  Delete "$SMPROGRAMS\GameOptimizer\GameOptimizer.lnk"
  Delete "$SMPROGRAMS\GameOptimizer\卸载 GameOptimizer.lnk"
  RMDir "$SMPROGRAMS\GameOptimizer"
  Delete "$DESKTOP\GameOptimizer.lnk"
  SetShellVarContext all
  CreateDirectory "$SMPROGRAMS\GameOptimizer"
  CreateShortcut "$SMPROGRAMS\GameOptimizer\GameOptimizer.lnk" "$INSTDIR\GameOptimizer.App.exe"
  Delete "$DESKTOP\GameOptimizer.lnk"
  CreateShortcut "$DESKTOP\鱼腥味的游戏优化工具箱.lnk" "$INSTDIR\GameOptimizer.App.exe"
  CreateShortcut "$SMPROGRAMS\GameOptimizer\卸载 GameOptimizer.lnk" "$INSTDIR\Uninstall.exe"

  SectionGetSize ${SEC01} $0
  IntFmt $1 "0x%08X" $0
  WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "EstimatedSize" "$1"

  DetailPrint "安装完成。数据目录：$DataDir\GameOptimizer（Users 只读）"
SectionEnd

; ----------------------------- 卸载段 -----------------------------
Section "Uninstall"
  SetRegView 64
  ; INS-05：卸载入口是独立进程，按其所在目录再次执行根目录与安装所有权校验。
  ; 必须先于 Worker 清理、清单删除、注册表 / 快捷方式写入，避免复制到根目录运行时改动系统状态。
  StrCpy $R0 $INSTDIR
  !insertmacro TrimTrailingBackslashes un_root_
  Call un.DescribeUnsafeInstallDirRoot
  StrCmp $0 "" un_root_valid
  DetailPrint "卸载中止：安装目录未通过安全校验 —— $0（当前：$INSTDIR）"
  SetErrorLevel ${EXIT_INVALID_INSTALL_DIR}
  Quit
un_root_valid:
  IfFileExists "$INSTDIR\GameOptimizer.App.exe" un_install_owned
  IfFileExists "$INSTDIR\Worker\GameOptimizer.Worker.exe" un_install_owned
  DetailPrint "卸载中止：目录中未检测到 GameOptimizer.App.exe 或 Worker\GameOptimizer.Worker.exe，未改动任何文件或系统状态。"
  SetErrorLevel ${EXIT_INVALID_INSTALL_DIR}
  Quit
un_install_owned:

  ; INS-05：与安装段对称 —— 快捷方式 / 开始菜单项在 all-users 公共位置；卸载段是独立可执行
  ; 文件，必须自己设置一次上下文。
  SetShellVarContext all
  ExpandEnvStrings $DataDir "%ProgramData%"

  ; 显式 /FORCE（卸载器是独立可执行文件，必须自己解析一次命令行）
  Call un.ParseForceSwitch

  ; 卸载前确认 App / Worker 不在运行（INS-01）：既要能删除文件，也要避免 App 在本段的
  ; 订阅清理之后把订阅按配置重新建回来。
  Call un.EnsureInstancesClosed

  ; P4 卸载策略：删除文件前先清理本工具创建的系统级状态（此时 Worker 仍在磁盘上）：
  ;   1) 四条稳定命名 WMI 订阅 —— 回调指向将被删除的 Worker，必须移除，否则永久断链；
  ;   2) 恢复本工具写入的 IFEO 优先级（按备份精确还原原始值/类型）；
  ;   3) 删除游戏专用电源计划并优先恢复记录的原活动方案；
  ;   4) 收尾再读一次现网，确认四条订阅确已不存在（INS-01 定案的卸载后校验）。
  ; 任一步失败都按"清理未完成"处理（见下面的分支）。
  DetailPrint "正在清理 WMI 订阅、IFEO 优先级与游戏电源计划..."
  ExecWait '"$INSTDIR\Worker\GameOptimizer.Worker.exe" uninstall' $0
  ${If} $0 != 0
    ${If} $ForceMode == 1
      ; 用户显式要求强制删除：如实说明后果，不再保留文件。
      DetailPrint "已指定 /FORCE：忽略清理失败（退出码 $0）继续卸载。"
      DetailPrint "警告：残留的 WMI 订阅将指向已删除的 Worker，自动优化会失效且没有界面入口；手工清理方式见 docs/troubleshooting.md。"
      DetailPrint "警告：IFEO 接管备份（HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup）将随注册表键一并删除，被接管的外部原值（含原始类型）此后不再可还原。"
    ${Else}
      ; 默认保留安装文件（含 Worker）：删掉 Worker 会让残留订阅的回调永久断链，
      ; 用户失去自动优化且没有修复入口。保留后可直接重跑卸载重试（清理步骤幂等）。
      DetailPrint "卸载中止：系统状态清理未全部完成（退出码 $0），已保留安装文件与 Worker。"
      ${IfNot} ${Silent}
        MessageBox MB_ICONSTOP|MB_OK "系统状态清理未全部完成，卸载已中止。$\r$\n$\r$\n为避免 WMI 订阅指向已删除的 Worker（自动优化会永久失效且没有修复入口），本次没有删除任何程序文件：$\r$\n$\r$\n$INSTDIR$\r$\n$\r$\n处理步骤：$\r$\n1. 查看日志：$DataDir\GameOptimizer\logs\worker.log$\r$\n2. 解决其中记录的失败原因（常见：WMI 服务被停用、权限不足、电源计划无法读取）$\r$\n3. 重新运行卸载 —— 本操作幂等，已清理的部分不会重复$\r$\n$\r$\n确认要强制删除（放弃残留订阅的修复能力）：$\r$\n$\r$\n警告：/FORCE 会连 IFEO 接管备份（HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup）一并删除 —— 被本工具接管的外部 IFEO 原值（含原始类型）此后不再可还原。$\r$\n$\r$\n$\"$INSTDIR\Uninstall.exe$\" /FORCE"
      ${EndIf}
      SetErrorLevel ${EXIT_CLEANUP_FAILED}
      Quit
    ${EndIf}
  ${EndIf}

  ; INS-07 / FEAT-44：清单是卸载文件边界。脚本从插件临时目录运行，因此可以删除安装
  ; 目录中的 install-manifest.ps1；当前正在运行的 Uninstall.exe 只允许以精确相对路径跳过，
  ; 由 GameOptimizer.UninstallLauncher.nsi 在核心退出后做非递归延迟清理。/FORCE 只忽略
  ; Worker 的系统状态清理失败，绝不能放宽清单的哈希、路径、重解析点或占用检查。
  InitPluginsDir
  ClearErrors
  CopyFiles /SILENT "$INSTDIR\install-manifest.ps1" "$PLUGINSDIR\install-manifest.ps1"
  IfErrors unsec_manifest_copy_failed
  nsExec::ExecToStack 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PLUGINSDIR\install-manifest.ps1" -Action Remove -Root "$INSTDIR" -ManifestPath "$DataDir\GameOptimizer\install-manifest.json" -SkipRelativePath "Uninstall.exe"'
  Pop $R1
  Pop $R2
  ${If} $R1 != 0
    DetailPrint "卸载中止：安装清单删除失败（退出码 $R1），已保留安装文件、卸载注册信息与快捷方式。"
    ${IfNot} ${Silent}
      MessageBox MB_ICONSTOP|MB_OK "安装清单校验或删除失败，卸载已中止；为避免误删外来文件，本次没有删除程序文件、卸载注册信息或快捷方式。请先处理清单报告中的路径、哈希、重解析点或文件占用问题，然后重新运行卸载。"
    ${EndIf}
    SetErrorLevel ${EXIT_MANIFEST_FAILED}
    Quit
  ${EndIf}
  ${UnStrStr} $ManifestOutcome $R2 '"outcomeStatus":"Succeeded"'
  ${If} $ManifestOutcome == ""
    ${UnStrStr} $ManifestOutcome $R2 '"outcomeStatus":"Degraded"'
  ${EndIf}
  ${If} $ManifestOutcome == ""
    ${UnStrStr} $ManifestOutcome $R2 '"outcomeStatus":"Skipped"'
  ${EndIf}
  ${If} $ManifestOutcome == ""
    DetailPrint "卸载中止：安装清单删除没有给出可接受的结构化结局，已保留卸载入口。"
    ${IfNot} ${Silent}
      MessageBox MB_ICONSTOP|MB_OK "安装清单删除结果缺少可接受的结构化结局，卸载已中止；程序文件、卸载注册信息与快捷方式仍已保留。"
    ${EndIf}
    SetErrorLevel ${EXIT_MANIFEST_FAILED}
    Quit
  ${EndIf}
  ; Remove 的 stdout 是结构化 JSON；在交互详情和静默日志中都保留原始结果，
  ; 让外来文件 / 目录列表可见，同时仍由脚本负责机器可读的完整报告。
  DetailPrint "安装清单删除结果（JSON）：$R2"
  DetailPrint "已按安装清单删除登记文件；外来文件保留并已在上面的结果中报告。"
  Goto unsec_dir_done
unsec_manifest_copy_failed:
  DetailPrint "卸载中止：无法准备安装清单脚本，已保留安装文件、卸载注册信息与快捷方式。"
  SetErrorLevel ${EXIT_MANIFEST_FAILED}
  Quit
unsec_dir_done:

  ; 删除开始菜单与桌面快捷方式（INS-05：all-users 公共位置；含旧版遗留项：升级时迁移失败会保留它们）
  Delete "$SMPROGRAMS\GameOptimizer\GameOptimizer.lnk"
  Delete "$SMPROGRAMS\GameOptimizer\卸载 GameOptimizer.lnk"
  Delete "$SMPROGRAMS\GameOptimizer\鱼腥味的游戏优化工具箱(脚本版).lnk"
  RMDir "$SMPROGRAMS\GameOptimizer"
  Delete "$DESKTOP\GameOptimizer.lnk"
  Delete "$DESKTOP\鱼腥味的游戏优化工具箱.lnk"

  ; INS-05：旧版本（INS-05 之前）把快捷方式写在提权账户的"当前用户"目录；卸载时在 current
  ; 上下文再清一遍同名残留（all-users 位置已在上方清理），然后回到 all 上下文。
  SetShellVarContext current
  Delete "$SMPROGRAMS\GameOptimizer\GameOptimizer.lnk"
  Delete "$SMPROGRAMS\GameOptimizer\卸载 GameOptimizer.lnk"
  Delete "$SMPROGRAMS\GameOptimizer\鱼腥味的游戏优化工具箱(脚本版).lnk"
  RMDir "$SMPROGRAMS\GameOptimizer"
  Delete "$DESKTOP\GameOptimizer.lnk"
  Delete "$DESKTOP\鱼腥味的游戏优化工具箱.lnk"
  SetShellVarContext all

  ; 删除卸载注册表项（64 位视图：本版本与 App / Worker 的状态键同视图）
  DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer"
  DeleteRegKey HKLM "Software\GameOptimizer"

  ; 再清一次旧版 32 位安装器写在 WOW6432Node 的同名键（覆盖升级后可能残留），
  ; 使 32 / 64 位两个视图都不留空壳（开放风险 5）。
  SetRegView 32
  DeleteRegValue HKLM "Software\GameOptimizer" "InstallDir"
  DeleteRegKey /ifempty HKLM "Software\GameOptimizer"
  DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer"
  SetRegView 64

  ; 清理旧版（PowerShell 版）安装时写入的用户级数据目录环境变量（HKCU\Environment）。
  ; 新栈不再读取它（数据目录固定为 %ProgramData%\GameOptimizer）；该变量按用户存储，
  ; 此处只能清理当前管理员账号的那一份，其余账号的残留不影响功能。
  DeleteRegValue HKCU "Environment" "GameOptimizerDataDir"
  SendMessage ${MY_HWND_BROADCAST} ${MY_WM_WININICHANGE} 0 "STR:Environment" /TIMEOUT=5000

  ; 用户数据（%ProgramData%\GameOptimizer 的配置与日志）默认保留；由用户选择是否删除。
  ; /SD IDNO 固化静默语义（VM-03）：静默卸载（/S）取「否」保留数据，与交互默认按钮（MB_DEFBUTTON2）
  ; 及推荐文案一致；交互模式不受 /SD 影响，删除仍需用户显式选「是」（batch6g 场景复核）。
  MessageBox MB_YESNO|MB_DEFBUTTON2 "是否同时删除用户配置与日志？$\r$\n$\r$\n$DataDir\GameOptimizer$\r$\n$\r$\n选「否」保留数据（推荐：重装时可沿用游戏列表配置）。" /SD IDNO IDYES deleteData
  Goto afterData
deleteData:
  RMDir /r "$DataDir\GameOptimizer"
afterData:
SectionEnd
