Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "x64.nsh"
!include "nsDialogs.nsh"
!include "WinMessages.nsh"
!include "FileFunc.nsh"
!define VERSION "0.11.0"
!define APP_VERSION "0.11.0"
Name "Scout"
!ifndef SCOUT_SETUP_OUTPUT
!define SCOUT_SETUP_OUTPUT "../ScoutSetup-0.11.0.exe"
!endif
OutFile "${SCOUT_SETUP_OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\Scout"
RequestExecutionLevel user
SetCompressor /SOLID lzma
ManifestDPIAware true
BrandingText "Scout ${VERSION}"
Icon "../src/Scout.App/Assets/scout.ico"
UninstallIcon "../src/Scout.App/Assets/scout.ico"
VIProductVersion "0.11.0.0"
VIAddVersionKey /LANG=1034 "ProductName" "Scout"
VIAddVersionKey /LANG=1034 "FileDescription" "Instalador de Scout"
VIAddVersionKey /LANG=1034 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=1034 "LegalCopyright" "Scout contributors"
Var FinishSummary
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "Scout, listo para encontrar"
!define MUI_WELCOMEPAGE_TEXT "Instala o actualiza Scout en tu cuenta de Windows.$\r$\n$\r$\nSe conservarán tus preferencias, favoritos e índices.$\r$\n$\r$\nCierra Scout desde su bandeja antes de continuar. Los requisitos que falten se descargarán con conexión a internet."
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
Page custom SemanticPage SemanticPageLeave
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\Scout.exe"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!define MUI_FINISHPAGE_RUN_TEXT "Abrir Scout"
!define MUI_FINISHPAGE_TEXT "$FinishSummary"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Spanish"
Var SemanticMode
Var SemanticKeep
Var SemanticCPU
Var SemanticCUDA
Var SemanticRepair
Var RepairFlag
Var Dialog
Function SemanticPage
  !insertmacro MUI_HEADER_TEXT "Componentes semánticos" "La actualización habitual conserva el entorno que ya funciona."
  nsDialogs::Create 1018
  Pop $Dialog
  ${NSD_CreateLabel} 0 0 100% 32u "Se comprobarán los componentes antes de instalar. No se borrarán tus índices ni la caché del modelo. Las descargas necesarias aparecerán en el registro de progreso."
  Pop $0
  ${NSD_CreateRadioButton} 0 40u 100% 20u "Actualizar solo Scout; conservar semántica sin cambios"
  Pop $SemanticKeep
  ${NSD_CreateRadioButton} 0 66u 100% 20u "Preparar / comprobar semántica en CPU"
  Pop $SemanticCPU
  ${NSD_CreateRadioButton} 0 92u 100% 20u "Preparar / comprobar semántica con NVIDIA (CUDA)"
  Pop $SemanticCUDA
  ${NSD_CreateCheckBox} 0 124u 100% 20u "Reparar componentes dañados si falla su comprobación"
  Pop $SemanticRepair
  ${NSD_CreateLabel} 0 150u 100% 38u "CPU y NVIDIA son opciones explícitas: cambiar entre ellas sustituye PyTorch. Las bibliotecas compatibles se reutilizan. Reparar no reinstala componentes que pasan la comprobación."
  Pop $0
  ${If} $SemanticMode == "CPU"
    ${NSD_Check} $SemanticCPU
  ${ElseIf} $SemanticMode == "CUDA"
    ${NSD_Check} $SemanticCUDA
  ${Else}
    ${NSD_Check} $SemanticKeep
  ${EndIf}
  ${If} $RepairFlag == "-Repair"
    ${NSD_Check} $SemanticRepair
  ${EndIf}
  nsDialogs::Show
FunctionEnd
Function SemanticPageLeave
  StrCpy $SemanticMode "Keep"
  StrCpy $RepairFlag ""
  ${NSD_GetState} $SemanticCPU $0
  ${If} $0 == ${BST_CHECKED}
    StrCpy $SemanticMode "CPU"
  ${EndIf}
  ${NSD_GetState} $SemanticCUDA $0
  ${If} $0 == ${BST_CHECKED}
    StrCpy $SemanticMode "CUDA"
  ${EndIf}
  ${NSD_GetState} $SemanticRepair $0
  ${If} $0 == ${BST_CHECKED}
    ${If} $SemanticMode == "Keep"
      MessageBox MB_ICONINFORMATION "Selecciona CPU o NVIDIA para comprobar y reparar ese entorno."
      Abort
    ${EndIf}
    StrCpy $RepairFlag "-Repair"
  ${EndIf}
