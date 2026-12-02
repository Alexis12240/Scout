# Estado actual de Scout

**Corte:** 2 de diciembre de 2026.  
Este documento reemplaza al antiguo `RETOMAR_EN_CODEX.md` y centraliza la situación real entre la instalación local, GitHub y las ramas de trabajo activas.

---

## 1. Mapa de versiones y ramas

| Entorno / Rama | Versión / Commit | Fecha | Estado |
|---|---|---|---|
| **`origin/main`** (y esta rama integrada) | `0.13.42-alpha.20261202` (`dd45355`) | 02-dic-2026 | Integra sobre `0.13.41` (`e4b283f`) cuatro bloques verificados: vista previa nativa de Explorer (`IPreviewHandler` out-of-proc + `IShellItemImageFactory`, `b3b8f52`), eliminación de prewarm/fuga WebView2 + gracia de arranque + poda WAL/anti-giro extracción (`5824412`), protección BestMatch + iconos instantáneos + coherencia `SemanticScope`/`StatusHealth` + modos `Ligero`/`Automático`/`Máximo rendimiento` (`53fef42`) y búsqueda instantánea con `NameIndexCache` + kernel SIMD `int8` + caché SQ8 mmap (`dd45355`). |
| **Instalado actualmente en Windows** (`%LOCALAPPDATA%\Programs\Scout`) | `0.13.41-alpha.20261128` (`e4b283f`) | 28-nov-2026 | Telemetría en vivo detectó latencia Stage 0/Stage 2 en catálogo grande (`37k` archivos, `574k` vectores), prewarm WebView2, WAL de `204 MB` y giros de extracción `ProcessedCount=0`; todos atendidos en `0.13.42` (`dd45355`), pendiente de desplegar. |
| **Canal público (`Alexis12240/Scout-releases`)** | `v0.13.12-alpha.20261116` (`3772946` / `f262661`) | 16-nov-2026 | Última release Preview publicada con feed firmado RSA-PSS. |

---

## 2. Qué está integrado en `main` (`0.13.12` → `dd45355` / `0.13.42-alpha.20261202`)

1. **Separación WPF → `Scout.Core` y localización unificada (`translations.json`):**
   - Extracción de estado y políticas fuera de `MainWindow` hacia `LauncherSurface`, `LauncherQueryPlan`, `LauncherBestMatchRow`, `ResultPublisher`, `ResultRefreshScheduler`, `HotkeyRegistrations`, `BackgroundStart`, `IdleCadence`, `QuickSettings` y `ShortcutRepair`.
   - Base única canónica [`src/Scout.Core/Localization/translations.json`](../src/Scout.Core/Localization/translations.json) (`1593` claves `es-MX`/`en-US`) sincronizada con `UiStrings.cs` y [TRADUCCIONES.md](TRADUCCIONES.md) vía `Scout.Build sync-translations`, compartida entre `Scout.Core`, `Scout.App`, `Scout.Setup` y `Scout.KeyBridge` y verificada por `Scout.Localization.Checks` (`68/68`).
   - Iconografía vectorial externa unificada (`Lucide.xaml`, `Tabler.xaml`, `Menu.xaml`, `73` iconos 24×24) resuelta vía `UiIcons.cs` sin depender de glifos `Segoe MDL2 Assets` en `Scout.App`, y depuración de textos largos/técnicos en `translations.json`.
   - Tablas tipadas `UiIdentifiers` cubiertas sin pérdida de compatibilidad en `settings.json` / favoritos / historial (`ResultGroups.Label` completo para `FileNames`, `FilePaths`, `ContentMatches`, `Libraries`; `SemanticModes` mapeando `Economico`/`Equilibrado`/`Máximo rendimiento` a `Ligero`/`Automático`/`Máximo rendimiento`).
   - Eliminación de 7 APIs heredadas sin consumidores en `Scout.Core`.
