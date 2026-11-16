# Scout: atasco al cargar vectores — 19 de octubre de 2026

Estado: corrección aplicada a la misma candidata Scout-Backend; 34 archivos verificados. Scout.dll 40980BD1B079E614. La validación de consulta completa con el modelo real sigue pendiente.

## Síntoma y diagnóstico real

El usuario midió más de 30 segundos hasta obtener archivos comparables a los esperados. Su diagnóstico B39AB45CD46F8474 identifica 27.671 ms en `text_search`, 2.753 ms de preparación del motor, 42 ms en embedding y 3.220 ms en búsqueda multimedia. La captura de tiempos de sesión muestra una consulta completada con 36.369,5 ms en la vía interactiva. Los cambios previos de publicación progresiva/caché no resolvieron esta primera carga.

Una herramienta nueva, sin iniciar un modelo, abrió el índice personal y sus vectores mediante SQLite ReadOnly. Usó un vector unitario fijo: sirve para perfilar lectura/cálculo/filtros, no para evaluar relevancia de «un error». No se registran rutas, títulos, extractos o vectores de documentos.

| Ensayo | Primera recuperación vectorial | Repetición con snapshot RAM | Preparación de elegibilidad primera |
|---|---:|---:|---:|
| Implementación previa instrumentada | 25.131 s | 0.164 s | 1.368 s |
| Compilación final preparada | 8.009 s | 0.224 s | 0.769 s |

Antes, de los 25,131 s de recuperación, 24,353 s correspondieron a construir el snapshot; comparación vectorial 0,309 s y acceso 0,434 s. El problema dominante estaba en leer/cargar, no en calcular similitudes o generar embeddings.

Los ensayos intermedios están conservados: cambiar solo la lectura de BLOB dejó 21,917 s; forzar el orden de un join SQL dejó 17,067 s. Eliminar el join por fragmento y el recuento de payloads dio 4,206 s en una pasada; otra variante midió 6,405 s. La compilación final midió 8,009 s. Se reporta la última con su hash y no se selecciona la más rápida como garantía. Hay lectores/escritores y carga de fondo; cada proceso empieza sin snapshot propio, pero no se vació la caché de archivos de Windows ni se afirma una comparación controlada de disco frío. El corpus elegible pasó de 20.614 a 20,620 documentos durante estas mediciones.

## Corrección

