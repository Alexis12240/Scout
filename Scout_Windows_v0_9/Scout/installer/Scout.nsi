Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "x64.nsh"
!define VERSION "0.9.0"
Name "Scout"
OutFile "../ScoutSetup-0.9.0.exe"
InstallDir "$LOCALAPPDATA\Programs\Scout"
RequestExecutionLevel user
SetCompressor /SOLID lzma
ManifestDPIAware true
BrandingText "Scout ${VERSION}"
Icon "../src/Scout.App/Assets/scout.ico"
UninstallIcon "../src/Scout.App/Assets/scout.ico"
VIProductVersion "0.9.0.0"
VIAddVersionKey /LANG=1034 "ProductName" "Scout"
VIAddVersionKey /LANG=1034 "FileDescription" "Instalador de Scout"
VIAddVersionKey /LANG=1034 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=1034 "LegalCopyright" "Scout contributors"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "Scout, listo para encontrar"
!define MUI_WELCOMEPAGE_TEXT "Instala o actualiza Scout en tu cuenta de Windows.$\r$\n$\r$\nSe conservarán tus preferencias, favoritos e índices.$\r$\n$\r$\nCierra Scout desde su bandeja antes de continuar. Los requisitos que falten se descargarán con conexión a internet."
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\Scout.exe"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!define MUI_FINISHPAGE_RUN_TEXT "Abrir Scout"
!define MUI_FINISHPAGE_SHOWREADME
!define MUI_FINISHPAGE_SHOWREADME_TEXT "Preparar semántica opcional (CPU o NVIDIA)"
!define MUI_FINISHPAGE_SHOWREADME_FUNCTION PrepareSemantics
!define MUI_FINISHPAGE_SHOWREADME_NOTCHECKED
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Spanish"
Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "Scout requiere Windows de 64 bits."
    Abort
  ${EndIf}
  SetShellVarContext current
FunctionEnd
Section "Scout y acceso en Inicio" SEC_APP
  SectionIn RO
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  File /oname=Requisitos.ps1 "../INSTALAR.ps1"
  DetailPrint "Comprobando .NET Desktop Runtime 10 y WebView2…"
  nsExec::ExecToStack '"$SYSDIR\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\Requisitos.ps1" -PrerequisitesOnly -NoLaunch'
  Pop $0
  Pop $1
  ${If} $0 != 0
    DetailPrint "$1"
    MessageBox MB_ICONSTOP "No se completaron los requisitos. No se ha actualizado Scout.$\r$\n$\r$\n$1"
    Abort
  ${EndIf}
  SetOutPath "$INSTDIR"
  File /r "../app/*"
  SetOutPath "$INSTDIR\Licenses"
  File "../docs/licenses/*"
  SetOutPath "$INSTDIR\Setup"
  File "../INSTALAR_SEMANTICA.ps1"
  File "../INSTALAR_GPU.ps1"
  File "../VERIFICAR_SEMANTICA.ps1"
  File "../EJECUTAR_OPERACION.ps1"
  File "../INSTALADOR_GRAFICO.ps1"
  File "../Instalar_Scout.vbs"
  SetOutPath "$INSTDIR\Setup\semantic"
  File "../semantic/requirements.txt"
  File "../semantic/verify_runtime.py"
  File "../semantic/verify_gpu.py"
  SetOutPath "$INSTDIR"
  CreateShortCut "$SMPROGRAMS\Scout.lnk" "$INSTDIR\Scout.exe" "" "$INSTDIR\Scout.exe" 0
  WriteUninstaller "$INSTDIR\Desinstalar.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "DisplayName" "Scout"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "DisplayIcon" "$INSTDIR\Scout.exe,0"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "UninstallString" '"$INSTDIR\Desinstalar.exe"'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "NoRepair" 1
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
SectionEnd
Section /o "Acceso directo en el escritorio" SEC_DESKTOP
  CreateShortCut "$DESKTOP\Scout.lnk" "$INSTDIR\Scout.exe" "" "$INSTDIR\Scout.exe" 0
SectionEnd
Function PrepareSemantics
  ; El preparador requiere Scout cerrado; se abre sin iniciar una descarga.
  Exec '"$SYSDIR\wscript.exe" "$INSTDIR\Setup\Instalar_Scout.vbs"'
FunctionEnd
Function un.onInit
  nsExec::ExecToStack '"$SYSDIR\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -Command "if(Get-Process Scout -ErrorAction SilentlyContinue){exit 1};exit 0"'
  Pop $0
  Pop $1
  ${If} $0 != 0
    MessageBox MB_ICONSTOP "Cierra Scout desde su bandeja antes de desinstalar."
    Abort
  ${EndIf}
FunctionEnd
Section "Uninstall"
  SetShellVarContext current
  MessageBox MB_OKCANCEL "Cierra Scout desde su bandeja antes de continuar. Se conservarán tus datos e índices en tu perfil." IDOK +2
  Abort
  Delete "$SMPROGRAMS\Scout.lnk"
  Delete "$DESKTOP\Scout.lnk"
  DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "Scout"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop"
  ; Solo el directorio del programa. Nunca se elimina LOCALAPPDATA\Scout.
  RMDir /r "$INSTDIR"
SectionEnd