2. **Búsqueda instantánea, protección BestMatch y visores nativos Office (`b3b8f52`, `53fef42`, `dd45355`):**
   - **Stage 0 en RAM (`NameIndexCache` + `IndexStore`, `dd45355`):** índice compacto de nombres/rutas en memoria (invalidado por `catalog_metadata_generation` / `catalogMetadataRevision`) que resuelve `SearchNames` y búsqueda por extensión en milisegundos sin escanear `files.body` ni usar UDFs SQLite, con `ClearMemoryCaches()` disponible.
   - **Caché semántica SQ8 `MemoryMappedFile` + kernel SIMD `int8` (`SemanticQuantizedCache` + `scout_score_block_i8`, `dd45355`):** cuando los vectores `float32` superan `searchCacheBudget` (manteniendo `searchCacheBytes: 0` en streaming puro), genera/reutiliza `<db>.sq8.cache` mapeado en memoria (`0 MB` de heap gestionado), puntúa en bloques paralelos vía AVX2/SSE2 `int8` y re-puntúa en `float32` exacto únicamente los top-K candidatos desde SQLite.
   - **Best Match protegido e iconos sin parpadeo (`53fef42`):** prioridad explícita de comandos de sistema (`hiber`, `reini`, `apag`, `bloq`, `susp`, etc.) y apps fuertes en `LauncherSelection.BestMatch` y `ResultPublisher.Plan` para evitar que resultados tardíos de documentos roben el índice `0`; `AsyncIconCache.TryGetCached` + `FileIcons.TryGetCached` (`workers=4`) + precalentamiento acotado de iconos en `AppDiscovery.RefreshApps`.
   - **Vista previa nativa Windows Explorer (`ShellPreviewHost` + `ShellThumbnailLoader`, `b3b8f52`):** host `HwndHost` fuera de proceso (`CLSCTX_LOCAL_SERVER`) para `IPreviewHandler` en `.docx`/`.doc`/`.odt`/`.xlsx`/`.xls`/`.pptx`/`.ppt` con descarga inmediata al cerrar y botón para alternar entre vista visual y coincidencias; miniaturas vía `IShellItemImageFactory` en `Previews.cs`, conservando los visores enriquecidos locales (`RichDocumentStructure`, `CodeSyntaxHighlighter`) y tarjetas mini con píldoras (`Diapositiva N`, `Hoja X`, `Sección`, `Código · línea N`).
   - **Coherencia de alcance/estado y modos de rendimiento (`53fef42`):** `.pptx`/`.xlsx` en `SemanticScopePolicy.documents`, cierre limpio de `MediaTimelineProcessor` cuando faltan `< 0.5 s`, retención en `StatusHealth` de GPU/perfil verificados en reposo para evitar falsos avisos de modelo de voz, alineación de tarjetas a `settings.SemanticScope` y `ResourceGovernor.SetPerformanceMode` conectado de punta a punta a `Ligero`/`Automático`/`Máximo rendimiento`.
3. **Contención de RAM, WAL, CPU en reposo y arranque diferido (`5824412`, `e4b283f`):**
   - **WebView2 bajo demanda y teardown tras inactividad (`5824412`):** eliminado el prewarm al arrancar; al salir de modo web/ocultar se suspende (`TrySuspendAsync`) y tras 3 minutos inactivo libera `browser` y `SharedWebEnvironment`.
   - **Gracia de arranque `--background` (45 s) y recorte en bandeja (30 s):** `BackgroundBootGracePolicy` difiere los bucles pesados de `updateTimer` tras iniciar oculto (cancelable al instante por interacción del usuario) y `MainWindow` recorta el *working set* (`GC.Collect(2, Optimized)` + `SetProcessWorkingSetSizeEx`) tras 30 s oculto en reposo manteniendo calientes las cachés de búsqueda.
   - **Poda WAL y freno a giros de extracción (`5824412`, `e4b283f`):** `CompactBloatedWorkGraph` + `PruneConfirmedOutboxCore` + `DerivedRetention.CheckpointWalIfNeeded` (`TRUNCATE` >= 8 MB con fallback `PASSIVE`), `ExtractionIdleBackoffPolicy` (`60→120→240→300 s` cuando `ProcessedCount == 0`), backoff exponencial `IOException` (`5m..4h`) cacheado en `blockedExtractionSkips`, ruptura del deadlock `PauseProducer()` en `EmbeddingCoalescer` y conteo exacto por perfil activo en `SemanticJobStore.ActivitySummary`.
