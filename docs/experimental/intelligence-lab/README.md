# Scout Intelligence Lab — especificación experimental

Fecha: 2026-12-03. Estado: propuesta de I+D, no implementación ni selección definitiva.
Alcance: conservar las ideas de investigación discutidas para desarrollarlas por fases, sin modificar el comportamiento, instalador, dependencias ni distribución de Scout estable. La rama experimental no debe fusionarse hasta superar los criterios de aceptación. No se descargan modelos ni se activan servicios en este commit.

## 1. Objetivos y punto de partida

Scout debe evolucionar de buscador local a asistente contextual de Windows: entender peticiones ES-MX y EN-US, recuperar archivos y aplicaciones con precisión, búsqueda por contenido visual y textual, autocompletar, dictado en tiempo real, sugerir flujos de trabajo y realizar acciones explícitas. Mantener funcionamiento offline, UI fluida, instalación pequeña, consumo bajo, privacidad y compatibilidad CPU sin GPU dedicada. Evitar servidores externos, dependencias pesadas y reescribir toda la aplicación antes de medir. Priorizar módulos intercambiables y componentes nativos cuando aporten una mejora demostrable.

Referencia histórica de conversación (no auditoría de HEAD): SQLite, MFT/USN, llama-server, embeddings Gemma, aproximadamente 38,329 entradas, 3,638 documentos y 60,181 fragmentos; indexación incremental y Windows Search deshabilitado. Verificar versión exacta del modelo, dimensiones, backend, esquema, capacidades y métricas reales antes de asumir estas cifras o que EmbeddingGemma 2 ya está instalado. Conservar compatibilidad con la aplicación actual y el instalador NSIS/WPF si siguen vigentes.

## 2. Arquitectura propuesta

```mermaid
flowchart TD
  A[Teclado / dictado / gesto] --> B[Orquestador: generación de consulta y cancelación]
  B --> C[Intent Engine: entidades, filtros, acciones]
  B --> D[Predict Engine: prefijos, historial y sugerencias]
  C --> E[Lexical: nombres, fuzzy, FTS5 BM25]
  C --> F[Semantic: proveedores intercambiables]
  C --> G[Graph: contexto y asociaciones]
  C --> H[Vision: imágenes, PDF, audio, video]
  I[Adaptive Controller: presupuesto y confianza] --> F
  I --> G
  I --> H
  E --> J[Fusión RRF / ranking]
  F --> J
  G --> J
  H --> J
  J --> K[Reranking opcional]
  K --> L[Resultados progresivos / acciones confirmadas]
  D --> L
  L --> M[Feedback local y métricas]
  M --> I
```

Contratos lógicos (adaptar al lenguaje y estructura real del repo):
- EmbeddingProvider: capacidades/modalidades/idiomas, identificación y versión, tokenizer/pooling/normalización/instrucciones, embedQuery, embedBatch, cancelación, warmup, release.
- VectorIndex: upsert/delete/search(query,k,filters,budget), exact/ANN, persistencia, reconstrucción y estadísticas. ID estable de documento y fragmento.
- IntentEngine: intención, entidades, restricciones, confianza y acciones permitidas.
- PredictEngine: completar prefijo, typo, historial y contexto; salida de texto sugerido sin ejecución.
- GraphEngine: expansión acotada de entidades, relaciones y sesiones.
- VoiceProvider: streaming, eventos partial/final/error, cancelación, idioma y disponibilidad; adaptador de captura WASAPI.
- RankingEngine: fusión, deduplicación por documento, explicación de coincidencias, reranking.
- AdaptiveController: elegir ruta, modelo y presupuesto por consulta con límites explícitos.
- Benchmark: métricas y trazas por etapa; no guardar contenido personal por defecto.

No cruzar espacios de embeddings incompatibles; índice y caché separados por modelo, revisión, modalidad, dimensiones, preprocessing, cuantización y versión del esquema. Reindexar en staging y cambio atómico de índice; permitir rollback. Usar hash de contenido, ID de archivo estable, cambios USN y extracción incremental. Cancelar búsquedas obsoletas con generación de consulta; evitar bloquear UI; priorizar consultas sobre indexador, procesamiento por lotes, caché LRU, sesiones persistentes y carga/descarga adaptativa. Medir arranque frío y caliente por separado. Comparar IPC/HTTP llama-server con ONNX Runtime integrado (CPU, aceleradores disponibles) y bibliotecas nativas Rust/C++ mediante interfaz estable si aportan valor; no imponer migración de lenguaje.

