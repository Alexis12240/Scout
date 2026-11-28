# Arquitectura interna de Scout

Este documento describe la arquitectura real implementada en Scout (`0.13.40-alpha.20261128`, commit `ddf8cd9`) frente a la especificación objetivo de [Scout_plan.pdf](especificacion/Scout_plan.pdf).

---

## 1. Fronteras de procesos y separación de privilegios

Scout separa la interfaz de usuario (siempre sin elevar) de los componentes que requieren acceso privilegiado y de los workers de cómputo pesado o códecs nativos:

```mermaid
flowchart TB
    subgraph ELEV["Procesos Privilegiados Separados"]
        KB["Scout.KeyBridge (RID 12288, Program Files/Scout Keyboard)\nlauncher.rs 9 KiB -> hook bajo + RegisterHotKey F13-F24"]
        SVC["Scout.Ntfs.Service (SYSTEM, SCM, ACL restringida)\nBrokerServer + scout_identity.dll (ioctl V2 MFT/USN)"]
    end

    subgraph APP["Proceso Principal UI - Scout.exe (RID 8192, Permisos Normales)"]
        WPF["Scout.App (WPF, WebView2, NAudio, MascotView, Visores)"]
        CORE["Scout.Core (Supervisores, 6 Coordinadores, Scheduler DAG, Stores SQLite)"]
        WPF <--> CORE
    end

    subgraph WORKERS["Subprocesos Worker Aislados (Permisos Normales)"]
        W_EMB["Scout.exe --native-embedding-worker\n(llama.cpp b11671 Vulkan/CPU + EmbeddingGemma 2 Q8 + mmproj)"]
        W_PDF["Scout.exe --pdf-text-worker\n(Poppler 26.09.0 / PdfPig 0.1.9)"]
        W_VIS["Scout.exe --media-visual-worker --server\n(Pipe persistente: FFmpeg/ffprobe + decodificadores)"]
        W_OCR["Scout.exe --media-ocr-worker --server\n(Pipe persistente: Windows OCR)"]
        W_ASR["whisper-cli.exe (whisper.cpp b5454 + ggml-base.bin + Silero VAD en a54aa93)"]
    end

    KB -->|"Protocolo 4 (WM_HOTKEY + AllowSetForegroundWindow)"| WPF
    CORE <-->|"Named Pipe autenticado (SID/PID/SCM + impersonacion)"| SVC
    CORE <-->|"IPC binario stdio (EmbedBatch <=32)"| W_EMB
    CORE <-->|"IPC acotado"| W_PDF
    CORE <-->|"Pipe persistente"| W_VIS
    CORE <-->|"Pipe persistente"| W_OCR
    CORE <-->|"CLI temporal por ventana"| W_ASR
```

| Proceso / Binario | Nivel de privilegio | Responsabilidad exacta |
|---|---|---|
| `Scout.exe` (`Scout.App`) | Usuario normal (`RID 8192`) | Ventana WPF (`WindowFrame` Win32 + `WindowMaterial` cacheado), bandeja, vistas (`PreviewView` con Word/PPTX/XLSX/código/PDF/multimedia, `HtmlPreview`, `StorageView`, `StatusView` + `StatusHealth`, `PreferencesWindow`, `ModelsSettings`, `UpdaterWindow`), iconografía externa `UiIcons` (`Lucide`/`Tabler`/`Menu`), monitor de freezes `UiResponsiveness`, lector USN estándar (`UnprivilegedNtfsJournal`), `scout_identity.dll` (identidad + kernel SIMD `#![no_std]`) y adaptadores hacia `Scout.Core`. |
| `Scout.KeyBridge.exe` + `launcher.rs` | Elevado interactivo (`RID 12288`, sin `Scout.Core`, sin red) | Captura física de tecla `Win` sola / `Win+E`, reserva canal `F13-F24` y otorga permiso real de primer plano a `Scout.App`. |
| `Scout.Ntfs.Service.exe` + `scout_identity.dll` | Servicio Windows (`SYSTEM`, **opt-in** avanzado) | Lectura avanzada de MFT (`FSCTL_ENUM_USN_DATA`), diario USN (`FSCTL_READ_USN_JOURNAL`) e identidad física por handle bajo impersonación del usuario llamador. |
| `--native-embedding-worker` | Usuario normal (subproceso) | Aísla `llama.cpp` (carga GGUF + proyector multimodal + Vulkan/CPU) para que un fallo nativo no tire la interfaz. |
| `--pdf-text-worker`, `--media-visual-worker`, `--media-ocr-worker`, `whisper-cli.exe` | Usuario normal (subprocesos) | Aíslan Poppler, FFmpeg, OCR de Windows y `whisper.cpp` (Vulkan/CPU + Silero VAD) evitando conflictos D3D con WPF (p. ej. `atidxx64.dll`). |
| `Scout.Setup.exe` | Usuario normal (eleva UAC en `--prepare-keyboard` o `--install-ntfs` opt-in) | Motor transaccional `Scout.Setup.Core`: instala, actualiza (`--update`), repara y desinstala validando manifiestos SHA-256 sin solicitar UAC NTFS al instalar/arrancar. |