FunctionEnd
Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "Scout requiere Windows de 64 bits."
    Abort
  ${EndIf}
  SetShellVarContext current
  StrCpy $SemanticMode "Keep"
  StrCpy $FinishSummary "Scout está actualizado. Tus preferencias, favoritos e índices se conservaron.$\r$\n$\r$\nLa primera descarga del modelo se realiza desde Scout al activar la búsqueda semántica."
FunctionEnd
Section "Scout y acceso en Inicio" SEC_APP
  SectionIn RO
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  File /oname=InstalarRequisitos.ps1 "../INSTALAR.ps1"
  File "../COMPROBAR_REQUISITOS.ps1"
  File "../PROGRESO_INSTALACION.ps1"
  DetailPrint "Comprobando .NET Desktop Runtime 10 y WebView2…"
  nsExec::ExecToStack '"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\InstalarRequisitos.ps1" -PrerequisitesOnly -NoLaunch'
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
  File "../PLAN_SEMANTICA.ps1"
  File "../PROGRESO_INSTALACION.ps1"
  File "../VERIFICAR_SEMANTICA.ps1"
  File "../EJECUTAR_OPERACION.ps1"
  File "../INSTALADOR_GRAFICO.ps1"
  File "../Instalar_Scout.vbs"
  SetOutPath "$INSTDIR\Setup\semantic"
  File "../semantic/requirements.txt"
  File "../semantic/verify_runtime.py"
  File "../semantic/inspect_runtime.py"
  File "../semantic/verify_gpu.py"
  SetOutPath "$INSTDIR"
  CreateShortCut "$SMPROGRAMS\Scout.lnk" "$INSTDIR\Scout.exe" "" "$INSTDIR\Scout.exe" 0
  WriteUninstaller "$INSTDIR\Desinstalar.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "DisplayName" "Scout"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "DisplayIcon" "$INSTDIR\Scout.exe,0"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "UninstallString" '"$INSTDIR\Desinstalar.exe"'
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "EstimatedSize" $0
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout.Desktop" "NoRepair" 1
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
SectionEnd
Section /o "Acceso directo en el escritorio" SEC_DESKTOP
  CreateShortCut "$DESKTOP\Scout.lnk" "$INSTDIR\Scout.exe" "" "$INSTDIR\Scout.exe" 0
SectionEnd
Section "-Componentes semánticos" SEC_SEMANTIC
  ${If} $SemanticMode != "Keep"
    SetDetailsView show
    DetailPrint "Comprobando y preparando semántica $SemanticMode dentro de este asistente…"
    nsExec::ExecToLog '"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$INSTDIR\Setup\INSTALAR_SEMANTICA.ps1" -Backend $SemanticMode $RepairFlag'
    Pop $0
    ${If} $0 != 0
      StrCpy $FinishSummary "Scout se actualizó, pero la semántica no terminó de prepararse.$\r$\n$\r$\nTus índices se conservaron. Puedes repetir este asistente para comprobar o reparar los componentes. Consulta el registro en $LOCALAPPDATA\Scout\setup-logs."
      MessageBox MB_ICONEXCLAMATION "Scout se actualizó, pero la preparación semántica no terminó. Consulta los detalles y el registro en $LOCALAPPDATA\Scout\setup-logs.$\r$\n$\r$\nPuedes volver a ejecutar este mismo asistente y elegir comprobar o reparar los componentes."
      SetErrorLevel 2
    ${Else}
      StrCpy $FinishSummary "Scout y sus componentes semánticos están verificados.$\r$\n$\r$\nSe reutilizaron las dependencias compatibles. El modelo se descargará desde Scout cuando actives la semántica; tus índices existentes se conservaron."
      DetailPrint "Componentes verificados. Activa la semántica en Preferencias de Scout cuando quieras usarla."
    ${EndIf}
  ${Else}
    DetailPrint "Entorno semántico conservado sin cambios."
  ${EndIf}
SectionEnd
Function un.onInit
  nsExec::ExecToStack '"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -Command "if(Get-Process Scout -ErrorAction SilentlyContinue){exit 1};exit 0"'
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
