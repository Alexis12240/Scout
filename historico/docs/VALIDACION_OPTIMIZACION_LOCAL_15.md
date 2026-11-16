# Primera entrega de optimización aplicada: candidata local 15

17 de octubre de 2026. Modo de equipos modestos aplazado por decisión del usuario. Esta entrega conserva modelos, precisión de embeddings, perfiles, dimensiones y segmentación existentes.

## Cambios productivos

1. **Reutilización global exacta.** Tabla opcional dentro de cada base semántica. La clave incluye perfil, dimensión y hash de la entrada preparada completa; se verifican también sus bytes exactos y el checksum del vector. Título, prefijos y texto forman parte de la identidad. Dos rutas pueden aprovechar la misma entrada sin perder sus resultados documentales independientes. No se mezclan FP32 y Q8.
2. **Caché acotada.** Presupuesto de 64 MiB de datos lógicos por base, con retención LRU aproximada y diferida. No equivale a un máximo de 64 MiB del archivo SQLite/WAL ni de toda la aplicación. La caché se calienta con nuevos cálculos y reutilizaciones; no escanea ni migra toda la biblioteca anterior. Los documentos y checkpoints anteriores permanecen intactos. Entradas con UTF16 partido no son cacheables y continúan por el recorrido de inferencia existente.
3. **Menos inferencias dentro de cada lote.** El nuevo encoder consulta la caché y agrupa entradas faltantes exactamente iguales; calcula una sola vez cada entrada distinta y reconstruye el orden original. Los aciertos completos no llaman al modelo. El diagnóstico separa aciertos globales y duplicados internos.
4. **Guardado solapado.** Un único checkpoint puede guardarse mientras se calcula el siguiente lote. Las lecturas de caché son de solo lectura; sus actualizaciones de retención se difieren al escritor. Cada documento drena su último guardado antes de consolidarse. Cancelación, firma obsoleta y errores impiden anunciar una consolidación que no ocurrió. Si inferencia y guardado fallan simultáneamente se conservan ambos errores.
5. **Elegibilidad antes de seleccionar resultados.** La consulta usa el snapshot de documentos vigentes y dentro del alcance antes de elegir los veinte ganadores. Se revalida el estado léxico de esos ganadores al terminar; un cambio durante el escaneo todavía puede reducir la lista final. Eso no equivale a inspeccionar directamente un archivo cuyo cambio aún no detectó el indexador.
6. **Recuperación exacta SIMD y selección acotada.** Se ensanchan los componentes a double antes de multiplicar/acumular, con referencia escalar y fallback automático. La selección retiene como máximo veinte documentos candidatos; las reglas de empate incluyen ruta y ordinal. Una transacción de lectura mantiene coherentes el vector ganador y su extracto. No se incorpora aproximación ni matriz completa residente.

Las correcciones de alineación y motor visible de local-14 están incluidas. No se activan RRF, HNSW, otros modelos, reducción de dimensiones, recortes de contenido ni modo de equipo modesto en esta entrega.

## Comprobaciones

- General: 219 aprobadas, incluida persistencia de ajustes, firmas, reanudación, consolidación y separación de perfiles.
- Caché: 30 aprobadas; colisiones simuladas, corrupción, límite/evicción, cancelación, persistencia, entrada exacta, surrogates y lectura WAL con escritor activo.
- Pipeline: 25 aprobadas mediante barreras, incluyendo solapamiento real de tareas, escritor único, drenaje, fallo, cancelación y ambos errores simultáneos.
- Integración encoder/caché/SQLite: 11 aprobadas; recuperación persistida sin inferencia, orden, título/perfil, cancelación, firma obsoleta y consolidación posterior al último guardado.
- Recuperación: 25 aprobadas tanto con SIMD como con intrínsecos desactivados. Incluyen más de veinte candidatos obsoletos, comparación contra agrupación escalar completa, filtros, empates, cancelación y precisión numérica.
- Sesión Engine: 42 aprobadas después de enlazar los nuevos helpers al recorrido de prueba real.
- Preferencias: 26 aprobadas.
- Compilación y publicación Release win-x64: aprobadas en `candidates/local-15`. Aviso NU1900 por consulta de vulnerabilidades NuGet no disponible; sin errores de compilación.

Una ejecución inicial de Python quedó bloqueada por los permisos del aislamiento en archivos temporales. La repetición fuera del aislamiento detectó además una carrera al cerrar el log de un proceso de prueba malformado; esa regresión de la herramienta de benchmark se trata por separado antes de dar por aprobada la suite completa. No afecta al proceso C# que ejecuta Scout.

## Medición disponible y límites

El microbenchmark de productos escalares usa 256 dimensiones, siete pares de repeticiones, un pool sintético caliente de 2 MiB y .NET sin compilación por niveles:

| Operaciones dot | Referencia escalar, mediana | SIMD, mediana | Cociente |
|---|---:|---:|---:|
| 50.000 | 65,079 ms | 15,061 ms | 4,32× |
| 200.000 | 256,578 ms | 65,999 ms | 3,89× |

Fuente y reproducción: [Scout.Retrieval.Checks](../tests/Scout.Retrieval.Checks/README.md). No mide SQLite, carga del modelo, generación de embeddings, filtros ni respuesta total de Scout; no se presenta como una aceleración de indexación. Las pruebas de precisión no prometen identidad bit a bit para todos los vectores posibles.

La ganancia de la caché dependerá de las entradas repetidas reales y de que su conjunto útil quepa en el presupuesto. El solapamiento solo puede ahorrar las esperas de las etapas que coinciden; no elimina el coste dominante del modelo. Los índices completos anteriores ya se reutilizaban y ese comportamiento no es una mejora nueva.

## Activación

El usuario confirmó la salida desde la bandeja. El guard de procesos pasó y se respaldaron SQLite/WAL/ajustes en `C:\Work\active\Scout\backups\2026-10-17_124108`, con hashes verificados. La configuración seleccionaba `LlamaCpp`, `Auto` y `Máximo rendimiento`; no se cambió.

Se ejecutó `Scout.Engine.Checks --real-corpus` con salida nueva `.evaluation/session-real-015-auto`, usando el corpus real guardado de local-13, sin procesos de modelo simultáneos. Auto eligió NVIDIA RTX 3060 Laptop GPU. Resultado:

- 9 entradas reales de 3 documentos, todas distintas en esa muestra: 9 entradas calculadas inicialmente, 0 aciertos iniciales de caché.
- Tras reabrir la caché: 9 aciertos, 0 llamadas al encoder. No se fabricaron duplicados para anunciar ganancia en la primera pasada.
- Caché lógica: 37.530 bytes; límite: 67.108.864 bytes.
- Checkpoints, consolidación y consulta sobre documentos **parciales de prueba**, con tres IDs válidos y sin qrels de relevancia.
- Reapertura con el mismo perfil v2/base. Procesos propios 6152 y 7708 terminados.
- Duración total de la comprobación: 21,778 s. Incluye validación, cargas de sesión, inferencia, cache, consulta y reapertura; no es un benchmark de indexación ni una comparación temporal homogénea con local-13.

Los archivos de datos reales conservaron todos los hashes del respaldo tras la prueba. Después se abrió `candidates/local-15/Scout.exe`, PID 23644, manteniendo Q8 Auto y los índices anteriores. La tarea semántica se inicia/reanuda desde «Indexar por significado»; abrir la aplicación no la inicia por sí solo.
