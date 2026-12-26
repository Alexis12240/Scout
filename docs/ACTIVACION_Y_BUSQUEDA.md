# Activación, Búsqueda y Evidencia Navegable

Este documento cubre cómo arranca Scout, cómo captura la tecla `Win` sin elevar la interfaz, cómo resuelve consultas en milisegundos y cómo presenta resultados y vistas previas.

---

## 1. Arranque, instancia única y recuperación gráfica

- **Modos de línea de comandos (`App.xaml.cs`):**
  - `--background`: inicia oculto en bandeja sin mostrar ni activar ventana en el primer frame (la primera pulsación o activación muestra la ventana).
  - `--exit`: envía señal por `EventWaitHandle` al propietario del mismo perfil para ejecutar cierre normal con drenado de colas, leases y workers.
  - `--data-directory <ruta>`: aísla completamente mutex, preferencias, índices y recibos en otra carpeta (usado para pruebas y mediciones).
  - `--ntfs-preparation-attempted` / `--show-in-taskbar` / `--install-ntfs` / `--remove-ntfs`.
- **Inicio en Windows (`ScoutStartupRegistration`):** una única tarea programada por usuario/perfil (sin elevación de UI); limpia entradas heredadas en `Run` solo tras verificar la tarea equivalente.
- **Despertar limpio sin recorte de memoria ni destello (`MainWindow` / `MainWindow.Lifecycle` / `StartupIndex` / `SemanticSearch` / `SemanticResourceProtection`):**
  - `ShowScout()` captura *Pre-Show Snapshot* (`liquidBackdrop?.CapturePreShowSnapshot()` con `WDA_NONE` por defecto) y aplica `ApplyBackdrop()` antes de mapear la ventana (`Show()`) manteniendo opaca la raíz `Surface` (sin desvanecido `Opacity 0→1` ni doble `ApplyBackdrop()` en `SourceInitialized`). En `0.14.0 RC1`, `ConfigureMediaExtraction()` y `InitializeMediaAndHardwareWidgets()` se difieren a `DispatcherPriority.ContextIdle` tras el primer pintado, y `Deactivated`/`Activated` suspenden/reanudan captura y animación de onda (`SuspendForDeactivate`).
  - Se retiró `SetProcessWorkingSetSizeEx(-1, -1, 0)` al ocultar en bandeja para no paginar a disco el conjunto visual WPF/fuentes/iconos entre activaciones.
  - El progreso de indexación y comprobaciones de presupuesto (`RecordSemanticProgress*`, `CheckResourceBudget`, `CaptureIndexActivity`, `WaitForMediaTurn`, `IndexNowCore`/`ApplyFileChangesCore` con `Task.Run(store.Count)`) operan fuera del hilo UI y omiten el formateo de pie de ventana mientras `!IsVisible` (`statusDirtyWhileHidden`, volcado al mostrar).
- **Recuperación gráfica (`RenderRecovery`):** vigila fallos nativos de renderizador del proceso UI (p. ej. `atidxx64.dll` en GPUs AMD) y activa `SoftwareOnly` para WPF mientras persista exactamente el mismo binario del driver en `System32`, sin alterar la GPU de inferencia.

---

## 2. Activación con tecla Windows (`Scout.KeyBridge`)

El objetivo es abrir/ocultar Scout con **una pulsación sola de `Win`** incluso cuando está al frente una ventana administrativa (como el Administrador de Tareas), manteniendo la interfaz principal sin elevar (`RID 8192`) y conservando todas las combinaciones del sistema (`Win+E`, `Win+R`, etc.).

