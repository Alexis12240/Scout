# Estado actual de Scout

**Corte:** 28 de noviembre de 2026.  
Este documento reemplaza al antiguo `RETOMAR_EN_CODEX.md` y centraliza la situación real entre la instalación local, GitHub y las ramas de trabajo activas.

---

## 1. Mapa de versiones y ramas

| Entorno / Rama | Versión / Commit | Fecha | Estado |
|---|---|---|---|
| **`origin/main`** (y esta rama integrada) | `0.13.41-alpha.20261128` | 28-nov-2026 | Integra sobre `0.13.40` (`ab40058`) dos correcciones críticas detectadas en prueba real: ruptura del interbloqueo entre `SemanticBatchEncoder` y `EmbeddingCoalescer` (`PauseProducer()` + watchdog `DefaultFlushDelay = 2 s`) para documentos idénticos concurrentes, y conteo exacto por perfiles activos en `StatusHealth` / `SemanticJobStore.ActivitySummary(since, activeProfiles)` + `RetireInactiveProfilePending`. |
| **Instalado actualmente en Windows** (`%LOCALAPPDATA%\Programs\Scout`) | `0.13.40-alpha.20261128+ddf8cd9` | 28-nov-2026 | Validado en vivo: `Contenido de archivos` al `100%`, `pdf_progress` `247/247` (`10,111/10,111` páginas), `.mp4` con Whisper GPU; detectó deadlock en `.xlsx` duplicados y prefijo suelto en banner `ActivitySummary` (corregidos en `0.13.41`). |
| **Canal público (`Alexis12240/Scout-releases`)** | `v0.13.12-alpha.20261116` (`3772946` / `f262661`) | 16-nov-2026 | Última release Preview publicada con feed firmado RSA-PSS. |

---

## 2. Qué está integrado en `main` (`0.13.12` → `ddf8cd9` / `0.13.40-alpha.20261128`)

1. **Separación WPF → `Scout.Core` y localización unificada (`translations.json`):**
   - Extracción de estado y políticas fuera de `MainWindow` hacia `LauncherSurface`, `LauncherQueryPlan`, `LauncherBestMatchRow`, `ResultPublisher`, `ResultRefreshScheduler`, `HotkeyRegistrations`, `BackgroundStart`, `IdleCadence`, `QuickSettings` y `ShortcutRepair`.
   - Base única canónica [`src/Scout.Core/Localization/translations.json`](../src/Scout.Core/Localization/translations.json) (`1588` claves `es-MX`/`en-US` tras añadir las claves de modelos GGUF y visores ricos) sincronizada con `UiStrings.cs` y [TRADUCCIONES.md](TRADUCCIONES.md) vía `Scout.Build sync-translations`, compartida entre `Scout.Core`, `Scout.App`, `Scout.Setup` y `Scout.KeyBridge` y verificada por `Scout.Localization.Checks` (`68/68`).
   - Iconografía vectorial externa unificada (`Lucide.xaml`, `Tabler.xaml`, `Menu.xaml`, `73` iconos 24×24) resuelta vía `UiIcons.cs` sin depender de glifos `Segoe MDL2 Assets` en `Scout.App`, y depuración de textos largos/técnicos en `translations.json`.
   - Tablas tipadas `UiIdentifiers` cubiertas sin pérdida de compatibilidad en `settings.json` / favoritos / historial (`ResultGroups.Label` completo para `FileNames`, `FilePaths`, `ContentMatches`, `Libraries`).
   - Eliminación de 7 APIs heredadas sin consumidores en `Scout.Core`.
