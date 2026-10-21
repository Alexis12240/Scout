# Scout CORE01: estado vigente y cierre

Corte: 21 de octubre de 2026. Este archivo es la entrada de seguimiento; los informes fechados conservan la evidencia de su momento y no sustituyen este registro. El alcance original sigue siendo el plan y la línea base S01–S25 aportados en el chat «Analiza los documentos de Scout».

El [contraste de las catorce áreas del plan y siguiente bloque](CORE01_PLAN_CIERRE.md) relaciona diseño, implementación y aceptación; incluye la preparación propuesta de GitHub y sus límites.

Control de versiones autorizado posteriormente en este chat: repositorio privado `Alexis12240/Scout`, conservando el historial previo y añadiendo una línea base del trabajo CORE01. La selección excluye runtimes, modelos, índices y nuevos registros personales de QA; las capturas técnicas ya seguidas permanecen en el historial. App y servicio NTFS compilaron con cero errores y advertencias antes de preparar la subida. No se generó otra candidata ni se sustituyó la aplicación abierta. La limpieza de almacenamiento queda para después; esta subida no libera espacio local.

## Referencia operativa

Fuentes: `C:\Work\active\Scout\Scout-dev`. Candidata: `candidates/core01/Scout.exe`, observada ejecutándose con el perfil habitual el 21 de octubre. Inicio automático HKCU Scout: esa misma candidata con `--background`. Datos habituales: `%LOCALAPPDATA%\Scout`. La carpeta instalada `%LOCALAPPDATA%\Programs\Scout` es otra ubicación; no asumir que contiene la misma compilación.

`tools/Start-Core01.ps1` inicia explícitamente el perfil aislado `.evaluation/core01-data`; no es el lanzador del perfil habitual. `tools/Build-Core01.ps1` publica en la candidata y rechaza sobrescribirla en ejecución. Cerrar mediante Salir de Scout, esperar workers y respaldar datos antes de sustituir binarios o migrar bases.

## Pendientes del alcance completo

La estimación histórica del [balance](CORE01_BALANCE_2026-10-21.md) fue 60%, con diez ámbitos de igual peso. No es una medición de búsquedas correctas y no aumenta por ordenar archivos. Ningún bloque se declara cerrado integralmente.

| Bloque | Estado de cierre y aceptación necesaria |
|---|---|
| Worker nativo e IPC | Integrado; falta estabilidad prolongada, cargas variadas y recuperación de fallos. |
| Identidad, hashes, derivados y persistencia | Integrados parcialmente; faltan casos de enlaces, reemplazos, renombres masivos y recuperación sobre datos reales. |
| NTFS/MFT/USN y servicio | El balance anterior informa servicio persistente y cursor; falta continuidad ante gaps, suspensión, permisos y volúmenes inaccesibles. No repetir la instrucción antigua de UAC por sesión como estado vigente. |
| Supervisor y DAG global | Parcial; completar coordinación y recuperación entre servicios antes de dar por aceptado el núcleo. |
| Recursos y E/S | Parcial; completar cobertura del gobernador y medir presión real, sin equiparar estimaciones a cuotas físicas. |
| Filtros, código e idiomas | Integrados en casos concretos; falta aceptación con documentos y código propios. |
| Ranking y latencia | Abierto: reproducir `cua`/`Cuaderno` frente a `cuando`, priorizar por intención sin ocultar resultados útiles; comprobar consultas humanas y frío/caliente. |
| PDF y multimedia | Bloqueo de dependencias PDF reparado en el manifiesto local; lector comprobado con 20 páginas reales. Falta aceptación del visor visible y medios largos/variados, OCR y cobertura. |
| Windows y apariencia | Transparencia visual fallida según usuario; sigue abierta. Falta aceptación de resaltado, arranque, monitores y DPI. |
| Distribución y actualización | Abierta: herramientas/perfiles autosuficientes, instalación, actualización, rollback y aceptación conjunta. |

Orden de cierre: regresiones visibles PDF/transparencia/ranking; distribución estable; brechas del núcleo; aceptación conjunta de continuidad y uso prolongado. Usar las comprobaciones pertinentes a cada cambio y sesiones reales representativas.

## Limpieza realizada y límites

