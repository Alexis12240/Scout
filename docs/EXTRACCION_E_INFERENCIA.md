# Extracción Multimodal e Inferencia Semántica

Este documento explica cómo Scout extrae contenido de documentos, PDFs, imágenes, audio y video, y cómo ejecuta inferencia vectorial local sin depender de Python ni de servicios externos.

---

## 1. Pipeline de extracción por modalidad

```mermaid
flowchart LR
    Q["Cola prioritaria de extraccion\n(Nuevos/cambiados primero + Parallelismo gobernado)"]
    DOC["ContentReader + ExtractionCoordinator\n(TXT/Codigo/DOCX/ODT <=25 MiB)"]
    PDF_T["PdfTextCoordinator + PdfPageTextWorker\n(Poppler/PdfPig -> index.sqlite.pdf-pages.sqlite, primeras paginas primero)"]
    IMG["ImageMediaProcessor\n(<=16 MiB + Windows OCR)"]
    PDF_M["PdfMediaProcessor\n(pdf_text + pdf_visual + pdf_ocr + pdf_ocr_pending)"]
    AV["MediaTimelineProcessor\n(Ventanas <=60s + FFmpeg + WhisperWindowSession ASR)"]

    Q --> DOC
    Q --> PDF_T
    Q --> IMG
    Q --> PDF_M
    Q --> AV
```

### A. Texto, código y documentos de oficina (`ContentReader` + `ExtractionCoordinator` + `RichDocumentStructure`)
- Soporta texto plano, más de 40 extensiones de código fuente y documentos Office (`.docx`, `.odt`, `.pptx`, `.xlsx`), con límite de archivo de 25 MiB, entradas ZIP/XML acotadas a 8 MiB y DTD prohibido, y salida de hasta 500 000 caracteres.
- **Extracción XML estricta (`office-xml-v1`, `3061658`):** `ContentReader` lee texto únicamente de los elementos de texto reales (`.docx` `<w:t>`/`<a:t>` omitiendo `w:drawing`/`w:pict`/`mc:Fallback`/`w:instrText`/`w:delText`/`*Pr`; `.odt` `<text:p>`/`<text:h>`/`<text:span>`/`<text:a>`; `.pptx` diapositivas en orden numérico `ppt/slides/slide*.xml` + notas en `ppt/notesSlides/notesSlide*.xml` como unidades `pptx_slide`; `.xlsx` `xl/sharedStrings.xml` + `xl/workbook.xml` + hojas `xl/worksheets/sheet*.xml` sin fórmulas como unidades `xlsx_sheet`). `CurrentVersion` sube selectivamente a `1` solo para Office (`.docx`/`.odt`/`.pptx`/`.xlsx`).
- `RichDocumentStructure.cs` expone modelos puros sin dependencias WPF (`WordDocumentModel`, `PresentationModel`, `WorkbookModel`) y `CodeSyntaxHighlighter` para los visores y tarjetas previas de `Scout.App`.
- Se ejecuta con **lectores en paralelo acotados por `ResourceGovernor`**, priorizando los archivos recién creados o modificados (`ContinueExtractionAsync`) y permitiendo lectura durante barridos de catálogo.
- **Reparaciones silenciosas, `IOException` y caché de bloqueo (`2e2c837`, `5824412`):** `PublishExtractionAsync` acepta resultados vacíos válidos mediante `IsValidEmptyRepair` (`no_speech_or_no_text`, `no_speech`, `no_audio_stream`, `asr_disabled`, `ocr_disabled`, `timeline_managed`, `file_limit`, `pixel_limit`, `pdf_encrypted`, `source_malformed`, `Unsupported`) registrándolos como `RetainedRepair` en `catalog_repair_attempt` en lugar de repetir `RepairFailed`, y preservando cuerpos previos válidos si existían. `IndexStore.RepairAttempts` (`StateDetails`/`PendingExtractionDetails`) clasifica nodos `dead_letter` y `retry` con `retry_at > now` como `Blocked`. Ante archivos bloqueados, `IndexStore.OpenExtractionSource` calcula backoff exponencial (`ComputeIoRetryBackoff`, `5 m .. 4 h`) y `ContinueExtractionAsync` memoriza tanto `dead_letter`/`retry` como `IOException` en `blockedExtractionSkips` hasta `retry_at`, mientras `ExtractionIdleBackoffPolicy` (`60 → 120 → 240 → 300 s`) frena turnos consecutivos con `ProcessedCount == 0` y `ContentExtractionMaintenance` limita avisos repetidos de `FailureLog` a intervalos de 30 min.

