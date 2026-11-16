# Instalación vigente — 0.13.6; Windows sola aceptada frente a Task Manager

El usuario confirmó físicamente: Scout muestra/oculta su ventana frente a Task
Manager sin abrir Inicio, y Win+E funciona. Recibo final: Visible=true, Active=true,
ForegroundProcess=Scout, StartForeground=false, Hook=Auxiliar protegido conectado.
Evidencia: consolidacion-2026-10-28/reparacion-2026-11-15e/physical-acceptance.json.
No repetir pruebas antiguas: todos los Scout.Hook.Checks temporales están cerrados.

App 0.13.6-alpha.20261115+8ad3311d58063177e756464578399638adfb77e7.
Identidad instalada 124e4a02950c480294ee61540775c53e. 1796 archivos y 21 archivos
persistentes de perfil verificados; inicio y accesos conservados. Reparación final
15e con respaldo de cinco archivos y manifiesto SHA-256
6ED333971DB6D5714119CA13BDBFA7593B5B2C0981498D5CDE7F8016108C9208.
NO repetir ApplyRepair ni prepare.py. 15d conserva la transición inicial de 0.13.5;
15e completa el manejo de tarea ausente en la interfaz, mismo número de versión.

El usuario AUTORIZÓ por separado la instalación permanente del auxiliar. Instalado
correctamente desde .evaluation/winkey-0136/bridge-fixed, fuente 8ad3311, en
C:/Program Files/Scout Keyboard/68DED5ADB11E6700. 400 archivos por hash y ACL
verificados, usuario normal no puede escribir el ejecutable. Tarea por SID,
propietario Administradores; usuario sólo lectura/ejecución. Sin trigger propio.
La interfaz y el motor siguen en RID 8192; auxiliar/lanzador RID 12288. App arrancó
desde tarea real con window-loaded y local-index-ready sin fallos registrados.
startup-0136-probe.json, helper-installed-verified.json (15d), helper-task-verified.json
(15e) y installed.json acreditan esos niveles de aceptación.

La máscara incluso elevada falló. El router final retiene Win-down de un tap y
entrega prefijo+evento en un lote sólo para combinaciones. Nunca consumir sólo
Win-up: deja el modificador lógico presionado (prueba descartada y liberada).
No elevar la interfaz completa ni tocar UAC. El auxiliar sólo maneja el atajo,
se desengancha al cerrar Scout/desactivar tecla/capturar otro atajo. Perfiles de
prueba aislados no se conectan al instalado. Ver docs/ATAJO_ADMIN_0.13.6_2026-11-15.md.

13 contratos de auxiliar, suite de rutas/hook, 22 checks WPF de traspaso y 34 de
uso diario pasaron; lanzador nativo probado con entorno CLR/profiler falso.
El primer instalador falló antes de crear carpeta por FileNotFoundException al
consultar tarea inexistente. Corregido y probado contra Scheduler real; errores
previos quedan en archivos temporales nuevos, no se sobrescribieron originales.

La entrada independiente de Aplicaciones instaladas retira tarea/registro con UAC;
binarios protegidos quedan recuperables. Actualizar el auxiliar con bytes distintos
requiere transición verificada; actualmente se rechaza antes de detener el previo.
Instalador público, próxima medición de reinicio y CORE01 global no se acreditan.
Sin subagentes. Índices, modelos, preferencias y originales conservados.

# Antecedente — 0.13.5

Scout 0.13.5-alpha.20261115 instalada y arrancada desde la tarea real, en segundo
plano, con window-loaded y local-index-ready sin fallos registrados. 1796 archivos
y 21 archivos persistentes del perfil verificados; inicio y accesos conservados.
Identidad 7d00f50db3ef42ffa663bfd3260b68fe. Evidencia y respaldo pequeño de seis
binarios: consolidacion-2026-10-28/reparacion-2026-11-15c. NO repetir ApplyRepair
ni prepare.py. Tarea Running, sin demora programada, prioridad 5.

