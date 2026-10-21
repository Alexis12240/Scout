# Recuperación lexical y frases: local-17

Fecha: 18 de octubre de 2026, America/Cancun.

La evaluación previa reprodujo un fallo concreto: `Reporte_Practica_01_Mamdani.pdf` no entraba entre los 100 candidatos de texto para «un error». El canal eliminaba el artículo y recuperaba solo `error`. Además, una función SQLite de acceso recorría el filesystem para todos los resultados antes de ordenar. Generar extractos en esa consulta también hacía trabajo para documentos que nunca se mostraban.

## Cambio implementado

`SearchContent` busca primero la frase completa mediante FTS5, incluyendo artículos. Después completa hasta 100 resultados elegibles con la consulta de términos existente. Conserva BM25 dentro de cada fase. `Hit.PhraseMatch` procede del MATCH de frase; no se deduce de nombres, de rutas ni de extractos. La fusión para consultas naturales prioriza esa evidencia completa antes de aplicar RRF. No cambia los pesos RRF, no penaliza categorías de rutas y mantiene elegible el código del usuario. Una consulta de más de 16 tokens usa el canal de términos acotado existente y nunca declara una frase truncada como completa.

Las consultas de contenido y nombres devuelven un stream ordenado sin LIMIT previo a ACL. C# comprueba acceso, raíces y exclusiones de cada candidato competitivo hasta completar su presupuesto; un candidato rechazado no consume cupo. Así se mantienen los controles de acceso sin llamar a una función de filesystem para cada fila antes de ordenar. Los extractos FTS se calculan por rowid exclusivamente después de admitir el candidato. Todo SQL sigue parametrizado. Se conserva `body_stamp=stamp`; estas modificaciones no reindexan ni cambian metadatos del cuerpo.

## Evidencia reproducible

`tests/Scout.Hybrid.Checks --lexical-only` copia únicamente el índice de `.evaluation/quality-local17-host`, verifica SHA-256 antes de usar la copia y confirma al final que índice fuente y configuración respaldada conservan sus huellas. Rechaza WAL pendiente y rutas fuera de los directorios de evaluación/backup. Solo construye `IndexStore` sobre la copia nueva. No inicia modelos, no produce embeddings ni modifica documentos originales. El reporte contiene tiempos, cantidades y posiciones de los dos nombres conocidos; no guarda rutas arbitrarias, extractos ni contraseñas.

Comando desde `Scout-dev`:

```powershell
dotnet run --project tests/Scout.Hybrid.Checks -c Release --no-restore -- --lexical-only C:/Work/active/Scout/Scout-dev/.evaluation/quality-local17-host/index.sqlite C:/Work/active/Scout/backups/2026-10-18_113536/settings.json C:/Work/active/Scout/Scout-dev/.evaluation/relevance-local17-snippets
```

El directorio de salida debe ser nuevo para repetirlo. Resultado final: código 0; `completed=true`, `source_and_settings_unchanged=true`, cero embeddings. Reporte local ignorado: `.evaluation/relevance-local17-snippets/lexical-report.json`.

| Consulta | Texto, primera pasada | Texto, repetición | Candidatos texto | Con frase completa |
|---|---:|---:|---:|---:|
| un error | 1.430 ms | 1.394 ms | 100 | 37 |
| contraseña de ignis | 48 ms | 49 ms | 10 | 1 |

Para «un error», Mamdani aparece en posición lexical **34** y `2da versión PDS II Unidad 1.pdf` en **36**, ambas con frase completa, en las dos pasadas. La fusión de nombres y texto, sin semántica en este runner, conserva esas posiciones. Esto demuestra recuperación de ambos candidatos; todavía no demuestra que aparezcan al principio ni mide la fusión completa o la experiencia de interfaz. El nombre correcto del segundo PDF se usa literalmente; no se reutiliza la medición del alias incorrecto anterior.

Como referencia histórica, la etapa de texto previa tardó 73,663 s en su primera pasada y 2,573 s en repetición. La repetición actual mide 1,394 s, aproximadamente un 46 % menos, pero no es una comparación controlada del estado de caché ni una estimación estadística. No se atribuye la antigua primera pasada exclusivamente a ACL. Una primera implementación con frase y ACL en stream, pero extractos antes de ordenar, dio 3,273 s en repetición; mover los extractos después de la admisión redujo esa medición a 1,394 s. Las cargas concurrentes y cachés pueden afectar ambos resultados.

La consulta de credenciales no tiene etiquetas de relevancia inventadas y no se inspeccionaron sus valores sensibles. Sus tiempos no demuestran corrección de una respuesta. Mamdani sigue requiriendo diagnóstico de su ausencia del conjunto semántico vigente y la futura fusión completa debe validarse por separado. Los cuerpos HTML antiguos tampoco se reparan automáticamente al buscar.

## Comprobaciones

La batería Hybrid verifica conservación de RRF, frase completa, SQL parametrizado, Unicode, código propio, cancelación y acceso con más de 100 resultados inaccesibles antes del candidato elegible. Los fixtures crean archivos reales bajo su carpeta temporal para que la política de acceso se ejecute de verdad. La batería Extraction conserva **27/27** comprobaciones de texto visible HTML y evidencia PDF, con código 0. Estas comprobaciones sintéticas no sustituyen la evaluación real ni acreditan calidad general del corpus.