### B. Texto PDF y PDFs escaneados (`PdfTextCoordinator` + `PdfMediaProcessor`)
- **Canal de texto por páginas (`PdfTextCoordinator` + *Digital Burst*):** cola acotada de 16 solicitudes, prioridad tipo DigUp (primeras páginas primero), cursor durable por lotes de 128 candidatos en `index.sqlite.pdf-pages.sqlite` (`PdfPageTextStore`) y extracción rápida inicial en memoria (`ExtractInitialTextBurstAsync` en `PdfTextCoordinator` + `PdfIndexing.ExtractInitialPdfTextBurstAsync`).
- **Canal semántico y visual (`PdfMediaProcessor` + `PdfiumNative` opt-in):**
  - Mantiene canales separados: `pdf_text` (texto nativo), `pdf_visual` (renderizado de página vía PDFium in-memory opcional verificado por SHA-256 en `PdfiumNative` registrado en arranque por `[ModuleInitializer]`, Poppler o worker visual `Windows.Data.Pdf`) y `pdf_ocr` (texto reconocido por `PersistentMediaWorker` / Windows OCR).
  - Un fallo, timeout o resultado `Partial`/`Unsupported`/`Skipped` de OCR **no bloquea** la publicación de `pdf_visual` ni de `pdf_text` ni frena las páginas siguientes: registra la página en `pdf_ocr_pending` con reintento a 30 minutos para repararla sin recalcular los vectores visuales ya confirmados.
  - `OcrLanguageChoice` (`ocr-v2` para imágenes) selecciona por página el reconocedor ganador entre todos los idiomas instalados del perfil en Windows en lugar de asumir el primer idioma del sistema.

### C. Imágenes, audio y video (`ImageMediaProcessor` + `MediaTimelineProcessor`)
- **Imágenes:** soporta formatos estándar y fotos móviles `.heic`, `.heif` y `.webp`; las fotos `.heic`/`.heif` se decodifican en software con `HeifImage` usando el `FFmpeg` fijado y verificado por SHA-256 (`8d323d4`), evitando el decodificador HEVC de Media Foundation y fallos de driver AMD (`atidxx64.dll`). Payload acotado a 16 MiB, clave por SHA-256 + perfil, cobertura `partial` si solo se representa un frame y publicación atómica con `PreparedSourceProof`.
- **Resguardo CPU/GPU en modelos (`fdd6126`):** `ModelCatalog` solo honra un modelo GPU-only cuando la ruta activa tiene GPU disponible; en rutas CPU retrocede automáticamente al mejor modelo CPU compatible hasta el incluido.
- **Audio y video:**
  - Avanza en ventanas temporales acotadas (`<= 60 s` y `<= 256` vectores por pasada, payload `<= 16 MiB`). Distingue cobertura examinada (`partial` en video muestreado) de cobertura semántica; el silencio confirmado avanza checkpoint sin inventar vectores. Cuando restan `< 0.5 s` de duración (p. ej. `60.0 / 60.1 s`), `MediaTimelineProcessor.RunAsync` marca el elemento como completo (`Completed = Duration`, `Coverage = "complete"`, `53fef42`).
  - **ASR local (`WhisperWindowSession` + `SpeechTools` + `MediaIntegration`):** usa `whisper-cli.exe` (`whisper.cpp b5454` compilado de forma reproducible con **Vulkan**, `ggml-vulkan.dll`), decodificando en la GPU cuando existe Vulkan y con fallback automático a CPU (`c6fd8c8`). Desde `2e2c837`, la extracción léxica (`MediaIntegration.ConfigureMediaExtraction` + `SpeechTools.ConfigureLexical`/`SelectVulkanDevice`) también selecciona GPU Vulkan y el mejor modelo disponible en lugar de forzar `gpu: false` en CPU. Incluye **Silero VAD v6.2.0** (`ggml-silero-v6.2.0.bin`), supresión de tokens no verbales (`whisper-window-v2`) y recorte seguro de timestamps por ventana (`1faeb09`).
  - **Alcance y estado en reposo (`53fef42`):** `SemanticScopePolicy.documents` incluye `.pptx` y `.xlsx`; `StatusHealth` retiene `lastKnownEngineOnGpu` y `lastVerifiedTextProfile` cuando el worker semántico se retira a reposo y alinea los porcentajes/avisos de tarjetas a `settings.SemanticScope`.
  - **Poda de huérfanos multimedia (`2e2c837`):** `MultimodalStore.PruneAbsentPaths` (invocado desde `MediaWorkPlanner.RetireAbsentPathsAsync`, con cursor persistente en `media_prune_cursor`) limpia entradas de `media_documents`, `pdf_progress`, `media_timeline`, `media_units`, `pdf_ocr_pending`, `derived_revision` y `derived_source_proof` que ya no existen en `files`, conservando `media_cache`.
  - **Catálogo de modelos descargables (`ModelCatalog` / `ModelStore` / `ModelsSettings`):**
    - **Voz (`ModelCatalog.Speech`):** `whisper-base` integrado + descargas verificadas por SHA-256 (`whisper-small-q5_1` CPU, `whisper-large-v3-turbo-q5_0` GPU) con reanudación `.partial`. Cada ventana se guarda en `TranscriptStore` (`transcripts.sqlite`) antes de la inferencia vectorial.
    - **Embeddings GGUF (`ModelCatalog.Embedding`, `23cd574`):** mantiene `embeddinggemma-2-q8_0` integrado como predeterminado e incorpora 4 variantes HuggingFace fijadas por commit y SHA-256 (`embeddinggemma-2-bf16`, `embeddinggemma-300m-q8_0`, `nomic-embed-text-v1.5-q8_0`, `nomic-embed-text-v1.5-q4_k_m`) más selector de archivo GGUF local validado por `GgufInspector` (cabecera GGUF v2/v3, arquitectura, `embedding_length`/`embedding_length_out` entre `256` y `8192D`, cuantización y SHA-256 asíncrono).
    - **Reproceso semántico explícito (`23cd574`):** **Ajustes → Modelos** incluye la acción **«Reprocesar índice semántico (borrar vectores aprendidos)»** (`PreferencesApplication.ReprocessSemanticIndexAsync`), protegida por `ConfirmDialog.Ask`, que borra únicamente las bases vectoriales aprendidas, `semantic-jobs.sqlite`, nodos semánticos de `index.sqlite.work-graph.sqlite` y `text_planning_*` tras confirmación explícita del usuario e invoca `IndexSemantic()`, sin tocar catálogo, `settings.json` ni modelos.