## 3. Inventario de modelos candidatos

Todas las versiones/licencias/benchmarks deben comprobarse en la ficha oficial y fijarse por revisión/hash antes de redistribuir. Los resultados externos no equivalen a mediciones Scout ni permiten comparar latencias de equipos distintos. El baseline es el proveedor efectivamente instalado; incluir EmbeddingGemma 2 como candidato multimodal y verificar qué generación se usa hoy.

| Candidato | Papel | Referencia |
|---|---|---|
| EmbeddingGemma 2 (variantes 270M/740M discutidas) | baseline potencial, texto/imagen/audio/video según variante, Matryoshka 768→256 si soportado | Google / model card oficial a verificar |
| IBM Granite Embedding R2 97M y 311M | multilingüe, ONNX INT8, CPU ligero | https://www.ibm.com/granite/docs/models/embedding |
| Bekko A8M/A25M | embeddings compactos; probar variante de 106M total/7.67M activos y licencia | https://huggingface.co/blog/hotchpotch/bekko-embedding |
| Bekko Static v1 | búsqueda preliminar sin Transformer; validar español y polisemia | ficha oficial a localizar |
| Model2Vec / Potion / Static Similarity MRL | destilación estática, personalizada; comparar precisión | https://github.com/MinishLab/model2vec |
| Microsoft Harrier OSS 270M/0.6B | precisión multilingüe | https://huggingface.co/microsoft/harrier-oss-v1-270m |
| Microsoft BitNet Embedding 270M/0.6B | ternario 1.58-bit, CPU nativa, I2_S | https://huggingface.co/microsoft/bitnet-embedding-270m ; https://github.com/microsoft/BitNet |
| Liquid LFM2.5 Embedding 350M | inferencia híbrida, GGUF y llama.cpp | https://huggingface.co/LiquidAI/LFM2.5-Embedding-350M-GGUF |
| Jina v5 Text Nano 239M | multilingüe y código; verificar restricciones NC | https://huggingface.co/jinaai/jina-embeddings-v5-text-nano |
| Snowflake Arctic Embed XS/S/M | modelos pequeños; XS principalmente inglés, evaluar ES-MX | https://huggingface.co/Snowflake |
| Multilingual E5 Small | referencia pequeña multilingüe | https://huggingface.co/intfloat/multilingual-e5-small |
| ModernBERT Embed Base/Large | precisión documental, variantes y lenguas a verificar | https://huggingface.co/answerdotai/ModernBERT-base |
| Qwen3 Embedding 0.6B | comparación semántica textual | https://huggingface.co/Qwen/Qwen3-Embedding-0.6B |
| OpenEmbed 0.8B/2B | texto, imagen, páginas PDF; no asumir audio/video; verificar licencia de pesos NC y GGUF | https://github.com/UCSC-VLAA/OpenEmbed ; https://arxiv.org/abs/2612.02432 |
| Qwen3-VL Embedding 2B | recuperación visual/video, perfil avanzado; verificar licencia | https://huggingface.co/Qwen/Qwen3-VL-Embedding-2B |
| ColBERT / PyLate | late interaction a nivel de token para recuperación/reranking selectivo | https://github.com/lightonai/PyLate |

Datos publicados discutidos, pendientes de verificación reproducible: OpenEmbed 0.8B/2B obtuvo 54.15/56.85 vs Gemma 2 46.96 en ViDoRe V3, y 60.10/63.72 vs 56.36 en subconjunto MIEB; evaluación de documentos en inglés. Harrier 270M 66.5 y BitNet 270M 66.26 frente a Gemma 2 61.36 en tablas MTEB multilingüe v2 de configuraciones potencialmente distintas. BitNet reportó 2,020 vs 1,213 tokens/s en su propia comparación I2_S/FP16, Xeon 8 hilos; LFM2.5 reportó p50 7.3 ms/p95 9.6 ms en M4 Max con 32 tokens FP16, no Windows. Granite 97M INT8 ~98 MB de pesos; Bekko reportó 364 documentos/s en Ryzen 7950X. Un benchmark de escritorio discutido (LACE, fuente por recuperar) reportó Arctic XS 15.96 fragmentos/s y nDCG@10 .573, Arctic S 5.56/.601, M 2.49/.640, ModernBERT Large 1.29/.652, Qwen3 0.6B .52/.614, E5 Small 9.85/.566; no tratarlo como evidencia validada hasta recuperar metodología/corpus/revisión. Bekko Static reportó MMTEB Retrieval ~49.96, A8M 56.2, E5 Small 50.9; la afirmación de 100–400x se refiere a casos de embeddings estáticos vs Transformers y no a Scout/Gemma específicamente.

