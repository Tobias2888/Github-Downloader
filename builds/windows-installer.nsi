; Builds all Windows installers; build-releases.sh passes these:
;   VERSION   such as 4.0.0
;   SOURCE    the folder with the programs
;   OUTPUT    the installer to write
;   HEADLESS  only for the version without the desktop app
; Both versions use the same folder and registry keys, so installing one replaces the other.

!define APPNAME "Github-Downloader"
!define COMPANY "tobias2888"
!define EXE "Github-Downloader.exe"

Name "${APPNAME}"
OutFile "${OUTPUT}"

InstallDir "$PROGRAMFILES\${COMPANY}\${APPNAME}"
InstallDirRegKey HKCU "Software\${COMPANY}\${APPNAME}" ""

RequestExecutionLevel admin
!include "MUI2.nsh"
!include "WinMessages.nsh"
!include "windows-self-update.nsh"

!define MUI_ICON "../GithubDownloader.Desktop/icon.ico"
!define MUI_UNICON "../GithubDownloader.Desktop/icon.ico"
; 164 x 314 pixels, beside the text of the finish page
!define MUI_WELCOMEFINISHPAGE_BITMAP "installer-side.bmp"
!define MUI_PAGE_CUSTOMFUNCTION_PRE SkipSelfUpdateDirectory
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!ifdef HEADLESS
  !define MUI_FINISHPAGE_TEXT "Open a new terminal and run ghd. All commands are shown by: ghd --help"
!else
  !define MUI_FINISHPAGE_RUN
  !define MUI_FINISHPAGE_RUN_TEXT "Open GitHub Downloader"
  !define MUI_FINISHPAGE_RUN_FUNCTION LaunchInstalledApp
!endif
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

!macro RemoveDesktopEntries
  Delete "$DESKTOP\${APPNAME}.lnk"
  Delete "$SMPROGRAMS\${APPNAME}\${APPNAME}.lnk"
  RMDir "$SMPROGRAMS\${APPNAME}"
  DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "${APPNAME}"
!macroend

; Lets terminals find ghd, or no longer. Terminals that are already open keep their PATH.
!macro ChangePath ACTION
  nsExec::ExecToLog '"$INSTDIR\ghd.exe" installer-path ${ACTION}'
  Pop $0
  ${If} $0 == "0"
    SendMessage ${HWND_BROADCAST} ${WM_SETTINGCHANGE} 0 "STR:Environment" /TIMEOUT=5000
  ${Else}
    DetailPrint "PATH was not changed, so use the full path: $INSTDIR\ghd.exe"
  ${EndIf}
!macroend

Section "Install"

  Call WaitForUpdatingApp
  Call WaitForPrograms
  SetOutPath "$INSTDIR"

!ifdef HEADLESS
  ; this may replace the version with the desktop app
  ${If} ${FileExists} "$INSTDIR\${EXE}"
    !insertmacro RemoveDesktopEntries
    Delete "$INSTDIR\${EXE}"
    Delete "$INSTDIR\*.dll"
    Delete "$INSTDIR\*.pdb"
    RMDir /r "$INSTDIR\resources"
  ${EndIf}
!endif

  ; copy entire publish directory recursively
  File /r "${SOURCE}\*"

  ; save install location in registry
  WriteRegStr HKCU "Software\${COMPANY}\${APPNAME}" "" $INSTDIR

!ifndef HEADLESS
  ; start menu shortcut
  CreateDirectory "$SMPROGRAMS\${APPNAME}"
  CreateShortcut "$SMPROGRAMS\${APPNAME}\${APPNAME}.lnk" "$INSTDIR\${EXE}"

  ; desktop shortcut
  CreateShortcut "$DESKTOP\${APPNAME}.lnk" "$INSTDIR\${EXE}"

  ; autostart for current user
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "${APPNAME}" '"$INSTDIR\${EXE}" --hidden'
!endif

  !insertmacro ChangePath add

  ; write uninstaller
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ; add to Windows uninstall list
!ifdef HEADLESS
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPNAME}" "DisplayName" "${APPNAME} (headless)"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPNAME}" "DisplayIcon" "$INSTDIR\daemon\ghd-daemon.exe"
!else
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPNAME}" "DisplayName" "${APPNAME}"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPNAME}" "DisplayIcon" "$INSTDIR\${EXE}"
!endif
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPNAME}" "UninstallString" "$INSTDIR\Uninstall.exe"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPNAME}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPNAME}" "Publisher" "${COMPANY}"

SectionEnd


Section "Uninstall"

  Call un.WaitForPrograms

  !insertmacro RemoveDesktopEntries
  !insertmacro ChangePath remove

  ; remove files and uninstall exe
  Delete "$INSTDIR\Uninstall.exe"
  RMDir /r "$INSTDIR"

  ; remove registry entries
  DeleteRegKey HKCU "Software\${COMPANY}\${APPNAME}"
  DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPNAME}"

SectionEnd
