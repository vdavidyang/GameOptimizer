; GameOptimizer NSIS 安装脚本（WinUI 3 / .NET 10，唯一分发形式）
; 由 scripts/build-winui.ps1 / CI 通过 /DVERSION=x.y.z 与 /DROOT=<仓库根绝对路径> 传入。
; 用法： makensis.exe /DVERSION=1.0.0 /DROOT=E:\path\to\repo src\Installer\GameOptimizer.nsi
;
; 部署策略（P2 确定）：自包含 Windows App SDK Runtime（WindowsAppSDKSelfContained=true）
;   —— 安装包免装 Runtime、免引导组件，代价是安装体积增大约 170MB（见 P2 报告 §3）。
; Worker 安装到 $INSTDIR\Worker 子目录：P4 的 WMI CommandLineEventConsumer 将以绝对路径引用它。
; 机器级数据目录：%ProgramData%\GameOptimizer（SYSTEM / Administrators 完全控制，Users 只读）。
;
; 升级路径（P6）：全新安装默认使用 64 位程序目录 $PROGRAMFILES64；旧版安装通过同一
; InstallDir 注册表键（Software\GameOptimizer）被 InstallDirRegKey 沿用，因此覆盖升级
; 落在原目录、不会强制搬迁。安装段在 migrate-wmi 成功后
; 清理旧版 PowerShell / WPF 入口文件（见下），失败则原样保留以便回退。

Unicode true ; 以 UTF-8 处理含中文的脚本（避免 Bad text encoding）

!ifndef VERSION
  !define VERSION "1.0.0"
!endif

; 项目根目录：优先使用命令行传入的 /DROOT（build-winui.ps1 / CI 提供绝对路径），
; 否则回退当前工作目录（需从仓库根运行 makensis）。
!ifdef ROOT
  !define REPO "${ROOT}"
!else
  !define REPO "."
!endif
!define APP_PUBLISH "${REPO}\artifacts\publish\app"
!define WORKER_PUBLISH "${REPO}\artifacts\publish\worker"
!define LICENSE_FILE "${REPO}\LICENSE"
!define ICON_FILE "${REPO}\src\GameOptimizer.App\Assets\AppIcon.ico"
!define OUTFILE "${REPO}\GameOptimizer-${VERSION}-Setup.exe"

; 广播环境变量变更（卸载段清理旧版 HKCU 变量后通知已打开进程）
!define MY_WM_WININICHANGE 0x1A
!define MY_HWND_BROADCAST 0xFFFF

; ----------------------------- 头文件 -----------------------------
!include "MUI2.nsh"
!include "LogicLib.nsh" ; ${If} 判断 icacls 退出码

Var DataDir ; %ProgramData% 路径（安装/卸载段共用）

; ----------------------------- 基本信息 -----------------------------
Name "GameOptimizer ${VERSION}"
OutFile "${OUTFILE}"
; 全新安装进入 64 位程序目录；从旧版覆盖升级时 InstallDirRegKey 会沿用旧的 InstallDir，
; 因此旧版本安装目录保持不变，不会被强制搬迁。
InstallDir "$PROGRAMFILES64\GameOptimizer"
InstallDirRegKey HKLM "Software\GameOptimizer" "InstallDir"
RequestExecutionLevel admin ; 写入 Program Files / HKLM / ProgramData ACL 需要管理员
SetCompressor /SOLID lzma

; ----------------------------- UI 设置 -----------------------------
!define MUI_ABORTWARNING
!define MUI_ICON "${ICON_FILE}"
!define MUI_UNICON "${ICON_FILE}"
!define MUI_WELCOMEPAGE_TEXT "GameOptimizer 是一个 Windows 游戏性能优化工具，可调整游戏 / 反作弊进程的 CPU 与 I/O 优先级、创建游戏专用电源计划等。$\r$\n$\r$\n本安装包需要管理员权限，并会将机器级配置与日志安装到 %ProgramData%\GameOptimizer（普通用户只读）。"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "${LICENSE_FILE}"
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "SimpChinese"

