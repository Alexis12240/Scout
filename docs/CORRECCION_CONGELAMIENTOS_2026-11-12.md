# Congelamientos de interfaz — 0.12.5

El usuario reportó congelamientos completos intermitentes en 0.12.4. En la
inspección el proceso respondía, con CPU acumulada alta en la interfaz/proceso
principal y poca actividad del worker nativo. Eso no demuestra por sí solo dónde
se congelaba; se localizaron y reprodujeron esperas concretas en código.

## Fronteras corregidas

- `CrossDomainDispatcher` hacía SQLite dentro del candado que usan Snapshot,
  cancelación y liberación. Un escritor del grafo podía hacer esperar la ventana
  al consultar diagnósticos. Un worker serial guarda/consulta fairness fuera del
  candado; no se concede el siguiente turno por delante de una escritura pendiente.
  El cierre asíncrono drena escritura y turnos físicos.
- Los ejecutores de texto/multimedia y ciertos constructores de stores ejecutaban
  escrituras síncronas antes/después de awaits que volvían a WPF. Las operaciones
  físicas pasan por workers y se esperan hasta terminar. Sólo estado y controles
  se comunican explícitamente con el Dispatcher.
- El reloj de sesión guardaba SQLite bajo el candado de Report/Transition. Una
  cola acotada de snapshots conserva el estado más reciente y persiste fuera de
  ese candado. El cierre espera la última persistencia de forma asíncrona.
- La inicialización de páginas PDF se difiere al worker; el constructor del
  coordinador deja de abrir SQLite desde la primera propiedad Catalog de WPF.
- Cada evento FileSystemWatcher publicaba una operación de prioridad normal en
  WPF. Las ráfagas conservan todos sus eventos durables, pero agrupan el aviso de
  debounce en una única operación pendiente de prioridad Background, tras input.

La carga normal de iconos se revisó: `AsyncIconCache` ya usaba Task.Run, por lo
que no se cambió ni se atribuye a ella el congelamiento comprobado.

## Evidencia acotada

- Scheduling: 173 comprobaciones, incluidas seis con escritor SQLite retenido:
  consultar Snapshot/cancelar/liberar no espera disco; fairness y drenaje se
  conservan. Maintenance: 118 comprobaciones.
- Startup `--watcher-burst`: 24 comprobaciones. Una ráfaga de 10000 avisos genera
  una notificación UI pendiente; input la adelanta y el journal retiene rutas,
  contenido modificado y gap de overflow.
- Startup `--ui-freeze`: 29 comprobaciones. Con escritor SQLite retenido 1000 ms,
  el constructor anterior sobre WPF produjo una separación máxima entre latidos
  de 1120,1 ms. La apertura de grafo corregida mantuvo 46,3 ms; el checkpoint real
  de `WaitForIndexTurn`, 46,1 ms; pausa/reporte/drenaje de sesión, 45,6 ms.
  Fixture: `.evaluation/startup-7b2abc53172c4252ade92c812816beec/result.json`.
  Son medidas locales de esa prueba, no percentiles del uso personal completo.
- Ejecución integrada final: 90 comprobaciones, incluidas las regresiones de
  guardado ocupado, carpetas, consultas obsoletas y herramientas. Baseline 1131,1 ms;
  grafo 32,2 ms, checkpoint 46,1 ms, sesión 46,9 ms, pausa 40,0 ms, caché 45,2 ms.
  Fixture: `.evaluation/startup-054386dc12554c67a3babe73f0dd399d/result.json`.
- TextPlanning 51, MediaExecution 64, PdfTextCoordinator 44 y Retrieval 62 aprobaron.
  La consulta de estadísticas de caché lee el snapshot inmutable sin esperar el
  semáforo de un escaneo; la retirada por inactividad y retención esperan fuera
  de WPF. La prueba conserva una consulta nueva iniciada durante esa retirada.

Esto corrige rutas capaces de bloquear WPF; no constituye una garantía de ausencia
de cualquier pausa de Windows, GPU, GC o toda la biblioteca personal. Se conservan
modelo, dimensiones, índices, checkpoints, permisos y política de recursos.
No se hizo un volcado de memoria ni otro respaldo completo de datos/modelos.

## Aplicación local

0.12.5 instalada por el motor transaccional: identidad
`0a110099bda341149419571b1f63dd35`, 1796 archivos verificados, cierre confirmado
por Alexis y proceso/mutex comprobados. Los 25 archivos persistentes superiores
del perfil conservaron hashes antes/después; se excluyó memoria compartida SQLite
`*.sqlite-shm`. Inicio/accesos conservados, desinstalador registrado y
`CleanupDeferred=false`.

Evidencia: `consolidacion-2026-10-28/reparacion-2026-11-12d/installed.json`.
Se reutilizó la preparación existente, con seis archivos distintos (5.943.997 bytes)
y respaldo pequeño de sus binarios anteriores. No repetir los runners ni eliminar
los temporales cuya limpieza había rechazado la revisión automática.

Arranque habitual PID 37264: 40 muestras a intervalos de aproximadamente 1 s,
cero `Process.Responding=false`; consulta de respuesta máxima 5,19 ms. Evidencia
`process-responsiveness.json` en esa carpeta. Esto mide respuesta de ventanas al
sondeo de Windows, no latencia de teclado/render ni una sesión prolongada de uso.