---

## 2. Capas de `Scout.Core` y separación respecto a WPF

`Scout.Core` compila para `net10.0` sin dependencias de WPF. La migración de lógica desde `MainWindow` hacia `Scout.Core` y clases dedicadas de `Scout.App` cubre:
- **En `Scout.Core`:** `SearchCoordinator`, `CatalogCoordinator`, `ExtractionCoordinator`, `PdfTextCoordinator`, `InferenceCoordinator`, `InferenceSessionOwner`, `PersistenceCoordinator`, `MaintenanceCoordinator`, `WorkRecoveryCoordinator`, `MediaRelocationMaintenance`, `WorkPassCoordinator`, `CrossDomainDispatcher`, `DurableWorkDispatcher`, `DurableWorkGraph`, `BackendOrchestrator`, `ResourceGovernor`, `CoordinatorHealthSupervisor`, `BackgroundMaintenanceSupervisor`, `AutomaticWorkPolicy`, `IndexActivityGate`, `MaintenancePollPolicy`, `TextWorkPlanner`, `TextUnitExecutor`, `MediaWorkPlanner`, `MediaUnitExecutor`, `ImageMediaProcessor`, `PdfMediaProcessor`, `MediaTimelineProcessor`, `LauncherSelection`, `SearchQuery`, `HybridSearch`, `Ranking`, `QuickCalculator`, `WindowsSystemCommands`, `QuickToggles`, `WindowLayoutMath`, `StorageCompactionPolicy`, `Updates.*`.
- **En `Scout.App` (capa delgada de presentación y adaptadores):**
  - Estado de UI extraído de `MainWindow`: `LauncherSurface`, `LauncherQueryPlan`, `LauncherBestMatchRow`, `ResultPublisher`, `ResultRefreshScheduler`, `HotkeyRegistrations`, `BackgroundStart`, `IdleCadence`, `QuickSettings`, `ShortcutRepair`, `ScoutHealth`, `DiagnosticEventLog`, `UiIcons`.
  - Adaptadores hacia el SO y workers: `SearchDocumentSources`, `CatalogIntegration`, `FileChangeJournal`, `NativeMediaIntegration`, `NativeWorkerBackend`, `PersistentMediaWorker`, `SuspendResumeNotification` (en `a54aa93`), `PublicUpdateChannel`, `RenderRecovery`, `FailureLog`.

---

## 3. Supervisión, salud y control de recursos

```mermaid
flowchart TD
    BO["BackendOrchestrator\n(Admision por carriles + BackendActivityScope)"]
    RG["ResourceGovernor + GpuContention + SemanticProcessBudget\n(Limite GPU sigue huella real del modelo al cargar)"]
    CHS["CoordinatorHealthSupervisor\n(Salud tipada por componente y 7 fronteras derivadas)"]
    BMS["BackgroundMaintenanceSupervisor\n(6 dominios: ContentHash, MftContinuation, PdfIndexing,\nStorageCompaction, MediaRelocation, NtfsRuntime)"]
    AWP["AutomaticWorkPolicy + IndexActivityGate\n(Idle/Scheduled/Running/WaitingRetry + reintento 1/2/4/8m)"]
    MPP["MaintenancePollPolicy\n(Backoff 2/4/8/16/32/60s; fallos 30s)"]

    BO --> RG
    BMS --> MPP
    AWP --> BO
    BO --> CHS
```