3. **Motor semántico, voz Vulkan y catálogo de modelos (`ModelCatalog` — `2e2c837`, `23cd574`):**
   - `NativeWorkerBackend` con IPC binario y `EmbedBatch` multi-secuencia (<= 32); distinción `TimeoutException` vs cancelación; presupuesto GPU ajustado a la huella real y `AutomaticWorkPolicy` con reintentos automáticos (`1/2/4/8 min`) y registro en `app-failures-v1.jsonl`.
   - **Modern Standby:** detección mediante `PowerRegisterSuspendResumeNotification` (`3a6f448`).
   - **ASR Vulkan + Silero VAD (`whisper-window-v2`):** `whisper.cpp b5454` compilado con Vulkan (`ggml-vulkan.dll`), decodificación en GPU con fallback automático a CPU (`c6fd8c8`), selección Vulkan también en extracción léxica (`SpeechTools.ConfigureLexical`/`SelectVulkanDevice` + `MediaIntegration`, `2e2c837`), supresión de tokens no verbales + `ggml-silero-v6.2.0.bin` (`a54aa93`), recorte seguro de timestamps (`1faeb09`) y OCR multi-idioma por página (`OcrLanguageChoice`, `ocr-v2` para imágenes).
   - **Página Ajustes → Semántica → Modelos (`ModelsSettings` / `ModelCatalog`, `23cd574`):** modelos ASR fijados por SHA-256 (`whisper-base` integrado, `whisper-small-q5_1` CPU, `whisper-large-v3-turbo-q5_0` GPU) y **modelos GGUF de embeddings** (`ModelCatalog.Embedding`: `embeddinggemma-2-q8_0` integrado + 4 variantes HF fijadas por SHA-256), selector de archivo GGUF local validado por `GgufInspector` (cabecera v2/v3, 256–8192D) conservando índice de `256D`, resolución segura de `media-tools.json`/`speech-tools.json`/`mmproj` hacia `runtime/`, y acción confirmada (`ConfirmDialog.Ask`) **«Reprocesar índice semántico (borrar vectores aprendidos)»** (`ReprocessSemanticIndexAsync`).
4. **NTFS sin elevación por defecto, SQLite sin bloqueos y compactación:**
   - `UnprivilegedNtfsJournal` (`ba100c0`, `4e0ca90`): lee el diario USN como usuario estándar (`FSCTL_READ_UNPRIVILEGED_USN_JOURNAL` + `OpenFileById`), eliminando los diálogos UAC en instalación, reparación y arranque NTFS; `MftDiscovery.SeedCore` captura `NotSupportedException` para caer limpiamente a Win32 (`2e2c837`); el servicio `Scout.Ntfs.Service` (enumeración MFT) queda como opción avanzada *opt-in*.
   - Retiro `A1`/`A1b` de planes obsoletos del grafo, retención `A3`/`A4` de payloads de servicio/teclado, `auto_vacuum=INCREMENTAL` + compactación `A5`/`A5b`, lecturas WAL sin `writer lock` (`7f82240`, `104fc1e`, `6c08083`), LRU por `rowid` (`a5e1b8d`), índice `catalog_revision_content(content_id)` (`8455bdb`) y confirmación de borrado de árboles por ancestro (`ConfirmedMissing`).