Código e7f7a0f; docs/USABILIDAD_0.13.5_2026-11-15.md. Paquete completo verificado,
SHA-256 de manifiesto 8963C782B61BCE131DE1C8ADD76309FC4A1AE206C5DE7340730965629B3535DD.
Incluye 100/200/245 resultados, catálogo de 34 preferencias, asignación física local
sin hidratación, mascota reactiva y máscara Win candidata. 122 contratos de acciones,
81 coordinador, 30 datos y 34 WPF pasaron; hooks sin generar entrada. CUA no detecta
la ventana flotante aun abierta por el usuario; no insistir en lanzar procesos.

Pendiente aceptación FÍSICA de Windows sola, solicitada tras instalación por async.
Leer %LOCALAPPDATA%/Scout/shortcut-last-tap.json cuando el usuario pulse la tecla.
No afirmar que Inicio está resuelto hasta aceptación. No usar entrada simulada como
sustituto. Falta aceptación visual de mascota/almacenamiento y uso prolongado.
Voz/panel de procesos siguen sólo investigados; sin subagentes ni publicación pública.

# Antecedente — 0.13.4

Scout 0.13.4-alpha.20261115 instalada y arrancada desde la tarea real, en segundo
plano, con window-loaded y local-index-ready sin errores registrados. Almacenamiento
adaptado a la referencia explícita https://clove.kshv.me/#storage: bandas de puntos,
foco/detalle, leyenda con iconos, papelera medida, carga por etapas, caché de sesión
30 min y escaneo dedicado de baja prioridad. Limpieza autorizada por el usuario
con revisión, selección y confirmación: temporales antiguos y archivos personales
admitidos; sólo Papelera, con revalidación y sin vaciarla ni desinstalar apps.
Ver docs/ALMACENAMIENTO_CLOVE_0.13.4_2026-11-15.md para alcance y limitaciones.

1796 archivos y 20 archivos del perfil verificados; inicio y accesos conservados.
Identidad 9bef633e6707431688442f7d5fefb1e0. Evidencia y respaldo pequeño de 6 archivos
cambiados (6,434,381 bytes): consolidacion-2026-10-28/reparacion-2026-11-15b.
NO repetir ApplyRepair. Inicio sin demora, prioridad 5; Raycast Disabled.
106 comprobaciones WPF y 26 de datos pasaron; fixture de symlink declara SKIP por
privilegio faltante. El reciclaje real se verificó sólo con archivos desechables
creados para la prueba. No se ejecutó limpieza personal durante instalación.
Falta aceptación visual en la instalación final y uso prolongado; no es CORE01.
Voz/panel de procesos siguen sólo investigados, sin subagentes ni implementación.

## Antecedente — 0.13.3

Scout 0.13.3-alpha.20261115 instalada y arrancada desde la tarea real en segundo
plano, con window-loaded y local-index-ready sin errores registrados. Almacenamiento
por etapas y caché de sesión con fecha; herramientas toleran errores de escritura;
acción Buscar actualizaciones conectada al canal firmado; liberación de Win ordenada.
Voz y panel de procesos sólo investigados por instrucción del usuario, sin activar
micrófono ni implementar esas funciones. Ver docs/REVISION_RESPUESTA_0.13.3_2026-11-15.md
 y docs/INVESTIGACION_VOZ_PROCESOS_2026-11-15.md.

1796 archivos y 20 archivos del perfil verificados; inicio/accesos conservados.
Identidad dafc9712312c49ab9a03e6a64cb1d3a5. Evidencia y respaldo de los 6 archivos
cambiados: consolidacion-2026-10-28/reparacion-2026-11-15a. NO repetir ApplyRepair.
Tarea sin demora, prioridad 5, un proceso principal --background. Raycast Disabled.
114 contratos de acciones, fixture de hooks y 89 checks WPF pasaron. Falta prueba
física de la tecla Win, aceptación visual, próximo reinicio y uso prolongado.
No declara CORE01 completo ni instalador público de nueva versión publicado.

## Antecedente — 0.13.2

Scout 0.13.2-alpha.20261113 instalado y arrancado desde la tarea real, en segundo
plano: window-loaded y local-index-ready sin errores registrados. Selección y
copia PDF, OCR explícito por página, almacenamiento por categorías con matriz
y programas instalados; canal público firmado conectado, aún sin instalador
publicado. Ver docs/PDF_ALMACENAMIENTO_0.13.2_2026-11-13.md y
 docs/CANAL_PUBLICO_2026-11-13.md.