---

## 2. Motor de inferencia nativo (`llama.cpp` + GGUF seleccionables)

La edición normal de producción compila con `SCOUT_NATIVE_ONLY=true` (excluye `SemanticWorker.cs` / Python / PyTorch de ejecución normal).

| Componente | Especificación vigente |
|---|---|
| **Worker aislado** | `Scout.exe --native-embedding-worker` (`NativeWorkerBackend` ↔ `NativeLlamaApi`), protocolo binario en `stdio` con `EmbedBatch` multi-secuencia de hasta **64 entradas** (`MaxBatchSize = 64`), reordenamiento interno por longitud ascendente en `NativeLlamaApi.EmbedBatch` (restaurando el orden original de vectores) y cuota dinámica de CPU vía `ProcessResourceJob.SetCpuPercent` (*Idle Boost*). |
| **Runtime fijado** | `llama.cpp b11671` Vulkan x64 (`semantic/runtime-lock.json`) + **aprovisionamiento automático CUDA en GPU NVIDIA (`RuntimeProvisioner`)**: si el equipo cuenta con GPU NVIDIA y `AutoProvisionCuda` está activo, descarga en segundo plano sin bloquear el arranque con Vulkan los zips fijados por SHA-256 `llama-b11671-bin-win-cuda-12.4-x64.zip` + `cudart-llama-bin-win-cuda-12.4-x64.zip` hacia `ScoutSettings.RuntimesDirectory\llama-b11671-cuda`, genera `cuda-manifest.json` y transiciona limpiamente vía `LlamaPinnedRuntime` (`SelectNvidiaDevice`). De forma análoga, `RuntimeProvisioner` puede extraer `pdfium-win-x64.tgz` (4,05 MB, SHA-256 fijado) si no vino empaquetado en `runtime\pdfium.dll` (también soportado en `runtime-lock.json` / `Prepare-Core01Runtime.py`). `NativeMediaTools`/`SemanticEngineSession`/`NativeMediaIntegration` resuelven `media-tools.json`, `speech-tools.json` y `mmproj` junto al modelo primero con fallback a `AppContext.BaseDirectory\runtime` (`23cd574`). |
| **Modelo y proyector** | Predeterminado `embeddinggemma-2-Q8_0.gguf` (768D nativas → salida L2 normalizada de **256 dimensiones**) + `mmproj-embeddinggemma-2-Q8_0.gguf` para visión/audio. `LlamaPinnedRuntime` verifica SHA-256 estricto para el integrado/catálogo y lee `NativeDimension` dinámicamente preservando **256D** en el índice (`23cd574`). |
| **Segmentación textual actual** | `SemanticMath.Chunks`: `1600` caracteres / `256` de solape (límite `3600` bytes UTF-8), sensible a límites estructurales/código (`5faa18f`). Plan de entradas `text-chunks-v2-utf16-safe` con `InputTitle`. |
| **Timeouts y fallos** | Límites explícitos: inventario 20 s, arranque 90 s, petición 90 s. Los vencimientos lanzan `TimeoutException` (permite fallback a CPU en modo Auto), diferenciados de cancelación real (`ae730eb`). |