```mermaid
sequenceDiagram
    actor User as Usuario
    participant KB as Scout.KeyBridge (RID 12288)
    participant Win as Windows (WM_HOTKEY)
    participant App as Scout.App (RID 8192)

    User->>KB: Pulsa Win sola (Win+E pasa intacto)
    KB->>KB: WindowsModifierRouter retiene Win-down, detecta Win-up sola y consume
    KB->>Win: Emite hotkey interno reservado F13-F24 (ScoutRegisteredShortcut)
    Win->>KB: Entrega WM_HOTKEY autentico en hilo de entrada
    KB->>Win: AllowSetForegroundWindow(PID validado de Scout.App)
    KB->>App: Protocolo 4 (RegisteredHotkey + ticket acotado)
    App->>App: Decide mostrar u ocultar ANTES de activar y toma foco real
```

### Garantías del componente protegido
- **Lanzador nativo (`launcher.rs`, ~9 KiB Rust):** arranca el binario protegido en `Program Files\Scout Keyboard` con entorno limpio (ignora variables CLR/profiler heredadas).
- **ACL estricta:** propietario `Administradores`, escritura solo `Administradores`/`SYSTEM`, lectura y ejecución para el usuario; tarea registrada sin disparador independiente (la solicita `Scout.App` cuando la opción está activa).
- **Traspaso seguro y diagnóstico:** antes de recibir eventos por `KeyBridge`, `Scout.App` retira su hook local y lo recupera automáticamente si el auxiliar desaparece. La salud de pulsaciones queda en `shortcut-health-v1.json` y `shortcut-last-tap.json` **sin registrar jamás teclas escritas, consultas ni títulos de ventanas**.

---

## 3. Pipeline de búsqueda híbrida, comandos y ranking

```mermaid
flowchart TD
    IN["Entrada del usuario -> LauncherQueryPlan + SearchQuery.Parse"]
    FAST["Via Rapida (sin modelo, paralela)\nQuickCalculator | WindowsSystemCommands | QuickToggles Win11\nScoutActions | LauncherSelection (Apps/Fijados/Frecuentes) | SearchNames + FTS5"]
    GATE{"HybridSearch.ShouldUseSemantic\n(>=300 ms pausa y elegible)"}
    SEM["Via Semantica (carril Query)\nInferenceCoordinator (256D) -> SemanticStore (SIMD) + MultimodalStore + TranscriptStore"]
    FUSE["HybridSearch.Fuse (RRF k=60, peso nombres 0.5 en frases/preguntas)\n+ QueryAffinityStore (opt-in 90d) + ContentAccessPolicy"]
    PUB["ResultPublisher (Lotes de 100, Mostrar mas resultados)\n+ MascotReaction + SavedSemanticQuery (refresco tras move)"]

    IN --> FAST --> PUB
    IN --> GATE -->|Si| SEM --> FUSE --> PUB
```