1796 archivos instalados y 20 archivos del perfil verificados; inicio y accesos
conservados. Identidad ecec45e9a9a945038ea9908babe5cc8b. Evidencia y respaldo
pequeño: consolidacion-2026-10-28/reparacion-2026-11-13a. NO repetir ApplyRepair.
Un proceso principal --background; tarea sin demora, prioridad 5. Raycast se
encontró habilitado nuevamente y se desactivó conforme a la elección del usuario.
Falta aceptación interactiva en sus monitores y uso prolongado; no es CORE01.

## Antecedente — 0.13.1

Scout 0.13.1-alpha.20261112 instalado; corrige transición real claro/oscuro,
tinte efectivo 30–85%, idioma en superficies propias, semántica limpia y pestaña
Almacenamiento con disco general y desglose Scout. 102 checks integrados, 565
idioma, 49 preferencias y 103 contratos de acciones aprobados. Ver
[REVISION_UI_0.13.1](docs/REVISION_UI_0.13.1_2026-11-12.md).

Evidencia `consolidacion-2026-10-28/reparacion-2026-11-12h`: 1796 archivos
instalados y 21 persistentes del perfil verificados; inicio y accesos conservados.
Identidad `da5dcdcb0ee9424bb58e4c148f10b8e0`; respaldo pequeño de 12 binarios
cambiados (7,995,582 bytes). ApplyRepair aplicado con éxito: NO repetir runner.
Arrancó desde la tarea real en segundo plano y registró local-index-ready sin
error. Falta la aceptación visual del usuario en sus monitores y uso prolongado.

## Antecedente — 0.13.0, temas e idioma

Scout **0.13.0-alpha.20261112** instalado mediante transacción local. 1796 archivos
y 21 archivos persistentes del perfil verificados; inicio y accesos conservados.
Identidad `85bd7aae24104eb5811ca4fe12249558`. Evidencia y respaldo de 12 binarios
cambiados: `consolidacion-2026-10-28/reparacion-2026-11-12g`. No repetir runner.
Arrancó desde la tarea real en segundo plano y registró local-index-ready.

Ajustes ofrece Claro/Oscuro/Sistema y Español/English. Nueva instalación conserva
la elección explícita de idioma; reparaciones respetan el perfil existente.
Ver [TEMA_IDIOMA_2026-11-12](docs/TEMA_IDIOMA_2026-11-12.md).
Actualizaciones: avisar y pedir confirmación. Instalador público/código privado.
Preparación conectada a Ajustes y Acerca de; canal público y firma pendientes,
por lo que informa SourceNotConfigured y no descarga ni instala versiones.
Ver [SCOUT_ACTUALIZACIONES](docs/SCOUT_ACTUALIZACIONES.md).

54 checks WPF integrados, 40 preferencias, 12 combinaciones tema/color, 144 setup,
51 contratos de actualización y comprobaciones de acciones/material/HTML/hooks.
Esto no acredita aceptación general CORE01, uso prolongado ni próximo reinicio.
Raycast permanece Disabled; la tarea conserva prioridad normal y cero demora.

## Antecedente — 0.12.7, inicio sin espera artificial

Scout **0.12.7-alpha.20261112** instalado y arrancado desde la tarea real, sin
Delay (PT0S normalizado por Windows), con índice disponible. App/Setup también
generan cero espera al recrear inicio. Raycast permanece Disabled por petición.
Identidad `1ecbc8ad36ee4de49831dc0e722e40aa`, 1796 archivos y 21 persistentes del
perfil verificados; inicio/accesos conservados. Evidencia `reparacion-2026-11-12f`
bajo consolidacion-2026-10-28 y `startup-no-delay-probe.json`. No repetir runners.
Los 116 contratos de inicio pasan con PT0S. Falta medir el próximo reinicio real;
cero demora programada no elimina el tiempo de carga de Windows y del programa.

## Antecedente — 0.12.6, arranque de sesión

