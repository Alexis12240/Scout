# Seguridad local y revisiones, local-17

18 de octubre de 2026. Implementación single-user local en `ContentAccessPolicy.cs` e `IndexStore.cs`. Sin documentos personales, descargas, cambios de modelos ni apertura de bases productivas. La suite crea fixtures en `.evaluation`.

## Política e integración

`ContentAccessPolicy(roots, exclusions).Check(path)` devuelve `Allowed` y un código; `IsAllowed(path)` ofrece predicado. Normaliza rutas y verifica separadores para rechazar prefijos hermanos y escapes `..`. Recorre todos los componentes, incluyendo una raíz seleccionada que sea junction, rechaza reparse points y atributos offline/recall. En Windows solicita permiso ordinario `FILE_READ_DATA` con `OPEN_NO_RECALL|OPEN_REPARSE_POINT`, sin leer bytes, y comprueba la ruta final del handle para detectar redirecciones. La denegación o falta de resolución falla cerrada. No eleva Scout ni modifica ACL.

`IndexStore.ConfigureAccess(roots, exclusions)` aplica configuración actual. `CanAccessPath(path)` comprueba que exista una fila catalogada y revalida la política; el host utiliza este predicado antes del TopK semántico y antes de ejecutar/mostrar documentos. El índice también aplica exclusiones históricas de carpetas generadas/archivos sensibles. `Search`, `SearchNames`, `SearchContent` y extensión usan `scout_access` dentro del WHERE, **antes de LIMIT**, para que 100 candidatos excluidos no consuman el presupuesto y oculten un resultado autorizado.

`DocumentBody`, `DocumentBodySnapshot` e `IsCurrent` revalidan acceso y contrastan fecha/tamaño/identidad nativa actual con la observación indexada. La extracción valida acceso antes de leer y antes de confirmar. El hash optativo exige el mismo permiso antes de cualquier lectura: poseer el hash o elegir un `securityScope` nunca concede acceso.

`Documents()` conserva el inventario legacy, incluyendo elementos temporalmente offline, para que sincronizar no elimine trabajo semántico por una desconexión. Sus consumidores deben usar `IsCurrent`/`CanAccessPath` para elegibilidad y `DocumentBodySnapshot` para leer contenido vigente. El orquestador integra estos puntos en App; este agente no modificó App.

## Invalidación durable cuando los metadatos engañan

Si una auditoría fuerte detecta bytes diferentes bajo el mismo mtime/tamaño de una revisión verificada, una transacción archiva el texto anterior en `catalog_body_history`, crea una revisión nueva, cambia las ubicaciones vinculadas, elimina cobertura obsoleta, vacía el cuerpo searchable y aumenta `files.content_epoch`. Confirma el hash nuevo en la revisión nueva. Un reemplazo físico detectado también incrementa el epoch incluso si coincide mtime/tamaño.

`IndexedDocument.RevisionEpoch` es un campo opcional independiente del número del extractor; root lo añadió al contrato y a la firma de SemanticStore únicamente cuando es distinto de cero. Evita colisiones con versiones multimedia grandes y conserva firmas legacy cuando no hubo invalidación. Tras reextraer, la revisión antigua sigue obsoleta. No se actualizan pesos, perfiles ni vectores para fingir equivalencia.

## Exclusiones y limpieza lógica

`RemoveExcludedDerivativesAsync(token)` devuelve rutas retiradas para que el host quite vínculos semánticos y trabajos asociados. Solo actúa por configuración explícita (exclusiones, raíces retiradas o política sensible), elimina filas legacy/FTS, cobertura y copias de texto histórico de esas rutas, y marca ubicaciones `excluded`. La falta de acceso, desconexión o ausencia temporal **no** autorizan GC. No toca originales ni modelos. Los hashes y tombstones históricos aún se retienen; no se declara borrado físico de SQLite/WAL/SSD ni limpieza completa de todos los almacenes del producto.

## Comprobaciones ejecutadas

`dotnet run --project tests/Scout.Security.Checks -c Release --no-restore`: **25 comprobaciones PASS, exit 0**, fixture `.evaluation/ScoutSecurity-7a191c9a8a1a4784a0e5d0edf1a36c9a`. Comprueba lectura ordinaria, hermanos por prefijo, `..`, exclusión, handle temporalmente no disponible, junction real de ancestro y de raíz, hash autorizado, edición mismo tamaño/mtime, revisión/firma antigua inválida antes y después de reextraer, historia conservada, filtro anterior al TopK con más de 100 candidatos excluidos, hash sin bypass, limpieza lógica, offline sin purga y reentrada.

También se recompilaron y repitieron Identity **29/29** (fixture `.evaluation/ScoutIdentity-190b98552bfd44b3a9812af04a16d92a`) y Extraction **27/27**, exit 0. La ejecución de junction/hard links requiere aprobación del entorno sandbox y se realizó sobre fixtures. Dependencias de la suite nueva restauradas desde el caché local con NuGetAudit=false; no hay resultado de auditoría de vulnerabilidades. El registro Identity conserva un warning NU1900 anterior.

## Límites pendientes y alcance de las garantías

- No se probó revocación ACL real mediante modificación de permisos: el fixture usa compartición denegada y verifica fallo del handle. No se probó un proveedor cloud real ni hidratación observada: se verificó el código que rechaza sus atributos. Deben añadirse pruebas de integración ACL/cloud/no NTFS/red.
- Es una revalidación local en fronteras; un cambio adverso entre comprobar y reabrir el archivo por un parser, o después de devolver resultados, sigue siendo una carrera. El contrato definitivo requiere pasar el mismo handle/copia inmutable al worker y vincular acceso a su resultado. No se promete aislamiento de principal múltiple ni sandbox completo de parsers.
- El ámbito de caché es explícito y debe fijarlo el host single-user. La cadena de ámbito no es un sistema de autorización. Persistencia de hashes, derivados multimedia, claims y backups requiere política de retención coordinada por almacén.
- El filtro por handle agrega I/O por candidato: medir p95 con corpus real antes de promoción. No se bajó cobertura ni se añadió caché de permisos con revocación tardía para ocultar ese coste.
- Las modificaciones silenciosas de bytes antes de existir un hash previo siguen requiriendo auditoría fuerte; mtime/tamaño por sí solos no pueden detectarlas. La API no inicia lectura global ni promete detección instantánea.
- La migración es aditiva. Antes de promover la candidata se requieren respaldo SQLite consistente y restauración en ruta separada. No se ejecutó promoción desde este bloque.

## Coordinación multimedia

Se añadió `catalog_extraction.media_json` y persistencia de evidencia de medios. El planificador compara versiones por desigualdad, no por incremento monotónico. Un PDF digital vigente con texto y perfil geométrico/legacy conserva versión 1 al activar OCR; PDF vacío/OCR se planifica con el perfil multimedia activo. El commit usa `extraction.BodyVersion`, evitando invalidar todos los PDF digitales por una opción OCR. Las pruebas multimedia corresponden a su responsable.
