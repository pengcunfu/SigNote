; SigNote installer (NSIS 3, Unicode).
;
; Per-user install to %LOCALAPPDATA%\Programs\SigNote, no elevation needed.
; User data stays in Documents\FNSoftware\SigNote and is only removed when the
; user confirms during uninstall.
;
; Build with:
;   makensis /DAPP_VERSION=0.1.0 /DSOURCE_EXE=... /DOUTFILE=... installer.nsi

Unicode True
ManifestDPIAware true
ManifestSupportedOS Win10

!include "MUI2.nsh"
!include "x64.nsh"

!ifndef APP_VERSION
    !error "APP_VERSION is required"
!endif
!ifndef SOURCE_EXE
    !error "SOURCE_EXE is required"
!endif
!ifndef OUTFILE
    !error "OUTFILE is required"
!endif
!ifndef APP_EXE
    !define APP_EXE "SigNote.exe"
!endif
!ifndef LICENSE_FILE
    !define LICENSE_FILE "..\LICENSE"
!endif
!ifndef NOTICE_FILE
    !define NOTICE_FILE "..\NOTICE"
!endif
!ifndef ICON_FILE
    !define ICON_FILE "..\SigNote\Resources\icon.ico"
!endif

!define PRODUCT_NAME "SigNote"
!define PRODUCT_PUBLISHER "燧岚"
!define PRODUCT_UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\SigNote"
!define MD_PROGID "SigNote.md"

Name "${PRODUCT_NAME} ${APP_VERSION}"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\Programs\SigNote"
InstallDirRegKey HKCU "${PRODUCT_UNINST_KEY}" "InstallLocation"
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 64
BrandingText "${PRODUCT_PUBLISHER}"

VIProductVersion "${APP_VERSION}.0"
VIAddVersionKey /LANG=2052 "ProductName" "${PRODUCT_NAME}"
VIAddVersionKey /LANG=2052 "FileDescription" "${PRODUCT_NAME} 安装程序"
VIAddVersionKey /LANG=2052 "FileVersion" "${APP_VERSION}"
VIAddVersionKey /LANG=2052 "ProductVersion" "${APP_VERSION}"
VIAddVersionKey /LANG=2052 "CompanyName" "${PRODUCT_PUBLISHER}"
VIAddVersionKey /LANG=2052 "LegalCopyright" "© 2026 pengcunfu <contact@fireneb.com>"

!define MUI_ABORTWARNING
!define MUI_ICON "${ICON_FILE}"
!define MUI_UNICON "${ICON_FILE}"
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "运行 ${PRODUCT_NAME}"
!define MUI_LICENSEPAGE_TEXT_TOP "请阅读以下许可协议。"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "${LICENSE_FILE}"
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

; ---------------------------------------------------------------------------
; Init: verify 64-bit Windows, check runtimes.
; ---------------------------------------------------------------------------
Function .onInit
    SetRegView 64
    SetShellVarContext current

    ${IfNot} ${RunningX64}
        MessageBox MB_ICONSTOP "本程序仅支持 64 位 Windows 10 / 11。" /SD IDOK
        Abort
    ${EndIf}

    ; The host is framework-dependent: warn when the .NET 10 Desktop Runtime is missing.
    ClearErrors
    FindFirst $0 $1 "$PROGRAMFILES64\dotnet\shared\Microsoft.WindowsDesktop.App\10.*"
    ${If} ${Errors}
        MessageBox MB_YESNO|MB_ICONQUESTION \
            "未检测到 .NET 10 Desktop Runtime。$\r$\n$\r$\n程序运行需要它，安装程序将继续。是否现在打开下载页面？" \
            /SD IDNO IDNO +2
        ExecShell "open" "https://dotnet.microsoft.com/download/dotnet/10.0"
    ${Else}
        FindClose $0
    ${EndIf}

    ; The Vue shell requires the WebView2 Runtime; the installer warns but continues.
    ClearErrors
    ReadRegStr $2 HKLM "SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}" "pv"
    ${If} $2 == ""
        ReadRegStr $2 HKLM "SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}" "pv"
    ${EndIf}
    ${If} $2 == ""
        ReadRegStr $2 HKCU "Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}" "pv"
    ${EndIf}
    ${If} $2 == ""
        MessageBox MB_YESNO|MB_ICONEXCLAMATION \
            "未检测到 Microsoft Edge WebView2 Runtime。$\r$\n$\r$\n界面需要它，安装程序将继续。是否现在打开下载页面？" \
            /SD IDYES IDNO +2
        ExecShell "open" "https://go.microsoft.com/fwlink/p/?LinkId=2124703"
    ${EndIf}
FunctionEnd