Scout **0.12.6-alpha.20261112** instalado y ejecutándose desde la tarea real de
Windows, sin apertura manual. Recibos started/window-loaded/local-index-ready;
un solo proceso principal. Duplicado --background sale sin activar una ventana.
El usuario pidió «Sólo Scout al iniciar»: Raycast Disabled, Scout tarea por SID
Limited/InteractiveToken y prioridad normal; Run compatible conservado. App/Setup
y desinstalador gestionan ambos registros con propiedad exacta y rollback.
Ver [ARRANQUE_WINDOWS_2026-11-12](docs/ARRANQUE_WINDOWS_2026-11-12.md).
Evidencias: `consolidacion-2026-10-28\inicio-2026-11-12` y `reparacion-2026-11-12e`
bajo la raíz Scout. Identidad: `92d3114c0b044e77a04910c1a8517a19`; 1796 archivos
verificados, 20 persistentes del perfil conservados. No repetir runners.
Se reutilizó staging; no hay otro respaldo de bases/modelos. Los temporales
bloqueados por revisión automática siguen protegidos. Falta próximo reinicio real;
una prueba de tarea a demanda no se presenta como reinicio de Windows.

## Antecedente — 0.12.5, congelamientos

Scout **0.12.5-alpha.20261112** está instalado y arrancó. Se trasladaron escrituras
y constructores SQLite fuera de WPF, se eliminó IO bajo el candado del dispatcher
y se agruparon notificaciones del watcher sin perder eventos durables. Persistir
sesión y liberar caché no bloquea la interfaz. 90 pruebas WPF: writer retenido 1 s,
baseline 1131 ms de intervalo máximo entre pulsos; corregido, 32–47 ms.
Ver [CORRECCION_CONGELAMIENTOS_2026-11-12](docs/CORRECCION_CONGELAMIENTOS_2026-11-12.md).
Evidencia: `C:\Work\active\Scout\consolidacion-2026-10-28\reparacion-2026-11-12d`.
Identidad: `0a110099bda341149419571b1f63dd35`; 1796 archivos verificados,
25 archivos persistentes del perfil conservados; SHM volátil excluido. Inicio y
accesos conservados. No repetir runners ni crear otro respaldo completo de datos.
La prueba de contención no equivale a aceptación de estabilidad prolongada.

## Antecedente — 0.12.4, guardado y carpetas

Scout **0.12.4-alpha.20261112** está instalado y arrancó en el destino habitual.
Corrige guardado durante tareas, carpetas y actualización de la vista. Consulta
real al perfil encuentra ZoomIt carpeta primero, junto al ZIP y ejecutables:
61,9 ms para nombres (no mide UI ni inferencia). Se conservó la cola de eventos.
Ver [CORRECCIONES_GUARDADO_CARPETAS_2026-11-12](docs/CORRECCIONES_GUARDADO_CARPETAS_2026-11-12.md).
Evidencia: `C:\Work\active\Scout\consolidacion-2026-10-28\reparacion-2026-11-12c`.
Identidad: `a067390464264fff8eae6b629b83ea31`; 1796 archivos verificados.
Bases, WAL y preferencias conservaron hashes durante instalación. Sólo un SHM
cambió durante una consulta paralela propia; el informe documenta la verificación.
No repetir ApplyRepair ni crear otro respaldo completo de bases/modelos.
Se reutilizó `.evaluation/repair-0123`. La revisión automática bloqueó limpiar
`published` y `payload`; siguen presentes. No intentar eludir ese bloqueo.
Desinstalador registrado en Windows; conserva perfil/modelos/servicio NTFS externo.
No hay detector/actualizador automático de versiones. Falta aceptación visual,
reinicio y estabilidad prolongada. Las pruebas no cierran todo CORE01.

## Antecedente — 0.12.2, primera reparación del 12 de noviembre

Scout **0.12.2-alpha.20261112** está instalado en
`C:\Users\alexis\AppData\Local\Programs\Scout`, con 1796 archivos verificados.
La transacción conservó los 19 archivos de bases/sidecars/preferencias del perfil,
inicio automático y accesos. Modelos y servicio NTFS externo conservados.
Se registró el desinstalador nuevo, que preserva el perfil.