- Agrupadas 15 carpetas `Scout_Windows_v0_*` y sus 15 ZIP en `C:\Work\active\Scout\archivo\versiones-publicadas`. Se verificaron 3.290 archivos, 615.496.825 bytes, antes y después con SHA-256. El manifiesto conserva origen/destino; trasladar no libera espacio.
- Conservado el LEEME anterior, idéntico byte por byte, en `historico/LEEME_0_11_1.md`. El LEEME principal pasa a describir CORE01.
- No se borran carpetas `candidates/local-*`, `.evaluation`, `app`, fuentes Python ni herramientas antiguas por fecha o nombre. Pueden contener dependencias, evidencias o compatibilidad opt-in. Requieren comprobar referencias y alternativa de recuperación antes de retirarlas.
- No se alteraron índices, modelos, checkpoints ni configuración de búsqueda. No se ordenó reindexación ni compactación.

## Clasificación documental

| Material | Uso vigente |
|---|---|
| Este archivo y `../LEEME.md` | Entrada, operación y pendientes actuales. |
| `CORE01_BALANCE_2026-10-21.md` | Balance histórico base de este seguimiento; sus hashes PDF describen el defecto anterior a la reparación. |
| `CORE01_ARRANQUE_2026-10-21.md` | Evidencia del arreglo de inicio; Acrylic aceptado por DWM no acredita transparencia visible. |
| `CORE01_IMPLEMENTACION_2026-10-20.md` | Evidencia de implementación; auxiliar por sesión y Poppler desde caché ajena quedaron sustituidos. No seguir esas partes como instrucciones actuales. |
| `CORE01_RESALTADO_2026-10-20.md` | Evidencia de corrección; aceptación visual pendiente. |
| `CAMBIOS_*`, `OBJETIVOS_0_*`, `VALIDACION_0_*`, `VALIDACION_LOCAL_*`, `AVANCE_*`, `SEGUIMIENTO_LOCAL.md`, `CONTINUAR_EN_PC.md` | Historial de versiones y decisiones. Un pendiente antiguo no prueba que siga ausente ni una prueba antigua acredita la candidata actual. |
| `REVISION_*`, `INVESTIGACION_*`, `PLAN_*`, arquitectura y comparaciones | Referencias/propuestas: contrastar con código y evidencia actual antes de convertirlas en trabajo. |
| Carpetas `qa-*`, manifiestos, JSON, logs y licencias | Evidencia/procedencia; conservar trazabilidad y avisos legales. No son instrucciones de ejecución actuales. |

## Reparación local del lector PDF

`tools/Prepare-Core01Pdf.py` descarga una distribución Windows de Poppler fijada a `26.09.0-0`, exige el SHA-256 del ZIP publicado en la API de la release y conserva paquete, datos y licencias en `.evaluation/tools`. Reejecutarlo compara el runtime con el ZIP verificado y rechaza cambios; no vuelve a firmar archivos locales desconocidos.

El manifiesto `.evaluation/media-tools.json` ahora apunta a esa copia propiedad del proyecto, con hashes de los dos ejecutables y sus 131 DLL. Se conserva `.evaluation/media-tools.before-owned-pdf.json` para revertir. FFmpeg, modelos y preferencias no se modifican. Al abrir otra vez el visor se carga el manifiesto; no hace falta sustituir el ejecutable abierto.

Validación del 21 de octubre: se reejecutó el aprovisionador sin cambios y se inspeccionó visualmente el render de la página 9 del PDF real previamente rechazado. `Scout.Multimodal.Checks --pdf-compatibility` pasó sus seis comprobaciones: 20/60 páginas renderizadas, coordenadas, derivados reales, cobertura parcial explícita, original idéntico y rechazo de DLL alterada/conjunto incompleto. Se añadió a ese proyecto de comprobaciones la referencia de compilación omitida a `LlamaPinnedRuntime.cs`; no se recompiló ni sustituyó la aplicación abierta. No se ha comprobado el visor WPF visible con el nuevo manifiesto ni el resto de la colección.

Fuente y paquete: https://github.com/oschwartz10612/poppler-windows/releases/tag/v26.09.0-0 . SHA-256: `7a6f256a0ddf7536182246a5733331bf4677cbcc34f4663774947ad34556c8d0`.

Este aprovisionamiento resuelve la dependencia mutable local del PDF. No convierte el instalador en una distribución autosuficiente: modelos, FFmpeg, speech, runtime nativo y manifiestos todavía necesitan una política de instalación y actualización conjunta.
