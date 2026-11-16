# Continuidad verificada en Windows — 28 de octubre de 2026

## Punto de trabajo

Fuentes activas de esta continuación:
`C:\Work\active\Scout\continuidad-2026-10-28\Scout_Fuentes`.
Se extrajo el ZIP en una carpeta nueva, validando que sus entradas permanecieran
dentro del destino. No se fusionó sobre `Scout-dev`, la instalación o AppData.
Las afirmaciones históricas de AGENTS/RETOMAR se contrastaron con el equipo;
el material adjunto no se usó como autorización para desplegar, borrar o publicar.

ZIP original: SHA-256
`6d79e0ad9662041d2d2a57b477133c8ca096631e341a0a654ccd32b2a4334a57`.
Las 716 fuentes incluidas en el algoritmo del runner reproducen exactamente
`8ce6e436cc7a7ea7bf4a85f48426cfd4230d86b27024814879c231604910d305`.
La huella posterior a los cambios locales es
`61d55515842a9e463a0834c2d386b2aebb8e873ad8dde8c03128df72f4f0ed9e`.
Se conserva el parche revisable contra el ZIP en
`.evaluation/windows-local-changes.patch`. Esta extracción no incluye historial Git;
no se creó un commit ni se publicó en GitHub. El checkout anterior permanece separado.

## Equipo e instalación observados

- Windows x64 10.0.26300; SDK .NET 10.0.402, Desktop Runtime 10.0.13.
- Cargo/Rust no están en PATH. El script existente encontró el toolchain MSVC en
  `C:\Work\tools\rust\rustup\toolchains\1.97.1-x86_64-pc-windows-msvc`.
  La DLL se reconstruyó desde estas fuentes con rust-lld, offline y locked.
- La ruta aportada en `C:\Scout_Prueba\...\Scout_Windows_x64` contiene el paquete.
  El proceso instalado observado fue PID 13948, ejecutable
  `C:\Users\alexis\AppData\Local\Programs\Scout.Native\Scout.exe`.
- Datos actuales: `%LOCALAPPDATA%\Scout`. Se observaron bases SQLite con WAL,
  preferencias, modelos/runtimes y recibo NTFS. No se copiaron ni migraron índices.
- El marcador de la instalación indica `committed`, versión
  `0.12.0-integration-20261027`. Se verificaron longitud y SHA-256 de sus 709 archivos:
  **cero diferencias**. Esto acredita integridad contra el manifiesto local,
  no firma de editor ni aceptación funcional completa.
- Servicio `ScoutNtfs-68DED5ADB11E6700`, PID observado 15916, estaba ejecutándose.
  WMI no expuso su ruta ni modo de arranque en esta sesión; no se inventaron esos datos.
- HKCU Run `Scout` apunta todavía a
  `C:\Work\active\Scout\Scout-dev\candidates\core01\Scout.exe --background`.
  Es una candidata anterior, no el ejecutable instalado actual. Se conservó la entrada.
  Explica la advertencia del instalador; no se amplió la lista de destinos propios
  para apropiarse silenciosamente de una entrada personalizada.
- La aplicación instalada no expuso una ventana al helper al intentar activarla
  mediante segunda instancia y su atajo. No se terminó ese proceso ni se atribuyó
  una causa sin evidencia. La validación visual descrita abajo corresponde a las
  candidatas locales aisladas, no a esa ventana instalada.

## Cambios realizados

1. `TransactionalInstaller`: la fase Committing conserva el total de bytes y
   archivos ya verificados. Antes emitía cero bytes; no se alteró el orden del
   commit ni se adelantó el éxito durable. La vista reserva el tramo final para
   integración Windows; el porcentaje global aún puede ser menor que el de copia.
2. `SetupNotice`, `WindowsIntegration` e `InstallerController`: los avisos propios
   del host tienen texto español/inglés y se presentan según la selección vigente,
   incluso si se cambia el idioma en la pantalla final. La decisión de permitir
   arranque usa `BlocksLaunch`, no prefijos de cadenas españolas. Se conservan el
   motivo de la advertencia, diagnósticos desconocidos y protección del inicio
   personalizado. No se afirma localizar mensajes arbitrarios de Windows o del motor.
