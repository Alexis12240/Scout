# Extracción Multimodal e Inferencia Semántica

Este documento explica cómo Scout extrae contenido de documentos, PDFs, imágenes, audio y video, y cómo ejecuta inferencia vectorial local sin depender de Python ni de servicios externos.

---

## 1. Pipeline de extracción por modalidad

```mermaid
flowchart LR
    Q["Cola prioritaria de extraccion\n(Nuevos/cambiados primero + Parallelismo gobernado)"]
    DOC["ContentReader + ExtractionCoordinator\n(TXT/Codigo/DOCX/ODT <=25 MiB)"]
    PDF_T["PdfTextCoordinator + PdfPageTextWorker\n(Poppler/PdfPig -> pdf-text.sqlite, primeras paginas primero)"]
    IMG["ImageMediaProcessor\n(<=16 MiB + Windows OCR)"]
    PDF_M["PdfMediaProcessor\n(pdf_text + pdf_visual + pdf_ocr + pdf_ocr_pending)"]
    AV["MediaTimelineProcessor\n(Ventanas <=60s + FFmpeg + WhisperWindowSession ASR)"]

    Q --> DOC
    Q --> PDF_T
    Q --> IMG
    Q --> PDF_M
    Q --> AV
```

### A. Texto, código y documentos de oficina (`ContentReader` + `ExtractionCoordinator`)
- Soporta texto plano, más de 40 extensiones de código fuente, DOCX y ODT (ZIP/XML acotado a 8 MiB por entrada interna y con DTD prohibido), con límite de archivo de 25 MiB y 500 000 caracteres.
- Se ejecuta con **lectores en paralelo acotados por `ResourceGovernor`**, priorizando los archivos recién creados o modificados (`ContinueExtractionAsync`) y permitiendo lectura durante barridos de catálogo.
- Si una reparación falla o devuelve vacío sobre una versión anterior válida, preserva el cuerpo previo confirmado (`IndexStore.Extraction`).

### B. Texto PDF y PDFs escaneados (`PdfTextCoordinator` + `PdfMediaProcessor`)
- **Canal de texto por páginas (`PdfTextCoordinator`):** cola acotada de 16 solicitudes, prioridad tipo DigUp (primeras páginas primero), cursor durable por lotes de 128 candidatos en `pdf-text.sqlite` (`PdfPageTextStore`).
- **Canal semántico y visual (`PdfMediaProcessor`):**
  - Mantiene canales separados: `pdf_text` (texto nativo), `pdf_visual` (renderizado de página vía Poppler o worker visual) y `pdf_ocr` (texto reconocido por `PersistentMediaWorker` / Windows OCR).
  - Un fallo, timeout o resultado `Partial`/`Unsupported`/`Skipped` de OCR **no bloquea** la publicación de `pdf_visual` ni de `pdf_text` ni frena las páginas siguientes: registra la página en `pdf_ocr_pending` con reintento a 30 minutos para repararla sin recalcular los vectores visuales ya confirmados.
  - `OcrLanguageChoice` (`ocr-v2` para imágenes) selecciona por página el reconocedor ganador entre todos los idiomas instalados del perfil en Windows en lugar de asumir el primer idioma del sistema.

### C. Imágenes, audio y video (`ImageMediaProcessor` + `MediaTimelineProcessor`)
- **Imágenes:** soporta formatos estándar y fotos móviles `.heic`, `.heif` y `.webp`; las fotos `.heic`/`.heif` se decodifican en software con `HeifImage` usando el `FFmpeg` fijado y verificado por SHA-256 (`8d323d4`), evitando el decodificador HEVC de Media Foundation y fallos de driver AMD (`atidxx64.dll`). Payload acotado a 16 MiB, clave por SHA-256 + perfil, cobertura `partial` si solo se representa un frame y publicación atómica con `PreparedSourceProof`.
- **Resguardo CPU/GPU en modelos (`fdd6126`):** `ModelCatalog` solo honra un modelo GPU-only cuando la ruta activa tiene GPU disponible; en rutas CPU retrocede automáticamente al mejor modelo CPU compatible hasta el incluido.
- **Audio y video:**
  - Avanza en ventanas temporales acotadas (`<= 60 s` y `<= 256` vectores por pasada, payload `<= 16 MiB`). Distingue cobertura examinada (`partial` en video muestreado) de cobertura semántica; el silencio confirmado avanza checkpoint sin inventar vectores.
  - **ASR local (`WhisperWindowSession` + `ModelCatalog`):** usa `whisper-cli.exe` (`whisper.cpp b5454` compilado de forma reproducible con **Vulkan**, `ggml-vulkan.dll`), decodificando en la GPU del motor semántico cuando existe Vulkan y con fallback automático a CPU (`c6fd8c8`). Incluye **Silero VAD v6.2.0** (`ggml-silero-v6.2.0.bin`), supresión de tokens no verbales (`whisper-window-v2`) y recorte seguro de timestamps por ventana (`1faeb09`).
  - **Catálogo de modelos descargables (`ModelCatalog` / `ModelStore` / `ModelsSettings`):** Scout incluye `whisper-base` integrado y permite descargar bajo clic explícito en **Ajustes → Semántica → Modelos** los modelos fijados por SHA-256 (`whisper-small-q5_1` para CPU, `whisper-large-v3-turbo-q5_0` para GPU) con descarga `.partial` reanudable y selección automática según el hardware (`ScoutSettings.SpeechModel`). Cada ventana se guarda en `TranscriptStore` (`transcripts.sqlite`) antes de la inferencia vectorial.