; ---------------------------------------------------------------------------
; Silent install (upgrade): start the app after install, matching the
; default-checked "run" option on the interactive finish page.
; ---------------------------------------------------------------------------
Function .onInstSuccess
    IfSilent 0 +2
    Exec '"$INSTDIR\${APP_EXE}"'
FunctionEnd

; ---------------------------------------------------------------------------
; Install
; ---------------------------------------------------------------------------
Section "主程序" SecMain
    SectionIn RO
    SetShellVarContext current

    ; Close the running app (gracefully first, then force) only when installation
    ; actually begins, so opening the installer never kills a running instance.
    nsExec::ExecToLog 'taskkill /IM "${APP_EXE}" /T'
    Pop $0
    Sleep 1200
    nsExec::ExecToLog 'taskkill /IM "${APP_EXE}" /F /T'
    Pop $0
    Sleep 300

    SetOutPath "$INSTDIR"
    SetOverwrite on

    File "/oname=${APP_EXE}" "${SOURCE_EXE}"
    File "/oname=NOTICE" "${NOTICE_FILE}"
    File "/oname=LICENSE" "${LICENSE_FILE}"

    WriteUninstaller "$INSTDIR\Uninstall.exe"

    ; 清理旧名 SuiLanNote / 燧岚笔记留下的快捷方式，避免升级后残留。
    Delete "$DESKTOP\SuiLanNote.lnk"
    Delete "$DESKTOP\燧岚笔记.lnk"
    Delete "$SMPROGRAMS\SuiLanNote\SuiLanNote.lnk"
    Delete "$SMPROGRAMS\SuiLanNote\卸载.lnk"
    RMDir "$SMPROGRAMS\SuiLanNote"
    Delete "$SMPROGRAMS\燧岚笔记\燧岚笔记.lnk"
    Delete "$SMPROGRAMS\燧岚笔记\SuiLanNote.lnk"
    Delete "$SMPROGRAMS\燧岚笔记\卸载.lnk"
    RMDir "$SMPROGRAMS\燧岚笔记"

    CreateDirectory "$SMPROGRAMS\${PRODUCT_NAME}"
    CreateShortCut "$SMPROGRAMS\${PRODUCT_NAME}\${PRODUCT_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
    CreateShortCut "$SMPROGRAMS\${PRODUCT_NAME}\卸载.lnk" "$INSTDIR\Uninstall.exe"

    WriteRegStr HKCU "${PRODUCT_UNINST_KEY}" "DisplayName" "${PRODUCT_NAME}"
    WriteRegStr HKCU "${PRODUCT_UNINST_KEY}" "DisplayVersion" "${APP_VERSION}"
    WriteRegStr HKCU "${PRODUCT_UNINST_KEY}" "Publisher" "${PRODUCT_PUBLISHER}"
    WriteRegStr HKCU "${PRODUCT_UNINST_KEY}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${PRODUCT_UNINST_KEY}" "DisplayIcon" "$INSTDIR\${APP_EXE}"
    WriteRegStr HKCU "${PRODUCT_UNINST_KEY}" "UninstallString" "$INSTDIR\Uninstall.exe"
    WriteRegStr HKCU "${PRODUCT_UNINST_KEY}" "QuietUninstallString" "$INSTDIR\Uninstall.exe /S"
    WriteRegDWORD HKCU "${PRODUCT_UNINST_KEY}" "NoModify" 1
    WriteRegDWORD HKCU "${PRODUCT_UNINST_KEY}" "NoRepair" 1
SectionEnd

Section /o "创建桌面快捷方式" SecDesktop
    SetShellVarContext current
    CreateShortCut "$DESKTOP\SigNote.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
SectionEnd

