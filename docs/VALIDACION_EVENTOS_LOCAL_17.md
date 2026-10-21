# Eventos incrementales y reconciliación: local-17

Implementación acotada de guía 8.3/15. Proveedor activo: FileSystemWatcher de usuario + barrido de metadatos existente. No se implementó lectura MFT, USN ni solicitud de privilegios. No se toca el almacenamiento vectorial.

## Cambios

- `src/Scout.Core/ChangeJournal.cs`: SQLite WAL independiente (`changes.sqlite` en ejecución futura de la aplicación), eventos por raíz/ruta sin distinción de mayúsculas, generación monotónica, gaps con razón y cursor confirmado por raíz. La cola de escritura tiene capacidad 2048; callbacks usan `TryWrite`, sin esperar a SQLite. Cuando se llena, el escritor persiste `bounded-queue-overflow`. Un reinicio siempre solicita reconciliación para cubrir también un cierre abrupto antes de persistir un callback.
- `src/Scout.App/FileChangeJournal.cs`: integración mediante el temporizador ya existente. Procesa hasta 512 rutas por tick; evita reprocesar la misma generación en una sesión. Tras reinicio, las pendientes se reproducen idempotentemente.
- Se conserva el journal durable después de `UpdatePathsAsync`: ese método puede omitir errores transitorios de IO/ACL sin devolverlos. Por ello no se considera que terminar su Task pruebe cobertura completa. Solo el barrido existente con `catalog_scan.state='complete'`, cero errores y fecha posterior al inicio puede confirmar el cursor de esa raíz.
- Se captura el snapshot antes del barrido. La confirmación elimina solamente generaciones anteriores o iguales al snapshot. Eventos y gaps nuevos que llegan durante el barrido siguen pendientes. Offline, cancelación e incomplete conservan trabajo y metadatos; no solicitan reset semántico.
- Diagnóstico expone proveedor/fallback, generación, cantidad pendiente y razones de gaps. No afirma usar USN.

## Hooks para el integrador

1. Una vez, antes de `ResetWatchers`: `await InitializeChangeJournalAsync()`.
2. En cada callback Changed/Created/Deleted: `QueueJournalChange(root,path)`; Renamed registra ruta vieja y nueva.
3. Reset/configuración de watcher: `QueueJournalGap(root,"watcher-reset")`, incluso para raíces offline. Error/overflow: `QueueJournalGap(root,"watcher-overflow")`; mantener señal dirty para el reconciliador existente.
4. El cuerpo de `ApplyFileChanges` delega en `await ApplyJournalChangesAsync()`.
5. Antes de `store.IndexAsync`: `var changeScan=await CaptureChangeReconciliationAsync()`; después de éxito: `await CompleteChangeReconciliationAsync(changeScan)`.
6. Incorporar `ChangeJournalReport()` en informe diagnóstico. Al cerrar, `changeJournal.DisposeAsync()` drena la escritura si el ciclo de cierre permite esperar; el gap de arranque cubre una terminación sin drenaje.

## Validación

`dotnet run --project tests/Scout.Changes.Checks -c Release --no-restore`: **19 comprobaciones PASS**.

Prueban duplicados/casefold, persistencia tras reapertura, fence de generaciones para ruta y gap, raíces omitidas/incomplete, confirmación idempotente y cursor durable. Un trigger SQLite provoca un fallo real al confirmar: la transacción revierte también el borrado de eventos. Una cola de capacidad uno sometida a 20 000 callbacks conserva un gap de overflow sin bloquear al productor.

Fixtures de `IndexStore` verifican actualización incremental real, cancelación sin confirmar journal, raíz temporal desconectada sin purga de metadatos, estado offline observable, reconexión y confirmación después del barrido completo. Solo se crean bases y archivos temporales; no se abrieron bases personales.

La primera ejecución dentro del sandbox llegó a 14 PASS y falló al renombrar la carpeta temporal por permisos del entorno. La repetición aprobada fuera del sandbox completó los 19 PASS. Apareció NU1900 por consulta de vulnerabilidades NuGet no disponible; no impidió compilar/ejecutar. La compilación conjunta de la aplicación y validación de los hooks corresponde al integrador.

## Alcance pendiente

No garantiza que cada notificación llegue a disco antes de un corte de proceso: la reconciliación obligatoria de arranque cubre esa ventana. La conservación hasta barrido completo es deliberadamente conservadora y puede mantener pendiente una raíz con un archivo permanentemente inaccesible. No se probó overflow nativo del buffer de Windows ni desconexión física de un volumen; las pruebas ejercitan cola acotada y ausencia real de una raíz de fixture.