### Reglas principales
1. **Respuesta inmediata sin modelo:**
   - **Calculadora (`QuickCalculator`):** parser matemático seguro acotado, sin ejecución de código y copia directa con `Enter`.
   - **Comandos de sistema, intenciones conversacionales y Win11:** herramientas administrativas (`WindowsSystemCommands` con tolerancia a errores tipográficos como *"administrados de tareas"*), gestión de ventanas (`WindowLayoutMath`: mitad izquierda/derecha), **Quick Toggles de Windows 11** (`QuickToggles`: Wi-Fi, Bluetooth, hotspot, tema claro/oscuro, proyección de pantalla y Cast) con estado en fila y **motor de intenciones conversacionales ES/EN (`AssistantIntentResolver`)** conectado a `LauncherQueryPlan`, `LauncherSelection` y `SystemActions.Execute` (resuelve toggles explícitos `On`/`Off`/`Toggle` como *"actívame el modo claro"* / *"apaga el wifi"*, lanzamiento natural de apps como *"ábreme Chrome"* → `SearchModes.Apps` sin capturar consultas con `SearchQuery.HasFilters`, controles de volumen/brillo/medios/ventanas/energía con bandera `IsDestructive`/`IsSafeForAutoExecution` y marca `LocalUtility=true` para omitir inferencia semántica). En `0.14.0 RC1` se completó además el cableado de voz (`EnsureNativeRmsAcceleratorRegistered` en `WakeWord`, `SpeechEnhancerEnabled` + auto-activación de `WakeWordEnabled` tras enrolar en `VoiceEnrollmentView`, pulso `AudioLevelChanged` a 50 ms en `DictateButton` y apertura única de `MascotWizardView` en instalación nueva interactiva).
   - **Lanzador, rutas directas, `Ctrl+C` y `ActionPanel` (`LauncherSelection` + `DirectPathResolver` + `ResultPublisher` + `AppDiscovery` + `FileIcons`):** grupos **Fijados**, **Frecuentes** (reconciliados contra el catálogo actual cuando un `.lnk` cambia de ubicación o unidad), **Aplicaciones** y **Best Match** estilo Spotlight en cabecera (`b4d99fb`, `ac222db`). Desde `53fef42`, `LauncherSelection.BestMatch` prioriza prefijos claros de comandos de sistema (`hiber`, `reini`, `apag`, `bloq`, `susp`, `shutd`, `reboo`) y apps fuertes sobre documentos no exactos, y `ResultPublisher.Plan` impide que etapas tardías de archivos roben la selección `0` de un comando/app en curso. En `0.14.0`, `DirectPathResolver` permite pegar rutas locales (`C:\...`, `%ENV%`, `~`, comillas y UNC resuelto fuera del hilo UI con timeout `750 ms` bajo `ContentAccessPolicy`) y abrirlas con `Enter`; `Ctrl+C` copia el archivo/carpeta seleccionado como `FileDropList` (preservando copia de texto si `QueryBox.SelectionLength > 0`); `Hotkeys.NonWindowsPresets` + `IsReservedSystemCombo` validan atajos globales no-Windows; y `ActionPanel` usa fila `*` + `ClipToBounds` + navegación de teclado contenida sin recortar el pie. `AsyncIconCache.TryGetCached` + `FileIcons.TryGetCached` (`workers=4`, prioridad `Loaded`) y un precalentamiento acotado en `AppDiscovery.RefreshApps` (máx. 384 apps) muestran iconos de aplicaciones al instante sin parpadeo de fallback.
   - **Búsqueda de archivos y filtros (`SearchQuery` + `SearchQuery.Natural.cs`):** soporta operadores localizados (`tipo:`, `ext:`, `en:`, `antes:`, `despues:`, `tamano:`, `codigo:`, `pdf:`, `word:`, `excel:`, `powerpoint:`, `markdown:`, `recientes:`, `audio:`, `video:`, `imagen:`, `app:`, `web:`), exclusiones (`-type:`, `-ext:`, *"sin pdf"*, *"que no sea video"*), fechas naturales extendidas (mes/año calendario como *"pdf de marzo 2025"*, *"videos de abril"*, *"archivos de 2024"*), limpieza de relleno conversacional/voz y frases vagas (*"oye scout búscame el video donde..."*, *"el archivo de excel donde tengo mis gastos"*, *"esa presentación donde explicábamos el proyecto"* → texto limpio para el encoder + `VoiceIntentEngine` `SearchFiles`, y blindaje en `AssistantIntentResolver` para no secuestrar consultas vagas con `HasSoftHints` como lanzamiento de apps) y **pistas suaves no excluyentes (`QuerySoftHints`)** para recuerdos vagos: fechas aproximadas (*"hace unos meses"*), tipos tentativos (*"creo que era un pdf"*), carpetas suaves (*"en descargas"*, *"en el escritorio"*), negaciones de contenido (*"laguna sin mar"*, penalizadas explícitamente en `HybridSearch.Fuse`), intención de modalidad `MediaQueryIntent` y sinónimos bilingües ES/EN deterministas (`factura`↔`invoice`, `presupuesto`↔`budget`, etc.). Los filtros de fecha, tamaño y acceso se aplican antes del top-k; las consultas solo de filtro de metadatos o recencia se ordenan en `IndexStore.SearchExtension` de más reciente a más antiguo (`Stamp DESC`), y la intención `recent` antepone el historial real de archivos/carpetas abiertos (`settings.UsageHistory` + `settings.RecentPaths` en `SmartFavorites.RecentOpenedItems`, sin el umbral `Uses >= 2`).
   - **Nombres en RAM y contenido (`NameIndexCache` + `IndexStore`):** `SearchNames` y búsqueda por extensión operan en memoria sobre `NameIndexCache` (con actualización incremental vía `MetadataChangeLog.Paths` sobre `catalog_metadata_changes` para deltas `<= 512` rutas —sin reconstruir todo el catálogo ante un alta/cambio/borrado individual— y reconstrucción total solo tras `ClearMemoryCaches()`, salto de identidad o desbordamiento del anillo; sin leer `files.body` ni invocar UDFs SQLite, preservando `CanAccessPath`, filtros, `DocumentNameRanking` y `MergeFolderNames`, `dd45355`). Cuando las pasadas exactas/prefijo devuelven `0` resultados y la consulta tiene al menos un término `>= 5` caracteres, `SearchNames` ejecuta una pasada de recuperación sin asignaciones con Damerau-Levenshtein `<= 1` (`Ranking.IsWithinOneTypo` / `MatchesAllTokensWithTypoTolerance`). Asimismo, `IndexStore.CreateSemanticEligibility` reutiliza los metadatos del catálogo por `(Identity, Revision, AccessRoots)` manteniendo en cada consulta una instancia fresca de `ContentAccessPolicy` y comprobación física viva (`CanAdmit`). En paralelo se consultan FTS5 sobre cuerpo (`SearchContent`, incluyendo respaldo BM25 relajado cuando una consulta natural `>= 3` términos devuelve `0` resultados en `AND` estricto y propagando `StampUtcTicks`), páginas PDF (`PdfPageTextStore`) y transcripciones (`TranscriptStore`), preservando diversidad de familias de documentos.