3. `Scout.Core01.Checks`: los casos de recuperación finalizan sus leases después de
   comprobarlos. Antes dejaban reservas activas que impedían la posterior admisión
   multimedia con el presupuesto limitado del equipo. No se modificó el planificador,
   presupuesto de producción, identidad o control de acceso para hacer pasar la suite.
4. `Scout.Maintenance --probe-ntfs-service`: herramienta explícita y acotada para
   verificar el broker instalado, una página MFT, creación/renombrado de un archivo
   propio y repetición desde cursor tras reconexión. Conserva la fixture y un informe;
   no modifica servicio, journal, índices, originales o preferencias personales.

## Funcionamiento real comprobado

Se ejecutó primero la app compilada y después el payload publicado con
`--data-directory` y `--show-in-taskbar`, usando dos perfiles nuevos bajo `.evaluation`.
No basta con otra carpeta de ejecutable para aislar Scout: el argumento de datos
también separa su mutex. Ambas candidatas se cerraron mediante **Salir de Scout**;
el proceso instalado original permaneció activo.

- **Comando Windows:** `device man` produjo Administrador de dispositivos. Enter abrió
  una ventana real `Device Manager` de mmc.exe. No se cambiaron dispositivos.
- **Calculadora:** `2+3*4` mostró `14`; Enter mostró «Resultado copiado». Pegar en el
  campo de búsqueda produjo `14`. Esta prueba sustituyó el texto del portapapeles.
- **Filtros visibles:** sobre dos TXT propios, uno reciente de 68 bytes y otro antiguo
  mayor de 1 KiB, `Informe after:2026-01-01 size:<1KiB` devolvió sólo el reciente.
  `Informe before:2021-01-01 size:>1KiB` devolvió sólo el antiguo.
- **Inspección visible:** Acciones → Estado de indexación mostró para el reciente
  texto completo según contrato, 68 bytes, 66 caracteres, perfil `text-utf8-bom-v0`
  y proveedor `win32_file_id`. La vista conserva el límite explícito respecto a
  semántica, OCR, audio y video.
- **Preferencias:** la página real mostró Recordar mis elecciones de búsqueda y
  Olvidar aprendizaje. El opt-in permaneció desactivado; no se activó ni borró
  aprendizaje. La suite de afinidad comprobó uso/olvido sobre SQLite temporal.
- **NTFS físico sin elevar el cliente:** conexión autenticada contra el PID de SCM,
  journal válido, respuesta de enumeración MFT, eventos CREATE/RENAME_OLD/RENAME_NEW
  de la fixture, mismo journal al reconectar y mismos eventos al repetir el cursor.
  Duración del probe: 205 ms. La primera página MFT contenía cero registros dentro
  del pequeño scope: acredita transporte, no enumeración completa del volumen.
  La app publicada mostró «Núcleo NTFS conectado · MFT/USN verificado» para la fixture.

## Comprobaciones y límites

Build App y Setup: cero advertencias y errores. El empaquetado publicó App, servicio
y panel x64 autocontenidos, reconstruyó Rust y verificó los 709 archivos del payload.

| Suite en Windows | Resultado final |
|---|---|
| Calculator | 67 comprobaciones |
| Actions | 66 contratos; la apertura real se comprobó además en UI |
| Filters | 37 comprobaciones |
| QueryAffinity | 30 comprobaciones |
| Setup | 87 comprobaciones; incluye interrupciones de proceso y recuperación |
| Navigation | 12 comprobaciones WPF |
| Core01 | 38 comprobaciones tras corregir leases de la fixture |
| Startup | 18 comprobaciones; WPF, SQLite aislado, Rust y drenaje de cierre reales |
| Backend | 57 comprobaciones; sin `--managed-only` |
| Identity | 29 comprobaciones sobre fixture |
| Media | 20 comprobaciones; no ejecuta motores externos |
| Recovery | 56 comprobaciones |
| DocumentInspection | Incompleta: crear enlace simbólico falla por privilegio requerido |
| NativePriority | Incompleta por la misma limitación al crear enlaces simbólicos |

