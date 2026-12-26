Unicode true
RequestExecutionLevel user
ManifestDPIAware true
SetCompressor zlib
!include MUI2.nsh
!include x64.nsh
!include LogicLib.nsh
!include Sections.nsh
!include Win\COM.nsh

!define PRODUCT "YumeCream"
!define LEGACY_NAME "番剧播放器"
!define DEFAULT_DIR "$LOCALAPPDATA\Programs\${PRODUCT}"
!define LEGACY_DIR "$LOCALAPPDATA\Programs\AnimeDesk"
; Keep the per-user uninstall registration ID so an upgrade replaces its entry.
!define UNREG "Software\Microsoft\Windows\CurrentVersion\Uninstall\AnimeDesk"
!define BOOT "Software\Microsoft\Windows\CurrentVersion\Run"

!ifdef PUBLIC_EDITION
Name "${PRODUCT} ${VERSION}"
!else ifdef LEAN
Name "${PRODUCT} ${VERSION} Lean"
!else
Name "${PRODUCT} ${VERSION}"
!endif
OutFile "${SETUP}"
InstallDir "${DEFAULT_DIR}"
ShowInstDetails nevershow
ShowUninstDetails nevershow
VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=2052 "ProductName" "${PRODUCT}"
VIAddVersionKey /LANG=2052 "FileDescription" "${PRODUCT} 安装程序"
VIAddVersionKey /LANG=2052 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=2052 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=2052 "LegalCopyright" "${PRODUCT} contributors"

!define MUI_ICON "${BUILD}\YumeCream.ico"
!define MUI_UNICON "${BUILD}\YumeCream.ico"
!define MUI_WELCOMEFINISHPAGE_BITMAP "${BUILD}\wizard.bmp"
!define MUI_WELCOMEFINISHPAGE_BITMAP_STRETCH "AspectFitHeight"
!ifdef ICONCHECK
  ; Verify the actual uninstall executable before NSIS embeds it.
  !uninstfinalize '"${PWSH}" -NoLogo -NoProfile -NonInteractive -File "${ICONCHECK}" -Exe "%1"' = 0
!endif
SetFont /LANG=2052 "Microsoft YaHei UI" 9
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "安装 ${PRODUCT}"
!ifdef PUBLIC_EDITION
!define MUI_WELCOMEPAGE_TEXT "需要微软 .NET 10 桌面运行时（x64）。下一步可选配本机播放组件和 MiSans 字体。仅在你确认后才会联网，也可安装后再设置。$\r$\n$\r$\n仅为当前用户安装。升级前请备份资料并退出托盘程序。"
!else ifdef LEAN
!define MUI_WELCOMEPAGE_TEXT "此版本使用本机字体。请先安装微软 .NET 10 Desktop Runtime（x64）。$\r$\n$\r$\n仅为当前用户安装到 $INSTDIR。个人资料保存在本机。$\r$\n$\r$\n更新前请在设置中备份资料，退出播放器及托盘图标。"
!else
!define MUI_WELCOMEPAGE_TEXT "仅为当前 Windows 用户安装到 $INSTDIR。$\r$\n$\r$\n新建资料库保存在 $LOCALAPPDATA\${PRODUCT}。升级时沿用原来的个人资料库。$\r$\n$\r$\n更新前请在设置中备份资料，退出播放器及托盘图标。"
!endif
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!define MUI_UNCONFIRMPAGE_TEXT_TOP "将移除应用与快捷方式。视频和个人档案会保留在原位置。"
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

!macro VerifyProfileClosed Folder
  ${If} ${FileExists} "$LOCALAPPDATA\${Folder}\running.lock"
    System::Call 'kernel32::CreateFileW(w "$LOCALAPPDATA\${Folder}\running.lock",i 0x80000000,i 0,p 0,i 3,i 128,p 0)p.r0'
    ${If} $0 == -1
      MessageBox MB_ICONEXCLAMATION|MB_OK "请先退出 ${PRODUCT} 及旧版播放器，包括通知区域中的程序。" /SD IDOK
      Abort
    ${EndIf}
    System::Call 'kernel32::CloseHandle(p r0)'
  ${EndIf}
!macroend

!macro VerifyClosed
  SetShellVarContext current
  SetRegView 64
  !insertmacro VerifyProfileClosed "${PRODUCT}"
  !insertmacro VerifyProfileClosed "AnimeDesk"