2. **Enriquecimiento semántico (`HybridSearch` + `SemanticStore`):**
   - Solo se activa cuando `ShouldUseSemantic` lo aprueba (excluye rutas, URLs, filtros puros, calculadora, comandos/toggles y consultas de un solo término `< 4` chars); `SearchCoordinator.SearchDocumentsAsync` lanza `RunSemanticAsync` en paralelo con `NamesAsync`/`LexicalAsync` (despertando al instante si la vía local vuelve vacía) y ordena las publicaciones preservando `Names -> LexicalFirst -> Lexical -> SemanticText -> Semantic`. Tanto el embedding textual como el multimodal (`mediaVector`) reciben `queryPlan.Text` limpio en `SemanticSearch.FindSemanticHitsCore`, sin ruido conversacional ni términos negados.
   - `SemanticStore.SearchCore` resuelve el top-K mediante heap acotado y kernels SIMD Rust (`scout_score_block_f32` y `scout_score_block_i8` vía `NativeIdentity`, niveles `AVX2+FMA`/`AVX2`/`SSE2` y fallback gestionado) con `Parallel.For` lock-free (`94086b1`). Cuando el snapshot `float32` supera `searchCacheBudget`, escanea `<db>.sq8.cache` (`SemanticQuantizedCache` sobre `MemoryMappedFile`) en paralelo con `scout_score_block_i8` (4 filas `vpsignb`+`vpmaddubsw`+`vpmaddwd` con guarda exacta `-128`) y re-puntúa en `float32` exacto los candidatos (`Math.Max(limit * 4, 256)`) desde SQLite (`dd45355`); en `0.14.0`, ante commits acotados (`<= 1024` documentos en `semantic_search_changes` sin desbordamiento de anillo), reutiliza `.sq8.cache` sin reconstruirlo en la ruta crítica y fusiona el delta en `float32` exacto antes del top-K.
   - `HybridSearch.Fuse` combina **RRF (`k = 60`)** con una contribución calibrada de la similitud coseno (`0.25–0.90`), pistas suaves aditivas y acotadas (`SoftDateHint` con decaimiento gaussiano neutro ante marcas ausentes + afinidad de tipo `PreferredTypes`), descomposición de identificadores `camelCase`/`snake_case` + lematización ligera singular/plural ES/EN en cobertura `Tier 1`/selección de fragmentos y poda segura de cola débil (`< 0.24` cuando existe evidencia fuerte), manteniendo prioridad de coincidencia literal de nombre (`Tier 3`) y frases verificadas (`Tier 2/1`), además de reducir peso de nombres a `0.5` en preguntas o frases de 2+ términos.
   - **Búsqueda y indexado de video/multimedia (`MediaQuery`, `MultimodalStore`, `MediaTimelineProcessor`, `NativeMediaReader`, `VideoFrameFingerprint`):** `MediaQuery.DetectIntent` distingue intención de video, imagen o audio sin secuestrar documentos técnicos, y `MediaQuery.Interleave(..., intent)` prioriza la modalidad pedida sin inundar búsquedas de texto neutras. `MultimodalStore.Search` aplica corroboración acotada multi-unidad y entre canales (`video_frame` + `audio_native`/`transcript_text`) conservando el timestamp exacto de la mejor unidad. Para videos nuevos, `NativeMediaReader` omite frames estáticos casi duplicados vía `VideoFrameFingerprint` (dHash 64-bit, distancia Hamming `<= 4`) y `MediaTimelineProcessor` embebe ventanas transcritas (`transcript_text`) usando el mismo vector de consulta textual que `pdf_text`, sin invalidar ni reindexar videos previos.
   - Si el modelo falla, expira o está ausente, se conservan íntegramente los resultados rápidos y léxicos.