; ----------------------------- 安装段 -----------------------------
Section "Main" SEC01
  SetOutPath "$INSTDIR"
  ; GUI（WinUI 3）自包含发布产物（含 Windows App SDK Runtime，无需另装组件）
  File /r "${APP_PUBLISH}\*.*"
  ; Worker 安装到独立子目录（P4 WMI 订阅以绝对路径引用 $INSTDIR\Worker\GameOptimizer.Worker.exe）
  SetOutPath "$INSTDIR\Worker"
  File /r "${WORKER_PUBLISH}\*.*"
  SetOutPath "$INSTDIR"

  ; 写入卸载信息
  WriteRegStr HKLM "Software\GameOptimizer" "InstallDir" "$INSTDIR"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "DisplayName" "GameOptimizer"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "UninstallString" "$\"$INSTDIR\Uninstall.exe$\""
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "DisplayIcon" "$\"$INSTDIR\GameOptimizer.App.exe$\""
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "DisplayVersion" "${VERSION}"
  WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "NoModify" 1
  WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "NoRepair" 1
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ; 机器级数据目录：SYSTEM / Administrators 完全控制，Users 只读，禁用继承。
  ; 使用 SID 写法（*S-1-5-18 等），跨语言环境一致。GUI（管理员）与 Worker（SYSTEM）可写，
  ; 普通用户不可篡改 SYSTEM 回调读取的配置（计划 §3 P2）。
  ExpandEnvStrings $DataDir "%ProgramData%"
  CreateDirectory "$DataDir\GameOptimizer"
  nsExec::ExecToLog 'icacls "$DataDir\GameOptimizer" /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-32-545:(OI)(CI)RX"'
  Pop $0
  ${If} $0 != 0
    DetailPrint "警告：数据目录 ACL 加固失败（icacls 退出码 $0），应用首次运行时会重试。"
  ${EndIf}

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
    RMDir /r "$INSTDIR\core"
    Delete "$INSTDIR\启动优化工具.bat"
    Delete "$INSTDIR\GameOptimizer.GuiHost.exe"
    Delete "$INSTDIR\GameOptimizer.GuiHost.dll"
    Delete "$INSTDIR\GameOptimizer.GuiHost.pdb"
    Delete "$INSTDIR\GameOptimizer.GuiHost.deps.json"
    Delete "$INSTDIR\GameOptimizer.GuiHost.runtimeconfig.json"
    Delete "$SMPROGRAMS\GameOptimizer\鱼腥味的游戏优化工具箱(脚本版).lnk"
    Delete "$DESKTOP\鱼腥味的游戏优化工具箱.lnk"
  ${Else}
    DetailPrint "警告：旧 WMI 订阅迁移未完成（退出码 $0）。旧订阅与旧版入口文件保持不变，请查看数据目录 logs\worker.log。"
  ${EndIf}

  ; 快捷方式
  CreateDirectory "$SMPROGRAMS\GameOptimizer"
  CreateShortcut "$SMPROGRAMS\GameOptimizer\GameOptimizer.lnk" "$INSTDIR\GameOptimizer.App.exe"
  CreateShortcut "$DESKTOP\GameOptimizer.lnk" "$INSTDIR\GameOptimizer.App.exe"
  CreateShortcut "$SMPROGRAMS\GameOptimizer\卸载 GameOptimizer.lnk" "$INSTDIR\Uninstall.exe"

  SectionGetSize ${SEC01} $0
  IntFmt $1 "0x%08X" $0
  WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "EstimatedSize" "$1"

  DetailPrint "安装完成。数据目录：$DataDir\GameOptimizer（Users 只读）"
SectionEnd

; ----------------------------- 卸载段 -----------------------------
Section "Uninstall"
  ; P4 卸载策略：删除文件前先清理本工具创建的系统级状态（此时 Worker 仍在磁盘上）：
  ;   1) 两条稳定命名 WMI 订阅 —— 回调指向将被删除的 Worker，必须移除，否则永久断链；
  ;   2) 恢复本工具写入的 IFEO 优先级（按备份精确还原原始值/类型）；
  ;   3) 删除游戏专用电源计划并优先恢复记录的原活动方案。
  ; 清理失败不阻塞卸载，但如实提示（详见数据目录 logs\worker.log）。
  DetailPrint "正在清理 WMI 订阅、IFEO 优先级与游戏电源计划..."
  ExecWait '"$INSTDIR\Worker\GameOptimizer.Worker.exe" uninstall' $0
  ${If} $0 != 0
    DetailPrint "警告：系统状态清理未全部完成（退出码 $0），可能残留 WMI 订阅，请查看数据目录 logs\worker.log。"
  ${EndIf}

  ; 删除安装目录（含 Worker）
  RMDir /r "$INSTDIR"

  ; 删除开始菜单与桌面快捷方式（含旧版遗留项：升级时迁移失败会保留它们）
  Delete "$SMPROGRAMS\GameOptimizer\GameOptimizer.lnk"
  Delete "$SMPROGRAMS\GameOptimizer\卸载 GameOptimizer.lnk"
  Delete "$SMPROGRAMS\GameOptimizer\鱼腥味的游戏优化工具箱(脚本版).lnk"
  RMDir "$SMPROGRAMS\GameOptimizer"
  Delete "$DESKTOP\GameOptimizer.lnk"
  Delete "$DESKTOP\鱼腥味的游戏优化工具箱.lnk"

  ; 删除卸载注册表项
  DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer"
  DeleteRegKey HKLM "Software\GameOptimizer"

  ; 清理旧版（PowerShell 版）安装时写入的用户级数据目录环境变量（HKCU\Environment）。
  ; 新栈不再读取它（数据目录固定为 %ProgramData%\GameOptimizer）；该变量按用户存储，
  ; 此处只能清理当前管理员账号的那一份，其余账号的残留不影响功能。
  DeleteRegValue HKCU "Environment" "GameOptimizerDataDir"
  SendMessage ${MY_HWND_BROADCAST} ${MY_WM_WININICHANGE} 0 "STR:Environment" /TIMEOUT=5000

  ; 用户数据（%ProgramData%\GameOptimizer 的配置与日志）默认保留；由用户选择是否删除。
  ExpandEnvStrings $DataDir "%ProgramData%"
  MessageBox MB_YESNO|MB_DEFBUTTON2 "是否同时删除用户配置与日志？$\r$\n$\r$\n$DataDir\GameOptimizer$\r$\n$\r$\n选「否」保留数据（推荐：重装时可沿用游戏列表配置）。" IDYES deleteData
  Goto afterData
deleteData:
  RMDir /r "$DataDir\GameOptimizer"
afterData:
SectionEnd