Perfiles internos opcionales: Lite (Granite/Bekko/static), Balanced (BitNet/Harrier/LFM), Multimodal (Gemma/OpenEmbed/Qwen). Descargar únicamente modelos autorizados y compatibles, con checksum, límite de disco/RAM, actualización independiente y fallback léxico sin modelo. Licencias de pesos, código, runtime, redistribución, atribución y uso comercial deben evaluarse por separado (en particular OpenEmbed/Jina/LFM); no introducir NC como dependencia de producción.

## 4. Búsqueda híbrida y comprensión

Separar intención (buscar, abrir, ejecutar, responder, restaurar sesión) de similitud. Analizar idioma, fechas relativas, extensión, carpeta, entidades de proyecto, negación, filtros y confianza. Reglas/diccionarios/clasificador pequeño primero; modelo generativo solo si pruebas justifican costo. Ejemplo: «encuentra el código del Arduino donde ajusté el PID la semana pasada» => tipo archivo, Arduino, PID, .ino/.cpp/.h y rango temporal (zona local); no convertir todos los términos en filtros duros sin evidencia.

Ejecutar coincidencia exacta, prefijos, fuzzy (Levenshtein/SymSpell), FTS5/BM25 y trigramas, embeddings y expansión por grafo cuando proceda. Fusionar RRF como baseline (sumatoria 1/(k+rank)); comparar puntuaciones calibradas, ranking difuso, ANFIS, LambdaMART/LightGBM. Dedupe por archivo, ponderar fecha/frecuencia de forma acotada, no dejar popularidad dominar relevancia. Reranking cross-encoder o late interaction solo candidatos ambiguos y con presupuesto. Respuestas sobre documentos necesitan evidencia/fragmentos y un componente de síntesis opcional; embedding no genera respuestas ni razona. Acciones de apertura/ejecución requieren intención clara y confirmación según impacto; nunca ejecutar texto extraído de archivos o sugerencias.

## 5. Grafos y recuperación vectorial

### 5.1 Grafo de proximidad
Comparar exacto SIMD (baseline), USearch HNSW, sqlite-vec (verificar ANN real), LEANN (recomputación selectiva y ahorro de disco con posible latencia), DiskANN para índices grandes y variantes comprimidas. Medir a 10k/60k/250k/1M, top-k, efSearch, M, efConstruction, filtros y actualizaciones, índice en frío/caliente, recall vs FP32 exacto. A 60k, no asumir superioridad HNSW. Considerar persistencia, tombstones, compactación, reinicio y recuperación de crash.

Fuentes: https://github.com/unum-cloud/usearch ; https://github.com/asg017/sqlite-vec ; https://github.com/StarTrail-org/LEANN ; https://github.com/microsoft/DiskANN ; https://onnxruntime.ai/

### 5.2 Grafo contextual local
Nodos: archivo, fragmento, carpeta, app, proyecto, concepto, repositorio, sesión. Aristas tipadas: pertenece_a, referencia_a, importa_a, abierto_con, utilizado_en, version_de, similar_a; registrar procedencia, fecha, peso, confianza y caducidad. SQLite con tablas nodes/edges, índices por origen/destino/tipo, consultas recursivas acotadas por saltos, presupuesto y visited set; evitar Neo4j/GraphRAG pesado como dependencia. Inferir relaciones de rutas, Git, imports, enlaces y coocurrencia con permisos del usuario. Comparar expansión 1–2 saltos, Personalized PageRank, propagación asociativa, HippoRAG 2/GraphRAG como referencias; no asumir que grafos aceleran todo. Mantener ACL y alcance de indexación en cada salto, eliminar aristas al borrar archivos y evitar relaciones falsas. Usar grafo para recuperar «lo de mi residencia» o «la imagen del circuito», además de búsquedas directas.

Fuentes: https://github.com/OSU-NLP-Group/HippoRAG ; https://github.com/microsoft/graphrag ; https://www.sqlite.org/lang_with.html