3. **Refresco automático tras reubicación (`SavedSemanticQuery`):**
   - Si `MediaRelocationMaintenance` repara una ruta movida mientras una búsqueda semántica sigue visible, `SearchCoordinator.RefreshDocumentsAsync` relee ubicaciones vigentes y actualiza la evidencia sin volver a invocar el modelo.

---

## 4. Visores, almacenamiento visual y mascota

- **Tarjeta de vista previa rápida (`Previews.cs` + `PreviewThumbnails.cs` + `ShellThumbnailLoader`):** miniatura ampliada con caché LRU de 24 entradas, renderizado directo de la página coincidente en PDF con cajas de resaltado superpuestas, miniaturas nativas de Windows Shell (`IShellItemImageFactory` vía `ShellThumbnailLoader` para `.docx`/`.doc`/`.odt`/`.xlsx`/`.xls`/`.pptx`/`.ppt`, `b3b8f52`), decodificación HEIC/HEIF/WebP y extracción de fotogramas de video mediante FFmpeg; debajo se muestran píldoras de motivo de coincidencia (*Por significado*, *Texto coincidente*, *PDF · pág. N*, *Diapositiva N*, *Hoja X*, *Sección*, *Código · línea N*, *Audio/Video en HH:MM:SS*), extracto limpio inmediato con términos resaltados/sintaxis coloreada y acciones separadas entre **Vista previa · ↵** y **Abrir** externo (`ddf8cd9`).
- **Apertura interna unificada con `Enter` (`ResultActions.cs` + `PreviewView`):** `Enter` abre el visor integrado (`OpensInPreview` / `IsPreviewableFile`) para PDF, HTML local, imágenes (incluidas HEIC/HEIF/WebP), código fuente, texto/Markdown, Office (`.docx`, `.odt`, `.pptx`, `.xlsx`, más `.doc`, `.xls`, `.ppt` cuando hay handler Shell registrado) y audio/video; el atajo `Espacio` solo actúa fuera del cuadro de búsqueda para no interferir al escribir.
- **Vista previa nativa Windows Explorer + visores enriquecidos Office y Código (`ShellPreviewHost` + `ContentReader` + `RichDocument.*` + `CodeSyntaxHighlighter` + `PreviewView`, `3061658`, `ddf8cd9`, `b3b8f52`):**
  - **Explorador nativo out-of-proc (`ShellPreviewHost`):** para `.docx`/`.doc`/`.odt`/`.xlsx`/`.xls`/`.pptx`/`.ppt` instancia por defecto el `IPreviewHandler` registrado en `HKCR` estrictamente fuera de proceso (`CLSCTX_LOCAL_SERVER` / `prevhost.exe`) aislando toda la creación COM, carga de flujo/archivo y vida del handler en un hilo STA dedicado (`PreviewComSession`) con timeout acotado (`6 s`), `IInitializeWithFile` o `IInitializeWithStream` de solo lectura, descarga inmediata (`Unload()`) al cerrar o cambiar de archivo, fallback silencioso al visor estructurado si falla/expira y botón de cabecera (`Ver coincidencias` / `Vista visual`) + píldora de salto a coincidencias.
  - `ContentReader` corrige fugas XML en `.docx`/`.odt` y extrae `.pptx` (`pptx_slide` + notas) y `.xlsx` (`xlsx_sheet` sin fórmulas) mediante `office-xml-v1`.
  - **Word (`.docx`/`.odt` via `WordDocumentModel`):** tarjeta tipo hoja de documento con encabezados, spans negrita/cursiva/subrayado/código, listas, tablas formateadas y salto a sección/coincidencia.
  - **PowerPoint (`.pptx` via `PresentationModel`):** tarjetas numeradas de diapositiva, selector (`Anterior`/`Siguiente`/lista), tablas, notas del orador y salto a coincidencia.
  - **Excel (`.xlsx` via `WorkbookModel`):** pestañas por hoja, cabecera y rejilla virtualizada (`ListBox`) con `HighlightRunBehavior` y salto a coincidencia.
  - **Código (`CodeSyntaxHighlighter`):** tokenizador multilínea sensible al estado (`SyntaxLineState`) y al tema (`Dark`/`Light`/`HighContrast` + `ThemePalette.Changed`), margen de líneas (`│`), barra de coincidencias y salto rápido (`CodeEvidence`).
