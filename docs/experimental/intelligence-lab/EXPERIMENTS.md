# Matriz de experimentos — Scout Intelligence Lab

Estado: todos los experimentos pendientes de ejecución reproducible contra el Scout actual. Esta matriz no implica que los candidatos estén instalados o que ya se hayan probado en Windows. Consultar README.md para arquitectura, referencias, restricciones y metas.

| ID | Hipótesis / tarea | Variantes | Métricas / criterio |
|---|---|---|---|
| E00 | Localizar cuello de botella real | baseline actual, trazas por etapa, frío/caliente, indexador concurrente | p50/p95/p99, CPU, RAM, disco, calidad, tamaño instalación |
| E01 | Elegir embedding textual | Gemma actual/2, Granite 97M/311M, Bekko A8M/A25M/Static, Model2Vec/Potion, BitNet 270M/0.6B, Harrier 270M/0.6B, LFM2.5 350M, Jina v5 Nano, Arctic XS/S/M, E5 Small, ModernBERT Embed, Qwen3 0.6B | nDCG@10, Recall@5/10, MRR, p95, documentos/s, RAM, licencia |
| E02 | Reducir coste del índice sin degradar relevancia | FP32/FP16/INT8, binario, PQ, RaBitQ, TurboQuant; 128/256/384/768/1024 donde compatibles | Recall ANN vs exacto, nDCG semántico, bytes totales, p95, actualización; rerank 64/256/1024 |
| E03 | Seleccionar motor de recuperación | SIMD exacto, USearch HNSW, sqlite-vec, LEANN, DiskANN, índices comprimidos | escalado 10k/60k/250k/1M, filtros, p95, recall, reinicio, inserción/borrado |
| E04 | Adaptar presupuesto de búsqueda | fijo, umbrales, heurística, árbol ligero, Sugeno, ANFIS, early termination | Pareto calidad/latencia, overhead, confianza, carga y deadlines |
| E05 | Optimización de parámetros offline | random/grid, NSGA-II, PSO, TPE/bayesiana | Pareto, presupuesto de evaluación igual, estabilidad en test independiente |
| E06 | Mejor ranking | exacto, BM25/FTS5, dense, RRF, puntuaciones calibradas, fuzzy, ANFIS, LambdaMART, cross-encoder, ColBERT/PyLate | nDCG, MRR, relevancia por tipo, coste reranking, ablation |
| E07 | Grafos contextuales y de comportamiento | SQLite, 1–2 saltos, PPR, propagación, Markov, coocurrencia | calidad contextual, coste, precisión de relaciones y recomendaciones, privacidad |
| E08 | Autocompletado | prefijo FTS5, Trie/FST, SymSpell/Levenshtein, n-gramas, historial, static embeddings | 5–10ms objetivo, aceptación, MRR, caracteres ahorrados, estabilidad |
| E09 | Dictado | Moonshine Streaming, Whisper.cpp Tiny/Base, Nemotron 3.5/Unified, Parakeet TDT v3, hotwords cuando soportados | WER/CER, entidades, p95 parcial/final, RTF, ES-MX/EN-US, ruido, CPU/RAM |
| E10 | Multimodalidad | Gemma 2, OpenEmbed 0.8B/2B, Qwen3-VL 2B, OCR, frames y transcripción | Recall/nDCG por modalidad, página correcta, latencia, indexación, licencia |
| E11 | Comprensión de intención | reglas, diccionarios, clasificador ligero, extracción de entidades y filtros, modelo opcional | intención/filtros exactos, abstención, errores de acción, tiempo |
| E12 | Runtime y entrega | llama-server HTTP/IPC, ONNX Runtime, bibliotecas C++/Rust, proveedores cargados bajo demanda | latencia end-to-end, RAM reposo/pico, binarios/descargas, arranque, rollback |
| E13 | Integración y fiabilidad | búsqueda progresiva, cancelación, caché, indexación incremental, perfiles, fallos, permisos | regresiones, accesibilidad, consumo, seguridad, no bloquear UI |

## Procedimiento por experimento
1. Congelar commit, modelo y hash, runtime, corpus, qrels, hardware, número de hilos y semilla.
2. Definir criterio de éxito y presupuesto antes de correr. E00 fija baseline; no cambiar varias capas simultáneamente en la comparación inicial.
3. Ejecutar calentamiento, mediciones repetidas, arranque frío y carga concurrente. Guardar resultados crudos en JSON/CSV sin datos personales y resúmenes con unidades.
4. Comparar contra baseline del mismo hardware/corpus. Separar ANN recall de relevancia humana; WER de latencia de voz; p95 E2E de tiempo de inferencia.
5. Reportar incertidumbre, fallos, limitaciones, licencias, coste total y reproducibilidad. Decidir adoptar, repetir, descartar o posponer.
6. Validar combinaciones ganadoras y ablaciones. No fusionar ni activar por defecto hasta aprobación y pruebas de regresión.

## Formato de registro
- ID, fecha, responsable, commit base, hipótesis.
- Fuente oficial, versión/revisión/checksum, licencia.
- Hardware/OS/runtime, hilos, memoria, energía, estado de caché.
- Corpus y splits, relevancia, idiomas, configuración y comandos reproducibles.
- Métricas crudas, distribución p50/p95/p99, errores y repeticiones.
- Comparación, limitaciones, decisión, siguiente paso.

## Orden de trabajo
- [ ] E00: instrumentar y auditar baseline.
- [ ] E01/E12: comparar embeddings y runtimes CPU; separar modelos multimodales.
- [ ] E02/E03/E06: compresión, recuperación híbrida, ranking.
- [ ] E08/E09/E11: prototipos de autocompletado, voz e intención.
- [ ] E07: grafo contextual/predictivo local.
- [ ] E04/E05: control difuso/neurodifuso y optimización evolutiva.
- [ ] E10: visión y documentos.
- [ ] E13: integración con flags, pruebas y revisión.

No se exige probar todas las combinaciones cartesianas. Descartar variantes incompatibles con Windows, licencias, idioma o recursos documentando el motivo. Evaluar todas las líneas propuestas y conservar trazabilidad; avanzar módulo por módulo.
