!include "FileFunc.nsh"
!include "LogicLib.nsh"

Var UpdateProcessId

Function .onInit
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/UPDATEPID=" $UpdateProcessId
  ${If} ${Errors}
    StrCpy $UpdateProcessId ""
  ${EndIf}
FunctionEnd

Function SkipSelfUpdateDirectory
  ${If} $UpdateProcessId != ""
    ; /D already points at the running application's installation.
    Abort
  ${EndIf}
FunctionEnd

Function WaitForUpdatingApp
  ${If} $UpdateProcessId == ""
    Return
  ${EndIf}

  DetailPrint "Waiting for GitHub Downloader to exit..."
  System::Call 'kernel32::OpenProcess(i 0x100000, i 0, i $UpdateProcessId) p .r0 ?e'
  Pop $1
  ${If} $0 == 0
    ${If} $1 == 87
      ; ERROR_INVALID_PARAMETER: the process has already exited.
      Return
    ${EndIf}
    MessageBox MB_OK|MB_ICONSTOP "Could not wait for GitHub Downloader to exit. Quit the app from its tray menu and run setup again."
    Abort
  ${EndIf}

  System::Call 'kernel32::WaitForSingleObject(p r0, i 60000) i .r1'
  System::Call 'kernel32::CloseHandle(p r0)'
  ${If} $1 != 0
    MessageBox MB_OK|MB_ICONSTOP "GitHub Downloader has not exited. Quit it from its tray menu and run setup again. No application files have been replaced."
    Abort
  ${EndIf}
FunctionEnd

;--------------------------------
; The files of a running program cannot be replaced. The background service ends by itself about a minute after the
; app was closed, or when the operation it is doing is finished. It is not stopped here, because that could
; interrupt an operation.

!macro CheckRunning FILE RESULT
  StrCpy ${RESULT} "0"
  ${If} ${FileExists} "${FILE}"
    ClearErrors
    FileOpen $0 "${FILE}" a
    ${If} ${Errors}
      StrCpy ${RESULT} "1"
    ${Else}
      FileClose $0
    ${EndIf}
  ${EndIf}
!macroend

!macro DefineWaitForPrograms UN
Function ${UN}WaitForPrograms
  ${Do}
    !insertmacro CheckRunning "$INSTDIR\Github-Downloader.exe" $1
    ${If} $1 == "0"
      ${ExitDo}
    ${EndIf}
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "GitHub Downloader is open. Quit it from its tray menu, then click Retry." IDRETRY +2
    Abort
  ${Loop}

  ${Do}
    !insertmacro CheckRunning "$INSTDIR\ghd.exe" $1
    ${If} $1 == "0"
      ${ExitDo}
    ${EndIf}
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "ghd is running in a terminal. Wait until it is finished or press Ctrl+C there, then click Retry." IDRETRY +2
    Abort
  ${Loop}

  StrCpy $2 0
  ${Do}
    !insertmacro CheckRunning "$INSTDIR\daemon\ghd-daemon.exe" $1
    ${If} $1 == "0"
      ${ExitDo}
    ${EndIf}
    ${If} $2 == 0
      DetailPrint "Waiting up to 90 seconds for GitHub Downloader's background service to end..."
    ${EndIf}
    ${If} $2 >= 90
      MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "GitHub Downloader's background service is still running, perhaps because it is installing something. Click Retry to wait longer." IDRETRY +2
      Abort
      StrCpy $2 0
    ${EndIf}
    Sleep 1000
    IntOp $2 $2 + 1
  ${Loop}
FunctionEnd
!macroend

!insertmacro DefineWaitForPrograms ""
!insertmacro DefineWaitForPrograms "un."

!ifndef HEADLESS
Function LaunchInstalledApp
  ; Use the desktop shell to open the app with the signed-in user's permissions.
  ExecShell "open" "$WINDIR\explorer.exe" '"$INSTDIR\${EXE}"'
FunctionEnd
!endif