### Contratos clave de coordinación
- **Carriles prioritarios (`BackendOrchestrator`):** `Query` y `Metadata` nunca quedan bloqueados detrás de barridos de descubrimiento o extracción. La inferencia GPU de texto no espera innecesariamente al slot de CPU/disco (`e2707f6`) y continúa mientras el usuario teclea salvo contención real de GPU (`6a21741`).
- **Rampa dinámica en reposo (`ResourceGovernor`, `94086b1`):** en reposo sostenido (`SustainedIdleRampDuration = 30 s`) escala de forma progresiva la lectura/escritura (`IdleReadBytesPerSecond = 96 MiB/s` → `SustainedIdleReadBytesPerSecond = 256 MiB/s`, `IdleWriteBytesPerSecond = 24 MiB/s` → `64 MiB/s`), el tamaño de lote (`BatchSize 8 → 16`) y el paralelismo (`MinIdleParallelism 2 → MaxIdleParallelism 4`), modulados por margen de CPU (`CpuHeadroomSoftThreshold = 0.35`). `NotifyInput()` cae de inmediato a `ActiveYieldingPolicy` reiniciando el crédito de ráfaga previo.
- **Scoring SIMD nativo y paralelo (`94086b1`):** `NativeIdentity` expone `scout_score_block_f32` (`native/scout_identity/src/scoring.rs`, `#![no_std]`, despacho `CPUID`/`OSXSAVE` entre `AVX2+FMA`, `AVX2` y `SSE2`) con fallback a `Vector<float>`. `SemanticStore.SearchCore` ejecuta `Parallel.For` lock-free por bloque cuando `totalVectors > 8192` (`BlockRows * 2`).
- **Salud supervisada (`CoordinatorHealthSupervisor`):** distingue `Defer` (conflicto de revisión/epoch o cancelación) de `Failed` (error real de SQLite, I/O o contrato inválido de vectores). Supervisa búsqueda (nombres/léxico/semántica), inferencia, persistencia de catálogo y **7 fronteras derivadas** (`checkpoint` textual, publicación vectorial, caché multimedia, imagen, página PDF, intervalo temporal y transcripción).
- **Resiliencia automática (`AutomaticWorkPolicy`):**
  - Mínimo 10 s entre inicios automáticos; cola sin candidatos hace backoff `30 → 60 → 120 → 240 → 300 s`.
  - Parada por presupuesto (`SemanticResourceBudgetException`) programa reintento automático a los **5 minutos** (`ResourceStopRetry`).
  - Fallos de pasada (`c66d080`) reintentan automáticamente tras **1, 2, 4 y 8 minutos** (límite de 5 fallos consecutivos antes de pausar para revisión) y quedan registrados en `app-failures-v1.jsonl`.

---

## 4. Los 6 coordinadores y el Scheduler DAG durable

