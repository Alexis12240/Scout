# Diseño de aceleración de indexación semántica y multimodal (*Streaming GPU-First Pipeline*)

**Fecha:** 3 de diciembre de 2026  
**Estado:** Propuesta arquitectónica aprobada para diseño e implementación por fases (sin codificar todavía).  
**Base observada:** Compilación instalada `0.13.42-alpha.20261203+116f4a2` en Windows x64 con GPU discreta (`NVIDIA GeForce RTX 3060 Laptop GPU`, `embeddinggemma-2-Q8_0.gguf`, `llama.cpp b11671` Vulkan).  
**Tracking externo:** [GitHub Issue #3](https://github.com/Alexis12240/Scout/issues/3) (`Alexis12240/Scout`).

---

## 1. Diagnóstico del problema y brecha frente al hardware

### 1.1 Síntoma observado en catálogo real
- Sobre un catálogo de ~37k archivos indexados (~20k documentos de texto elegibles y ~3.9k archivos multimedia), el panel **Estado de Scout** reportó:
  - **Ritmo:** `120` elementos completados en la última hora → proyección lineal en `ScoutHealth.Evaluate` (`PendingUnits / DoneLastHour × 3600`) de **~6 d 14 h 25 min**.
  - **Respuesta de la ventana:** `52` bloqueos del hilo UI en la última hora (máximo `5.9 s`).
- Con `embeddinggemma-2-Q8_0.gguf` (~309 MB) en una RTX 3060, el *prefill* en `llama.cpp` alcanza miles de tokens/segundo. La brecha (~50×–100× por debajo de la capacidad física de la GPU) no proviene de la inferencia pura sino de la coordinación alrededor del modelo.

### 1.2 Comparativa frente a DigUp (`ARahim3/DigUp`) y referentes nativos
| Eje | DigUp (`ARahim3/DigUp`, macOS + Windows/Linux Tauri) | Scout actual (`116f4a2` / worktree `0.13.42`) | Diagnóstico |
|---|---|---|---|
| **Descubrimiento y cambio incremental** | Crawling DFS por tipo de archivo + `device/inode`. | `UnprivilegedNtfsJournal` + `FindFirstFileExW` (`LARGE_FETCH`) + `NameIndexCache`. | **Scout es superior** en descubrimiento y cero UAC. |
| **Priorización de cola** | Cola por **tipo + `mtime DESC`**: texto y código primero; multimedia después. | `DurableWorkDispatcher` fuerza rotación Texto ↔ Media cada `Burst >= 2`. | **DigUp evita** atascar texto ligero detrás de PDFs/OCR. |
| **Procesamiento PDF** | `PDFKit` (macOS) / **PDFium (`CPDFium`)** en memoria en Windows/Linux; primeras 30 páginas primero. | `PdfTextCoordinator` (primeras páginas primero), pero `PdfMediaProcessor` intercala subprocesos Poppler + Windows OCR + `EmbedMedia`. | **Subprocesos + intercalado** frenan todo el pase textual. |
| **Motor `llama.cpp`** | C FFI (`CLlama`), `embedTexts` en lote, Vulkan/CUDA. | `Scout.exe --native-embedding-worker` (IPC binario), `MaxBatchInputs = 16`, `DefaultBatchBytes = 64 KiB`, Vulkan `b11671`. | IPC binario es sólido, pero faltan mega-lotes por tokens, *length-bucketing* y backend CUDA opcional. |
| **Persistencia de avance** | Commits incrementales agrupados en un almacén SQLite/FTS5. | **~15–20 transacciones SQLite WAL por cada documento** entre `work-graph.sqlite`, `semantic-jobs.sqlite` y `semantic-native-*.sqlite`. | **Principal cuello de botella oculto** en documentos de 1–3 chunks. |
| **Recuperación / búsqueda** | Vector exacto/SQLite. | `.sq8.cache` (`mmap`) + kernel AVX2/SSE2 `int8` + rescore `float32`. | **Scout es superior** en latencia de consulta. |

### 1.3 Causas raíz identificadas en el código de Scout

1. **Amplificación transaccional en SQLite (~15–20 transacciones por documento):**
   - Cada documento en `TextUnitExecutor` → `SemanticDocumentProcessor` → `DurableWorkGraph` → `SemanticJobStore` → `SemanticStore` → `SemanticEmbeddingCache` abre conexiones independientes (ejecutando `PRAGMA synchronous=NORMAL` y chequeo `SqlitePlannerStatistics.RefreshDue`), registra/reclama/completa etapas individuales (`observe`, `verify`, `extract`, `fts`, `embedding`, `publish`), actualiza `work_dispatch_lane`/`work_inference_lane` (`CrossDomainDispatcher`), escribe `semantic_job` (`Enqueue`/`Claim`/`BindInputPlan`/`Checkpoint`) y dispara triggers por fila (`scout_search_semantic_documents_*`, `scout_search_semantic_chunks_*`) al insertar vectores.
2. **Re-planificación completa cada 4 minutos:**
   - `WorkPassOptions.Automatic` (`MaxSelections = 512`, `TimeLimit = 4 min` en `WorkPassCoordinator.cs`) termina el pase y `IndexSemanticCore` reinicia de nuevo `TextWorkPlanner.PrepareAsync` (recorriendo en páginas de 128 los ~19k pendientes en `PrepareDeltaOrPendingAsync`) y `MediaWorkPlanner.PrepareAsync` (escaneando de cero los ~3.9k elementos multimedia en cada pase), más `graph.RefreshPlannerStatistics()`.
3. **Intercalado forzoso Texto ↔ Media y recarga del worker con `mmproj`:**
   - `DurableWorkDispatcher.NextCore` (`InferenceLane` con `Burst >= 2`) drena la ventana de texto de `WorkPassCoordinator.RunTextWindowAsync` para ejecutar unidades `Media` (`IndexPdfMedia` con Poppler + OCR + `EmbedMedia` sin pasar por `EmbeddingCoalescer`).
   - La primera llamada `EmbedMedia` de una sesión en `NativeSemanticEngineAdapter` retira el worker de solo texto y vuelve a arrancar el modelo cargando `mmproj-embeddinggemma-2-Q8_0.gguf`.
4. **Lotes pequeños sin empaquetado por longitud ni doble búfer:**
   - `EmbeddingCoalescer` limita a `MaxBatchInputs = 16` / `64 KiB` (`K = 4..8` docs) y `NativeLlamaApi.EmbedBatch` divide cualquier lote > `4088` tokens (`BatchTokens = 4096`) sin agrupar por longitud ni solapar preparación/tokenización del lote $N+1$ con la inferencia GPU del lote $N$.
5. **Acoplamiento al hilo UI (en `116f4a2`) y límites de proceso/WMI:**
   - La versión `116f4a2` todavía ejecutaba `SemanticUi` (`Dispatcher.Invoke`), `SemanticUiAsync(CheckResourceBudget)` y `RunningApps.Snapshot` (`MainModule`) en el hilo WPF (causando los 52 congelamientos que frenan al propio worker; ya mitigado parcialmente en el worktree local sin desplegar).
   - Además, `NativeWorkerBackend` fija un Job Object de `50%` CPU (`NormalWorkerCpuPercent = 50`) y `SemanticResourceProtection` consulta WMI cada 5 s, abortando el pase con pausa de 5 minutos (`AutomaticWorkPolicy.ResourceStopRetry`) ante cualquier pico transitorio.

---

## 2. Arquitectura objetivo: *Streaming GPU-First Pipeline*

### 2.1 Invariantes de producto que se mantienen intactos
- **Mismo modelo, dimensiones y contratos:** `256D` L2-normalizados, perfil `v2` (`1600/256` + `title: … | text: …`), `SemanticEmbeddingCache` por bytes exactos, `ContentAccessPolicy` y preservación de índices previos (`B1`–`B5`).
- **Cero UAC adicional y cero congelamientos UI:** todo el pipeline corre fuera del hilo `Dispatcher` de WPF y cede en <50 ms ante entrada interactiva del usuario (`IndexActivityGate` / `ResourceGovernor`).
- **Idempotencia ante cortes o pausas:** cualquier interrupción conserva todo el trabajo confirmado por época y reanuda sin duplicar vectores.

### 2.2 Diagrama de flujo propuesto

```mermaid
flowchart TB
    USN["NTFS USN / IndexStore / Delta log"] --> RAMQ

    subgraph PLAN["Planificador vivo en RAM O(delta)"]
        RAMQ["Colas por Tier:\nT0 Recientes (<24h) / Cambios\nT1 Texto, Código, Office, PDF-Text\nT2 PDF-Visual, OCR, Imágenes\nT3 Audio / Video (Whisper)"]
    end

    RAMQ -->|"Carril A (mientras T0/T1 > 0)"| READ["Reader + Chunker Pool (N hilos CPU)\nLotes de 64–128 docs"]
    READ --> CACHE["Batch Cache Probe\n1 SQL: WHERE input_hash IN (512)"]
    CACHE -->|"Misses"| PACK["Token-Packed Ring Buffer\nLength-bucketing + 4096/8192 tok\nDoble búfer CPU/GPU"]
    PACK --> GPUA["Worker GPU Texto Puro (sin mmproj)\nCUDA opcional / Vulkan base"]

    RAMQ -->|"Carril B (CPU prep paralela;\nGPU cuando T1 drene o en ráfagas)"| PREP["PDFium / OCR / FFmpeg Pool"]
    PREP --> GPUB["Worker GPU Multimodal (mmproj)"]

    GPUA --> COMMIT["Epoch Batch Committer\n1 transacción cada 64–128 docs o 2 s\nConexión persistente · 1 revision bump"]
    GPUB --> COMMIT
```

---

## 3. Los 6 algoritmos / componentes a implementar

### Propuesta 1 — Separación estricta de carriles (Texto/PDF-Text antes que Visual/OCR/AV)
- **Qué cambia:**
  - Sustituir el intercalado rígido `Burst >= 2` entre `Text` y `Media` en `DurableWorkDispatcher` / `WorkPassCoordinator` cuando exista backlog textual.
  - Ordenar por **Tiers**:
    - **Tier 0:** Archivos creados/modificados en las últimas 24 h (incluidas fotos o PDFs recientes) para frescura inmediata.
    - **Tier 1:** Documentos de texto, código, Office y el canal de texto digital extraído de PDFs (`pdf_text`), servidos por el **worker de texto puro** (sin `mmproj`, menor huella VRAM, cero recargas).
    - **Tier 2/3:** Renderizado visual PDF (`pdf_visual`), OCR selectivo (`pdf_ocr`) y timeline audio/video. La fase de extracción/render/OCR en CPU puede preparar insumos mientras Tier 1 usa la GPU, y el pase multimodal toma la GPU en bloques continuos al drenar Tier 1 (o cuando solo queden archivos de Tier 2/3).
- **Archivos afectados:** `src/Scout.Core/Trabajo/DurableWorkDispatcher.cs`, `src/Scout.Core/Trabajo/WorkPassCoordinator.cs`, `src/Scout.App/Semantica/SemanticSearch.cs`, `src/Scout.Core/Multimedia/MediaWorkPlanner.cs`.

### Propuesta 2 — *Epoch Batch Committer* (reducir ~20 transacciones/doc a 1 transacción por lote)
- **Qué cambia:**
  - Para unidades textuales pequeñas/medianas (`<= 8` chunks, configurable), crear una ruta rápida transaccional en lote (*bulk epoch*):
    - Omitir la creación/reclamación/completado individual de 6 nodos DAG (`observe`/`verify`/`extract`/`fts`/`embedding`/`publish`) y los checkpoints por fragmento.
    - Mantener **una conexión de escritura abierta por almacén** durante el pase (evitando re-ejecutar `PRAGMA` y `SqlitePlannerStatistics.RefreshDue` en cada operación).
    - Acumular en memoria los resultados de **64–128 documentos** (o **2 segundos** de ventana máxima, lo que ocurra primero) y persistir en **1 sola transacción `BEGIN IMMEDIATE`**:
      1. `SemanticStore.PutBatch(...)`: inserta documentos, `semantic_document_input` y `semantic_chunks` con `SqliteCommand.Prepare()`, borra `semantic_pending` si aplica y actualiza `semantic_search_revision` **1 vez por época** (deshabilitando triggers por fila en la ruta por lotes).
      2. `SemanticEmbeddingCache.PutBatch(...)`: inserta/actualiza LRU en una sola transacción por época.
      3. `SemanticJobStore.MarkCommittedBatch(...)`: actualiza `semantic_job` en lote.
  - Los documentos grandes (`> 32` chunks) y los quanta multimedia conservan el checkpoint granular actual.
- **Archivos afectados:** `src/Scout.Core/Semantica/SemanticStore.cs`, `src/Scout.Core/Semantica/SemanticJobStore.cs`, `src/Scout.Core/Semantica/SemanticEmbeddingCache.cs`, `src/Scout.Core/Semantica/SemanticDocumentProcessor.cs`.

### Propuesta 3 — Planificador vivo `O(delta)` en RAM (eliminar el re-escaneo de 4 minutos)
- **Qué cambia:**
  - Separar el **presupuesto de pausa/mantenimiento** (podar WAL cada ~4 min o cuando supere 8 MB, ceder a input en ms) del **ciclo de vida del plan**.
  - `TextWorkPlanner` y `MediaWorkPlanner` construyen las colas ordenadas en RAM una sola vez al iniciar la sesión de indexación; mientras `MetaIdentity`/`MoveIdentity`/`AccessIdentity` sigan vigentes, los deltas del diario USN (`MetadataChanges`) se inyectan directamente en la cola en RAM sin volver a recorrer 19k filas de `TextPlanningKnownEntriesPage` ni 3.9k archivos de `MediaPlanningPage`.
- **Archivos afectados:** `src/Scout.Core/Semantica/TextWorkPlanner.cs`, `src/Scout.Core/Multimedia/MediaWorkPlanner.cs`, `src/Scout.Core/Trabajo/WorkPassCoordinator.cs`, `src/Scout.App/Semantica/SemanticSearch.cs`.

### Propuesta 4 — *Mega-Batching* continuo con *Length-Bucketing* y Doble Búfer
- **Qué cambia:**
  - **Batch Cache Probe:** consultar `SemanticEmbeddingCache.Find` en bloques de 256–512 chunks en una sola lectura SQL antes de encolar al backend.
  - **Length-Sorted Token Packing:** en `EmbeddingCoalescer` y `NativeLlamaApi.EmbedBatch`, acumular una ventana de 128–256 chunks pendientes, ordenarlos por longitud estimada de tokens y empaquetar sub-lotes ajustados al presupuesto real de tokens (`BatchTokens = 4096` u `8192`) permitiendo `MaxSequences = 32..64` para fragmentos cortos (en lugar de cortar siempre a `16`).
  - **Doble búfer:** ejecutar tokenización y armado del lote $N+1$ (y persistencia del lote $N-1$) en paralelo con `llama_process` del lote $N$.
- **Archivos afectados:** `src/Scout.Core/Semantica/EmbeddingCoalescer.cs`, `src/Scout.Core/Semantica/SemanticResourceBudget.cs`, `src/Scout.App/Semantica/NativeWorkerBackend.cs`, `src/Scout.App/Semantica/NativeLlamaApi.cs`.

### Propuesta 5 — PDF nativo en memoria (PDFium) y extracción de texto previa al visual/OCR
- **Qué cambia:**
  - Separar claramente la extracción de texto digital PDF para que alimente **Tier 1** a máxima velocidad antes de invocar renderizado visual + `mmproj` + OCR.
  - Evaluar migración de Poppler CLI (`pdftotext`/`pdftoppm` vía `MediaVisualWorker`) a **PDFium embebido vía P/Invoke** (`pdfium.dll` fijado por SHA-256 en `semantic/runtime-lock.json`), eliminando el overhead de lanzar procesos y codificar/decodificar PNGs intermedios cuando se rendericen páginas en Tier 2.
  - Mantener el aislamiento ante PDFs corruptos en un worker persistente dedicado (para conservar la protección de fallos nativos documentada en Issue #2).
- **Archivos afectados:** `semantic/runtime-lock.json`, `src/Scout.Core/Pdf/PdfTextCoordinator.cs`, `src/Scout.App/VistaPrevia/Pdf/PdfIndexing.cs`, `src/Scout.App/Semantica/MediaVisualWorker.cs`.

### Propuesta 6 — Backend CUDA opcional para NVIDIA, autocalibración *AIMD* e *Idle Boost*
- **Qué cambia:**
  - **Runtime CUDA opt-in para NVIDIA:** conservar Vulkan como runtime base portable, y ofrecer en **Ajustes → Semántica → Modelos** (o detección automática con confirmación) la descarga verificada por SHA-256 de `ggml-cuda.dll` (`llama.cpp` CUDA x64) para GPUs NVIDIA (RTX 3060+), ganando ~15–30%+ en *prefill* y menor latencia por despacho frente a Vulkan.
  - **Autocalibración AIMD sin WMI bloqueante:** reemplazar el muestreo WMI GPU cada 5 s durante lotes de texto por una calibración rápida al inicio de sesión (`MaxSequences` 16 → 32 → 48 midiendo `tokens/s` y memoria del proceso) sin abortar con pausas de 5 minutos ante lecturas lentas de WMI.
  - **Idle Boost:** tras 30–60 s sin input de usuario (`GetLastInputInfo`) conectado a corriente (o en modo `Máximo rendimiento`), elevar dinámicamente el tope CPU del `ProcessResourceJob` del worker de `50%` a `85–90%`, regresando a `50%` en <50 ms ante cualquier tecla o movimiento de ratón.
  - **Cierre del desacoplamiento UI:** desplegar los cambios pendientes del worktree que retiran `SemanticUi`/`SemanticUiAsync` del bucle de indexación.
- **Archivos afectados:** `src/Scout.App/Semantica/SemanticEngineSession.cs`, `src/Scout.App/Semantica/NativeWorkerBackend.cs`, `src/Scout.App/Semantica/SemanticResourceProtection.cs`, `src/Scout.Core/Trabajo/ResourceGovernor.cs`.

---

## 4. Plan de implementación y criterios de verificación

| Fase | Alcance | Riesgo / Dependencias | Criterio de aceptación medible |
|---|---|---|---|
| **Fase 0 (Inmediata)** | Compilar y desplegar en Windows los fixes del worktree actual (`RecordSemanticProgressAndStatus`, `RunningApps` con `QueryFullProcessImageNameW`, `ConfigureAwait(false)`). | Muy bajo (código ya escrito en el worktree). | `0` bloqueos UI (`UiStallMonitor`) atribuibles al bucle semántico en 1 h de indexación. |
| **Fase 1 (Mayor salto C#)** | Propuestas 1, 2, 3 y 4: Carriles por Tier (Texto antes que Visual/OCR), *Epoch Batch Committer* (64–128 docs/tx), Plan vivo `O(delta)` y *Length-Bucketing* + doble búfer. | Medio; requiere validar equivalencia exacta `1e-6` de vectores y recuperación tras corte forzado en mitad de época. | Medir en RTX 3060 Laptop sobre el catálogo real `v2`: salto de `docs/min` en texto/código desde `~2 docs/min` a **>500–1,500+ chunks/min** (objetivo: ~19k docs en minutos) con `0` pérdida de idempotencia ante `Scout.exe --exit` / kill en medio de época. |
| **Fase 2 (Nativo + GPU)** | Propuesta 5 y 6: PDFium en worker aislado, `ggml-cuda.dll` descargable por SHA-256 para NVIDIA, autocalibración AIMD e *Idle Boost*. | Medio-Alto (binarios nativos fijados en `runtime-lock.json` y pruebas en hardware NVIDIA + AMD/Intel). | Comparativa reproducible `chunks/s` Vulkan vs CUDA en RTX 3060, estabilidad sin caídas en PDFs complejos y ausencia de degradación de latencia UI/búsqueda. |