2. **Experiencia de uso diario, visores enriquecidos e instalador directo (`3061658`, `ddf8cd9`):**
   - **Best Match** estilo Spotlight en el lanzador, parser de lenguaje natural para fechas/tipos (`SearchQuery`), comandos de gestión de ventanas (`WindowLayoutMath`), **Quick Toggles de Windows 11 y toggles de Scout** con switches ON/OFF interactivos y badges de estado (`QuickToggles` + `MainWindow.xaml` + `ResultItem.cs`), calculadora acotada y panel de acciones *result-first* (`ActionPanel` con actualización incremental).
   - **Extractores Office/código y visores nativos (`3061658`, `ddf8cd9`):** corrección de fuga XML en `.docx`/`.odt` y soporte nativo `.pptx`/`.xlsx` en `ContentReader` (`office-xml-v1`), modelos estructurados puros en `RichDocumentStructure.cs` (`WordDocumentModel`, `PresentationModel`, `WorkbookModel`, `CodeSyntaxHighlighter`), apertura unificada con `Enter` para `.pptx`/`.xlsx`, visores dedicados en `PreviewView` (hoja Word con estilos/listas/tablas, tarjetas numeradas PowerPoint con selector y notas, pestañas/rejilla Excel y código con coloreado sensible al tema + margen de líneas) y tarjetas mini en `Previews.cs` con extracto inmediato y píldoras (`Diapositiva N`, `Hoja X`, `Sección`, `Código · línea N`).
   - **Fluidez visual, contraste oscuro y arranque sin parpadeo (`Scout.App`):** layout inicial (`PrepareInitialLayout`) aplicado antes de `Show()`, ocultamiento del engranaje en barra compacta (espacio reservado para dictado por voz), alineación exacta caret/`Placeholder`, resaltado de selección de alto contraste con `SelectAll()` garantizado tras activación Win32 (`ShortcutActivation`), corrección de texto negro heredado en modo oscuro (`Theme.xaml`, `App.xaml` y páginas internas), caché DWM/Registro en `WindowMaterial`, `LowQuality` en mini-iconos de lista, `[GeneratedRegex]` y `MascotView` sobre `CompositionTarget.Rendering`.
   - **Motor, SIMD Rust y rendimiento (`94086b1`, `2e2c837`):** kernel SIMD `#![no_std]` en Rust (`scout_score_block_f32` con despacho `AVX2+FMA`/`AVX2`/`SSE2` en `native/scout_identity/src/scoring.rs` + fallback `Vector<float>`), scoring paralelo lock-free en `SemanticStore.SearchCore` (`> 8192` vectores) y rampa dinámica de reposo en `ResourceGovernor`; loteo continuo `EmbeddingCoalescer` con tope dinámico por bytes (`MaxBatchBytes`), rearme único por compilación (`DurableWorkGraph.RearmRecoverableDeadLetters`), retención limpia de `.mp4`/medios vacíos (`RetainedRepair` + `blockedExtractionSkips`), poda de huérfanos en `MultimodalStore.PruneAbsentPaths` y `MftDiscovery` con fallback `NotSupportedException`.
   - **Búsqueda y calibración de ranking (`HybridSearch` + `SemanticStore`):** fusión calibrada que combina RRF con similitud coseno normalizada (`0.25–0.90`) y poda segura de ruido residual respetando prioridad de coincidencia exacta/frase; top-K por heap O(N) en `SemanticStore.SearchCore`, poda de latencias/asignaciones en `SearchCoordinator` y `Ranking`.
   - **Estado simple, contraste oscuro y monitor de bloqueos (`31f40f9` + UI hardening):** primera tarjeta de `StatusView` con veredicto único y fila por área (`StatusHealth` + `ScoutHealth`), descarga en sitio del mejor modelo de voz, monitor de bloqueos UI en segundo plano (`UiResponsiveness`), encabezados `Expander` legibles y `PrimaryButton` deshabilitado con contraste >= `4.5` en modo oscuro (`Theme.xaml`), cabecera interna limpia (`CompactLauncher`) y arco mínimo limpio en `ActivityHalo`.
   - **PDF y multimedia:** resaltado exacto sin cajas dobles/entre palabras, pasaje semántico más denso, scroll garantizado al pasaje aunque exista posición guardada (`840ca54`, `deab4c5`), citas habladas con minuto exacto (`0:31 · «…»`) y salto en el reproductor (`7b2dd95`), análisis de fotos `.heic`, `.heif` y `.webp` decodificadas por `HeifImage` con el FFmpeg fijado en software (`8d323d4`), evitando Media Foundation/AMD HEVC (`atidxx64.dll`).
   - **Instalador y actualizador (`Scout.Setup` + `UpdaterWindow`):** marco único Win32 (`WM_NCCALCSIZE`/`WM_NCACTIVATE`/`WM_NCHITTEST` + `DWMWCP_ROUND`) sin doble ventana ni `WindowChrome`/`AllowsTransparency`, estilos hover/pressed explícitos y botón Cerrar rojo (`ChromeCloseButton`), retiro del tooltip global `"Texto de Windows"`, recorte limpio de etapa (`StageText`), retiro de `DropShadowEffect`, y `MascotPoseLayer` sobre `CompositionTarget.Rendering` con mirada sutil al puntero y ojos `Happy`.
   - Actualizador integrado en `UpdaterWindow` + `Updates.Download` (`--update` bajo confirmación), desinstalador (`ScoutUninstaller`), `Scout.Setup.exe` directo sin `INSTALAR.cmd` y herramientas ejecutables C# `Scout.Build` / `Scout.ChecksRunner`.