| Coordinador | Propiedad exacta | Conexión productiva |
|---|---|---|
| **`SearchCoordinator`** | Generaciones de consulta, cancelación cooperativa con drenaje físico de lectores, canales `Names`/`Lexical`/`Semantic`, refresco sin re-inferencia (`RefreshDocumentsAsync` + `SavedSemanticQuery`). | `MainWindow` → `SearchDocumentSources` |
| **`CatalogCoordinator`** | Mailboxes de metadatos/descubrimiento, generaciones de acceso, `ConfigureAccessAsync` (retira y drena antes de cambiar raíces/exclusiones), `CatalogRefreshPolicy`, `NtfsChangePump`, `ScopedMftDiscovery`, `MftDiscovery` (con fallback a Win32 ante `NotSupportedException` de `UnprivilegedNtfsJournal`, `2e2c837`). | `CatalogIntegration` + `FileChangeJournal` |
| **`ExtractionCoordinator` + `PdfTextCoordinator`** | Extracción gobernada paralela de cuerpos (`ContentReader` + `RichDocumentStructure`), cola acotada de 16 solicitudes para texto PDF, cursor durable de 128 candidatos, prioridad a archivos nuevos/cambiados y caché `blockedExtractionSkips` en `ContinueExtractionAsync`. | `IndexStore.Extraction` + `PdfIndexing` + `ContentExtractionMaintenance` |
| **`InferenceCoordinator` + `InferenceSessionOwner`** | Runtime de sesión de modelo, cola acotada por requests/bytes, validación de perfil y vectores `256D` (incluyendo GGUF seleccionables/locales validados con `GgufInspector`, `23cd574`), creación/reemplazo/retiro serializado y política idle (60 s sin actividad, 30 s pausado). | `SemanticEngineSession` + `NativeWorkerBackend` |
| **`PersistenceCoordinator`** | Commits CAS de extracción y fronteras idempotentes con `PreparedSourceProof` calculado fuera del lock de SQLite. | `IndexStore` + stores derivados |
| **`MaintenanceCoordinator` + `WorkRecoveryCoordinator` + `MediaRelocationMaintenance`** | Reconciliación de snapshots de diario con watermark durable, recuperación de integridad tras gaps USN, reconciliación de jobs/recibos (`SemanticJobStore.ReconcilePublished`), poda acotada por cursor (`MultimodalStore.PruneAbsentPaths` vía `MediaWorkPlanner.RetireAbsentPathsAsync`), revisión histórica `LegacyDerivedReview` y reubicación verificada por SHA-256. | `BackgroundMaintenanceSupervisor` + `DurableWorkGraph` |

### Despacho compartido (`CrossDomainDispatcher` + `WorkPassCoordinator` + `DurableWorkGraph`)
- **`CrossDomainDispatcher` (`DomainWorkTurn`):** arbitra turnos entre *Text*, *Media*, *Extraction*, *Catalog Discovery* y *Maintenance* con aging de 5 s y exclusión por fuente, sin duplicar leases.
- **`EmbeddingCoalescer` y ventana `K = 4..8` (`WorkPassCoordinator`):** agrupa peticiones continuas de unidades textuales concurrentes en lotes mixtos (<= `16` entradas y tope `MaxBatchBytes` sobre bytes UTF-16 respetando `SemanticResourceBudget.DefaultBatchBytes`, despachando una solicitud individual si ya llena el límite, `2e2c837`) dentro de un único turno de inferencia sin partir solicitudes y conservando checkpoints/leases independientes por documento.
- **`WorkPassCoordinator`:** posee el bucle único de selección sobre `DurableWorkDispatcher` (`ReadyWork` / `NextForDispatch`) sirviendo unidades consecutivas desde una ventana ordenada de candidatos (`38f6b5d`). En pasada automática admite hasta `512` selecciones o `4 min` antes de replanificar y cede por entrada del usuario; en pasada manual drena hasta vaciar o ceder por pausa/consulta.
- **`DurableWorkGraph` (`work-graph.sqlite`):** nodos (`work_node`), dependencias (`work_edge`), fuentes (`work_source`), outbox/recibos (`work_outbox`) y propietarios (`work_owner` registrados perezosamente solo al hacer `Claim` con `PID + StartTime`, purgando huérfanos en lotes de hasta 128). Las búsquedas de mantenimiento consultan en WAL sin `writer lock` y eliminan en transacciones cortas (`6c08083`). `RearmRecoverableDeadLetters(string buildStamp)` (`2e2c837`) registra `dead-letter-rearm:<buildStamp>` en `work_scheduler_meta` y re-arma una sola vez por compilación los `dead_letter` recuperables en `embedding`/`media`/`extract` sin tocar fallos de I/O o acceso.

---

## 5. Límites conocidos respecto a `Scout_plan.pdf`

- Catálogo y mantenimiento participan en `CrossDomainDispatcher`, pero no todas sus tareas internas son nodos homogéneos de `DurableWorkGraph`.
- Las operaciones de escritura siguen manteniendo fronteras atómicas por almacén SQLite + reconciliación durable por recibos (`work_outbox`, `SemanticJobStore`), no una transacción distribuida única entre todas las bases.
- `MainWindow` todavía conserva la composición visual WPF, ventanas auxiliares y parte de la orquestación de ciclo de vida de aplicación.
