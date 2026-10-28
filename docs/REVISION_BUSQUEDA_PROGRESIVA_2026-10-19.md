# Scout: publicación progresiva y vida de caché — 19 de octubre de 2026

Estado: actualización aplicada después de que el usuario salió de Scout. Los 34 archivos coinciden por SHA-256 con la publicación probada. Binario actual: B39AB45CD46F8474. Incluye los cambios de PDF y atajo Windows anteriores. No se modificaron preferencias, índices o modelos ni se instaló otro producto. La mejora de latencia en el corpus personal sigue pendiente de medición.

## Evidencia y alcance

En la primera captura de «un error» aparecen pruebas y documentos de evaluación de Scout mientras el estado indica búsqueda por significado en curso. En la segunda, PDS y Mamdani ocupan las primeras posiciones. Eso confirma el cambio de lista durante la consulta y la mejora cualitativa reportada por el usuario; no confirma precisión global ni permite cronometrar la espera desde imágenes estáticas. Los snapshots de fuentes, informes y fixtures contienen esa misma consulta y participan en el corpus, lo que contamina esta comparación.

No se atribuye una diferencia de velocidad con DigUp a una sola causa: las capturas muestran alrededor de 3.026 archivos indexados allí, mientras Scout tiene un corpus mayor según su diagnóstico anterior. Tampoco se atribuye la latencia observada solo a lo corregido aquí.

## Cambios concretos

1. `ReleaseWorker` ya no elimina el snapshot vectorial al retirar el modelo. Mantiene el presupuesto existente de 384 MiB y la validación por identidad/revisión/perfil/dimensión. El caché se libera después de cinco minutos sin actividad semántica, incluso si ya no queda un proceso de modelo; la descarga por presión de recursos y la invalidación explícita por cambios siguen disponibles. La vida del modelo no se alarga por este cambio.
2. La consulta publica resultados semánticos de texto inmediatamente después de verificar acceso y vigencia, antes de esperar el embedding y el recorrido multimedia. La actualización final conserva la fusión completa anterior. La publicación intermedia comprueba revisión de consulta, cancelación y cierre. Las llamadas internas antiguas mantienen su firma y comportamiento de retorno final.
3. El diagnóstico expone los tiempos de carga, embedding, elegibilidad, movimientos, vigencia, búsqueda y revalidación textual, embedding multimedia y búsqueda multimedia. No guarda consultas, rutas ni extractos.

No se cambian pesos, exclusiones, elegibilidad ni perfiles. No se oculta código por su extensión ni se da por resuelto el predominio de artefactos de evaluación en las primeras listas. Una política de corpus/ranking debe revisarse por separado con consultas representativas, sin promocionar manualmente los dos PDF conocidos como regla general.

## Comprobaciones

25 líneas PASS en una ejecución final del host WPF con perfil aislado. Incluye cuatro comprobaciones nuevas de vida del caché y tres de publicación progresiva, además de las comprobaciones de arranque/cierre existentes. La prueba usa SQLite y archivos reales, vectores controlados y un adaptador sin proceso de modelo. Retiene deliberadamente la etapa de embedding multimedia y comprueba que el archivo semántico ya aparece en la lista real de WPF mientras la consulta sigue pendiente; libera la etapa y comprueba el resultado final y la liberación de admisión. No genera entradas de teclado/ratón, ni certifica visibilidad manual o velocidad sobre el corpus personal.

La primera versión de la publicación intermedia solo modificaba la lista local y no actualizaba la vista. La prueba detectó ese error; se añadió la publicación real y la ejecución final pasó. Se conserva como incidencia de desarrollo, no como validación de una implementación descartada.

La compilación y publicación final terminaron correctamente. El patch pasó `git apply --check` contra la copia previa de fuentes. Los 34 archivos preparados no contienen modelos, índices ni trabajador Python. Las preferencias y bases personales permanecen intactas; no hubo reindexación, inferencia nueva ni segunda instancia de modelo. La misma carpeta de la candidata se actualizó posteriormente, con Scout cerrado y verificación de todos los archivos.

## Pendiente de aceptación

Medir primera consulta y repetición, con diagnóstico por etapa, sobre el corpus del usuario una vez aplicada esta compilación. Comparar tiempo hasta el primer archivo útil y hasta la lista final; no basta con medir el primer resultado de texto o un Dispatcher rápido. Una consulta fría todavía puede pagar carga de modelo y snapshot. El caché puede reconstruirse legítimamente si cambia el índice o su perfil, o no conservarse si supera el presupuesto. Multimedia sigue completándose en segundo plano de la consulta y puede cambiar el orden final.

La precisión global, contaminación por artefactos, consumo energético y latencia real total siguen abiertos. Los resultados previos de 1.112 comprobaciones y sus benchmarks corresponden a sus hashes históricos; no se reasignan a esta publicación.

## Archivos

- `REVISION_BUSQUEDA_PROGRESIVA_2026-10-19.json`: estado preparado/aplicado, hashes y cambios.
- `Scout-busqueda-progresiva.patch`: delta incremental de seis archivos.
- `evidencia-busqueda-progresiva`: log final, resultado WPF y publicación.