---

## 2. Motor de inferencia nativo (`llama.cpp` + `EmbeddingGemma 2`)

La edición normal de producción compila con `SCOUT_NATIVE_ONLY=true` (excluye `SemanticWorker.cs` / Python / PyTorch de ejecución normal).

| Componente | Especificación vigente |
|---|---|
| **Worker aislado** | `Scout.exe --native-embedding-worker` (`NativeWorkerBackend` ↔ `NativeLlamaApi`), protocolo binario en `stdio` con `EmbedBatch` multi-secuencia de hasta **32 entradas** (`eacf661`). |
| **Runtime fijado** | `llama.cpp b11671` Vulkan x64 (`semantic/runtime-lock.json`), verificado por SHA-256 antes de cargar. |
| **Modelo y proyector** | `embeddinggemma-2-Q8_0.gguf` (768D nativas → salida L2 normalizada de **256 dimensiones**) + `mmproj-embeddinggemma-2-Q8_0.gguf` para visión/audio. |
| **Segmentación textual actual** | `SemanticMath.Chunks`: `1600` caracteres / `256` de solape (límite `3600` bytes UTF-8), sensible a límites estructurales/código (`5faa18f`). Plan de entradas `text-chunks-v2-utf16-safe` con `InputTitle`. |
| **Timeouts y fallos** | Límites explícitos: inventario 20 s, arranque 90 s, petición 90 s. Los vencimientos lanzan `TimeoutException` (permite fallback a CPU en modo Auto), diferenciados de cancelación real (`ae730eb`). |

> **Nota sobre compatibilidad de índices:** los vectores FP32 de PyTorch (`semantic.sqlite`), los de perfiles nativos anteriores (`semantic-native-<sha>.sqlite`) y el perfil `v2` actual no se mezclan ni se migran automáticamente. Cada perfil tiene su propio archivo SQLite identificado por el SHA-256 completo del contrato (`SemanticEngineSession.NativeStorePath`). Los índices previos permanecen consultables en solo lectura (`d4e3a9d`, `53514df`).

---

## 3. Caché exacta, lotes y control de memoria/GPU

- **`SemanticEmbeddingCache`:** almacena entradas exactas (`SHA-256` del input preparado + verificación exacta de bytes + checksum del vector) dentro del `SemanticStore` con presupuesto lógico de **64 MiB** y expulsión LRU servida directamente desde el índice `rowid` (`a5e1b8d`).
- **`InferenceSessionOwner` y ciclo de vida:** serializa creación, reemplazo y retiro físico del worker. Libera la sesión automáticamente tras inactividad (60 s sin búsqueda ni indexación; 30 s si está pausada) y cuenta **Modern Standby** como suspensión real (`SuspendResumeNotification`).
- **Presupuesto de encode:** los lotes hacia el backend se acotan a `16` entradas / `64 KiB` solo para peticiones nuevas que requieren inferencia, sin bloquear la reutilización de bloques de hasta 64 chunks cacheados en archivos editados.
- **Política GPU (`a6fbabe`, `e2707f6`, `6a21741`):** el presupuesto GPU sigue la huella real observada al cargar el motor (`+512 MB` o `+25%`, nunca por debajo del mínimo configurado); la inferencia GPU textual no espera el slot CPU/disco y cede únicamente cuando hay presión o contención real de GPU. Las reglas puras de selección entre CPU, NVIDIA y Vulkan integrada están en [POLITICA_DISPOSITIVO_SEMANTICO.md](POLITICA_DISPOSITIVO_SEMANTICO.md).
