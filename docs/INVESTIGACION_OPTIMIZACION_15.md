# Scout eficiente: calidad, indexación y equipos modestos

Investigación del 17 de octubre de 2026. Este documento propone experimentos; no activa modelos ni cambia índices. La candidata compilada más reciente sigue siendo local-14. No se ejecutaron nuevas inferencias para esta investigación.

## Qué significaba el resultado 3/4

Se revisaron `COMPARACION_MOTORES_LOCAL_4.json` y `tools/compare_embedding_backends.py`. La prueba contenía ocho documentos sintéticos y cuatro consultas. Los textos documentales eran frases repetidas 40 veces y recortadas a 3.000 caracteres. Fue una comprobación exploratoria, no un corpus representativo ni una batería de estabilidad de la aplicación.

| Medida recalculada desde los rankings guardados | PyTorch FP32 | llama.cpp Q8 histórico |
|---|---:|---:|
| Posiciones de los cuatro documentos esperados | 1, 1, 1, 2 | 1, 1, 1, 2 |
| Esperado primero | 3/4 | 3/4 |
| Esperado entre los dos primeros | 4/4 | 4/4 |
| MRR de estas cuatro consultas | 0,875 | 0,875 |

En «Costos de materiales para construir la vivienda», se esperaba Presupuesto y ambos pusieron Vivienda primero y Presupuesto segundo. Es un error de ordenación bajo aquella etiqueta; no un fallo de ejecución. No demuestra precisión general del 75%, equivalencia entre modelos, calidad en archivos reales ni igualdad de todos los rankings. El perfil nativo histórico simplificado tampoco es el perfil v2 integrado actualmente.

No corregir únicamente esa frase para conseguir 4/4. Conservarla como regresión y ampliar consultas con respuestas esperadas verificables, incluyendo distinción entre tema general y propósito del documento.

RRF sólo combina candidatos que realmente devuelven sus motores. Las consultas FTS actuales enlazan términos mediante AND; una pregunta larga puede no devolver ningún candidato léxico aunque comparta palabras importantes con un documento. Evaluar formulación de consulta y recuperación léxica tolerante por separado, con negativos y nombres exactos; añadir RRF por sí solo no garantiza corregir este caso.

## Prioridades y diferencias de coste

| Prioridad | Trabajo | Qué mejora | Condición antes de incorporarlo |
|---|---|---|---|
| P0 | Evaluación representativa y filtros de elegibilidad antes del top-k | Corrección de resultados y comparaciones válidas | Corpus estable; archivos obsoletos/fuera de alcance no ocupan plazas finales |
| P1 | Reutilización global por hash de entrada exacta y perfil | Evitar inferencias repetidas | Preservar título/prefijos/modalidad/perfil; referencias y borrado correctos |
| P1 | Pipeline acotado de preparación CPU, inferencia y persistencia | Reducir esperas entre etapas | Presupuesto de memoria, cancelación, firmas y checkpoints idénticos |
| P1 | Núcleo nativo y lotes ajustados por longitud/tokens | Tiempo de generar embeddings | Medición de indexación completa y calidad; no mezclar perfiles |
| P1 | Búsqueda exacta con buffers compactos y SIMD adaptable | Latencia de consulta | Misma selección por documento, filtros, desempates y tolerancia numérica |
| P2 | Fusión léxica/semántica con RRF | Ordenación y combinación de señales | Comparar contra BM25 ya existente y semántica; puede empeorar algunos casos |
| P2 | Vectores int8 con recálculo de candidatos | Memoria y ancho de banda de búsqueda | Calibración representativa y medición de pérdida; distinta de cuantizar el modelo |
| P2 | Modelo textual pequeño en CPU | Coste de inferencia y memoria en equipos modestos | Artefacto/runtime compatibles y evaluación propia en español/código |
| P3 | HNSW/USearch o índice en disco | Consultas en bibliotecas que superen el escaneo exacto | Construcción, RAM y recuperación con filtros deben justificar la aproximación |

Documentos especializados: [recuperación eficiente](INVESTIGACION_RECUPERACION_EFICIENTE_15.md) e [indexación eficiente](INVESTIGACION_INDEXACION_EFICIENTE_15.md).

## Qué ya existe y qué no

Scout ya usa SQLite FTS5 con BM25 ponderado, reanudación por fragmento, reconciliación por archivo, reutilización de algunos textos idénticos, lectura anticipada de un documento y calibración FP32 de lotes 1/2/4/8. No son novedades de esta propuesta.

La generación actual de embeddings domina el tiempo observado. HNSW, compresión del índice y SIMD de recuperación no hacen más rápida esa generación. Reducir las dimensiones de salida tampoco elimina por sí solo el trabajo del codificador; Scout ya conserva 256 dimensiones.

El diseño CPU/GPU propuesto permite que cada una haga el trabajo donde más aporta, con colas limitadas. No presupone que dos modelos simultáneos, o sumar la integrada a NVIDIA, aceleren. En esta laptop la AMD integrada rindió peor que la CPU en la muestra nativa anterior. Esa observación no se extrapola a otras máquinas.

