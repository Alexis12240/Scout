# Validación selectiva PDF local-17

Alcance: `Reporte_Practica_01_Mamdani.pdf` y `2da versión PDS II Unidad 1.pdf`, exclusivamente sobre copias nuevas de evaluación. El runner no escribe en los PDF originales, el respaldo ni el índice personal. No representa una validación de relevancia global.

## Diagnóstico confirmado

En ambos PDF el índice léxico es vigente: `body_stamp=stamp`, versión de extracción 1, versión esperada 1 y época 0. La firma semántica conserva sello temporal, tamaño y perfil correctos, pero procede del formato anterior sin `:extract:1`; por eso `CurrentPaths` los excluye. No es una incompatibilidad del modelo.

El snapshot semántico anterior contiene 14 fragmentos de Mamdani y 25 de PDS. El texto vigente del índice permite preparar la reparación sin volver a abrir el contenido de los PDF originales. Solo se permite extraer un PDF si su texto de índice no es vigente; si falta acceso o cambia el documento se detiene la operación.

## Herramienta y conservación

`tests/Scout.Pdf.Refresh.Checks` utiliza `SqliteConnection.BackupDatabase` con origen de solo lectura para incorporar de manera coherente cualquier WAL. Nunca reconstruye ni reconcilia el corpus. Los parámetros de origen y salida deben estar dentro de `.evaluation`, sin enlaces de directorio, y la salida debe ser nueva. El guard impide ejecutar mientras exista Scout o llama-server; solo el proceso nativo propio se dispone al finalizar.

La reparación utiliza el perfil, modelo Q8 y runtime ya fijados. Reutiliza checkpoints vigentes y vectores de entradas exactamente iguales (título y fragmento), consulta la caché de entrada con `SemanticBatchEncoder`, infiere únicamente lo faltante y guarda checkpoints. `SemanticStore.Put` escribe la firma vigente mediante el contrato existente; no se fuerza manualmente la elegibilidad de firmas antiguas.

Se comparan SHA256 de los archivos del origen antes y después, y huellas lógicas ordenadas de filas ajenas a los dos PDF en `files`, `semantic_documents`, `semantic_chunks` y `semantic_pending`. Los informes contienen exclusivamente nombres conocidos, contadores, banderas, hashes y posiciones; excluyen rutas personales, fragmentos y valores de credenciales. La medición posterior usa exactamente dos embeddings de consulta y la admisión vigente de Core.

El diagnóstico terminó sin inferencias, con archivos de origen intactos y conservación de 39 651 filas léxicas, 19 092 documentos semánticos, 295 737 fragmentos y cero checkpoints ajenos a ambos PDF. El reporte se encuentra en `.evaluation/pdf-selective-diagnosis-local17/pdf-selective-report.json`.

## Resultado de la reparación medida

La ejecución real con guard del host terminó correctamente en `.evaluation/pdf-selective-repair-local17-host/pdf-selective-report.json`. Ambos PDF quedaron vigentes para la elegibilidad semántica. El texto vigente produce 16 fragmentos para Mamdani y 30 para PDS, frente a los 14 y 25 históricos: ninguna entrada completa coincide exactamente con las anteriores, por lo que se infirieron 46 entradas documentales. Se usó el modelo Q8 existente sin cambiar su perfil; no se reabrió el contenido de ninguno de los PDF originales.

Para la consulta `un error`, después de la reparación y con la recuperación de frases actual:

| Documento | Posición léxica | Posición semántica | Posición fusionada |
|---|---:|---:|---:|
| Reporte_Practica_01_Mamdani.pdf | 34 | 45 | 1 |
| 2da versión PDS II Unidad 1.pdf | 36 | Fuera de los primeros 100 | 36 |

Se calcularon exactamente dos embeddings de consulta. La segunda consulta, sobre una credencial, no tiene una etiqueta de relevancia validada; no se registraron sus resultados ni valores y ninguno de estos dos PDF apareció entre sus candidatos. La latencia total observada fue 20 875 ms para la primera y 5 496 ms para la segunda, incluyendo recuperación y fusión. Son dos mediciones puntuales; no miden interacción de interfaz ni percentiles, ni permiten atribuir toda la diferencia a una caché.

Las cuatro huellas lógicas y los conteos ajenos a los dos PDF coinciden antes y después. Todos los archivos de origen conservan sus SHA256 y el proceso nativo propio terminó. La copia reparada permanece aislada: no se ha desplegado al perfil personal. El resultado de PDS muestra que vigencia semántica y relevancia entre los primeros 100 son propiedades distintas; no se declara resuelta la calidad global de Q8.

## Reproducción

Desde Scout-dev, con las aplicaciones indicadas cerradas y el respaldo fijo local disponible:

```powershell
dotnet run --project tests/Scout.Pdf.Refresh.Checks -c Release -- --diagnose .evaluation/quality-local17-host .evaluation/pdf-diagnosis-nueva
dotnet run --project tests/Scout.Pdf.Refresh.Checks -c Release -- --repair .evaluation/quality-local17-host .evaluation/pdf-repair-nueva
```

El archivo `settings.json` se lee del respaldo `../backups/2026-10-18_113536`; no se copia a informes ni se modifica. Una ejecución fuera del aislamiento del host resulta necesaria para que el guard vea los procesos reales.