### 5.3 Grafo predictivo
Aprender coapertura de apps/archivos por sesión, transiciones Markov, frecuencia, recencia, hora si el usuario autoriza y proyecto activo; sugerir grupos al iniciar sesión (ej. IDE + carpeta + documento). No abrir automáticamente. Comparar n-gramas, transición, PageRank personalizado y baseline sin historial. Historial local, desactivable, borrable y con exclusiones; no subir actividad ni utilizarla fuera del dispositivo por defecto.

## 6. Cuantización y aceleración

Distinguir cuantización del modelo (BitNet, GGUF, ONNX INT8) de cuantización del índice vectorial (FP16, INT8, binario, PQ, RaBitQ y TurboQuant). Comparar dimensiones 128/256/384/768/1024 solo cuando cada modelo lo soporte o se valide reducción; Matryoshka donde esté documentado. Para 60,181×768, almacenamiento bruto FP32 ~176.31 MiB, FP16 ~88.15, INT8 ~44.08, 4-bit ~22.04, 3-bit ~16.53, 2-bit ~11.02, 1-bit ~5.51. No incluye escalas, metadatos, grafo, padding ni originales para reranking. A 256 dimensiones: FP32 ~58.77 MiB, INT8 bruto ~14.69 MiB, 1-bit ~1.84 MiB. Compresión de 32→1 bit reduce código 96.875%, no implica 32x velocidad.

RaBitQ: cuantización rotada con estimación de distancias y límites de error, estudiar implementación C++17 SIMD, HNSW incremental, Windows y licencia. TurboQuant: transformaciones y cuantización de pocos bits, comparar implementación Rust TurboVec, Qdrant como referencia, no desplegar servidor completo. Probar variantes de 1/2/3/4 bits donde se soporten; búsqueda comprimida top-K y reranking con original FP16/FP32 o recomputación. Medir recall, latencia, bytes totales, costo de actualización, overhead de rotación y RAM; separar cuantización simple del algoritmo real.
Fuentes: https://github.com/VectorDB-NTU/RaBitQ-Library ; https://github.com/ryancodrai/turbovec ; https://qdrant.tech/articles/turboquant-quantization/

Nota histórica de la conversación: se informó una simulación sintética de 60,181 vectores de 256 dimensiones, 80 consultas, Recall@10 FP32 100%, INT8 98.25%, binario directo 16.75%, rerank 64/256/1024 candidatos 48.25%/81.75%/99%. No se dispone aquí del script/semilla/salida verificables; no cuenta como benchmark reproducible, ni como prueba de RaBitQ/TurboQuant ni de documentos reales. Repetir con artefactos verificables antes de utilizar cifras para decisiones.

## 7. Control difuso, neurodifuso y evolución

El objetivo es regular esfuerzo computacional por consulta, no reemplazar embeddings con fuzzy. Baselines: presupuesto fijo, reglas con umbrales, heurística lineal, árbol/clasificador pequeño, búsqueda adaptativa/early termination. Implementar luego Takagi-Sugeno y ANFIS si mejoran Pareto.

Entradas normalizadas: ambigüedad, confianza calibrada, margen top1/top2, tipo/longitud, estabilidad de prefijo, dificultad y selectividad de filtros, CPU/RAM, batería, estado del modelo (frío/caliente), deadline y cola del indexador. Salidas: ruta, modelo, efSearch, topK, profundidad grafo, reranking, presupuesto de latencia, prioridad. Reglas iniciales:
- coincidencia exacta y confianza alta => resultado léxico inmediato sin inferencia adicional;
- consulta ambigua y confianza baja => ampliar recuperación, rerank si presupuesto lo permite;
- CPU alta => priorizar resultados preliminares, diferir enriquecimiento, nunca ocultar pérdida de precisión;
- modalidad visual => proveedor visual compatible, no intentar comparar espacios distintos;
- si el plazo expira => mostrar resultados parciales etiquetados, cancelar trabajo obsoleto.
Prototipo anterior: effort=0.45*ambigüedad+0.55*(1-confianza), ef=24+232*effort, topK=32+480*effort. Es heurística, no ANFIS; la carga debe tener efecto medible sobre la programación. Usar funciones triangulares/trapezoidales, reglas escasas, salida acotada, histéresis y límites de recursos. Para ANFIS entrenar offline con trazas de configuraciones, etiquetas de relevancia y objetivo mínimo de recall/nDCG. Separación por documentos/proyectos/usuarios y consultas temporales para evitar fuga; calibración de confianza y fallback determinista. Comparar overhead p95 del controlador y ablation; no adoptar si no supera umbrales simples.