## Modo de equipo modesto

Objetivo de diseño propuesto: equipo compatible con 4 GB de RAM y sin GPU dedicada. Es un objetivo pendiente de validar en hardware real, no compatibilidad o rendimiento ya demostrados.

- Arrancar y ofrecer búsqueda de nombres, apps, acciones y texto sin cargar un modelo de IA.
- Limitar preparación y trabajo en segundo plano a presupuestos explícitos; evitar copias de toda la biblioteca en RAM y dos modelos residentes.
- Mantener cobertura completa como opción, con progreso incremental y estado honesto de lo aún no procesado. No ocultar exclusiones para anunciar rapidez.
- Evaluar un modelo pequeño multilingüe como alternativa al perfil actual, mediante llama.cpp cuando sea compatible o exportación ONNX/OpenVINO validada. `intfloat/multilingual-e5-small` es una candidata de investigación, no una dependencia elegida ni un reemplazo equivalente. Cada modelo exige su propio índice y preparación.
- Priorizar nombres y coincidencias exactas inmediatamente; ejecutar recuperación semántica cuando corresponda, sin impedir que encuentre documentos que no comparten las palabras de la consulta.
- Descargar el modelo por inactividad y conservar un periodo de reutilización breve ajustable. Mostrar y medir la latencia de recarga; no presentar resultados fríos como calientes.
- Elegir el modelo ligero mediante una decisión persistente y un perfil separado. Cambiar de alimentación puede cambiar CPU/GPU dentro de un perfil compatible; no debe cambiar silenciosamente a otro modelo y consultar vectores incompatibles.
- Probar instrucciones de CPU disponibles y una ruta compatible. Limitar hilos en la laptop actual no sustituye una prueba en CPU antigua con otra memoria, disco y repertorio de instrucciones.

El objetivo realista es búsqueda cotidiana fluida y consumo controlado, aunque la primera creación semántica en una CPU antigua tarde más. No prometer velocidad de RTX 3060 en ese equipo ni garantizar la misma calidad al cambiar a un modelo menor.

## Matriz mínima para decidir

1. Biblioteca fija con PDF/DOCX/HTML/Markdown/código/datos, archivos cortos y largos, duplicados, archivos modificados y casos sin texto. Registrar archivos, fragmentos, tokens efectivos y trabajo reutilizado; no comparar solo carpetas.
2. Al menos 80 consultas con etiquetas revisadas, separando desarrollo y evaluación reservada. Incluir sinónimos, palabras exactas, nombres/números, propósito del documento, código, filtros y consultas sin respuesta. Las etiquetas generadas automáticamente son propuestas hasta revisión, no verdad validada.
3. Medir por consulta documento esperado primero y entre los primeros 10, MRR/nDCG, errores críticos, latencia fría/caliente y con indexación activa. La recuperación aproximada se compara además contra el barrido exacto con los mismos filtros.
4. Medir indexación completa, extracción/preparación/inferencia/SQLite, pico RAM/VRAM del árbol de procesos, tamaño en disco y tiempo perdido en cancelación/reanudación. Energía requiere medición real; el tipo de GPU no demuestra ahorro.
5. Ejecutar en laptop actual y en equipo modesto real, con y sin corriente cuando aplique. No extrapolar p95 ni multiplicadores de otra librería o de una sola muestra.
6. Incorporar primero cambios que preservan entradas y cobertura. Compresión, modelos diferentes, segmentación diferente y aproximación necesitan evaluación de calidad y retorno al perfil anterior.

## Fuentes primarias consultadas

- [SQLite FTS5 y BM25](https://www.sqlite.org/fts5.html): la señal léxica ya está disponible en Scout.
- [Artículo original de RRF](https://research.google/pubs/reciprocal-rank-fusion-outperforms-condorcet-and-individual-rank-learning-methods/): combinación por posiciones; no garantía de mejorar cada consulta.
- [Sentence Transformers: cuantización de embeddings](https://www.sbert.net/docs/package_reference/util/quantization.html): distingue compresión de vectores y cuantización del modelo, con recuperación y recálculo.
- [Sentence Transformers: eficiencia de inferencia](https://www.sbert.net/docs/sentence_transformer/usage/efficiency.html): ONNX/OpenVINO y mediciones dependientes de configuración/hardware.
- [ONNX Runtime: cuantización](https://onnxruntime.ai/docs/performance/model-optimizations/quantization.html): calibración, optimización de grafo y riesgos de precisión. No confirma que nuestro modelo concreto se exporte y ejecute correctamente.
- [Ficha de EmbeddingGemma 2](https://huggingface.co/google/embeddinggemma-2): representación Matryoshka; no confundir menos dimensiones con menos coste del codificador.
- [Ficha de multilingual-e5-small](https://huggingface.co/intfloat/multilingual-e5-small): alternativa multilingüe a evaluar con sus prefijos y límites propios.
- [USearch](https://github.com/unum-cloud/usearch) y [DiskANN](https://github.com/microsoft/DiskANN): candidatos de recuperación; la disponibilidad publicada no acredita integración Windows, consumo ni ganancia en Scout.
