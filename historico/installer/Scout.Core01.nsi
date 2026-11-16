Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"
!include "x64.nsh"
Name "Scout CORE 01"
OutFile "../candidates/ScoutSetup-CORE01.exe"
InstallDir "$LOCALAPPDATA\Programs\Scout"
RequestExecutionLevel user
SetCompressor /SOLID lzma
ManifestDPIAware true
Icon "../src/Scout.App/Assets/scout.ico"
UninstallIcon "../src/Scout.App/Assets/scout.ico"
VIProductVersion "0.12.0.0"
VIAddVersionKey /LANG=1034 "ProductName" "Scout CORE 01"
VIAddVersionKey /LANG=1034 "FileDescription" "Instalador de la candidata Scout CORE 01"
VIAddVersionKey /LANG=1034 "FileVersion" "0.12.0"
VIAddVersionKey /LANG=1034 "LegalCopyright" "Scout contributors"
Var Evaluation
!define MUI_WELCOMEPAGE_TITLE "Instalar Scout CORE 01"
!define MUI_WELCOMEPAGE_TEXT "Actualiza Scout conservando tus preferencias, modelos e índices.$\r$\n$\r$\nCierra la instalación que vas a actualizar antes de continuar.$\r$\n$\r$\nEl auxiliar NTFS se instala una vez desde Scout mediante autorización de Windows."
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\Scout.exe"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!define MUI_FINISHPAGE_RUN_TEXT "Abrir Scout"
!define MUI_FINISHPAGE_TEXT "Scout CORE 01 está instalado.$\r$\n$\r$\nSi aún no está instalado el auxiliar NTFS, Scout mostrará la opción para configurarlo una sola vez.$\r$\n$\r$\nLos componentes locales de búsqueda existentes se conservan."
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Spanish"
Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "Scout requiere Windows x64."
    Abort
  ${EndIf}
  SetShellVarContext current
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/EVALUATION" $1
  ${IfNot} ${Errors}
    StrCpy $Evaluation "1"
  ${EndIf}
FunctionEnd
Section "Scout"
  InitPluginsDir
  SetOutPath "$PLUGINSDIR\payload"
  File /r /x .rollback-core01 /x core01-install-files.json "..\candidates\core01\*.*"
  SetOutPath "$PLUGINSDIR"
  File "..\tools\Install-Core01.ps1"
  File "..\COMPROBAR_REQUISITOS.ps1"
  nsExec::ExecToStack '"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\Install-Core01.ps1" -Source "$PLUGINSDIR\payload" -Destination "$INSTDIR"'
  Pop $0
  Pop $1
  ${If} $0 != 0
    DetailPrint "$1"
    MessageBox MB_ICONSTOP "No se completó la instalación.$\r$\n$1"
    SetErrorLevel 1
    Abort
  ${EndIf}
  ${If} $Evaluation != "1"
    CreateShortCut "$SMPROGRAMS\Scout.lnk" "$INSTDIR\Scout.exe" "" "$INSTDIR\Scout.exe" 0
    IfFileExists "$DESKTOP\Scout.lnk" 0 +2
      CreateShortCut "$DESKTOP\Scout.lnk" "$INSTDIR\Scout.exe" "" "$INSTDIR\Scout.exe" 0
    WriteUninstaller "$INSTDIR\Desinstalar.exe"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "DisplayName" "Scout CORE 01"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "DisplayVersion" "0.12.0"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "UninstallString" '$\"$INSTDIR\Desinstalar.exe$\"'
  ${EndIf}
SectionEnd
Section "Uninstall"
  MessageBox MB_YESNO "¿Retirar también el auxiliar permanente NTFS? Windows pedirá autorización. Los índices y modelos se conservarán." IDNO keepHelper
  ExecWait '$\"$INSTDIR\Scout.exe$\" --remove-ntfs'
  keepHelper:
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  File "..\tools\Uninstall-Core01.ps1"
  nsExec::ExecToStack '"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\Uninstall-Core01.ps1" -Directory "$INSTDIR"'
  Pop $0
  Pop $1
  ${If} $0 != 0
    MessageBox MB_ICONSTOP "No se completó la desinstalación.$\r$\n$1"
    SetErrorLevel 1
    Abort
  ${EndIf}
  Delete "$SMPROGRAMS\Scout.lnk"
  Delete "$DESKTOP\Scout.lnk"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop"
  Delete "$INSTDIR\Desinstalar.exe"
  MessageBox MB_OK "Scout se retiró. Tus preferencias, índices, modelos y respaldo de actualización se conservaron."
SectionEnd