### Verificación post-integración (`0.13.42` `dd45355`, perfil aislado)
- **Compilación, Rust y traducciones:** `cargo test --manifest-path native/scout_identity/Cargo.toml` `12/12` (`scoring::tests::i8_*`, tiers SIMD, oráculo f64 y `ntfs::tests::*`); `Scout.Build native` OK (`scout_identity.dll` con `scout_score_block_i8`); `sync-translations --check` `1593` claves == `UiStrings.cs`; `dotnet build Scout.slnx -c Release` `0` errores (`160` warnings preexistentes NU1900/CS0649/CS8602/CS4014).
- **28/28 suites headless (`exit 0`):** `Localization` (`68`), `Identity --require-rust` (`30`), `Native` (`15`), `Retrieval` (`116`, `NameIndexCache` 22k archivos `9.81 ms`, paridad SQ8 mmap + rescore f32, SIMD Rust activo), `Hybrid` (`142`), `Filters` (`78`), `Jobs` (`104`), `Scheduling` (`269`), `Orchestration` (`57`), `Extraction` (`75`), `Retention` (`exit 0`, 4 bloques PASS), `Catalog` (`97`), `Index` (`47`), `TextPlanning` (`78`), `MediaPlanning` (`66`), `Media` (`61`, sintético), `Documents` (`60`), `Semantic` (`7`, sin módulo ML), `Core01` (`95`), `Checks` (`225`), `Actions` (`255`), `LauncherState` (`146`), `UiData` (`35`), `Navigation` (`12`), `Distribution` (`29`), `Llama` (`77`), `Engine` (`79`), `Pdf.Content` (`exit 0`, 6 bloques PASS).
- **6/6 suites desktop (`exit 0`, perfil aislado):** `ActionPanel`, `Pdf.Layout`, `Html`, `Theme`, `Layout`, `Startup` (`55`: `18` previas + `37` `ShellPreviewChecks`).

---

## 3. Pendientes de aceptación (no dar por resuelto)

Detalle ampliado y seguimiento continuo en [HOJA_DE_RUTA_Y_PROBLEMAS.md](HOJA_DE_RUTA_Y_PROBLEMAS.md):
- **Reinicio completo de Windows:** validar ausencia de destello en `--background`, gracia de 45 s al inicio y primer acceso con tecla Windows.
- **Línea base y estabilidad prolongada:** ejecutar el protocolo de medición (2–3 h, consumo CPU/RAM/VRAM en reposo y tras teardown de WebView2 a los 3 min, p50/p95 real de Stage 0 y Stage 2 con `.sq8.cache`).
- **Despliegue y prueba física en Windows (`0.13.42` / `dd45355`):** validar en vivo `IPreviewHandler` interactivo de Word/Excel/PowerPoint + miniaturas Shell, creación/lectura de `.sq8.cache` sobre ~574k vectores y compactación real de WAL (`<= 8 MB`), protección `BestMatch` en comandos como `hiber`, descarga/reproceso GGUF, Whisper Vulkan en GPU y flujo UAC (`Scout.KeyBridge` aún solicita UAC en Setup/Repair/Uninstall).
- **Evaluación semántica humana (`qrels` ES/EN)** y comparación controlada `256D` vs `512D/768D`.
- **Revisión y aceptación visual en inglés (`en-US`) en la app instalada:** validar en la instalación real Lanzador, Preferencias (`Ligero`/`Automático`/`Máximo rendimiento`), Diagnóstico, Vistas Previas y `Scout.Setup` con el catálogo unificado `translations.json`.

---

## 4. Reglas rápidas de operación

- **Cerrar Scout correctamente:** `Scout.exe --exit` (solicita cierre normal y drenado al propietario del perfil).
- **Probar sin tocar datos reales:** usar `--data-directory <carpeta-temporal>`.
- **No publicar ni compilar sobre la instalación en uso:** generar candidatas con `Scout.Build setup --out C:\ScoutBuilds\<nombre>` y cerrar antes de instalar.
