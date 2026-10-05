; GameOptimizer NSIS 安装脚本
; 免签名安装包，由 build.ps1 通过 /DVERSION=x.y.z 与 /DROOT=<仓库根绝对路径> 传入。
; 用法： makensis.exe /DVERSION=1.0.0 /DROOT=E:\path\to\repo scripts\GameOptimizer.nsi

Unicode true ; 以 UTF-8 处理含中文的脚本（避免 Bad text encoding）

!ifndef VERSION
  !define VERSION "1.0.0"
!endif

; 项目根目录：优先使用命令行传入的 /DROOT（build.ps1 / CI 提供绝对路径），
; 否则回退到当前工作目录（需从仓库根运行 makensis）。
!ifdef ROOT
  !define SRCDIR "${ROOT}\src"
  !define LICENSE_FILE "${ROOT}\LICENSE"
  !define OUTFILE "${ROOT}\GameOptimizer-${VERSION}-Setup.exe"
!else
  !define SRCDIR "src"
  !define LICENSE_FILE "LICENSE"
  !define OUTFILE "GameOptimizer-${VERSION}-Setup.exe"
!endif

; ----------------------------- 头文件 -----------------------------
!include "MUI2.nsh"
!include "FileFunc.nsh" ; 用于 GetSize

; ----------------------------- 基本信息 -----------------------------
Name "鱼腥味的游戏优化工具箱 ${VERSION}"
OutFile "${OUTFILE}"
InstallDir "$PROGRAMFILES\GameOptimizer"
InstallDirRegKey HKLM "Software\GameOptimizer" "InstallDir"
RequestExecutionLevel admin ; 写入 HKLM 环境变量 / 注册表需要管理员

; ----------------------------- UI 设置 -----------------------------
!define MUI_ABORTWARNING
!define MUI_ICON "${SRCDIR}\GuiHost\Assets\AppIcon.ico"
!define MUI_UNICON "${SRCDIR}\GuiHost\Assets\AppIcon.ico"
!define MUI_WELCOMEPAGE_TEXT "鱼腥味的游戏优化工具箱 是一个 Windows 游戏性能优化工具，可调整游戏 / 反作弊进程的 CPU 与 I/O 优先级、创建游戏专用电源计划等。$\r$\n$\r$\n本安装包需要管理员权限（用于写入程序卸载信息）。"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "${LICENSE_FILE}"
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "SimpChinese"

; 广播环境变量变更使用 WM_WININICHANGE
!define MY_WM_WININICHANGE 0x1A
!define MY_HWND_BROADCAST 0xFFFF

; ----------------------------- 安装段 -----------------------------
Section "Main" SEC01
  SetOutPath "$INSTDIR"
  ; GUI 自包含发布产物（含核心脚本与 games.json，csproj 已一起复制）
  File /r "${SRCDIR}\GuiHost\bin\Release\net8.0-windows\win-x64\publish\*.*"
  ; 脚本版入口（双层调用 SetAntiCheatOptimizer.ps1）
  File "${SRCDIR}\启动优化工具.bat"

  ; 写入卸载信息
  WriteRegStr HKLM "Software\GameOptimizer" "InstallDir" "$INSTDIR"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "DisplayName" "GameOptimizer"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "UninstallString" "$\"$INSTDIR\Uninstall.exe$\""
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "DisplayIcon" "$\"$INSTDIR\GameOptimizer.GuiHost.exe$\""
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "DisplayVersion" "${VERSION}"
  WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "NoModify" 1
  WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "NoRepair" 1

  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ; 写入用户级可写数据目录环境变量（HKCU，无需管理员、卸载无残留系统污染）。
  ; CLI 版依赖此变量；GUI 版自行注入，不受影响。
  WriteRegExpandStr HKCU "Environment" "GameOptimizerDataDir" "$LOCALAPPDATA\GameOptimizer"
  ; 广播环境变更，使已打开的进程能感知（HKCU 变更同样需要广播）
  SendMessage ${MY_HWND_BROADCAST} ${MY_WM_WININICHANGE} 0 "STR:Environment" /TIMEOUT=5000

  ; 快捷方式
  CreateDirectory "$SMPROGRAMS\GameOptimizer"
  CreateShortcut "$SMPROGRAMS\GameOptimizer\GameOptimizer.lnk" "$INSTDIR\GameOptimizer.GuiHost.exe"
  CreateShortcut "$SMPROGRAMS\GameOptimizer\鱼腥味的游戏优化工具箱(脚本版).lnk" "$INSTDIR\启动优化工具.bat"
  CreateShortcut "$SMPROGRAMS\GameOptimizer\卸载 GameOptimizer.lnk" "$INSTDIR\Uninstall.exe"
  CreateShortcut "$DESKTOP\鱼腥味的游戏优化工具箱.lnk" "$INSTDIR\GameOptimizer.GuiHost.exe"

  SectionGetSize ${SEC01} $0
  IntFmt $1 "0x%08X" $0
  WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer" "EstimatedSize" "$1"

  DetailPrint "安装完成。游戏数据目录：$LOCALAPPDATA\GameOptimizer"
SectionEnd

; ----------------------------- 卸载段 -----------------------------
Section "Uninstall"
  ; 删除安装目录
  RMDir /r "$INSTDIR"

  ; 删除开始菜单与桌面快捷方式
  Delete "$SMPROGRAMS\GameOptimizer\GameOptimizer.lnk"
  Delete "$SMPROGRAMS\GameOptimizer\鱼腥味的游戏优化工具箱(脚本版).lnk"
  Delete "$SMPROGRAMS\GameOptimizer\卸载 GameOptimizer.lnk"
  RMDir "$SMPROGRAMS\GameOptimizer"
  Delete "$DESKTOP\鱼腥味的游戏优化工具箱.lnk"

  ; 删除卸载注册表项与环境变量
  DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer"
  DeleteRegKey HKLM "Software\GameOptimizer"
  DeleteRegValue HKCU "Environment" "GameOptimizerDataDir"
  SendMessage ${MY_HWND_BROADCAST} ${MY_WM_WININICHANGE} 0 "STR:Environment" /TIMEOUT=5000

  ; 注意：保留 LocalAppData\GameOptimizer 中的用户数据（games.json 增删记录），不随卸载删除。
SectionEnd