- **PDF (`PreviewView` + `PdfPreview` + `PdfSelectionLayer`):** caché LRU acotada en memoria (14 páginas y 64 miniaturas) para desplazamiento instantáneo, selección real de texto por glifos, doble clic, entre páginas, `Ctrl+C`/`Ctrl+A`, acción explícita de OCR sobre páginas escaneadas, índice lateral con jerarquía y salto al pasaje encontrado.
- **HTML y Multimedia (`HtmlPreview` + `SharedWebEnvironment` + `PreviewView`):** entorno `WebView2` compartido bajo demanda (`SharedWebEnvironment`, suspendido al ocultar y destruido tras 3 min inactivo, `5824412`) para `HtmlPreview` y navegador; reproductor de audio/video con salto al instante encontrado y píldoras clicables de momentos coincidentes (`0:31 · «…»`).
- **Almacenamiento (`StorageView`):** mapa de bandas estilo Clove por categorías con `AllocationSize` NTFS (sin hidratar placeholders de nube), medición de Papelera (`SHQueryRecycleBin`), inventario de programas instalados y reciclaje seguro de temporales (`StorageCleanup` + `IFileOperation` con doble verificación y confirmación).
- **Mascota y Aro (`MascotView`, `ActivityHalo`, `MascotReaction`):** animaciones por vector compartido entre la app y `Scout.Setup` (8 estados + reposo «curiosidad natural»), respetando movimiento reducido y deteniendo timers al ocultar la ventana.
