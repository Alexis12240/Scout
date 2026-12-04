# Experimentos

Lista única. Todos están pendientes salvo lo indicado.

| ID | Pregunta | Se compara | Se mide | Detalle |
|---|---|---|---|---|
| E01 | ¿Dónde se va el tiempo hoy? | Scout actual, frío/caliente, con y sin indexador | p50/p95/p99 por etapa, CPU, RAM, VRAM, energía | [PRODUCTO §1](PRODUCTO.md#1-medición) |
| E02 | ¿Hay un embedding mejor para texto? | Candidatos de [MODELOS](MODELOS.md) vs EmbeddingGemma 2 | nDCG@10, Recall@10, MRR, p95, docs/s, RAM | [MODELOS](MODELOS.md) |
| E03 | ¿Qué runtime conviene? | llama-server, ONNX Runtime integrado, biblioteca nativa | Latencia total, RAM, arranque, tamaño | [MODELOS](MODELOS.md) |
| E04 | ¿Cómo buscar en vectores con menos trabajo? | SIMD exacto, poda certificada, HNSW, sqlite-vec, DiskANN; INT8, binario, RaBitQ, TurboQuant; 128–768D | Recall frente al exacto, bytes, p95, costo de actualizar | [math M1, M3, M6](math/README.md) — *benchmark sintético hecho* |
| E05 | ¿Cómo ordenar mejor? | RRF, cobertura ponderada, logística calibrada, conceptos dispersos, reordenamiento selectivo | nDCG, MRR, costo | [BUSQUEDA §2](BUSQUEDA.md#2-recuperación-híbrida) |
| E06 | ¿Se entiende bien la consulta? | Reglas, diccionarios, clasificador pequeño | Filtros correctos, negaciones, fechas, falsos filtros | [BUSQUEDA §1](BUSQUEDA.md#1-interpretar-la-consulta) |
| E07 | ¿Encuentra código por lo que hace? | Léxico, estático, contextual, estructural, híbrido | Hit@1/5, MRR por lenguaje | [BUSQUEDA §3](BUSQUEDA.md#3-código) |
| E08 | ¿Encuentra imágenes, páginas y escenas? | Muestreo fijo vs por escena; modelos visuales | Recall por modalidad, página o segundo correcto, costo de indexar | [BUSQUEDA §4](BUSQUEDA.md#4-imágenes-documentos-y-video) |
| E09 | ¿Encuentra con recuerdos vagos? | Fusión calibrada, filtros duros, grafo | MRR, tiempo hasta el archivo, pistas erróneas | [BUSQUEDA §5](BUSQUEDA.md#5-recuerdos-vagos) |
| E10 | Autocompletado | FST, prefijos FTS5, fuzzy, historial | Latencia, aceptación, caracteres ahorrados | [BUSQUEDA §6](BUSQUEDA.md#6-autocompletado) |
| E11 | Dictado | Moonshine, Whisper, Nemotron, Parakeet | WER/CER, nombres propios, primer parcial, RTF, ruido | [BUSQUEDA §7](BUSQUEDA.md#7-dictado) |
| E12 | ¿El grafo ayuda? | 1–2 saltos, PageRank personalizado, coapertura | Calidad contextual, costo, privacidad | [BUSQUEDA §8](BUSQUEDA.md#8-grafo-local) |
| E13 | Adaptación y planificación | Perfiles por equipo, plazos, EcoQoS, autoajuste | p95 bajo carga, energía con corriente y batería | [PRODUCTO §2–3](PRODUCTO.md#2-adaptación-al-equipo) |
| E14 | Caché e incremental | Invalidación mínima, deduplicación, caché por valor | Bytes reescritos, reconstrucción, corrección | [PRODUCTO §4](PRODUCTO.md#4-memoria-caché-y-cómputo-incremental) |
| E15 | Código nativo y compilación | PGO, ReadyToRun, intrinsics, ensamblador | p95, tamaño, arranque | [math M7](math/README.md#m7-código-nativo) |
| E16 | Integridad más rápida | Reusar pruebas, hash en una pasada, SHA-256 acelerado, BLAKE3, prefiltro XXH3 | Bytes leídos, MiB/s, CPU, reutilización falsa (debe ser 0) | [PRODUCTO §9](PRODUCTO.md#9-verificación-de-integridad) |
| E17 | Interfaz y arranque | Carga diferida, virtualización | Primer frame, primer resultado, RAM oculta, accesibilidad | [PRODUCTO §6](PRODUCTO.md#6-interfaz-y-arranque) |
| E18 | Instalador y actualizaciones | Delta vs completo | Tamaño, tiempo, rollback | [PRODUCTO §7](PRODUCTO.md#7-instalador-y-actualizaciones) |
| E19 | Fiabilidad | Inyección de fallos, invariantes | Errores, pérdida de datos (debe ser 0) | [PRODUCTO §8](PRODUCTO.md#8-fiabilidad-y-regresiones) |
| E20 | ¿Alguien lo quiere? | Scout vs Windows Search, Everything, Raycast, Listary | Tiempo hasta el archivo, éxito, entrevistas, precio | [PRODUCTO §10](PRODUCTO.md#10-producto-y-negocio) |

## Orden

1. **E01 y E19:** línea base y fiabilidad. Sin esto nada se puede comparar.
2. **E02–E06:** núcleo de búsqueda.
3. **E07–E09:** código, visual y recuerdos vagos.
4. **E10–E11:** autocompletado y dictado, como prototipos aparte.
5. **E12–E18:** según lo que muestren las trazas de E01.
6. **E20:** en paralelo desde el inicio; es barato y define prioridades.

## Conjunto de evaluación

300–500 consultas ES-MX/EN-US etiquetadas: exactas, con errores, semánticas, código, rutas, fechas, nombres ambiguos, visuales, por voz, con filtros y sin respuesta. Se combina un corpus sintético público con un corpus local privado y voluntario. Las consultas y archivos del usuario nunca entran a Git. Se separa entrenamiento y prueba por proyecto para evitar fugas, y el conjunto de prueba se congela.

## Cómo se registra cada experimento

- **Antes:** hipótesis, línea base, criterio de éxito, commit, modelo con hash, hardware, hilos y semilla.
- **Durante:** calentamiento, repeticiones, frío y caliente, carga concurrente. Resultados crudos en JSON/CSV sin datos personales.
- **Después:** comparación en el mismo equipo y corpus, incertidumbre, limitaciones y decisión (adoptar, repetir, descartar o posponer).

No se prueban todas las combinaciones: se descarta lo incompatible con Windows, la licencia, el idioma o los recursos, anotando el motivo. Lo que se adopte entra detrás de una feature flag, con pruebas de regresión y documentación en los archivos canónicos de `docs/`.