3. **Motor semántico, voz Vulkan y catálogo de modelos (`ModelCatalog` — `2e2c837`, `23cd574`):**
   - `NativeWorkerBackend` con IPC binario y `EmbedBatch` multi-secuencia (<= 32); distinción `TimeoutException` vs cancelación; presupuesto GPU ajustado a la huella real y `AutomaticWorkPolicy` con reintentos automáticos (`1/2/4/8 min`) y registro en `app-failures-v1.jsonl`.
   - **Modern Standby:** detección mediante `PowerRegisterSuspendResumeNotification` (`3a6f448`).
   - **ASR Vulkan + Silero VAD (`whisper-window-v2`):** `whisper.cpp b5454` compilado con Vulkan (`ggml-vulkan.dll`), decodificación en GPU con fallback automático a CPU (`c6fd8c8`), selección Vulkan también en extracción léxica (`SpeechTools.ConfigureLexical`/`SelectVulkanDevice` + `MediaIntegration`, `2e2c837`), supresión de tokens no verbales + `ggml-silero-v6.2.0.bin` (`a54aa93`), recorte seguro de timestamps (`1faeb09`) y OCR multi-idioma por página (`OcrLanguageChoice`, `ocr-v2` para imágenes).
   - **Página Ajustes → Semántica → Modelos (`ModelsSettings` / `ModelCatalog`, `23cd574`):** modelos ASR fijados por SHA-256 (`whisper-base` integrado, `whisper-small-q5_1` CPU, `whisper-large-v3-turbo-q5_0` GPU) y **modelos GGUF de embeddings** (`ModelCatalog.Embedding`: `embeddinggemma-2-q8_0` integrado + 4 variantes HF fijadas por SHA-256), selector de archivo GGUF local validado por `GgufInspector` (cabecera v2/v3, 256–8192D) conservando índice de `256D`, resolución segura de `media-tools.json`/`speech-tools.json`/`mmproj` hacia `runtime/`, y acción confirmada (`ConfirmDialog.Ask`) **«Reprocesar índice semántico (borrar vectores aprendidos)»** (`ReprocessSemanticIndexAsync`).
4. **NTFS sin elevación por defecto, SQLite sin bloqueos y compactación:**
   - `UnprivilegedNtfsJournal` (`ba100c0`, `4e0ca90`): lee el diario USN como usuario estándar (`FSCTL_READ_UNPRIVILEGED_USN_JOURNAL` + `OpenFileById`), eliminando los diálogos UAC en instalación, reparación y arranque NTFS; `MftDiscovery.SeedCore` captura `NotSupportedException` para caer limpiamente a Win32 (`2e2c837`); el servicio `Scout.Ntfs.Service` (enumeración MFT) queda como opción avanzada *opt-in*.
   - Retiro `A1`/`A1b` de planes obsoletos del grafo, retención `A3`/`A4` de payloads de servicio/teclado, `auto_vacuum=INCREMENTAL` + compactación `A5`/`A5b`, lecturas WAL sin `writer lock` (`7f82240`, `104fc1e`, `6c08083`), LRU por `rowid` (`a5e1b8d`), índice `catalog_revision_content(content_id)` (`8455bdb`) y confirmación de borrado de árboles por ancestro (`ConfirmedMissing`).