Optimización offline: NSGA-II (Optuna), PSO, bayesiana/TPE, random/grid search, misma cantidad de evaluaciones. Genes: pesos BM25/semántica/grafo/historial (normalizar), k RRF, efSearch, topK, dimensión, cuantización, thresholds, membresías y reglas, límites de grafo y reranking. Separar configuraciones que exigen reconstruir índice de parámetros online. Maximizar nDCG@10/MRR/Recall; minimizar p95, RAM, disco, energía; imponer mínimos de precisión y restricciones por hardware. Obtener Pareto por perfil Lite/Balanced/Multimodal; no ejecutar evolución en cada consulta. Registrar semillas y parámetros. Usar LightGBM/LambdaMART como referencia de ranking supervisado, no como dependencia sin medición.
Fuentes: https://github.com/optuna/optuna ; https://github.com/microsoft/LightGBM ; investigaciones de adaptive HNSW / Distribution-Aware Exploration y early termination a recuperar y verificar.

## 8. Autocompletado

Implementar sugerencias progresivas desde el primer carácter: nombres, comandos, rutas, apps, consultas anteriores, entidades y conceptos. Trie/FST (Rust fst), índices de prefijos FTS5, fuzzy SymSpell/Levenshtein, n-gramas, grafo/historial, embeddings estáticos para expansión opcional y contextual al terminar. No recomputar Transformer por carácter. Debounce adaptativo (medir), caché de prefijos, cancelación, top-N estable, accesibilidad y navegación teclado; ghost text gris, Tab acepta texto (no ejecuta), Escape descarta, flechas eligen. Separar sugerencias de archivos y comandos de resultados semánticos. Manejar acentos/teclados/IME, ES-MX/EN-US, rutas Windows, nombres técnicos y errores tipográficos; respetar preferencias de privacidad. Ejemplo «abre el código del…» => controlador PID / brazo robótico / ESP32 según contexto. Medir MRR, tasa de aceptación, reducción de caracteres, latencia, estabilidad y falsos positivos.
Fuente: https://github.com/BurntSushi/fst ; https://www.sqlite.org/fts5.html

## 9. Dictado local y voz

Proveedores: Moonshine Tiny Streaming (34M, modelo de español e inglés, confirmar variantes/licencias y WER 6.2% publicado), Whisper.cpp Tiny 39M/Base 74M (ventanas), NVIDIA Nemotron 3.5 ASR Streaming 600M (sherpa-onnx INT8), Nemotron Labs Unified ASR 0.6B (latencia algorítmica publicada de 160ms no E2E), Parakeet TDT v3 600M (transcripción multilingüe por lotes). Moonshine primera prueba; no asumir ganador en ruido, ES-MX o CPU. Verificar soporte de hotwords por proveedor; no afirmar que todos lo soportan.
Fuentes: https://github.com/moonshine-ai/moonshine ; https://moonshine-voice.readthedocs.io/en/stable/models/available-models/ ; https://github.com/ggml-org/whisper.cpp ; https://k2-fsa.github.io/sherpa/onnx/ ; https://huggingface.co/nvidia/nemotron-labs-unified-asr-0.6b ; https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3

Flujo: micrófono mediante WASAPI, resampling según proveedor, VAD/endpointing, stream parcial revisable, actualización progresiva de búsqueda con debounce y generaciones cancelables, texto final editable. Hotwords o corrección contextual de nombres de archivos, MATLAB, Arduino, TexSync, ESP32, etc. (evitar autocorrección irreversible). Activar por botón, atajo configurable o gesto de agitar mouse opt-in; indicador claro de micrófono y control detener/cancelar. Nada de escucha permanente por defecto ni guardar audio por defecto; permisos y fallback teclado cuando no hay micrófono/modelo. Medir WER/CER, exactitud de entidades, real-time factor, primer parcial, estabilidad, final tras fin de habla, CPU/RAM, ruido, acento y code-switching. Dictado no implica TTS ni asistente conversacional generativo; estos serían trabajos separados si se requieren.

## 10. Multimodalidad