!macroend

; Never replace a pre-existing shortcut. Keep the exact write time of links
; created by our installer so a user's later edits survive uninstall.
!macro CreateOwnedShortcut Link Key
  ${IfNot} ${FileExists} "${Link}"
    ClearErrors
    CreateShortcut "${Link}" "$INSTDIR\${PRODUCT}.exe" "" "$INSTDIR\${PRODUCT}.exe" 0
    ${IfNot} ${Errors}
      GetFileTime "${Link}" $0 $1
      ${IfNot} ${Errors}
        WriteRegStr HKCU "${UNREG}" "${Key}" "$0:$1"
      ${EndIf}
    ${EndIf}
  ${EndIf}
!macroend

; $3 = 1 only when both the stored timestamp and the link's target match.
; Read the raw path without asking the shell to locate or run the old program.
!macro CheckOwnedShortcut Link Key Exe
  StrCpy $3 0
  ${If} ${FileExists} "${Link}"
    ClearErrors
    ReadRegStr $2 HKCU "${UNREG}" "${Key}"
    GetFileTime "${Link}" $0 $1
    ${IfNot} ${Errors}
    ${AndIf} $2 == "$0:$1"
      StrCpy $0 0
      !insertmacro ComHlpr_CreateInProcInstance ${CLSID_ShellLink} ${IID_IShellLink} r0 ""
      ${If} $0 P<> 0
        StrCpy $1 0
        ${IUnknown::QueryInterface} $0 '("${IID_IPersistFile}",.r1)'
        ${If} $1 P<> 0
          ${IPersistFile::Load} $1 '("${Link}",${STGM_READ}).r2'
          ${If} $2 = 0
            ${IShellLink::GetPath} $0 '(.r4,${NSIS_MAX_STRLEN},0,4).r2'
            ${If} $2 = 0
            ${AndIf} $4 == "$INSTDIR\${Exe}"
              StrCpy $3 1
            ${EndIf}
          ${EndIf}
          ${IUnknown::Release} $1 ""
        ${EndIf}
        ${IUnknown::Release} $0 ""
      ${EndIf}
    ${EndIf}
  ${EndIf}
!macroend

!macro RemoveOwnedShortcut Link Key Exe
  !insertmacro CheckOwnedShortcut "${Link}" "${Key}" "${Exe}"
  ${If} $3 == 1
    Delete "${Link}"
  ${EndIf}
!macroend

!macro InstallShortcut Folder Key
  !insertmacro CreateOwnedShortcut "${Folder}\${PRODUCT}.lnk" "${PRODUCT}${Key}"
  ${If} $INSTDIR == "${LEGACY_DIR}"
    !insertmacro CheckOwnedShortcut "${Folder}\${PRODUCT}.lnk" "${PRODUCT}${Key}" "${PRODUCT}.exe"
    ${If} $3 == 1
      !insertmacro RemoveOwnedShortcut "${Folder}\${LEGACY_NAME}.lnk" "${Key}" "AnimeDesk.exe"
    ${EndIf}
  ${EndIf}
!macroend

; Only migrate a startup entry for this exact installation. Do not take over
; the entry of a portable copy, a different user command or a custom script.
Function MigrateStartup
  ReadRegStr $0 HKCU "${BOOT}" "AnimeDesk"
  ${If} $0 == '"$INSTDIR\AnimeDesk.exe"'
    ClearErrors
    ReadRegStr $1 HKCU "${BOOT}" "${PRODUCT}"
    ${If} ${Errors}
      ClearErrors
      WriteRegStr HKCU "${BOOT}" "${PRODUCT}" '"$INSTDIR\${PRODUCT}.exe"'
    ${EndIf}
    ReadRegStr $1 HKCU "${BOOT}" "${PRODUCT}"
    ${If} $1 == '"$INSTDIR\${PRODUCT}.exe"'
      DeleteRegValue HKCU "${BOOT}" "AnimeDesk"
    ${EndIf}
  ${EndIf}
FunctionEnd

Function un.onInit
  !insertmacro VerifyClosed
  ReadRegStr $0 HKCU "${UNREG}" "InstallLocation"
  ${If} $INSTDIR == $0
    ${If} $INSTDIR == "${DEFAULT_DIR}"
    ${OrIf} $INSTDIR == "${LEGACY_DIR}"
      Return
    ${EndIf}
  ${EndIf}
  MessageBox MB_ICONEXCLAMATION|MB_OK "安装位置不符，已停止卸载。" /SD IDOK
  Abort