### Verificación post-integración (`0.13.40` `ddf8cd9` + regresión `0.13.41`, perfil aislado)
- **Compilación y traducciones (`0.13.40` base):** `cargo test` (`native/scout_identity`) `10/10`; `Scout.Build native` OK; `sync-translations --check` `1588` claves == `UiStrings.cs`; `dotnet build Scout.slnx -c Release` `0` errores (`6`–`12` warnings preexistentes).
- **Regresión dirigida `0.13.41` (6/6 `exit 0`):** `Jobs` (`94`, incluye `PauseProducer` sin deadlock con duplicados idénticos/solapados, watchdog `flushDelay`, `ActivitySummary(activeProfiles)` y `RetireInactiveProfilePending`), `Scheduling` (`269`, `K=8` promedio `>= 12`), `TextPlanning` (`78`), `Orchestration` (`57`), `Semantic` (`7`, sin modelo ML), `Startup` (`18`, perfil WPF aislado).
- **24/24 suites headless y 6/6 suites desktop verificadas en `ddf8cd9`** (`Localization` `68`, `Identity --require-rust` `30`, `Native` `15`, `Retrieval` `105`, `Media` `61`, `MediaPlanning` `65`, `Extraction` `75`, `Documents` `60`, `Index` `47`, `Core01` `95`, `Checks` `225`, `Actions` `236`, `LauncherState` `141`, `Pdf.Content`, `UiData` `35`, `Navigation` `12`, `Distribution` `29`, `Llama` `77`, `Engine` `79`, `ActionPanel`, `Pdf.Layout`, `Html`, `Theme`, `Layout`).

---

## 3. Pendientes de aceptación (no dar por resuelto)

Detalle ampliado y seguimiento continuo en [HOJA_DE_RUTA_Y_PROBLEMAS.md](HOJA_DE_RUTA_Y_PROBLEMAS.md):
- **Reinicio completo de Windows:** validar ausencia de destello en `--background` y medir el primer acceso tras arranque del sistema.
- **Línea base y estabilidad prolongada:** ejecutar el protocolo de medición (2–3 h, consumo CPU/RAM/VRAM en reposo, p50/p95 real de primera etapa).
- **Despliegue y prueba física en Windows (`ddf8cd9`):** falta aceptación física en instalación real para Whisper Vulkan en GPU, vistas previas reales `.mp4`/PDF/`.docx`/`.pptx`/`.xlsx`/código, modelos GGUF seleccionables, reparación real de BD en vivo (`RearmRecoverableDeadLetters`, `PruneAbsentPaths`) y flujo sin UAC (`Scout.KeyBridge` aún solicita UAC en Setup/Repair/Uninstall).
- **Evaluación semántica humana (`qrels` ES/EN)** y comparación controlada `256D` vs `512D/768D`.
- **Revisión y aceptación visual en inglés (`en-US`) en la app instalada:** validar en la instalación real las pantallas de Lanzador, Preferencias, Diagnóstico, Vistas Previas y `Scout.Setup` con el catálogo unificado `translations.json`.

---

## 4. Reglas rápidas de operación

- **Cerrar Scout correctamente:** `Scout.exe --exit` (solicita cierre normal y drenado al propietario del perfil).
- **Probar sin tocar datos reales:** usar `--data-directory <carpeta-temporal>`.
- **No publicar ni compilar sobre la instalación en uso:** generar candidatas con `Scout.Build setup --out C:\ScoutBuilds\<nombre>` y cerrar antes de instalar.