- El recuento previo usa el índice existente de rutas, sin leer la longitud de cada BLOB. Es una reserva superior de memoria; filas de longitud incorrecta se descartan al cargar y las posiciones no utilizadas no se puntúan como vectores cero.
- El recorrido de vectores resuelve pertenencia al perfil con los metadatos ya en memoria, evitando buscar el documento en SQLite por cada fragmento. La primera consulta de rutas usa coincidencia ordinal rápida; el mapa alternativo reproduce NOCASE ASCII de SQLite para alias. Las variantes Unicode de otros perfiles no se mezclan.
- Se lee cada BLOB directamente una vez. En [Microsoft.Data.Sqlite 10.0.13](https://github.com/dotnet/efcore/blob/v10.0.13/src/Microsoft.Data.Sqlite.Core/SqliteDataRecord.cs), `GetBytes` pasa por `GetStream`; con nuestra proyección de clave compuesta podía repetir consultas de metadatos/clave por fila. Este coste existía, pero corregirlo por sí solo no eliminó el atasco principal.
- Se mantienen dot product/SIMD, top-k exacto, comprobaciones de acceso y vigencia, perfiles y firmas. No hay cambio de pesos, modelos, dimensiones o textos. No se genera ningún embedding ni se reindexa.
- Se conservan el presupuesto de snapshot de 384 MiB y la liberación por inactividad/presión de recursos. Si las filas inválidas incrementan la reserva por encima del presupuesto, se usa el fallback sin snapshot; no se supera el límite para forzar rendimiento.
- El diagnóstico añade tiempos de construcción, puntuación, ordenación, acceso y extractos, con desglose del recuento y lectura del snapshot. No incluye consultas ni rutas.

## Validación y límites

47 comprobaciones de recuperación, incluidas las anteriores de oracle escalar, cache/stream, ACL y cancelación. Las nuevas verifican perfiles con variantes Unicode, alias ASCII, vectores malformados y ausencia de resultados falsos por ranuras reservadas. Otras 25 comprobaciones del host WPF validaron vida del caché, publicación textual antes de multimedia y arranque/cierre; usan adaptador controlado y se ejecutaron antes del ajuste final de la ruta rápida de diccionario, cubierto después por las 47 de recuperación. No se presentan como una medición del modelo real o de interacción humana.

La medición final corresponde al Core publicado: `6AEA702A519939F78DFFA78F5248AD049F81CBD6BE4697DCAC0F5FFB918FADD6`. El proceso de sondeo alcanzó aproximadamente 399.2 MiB de working set máximo; no equivale a RAM de Scout con interfaz y modelo. Compilación y publicación correctas, patch comprobado contra el snapshot previo. La consulta de metadatos de vulnerabilidad de NuGet no estuvo disponible (NU1900); no se declara auditoría completa de dependencias.

Los datos personales se abrieron en modo de solo lectura. Scout permaneció abierto y pudo realizar sus propias escrituras; por ello no se afirma inmutabilidad global del archivo ni consistencia entre consultas sucesivas. Cada búsqueda mantiene su transacción SQLite y vuelve a validar acceso. No se duplicaron índices ni pesos ni se creó instalador.

**Pendiente:** tiempo hasta el primer PDF útil y tiempo final en la interfaz, con modelo real y después de aplicar este binario. La primera consulta todavía paga carga de motor, elegibilidad, construcción del snapshot y otros canales. El sondeo de 8 s no es una promesa de 8 s de tiempo total, y la repetición de 0,224 s tampoco mide toda la aplicación. La contaminación por archivos de evaluación, relevancia general y costes multimedia siguen abiertos.

## Evidencia

- `REVISION_LATENCIA_VECTORIAL_2026-10-19.json`: sesión reportada, mediciones, hashes y estado preparado/aplicado.
- `Scout-correccion-latencia-vectorial.patch`: delta de seis archivos.
- `evidencia-latencia-vectorial`: mediciones conservadas, pruebas y publicación.

El sondeo se reproduce desde Scout-dev mediante `dotnet run --project tests/Scout.Retrieval.Checks -c Release --no-restore -- --probe-live <directorio-local-Scout> <reporte-nuevo.json>`. Usa datos personales de lectura y debe ejecutarse explícitamente; no forma parte de la batería ordinaria de fixtures.

## Sondeo textual preparado, sin ejecutar

El host `--latency-readonly` está compilado sin errores, pero su perfil aislado no carga la base multimedia personal: únicamente cubriría la rama textual con modelo real y no debe presentarse como ensayo completo. No se ejecutó. Requiere Scout y llama-server cerrados; utiliza el modelo real y los índices personales en modo SQLite de solo lectura, con preferencias/estado de ventana en un perfil de host aislado. Solo consulta «un error» dos veces y registra posiciones de los dos PDF conocidos, primer PDF entre los diez primeros, etapas y tiempo final. La carga inicial del modelo se informa separadamente. No equivale a pulsaciones/primer píxel manual ni afirma resolución del incidente antes de ejecutar el ensayo.

Computer Use pudo controlar Scout, pero su primer lanzamiento resolvió la identidad hacia la versión instalada anterior; sus observaciones no validan esta corrección. La candidata se abrió después por ruta exacta y se comprobó su proceso. Su ventana sin barra de tareas no aparece en el inventario del helper; se requiere relanzarla con la opción existente --show-in-taskbar para la comprobación visual.


## Validación real en la ruta habitual

Se respaldaron los binarios anteriores en backups/2026-10-19_app_before_vector_fix y se aplicaron los 34 archivos verificados también a C:\Work\active\Scout\Scout-dev\app. La primera apertura de la edición instalada antigua había dejado preferencias PyTorch sin rutas nativas; se recuperaron exclusivamente los seis ajustes de motor/multimedia/atajo del respaldo verificado, conservando copia previa de las preferencias actuales. No se sustituyeron índices ni modelos.

Computer Use controló la ventana real de esa ruta usando --show-in-taskbar temporal. El diagnóstico certificó Scout.dll 40980BD1B079E614. Con «un error», primera consulta interactiva 32,747 s, preparación 10,637 s, recuperación textual 16,104 s (snapshot 13,929 s), multimedia 3,809 s. Repetición: 18,504 s, preparación 7,758 s, recuperación textual 6,470 s (snapshot 6,070 s), multimedia 0,827 s. El snapshot se construyó dos veces y no se reutilizó; hubo indexación automática concurrente y cambios de documentos. No se asigna un percentil fiable a dos muestras.

Los PDF «2da versión PDS II Unidad 1» y «Reporte_Practica_01_Mamdani» quedaron en posiciones 1 y 2. Esto comprueba esos candidatos y su presentación, sin certificar relevancia general ni la igualdad del corpus de DigUp. La primera carga y la repetición siguen siendo lentas: el incidente NO se considera resuelto. Los 8,009 s y 0,224 s del sondeo aislado no describen estos tiempos completos.

Al terminar se confirmó el cierre natural de Scout y del modelo y se reabrió Scout-dev/app/Scout.exe sin --show-in-taskbar. La opción temporal ya está retirada. No se modificó el acceso directo para conservarla.