Fuentes locales: rama `fix/2026-11-12-incidencias`; ver
[CORRECCIONES_INCIDENCIAS_2026-11-12](docs/CORRECCIONES_INCIDENCIAS_2026-11-12.md).
Evidencia y respaldo consistente:
`C:\Work\active\Scout\consolidacion-2026-10-28\reparacion-2026-11-12`.
`installed.json` confirma instalación y preservación; no repetir `ApplyRepair`.
Paquete local: `C:\ScoutBuilds\reparacion-20261112-01`. No publicado ni subido.
Quedan pendientes revisión visual de esta instalación, reinicio y uso prolongado.
El control de pantalla devolvió detención incluso tras la autorización de retomar.
El otro chat está coordinando almacenamiento: no generar más respaldos completos.

## Antecedente — 11 de noviembre de 2026

Scout 0.12.1-alpha.20261111 quedó instalado mediante el motor transaccional en
`%LOCALAPPDATA%\Programs\Scout`, con 1.387 archivos verificados por SHA-256.
El perfil habitual permanece en `%LOCALAPPDATA%\Scout`; las bases y sidecars
coincidieron con el respaldo consistente previo al arranque. La única preferencia
modificada durante la integración fue `StartWithWindows=true`, por autorización
expresa del usuario. Escritorio, Inicio y HKCU Run apuntan al destino único.

Las instalaciones anteriores Programs/Scout y Programs/Scout.Native se archivaron
con hashes en `C:\Work\active\Scout\archivo\instalaciones-2026-11-11` para reversión.
Se exportó y retiró el registro de desinstalación antiguo 0.11.1: su comando apuntaba
al destino ahora ocupado por la versión nueva. El panel nuevo aún no registra un
desinstalador general; no ejecutar el Desinstalar.exe archivado contra la instalación nueva.
El servicio NTFS existente se conserva; no se reemplazó ni se elevó Scout.

La rama privada vigente es `alpha/2026-11-11-inicio-unificado`. Ver
[CORRECCION_INICIO_2026-11-11](docs/CORRECCION_INICIO_2026-11-11.md).
Se probó el comando exacto registrado para inicio, sin reiniciar Windows.
La aceptación del siguiente reinicio y de uso prolongado sigue pendiente.
Las secciones fechadas en octubre a continuación son antecedentes históricos.

# Retomar Scout en Codex local — 28 de octubre de 2026

## Continuación local realizada

Actualización de consolidación: [INSTALACION_LIMPIA_SCOUT](docs/INSTALACION_LIMPIA_SCOUT.md).
Entrega unificada: `C:\Work\active\Scout\entrega\Scout_0.12.0_Windows_x64`.
Incluye runtime y dependencias fijados; el paquete anterior sin modelos es histórico.
El otro chat «Depurar archivos obsoletos de Scout» lleva la limpieza general y
conserva las carpetas de este bloque por coordinación autorizada por el usuario.

Leer también [CONTINUIDAD_WINDOWS_2026-10-28](docs/CONTINUIDAD_WINDOWS_2026-10-28.md):
registra las comprobaciones físicas, correcciones y límites de esta continuación.
Fuentes activas: `C:\Work\active\Scout\continuidad-2026-10-28\Scout_Fuentes`.
Candidata publicada sin instalar: `C:\ScoutBuilds\candidata-local-20261028-01`.
La instalación limpia sigue pendiente; conservar datos y la entrada de inicio
personalizada hasta resolver su destino. El punto de partida de abajo es histórico.

Esta carpeta contiene las fuentes completas y actualizadas de la sesión de nube.
Abrir **esta carpeta**, donde están AGENTS.md y src, como proyecto de Codex local.
Extraerla en una carpeta de desarrollo nueva, fuera de la instalación y de los datos
de Scout. No fusionarla sobre una versión anterior ni sobre AppData de Scout.
La conversación de la nube no se transfiere automáticamente: este documento y
AGENTS.md son el punto de continuidad.

## Punto de partida comprobado

- Candidata entregada: 0.12.0-integration-20261027, aplicación/panel/servicio x64.
- Fuentes de producto comprobadas: SHA-256
  8ce6e436cc7a7ea7bf4a85f48426cfd4230d86b27024814879c231604910d305.
  Es el algoritmo del runner, no el hash del ZIP; la documentación de continuidad
  se añadió después y queda fuera de ese hash.
- 39/39 etapas portables aprobadas, fuentes constantes. Ver
  docs/continuidad-local-2026-10-28/evidencia/report.json y sus logs.