> **Nota sobre compatibilidad de índices:** los vectores FP32 de PyTorch (`semantic.sqlite`), los de perfiles nativos anteriores (`semantic-native-<sha>.sqlite`) y el perfil `v2` actual no se mezclan ni se migran automáticamente. Cada perfil tiene su propio archivo SQLite identificado por el SHA-256 completo del contrato (`SemanticEngineSession.NativeStorePath`). Los índices previos permanecen consultables en solo lectura (`d4e3a9d`, `53514df`).

---

## 3. Caché exacta, lotes y control de memoria/GPU

- **`SemanticEmbeddingCache` y caché SQ8 `MemoryMappedFile` (`SemanticQuantizedCache`, `dd45355`):** `SemanticEmbeddingCache` almacena entradas exactas (`SHA-256` del input preparado + verificación exacta de bytes + checksum del vector) dentro del `SemanticStore` con presupuesto lógico de **64 MiB** y expulsión LRU servida directamente desde el índice `rowid` (`a5e1b8d`). Para búsqueda en catálogos grandes donde los vectores `float32` superan `searchCacheBudget`, `SemanticQuantizedCache` mantiene un sidecar `<db>.sq8.cache` (`MemoryMappedFile`, `0 MB` de heap gestionado, cuantización simétrica `sbyte` + escala `float`, desactivado si `searchCacheBytes == 0`), puntuado en paralelo con `scout_score_block_i8` antes de re-puntuar en `float32` exacto los top-K candidatos desde SQLite.
- **`InferenceSessionOwner` y ciclo de vida:** serializa creación, reemplazo y retiro físico del worker. Libera la sesión automáticamente tras inactividad (60 s sin búsqueda ni indexación; 30 s si está pausada; 90 s en modo `Ligero` vía `ResourceGovernor.SetPerformanceMode`) y cuenta **Modern Standby** como suspensión real (`SuspendResumeNotification`).
- **Presupuesto de encode (`EmbeddingCoalescer` + `AimdBatchTuner`):** agrupa unidades concurrentes hasta `MaxCoalescedBatchInputs = 64` / `MaxCoalescedBatchBytes = 256 KiB` modulados por `AimdBatchTuner` (`8..64` secuencias en `GpuAutotuner.cs`, incremento aditivo y retroceso multiplicativo ante presión GPU `> 80 %` o caída de rendimiento) con *Length-Bucketing* respecto a la cabeza FIFO, `PauseProducer()`, watchdog `DefaultFlushDelay = 2 s` (`e4b283f`) y `SemanticEpochCommitter` para commits por época en documentos cortos (`<= 8` chunks).
- **Rearme de `dead_letter` recuperables (`2e2c837`):** `DurableWorkGraph.RearmRecoverableDeadLetters(string buildStamp)` (en `TextWorkPlanner`, `MediaWorkPlanner` e `IndexStore.ContinueExtractionAsync`) re-arma una sola vez por compilación los nodos `dead_letter` recuperables (`resume-at-checkpoint`, `repair-failed`, `media-unit-failed`) a `ready` (`attempts = 0`).
- **Política GPU (`a6fbabe`, `e2707f6`, `6a21741`, Fase 2):** el presupuesto GPU sigue la huella real observada al cargar el motor (`+512 MB` o `+25%`, nunca por debajo del mínimo configurado); `SemanticResourceProtection` exige muestra GPU confirmada (`resourceGpuSampleConfirmed`) antes de disparar abortos `SemanticResourceBudgetException` por fallos/timeouts de WMI; la inferencia GPU textual no espera el slot CPU/disco y cede únicamente cuando hay presión o contención real de GPU. Las reglas puras de selección entre CPU, NVIDIA y Vulkan integrada están en [POLITICA_DISPOSITIVO_SEMANTICO.md](POLITICA_DISPOSITIVO_SEMANTICO.md).
