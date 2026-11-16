# PDF largos: texto, semántica y cobertura reanudable

Continuación de la sección 1 de la arquitectura. Trabajo del agente principal, sin delegación. La instalación operativa sigue siendo `app/Scout.exe`.

## Cambio

El texto completo se guarda por página en `index.sqlite.pdf-pages.sqlite`, junto al índice habitual. Un proceso aislado extrae lotes de hasta 20 páginas y un millón de caracteres por lote; cada confirmación conserva su checkpoint. Esta lectura no requiere cargar el modelo. La búsqueda de contenido consulta también ese índice y devuelve el número de página.

El recorrido nativo llama.cpp procesa hasta cuatro páginas PDF por turno, con una unidad visual y los fragmentos semánticos del texto de cada página. Guarda la página antes de avanzar, continúa en otra pasada y rota los documentos con un cursor persistente. Una cobertura parcial deja de considerarse terminada. Las unidades antiguas siguen disponibles y sus vectores se reutilizan cuando coinciden la revisión, el perfil y el contenido. La caché por fragmento evita repetir inferencias de una página interrumpida antes de su confirmación.

El panel informa las páginas registradas y los documentos pendientes. El porcentaje del texto tradicional no representa por sí solo la cobertura completa del PDF: los nuevos contadores por página son independientes. Los totales se descubren progresivamente; no incluyen de antemano todos los PDF aún sin abrir.

Una coincidencia con página conocida prevalece sobre la posición recordada de la vista previa. El salto se ajusta después de que el panel virtualizado estabilice su diseño. «Ir a coincidencia» permite volver a esa página sin exigir cajas de resaltado de glifos.

Los archivos originales se abren para lectura. Un cambio de revisión invalida la cobertura anterior; una confirmación fallida revierte el lote completo. Las exclusiones explícitas eliminan también los vínculos de texto y checkpoints por página. La búsqueda vuelve a comprobar revisión, ámbito y acceso.

## Pruebas ejecutadas

| Prueba | Resultado y alcance |
|---|---|
| PDF Page Content | 20 comprobaciones: PDF generado de 620 páginas, 945.848 caracteres; coincidencia recuperada en página 619 mediante `IndexStore.SearchContent`; reapertura y continuación, rollback antes/al confirmar, orden, cambio de revisión, reutilización de vectores antiguos, exclusiones. Original idéntico por SHA-256. |
| WPF con llama.cpp real | 10 comprobaciones; PDF de 61 páginas, turnos de cuatro páginas hasta el final, 122 unidades visuales/textuales, consulta semántica con evidencia en página 61 y siguiente pasada con cero embeddings nuevos. Extracción de texto inicial sin proceso de modelo. `.evaluation/pdf-pages-current/20261019031826/result.json`. |
| Vista previa WPF | 7 comprobaciones: 61 páginas, prevalencia sobre posición guardada en página 2, contenedor final realmente visible después del diseño, etiqueta, botón de coincidencia y navegación de ida/vuelta. `.evaluation/pdf-pages-current/preview/result.json`. |
| Computer Use | Página 61/61 y texto `marcadorfinalzafiro observatorio del desierto` visibles. La primera revisión detectó deriva hacia páginas próximas; se corrigió antes de publicar. Evidencia accesible en `.evaluation/pdf-pages-current/computer-use-preview.json`. |
| Documento real grande | `PJKbook.pdf`, 53.275.121 bytes y 3.118 páginas. El worker extrajo las páginas 3.116–3.118 (2.199, 2.167 y 1.443 caracteres). SHA-256 antes/después idéntico. Es una prueba de lectura de páginas finales, **no** de indexación íntegra ni semántica de todo ese libro. `.evaluation/pdf-pages-current/real-source/result.json`. |
| Regresiones | Pipeline WPF automático con motor real: 25; Jobs: 37; Index: 34; PDF Content anterior: 6; Retention: 2 escenarios. El pipeline verifica solapamiento con barrido, parada, ausencia del modelo, continuación, idempotencia, archivos vacíos y aislamiento de un medio corrupto. `.evaluation/pipeline-current/20261019032251/result.json`. |

## Límites que permanecen

- El nuevo lector acepta PDF de hasta 2 GiB. El proceso de lectura conserva presupuestos de 768 MiB, 20 % de CPU y 90 segundos por invocación; la tarea puede continuar en lotes posteriores.
- Una sola página con más de cuatro millones de caracteres genera un pendiente explícito. No se declara completa ni se trunca silenciosamente.
- El extractor tradicional mantiene sus cuotas de 25 MiB, 500 páginas y 500.000 caracteres para su representación antigua. Esas cuotas ya no cortan el nuevo recorrido por páginas. No se reconstruye todo el documento en una cadena gigante ni se borran sus vectores tradicionales.
- La vista previa mantiene un máximo de 20.000 páginas; esa cantidad no se ha probado como carga completa.
- El OCR selectivo de páginas escaneadas o mixtas sigue pendiente. Guardar una página sin texto nativo no significa reconocer su texto mediante OCR.
- La continuación integral de audio/video, la aceptación general de relevancia y el trabajo restante de respuesta/optimización no quedan cerrados por estas pruebas. Tampoco se reabre aquí la aceptación física de apagado/persistencia reservada por el usuario.

## Reproducción

Desde Scout-dev:

```powershell
dotnet run --project tests/Scout.Pdf.Content.Checks -c Release --no-restore -- --pages
dotnet run --project tests/Scout.Startup.Checks -c Release --no-restore -- --pdf-pages C:/Work/active/Scout/Scout-dev/.evaluation
dotnet run --project tests/Scout.Startup.Checks -c Release --no-build -- --pipeline C:/Work/active/Scout/Scout-dev/.evaluation C:/Work/active/Scout/Scout-dev/.evaluation/multimodal-current/fixtures
```

Ejecutar las compilaciones secuencialmente: los proyectos comparten salidas de Scout.Core. Los perfiles WPF de prueba se configuran antes de construir Application y no usan el perfil habitual.
