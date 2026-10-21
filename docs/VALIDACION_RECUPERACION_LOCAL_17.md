# Recuperación semántica: metadatos y admisión en local-17

Fecha: 2026-10-18. Cambios incorporados al código, pendientes de la publicación final del coordinador.

## Problema y cambio

`Documents()` recorría `length(body)` y `length(trim(body))` en cada consulta. La copia real tiene 39 653 archivos y 760 973 152 caracteres extraídos. El coste de decidir elegibilidad incluía lectura repetida de cuerpos y `IsCurrent` por candidato, con varias conexiones SQLite y aperturas nativas por archivo.

Se añaden `files.body_chars` y `files.body_has_text`. Una migración transaccional calcula sus valores una vez. Triggers `AFTER INSERT` y `AFTER UPDATE OF body` mantienen exactamente la semántica SQLite anterior, incluso espacios, Unicode y NUL; también cubren escritores SQL externos. La migración verifica antes que `files_au` esté limitado a `UPDATE OF name,path,body`. Actualizar estos metadatos no reescribe FTS. Un índice parcial cubre todas las columnas requeridas por `Documents()` y evita recorrer las páginas que contienen cuerpos.

`IndexStore.CreateSemanticEligibility(token)` devuelve un `SemanticEligibilitySnapshot`: metadatos y atributos de identidad se cargan con una sola consulta SQL. `CanAdmit(path)` abre un permiso de lectura actual, comprueba raíces, exclusiones, ancestros reparse/cloud y ruta final, y lee identidad, tamaño y fecha del mismo handle. No abre SQLite por candidato. No es un caché global de autorización ni usa TTL. No almacena cuerpos ni vectores adicionales.

`FindSemanticHits` utiliza este snapshot antes de admitir candidatos en top-k. Después mantiene `store.IsCurrent` en cada resultado final para detectar cambios posteriores de cuerpo, versión, época o configuración. La apertura del resultado sigue su revalidación habitual. El mundo de archivos puede cambiar entre comprobaciones; un snapshot de catálogo no promete una transacción sobre el sistema de archivos.

## Verificación

`dotnet run --project tests/Scout.Metadata.Checks -c Release --no-restore`: **19 comprobaciones correctas**. Incluyen inserción, SQL externo, rollback, semántica de espacio/tab/NUL/Unicode, integridad FTS, ausencia de actualización FTS al modificar metadatos, versiones/épocas/títulos legados, apertura idempotente, estado pendiente, permiso denegado, reemplazo de identidad nativa con igual tamaño y fecha, modificación y borrado. `Scout.Security.Checks`: **25 comprobaciones correctas** con el nuevo Core; incluye junctions, exclusión, ámbito, archivo inaccesible, revisión fuerte y estado offline.

El runner emitió NU1900 por no poder consultar auditoría de vulnerabilidades NuGet en el entorno; las ejecuciones terminaron con código 0.

## Medición sobre corpus real copiado

Comando: `dotnet run --project tests/Scout.Metadata.Checks -c Release --no-restore -- --benchmark-copy .evaluation/quality-local17-host/index.sqlite`.

Fuente únicamente leída; se creó otra copia de 1 991 655 424 bytes. No se reextrajo contenido, no se ejecutó inferencia y no se modificaron vectores ni el perfil. Evidencia: `.evaluation/metadata-f74eb9175c53498cad1b69fbd308d37e/metadata-benchmark.json`.

| Etapa | Pasada 1 | Pasada 2 | Pasada 3 |
|---|---:|---:|---:|
| SELECT legado con length/trim | 1867 ms | 1751 ms | 1615 ms |
| Documents con índice de metadatos | 53 ms | 32 ms | 47 ms |
| Snapshot completo, identidad incluida | 95 ms | 65 ms | 60 ms |

Ambas consultas de documentos representan 19 144 documentos con texto; no se recortó el catálogo. La mediana de la enumeración baja de 1751 a 47 ms, aproximadamente 37 veces en esta ejecución. La primera migración del corpus requiere unos **12,2 segundos** en esta copia y toca metadatos una vez; el original de producción todavía no ha sido migrado por esta prueba.

Estos tiempos son micro-mediciones locales de enumeración y construcción de snapshot. No miden inferencia, escaneo vectorial, admisión de todo el corpus, UI ni latencia total. La repetición integral de `Scout.Quality.Checks` corresponde al coordinador. No se añadió ANN, cuantización, truncado ni una mayor reserva de RAM.
