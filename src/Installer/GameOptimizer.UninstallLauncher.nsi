; GameOptimizer 卸载启动器（INS-04 定案：候选② 可传播退出码的包装进程）
; 由 scripts/build-winui.ps1 / CI 在打包主安装器前编译，产物：
;   artifacts\publish\uninstaller\Uninstall.exe
; 用法： makensis.exe /DVERSION=1.0.0 /DROOT=E:\path\to\repo src\Installer\GameOptimizer.UninstallLauncher.nsi
;
; 存在原因：NSIS 卸载器默认是"两进程"模式 —— 外层 stub 把自己复制到 %TEMP% 再运行，
; **外层进程退出码恒为 0**（实测确认），SetErrorLevel 无法传播；调用方（如 batch7、无人值守脚本）
; 因此无法得知 Worker uninstall 的清理失败。升级 / 卸载入口 $INSTDIR\Uninstall.exe 改为本启动器：
;   - 启动器是"安装器"模式进程，退出码可传播（实测确认）；
;   - 真正的卸载逻辑仍是主安装脚本 WriteUninstaller 写出的 $INSTDIR\UninstallCore.exe（卸载段不变）；
;   - 参数（/S、/FORCE 等）原样转发，并追加 _?=$EXEDIR 让核心进入单进程原地模式，
;     使核心退出码能经 ExecWait 传回启动器（两进程模式的默认路径不传退出码）。
; 保留 INS-01 语义：清理失败时核心自己退出 1 且不删除任何程序文件；启动器只透传退出码，
; 不做任何"失败也继续删"的补偿。
;
; 编码：本文件必须保存为 UTF-8 带 BOM（与主安装脚本一致），否则含中文时 makensis 报 Bad text encoding。

Unicode true

!ifndef VERSION
  !define VERSION "1.0.0"
!endif

; REL-01：启动器也带与主安装器同源的版本资源（verify-release-version.ps1 不检查它，
; 但"程序和功能 → 卸载"运行的就是它，版本信息应与产品一致）。
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "GameOptimizer"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileDescription" "GameOptimizer 卸载启动器"
VIAddVersionKey "FileVersion" "${VERSION}"

; 与主安装脚本 GameOptimizer.nsi 的退出码常量保持一致（两份脚本刻意独立编译）。
!define EXIT_CLEANUP_FAILED 1    ; 卸载核心报告的清理未完成（INS-01：文件已保留，可重试）
!define EXIT_LAUNCH_FAILED 4     ; 启动器自身失败：卸载核心缺失 / 无法复制 / 无法启动

!ifdef ROOT
  !define REPO "${ROOT}"
!else
  !define REPO "."
!endif
!define OUTFILE "${REPO}\artifacts\publish\uninstaller\Uninstall.exe"

Name "GameOptimizer 卸载启动器"
OutFile "${OUTFILE}"
RequestExecutionLevel admin
SilentInstall silent      ; 启动器本身不显示界面；交互卸载的界面由卸载核心自己提供
SetCompressor /SOLID lzma
XPStyle on

!include "FileFunc.nsh"
!include "LogicLib.nsh"

Section "Launcher"
  ; 参数原样转发（/S、/FORCE 等）；用户双击（无参数）时核心进入交互模式。
  ${GetParameters} $R0

  ; 核心复制到插件临时目录后再执行：
  ;   1) 核心进程的映像不在 $INSTDIR，核心的 RMDir /r "$INSTDIR" 就会删掉除启动器外的全部文件；
  ;   2) 以 _?=$EXEDIR 运行 = 单进程原地模式（不再复制到第二个临时目录），退出码可传播；
  ;   3) SetOutPath "$PLUGINSDIR" 让启动器自身的工作目录离开安装目录，避免句柄占住待删目录。
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  ClearErrors
  CopyFiles /SILENT "$EXEDIR\UninstallCore.exe" "$PLUGINSDIR\UninstallCore.exe"
  IfErrors 0 launch
  DetailPrint "卸载启动失败：找不到或无法读取 $EXEDIR\UninstallCore.exe。"
  SetErrorLevel ${EXIT_LAUNCH_FAILED}
  Quit

launch:
  StrCpy $1 ${EXIT_LAUNCH_FAILED}
  ClearErrors
  ExecWait '"$PLUGINSDIR\UninstallCore.exe" $R0 _?=$EXEDIR' $1
  IfErrors 0 propagate
  DetailPrint "卸载核心启动失败：$PLUGINSDIR\UninstallCore.exe。"
  SetErrorLevel ${EXIT_LAUNCH_FAILED}
  Quit

propagate:
  ${If} $1 == 0
    ; 核心退出 0 时安装目录只剩运行中的启动器（与空目录）—— 单进程模式下核心删不掉启动器自身。
    ; INS-05：只删除启动器自身、并在目录已空时移除目录（非递归 rmdir / 空目录判定），不再用
    ; `rmdir /s /q` 无条件整树清理 —— 核心的递归删除已通过安装目录所有权守卫，这里若仍有
    ; 其他文件（外来内容或核心未能删除的残留），保留目录是保守方向。
    ; 交给 cmd 延迟清理：等待本进程退出后删除启动器文件；cmd 是系统二进制，不留残留。
    ; 路径含空格 / 中文 / 西里尔字符均按引号原样传递（已实测）。失败（退出码非 0）时保留目录是
    ; INS-01 的预期语义，这里不做清理。
    Exec 'cmd /c for /l %i in (1,1,30) do @(del "$EXEDIR\Uninstall.exe" 2>nul & rmdir "$EXEDIR" 2>nul & if not exist "$EXEDIR\Uninstall.exe" exit 0 & ping -n 2 127.0.0.1 >nul)'
  ${EndIf}
  SetErrorLevel $1
  Quit
SectionEnd