FunctionEnd

Section "${PRODUCT}（必选）" SecApp
  SectionIn RO
  ; Stage all files on the destination volume before replacing any previous build.
  CreateDirectory "$LOCALAPPDATA\Programs"
  IfFileExists "$INSTDIR\*.*" 0 prepare
  IfFileExists "$INSTDIR\portable.flag" conflict 0
  IfFileExists "$INSTDIR\Data\*.*" conflict 0
!ifdef PUBLIC_EDITION
  ${If} ${FileExists} "$INSTDIR\libmpv-2.dll"
    SetErrorLevel 38
    MessageBox MB_ICONEXCLAMATION|MB_OK "请先卸载带播放组件的旧版，再安装此版本。卸载会保留个人资料。" /SD IDOK
    Abort
  ${EndIf}
!endif
!ifdef LEAN
  ; A Lean uninstall manifest cannot account for a previous self-contained runtime.
  ${If} ${FileExists} "$INSTDIR\coreclr.dll"
    SetErrorLevel 37
    MessageBox MB_ICONEXCLAMATION|MB_OK "请先卸载自带运行环境的版本，再安装此版本。卸载会保留个人资料。" /SD IDOK
    Abort
  ${EndIf}
!endif
  ReadRegStr $0 HKCU "${UNREG}" "InstallLocation"
  ${If} $0 != $INSTDIR
  ${OrIfNot} ${FileExists} "$INSTDIR\Uninstall.exe"
    Goto conflict
  ${EndIf}
  IfFileExists "$INSTDIR\${PRODUCT}.exe" prepare 0
  ${If} $INSTDIR == "${LEGACY_DIR}"
    IfFileExists "$INSTDIR\AnimeDesk.exe" prepare conflict
  ${EndIf}
  conflict:
    MessageBox MB_ICONEXCLAMATION|MB_OK "该目录包含便携数据或其他文件，请先检查 $INSTDIR。" /SD IDOK
    Abort
  prepare:
    !insertmacro VerifyClosed
    ClearErrors
    GetTempFileName $R1 "$LOCALAPPDATA\Programs"
    IfErrors failed
    Delete "$R1"
    IfErrors failed
    SetOutPath "$R1"
    IfErrors failed
    SetOverwrite on
    File /r "${BUILD}\${PRODUCT}\*.*"
    IfErrors failed
    WriteUninstaller "$R1\Uninstall.exe"
    IfErrors failed
    SetOutPath "$LOCALAPPDATA\Programs"
    IfErrors failed
    !insertmacro VerifyClosed
    ClearErrors
    StrCpy $R2 ""
    IfFileExists "$INSTDIR\*.*" 0 replace
    GetTempFileName $R2 "$LOCALAPPDATA\Programs"
    IfErrors failed
    Delete "$R2"
    IfErrors failed
    Rename "$INSTDIR" "$R2"
    IfErrors failed
  replace:
    ClearErrors
    Rename "$R1" "$INSTDIR"
    IfErrors 0 register
    ${If} $R2 != ""
      Rename "$R2" "$INSTDIR"
    ${EndIf}
  failed:
    MessageBox MB_ICONSTOP|MB_OK "程序更新未完成。请关闭播放器，并检查磁盘空间和目录权限。个人资料未修改。" /SD IDOK
    Abort
  register:
    SetOutPath "$INSTDIR"
    WriteRegStr HKCU "${UNREG}" "DisplayName" "${PRODUCT}"
    WriteRegStr HKCU "${UNREG}" "DisplayVersion" "${VERSION}"
    WriteRegStr HKCU "${UNREG}" "DisplayIcon" '"$INSTDIR\${PRODUCT}.exe",0'
    WriteRegStr HKCU "${UNREG}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${UNREG}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegDWORD HKCU "${UNREG}" "NoModify" 1
    WriteRegDWORD HKCU "${UNREG}" "NoRepair" 1
    !insertmacro InstallShortcut "$SMPROGRAMS" "MenuLinkTime"
    ; Invalidate only this application's cached icons. Preserve pinned links and user edits.
    System::Call 'shell32::SHChangeNotify(i 0x2000, i 5, w "$INSTDIR\YumeCream.exe", p 0)'
    System::Call 'shell32::SHChangeNotify(i 0x2000, i 5, w "$SMPROGRAMS\YumeCream.lnk", p 0)'
    ${If} ${FileExists} "$DESKTOP\YumeCream.lnk"
      System::Call 'shell32::SHChangeNotify(i 0x2000, i 5, w "$DESKTOP\YumeCream.lnk", p 0)'
    ${EndIf}
    ${If} $INSTDIR == "${LEGACY_DIR}"
      Call MigrateStartup
    ${EndIf}
    ${If} $R2 != ""
      StrCpy $R3 $INSTDIR
      StrCpy $INSTDIR $R2
      !include "${BUILD}\files.nsh"
      ${If} $R3 == "${LEGACY_DIR}"
        Delete "$INSTDIR\AnimeDesk.exe"
        Delete "$INSTDIR\AnimeDesk.dll"
        Delete "$INSTDIR\AnimeDesk.deps.json"
        Delete "$INSTDIR\AnimeDesk.runtimeconfig.json"
      ${EndIf}
      Delete "$INSTDIR\Uninstall.exe"
      RMDir "$INSTDIR"
      StrCpy $INSTDIR $R3
    ${EndIf}
