# Identidad y catálogo aditivo, local-17

Actualizaci�n posterior: la segunda ronda de seguridad, documentada en `VALIDACION_SEGURIDAD_LOCAL_17.md`, implementa la invalidaci�n durable de cambios de bytes con mtime/tama�o conservados y un RevisionEpoch independiente. Sustituye la limitaci�n de `content_changed_requires_revision` descrita en el registro inicial de este documento.

Fecha: 18 de octubre de 2026. Fuentes nuevas compiladas con .NET SDK 10.0.402. No se abrieron bases personales ni se modificaron índices, modelos o preferencias del usuario. Los constructores ejecutados apuntaron exclusivamente a fixtures nuevos.

## Resultado integrado

`IndexStore` llama al catálogo en cada observación del watcher y de la reconciliación. No es un prototipo desconectado. Una transacción corta confirma juntos la ubicación/revisión y los metadatos legacy. La migración crea tablas `catalog_*` sin cambiar claves de `files`, FTS o SemanticStore. El backfill sucede archivo por archivo durante el recorrido ordinario, no dentro de una transacción global del constructor.

La identidad Windows usa `FILE_ID_INFO` (serial de volumen y 128 bits) mediante handle con `FILE_READ_ATTRIBUTES`, compartición de lectura/escritura/borrado y sin leer el stream. Se añade fecha de creación como discriminador de nacimiento y se comprueban tamaño/mtime del mismo handle contra la observación. El identificador nativo se guarda como texto hexadecimal, sin pérdida por conversión numérica. Un UUID inscrito con nonce representa el volumen dentro de este catálogo. Si la plataforma/API no entrega identidad, se conserva una instancia por ruta, sin unir archivos distintos.

Rename conserva identidad física y revisión de metadatos incluso cuando el evento de ruta antigua llega primero; conserva un tombstone de la ubicación anterior y publica la nueva ruta en FTS. Hard links mantienen ubicaciones independientes unidas a la misma instancia. Una copia mantiene otra instancia. Un reemplazo atómico cambia la instancia e invalida el cuerpo legacy aunque coincidan fecha y tamaño. Esto corrige la reutilización incorrecta en ese caso.

La ausencia de una raíz marca ubicaciones `offline`, conservando filas legacy. La vuelta restaura disponibilidad mediante observación. Un scan con errores no poda filas; uno cancelado deja el registro `running` y no alcanza la poda final. El siguiente scan completo reconcilia. La eliminación por watcher exige enumerar correctamente el padre y confirmar ausencia; ante dudas se difiere al scan. El proveedor sigue siendo enumeración/watchers ordinarios: no depende de Windows Search ni solicita elevación para el producto.

## Hash fuerte explícito y cobertura de extracción

`IndexStore.VerifyContentAsync(path, securityScope, maxBytes, token)` es una auditoría optativa: no se llama desde la indexación general. Lee SHA-256 completo dentro del presupuesto, con handle Windows que deniega escritura/borrado durante la lectura, y compara identidad/revisión antes/después. Omite placeholders/reparse points y limita lecturas. Persiste contenido por dominio/ámbito/algoritmo/hash/longitud con serialización de campos con longitud. No trunca bytes ni declara hash completo para un archivo mayor que el presupuesto.

El commit exige asociación vigente al mismo archivo/revisión de metadatos. Una auditoría que encuentra bytes diferentes bajo una revisión ya verificada devuelve `content_changed_requires_revision`, sin asociar el hash nuevo a la revisión anterior. El ámbito es un contrato del llamador y no una prueba de autorización. No se han conectado estos hashes a reutilización de embeddings.

En coordinación con el responsable de extracción, `IndexStore` utiliza `ReadDetailed` y `CurrentVersion`, repara HTML/HTM heredados de forma selectiva hasta versión 2 y conserva el cuerpo previo si una reparación queda vacía/falla. Confirma `catalog_extraction` con perfil, cobertura, motivo, offsets UTF-16 y firma de la observación en la misma transacción que el cuerpo. PDF permanece en versión 1. Los demás archivos conservan su contrato previo.