- Motor de instalación: 85 comprobaciones, con interrupciones de procesos en seis
  fronteras. El payload real de 709 archivos se instaló, reparó y verificó en Linux,
  sin ejecutar binarios Windows. CORE01Accepted=false sigue siendo correcto.
- El usuario mostró en Windows el instalador finalizado, NTFS marcado preparado y
  búsqueda «device man» con Administrador de dispositivos. Evidencia visual reportada
  por el usuario; no equivale a comprobar el servicio/journal ni abrir ese comando.

## Funciones ya conectadas: conservarlas

- Calculadora acotada en búsqueda, Enter copia, sin intérprete de código/historial.
- Nueve herramientas Windows con alias español/inglés y destinos controlados.
- Filtros por fecha/tamaño en SQL, documentos, búsqueda semántica y multimedia.
- Preferencias de resultados locales opt-in, acotadas, con validación de identidad
  y opción de olvidar; desactivadas por defecto.
- Inspección por archivo del estado y evidencia vigente de extracción.
- Panel WPF .NET 10 basado en el ZIP v3.5, unido al motor transaccional real:
  manifiesto, staging, verificación, commit, rollback y recuperación.
- NTFS parte del funcionamiento general, servicio con privilegios separados,
  recibo de intento de autorización y comprobación posterior real por Scout.

No cambiar modelos/dimensiones ni borrar datos para corregir UI o coordinación.
No reintroducir el sandbox ni el actualizador de demostración del ZIP original.
Python permanece en herramientas/referencias históricas; el producto publicado usa
C#/.NET y Rust, con ScoutIncludePythonReference=false por defecto.

## Siguiente bloque en Windows

1. Inventariar SDK/toolchain y rutas reales de instalación/datos. No asumir las rutas
   /workspace de los logs de nube ni reutilizar esa infraestructura literalmente.
2. Revisar instalación y arranque sin modificar índices, modelos o preferencias.
   Distinguir componente NTFS preparado de servicio vivo, autorización de carpetas,
   transporte operativo y continuidad USN comprobada.
3. Verificar búsqueda/apertura de Device Manager, calculadora/portapapeles, filtros,
   inspección y preferencias opt-in en la interfaz real.
4. Medir CPU/RAM en reposo, primera búsqueda, indexación y recuperación. No atribuir
   100% de aceptación a una pantalla ni inventar porcentajes.
5. Pulir lo observado en las capturas:
   - En commit, 709/709 archivos con «0.0 KiB / 296.8 MiB» y 90%: no hay evidencia de
     pérdida de bytes, pero el contador vuelve visualmente a cero. Revisar
     InstallationProgress/Committing y OnProgress de InstallerController.
   - Textos mezclados: pantalla inglesa y advertencia española del host. Unificar
     localización conservando el motivo real del aviso.
   - Se preservó una entrada personalizada de inicio llamada Scout. Investigar su
     destino antes de cambiarla; esa protección es intencionada. No borrar entradas
     ajenas ni ocultar el pendiente simplemente para mostrar éxito completo.
6. Contrastar después la arquitectura PDF requisito por requisito y cerrar brechas
   con evidencia, no sólo nombres de clases o nuevas pantallas.

## Referencias y mapa

- docs/especificacion/Scout_plan.pdf: especificación original.
- docs/arquitectura-2026-10-18/Scout_Arquitectura_Maestra.pdf: evolución posterior.
- docs/CORE01_MATRIZ_PDF.md: trazabilidad y límites de las validaciones.
- src/Scout.Core: cálculo, catálogo, filtros, preferencias, contratos.
- src/Scout.App: WPF y conexiones de esas funciones en producción.
- src/Scout.Ntfs.Service y native/scout_identity: servicio e identidad/NTFS nativos.
- src/Scout.Setup.Core y src/Scout.Setup: motor y panel del instalador.
- tools/Build-ScoutNativeSetup.ps1 y tools/Scout.Package: distribución actual.
- COMPILAR_INSTALADOR.ps1 delega al flujo actual; -LegacyNsis es legado explícito.
  Los otros scripts históricos no sustituyen el flujo del panel recién integrado.

## Compilar desde PowerShell

