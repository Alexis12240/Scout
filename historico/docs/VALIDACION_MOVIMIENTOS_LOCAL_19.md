# Movimiento de archivos sin regenerar vectores — local-19

18 de octubre de 2026, America/Cancun. Continuación de la sección 1, solo con el agente principal.

**Resultado implementado y comprobado:** al cambiar un archivo de carpeta, conservando su nombre y la entrada exacta al modelo, Scout puede reubicar sus vectores completos sin volver a inferir el documento. La comprobación está conectada a la búsqueda semántica y a la planificación del índice, antes de reconciliar las rutas antiguas. No es una herramienta externa que deba ejecutar el usuario.

## Qué hace

1. El catálogo encuentra una ubicación anterior confirmada como ausente y una nueva disponible, con la misma instancia física Win32 y revisión de metadatos. No adivina entre varias ubicaciones/hard links.
2. Comprueba acceso actual, identidad, revisión, nombre y raíz. Lee el cuerpo vigente del destino dentro de los límites del extractor.
3. Compara perfil, título preparado, todos los textos de fragmentos, ordinales y dimensiones. Rechaza vectores vacíos/no finitos, secuencias incompletas y destinos que ya tengan otro documento semántico.
4. Copia los BLOB de vectores sin conversión ni renormalización, actualiza la ruta/raíz/firma y retira la pertenencia anterior en una transacción. Revalida antes del commit. El cambio invalida el snapshot vectorial anterior.
5. La segunda indexación encuentra el documento vigente y no lo envía al encoder.

La generación del catálogo cambia solo con ubicaciones/revisiones/contenido relevantes, no por actualizar la hora de observación. La comprobación sin cambios se cachea por identidad y generación de ambas bases, perfil, dimensión y política de acceso. Un cambio concurrente o una denegación temporal impide cachear una conclusión definitiva. No se recorre el corpus textual en cada consulta.

## Pruebas

- `Scout.Relocation.Checks`: **31 comprobaciones** con movimientos reales y vectores sintéticos. Incluye cambio de raíz, bytes de vectores idénticos, consulta tras snapshot caliente, reconciliación, idempotencia, nombre distinto, edición con fecha/tamaño conservados, copia independiente, perfil/dimensión, exclusiones, bloqueo temporal, destino existente, corrupción, fragmentos incompletos, cancelación e integridad/FK de todas las bases de prueba.
- Modelo fijado real, NVIDIA: **3 fragmentos iniciales, 3 reubicados y 0 inputs documentales después del movimiento**. Consulta en la raíz nueva recuperó el archivo. Evidencia: `.evaluation/relocation-real-local19/result.json`.
- Ventana WPF productiva oculta con perfil aislado: **16 comprobaciones**. La aplicación indexó un documento con el modelo real; después del movimiento, `FindSemanticHits` lo reubicó y recuperó. `IndexSemantic` posterior reportó un documento ya guardado y **cero fragmentos nuevos**, sin errores. Evidencia: `.evaluation/startup-b9af162918454a9b8373a976ad718d5a/result.json`.
- Migración sobre copia del respaldo de 13:01: conserva filas, cuerpos, alcance del trigger FTS y reapertura idempotente; pasa `integrity_check` y `foreign_key_check`. Se añadieron una tabla de generación, un índice de candidatos y triggers de invalidación de metadatos; no se reconstruyen FTS ni embeddings.
- Regresión focalizada: resultados finales en `.evaluation/relocation-regression-local19/results.json`. No se suman las repeticiones como comprobaciones independientes.

El runner antiguo de migración escribía siempre sobre el informe local-17. Se separó el resultado de esta ejecución en `qa-local-19/migration-copy.json` y se corrigió el runner para escribir junto a su copia nueva. El resumen histórico local-17 conserva los valores documentados y una nota de procedencia sobre esa recuperación; no se presenta como una ejecución nueva sobre el corpus anterior.

El ensayo caliente de 100 comprobaciones sin cambios es de un fixture pequeño y no representa latencia total de búsqueda ni un benchmark de la biblioteca personal.

## Límites que siguen abiertos

- **Cambiar el nombre cambia el título de la entrada legacy.** No se presenta el vector anterior como si hubiera sido calculado con el título nuevo. Hace falta un perfil de contenido independiente del nombre y su aceptación de calidad/migración para garantizar cero inferencias en ese caso.
- Esta transferencia cubre documentos semánticos completos. La reubicación de checkpoints parciales y la reconciliación por identidad de la cola de trabajos quedan pendientes.
- Cruces de volumen, copias y ubicaciones ambiguas no se tratan como la misma instancia. Pueden beneficiarse de la caché exacta existente cuando haya aciertos, pero esta entrega no garantiza reutilización total para ellos.
- Se valida el texto actualmente indexado. No sustituye una auditoría fuerte de cambios de bytes ocultos bajo metadatos manipulados, ni soluciona la identidad de volúmenes clonados.
- La aplicación sigue teniendo otros requisitos abiertos de la sección 1: suspensión S0 independiente, resistencia prolongada, aceptación multimodal, recursos y QA visible bajo carga. Las dos pruebas físicas anteriores fueron S4 y no se repitieron aquí.

## Publicación y datos

La candidata `candidates/local-19` se publica en carpeta nueva, sin abrirla ni instalarla sobre la cotidiana. El manifiesto distingue fuentes modificadas, artefactos y el informe de validación. El diagnóstico muestra la última reubicación de documentos/fragmentos y los candidatos no reutilizados, sin registrar consultas ni contenido.

Las pruebas de este incremento usan fixtures y una copia del respaldo. Durante la comprobación del perfil habitual se encontró `candidates/local-18/Scout.exe` abierto sobre ese perfil. El índice está en uso, hay archivos que difieren del respaldo de 13:01 y no corresponde atribuir esas diferencias al evaluador ni certificar invariancia mientras la aplicación trabaja. `qa-local-19/personal-data-check.json` registra esa limitación; la comparación inicial incompleta se conserva en `personal-data-unchanged.json`, **no como una prueba aprobada**. No se cerró ni se reemplazó la aplicación activa. Esto no retracta ni oculta el incidente anterior del evaluador WPF, documentado en [la validación local-18](VALIDACION_SECCION_1_LOCAL_18.md).

## Reproducción

Desde Scout-dev, con dependencias ya restauradas y los artefactos locales fijados disponibles:

```powershell
dotnet run --project tests/Scout.Relocation.Checks -c Release --no-restore
dotnet run --project tests/Scout.Startup.Checks -c Release --no-restore -- --semantic-relocation
```

Las salidas de pruebas se crean en directorios nuevos bajo `.evaluation`; no se usan bases personales como destino. El cambio de perfil del modelo, ASR o del extractor no forma parte de este incremento.