## Comprobaciones ejecutadas

`dotnet run --project tests/Scout.Identity.Checks -c Release --no-restore`: **29 comprobaciones PASS, exit 0**. Fixture final: `.evaluation/ScoutIdentity-23f0b50711b341ff847be36725b6454b`. Incluye FTS, observaciones idempotentes, rename/evento antiguo primero, hard link real Windows, copia independiente, reemplazo misma fecha/tamaño, hash completo, separación por scope, presupuesto, detección de cambios engañosos, offline/reentrada, cancelación antes de poda, reconciliación posterior, migración idempotente, `integrity_check` y `foreign_key_check`.

El sandbox bloqueó inicialmente crear hard links (y mover fixtures en TEMP). La ejecución final aprobada usa fixtures dentro del workspace; no se omitió esa comprobación. NU1900 indica que la consulta de vulnerabilidades NuGet no estuvo disponible; la compilación usó dependencias locales y terminó correctamente. No equivale a una revisión de vulnerabilidades.

## Límites y trabajo siguiente por sección de la guía

| Punto | Estado en esta entrega | Pendiente concreto |
|---|---|---|
| 8.1 catálogo | Integrado en IndexStore y transaccional con legacy | Separación de proceso/IPC y vistas nuevas por generación |
| 8.2 identidad | Rename, links, reemplazo y disponibilidad probados | Inscripción robusta contra clones/reformateos y encarnación frente a IDs reutilizados con creación manipulada; relaciones de padres; directorios sensibles a mayúsculas |
| 8.2 contenido/revisiones | Revisión explícita de metadatos; hash completo optativo | Nueva revisión y actualización de firma semántica al detectar cambios con mismo mtime/tamaño; auditoría periódica con presupuesto |
| 8.3/F5 eventos | Fallback ordinario con poda conservadora y scan persistido | USN/MFT, cursor transaccional, journal gaps, pruebas reales no NTFS/red y ACL denegadas |
| 9.1/F3 hashes | SHA-256 completo por scope con presupuesto y rechazo de asociación incompatible | Colisión/corrupción simuladas y dedupe de artefactos por input/perfil/claim durable |
| 9.2 segmentos | Sin cambio al segmentador | Contrato nuevo y evaluación de cortes estables |
| 9.3 invalidación | Reemplazo físico invalida cuerpo; reparación selectiva HTML | Grafo completo de dependencias/extractor/perfil/generación |

No se promete cero extracción ni cero inferencias después de rename: el recorrido legacy sigue indexando cuerpos por ruta y preparando inputs con título. El catálogo conserva identidad, pero la reutilización costosa requiere conectar contratos de contenido independientes de nombre bajo otro perfil. No se ha declarado implementado F6.

Los seriales y fechas de creación no ofrecen identidad eterna frente a clones o manipulación adversa. El fallback por ruta no demuestra reemplazo de mismo tamaño/fecha. La auditoría fuerte detecta una discrepancia contra un hash previamente registrado, pero aún exige que el llamador trate `content_changed_requires_revision`; no activa una corrección semántica automática. ACL al consultar/abrir, retención/GC de tombstones, borrado de derivados y autorización por scope requieren trabajo específico. Las tablas de cobertura conservan estados históricos hasta que se actualice la ruta; consumidores deben comprobar la firma y disponibilidad antes de mostrarlos como vigentes.

## Retorno

No se promovió ni instaló candidata. Volver a las fuentes anteriores conserva lectura legacy de la base aditiva; este cambio no borra tablas previas. Antes de desplegar a bases personales el orquestador debe ejecutar respaldo SQLite consistente y restauración en otra ruta conforme al procedimiento del proyecto, además de la validación global. Las fixtures se conservan para inspección; no se realizaron borrados recursivos.