SectionEnd

Section /o "添加桌面快捷方式" SecDesktop
  !insertmacro InstallShortcut "$DESKTOP" "DesktopLinkTime"
SectionEnd

!ifdef PUBLIC_EDITION
Section /o "配置本机播放组件" SecPlayback
  IfSilent donePlayback
  ExecWait '"$INSTDIR\YumeCream.exe" --setup-playback' $0
  donePlayback:
  ClearErrors
SectionEnd
!endif
!ifdef LEAN
Section /o "从小米官网下载 MiSans 字体" SecFont
  IfSilent doneFont
  ExecWait '"$INSTDIR\YumeCream.exe" --setup-misans' $0
  doneFont:
  ClearErrors
SectionEnd
!endif

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONEXCLAMATION|MB_OK "本版本需要 64 位 Windows。" /SD IDOK
    Abort
  ${EndIf}
  !insertmacro VerifyClosed
  ; Never accept a custom path from the registry or /D command line.
  StrCpy $INSTDIR "${DEFAULT_DIR}"
  ReadRegStr $0 HKCU "${UNREG}" "InstallLocation"
  ${If} $0 == "${LEGACY_DIR}"
    StrCpy $INSTDIR "${LEGACY_DIR}"
    !insertmacro CheckOwnedShortcut "$DESKTOP\${LEGACY_NAME}.lnk" "DesktopLinkTime" "AnimeDesk.exe"
    ${If} $3 == 1
      !insertmacro SelectSection ${SecDesktop}
    ${EndIf}
  ${EndIf}
FunctionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
!ifdef PUBLIC_EDITION
  !insertmacro MUI_DESCRIPTION_TEXT ${SecApp} "安装应用。需另行安装 .NET 10 桌面运行时（x64）。"
  !insertmacro MUI_DESCRIPTION_TEXT ${SecPlayback} "从 GitHub 下载或从本机导入。也可等到首次播放再设置。"
!else ifdef LEAN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecApp} "程序与播放组件。需另行安装 .NET 10 Desktop Runtime（x64）。"
!else
  !insertmacro MUI_DESCRIPTION_TEXT ${SecApp} "程序、播放组件与运行环境。默认在开始菜单创建入口。"
!endif
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} "为当前用户添加快捷方式。"
!ifdef LEAN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecFont} "查看小米许可后自行下载，仅供本机使用。不修改系统字体。"
!endif
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Section "Uninstall"
  !insertmacro VerifyClosed
  ReadRegStr $0 HKCU "${BOOT}" "${PRODUCT}"
  ${If} $0 == '"$INSTDIR\${PRODUCT}.exe"'
    DeleteRegValue HKCU "${BOOT}" "${PRODUCT}"
  ${EndIf}
  !insertmacro RemoveOwnedShortcut "$SMPROGRAMS\${PRODUCT}.lnk" "${PRODUCT}MenuLinkTime" "${PRODUCT}.exe"
  !insertmacro RemoveOwnedShortcut "$DESKTOP\${PRODUCT}.lnk" "${PRODUCT}DesktopLinkTime" "${PRODUCT}.exe"
  DeleteRegKey HKCU "${UNREG}"
  !include "${BUILD}\files.nsh"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