Section "关联 .md 文件" SecAssociate
    SetShellVarContext current

    ; ProgID：SigNote.md，供「打开方式」与默认程序调用。
    WriteRegStr HKCU "Software\Classes\${MD_PROGID}" "" "SigNote Markdown 文档"
    WriteRegStr HKCU "Software\Classes\${MD_PROGID}" "FriendlyTypeName" "Markdown 文档"
    WriteRegStr HKCU "Software\Classes\${MD_PROGID}\DefaultIcon" "" "$INSTDIR\${APP_EXE},0"
    WriteRegStr HKCU "Software\Classes\${MD_PROGID}\shell\open\command" "" '"$INSTDIR\${APP_EXE}" "%1"'

    ; 注册到「打开方式」列表（Applications\SigNote.exe）。
    WriteRegStr HKCU "Software\Classes\Applications\${APP_EXE}" "FriendlyAppName" "${PRODUCT_NAME}"
    WriteRegStr HKCU "Software\Classes\Applications\${APP_EXE}\DefaultIcon" "" "$INSTDIR\${APP_EXE},0"
    WriteRegStr HKCU "Software\Classes\Applications\${APP_EXE}\shell\open\command" "" '"$INSTDIR\${APP_EXE}" "%1"'
    WriteRegStr HKCU "Software\Classes\Applications\${APP_EXE}\SupportedTypes" ".md" ""
    WriteRegStr HKCU "Software\Classes\Applications\${APP_EXE}\SupportedTypes" ".markdown" ""

    ; .md 默认程序与 OpenWithProgids（保留其它程序在「打开方式」中的入口）。
    WriteRegStr HKCU "Software\Classes\.md" "" "${MD_PROGID}"
    WriteRegStr HKCU "Software\Classes\.md" "Content Type" "text/markdown"
    WriteRegStr HKCU "Software\Classes\.md" "PerceivedType" "text"
    WriteRegStr HKCU "Software\Classes\.md\OpenWithProgids" "${MD_PROGID}" ""
    WriteRegStr HKCU "Software\Classes\.markdown" "" "${MD_PROGID}"
    WriteRegStr HKCU "Software\Classes\.markdown\OpenWithProgids" "${MD_PROGID}" ""

    ; 通知资源管理器刷新文件关联。
    System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, i 0, i 0)'
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
    !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} "${PRODUCT_NAME} 主程序与卸载程序。"
    !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} "在桌面上创建 ${PRODUCT_NAME} 快捷方式。"
    !insertmacro MUI_DESCRIPTION_TEXT ${SecAssociate} "将 .md / .markdown 文件默认用 ${PRODUCT_NAME} 打开（双击文件直接编辑）。"
!insertmacro MUI_FUNCTION_DESCRIPTION_END

; ---------------------------------------------------------------------------
; Uninstall
; ---------------------------------------------------------------------------
Section "Uninstall"
    SetRegView 64
    SetShellVarContext current

    nsExec::ExecToLog 'taskkill /IM "${APP_EXE}" /T'
    Pop $0
    Sleep 800
    nsExec::ExecToLog 'taskkill /IM "${APP_EXE}" /F /T'
    Pop $0
    Sleep 300

    Delete "$DESKTOP\SigNote.lnk"
    Delete "$DESKTOP\SuiLanNote.lnk"
    Delete "$DESKTOP\燧岚笔记.lnk"
    Delete "$SMPROGRAMS\SigNote\SigNote.lnk"
    Delete "$SMPROGRAMS\SigNote\卸载.lnk"
    RMDir "$SMPROGRAMS\SigNote"
    Delete "$SMPROGRAMS\SuiLanNote\SuiLanNote.lnk"
    Delete "$SMPROGRAMS\SuiLanNote\卸载.lnk"
    RMDir "$SMPROGRAMS\SuiLanNote"
    Delete "$SMPROGRAMS\燧岚笔记\燧岚笔记.lnk"
    Delete "$SMPROGRAMS\燧岚笔记\SuiLanNote.lnk"
    Delete "$SMPROGRAMS\燧岚笔记\卸载.lnk"
    RMDir "$SMPROGRAMS\燧岚笔记"

    Delete "$INSTDIR\${APP_EXE}"
    Delete "$INSTDIR\NOTICE"
    Delete "$INSTDIR\LICENSE"
    Delete "$INSTDIR\Uninstall.exe"
    RMDir "$INSTDIR"

    DeleteRegKey HKCU "${PRODUCT_UNINST_KEY}"

    ; 仅在默认程序仍指向本程序时移除 .md / .markdown 关联，避免误删用户后来选择的其它程序。
    ReadRegStr $0 HKCU "Software\Classes\.md" ""
    ${If} $0 == "${MD_PROGID}"
        DeleteRegValue HKCU "Software\Classes\.md" ""
    ${EndIf}
    ReadRegStr $0 HKCU "Software\Classes\.markdown" ""
    ${If} $0 == "${MD_PROGID}"
        DeleteRegValue HKCU "Software\Classes\.markdown" ""
    ${EndIf}
    DeleteRegValue HKCU "Software\Classes\.md\OpenWithProgids" "${MD_PROGID}"
    DeleteRegValue HKCU "Software\Classes\.markdown\OpenWithProgids" "${MD_PROGID}"
    DeleteRegKey HKCU "Software\Classes\${MD_PROGID}"
    DeleteRegKey HKCU "Software\Classes\Applications\${APP_EXE}"
    System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, i 0, i 0)'

    MessageBox MB_YESNO|MB_ICONQUESTION \
        "是否同时删除用户配置与数据？$\r$\n$\r$\n包括 文档\FNSoftware\SigNote（工作空间列表、会话与缓存）。$\r$\n选择「否」将保留这些数据，重新安装后可继续使用。" \
        /SD IDNO IDNO +2
    RMDir /r "$DOCUMENTS\FNSoftware\SigNote"
    RMDir /r "$DOCUMENTS\FNSoftware\SuiLanNote"
SectionEnd