Se necesita .NET **SDK 10** para desarrollar (el runtime incluido en la aplicación
instalada no es el SDK). Para reconstruir la DLL: Rust x64 MSVC con rust-lld.
Consultar requisitos existentes antes de instalar herramientas. NuGet requiere red
en el primer restore. El panel no descarga modelos ni runtimes de inferencia.

```powershell
dotnet --info
dotnet build src/Scout.Setup/Scout.Setup.csproj -c Release
dotnet build src/Scout.App/Scout.App.csproj -c Release -p:ScoutNativeEnabled=false
```

ScoutNativeEnabled=false en esa compilación no prueba ni distribuye la DLL Rust.
Para una candidata completa en una **carpeta de salida nueva**:

```powershell
.\tools\Build-ScoutNativeSetup.ps1 -OutputDirectory C:\ScoutBuilds\candidata-local-01
```

No publicar encima de la instalación en uso. No elevar la sesión completa de Codex
ni Scout para sustituir la separación de privilegios del componente NTFS.

## Pruebas

Ejemplos de suites del bloque nuevo:

```powershell
dotnet run --project tests/Scout.Calculator.Checks -c Release -p:ScoutNativeEnabled=false
dotnet run --project tests/Scout.Actions.Checks -c Release -p:ScoutNativeEnabled=false
dotnet run --project tests/Scout.Filters.Checks -c Release -p:ScoutNativeEnabled=false
dotnet run --project tests/Scout.QueryAffinity.Checks -c Release -p:ScoutNativeEnabled=false
dotnet run --project tests/Scout.DocumentInspection.Checks -c Release -p:ScoutNativeEnabled=false
dotnet run --project tests/Scout.Setup.Checks -c Release
dotnet run --project tests/Scout.NativePriority.Checks -c Release -p:ScoutNativeEnabled=false
```

El runner tools/Validate-Core01Portable.py reproduce las 39 etapas de nube; su
Backend.Checks usa --managed-only y varios proyectos WPF sólo se compilan. Para
Windows evaluar además las suites reales de navegación/arranque/multimedia y
CORE01 conforme al entorno. Un fallo en Windows se investiga; no debilitar identidad,
ACL o las pruebas para repetir el resultado de Linux. Reportar comandos y límites.

## Qué incluye y qué no incluye esta entrega

Fuentes, assets/licencias, fixtures, PDFs, herramientas y evidencia técnica de
nube. Se excluyen bin/obj/target, caches, historial Git, ejecutables publicados,
pesos de modelos y datos de usuario. No contiene herramientas instaladas en la nube.
No es una exportación de tu AppData ni reemplaza los paquetes de instalación ya
entregados por Drive. Las referencias históricas en docs se mantienen como contexto.

## Control de versiones

Repositorio privado existente: https://github.com/Alexis12240/Scout.
Base histórica conservada: 9dccd3ab474cd840e1fc301725011f5868c69876.
Rama de esta continuidad: integration/windows-local-2026-10-28.
No se reescribe main ni se fuerza un push. La rama incluye los avances completos
desde esa base; partir de ella para no volver al snapshot anterior.

```powershell
git clone --branch integration/windows-local-2026-10-28 https://github.com/Alexis12240/Scout.git Scout
cd Scout
git status
```

Autenticarse en GitHub localmente si el clon privado lo requiere; nunca pegar
tokens en código, commits ni mensajes. Abrir Scout en Codex local. Crear ramas
por cambio, revisar diff y ejecutar las pruebas relevantes antes de cada commit.
Los instaladores/ZIP van fuera del historial de fuentes; los datos y modelos
siguen excluidos por .gitignore. No asumir que una rama representa una release.

## Mensaje para iniciar la sesión local

> Continúa Scout desde estas fuentes. Lee AGENTS.md y RETOMAR_EN_CODEX.md primero.
> Conserva todas las funciones integradas y los datos existentes. Identifica el
> entorno Windows y verifica la instalación actual sin dar por aceptado MFT/USN.
> Luego aborda los pendientes concretos del documento, comenzando por comprobar
> funcionamiento real, consumo en reposo y detalles observados del instalador.
> Puedes usar multiagentes coordinando archivos. Las actualizaciones automáticas
> siguen fuera de alcance. Distingue lo probado de lo pendiente.