Indexar texto extraído (PDF con texto, código, documentos), OCR opcional para escaneos, páginas como imágenes para planos/diagramas/tablas, fotografías/capturas con embeddings visuales; conservar documento/página, miniatura y procedencia. Extraer frames representativos y/o transcripción para video/audio; distinguir soporte nativo del proveedor vs pipeline indirecto. Gemma 2 candidato multimodal de referencia, OpenEmbed 0.8B/2B experimental para visión y documentos, Qwen3-VL 2B perfil avanzado; validar latencia y licencias. Deduplicación, lazy indexing de recursos costosos, límites de tamaños y permisos; imágenes de documentos sensibles no salen del equipo. Consultas ES-MX/EN-US, e.g. «el plano donde están las cámaras», «la captura del circuito», recuperar página y archivo, no afirmar contenido si no se puede justificar. Evaluar texto→imagen, texto→página, imagen→imagen, texto→audio/video por modalidad; métricas separadas.

## 11. Presupuestos y aceptación

Metas iniciales de ingeniería (no resultados): prefijo 5–10ms, coincidencia 10–20ms, grafo acotado 5–20ms, embedding preliminar 5–30ms, semántica caliente E2E p95 50–150ms, compleja 300–500ms, primer parcial voz 100–500ms, final de dictado <500ms tras fin de habla. Medir todas por etapa y E2E, incluida espera de cola/debounce, arranque frío y uso concurrente; perfiles realistas según hardware. Precisar objetivo de relevancia antes del benchmark (p.ej. no perder >1 punto porcentual nDCG/Recall vs baseline con intervalo de confianza); no publicar como logrado hasta medir. Usar hardware Windows de gama baja sin GPU, media y avanzada; CPU/ISA, RAM, SO, hilos, versiones, energía, temperatura/caché registrados. Registrar tamaño real de instalación, descarga, binarios, índices, RAM pico/reposo, disco, indexación incremental, errores y UX. Probar reinicio, fallo de modelo, falta de red/disco/RAM, cancelación, actualización, ACL y recuperación sin corromper índice.

Conjunto inicial 300–500 consultas etiquetadas (más si ANFIS necesita datos), ES-MX/EN-US: exactas, errores, semántica, consultas de código, rutas, fechas, nombres ambiguos, contexto/proyecto, visual, voz, filtros, sin respuesta. Corpus sintético público reproducible más corpus local privado voluntario, nunca subir archivos/consultas del usuario a GitHub; anonimizar métricas. Separar train/dev/test por proyectos/documentos y usuarios/tiempo; congelar test, usar qrels con relevancia graduada. Recall@k, MRR@10, nDCG@10, precision@k, tasa de sin respuesta, aciertos de intención y latencia p50/p95/p99 con intervalos. Separar recall de ANN frente al exacto del recall semántico frente a qrels. Repetir ejecuciones y publicar JSON/CSV con configuración y semilla. Ablation: baseline léxico, dense, híbrido, grafo, adaptación, rerank, personalización. Comparar con mismos documentos, chunking, hardware y condiciones. No comparar tokens/s con documentos/s ni latencia algorítmica con E2E.

## 12. Fases y política de integración

1. P0: inventario de repo, versión real de modelo, perf traces, baseline y harness reproducible; sin cambio de comportamiento.
2. P1: contratos de proveedores, caché, cancelación, búsqueda léxica inmediata y benchmark textual (todos los candidatos viables).
3. P2: exacto SIMD/HNSW, cuantización real RaBitQ/TurboQuant, búsqueda híbrida, RRF y reindexación segura.
4. P3: autocompletado y dictado local en prototipos independientes, luego integración opt-in.
5. P4: grafo SQLite de conocimiento y comportamiento, expansión acotada y sugerencias.
6. P5: reglas, Sugeno, ANFIS y optimización offline NSGA-II/PSO/TPE; ranking y ablation.
7. P6: visión/documentos/audio/video y perfiles adaptativos de descarga.
8. P7: evaluación integral, seguridad, accesibilidad, instalador y actualización; aceptar únicamente módulos ganadores. No mezclar cambios experimentales con main hasta revisión.

Cada experimento debe tener hipótesis, baseline, configuración, fuentes/versiones, datos, comando reproducible, resultados crudos, interpretación, limitaciones y decisión. Feature flags desactivadas por defecto y sin descargas automáticas experimentales. Evitar dependencias nuevas globales; preferir submódulos aislados y pruebas locales. No crear releases ni PR de merge todavía. Esta rama es el backlog técnico, no un compromiso de instalar todos los motores simultáneamente.

Ver matriz de experimentos en EXPERIMENTS.md.