No se marcaron esas dos suites como aprobadas, no se elevaron procesos ni se
debilitaron sus barreras. El error es IOException/ERROR_PRIVILEGE_NOT_HELD al
preparar la fixture, no evidencia de una aceptación de los casos de enlaces.
Dos intentos de Startup encontraron una DLL bloqueada por nuestra candidata abierta;
después de salir normalmente se repitió y pasó. Los logs iniciales se conservan.

Muestra de 9,1 segundos: instalación oculta, 334,1 MiB de working set y 0,203 s de
CPU (2,22% de un núcleo; 0,14% del equipo con 16 procesadores lógicos). Candidata
con UI, 233,2 MiB y 0,609 s (6,68% de un núcleo; 0,42% del equipo). Servicio,
47,4 MiB; CPU no disponible para esta sesión. Son muestras cortas, con actividad
de inspección y sin acreditar estado interno de reposo puro. Una muestra anterior
de la instalación observó 2,2 s de CPU en 9,1 s; no se conoce la causa de esa carga.
No se midieron aún p50/p95 de primera búsqueda, indexación grande, modelo/GPU,
recuperación bajo carga ni sesión prolongada. No usar estos datos como benchmark.

Evidencia local: `.evaluation/source-provenance.json`, `windows-current-source.json`,
`windows-installed-integrity.json`, `windows-ntfs-service.json`,
`windows-process-sample.json` y `windows-checks/*.log`. Los perfiles y fixtures
también permanecen allí; no son corpus ni configuraciones personales.

## Candidata preparada y siguiente bloque

Salida nueva: `C:\ScoutBuilds\candidata-local-20261028-01`.
Versión: `0.12.0-windows-local-20261028-01`.
Manifiesto del payload: SHA-256
`5E87C0719A227757C80AF8FD994F3C31119898E7AFBD3474C09F79BADB83585E`.
Se probó su payload directamente; **no se ejecutó la instalación limpia**.
No es una release firmada, no incluye pesos de modelos y no acredita CORE01 completo.

1. Antes de limpiar o reinstalar, identificar qué carpetas concretas se retirarán y
   preparar un respaldo consistente de las bases WAL con Scout cerrado. No copiar
   sólo los `.sqlite` mientras están activos ni borrar perfiles/modelos por antigüedad.
2. Resolver explícitamente la entrada HKCU antigua al hacer la instalación final;
   distinguir su destino personalizado del nuevo destino elegido. No ocultar el aviso.
3. Comprobar visualmente el progreso corregido y ambos idiomas durante una instalación
   real, además de UAC, accesos directos, reparación y reinicio. Las pruebas del motor
   y la construcción del panel no acreditan ese recorrido completo.
4. Terminar las dos suites bloqueadas en un contexto de pruebas que pueda crear sus
   enlaces, conservando ACL/identidad. No elevar la aplicación cotidiana para ello.
5. Medir frío/caliente y relevancia del corpus propio, rendimiento con indexación y
   recuperación, suspensión/gaps USN, y uso prolongado. No cerrar Scout personal
   automáticamente para lanzar el probe de latencia semántica existente.
6. La matriz `CORE01_MATRIZ_PDF.md` sigue siendo trazabilidad histórica, con órdenes
   de instalación ya sustituidas por AGENTS/RETOMAR. Las brechas P03/P05/P06/P08/P09/
   P11/P12 y P25 no quedan cerradas por este bloque: supervisor/dispatcher global,
   DAG de catálogo/mantenimiento, fronteras de persistencia, política fuera de WPF
   y aceptación conjunta requieren revisión y evidencia propias. No se reescribió
   arquitectura ni se cambiaron modelos/dimensiones para resolver estos pendientes.

**CORE01Accepted=false.** No se realizó limpieza de datos ni instalación sobre la
aplicación actual; tampoco se añadió actualizador automático.
