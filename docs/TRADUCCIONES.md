# Traducciones y localización unificada de Scout (ES / EN)

Este documento define la arquitectura canónica de localización de Scout para eliminar mezclas de idioma y mantener **una única base de datos de textos** compartida entre `Scout.Core`, `Scout.App`, `Scout.Setup` y `Scout.KeyBridge`.

---

## 1. Arquitectura de fuente única

1. **Base de datos única (`es-MX` / `en-US`):**  
   [`src/Scout.Core/Localization/translations.json`](../src/Scout.Core/Localization/translations.json) es la única fuente editable de textos visibles de interfaz, mensajes de error orientados al usuario, instalador/desinstalador y resúmenes locales. Cada clave declara su identificador estable (`key`), su campo tipado en C# (`field`), su ámbito (`scope`) y ambas traducciones (`es-MX` y `en-US`) lado a lado.
2. **Contrato tipado compilado (sin búsquedas por cadena mágica):**  
   `Scout.Build sync-translations` valida duplicados, textos vacíos y marcadores de formato (`{0}`, `{1:N0}`, …) y genera [`src/Scout.Core/Textos/UiStrings.cs`](../src/Scout.Core/Textos/UiStrings.cs) y actualiza el inventario de este documento.
   - `Scout.Core` y `Scout.App` consumen `UiStrings.<Campo>` mediante `UiText.Get(...)`, `UiText.Bind(...)` o `{DynamicResource Ui.<clave>}`.
   - `Scout.Setup` (instalador y desinstalador) y `Scout.KeyBridge` compilan directamente `UiString.cs`, `ScoutLocalization.cs` y `UiStrings.cs` (sin arrastrar SQLite ni librerías nativas) eliminando las antiguas tablas `Tr(es, en)` duplicadas.
3. **Alias de búsqueda multilingüe (`ActionLanguages.json`):**  
   [`src/Scout.Core/ActionLanguages.json`](../src/Scout.Core/ActionLanguages.json) complementa la base de UI con sinónimos de búsqueda de acciones y ajustes de Windows (ES/EN/FR/DE/PT/IT) para que un usuario encuentre acciones sin importar el idioma que teclee.

---

## 2. Regla estricta sobre identificadores guardados vs. texto visible

Los valores que se persisten en `settings.json`, favoritos (`cmd:...`), historial de uso, etiquetas de grupos internos y preferencias **nunca se traducen ni se renombran** (`src/Scout.Core/Textos/UiIdentifiers.cs`):
- `HitKinds` (`Archivo`, `Carpeta`, `App`, `Sistema`, `Web`, `Semántica`, `Calculadora`)
- `SearchModes` (`Todo`, `Favoritos`, `Apps`, `Archivos`, `Sistema`, `Internet`, `Semántica`)
- `SemanticModes` (`Economico`, `Equilibrado`, `Máximo rendimiento`) y `SemanticScopes` (`Todo`, `Documentos`)
- `NativeDevices`, `ThemeModes`, `MonitorModes`, `UpdateModes`, `CommandCategories`, `ResultGroups`, `IndexPhases`, `MediaChannels`

Para mostrarlos en pantalla siempre se pasa por su método `Label(...)` o `Display(..., language)` mapeado a `UiStrings`. Así las configuraciones del usuario no se migran ni se rompen al cambiar de idioma.

---

## 3. Flujo para añadir o corregir textos

1. Editar o agregar la entrada correspondiente en [`src/Scout.Core/Localization/translations.json`](../src/Scout.Core/Localization/translations.json).
2. Ejecutar el sincronizador en C#:
   ```powershell
   dotnet run --project tools/Scout.Build -c Release -- sync-translations
   ```
3. Referenciar `UiStrings.<Campo>` en C# o `{DynamicResource Ui.<clave>}` en XAML.
4. Ejecutar la verificación de localización (y si el cambio de texto es intencional en un campo existente, actualizar `golden.tsv` y revisar el diff asegurándose de que las filas históricas `es-MX` no cambien indebidamente):
   ```powershell
   dotnet run --project tests/Scout.Localization.Checks -c Release
   ```

---

## 4. Inventario completo sincronizado (`translations.json`)

<!-- BEGIN_TRANSLATION_INDEX -->
**Total de claves sincronizadas:** 2358 (`es-MX` / `en-US`)  
- `Scout.App`: 1931 claves
- `Scout.Core`: 301 claves
- `Scout.KeyBridge`: 2 claves
- `Scout.Setup`: 124 claves

| Clave | Ámbito | Campo C# | `es-MX` | `en-US` |
|---|---|---|---|---|
| `Search.Placeholder` | `Scout.App` | `SearchPlaceholder` | Busca apps, archivos o comandos… | Search apps, files or commands… |
| `Search.Accessible` | `Scout.App` | `SearchAccessible` | Buscar apps, archivos o comandos | Search apps, files or commands |
| `Window.MoveHint` | `Scout.App` | `WindowMoveHint` | Arrastra para mover Scout · Alt + arrastrar desde cualquier zona | Drag to move Scout · Alt + drag from anywhere |
| `Window.Move` | `Scout.App` | `WindowMove` | Mover ventana | Move window |
| `Window.BackHint` | `Scout.App` | `WindowBackHint` | Volver · Escape | Back · Escape |
| `Window.Back` | `Scout.App` | `WindowBack` | Volver | Back |
| `Search.Mode` | `Scout.App` | `SearchMode` | Tipo de búsqueda | Search mode |
| `Mode.All` | `Scout.App` | `ModeAll` | Todo | All |
| `Mode.Favorites` | `Scout.App` | `ModeFavorites` | Favoritos | Favorites |
| `Mode.Apps` | `Scout.App` | `ModeApps` | Apps | Apps |
| `Mode.Photos` | `Scout.App` | `ModePhotos` | Fotos | Photos |
| `Mode.Videos` | `Scout.App` | `ModeVideos` | Videos | Videos |
| `Mode.AllFiles` | `Scout.App` | `ModeAllFiles` | Todos los archivos | All files |
| `Photos.SeeAll` | `Scout.App` | `PhotosSeeAll` | Ver todas | See all |
| `Search.ModeHint` | `Scout.App` | `SearchModeHint` | Cambia con Tab | Change with Tab |
| `Mode.Files` | `Scout.App` | `ModeFiles` | Archivos | Files |
| `Mode.System` | `Scout.App` | `ModeSystem` | Sistema | System |
| `Mode.Web` | `Scout.App` | `ModeWeb` | Internet | Internet |
| `Mode.Semantic` | `Scout.App` | `ModeSemantic` | Semántica | Semantic |
| `Settings.Options` | `Scout.App` | `SettingsOptions` | Opciones de Scout | Scout options |
| `Window.HideHint` | `Scout.App` | `WindowHideHint` | Ocultar · Escape | Hide · Escape |
| `Window.Hide` | `Scout.App` | `WindowHide` | Ocultar Scout | Hide Scout |
| `Search.Project` | `Scout.App` | `SearchProject` | Proyecto | Project |
| `Search.AllFolders` | `Scout.App` | `SearchAllFolders` | Todas las carpetas | All folders |
| `Empty.Title` | `Scout.App` | `EmptyTitle` | No se encontraron coincidencias locales | No local matches found |
| `Empty.Searching` | `Scout.App` | `EmptySearching` | Buscando coincidencias locales… | Searching for local matches… |
| `Empty.IndexUnavailable` | `Scout.App` | `EmptyIndexUnavailable` | Índice local no disponible | Local index unavailable |
| `Empty.Hint` | `Scout.App` | `EmptyHint` | Prueba otro término o busca en Internet. | Try another term or search the web. |
| `Empty.IndexHint` | `Scout.App` | `EmptyIndexHint` | El índice local aún no está disponible. Puedes buscar en Internet. | The local index is not available yet. You can search the web. |
| `Empty.PendingHint` | `Scout.App` | `EmptyPendingHint` | Hay contenido pendiente de comprobar. Puedes buscar por nombre, revisar las carpetas incluidas en Estado o buscar en Internet. | Some content is still pending. Search by name, review included folders in Status, or search the web. |
| `Empty.ScopeHint` | `Scout.App` | `EmptyScopeHint` | Prueba otro término, revisa las carpetas incluidas en Estado o busca en Internet. | Try another term, review included folders in Status, or search the web. |
| `Search.Web` | `Scout.App` | `SearchWeb` | Buscar en Internet | Search the web |
| `Search.Google` | `Scout.App` | `SearchGoogle` | Buscar «{0}» en Google | Search Google for “{0}” |
| `Browser.Return` | `Scout.App` | `BrowserReturn` | Volver al lanzador | Back to launcher |
| `Browser.ResultsHint` | `Scout.App` | `BrowserResultsHint` | Volver a los resultados · Escape | Back to results · Escape |
| `Browser.Previous` | `Scout.App` | `BrowserPrevious` | Página anterior | Previous page |
| `Browser.ReloadPage` | `Scout.App` | `BrowserReloadPage` | Recargar página | Reload page |
| `Browser.Reload` | `Scout.App` | `BrowserReload` | Recargar | Reload |
| `Browser.Address` | `Scout.App` | `BrowserAddress` | Dirección web | Web address |
| `Browser.External` | `Scout.App` | `BrowserExternal` | Abrir en navegador habitual | Open in default browser |
| `Browser.AccountHint` | `Scout.App` | `BrowserAccountHint` | Para usar tu cuenta, abre esta página en tu navegador habitual. | To use your account, open this page in your default browser. |
| `Browser.Initial` | `Scout.App` | `BrowserInitial` | Google integrado · Para iniciar sesión, usa Mi navegador | Built-in Google · To sign in, use your default browser |
| `Browser.Ready` | `Scout.App` | `BrowserReady` | Google integrado · El acceso a tu cuenta requiere tu navegador habitual. | Built-in Google · Use your default browser to access your account. |
| `Browser.Blocked` | `Scout.App` | `BrowserBlocked` | Enlace externo bloqueado. Usa Mi navegador si necesitas abrir otra aplicación. | External link blocked. Use your default browser to open another application. |
| `Browser.LoadError` | `Scout.App` | `BrowserLoadError` | No se pudo cargar la página: {0} | Could not load the page: {0} |
| `Browser.InitError` | `Scout.App` | `BrowserInitError` | No se pudo iniciar WebView2: {0} | Could not start WebView2: {0} |
| `Footer.ProgressHint` | `Scout.App` | `FooterProgressHint` | Progreso y diagnóstico: doble clic. Arrastra para mover Scout | Progress and diagnostics: double-click. Drag to move Scout |
| `Footer.DiagnosticsHint` | `Scout.App` | `FooterDiagnosticsHint` | Progreso y diagnóstico: doble clic. | Progress and diagnostics: double-click. |
| `Footer.Searching` | `Scout.App` | `FooterSearching` | Consultando por significado… | Searching by meaning… |
| `Footer.Web` | `Scout.App` | `FooterWeb` | Internet integrado | Built-in browser |
| `Footer.Paused` | `Scout.App` | `FooterPaused` | Indexación pausada · detalles en Estado | Indexing paused · details in Status |
| `Footer.Preparing` | `Scout.App` | `FooterPreparing` | Preparando índice local… | Preparing local index… |
| `Footer.Count` | `Scout.App` | `FooterCount` | {0:N0} archivos · {1} | {0:N0} files · {1} |
| `Footer.ShortcutBusy` | `Scout.App` | `FooterShortcutBusy` | Atajo ocupado: usa la bandeja | Shortcut unavailable: use the tray |
| `Footer.NtfsPending` | `Scout.App` | `FooterNtfsPending` | NTFS pendiente | NTFS pending |
| `Action.Run` | `Scout.App` | `ActionRun` | Ejecutar | Run |
| `Action.Start` | `Scout.App` | `ActionStart` | Empezar | Start |
| `Action.Search` | `Scout.App` | `ActionSearch` | Buscar | Search |
| `Action.Open` | `Scout.App` | `ActionOpen` | Abrir | Open |
| `Action.OpenEnter` | `Scout.App` | `ActionOpenEnter` | Abrir  ↵ | Open  ↵ |
| `Action.Actions` | `Scout.App` | `ActionActions` | Acciones | Actions |
| `Actions.Close` | `Scout.App` | `ActionsClose` | Cerrar acciones | Close actions |
| `Actions.SearchHint` | `Scout.App` | `ActionsSearchHint` | Buscar acciones… | Search actions… |
| `Actions.Search` | `Scout.App` | `ActionsSearch` | Buscar acciones | Search actions |
| `Actions.Keyboard` | `Scout.App` | `ActionsKeyboard` | Escribe para filtrar · Flechas para elegir · Enter para ejecutar · Escape para cerrar | Type to filter · Arrows to select · Enter to run · Escape to close |
| `Actions.Available` | `Scout.App` | `ActionsAvailable` | Acciones disponibles | Available actions |
| `Actions.EmptyAccessible` | `Scout.App` | `ActionsEmptyAccessible` | Sin acciones coincidentes | No matching actions |
| `Actions.Empty` | `Scout.App` | `ActionsEmpty` | No hay acciones que coincidan | No matching actions |
| `Actions.EmptyHint` | `Scout.App` | `ActionsEmptyHint` | Prueba otra palabra o borra el filtro. | Try another word or clear the filter. |
| `Tray.Title` | `Scout.App` | `TrayTitle` | Scout · Bandeja | Scout · Tray |
| `Tray.Description` | `Scout.App` | `TrayDescription` | Lanzador y búsqueda local | Launcher and local search |
| `Tray.Open` | `Scout.App` | `TrayOpen` | Abrir Scout | Open Scout |
| `Tray.Diagnostics` | `Scout.App` | `TrayDiagnostics` | Progreso y diagnóstico | Progress and diagnostics |
| `Tray.Storage` | `Scout.App` | `TrayStorage` | Almacenamiento | Storage |
| `Tray.Favorites` | `Scout.App` | `TrayFavorites` | Gestionar favoritos… | Manage favorites… |
| `Tray.Appearance` | `Scout.App` | `TrayAppearance` | Apariencia y atajo… | Appearance and shortcut… |
| `Tray.Folders` | `Scout.App` | `TrayFolders` | Carpetas de proyectos… | Project folders… |
| `Tray.Updating` | `Scout.App` | `TrayUpdating` | Actualizando índice… | Updating index… |
| `Tray.Update` | `Scout.App` | `TrayUpdate` | Actualizar índice | Update index |
| `Tray.SemanticIndex` | `Scout.App` | `TraySemanticIndex` | Indexar por significado | Index by meaning |
| `Tray.CancelSemantic` | `Scout.App` | `TrayCancelSemantic` | Cancelar tarea semántica | Cancel semantic task |
| `Tray.ReleaseModel` | `Scout.App` | `TrayReleaseModel` | Liberar modelo de memoria | Unload model from memory |
| `Tray.ModelBusy` | `Scout.App` | `TrayModelBusy` | Cancela o espera la tarea semántica antes de liberar el modelo. | Cancel or wait for the semantic task before unloading the model. |
| `Tray.Count` | `Scout.App` | `TrayCount` | Scout {0} · {1:N0} archivos | Scout {0} · {1:N0} files |
| `About.Title` | `Scout.App` | `AboutTitle` | Acerca de Scout | About Scout |
| `Tray.Exit` | `Scout.App` | `TrayExit` | Salir de Scout | Exit Scout |
| `About.Done` | `Scout.App` | `AboutDone` | Listo | Done |
| `About.Description` | `Scout.App` | `AboutDescription` | Lanzador y búsqueda local para Windows.<br><br>Archivos, aplicaciones y acciones en un mismo buscador.<br>Búsqueda por significado con EmbeddingGemma 2 opcional.<br><br>Versión {0} · desarrollo sin firma de editor. | Launcher and local search for Windows.<br><br>Files, applications and actions in one search box.<br>Optional semantic search with EmbeddingGemma 2.<br><br>Version {0} · development build without publisher signing. |
| `Kind.Settings` | `Scout.Core` | `KindSettings` | Configuración | Settings |
| `Kind.Application` | `Scout.Core` | `KindApplication` | Aplicación | Application |
| `Kind.Command` | `Scout.Core` | `KindCommand` | Comando | Command |
| `Kind.File` | `Scout.Core` | `KindFile` | Archivo | File |
| `Kind.Folder` | `Scout.Core` | `KindFolder` | Carpeta | Folder |
| `Group.Pinned` | `Scout.App` | `GroupPinned` | Fijados | Pinned |
| `Group.AutomaticFavorites` | `Scout.App` | `GroupAutomaticFavorites` | Frecuentes | Frequent |
| `Group.Suggestions` | `Scout.App` | `GroupSuggestions` | Sugerencias | Suggestions |
| `Group.Applications` | `Scout.App` | `GroupApplications` | Aplicaciones | Applications |
| `Group.Commands` | `Scout.App` | `GroupCommands` | Comandos | Commands |
| `Group.Documents` | `Scout.App` | `GroupDocuments` | Documentos | Documents |
| `Group.Audio` | `Scout.App` | `GroupAudio` | Audio y video | Audio and video |
| `Group.Text` | `Scout.App` | `GroupText` | Coincidencias de texto | Text matches |
| `Menu.EditFavorite` | `Scout.App` | `MenuEditFavorite` | Editar favorito… | Edit favorite… |
| `Menu.PinFavorite` | `Scout.App` | `MenuPinFavorite` | Fijar en favoritos… | Pin to favorites… |
| `Menu.Personalize` | `Scout.App` | `MenuPersonalize` | Personalizar | Customize |
| `Menu.HideSuggestion` | `Scout.App` | `MenuHideSuggestion` | Ocultar sugerencia automática | Hide automatic suggestion |
| `Menu.RemoveFavorite` | `Scout.App` | `MenuRemoveFavorite` | Quitar de favoritos | Remove from favorites |
| `Menu.Preview` | `Scout.App` | `MenuPreview` | Vista previa | Preview |
| `Menu.Result` | `Scout.App` | `MenuResult` | Resultado | Result |
| `Menu.OpenRun` | `Scout.App` | `MenuOpenRun` | Abrir / ejecutar | Open / run |
| `Menu.Location` | `Scout.App` | `MenuLocation` | Mostrar ubicación | Show location |
| `Menu.Information` | `Scout.App` | `MenuInformation` | Ver información | View information |
| `Menu.IndexState` | `Scout.App` | `MenuIndexState` | Estado de indexación | Indexing status |
| `Menu.CopyPath` | `Scout.App` | `MenuCopyPath` | Copiar ruta | Copy path |
| `Menu.Copy` | `Scout.App` | `MenuCopy` | Copiar | Copy |
| `Menu.Details` | `Scout.App` | `MenuDetails` | Detalles | Details |
| `Menu.OpenWith` | `Scout.App` | `MenuOpenWith` | Abrir con… | Open with… |
| `Menu.RunAsAdmin` | `Scout.App` | `MenuRunAsAdmin` | Ejecutar como administrador | Run as administrator |
| `Menu.SearchInside` | `Scout.App` | `MenuSearchInside` | Buscar en esta carpeta | Search in this folder |
| `Menu.OpenTerminal` | `Scout.App` | `MenuOpenTerminal` | Abrir terminal aquí | Open terminal here |
| `Menu.OpenInBrowser` | `Scout.App` | `MenuOpenInBrowser` | Abrir en el navegador del sistema | Open in system browser |
| `Menu.CopyFile` | `Scout.App` | `MenuCopyFile` | Copiar archivo | Copy file |
| `Menu.CopyName` | `Scout.App` | `MenuCopyName` | Copiar nombre | Copy name |
| `Menu.CopyLink` | `Scout.App` | `MenuCopyLink` | Copiar enlace | Copy link |
| `Menu.Properties` | `Scout.App` | `MenuProperties` | Propiedades de Windows | Windows properties |
| `Clipboard.FileCopied` | `Scout.App` | `ClipboardFileCopied` | Archivo copiado; pégalo en otra carpeta o app. | File copied; paste it into another folder or app. |
| `Clipboard.NameCopied` | `Scout.App` | `ClipboardNameCopied` | Nombre copiado. | Name copied. |
| `Clipboard.LinkCopied` | `Scout.App` | `ClipboardLinkCopied` | Enlace copiado. | Link copied. |
| `Actions.Footer` | `Scout.App` | `ActionsFooter` | ↑↓ Elegir · ↵ Ejecutar · Esc Cerrar | ↑↓ Select · ↵ Run · Esc Close |
| `Menu.ForgetQuery` | `Scout.App` | `MenuForgetQuery` | Olvidar esta consulta | Forget this query |
| `Menu.Privacy` | `Scout.App` | `MenuPrivacy` | Privacidad | Privacy |
| `Menu.General` | `Scout.App` | `MenuGeneral` | General | General |
| `Menu.Diagnostics` | `Scout.App` | `MenuDiagnostics` | Progreso y diagnóstico… | Progress and diagnostics… |
| `Menu.Storage` | `Scout.App` | `MenuStorage` | Almacenamiento… | Storage… |
| `Menu.Preferences` | `Scout.App` | `MenuPreferences` | Preferencias · Apariencia y atajo… | Preferences · Appearance and shortcut… |
| `Menu.Center` | `Scout.App` | `MenuCenter` | Centrar ventana | Center window |
| `Menu.Index` | `Scout.App` | `MenuIndex` | Índice | Index |
| `Menu.Ntfs` | `Scout.App` | `MenuNtfs` | Lectura del disco… | Disk reading… |
| `Menu.Resume` | `Scout.App` | `MenuResume` | Reanudar indexación | Resume indexing |
| `Menu.Pause` | `Scout.App` | `MenuPause` | Pausar indexación | Pause indexing |
| `Menu.RefreshApps` | `Scout.App` | `MenuRefreshApps` | Actualizar lista de apps | Refresh app list |
| `Menu.ResumeSemantic` | `Scout.App` | `MenuResumeSemantic` | Reanudar semántica | Resume semantic task |
| `Menu.PauseSemantic` | `Scout.App` | `MenuPauseSemantic` | Pausar semántica | Pause semantic task |
| `Menu.OptionsTitle` | `Scout.App` | `MenuOptionsTitle` | Scout · Opciones | Scout · Options |
| `Menu.ActionsTitle` | `Scout.App` | `MenuActionsTitle` | Acciones rápidas | Quick actions |
| `Settings.Language` | `Scout.App` | `SettingsLanguage` | Idioma de la interfaz | Interface language |
| `Settings.LanguageHint` | `Scout.App` | `SettingsLanguageHint` | El idioma elegido se conserva al actualizar Scout. | Your selected language is preserved when Scout is updated. |
| `Settings.Appearance` | `Scout.App` | `SettingsAppearance` | Apariencia | Appearance |
| `Settings.Semantic` | `Scout.App` | `SettingsSemantic` | Semántica | Semantic |
| `Settings.Identity` | `Scout.App` | `SettingsIdentity` | Identidad | Identity |
| `Settings.Theme` | `Scout.App` | `SettingsTheme` | Tema | Theme |
| `Settings.ThemeHint` | `Scout.App` | `SettingsThemeHint` | Elige claro, oscuro o el tema de Windows. La barra y los resultados siempre son oscuros. | Choose light, dark, or the Windows theme. The bar and results are always dark. |
| `Settings.Light` | `Scout.App` | `SettingsLight` | Claro | Light |
| `Settings.Dark` | `Scout.App` | `SettingsDark` | Oscuro | Dark |
| `Settings.System` | `Scout.App` | `SettingsSystem` | Sistema | System |
| `Settings.Font` | `Scout.App` | `SettingsFont` | Tipografía | Typeface |
| `Settings.FontHint` | `Scout.App` | `SettingsFontHint` | Fuente para la interfaz de Scout. | Font for the Scout interface. |
| `Settings.Transparency` | `Scout.App` | `SettingsTransparency` | Transparencia | Transparency |
| `Settings.TransparencyHint` | `Scout.App` | `SettingsTransparencyHint` | Cristal y efectos de transparencia en Windows 11. | Glass and transparency effects in Windows 11. |
| `Settings.TransparencyHint.Brief` | `Scout.App` | `SettingsTransparencyHintBrief` | Deja ver lo que hay detrás. | Lets what is behind show through. |
| `Settings.Tint` | `Scout.App` | `SettingsTint` | Tinte del cristal | Glass tint |
| `Settings.Tint.Former` | `Scout.App` | `SettingsTintFormer` | Oscurecimiento | Glass tint |
| `Settings.TintHint` | `Scout.App` | `SettingsTintHint` | Cuánto se oscurece el cristal de la interfaz. | How much tint is applied to the interface glass. |
| `Settings.TintHint.Brief` | `Scout.App` | `SettingsTintHintBrief` | Más claro deja ver; más teñido se lee mejor. | Clearer shows more; deeper reads better. |
| `Tint.Clear` | `Scout.App` | `TintClear` | Claro | Clear |
| `Tint.Normal` | `Scout.App` | `TintNormal` | Normal | Normal |
| `Tint.Deep` | `Scout.App` | `TintDeep` | Teñido | Tinted |
| `Tint.Recommended` | `Scout.App` | `TintRecommended` | Recomendado | Recommended |
| `Group.Scout` | `Scout.App` | `GroupScout` | En tu equipo | On your PC |
| `Group.Glass` | `Scout.App` | `GroupGlass` | Cristal | Glass |
| `Group.ColorMotion` | `Scout.App` | `GroupColorMotion` | Color y movimiento | Color and motion |
| `Group.TextIcons` | `Scout.App` | `GroupTextIcons` | Letra, iconos y barra | Font, icons and bar |
| `Group.Learning` | `Scout.App` | `GroupLearning` | Lo que aprende de ti | What it learns from you |
| `Group.Files` | `Scout.App` | `GroupFiles` | Lectura del disco | Reading the disk |
| `Group.Analysis` | `Scout.App` | `GroupAnalysis` | Qué analiza | What it analyzes |
| `Group.Engine` | `Scout.App` | `GroupEngine` | Motor | Engine |
| `Group.Opening` | `Scout.App` | `GroupOpening` | Abrir Scout | Opening Scout |
| `Group.HeyScout` | `Scout.App` | `GroupHeyScout` | Hey Scout | Hey Scout |
| `Group.Modes` | `Scout.App` | `GroupModes` | Modos | Modes |
| `Group.Dictation` | `Scout.App` | `GroupDictation` | Dictado | Dictation |
| `Group.Versions` | `Scout.App` | `GroupVersions` | Versiones | Versions |
| `Group.GettingToKnow` | `Scout.App` | `GroupGettingToKnow` | Conocer Scout | Getting to know Scout |
| `Settings.Back` | `Scout.App` | `SettingsBack` | Volver | Back |
| `Settings.Done` | `Scout.App` | `SettingsDone` | Listo  ↵ | Done  ↵ |
| `Settings.Retry` | `Scout.App` | `SettingsRetry` | Reintentar | Retry |
| `Settings.Filter` | `Scout.App` | `SettingsFilter` | Buscar en ajustes… | Search settings… |
| `Settings.Empty` | `Scout.App` | `SettingsEmpty` | No hay ajustes que coincidan. | No matching settings. |
| `Settings.AutoSave` | `Scout.App` | `SettingsAutoSave` | Cambios automáticos | Changes saved automatically |
| `Settings.Saved` | `Scout.App` | `SettingsSaved` | ✓ Guardado | ✓ Saved |
| `Settings.SaveFailed` | `Scout.App` | `SettingsSaveFailed` | No se pudo guardar | Could not save |
| `Settings.Monitor` | `Scout.App` | `SettingsMonitor` | Monitor de apertura | Opening monitor |
| `Settings.MainMonitor` | `Scout.App` | `SettingsMainMonitor` | Principal | Primary |
| `Settings.PreviousMonitor` | `Scout.App` | `SettingsPreviousMonitor` | Anterior | Previous |
| `Settings.Icons` | `Scout.App` | `SettingsIcons` | Iconos de controles | Control icons |
| `Settings.ImageLanguage` | `Scout.App` | `SettingsImageLanguage` | Idioma del texto en imágenes | Image text language |
| `Settings.Auto` | `Scout.App` | `SettingsAuto` | Automático | Automatic |
| `Settings.Meaning` | `Scout.App` | `SettingsMeaning` | Búsqueda por significado | Search by meaning |
| `Settings.Ocr` | `Scout.App` | `SettingsOcr` | Leer texto de imágenes | Read image text |
| `Settings.PdfOcr` | `Scout.App` | `SettingsPdfOcr` | OCR selectivo de páginas PDF | Selective PDF page OCR |
| `Settings.Media` | `Scout.App` | `SettingsMedia` | Contenido multimedia | Multimedia content |
| `Settings.Audio` | `Scout.App` | `SettingsAudio` | Transcribir audio | Transcribe audio |
| `Settings.Engine` | `Scout.App` | `SettingsEngine` | Motor | Engine |
| `Settings.NativeDevice` | `Scout.App` | `SettingsNativeDevice` | Dispositivo del motor nativo | Native engine device |
| `Settings.FP32` | `Scout.App` | `SettingsFP32` | Dispositivo FP32 | FP32 device |
| `Settings.Scope` | `Scout.App` | `SettingsScope` | Alcance del siguiente plan | Next plan scope |
| `Settings.Processing` | `Scout.App` | `SettingsProcessing` | Procesamiento | Processing |
| `Settings.All` | `Scout.App` | `SettingsAll` | Todo | All |
| `Settings.Documents` | `Scout.App` | `SettingsDocuments` | Documentos | Documents |
| `Settings.Balanced` | `Scout.App` | `SettingsBalanced` | Automático | Automatic |
| `Settings.Economy` | `Scout.App` | `SettingsEconomy` | Ligero | Light |
| `Settings.Performance` | `Scout.App` | `SettingsPerformance` | Máximo rendimiento | Maximum performance |
| `Settings.Color` | `Scout.App` | `SettingsColor` | Color de Scout | Scout color |
| `Settings.Mascot` | `Scout.App` | `SettingsMascot` | Mascota de Scout | Scout mascot |
| `Settings.Paths` | `Scout.App` | `SettingsPaths` | Rutas efectivas del motor | Effective engine paths |
| `Updates.Title` | `Scout.App` | `UpdatesTitle` | Actualizaciones | Updates |
| `Updates.Check` | `Scout.App` | `UpdatesCheck` | Buscar actualizaciones | Check for updates |
| `Updates.Now` | `Scout.App` | `UpdatesNow` | Comprobar ahora | Check now |
| `Updates.Notify` | `Scout.App` | `UpdatesNotify` | Avisar | Notify me |
| `Updates.PreferenceHint` | `Scout.App` | `UpdatesPreferenceHint` | Scout avisa; tú decides cuándo instalar. | Scout notifies you; you choose when to install. |
| `Updates.PrivacyHint` | `Scout.App` | `UpdatesPrivacyHint` | Instalador público; tus archivos permanecen en tu PC. | Public installer; your files stay on your PC. |
| `Updates.Notice` | `Scout.App` | `UpdatesNotice` | Scout {0} está disponible. Abre el aviso para revisar la versión. | Scout {0} is available. Open this notice to review the release. |
| `Updates.Policy` | `Scout.App` | `UpdatesPolicy` | Avisar y pedir confirmación antes de actualizar. El instalador será público y el código seguirá privado. Las actualizaciones conservarán tus archivos, índices, modelos y preferencias. | Notify and request confirmation before updating. The installer will be public and source code will remain private. Updates will preserve your files, indexes, models, and preferences. |
| `Updates.Unconfigured` | `Scout.App` | `UpdatesUnconfigured` | El canal público todavía no está configurado. Scout no puede comprobar nuevas versiones hasta que se publique y verifique la fuente de distribución. | The public channel is not configured yet. Scout cannot check for new versions until the distribution source is published and verified. |
| `Updates.Checking` | `Scout.App` | `UpdatesChecking` | Comprobando versiones… | Checking for updates… |
| `Updates.Current` | `Scout.App` | `UpdatesCurrent` | No hay actualizaciones publicadas para tu versión en este canal. | No updates are currently offered for your version on this channel. |
| `Updates.Latest` | `Scout.App` | `UpdatesLatest` | Tienes la versión más reciente. | You have the latest version. |
| `Updates.Available` | `Scout.App` | `UpdatesAvailable` | Scout {0} está disponible. Puedes revisar los detalles de la versión. | Scout {0} is available. You can review the release details. |
| `Updates.Failed` | `Scout.App` | `UpdatesFailed` | No se pudo comprobar la versión. Puedes reintentar; Scout sigue disponible. | Could not check for updates. You can retry; Scout remains available. |
| `Updates.Ready` | `Scout.App` | `UpdatesReady` | Puedes comprobar si hay una nueva versión. | You can check for a new version. |
| `Updates.OpenRelease` | `Scout.App` | `UpdatesOpenRelease` | Ver versión publicada | View published release |
| `Updates.OpenFailed` | `Scout.App` | `UpdatesOpenFailed` | No se pudo abrir la página. | Could not open the page. |
| `Updater.Label` | `Scout.App` | `UpdaterLabel` | Actualizador | Updater |
| `Updater.Headline` | `Scout.App` | `UpdaterHeadline` | Scout {0} está lista | Scout {0} is ready |
| `Updater.OfferDetail` | `Scout.App` | `UpdaterOfferDetail` | {0}. Puedes seguir usando Scout mientras se descarga. | {0}. You can keep using Scout while it downloads. |
| `Updater.Start` | `Scout.App` | `UpdaterStart` | Actualizar | Update |
| `Updater.DownloadingTitle` | `Scout.App` | `UpdaterDownloadingTitle` | Descargando Scout {0} | Downloading Scout {0} |
| `Updater.Downloading` | `Scout.App` | `UpdaterDownloading` | {0} % · {1} de {2} | {0}% · {1} of {2} |
| `Updater.LessThanMinute` | `Scout.App` | `UpdaterLessThanMinute` | falta menos de un minuto | less than a minute left |
| `Updater.MinutesLeft` | `Scout.App` | `UpdaterMinutesLeft` | faltan unos {0} minutos | about {0} minutes left |
| `Updater.Verifying` | `Scout.App` | `UpdaterVerifying` | Comprobando el paquete… | Checking the package… |
| `Updater.ReadyTitle` | `Scout.App` | `UpdaterReadyTitle` | Todo listo | All set |
| `Updater.ReadySubtitle` | `Scout.App` | `UpdaterReadySubtitle` | Scout se cerrará, se actualizará y volverá a abrirse. Tus índices y preferencias se conservan. | Scout will close, update and reopen. Your indexes and preferences are kept. |
| `Updater.Later` | `Scout.App` | `UpdaterLater` | Más tarde | Later |
| `Updater.Apply` | `Scout.App` | `UpdaterApply` | Reiniciar | Restart |
| `Updater.OnExit` | `Scout.App` | `UpdaterOnExit` | Al cerrar Scout | When Scout closes |
| `Updater.WhatsNew` | `Scout.App` | `UpdaterWhatsNew` | Lo nuevo | What’s new |
| `Updater.NoNotes` | `Scout.App` | `UpdaterNoNotes` | Mejoras de estabilidad, rendimiento y experiencia. | Stability, performance and experience improvements. |
| `Updater.Failed` | `Scout.App` | `UpdaterFailed` | No se pudo preparar la actualización | The update could not be prepared |
| `Updater.FailedDetail` | `Scout.App` | `UpdaterFailedDetail` | La descarga no se completó. Scout sigue funcionando como siempre. | The download did not finish. Scout keeps working as usual. |
| `Updater.NoConnection` | `Scout.App` | `UpdaterNoConnection` | Se perdió la conexión a internet. Cuando vuelva, inténtalo de nuevo. | The internet connection was lost. Try again when it is back. |
| `Updater.BadPackage` | `Scout.App` | `UpdaterBadPackage` | Lo que llegó no coincide con la versión publicada, así que se descartó. | What arrived does not match the published version, so it was discarded. |
| `Updater.NoSpace` | `Scout.App` | `UpdaterNoSpace` | No queda espacio en el disco para la descarga. | There is no disk space left for the download. |
| `Updater.LaunchFailed` | `Scout.App` | `UpdaterLaunchFailed` | No se pudo abrir el instalador. Inténtalo de nuevo. | The installer could not be opened. Try again. |
| `Updater.Retry` | `Scout.App` | `UpdaterRetry` | Reintentar | Retry |
| `Updates.Install` | `Scout.App` | `UpdatesInstall` | Ver lo nuevo | See what’s new |
| `Updates.ReadyNotice` | `Scout.App` | `UpdatesReadyNotice` | Scout {0} ya se descargó. Abre el aviso para instalarla cuando quieras. | Scout {0} is downloaded. Open this notice to install it whenever you like. |
| `Settings.Motion` | `Scout.App` | `SettingsMotion` | Movimiento | Motion |
| `Settings.MotionHint` | `Scout.App` | `SettingsMotionHint` | Animaciones y transiciones de la interfaz. | Interface animations and transitions. |
| `Settings.Entrance` | `Scout.App` | `SettingsEntrance` | Al abrir y cerrar Scout | When Scout opens and closes |
| `Settings.EntranceHint` | `Scout.App` | `SettingsEntranceHint` | Cómo aparece y se va la barra. | How the bar comes and goes. |
| `Entrance.Capsule` | `Scout.App` | `EntranceCapsule` | Cápsula | Capsule |
| `Entrance.Gather` | `Scout.App` | `EntranceGather` | Se recoge | Gathers |
| `Entrance.Fade` | `Scout.App` | `EntranceFade` | Se apaga | Fades |
| `Entrance.None` | `Scout.App` | `EntranceNone` | De golpe | At once |
| `Settings.WidgetBounce` | `Scout.App` | `SettingsWidgetBounce` | Al abrir los widgets | When the widgets open |
| `Settings.WidgetBounceHint` | `Scout.App` | `SettingsWidgetBounceHint` | Cuánto rebota el cristal al abrirse: suave es 10 %; con más rebote, 25 %, como antes. | How much the glass bounces as it opens: soft is 10%; livelier is 25%, as before. |
| `WidgetBounce.Soft` | `Scout.App` | `WidgetBounceSoft` | Suave | Soft |
| `WidgetBounce.Lively` | `Scout.App` | `WidgetBounceLively` | Con más rebote | Livelier |
| `Settings.MonitorHint` | `Scout.App` | `SettingsMonitorHint` | Dónde aparece Scout al abrirlo. | Where Scout appears when opened. |
| `Settings.WindowsKey` | `Scout.App` | `SettingsWindowsKey` | Tecla Windows | Windows key |
| `Settings.WindowsKeyHint` | `Scout.App` | `SettingsWindowsKeyHint` | Usar Windows sola para mostrar Scout. | Press the Windows key alone to show Scout. |
| `Settings.HoldWindows` | `Scout.App` | `SettingsHoldWindows` | Mantener Windows para hablar | Hold Windows to talk |
| `Settings.HoldWindowsHint` | `Scout.App` | `SettingsHoldWindowsHint` | Con la tecla Windows encendida: un toque abre Scout, sostenerla lo pone a escuchar. | With the Windows key on: a tap opens Scout, holding it makes it listen. |
| `Settings.KeyBridgeUpdate` | `Scout.App` | `SettingsKeyBridgeUpdate` | Actualizar | Update |
| `Settings.KeyBridgeOld` | `Scout.App` | `SettingsKeyBridgeOld` | Actualízalo para hablarle a Scout con la tecla Windows. | Update it to talk to Scout with the Windows key. |
| `Settings.KeyBridge` | `Scout.App` | `SettingsKeyBridge` | Tecla Windows sobre ventanas de administrador | Windows key over administrator windows |
| `Settings.KeyBridgeHint` | `Scout.App` | `SettingsKeyBridgeHint` | Para que también abra Scout con el Administrador de tareas delante. Windows te pide permiso. | Opens Scout with Task Manager in front too. Windows asks for your permission. |
| `Settings.KeyBridgePrepare` | `Scout.App` | `SettingsKeyBridgePrepare` | Preparar | Set up |
| `Settings.KeyBridgeRemove` | `Scout.App` | `SettingsKeyBridgeRemove` | Quitar | Remove |
| `Settings.KeyBridgeUnavailable` | `Scout.App` | `SettingsKeyBridgeUnavailable` | No incluido aquí | Not bundled here |
| `Settings.KeyBridgeMove` | `Scout.App` | `SettingsKeyBridgeMove` | Usar aquí | Use here |
| `Settings.KeyBridgeElsewhere` | `Scout.App` | `SettingsKeyBridgeElsewhere` | Ahora trabaja para otra copia de Scout. Pásalo a esta para usarlo aquí. | It currently works for another copy of Scout. Move it here to use it in this one. |
| `Settings.KeyBridgeFailed` | `Scout.App` | `SettingsKeyBridgeFailed` | No se pudo preparar la tecla Windows. Scout sigue como estaba. | The Windows key could not be set up. Scout stays as it was. |
| `Settings.KeyBridgeOffer` | `Scout.App` | `KeyBridgeOffer` | La tecla Windows no abre Scout sobre ventanas de administrador, como el Administrador de tareas. | The Windows key does not open Scout over administrator windows, such as Task Manager. |
| `Settings.KeyBridgeOfferAccept` | `Scout.App` | `KeyBridgeOfferAccept` | Activar | Turn on |
| `Settings.KeyBridgeOfferDone` | `Scout.App` | `KeyBridgeOfferDone` | La tecla Windows ya abre Scout también ahí. | The Windows key now opens Scout there too. |
| `Settings.KeyBridgeOfferLate` | `Scout.App` | `KeyBridgeOfferLate` | El permiso quedó dado, pero la tecla aún no responde ahí. Vuelve a abrir Scout. | The permission is granted, but the key does not answer there yet. Reopen Scout. |
| `Settings.Shortcut` | `Scout.App` | `SettingsShortcut` | Atajo alternativo | Alternate shortcut |
| `Settings.ShortcutPage` | `Scout.App` | `ShortcutPage` | Atajos | Shortcuts |
| `Settings.SearchPage` | `Scout.App` | `SearchPage` | Búsqueda | Search |
| `Settings.CapturePrompt` | `Scout.App` | `CapturePrompt` | Pulsa una combinación · Esc para cancelar | Press a shortcut · Esc to cancel |
| `Settings.EditShortcut` | `Scout.App` | `EditShortcut` | Cambiar atajo | Change shortcut |
| `Settings.ChooseShortcut` | `Scout.App` | `ChooseShortcut` | Personalizar… | Customize… |
| `Settings.ShortcutHint` | `Scout.App` | `SettingsShortcutHint` | Pulsa modificadores y una tecla para cambiarlo. | Press modifiers and a key to change it. |
| `Settings.Startup` | `Scout.App` | `SettingsStartup` | Inicio automático | Start with Windows |
| `Settings.StartupHint` | `Scout.App` | `SettingsStartupHint` | Iniciar Scout al entrar en Windows. | Start Scout when you sign in to Windows. |
| `Settings.Ntfs` | `Scout.App` | `SettingsNtfs` | Lectura rápida del disco | Fast disk reading |
| `Settings.NtfsHint` | `Scout.App` | `SettingsNtfsHint` | Componente integrado de Scout para MFT/USN. Consulta su estado o completa su autorización. | Scout's integrated MFT/USN component. Check its status or complete authorization. |
| `Settings.Configure` | `Scout.App` | `SettingsConfigure` | Configurar… | Configure… |
| `Settings.Compact` | `Scout.App` | `SettingsCompact` | Barra compacta | Compact bar |
| `Settings.CompactHint` | `Scout.App` | `SettingsCompactHint` | Abrir Scout como barra de búsqueda. | Open Scout as a search bar. |
| `Settings.Favorites` | `Scout.App` | `SettingsFavorites` | Favoritos automáticos | Automatic favorites |
| `Settings.FavoritesHint` | `Scout.App` | `SettingsFavoritesHint` | Aprender de las aperturas realizadas desde Scout. | Learn from items opened through Scout. |
| `Settings.Learning` | `Scout.App` | `SettingsLearning` | Recordar mis elecciones de búsqueda | Remember my search choices |
| `Settings.LearningHint` | `Scout.App` | `SettingsLearningHint` | Guarda consultas y archivos elegidos sólo en este equipo, hasta 90 días. Desactivarlo borra este aprendizaje; la telemetría no guarda consultas. | Store queries and selected files only on this computer for up to 90 days. Turning this off deletes that learning; telemetry does not store queries. |
| `Settings.LocalSearch` | `Scout.App` | `SettingsLocalSearch` | Preferencias de búsqueda locales | Local search preferences |
| `Settings.LocalSearchHint` | `Scout.App` | `SettingsLocalSearchHint` | Elimina las asociaciones guardadas entre consultas y archivos. | Delete saved associations between queries and files. |
| `Settings.Forget` | `Scout.App` | `SettingsForget` | Olvidar aprendizaje | Forget learning |
| `Settings.Scroll` | `Scout.App` | `SettingsScroll` | Desplazamiento suavizado | Smooth scrolling |
| `Settings.ScrollHint` | `Scout.App` | `SettingsScrollHint` | Suavizar el recorrido de listas y paneles. | Smooth scrolling in lists and panels. |
| `Settings.IconHint` | `Scout.App` | `SettingsIconHint` | Estilo de los botones y las acciones. | Style of buttons and actions. |
| `Settings.MeaningHint` | `Scout.App` | `SettingsMeaningHint` | Procesar los documentos localmente en tu PC. | Process documents locally on your PC. |
| `Settings.OcrHint` | `Scout.App` | `SettingsOcrHint` | OCR local de imágenes y PDF sin texto. La siguiente actualización procesa los formatos pendientes con límites de páginas y tamaño. | Local OCR for images and PDFs without text. The next index refresh processes pending formats within page and size limits. |
| `Settings.PdfOcrHint` | `Scout.App` | `SettingsPdfOcrHint` | Reconocer páginas escaneadas y zonas de imagen de PDF mixtos; conserva texto, página y región sin reprocesar páginas confirmadas. | Recognize scanned pages and image regions in mixed PDFs; retain text, page, and region without reprocessing confirmed pages. |
| `Settings.OcrMissing` | `Scout.App` | `SettingsOcrMissing` | No hay idiomas OCR instalados en Windows. | No OCR languages are installed in Windows. |
| `Settings.OcrLanguageHint` | `Scout.App` | `SettingsOcrLanguageHint` | Usar un idioma ya instalado en Windows. | Use a language already installed in Windows. |
| `Settings.MediaHint` | `Scout.App` | `SettingsMediaHint` | Buscar imágenes, páginas PDF, audio y frames de video con EmbeddingGemma 2. Requiere el motor nativo y sus componentes instalados; Indexar por significado incorpora los medios. | Search images, PDF pages, audio, and video frames with EmbeddingGemma 2. Requires the native engine and its installed components; semantic indexing incorporates media. |
| `Settings.AudioHint` | `Scout.App` | `SettingsAudioHint` | Canal complementario para texto literal. Requiere los motores de transcripción locales configurados. | Additional channel for literal text. Requires configured local transcription engines. |
| `Settings.EngineHint` | `Scout.App` | `SettingsEngineHint` | El nativo crea su propio índice. El progreso FP32 se conserva para volver al motor anterior. | The native engine creates its own index. FP32 progress is retained so you can return to the previous engine. |
| `Settings.NativeOnlyHint` | `Scout.App` | `SettingsNativeOnlyHint` | Esta edición usa llama.cpp. Los índices FP32 anteriores se conservan; continuarlos requiere la compilación de referencia. | This edition uses llama.cpp. Previous FP32 indexes are retained; continuing them requires the reference build. |
| `Settings.NativeDeviceHint` | `Scout.App` | `SettingsNativeDeviceHint` | Auto usa una GPU dedicada compatible con corriente y CPU en batería. Auto con integrada permite una GPU integrada al desconectar; también puedes elegir un dispositivo fijo. | Auto uses a compatible dedicated GPU on AC power and CPU on battery. Auto with integrated GPU allows an integrated GPU on battery; you can also choose a fixed device. |
| `Settings.IntegratedAuto` | `Scout.App` | `SettingsIntegratedAuto` | Auto con integrada | Auto with integrated GPU |
| `Settings.Integrated` | `Scout.App` | `SettingsIntegrated` | Integrada | Integrated GPU |
| `Settings.Runtime` | `Scout.App` | `SettingsRuntime` | Ejecutable nativo | Native executable |
| `Settings.Model` | `Scout.App` | `SettingsModel` | Modelo nativo | Native model |
| `Settings.RuntimeHint` | `Scout.App` | `SettingsRuntimeHint` | Vacío: detectar el runtime instalado. Si no está instalado, indica su ruta absoluta; la búsqueda de nombres y texto sigue disponible. | Leave empty to detect the installed runtime. If absent, specify its absolute path; name and text search remain available. |
| `Settings.ModelHint` | `Scout.App` | `SettingsModelHint` | Vacío: detectar el modelo GGUF Q8 instalado. No se descarga automáticamente; no es necesario para buscar nombres y texto. | Leave empty to detect the installed GGUF Q8 model. It is not downloaded automatically and is not needed for name and text search. |
| `Settings.PathsHint` | `Scout.App` | `SettingsPathsHint` | Detectar archivos no confirma que el motor funcione. La verificación se realiza al usarlo. | Detecting files does not confirm that the engine works. It is verified when used. |
| `Settings.FP32Hint` | `Scout.App` | `SettingsFP32Hint` | Sólo para PyTorch FP32. Con llama.cpp usa Dispositivo del motor nativo. En FP32, Auto usa NVIDIA con corriente y CPU en batería; CUDA fuerza NVIDIA. | Only for PyTorch FP32. For llama.cpp use Native engine device. In FP32, Auto uses NVIDIA on AC power and CPU on battery; CUDA forces NVIDIA. |
| `Settings.ScopeHint` | `Scout.App` | `SettingsScopeHint` | Documentos omite código y datos. Los cambios se guardan para las siguientes tareas. | Documents excludes code and data. Changes are saved for subsequent tasks. |
| `Settings.ProcessingHint` | `Scout.App` | `SettingsProcessingHint` | Ajusta el uso de CPU, disco, lotes de llama.cpp y retiro en reposo (Ligero, Automático o Máximo rendimiento). | Controls CPU, disk, llama.cpp batching, and idle retirement (Light, Automatic, or Maximum performance). |
| `Settings.ColorHint` | `Scout.App` | `SettingsColorHint` | Se aplica a la mascota, las ventanas, la bandeja y los accesos. | Applies to the mascot, windows, tray, and shortcuts. |
| `Settings.ColorHint.Brief` | `Scout.App` | `SettingsColorHintBrief` | El de Abrir, los interruptores y la mascota. | The one for Open, the switches and the mascot. |
| `Settings.MascotHint` | `Scout.App` | `SettingsMascotHint` | El mismo símbolo en toda la aplicación. | The same symbol throughout the application. |
| `Search.ExecutableKind` | `Scout.App` | `SearchExecutableKind` | Ejecutable | Executable |
| `Search.ExecutableFile` | `Scout.App` | `SearchExecutableFile` | Archivo ejecutable · {0} | Executable file · {0} |
| `Shortcut.Bridge` | `Scout.App` | `ShortcutBridge` | Principal: Windows (auxiliar protegido conectado)<br>Alternativo: {0} ({1}) | Primary: Windows (protected helper connected)<br>Alternate: {0} ({1}) |
| `Shortcut.LegacyHelper` | `Scout.App` | `ShortcutLegacyHelper` | Auxiliar anterior conectado; la próxima actualización incorpora comprobación de salud. | Previous helper connected; the next update adds health monitoring. |
| `Shortcut.Health` | `Scout.App` | `ShortcutHealth` | Renovaciones del capturador: {0} · pulsaciones atendidas: {1} · pendientes: {2} · última entrega a interfaz: {3} ms. | Capture renewals: {0} · handled taps: {1} · pending: {2} · last UI delivery: {3} ms. |
| `Status.TextSemantic` | `Scout.App` | `StatusTextSemantic` | Texto · búsqueda por significado | Text · semantic search |
| `Status.Multimedia` | `Scout.App` | `StatusMultimedia` | Multimedia · imágenes, PDF, audio y vídeo | Media · images, PDF, audio and video |
| `Status.Available` | `Scout.App` | `StatusAvailable` | La búsqueda está disponible mientras Scout actualiza los índices. | Search is available while Scout updates the indexes. |
| `Status.Preparing` | `Scout.App` | `StatusPreparing` | Preparando el índice local… | Preparing the local index… |
| `StatusTile.FilesTitle` | `Scout.App` | `StatusTileFilesTitle` | Contenido de archivos | File contents |
| `StatusTile.Checking` | `Scout.App` | `StatusTileChecking` | Consultando… | Checking… |
| `StatusTile.ReviewingChanges` | `Scout.App` | `StatusTileReviewingChanges` | Revisando cambios | Checking for changes |
| `StatusTile.ApplyingChanges` | `Scout.App` | `StatusTileApplyingChanges` | Aplicando cambios | Applying changes |
| `StatusTile.ReadingContents` | `Scout.App` | `StatusTileReadingContents` | Leyendo contenido | Reading contents |
| `StatusTile.UpToDate` | `Scout.App` | `StatusTileUpToDate` | Al día | Up to date |
| `StatusTile.FilesRead` | `Scout.App` | `StatusTileFilesRead` | {0:N0} de {1:N0} archivos leídos | {0:N0} of {1:N0} files read |
| `StatusTile.ChangeCheck` | `Scout.App` | `StatusTileChangeCheck` | Revisión de cambios: {0:F0}% | Change check: {0:F0}% |
| `StatusTile.MeaningTitle` | `Scout.App` | `StatusTileMeaningTitle` | Búsqueda por significado | Search by meaning |
| `StatusTile.TurnedOff` | `Scout.App` | `StatusTileTurnedOff` | Desactivada | Turned off |
| `StatusTile.TurnOnInPreferences` | `Scout.App` | `StatusTileTurnOnInPreferences` | Actívala en Preferencias | Turn it on in Preferences |
| `StatusTile.VerifyingEngine` | `Scout.App` | `StatusTileVerifyingEngine` | Verificando motor | Checking engine |
| `StatusTile.Processing` | `Scout.App` | `StatusTileProcessing` | Procesando | Processing |
| `StatusTile.NotChecked` | `Scout.App` | `StatusTileNotChecked` | Sin verificar | Not checked |
| `StatusTile.UseVerifyEngine` | `Scout.App` | `StatusTileUseVerifyEngine` | Usa «Verificar motor» para medirla | Use “Verify engine” to measure it |
| `StatusTile.Paused` | `Scout.App` | `StatusTilePaused` | En pausa | Paused |
| `StatusTile.Pending` | `Scout.App` | `StatusTilePending` | Pendiente | Pending |
| `StatusTile.WaitingForText` | `Scout.App` | `StatusTileWaitingForText` | Esperando texto | Waiting for text |
| `StatusTile.Documents` | `Scout.App` | `StatusTileDocuments` | {0:N0} de {1:N0} documentos | {0:N0} of {1:N0} documents |
| `StatusTile.FilesToRead` | `Scout.App` | `StatusTileFilesToRead` | Faltan {0:N0} archivos por leer | {0:N0} files still to read |
| `StatusTile.MediaTitle` | `Scout.App` | `StatusTileMediaTitle` | Imágenes, PDF y audio | Images, PDF and audio |
| `StatusTile.NoDataYet` | `Scout.App` | `StatusTileNoDataYet` | Sin datos aún | No data yet |
| `StatusTile.FilesSaved` | `Scout.App` | `StatusTileFilesSaved` | {0:N0} archivos guardados | {0:N0} files saved |
| `StatusTile.PdfPages` | `Scout.App` | `StatusTilePdfPages` | PDF: {0} de las páginas | PDF: {0} of pages |
| `StatusTile.AudioVideo` | `Scout.App` | `StatusTileAudioVideo` | Audio y video: {0} | Audio and video: {0} |
| `StatusTile.Engine` | `Scout.App` | `StatusTileEngine` | Motor: {0} · Modo: {1} | Engine: {0} · Mode: {1} |
| `StatusTile.Memory` | `Scout.App` | `StatusTileMemory` |  · Memoria: {0} |  · Memory: {0} |
| `Search.Failed` | `Scout.App` | `SearchFailed` | No se pudo completar la búsqueda. Inténtalo de nuevo. | Search could not be completed. Please try again. |
| `Storage.Refresh` | `Scout.App` | `StorageRefresh` | Actualizar medición | Refresh measurement |
| `Search.ShowMore` | `Scout.App` | `SearchShowMore` | Mostrar más resultados | Show more results |
| `Search.LoadingMore` | `Scout.App` | `SearchLoadingMore` | Cargando más resultados… | Loading more results… |
| `Storage.Measuring` | `Scout.App` | `StorageMeasuring` | Midiendo almacenamiento… | Measuring storage… |
| `Storage.LocalScope` | `Scout.App` | `StorageLocalScope` | {0:N0} archivos medidos por espacio asignado en el disco local · {1:N0} elementos de nube no locales omitidos · {2:N0} tamaños no disponibles. No se descargan archivos para medirlos. El resto permanece sin clasificar; el desglose de Scout conserva tamaños lógicos. | {0:N0} files measured by space allocated on the local disk · {1:N0} non-local cloud entries skipped · {2:N0} unavailable sizes. Files are not downloaded for measurement. The remainder stays unclassified; Scout's own breakdown retains logical sizes. |
| `Storage.MeasuringCategories` | `Scout.App` | `StorageMeasuringCategories` | Clasificando el almacenamiento… | Classifying storage… |
| `Storage.MeasuredAt` | `Scout.App` | `StorageMeasuredAt` | Medición: {0}. Actualiza para revisar cambios. | Measured: {0}. Refresh to check changes. |
| `Storage.ReadOnly` | `Scout.App` | `StorageReadOnly` | La búsqueda sigue disponible. Solo se leen tamaños de archivos. | Search remains available. Only file sizes are read. |
| `Storage.Total` | `Scout.App` | `StorageTotal` | {0} de Scout | {0} used by Scout |
| `Storage.Shared` | `Scout.App` | `StorageShared` | Además: {0} de archivos compartidos del modelo o motor. | Plus {0} of shared model or engine files. |
| `Storage.Note` | `Scout.App` | `StorageNote` | Tamaños lógicos; pueden diferir del espacio físico ocupado. No se examina el resto del disco ni se borra nada. Los componentes compartidos de Windows y dependencias externas no medidas quedan en Otros. | Logical sizes may differ from physical disk usage. The rest of the drive is not scanned and nothing is deleted. Shared Windows components and unmeasured external dependencies remain in Other. |
| `Storage.Partial` | `Scout.App` | `StoragePartial` | Medición parcial: límites, enlaces o archivos no accesibles. | Partial measurement: limits, links or inaccessible files. |
| `Storage.Error` | `Scout.App` | `StorageError` | No se pudo completar la medición | Measurement could not be completed |
| `Storage.Drive` | `Scout.App` | `StorageDrive` | Disco | Drive |
| `Storage.DriveSummary` | `Scout.App` | `StorageDriveSummary` | {0} usados de {1} · {2} libres | {0} used of {1} · {2} free |
| `Storage.Unknown` | `Scout.App` | `StorageUnknown` | No disponible | Unavailable |
| `Storage.DiskScout` | `Scout.App` | `StorageDiskScout` | Scout y archivos compartidos medidos | Scout and measured shared files |
| `Storage.Other` | `Scout.App` | `StorageOther` | Otros y espacio no atribuido | Other and unattributed space |
| `Storage.Free` | `Scout.App` | `StorageFree` | Libre | Free |
| `Storage.Breakdown` | `Scout.App` | `StorageBreakdown` | Desglose de Scout | Scout breakdown |
| `Storage.Files` | `Scout.App` | `StorageFiles` | {0:N0} archivos | {0:N0} files |
| `Storage.Issues` | `Scout.App` | `StorageIssues` | {0:N0} sin acceso · {1:N0} enlaces omitidos | {0:N0} inaccessible · {1:N0} links skipped |
| `Storage.Missing` | `Scout.App` | `StorageMissing` | Carpeta o archivo no presente | Folder or file not present |
| `Storage.Details` | `Scout.App` | `StorageDetails` | Archivos de índice más grandes | Largest index files |
| `Storage.Bucket.Application` | `Scout.App` | `StorageBucketApplication` | Programa | Program |
| `Storage.Bucket.Runtime` | `Scout.App` | `StorageBucketRuntime` | Motor y herramientas de procesamiento | Engine and processing tools |
| `Storage.Bucket.Indexes` | `Scout.App` | `StorageBucketIndexes` | Índices y bases de datos | Indexes and databases |
| `Storage.Bucket.Models` | `Scout.App` | `StorageBucketModels` | Modelos locales | Local models |
| `Storage.Bucket.Cache` | `Scout.App` | `StorageBucketCache` | Caché y vistas previas | Cache and previews |
| `Storage.Bucket.Profile` | `Scout.App` | `StorageBucketProfile` | Ajustes, registros y otros datos | Settings, logs and other data |
| `Storage.Bucket.SharedModels` | `Scout.App` | `StorageBucketSharedModels` | Modelo compartido de Hugging Face | Shared Hugging Face model |
| `Storage.Bucket.External` | `Scout.App` | `StorageBucketExternal` | Archivos externos configurados (compartidos) | Configured external files (shared) |
| `Storage.Role.Wal` | `Scout.App` | `StorageRoleWal` | Registro WAL de SQLite | SQLite WAL log |
| `Storage.Role.Shm` | `Scout.App` | `StorageRoleShm` | Coordinación de SQLite | SQLite coordination |
| `Storage.Role.Semantic` | `Scout.App` | `StorageRoleSemantic` | Contenido y vectores semánticos | Semantic content and vectors |
| `Storage.Role.Index` | `Scout.App` | `StorageRoleIndex` | Catálogo y búsqueda de texto | Catalog and text search |
| `Storage.Role.Database` | `Scout.App` | `StorageRoleDatabase` | Base de datos | Database |
| `Category.0` | `Scout.Core` | `CategorySession` | Sesión | Session |
| `Category.1` | `Scout.Core` | `CategoryPower` | Energía | Power |
| `Category.2` | `Scout.Core` | `CategoryWindows` | Ventanas | Windows |
| `Category.3` | `Scout.Core` | `CategoryMedia` | Multimedia | Media |
| `Category.4` | `Scout.Core` | `CategoryUtilities` | Utilidades | Utilities |
| `Category.5` | `Scout.Core` | `CategoryTools` | Herramientas | Tools |
| `Category.6` | `Scout.Core` | `CategoryDisplay` | Pantalla | Display |
| `Category.7` | `Scout.Core` | `CategoryAccessibility` | Accesibilidad | Accessibility |
| `Category.8` | `Scout.Core` | `CategoryPersonalization` | Personalización | Personalization |
| `Category.9` | `Scout.Core` | `CategorySystem` | Sistema | System |
| `Category.10` | `Scout.Core` | `CategoryNetwork` | Red | Network |
| `Category.11` | `Scout.Core` | `CategoryDevices` | Dispositivos | Devices |
| `Category.12` | `Scout.Core` | `CategoryApplications` | Aplicaciones | Applications |
| `Category.13` | `Scout.Core` | `CategoryAccounts` | Cuentas | Accounts |
| `Category.14` | `Scout.Core` | `CategoryTimeLanguage` | Idioma y hora | Time and language |
| `Category.15` | `Scout.Core` | `CategoryPrivacy` | Privacidad | Privacy |
| `Category.16` | `Scout.Core` | `CategorySecurity` | Seguridad | Security |
| `Category.17` | `Scout.Core` | `CategoryUpdates` | Actualizaciones | Updates |
| `Category.18` | `Scout.Core` | `CategoryGaming` | Juegos | Gaming |
| `Category.Audio` | `Scout.Core` | `CategoryAudio` | Audio | Audio |
| `Settings.EnginePathsStatus` | `Scout.App` | `SettingsEnginePathsStatus` | Runtime: {0}<br>Modelo: {1}<br>Nombres y texto guardado siguen disponibles. | Runtime: {0}<br>Model: {1}<br>Name and saved-text search remain available. |
| `Surface.0` | `Scout.App` | `AdvancedEngineConfiguration` | Configuración avanzada del motor | Advanced engine configuration |
| `Surface.1` | `Scout.App` | `LocalEngineInstalledCustom` | Motor local instalado. Las rutas personalizadas están en la configuración avanzada. | Local engine installed. Custom paths are in advanced configuration. |
| `Surface.2` | `Scout.App` | `UnavailableLowercase` | no disponible | unavailable |
| `Surface.3` | `Scout.App` | `PendingApplication` | Pendiente de aplicar | Pending application |
| `Surface.4` | `Scout.App` | `Applying` | Aplicando… | Applying… |
| `Surface.5` | `Scout.App` | `SavedApplicationPending` | Guardado · aplicación pendiente | Saved · application pending |
| `Surface.6` | `Scout.App` | `SavedNextTasks` | ✓ Guardado · próximas tareas | ✓ Saved · next tasks |
| `Surface.7` | `Scout.App` | `ChangesSavedWorkProgress` | Los cambios están guardados. El trabajo en curso conserva su configuración; las siguientes tareas usarán los nuevos ajustes. | Changes are saved. Work in progress keeps its configuration; subsequent tasks will use the new settings. |
| `Surface.8` | `Scout.App` | `AutomaticDetection` | Detección automática | Automatic detection |
| `Surface.9` | `Scout.App` | `Storage` | Almacenamiento | Storage |
| `Surface.10` | `Scout.App` | `ScoutProjectFolders` | Scout · Carpetas de proyectos | Scout · Project folders |
| `Surface.11` | `Scout.App` | `SelectOnlyFoldersYou` | Selecciona solo carpetas que quieras buscar. Se excluyen dependencias, compilaciones y archivos ocultos. | Select only folders you want to search. Dependencies, build outputs, and hidden files are excluded. |
| `Surface.12` | `Scout.App` | `FoldersSearch` | Carpetas a buscar | Folders to search |
| `Surface.13` | `Scout.App` | `ExcludedFolders` | Carpetas excluidas | Excluded folders |
| `Surface.14` | `Scout.App` | `AddFolder` | Añadir carpeta | Add folder |
| `Surface.15` | `Scout.App` | `ProjectFolder` | Carpeta de proyecto | Project folder |
| `Surface.16` | `Scout.App` | `Remove` | Quitar | Remove |
| `Surface.17` | `Scout.App` | `Save` | Guardar | Save |
| `Surface.18` | `Scout.App` | `ScoutFavorites` | Scout · Favoritos | Scout · Favorites |
| `Surface.19` | `Scout.App` | `PinnedItemsKeepYour` | Fijados conserva tu orden. Frecuentes aprende de las aperturas realizadas desde Scout. | Pinned items keep your order. Frequent items learn from launches made through Scout. |
| `Surface.20` | `Scout.App` | `SaveChanges` | Guardar cambios | Save changes |
| `Surface.21` | `Scout.App` | `Pinned` | Fijados | Pinned |
| `Surface.22` | `Scout.App` | `Frequent` | Frecuentes | Frequent |
| `Surface.23` | `Scout.App` | `NoPinnedFavoritesYet` | Todavía no has fijado favoritos. Añade una aplicación, archivo, carpeta o comando, o fija uno de tus frecuentes. | No pinned favorites yet. Add an application, file, folder, or command, or pin a frequent item. |
| `Surface.24` | `Scout.App` | `LaunchesFromScout` | {0} aperturas desde Scout | {0} launches from Scout |
| `Surface.25` | `Scout.App` | `NoSuggestionsYetOpen` | Aún no hay sugerencias. Abre aplicaciones o archivos desde Scout al menos dos veces. También se aprovecha tu historial guardado; no se observa lo que abres fuera de Scout. | No suggestions yet. Open apps or files through Scout at least twice. Saved history is also used; Scout does not observe what you open elsewhere. |
| `Surface.26` | `Scout.App` | `AutomaticLearningOffEnable` | El aprendizaje automático está desactivado. Puedes activarlo en Ajustes → General. Tus favoritos fijados siguen disponibles. | Automatic learning is off. Enable it in Settings → General. Your pinned favorites remain available. |
| `Surface.27` | `Scout.App` | `Edit` | Editar | Edit |
| `Surface.28` | `Scout.App` | `MoveUp` | Subir | Move up |
| `Surface.29` | `Scout.App` | `MoveDown` | Bajar | Move down |
| `Surface.30` | `Scout.App` | `Back` | Volver | Back |
| `Surface.31` | `Scout.App` | `Choose` | Elegir | Choose |
| `Surface.32` | `Scout.App` | `TypeToFilterCaption` | Escribe para filtrar {0} | Type to filter {0} |
| `Surface.33` | `Scout.App` | `SearchCaption` | Buscar {0} | Search {0} |
| `Surface.34` | `Scout.App` | `Applications` | aplicaciones | applications |
| `Surface.35` | `Scout.App` | `Commands` | comandos | commands |
| `Surface.36` | `Scout.App` | `PinFavorites` | Fijar en favoritos | Pin to favorites |
| `Surface.37` | `Scout.App` | `HideSuggestion` | Ocultar sugerencia | Hide suggestion |
| `Surface.38` | `Scout.App` | `Name` | Nombre | Name |
| `Surface.39` | `Scout.App` | `AliasOptional` | Alias (opcional) | Alias (optional) |
| `Surface.40` | `Scout.App` | `GlobalShortcutOptional` | Atajo global (opcional) | Global shortcut (optional) |
| `Surface.41` | `Scout.App` | `NoShortcut` | Sin atajo | No shortcut |
| `Surface.42` | `Scout.App` | `ClearShortcutBackspaceDelete` | Borrar el atajo: Retroceso o Suprimir. | Clear the shortcut: Backspace or Delete. |
| `Surface.43` | `Scout.App` | `SaveFavorite` | Guardar favorito | Save favorite |
| `Surface.44` | `Scout.App` | `ScoutEditFavorite` | Scout · Editar favorito | Scout · Edit favorite |
| `Surface.45` | `Scout.App` | `ScoutConfirm` | Scout · Confirmar | Scout · Confirm |
| `Surface.46` | `Scout.App` | `CancelEscape` | Cancelar · Escape | Cancel · Escape |
| `Surface.47` | `Scout.App` | `Cancel` | Cancelar | Cancel |
| `Surface.48` | `Scout.App` | `Confirm` | Confirmar | Confirm |
| `Surface.49` | `Scout.App` | `SelectApplicationFileView` | Selecciona una aplicación o un archivo para ver sus detalles. | Select an application or file to view its details. |
| `Surface.50` | `Scout.App` | `FileNoLongerAvailable` | Este archivo ya no está disponible o está fuera de las carpetas permitidas. | This file is no longer available or is outside the allowed folders. |
| `Surface.51` | `Scout.App` | `ThumbnailFirstPage` | Miniatura · primera página | Thumbnail · first page |
| `Surface.52` | `Scout.App` | `FileChangedTextPending` | El archivo cambió; texto pendiente de actualizar. | The file changed; text is pending refresh. |
| `Surface.53` | `Scout.App` | `PreviousTextExtractionPending` | Texto anterior; pendiente de actualizar la extracción. | Previous text; extraction is pending refresh. |
| `Surface.54` | `Scout.App` | `LegacyTextCoverageWas` | Texto heredado; cobertura sin registrar. | Legacy text; coverage was not recorded. |
| `Surface.55` | `Scout.App` | `MatchLocationUnavailable` | Ubicación de la coincidencia no disponible. | Match location unavailable. |
| `Surface.56` | `Scout.App` | `ContentPartiallyAnalyzed` | Contenido analizado parcialmente. | Content partially analyzed. |
| `Surface.57` | `Scout.App` | `ContentNotAnalyzedYet` | Contenido aún sin analizar; disponible por nombre. | Content not analyzed yet; available by name. |
| `Surface.58` | `Scout.App` | `NoTextFoundAnalyzed` | No se encontró texto en el canal analizado. | No text found in the analyzed channel. |
| `Surface.59` | `Scout.App` | `PagePrefix` | Página  | Page  |
| `Surface.60` | `Scout.App` | `AudioMatch` | Coincidencia en audio:  | Audio match:  |
| `Surface.61` | `Scout.App` | `ExpandReadFileContents` | Amplía para leer el contenido del archivo. | Expand to read the file contents. |
| `Surface.62` | `Scout.App` | `ExpandSpace` | Ampliar · Espacio | Expand · Space |
| `Surface.63` | `Scout.App` | `Information` | Información | Information |
| `Surface.64` | `Scout.App` | `ShowLocation` | Ver ubicación | Show location |
| `Surface.65` | `Scout.App` | `BackEsc` | Volver · Esc | Back · Esc |
| `Surface.66` | `Scout.App` | `Type` | Tipo | Type |
| `Surface.67` | `Scout.App` | `Location` | Ubicación | Location |
| `Surface.68` | `Scout.App` | `Target` | Destino | Target |
| `Surface.69` | `Scout.App` | `StopTaskWaitFinish` | Detén la tarea o espera a que termine antes de cambiar el modo. | Stop the task or wait for it to finish before changing mode. |
| `Surface.70` | `Scout.App` | `SelectedWillApplyWhen` | {0} seleccionado. Se aplicará al iniciar el motor. | {0} selected. It will apply when the engine starts. |
| `Surface.71` | `Scout.App` | `ApplicationListAlreadyRefreshing` | La lista de aplicaciones ya se está actualizando. | The application list is already refreshing. |
| `Surface.72` | `Scout.App` | `ApplicationListRefreshed` | Lista de aplicaciones actualizada. | Application list refreshed. |
| `Surface.73` | `Scout.App` | `CouldNotRefresh` | No se pudo actualizar:  | Could not refresh:  |
| `Surface.74` | `Scout.App` | `WaitTaskQueryFinish` | Espera a que termine la tarea o la consulta antes de liberar el modelo. | Wait for the task or query to finish before releasing the model. |
| `Surface.75` | `Scout.App` | `ModelReleased` | Modelo liberado. | Model released. |
| `Surface.76` | `Scout.App` | `FilesHeading` | ARCHIVOS | FILES |
| `Surface.77` | `Scout.App` | `SearchByMeaningHeading` | BÚSQUEDA POR SIGNIFICADO | SEARCH BY MEANING |
| `Surface.78` | `Scout.App` | `EngineResourcesHeading` | MOTOR Y RECURSOS | ENGINE AND RESOURCES |
| `Surface.79` | `Scout.App` | `TimingHeading` | TIEMPOS | TIMING |
| `Surface.80` | `Scout.App` | `TechnicalDetails` | Detalles técnicos | Technical details |
| `Surface.81` | `Scout.App` | `CompleteTechnicalReport` | Informe técnico completo | Complete technical report |
| `Surface.82` | `Scout.App` | `ScoutStatus` | Estado de Scout | Scout status |
| `Surface.83` | `Scout.App` | `Pause` | Pausar | Pause |
| `Surface.84` | `Scout.App` | `Resume` | Reanudar | Resume |
| `Surface.85` | `Scout.App` | `StopTask` | Detener tarea | Stop task |
| `Surface.86` | `Scout.App` | `CancelQuery` | Cancelar consulta | Cancel query |
| `Surface.87` | `Scout.App` | `IndexResume` | Indexar / reanudar | Index / resume |
| `Surface.88` | `Scout.App` | `VerifyEngine` | Verificar motor | Verify engine |
| `Surface.89` | `Scout.App` | `RetryMaintenance` | Reintentar mantenimiento | Retry maintenance |
| `Surface.90` | `Scout.App` | `PendingFiles` | Archivos pendientes | Pending files |
| `Surface.91` | `Scout.App` | `ReadingFilesReasons` | Consultando archivos y motivos… | Reading files and reasons… |
| `Surface.92` | `Scout.App` | `PendingFilesReasons` | Archivos pendientes y motivos | Pending files and reasons |
| `Surface.93` | `Scout.App` | `CopyDiagnostics` | Copiar diagnóstico | Copy diagnostics |
| `Surface.94` | `Scout.App` | `CouldNotVerifyEngine` | No se pudo verificar el motor:  | Could not verify engine:  |
| `Surface.95` | `Scout.App` | `PendingNotMeasured` | pendiente / no medida | pending / not measured |
| `Surface.96` | `Scout.App` | `NoErrorsRecordedCheck` | Sin errores registrados en esta comprobación. | No errors recorded in this check. |
| `Surface.97` | `Scout.App` | `NoDeferredErrorsRecorded` | Sin errores aplazados registrados. | No deferred errors recorded. |
| `Surface.98` | `Scout.App` | `CouldNotReadList` | No se pudo consultar la lista:  | Could not read the list:  |
| `Surface.99` | `Scout.App` | `GraphicsCardsReading` | Tarjetas: consultando… | Graphics cards: reading… |
| `Surface.100` | `Scout.App` | `LocalIndexReading` | Índice local: consultando… | Local index: reading… |
| `Surface.101` | `Scout.App` | `SemanticIndexReading` | Índice semántico: consultando… | Semantic index: reading… |
| `Surface.102` | `Scout.App` | `ProcessTreeNoSample` | Árbol de procesos: sin muestra | Process tree: no sample |
| `Surface.103` | `Scout.App` | `PendingSample` | Pendiente de muestreo | Pending sample |
| `Surface.104` | `Scout.App` | `LocalIndexNamesFiles` | Índice local: {0:N0} nombres · {1:N0} archivos comprobados para contenido · {2:N0} pendientes de extraer/comprobar | Local index: {0:N0} names · {1:N0} files checked for content · {2:N0} pending extraction/checking |
| `Surface.105` | `Scout.App` | `EngineProfilePendingVerification` | Perfil del motor pendiente de verificar. Usa Verificar motor para consultar su índice guardado sin generar embeddings. Este estado no significa que esté vacío. | Engine profile pending verification. Use Verify engine to read its saved index without generating embeddings. This state does not mean it is empty. |
| `Surface.106` | `Scout.App` | `SelectedEngineSavedIndex` | Índice guardado del motor elegido: {0:N0} documentos almacenados · {1:N0} fragmentos completos · {2:N0} fragmentos reanudables | Selected engine's saved index: {0:N0} stored documents · {1:N0} complete fragments · {2:N0} resumable fragments |
| `Surface.107` | `Scout.App` | `PointTimeSample` | muestra puntual | point-in-time sample |
| `Surface.108` | `Scout.App` | `PartialSample` | muestra parcial | partial sample |
| `Surface.109` | `Scout.App` | `Unavailable` | No disponible | Unavailable |
| `Surface.110` | `Scout.App` | `WorkerUnloadedNoActive` | Worker descargado: no hay proceso de modelo activo | Worker unloaded: no active model process |
| `Surface.111` | `Scout.App` | `NoActiveProcess` | Sin proceso activo | No active process |
| `Surface.112` | `Scout.App` | `CouldNotReadPersisted` | No se pudo leer el estado persistente:  | Could not read persisted status:  |
| `Surface.113` | `Scout.App` | `Updating` | Actualizando… | Updating… |
| `Surface.114` | `Scout.App` | `VerifyingProfileNotGenerating` | Verificando perfil; sin generar embeddings | Verifying profile; not generating embeddings |
| `Surface.115` | `Scout.App` | `NoSemanticIndexingProgress` | Sin indexación semántica en curso | No semantic indexing in progress |
| `Surface.116` | `Scout.App` | `Engine` | Motor:  | Engine:  |
| `Surface.117` | `Scout.App` | `Mode` | Modo:  | Mode:  |
| `Surface.118` | `Scout.App` | `ProcessTreeRAM` | RAM del árbol:  | Process tree RAM:  |
| `Surface.119` | `Scout.App` | `FileScan` | Barrido de archivos:  | File scan:  |
| `Surface.120` | `Scout.App` | `SemanticSearch` | Semántica | Semantic search |
| `Surface.121` | `Scout.App` | `LastTask` |  (última tarea) |  (last task) |
| `Surface.122` | `Scout.App` | `TextRemaining` | Restante de texto:  | Text remaining:  |
| `Surface.123` | `Scout.App` | `Calculating` | Calculando | Calculating |
| `Surface.124` | `Scout.App` | `NoActiveSemanticTask` | Sin tarea semántica activa | No active semantic task |
| `Surface.125` | `Scout.App` | `SemanticSpeed` | Velocidad semántica:  | Semantic speed:  |
| `Surface.126` | `Scout.App` | `FragmentsPerSecond` |  fragmentos/s |  fragments/s |
| `Surface.127` | `Scout.App` | `NoSample` | Sin muestra | No sample |
| `Surface.128` | `Scout.App` | `SemanticSearchNoTask` | Semántica: sin tarea iniciada | Semantic search: no task started |
| `Surface.129` | `Scout.App` | `SearchMeaningDisabledPreferences` | La búsqueda por significado está desactivada en Preferencias. | Search by meaning is disabled in Preferences. |
| `Surface.130` | `Scout.App` | `ConfirmedBatchesCanIndexed` | Los lotes confirmados pueden indexarse mientras continúa la comprobación. | Confirmed batches can be indexed while checking continues. |
| `Surface.131` | `Scout.App` | `VerifyingModelProfileNo` | Verificando el perfil del modelo; no se están calculando embeddings. | Verifying model profile; no embeddings are being calculated. |
| `Surface.132` | `Scout.App` | `EngineCPUChosenDevice` | Motor en CPU · dispositivo elegido:  | Engine on CPU · chosen device:  |
| `Surface.133` | `Scout.App` | `MaximumPerformanceDoesNot` | . Máximo rendimiento no fuerza el uso de CUDA. | . Maximum performance does not force CUDA. |
| `Surface.134` | `Scout.App` | `ExcludedEntriesFilesFolders` |  · {0:N0} entradas excluidas (archivos/carpetas) |  · {0:N0} excluded entries (files/folders) |
| `Surface.135` | `Scout.App` | `CheckingFiles` | Comprobando archivos | Checking files |
| `Surface.136` | `Scout.App` | `ApplyingFileChanges` | Aplicando cambios de archivos | Applying file changes |
| `Surface.137` | `Scout.App` | `VerifyingEngine` | Verificando motor | Verifying engine |
| `Surface.138` | `Scout.App` | `NoActivityProgress` | Sin actividad en curso | No activity in progress |
| `Surface.139` | `Scout.App` | `ProblemNeedsAttention` | Hay un problema que requiere atención | A problem needs attention |
| `Storage.Bucket.Native` | `Scout.App` | `StorageBucketNative` | Componente NTFS | NTFS component |
| `Extra.1` | `Scout.App` | `CheckingFilesContent` | Comprobando archivos y contenido | Checking files and content |
| `Extra.2` | `Scout.App` | `SemanticQueryActive` | Consulta semántica activa | Semantic query active |
| `Extra.3` | `Scout.App` | `SemanticIndexingPaused` | Indexación semántica pausada | Semantic indexing paused |
| `Extra.4` | `Scout.App` | `SemanticIndexingActive` | Indexación semántica activa | Semantic indexing active |
| `Extra.5` | `Scout.App` | `NextSemanticBatchPending` | Siguiente lote semántico pendiente | Next semantic batch pending |
| `Extra.6` | `Scout.App` | `VerifyingEngineSavedIndex` | Verificando el motor y su índice guardado | Verifying engine and its saved index |
| `Extra.7` | `Scout.App` | `LastTaskEndedError` | La última tarea terminó con un error; puedes reintentar | The last task ended with an error; you can retry |
| `Extra.8` | `Scout.App` | `NoActiveTasksSaved` | Sin tareas activas · los índices guardados siguen disponibles | No active tasks · saved indexes remain available |
| `Extra.9` | `Scout.App` | `SemanticRetryScheduled` | Reintento semántico programado: {0:HH:mm:ss} | Semantic retry scheduled: {0:HH:mm:ss} |
| `Extra.10` | `Scout.App` | `SavedIndexAvailable` | Índice guardado disponible | Saved index available |
| `Extra.11` | `Scout.App` | `CheckingChangesSavedIndex` | Comprobando cambios · índice guardado disponible | Checking changes · saved index available |
| `Extra.12` | `Scout.App` | `NameCatalogUpDate` | Catálogo de nombres al día · contenido en su propia cola | Name catalog up to date · content in its own queue |
| `Extra.13` | `Scout.App` | `RefreshPausedSavedIndex` | Actualización pausada · índice guardado disponible | Refresh paused · saved index available |
| `Extra.14` | `Scout.App` | `RefreshPausedYourSaved` | Actualización pausada. Tus resultados ya guardados siguen disponibles. | Refresh paused. Your saved results remain available. |
| `Extra.15` | `Scout.App` | `CouldNotCheckIndex` | No se pudo comprobar el índice | Could not check the index |
| `Extra.16` | `Scout.App` | `PendingChangeCheck` | Pendiente de comprobar cambios ·  | Pending change check ·  |
| `Extra.17` | `Scout.App` | `OpeningSavedIndexApplications` | Abriendo índice guardado · las aplicaciones siguen disponibles | Opening saved index · applications remain available |
| `Extra.65` | `Scout.App` | `OptimizingStorage` | Optimizando almacenamiento (una sola vez) · {0} · la búsqueda sigue disponible | Optimizing storage (one time) · {0} · search remains available |
| `Extra.18` | `Scout.App` | `CouldNotOpenSaved` | No se pudo abrir el índice guardado | Could not open the saved index |
| `Extra.19` | `Scout.App` | `PDFPageTextPending` | Texto PDF por páginas: pendiente de comprobar | PDF page text: pending check |
| `Extra.20` | `Scout.App` | `Maximize` | Maximizar | Maximize |
| `Window.Restore` | `Scout.App` | `Restore` | Restaurar | Restore |
| `Preview.ShowSidebar` | `Scout.App` | `ShowSidebar` | Mostrar panel | Show panel |
| `Preview.HideSidebar` | `Scout.App` | `HideSidebar` | Ocultar panel | Hide panel |
| `Folders.CleanupPending` | `Scout.App` | `FoldersSavedCleanupPending` | Las carpetas se guardaron; queda pendiente limpiar derivados: {0} | Folders were saved; derived data cleanup is still pending: {0} |
| `Folders.RollbackFailed` | `Scout.App` | `FoldersRollbackFailed` | No se pudo restaurar la configuración de carpetas; indexación pausada: {0} | Could not restore the folder settings; indexing paused: {0} |
| `Folders.CheckFailed` | `Scout.App` | `FoldersSavedCheckFailed` | Las carpetas se guardaron; no se pudo iniciar su comprobación: {0} | Folders were saved; their check could not start: {0} |
| `Folders.WatchFailed` | `Scout.App` | `FolderWatchFailed` | No se pudo vigilar la carpeta: {0} | Could not watch the folder: {0} |
| `Settings.RecentSaveFailed` | `Scout.App` | `RecentUseSaveFailed` | No se pudo guardar el uso reciente: {0} | Could not save recent use: {0} |
| `Query.Forgotten` | `Scout.App` | `QueryPreferencesForgotten` | Preferencias de búsqueda olvidadas. Se aplicará a las próximas consultas. | Search preferences forgotten. This applies to your next searches. |
| `Query.ForgetFailed` | `Scout.App` | `QueryPreferencesForgetFailed` | No se pudieron borrar las preferencias de búsqueda: {0} | Could not clear search preferences: {0} |
| `Index.OpenFailedApps` | `Scout.App` | `IndexOpenFailedAppsAvailable` | Las aplicaciones siguen disponibles. No se pudo abrir el índice: {0} | Apps are still available. Could not open the index: {0} |
| `Launcher.FileGone` | `Scout.App` | `FileGoneUpdateIndex` | El archivo ya no existe. Actualiza el índice. | The file no longer exists. Update the index. |
| `Menu.PropertiesUnavailable` | `Scout.App` | `PropertiesUnavailable` | Windows no pudo mostrar las propiedades. | Windows could not show the properties. |
| `App.ExitFailed` | `Scout.App` | `ExitFailed` | No se pudo completar el cierre: {0} | Could not finish closing: {0} |
| `Preview.Evidence` | `Scout.App` | `MediaEvidence` | evidencia | evidence |
| `Extra.21` | `Scout.App` | `ThumbnailsBookmarks` | Miniaturas y marcadores | Thumbnails and bookmarks |
| `Extra.22` | `Scout.App` | `Page` | Página | Page |
| `Extra.23` | `Scout.App` | `GoPage` | Ir a página | Go to page |
| `Extra.24` | `Scout.App` | `ZoomOut` | Alejar | Zoom out |
| `Extra.25` | `Scout.App` | `ZoomTouchpadPinchCtrl` | Acercar · pellizco del touchpad o Ctrl + rueda | Zoom in · touchpad pinch or Ctrl + wheel |
| `Extra.26` | `Scout.App` | `Zoom` | Acercar | Zoom in |
| `Extra.27` | `Scout.App` | `FitWidth` | Ajustar al ancho | Fit to width |
| `Extra.28` | `Scout.App` | `Retry` | Reintentar | Retry |
| `Extra.29` | `Scout.App` | `GoMatch` | Ir a coincidencia | Go to match |
| `Extra.30` | `Scout.App` | `Pages` | Páginas | Pages |
| `Extra.31` | `Scout.App` | `Contents` | Índice | Contents |
| `Extra.32` | `Scout.App` | `PDFDocumentOutline` | Índice del documento PDF | PDF document outline |
| `Extra.33` | `Scout.App` | `NoBookmarksPDF` | Sin marcadores en este PDF | No bookmarks in this PDF |
| `Extra.34` | `Scout.App` | `ContinuousScrollingPDFDocument` | Documento PDF con desplazamiento continuo | Continuous scrolling PDF document |
| `Extra.35` | `Scout.App` | `Play` | Reproducir | Play |
| `Extra.36` | `Scout.App` | `Unmute` | Activar sonido | Unmute |
| `Extra.37` | `Scout.App` | `VideoPosition` | Posición del vídeo | Video position |
| `Extra.38` | `Scout.App` | `Open` | Abrir | Open |
| `Extra.39` | `Scout.App` | `WindowsTerminalUnavailablePowerShell` | Windows Terminal no está disponible; se abrió PowerShell. | Windows Terminal is unavailable; PowerShell was opened. |
| `Extra.40` | `Scout.App` | `ToolUnavailableCurrentWindows` | Esta herramienta no está disponible en la instalación actual de Windows. | This tool is unavailable in the current Windows installation. |
| `Extra.41` | `Scout.App` | `NoValidPreviousWindow` | No hay una ventana anterior válida. Abre Scout desde otra app con el atajo. | No valid previous window. Open Scout from another app using its shortcut. |
| `Extra.42` | `Scout.App` | `WindowsDidNotAccept` | Windows no aceptó la solicitud de cierre. | Windows did not accept the close request. |
| `Extra.43` | `Scout.App` | `PreviousWindowWasAsked` | Se solicitó cerrar la ventana anterior. | The previous window was asked to close. |
| `Extra.44` | `Scout.App` | `NoValidPreviousWindowKeep` | No hay una ventana anterior válida para conservar. | No valid previous window to keep. |
| `Extra.45` | `Scout.App` | `NoOtherWindowsClose` | No hay otras ventanas para cerrar. | No other windows to close. |
| `Extra.46` | `Scout.App` | `CouldNotLockSession` | No se pudo bloquear la sesión. | Could not lock the session. |
| `Extra.47` | `Scout.App` | `WindowsCouldNotSleep` | Windows no pudo suspender/hibernar. Comprueba las opciones de energía del equipo. | Windows could not sleep/hibernate. Check the computer's power options. |
| `Extra.48` | `Scout.App` | `DisplayDoesNotExpose` | Esta pantalla no expone control de brillo WMI. Usa Ajustes de pantalla. | This display does not expose WMI brightness controls. Use Display settings. |
| `Extra.49` | `Scout.App` | `RequestSentWindowsRecycle` | Solicitud enviada a la papelera de Windows. | Request sent to the Windows Recycle Bin. |
| `Extra.50` | `Scout.App` | `UnknownCommand` | Comando desconocido. | Unknown command. |
| `Extra.51` | `Scout.App` | `CouldNotExecuteAction` | No se pudo ejecutar la acción. | Could not execute the action. |
| `Extra.52` | `Scout.App` | `WindowsRejectedActionCode` | Windows rechazó la acción. Código:  | Windows rejected the action. Code:  |
| `Extra.53` | `Scout.App` | `RequestCloseAppMay` | ¿Solicitar el cierre de «{0}»? La app puede pedir guardar cambios. | Request to close “{0}”? The app may ask to save changes. |
| `Extra.54` | `Scout.App` | `RequestCloseWindowsApplications` | ¿Solicitar el cierre de {0} ventanas? Las aplicaciones pueden pedir guardar cambios. No se terminarán procesos por la fuerza. | Request to close {0} windows? Applications may ask to save changes. Processes will not be forcibly terminated. |
| `Extra.55` | `Scout.App` | `CloseRequestsSent` | Solicitudes de cierre enviadas: {0}/{1}. | Close requests sent: {0}/{1}. |
| `Extra.56` | `Scout.App` | `Volume` | Volumen: {0}%{1} | Volume: {0}%{1} |
| `Extra.57` | `Scout.App` | `Muted` |  · Silenciado |  · Muted |
| `Extra.58` | `Scout.App` | `RequestedBrightness` | Brillo solicitado: {0}% | Requested brightness: {0}% |
| `Extra.59` | `Scout.App` | `MeaningCurrentRecordedText` | <br>Significado vigente para el texto registrado: {0} documentos · {1:N0} pendientes de actualizar. El acceso se comprueba al buscar. | <br>Meaning current for recorded text: {0} documents · {1:N0} pending refresh. Access is checked when searching. |
| `Extra.60` | `Scout.App` | `CurrencyAgainstCurrentText` | <br>Vigencia respecto al texto actual: pendiente de verificar el perfil. | <br>Currency against current text: pending profile verification. |
| `Extra.61` | `Scout.App` | `ModeLine` | <br>Modo:  | <br>Mode:  |
| `Extra.62` | `Scout.App` | `ProcessTreeRAMLine` | <br>RAM del árbol:  | <br>Process tree RAM:  |
| `Extra.63` | `Scout.App` | `TextRemainingLine` | <br>Restante de texto:  | <br>Text remaining:  |
| `Extra.64` | `Scout.App` | `SemanticSpeedLine` | <br>Velocidad semántica:  | <br>Semantic speed:  |
| `Presentation.0` | `Scout.App` | `AutomaticIndexingDisabledPreferences` | Automático desactivado en Preferencias | Automatic indexing disabled in Preferences |
| `Presentation.1` | `Scout.App` | `AutomaticIndexingStoppedYou` | Automático detenido por ti · usa Indexar / reanudar | Automatic indexing stopped by you · use Index / resume |
| `Presentation.2` | `Scout.App` | `AutomaticIndexingWaitingAvailable` | Automático: esperando archivos disponibles | Automatic indexing: waiting for available files |
| `Presentation.3` | `Scout.App` | `AutomaticIndexingPendingInstall` | Automático pendiente: instala el modelo y su motor local | Automatic indexing pending: install the model and local engine |
| `Presentation.4` | `Scout.App` | `AutomaticIndexingActiveConfirmed` | Automático activo · incorpora lotes confirmados sin esperar el barrido | Automatic indexing active · confirmed batches proceed without waiting for the scan |
| `Presentation.5` | `Scout.App` | `AutomaticIndexingStoppedError` | Automático detenido por error · revisa el diagnóstico y reintenta | Automatic indexing stopped by an error · review diagnostics and retry |
| `Presentation.55` | `Scout.App` | `AutomaticIndexingRetryAfterError` | Automático: la última tarea falló · se reintentará sola | Automatic indexing: the last task failed · it will retry on its own |
| `Presentation.56` | `Scout.App` | `RecentFailures` | Fallos recientes registrados (sin mensajes ni rutas):  | Recent recorded failures (no messages or paths):  |
| `Presentation.57` | `Scout.App` | `NoRecentFailures` | ninguno | none |
| `Presentation.6` | `Scout.App` | `AutomaticIndexingProgressSaved` | Automático: avance guardado · esperando reintento | Automatic indexing: progress saved · waiting to retry |
| `Presentation.7` | `Scout.App` | `AutomaticIndexingNextBatch` | Automático: siguiente lote pendiente | Automatic indexing: next batch pending |
| `Presentation.8` | `Scout.App` | `AutomaticIndexingIdleWaiting` | Automático: en reposo · esperando nuevos cambios | Automatic indexing: idle · waiting for new changes |
| `Presentation.9` | `Scout.App` | `FP32ProfilePreservedChoose` | Perfil FP32 conservado: elige llama.cpp en Preferencias para usar esta edición, o continúa el índice anterior con la compilación de referencia. | FP32 profile preserved: choose llama.cpp in Preferences to use this edition, or continue the previous index with the reference build. |
| `Presentation.10` | `Scout.App` | `NoFilesBatch` | sin archivos en este lote | no files in this batch |
| `Presentation.11` | `Scout.App` | `TotalStillUnknown` | total aún desconocido | total still unknown |
| `Presentation.12` | `Scout.App` | `TextPrefix` | Texto:  | Text:  |
| `Presentation.13` | `Scout.App` | `FilesCheckedBatch` |  archivos revisados del lote |  files checked in batch |
| `Presentation.14` | `Scout.App` | `TextNoFilesCurrent` | Texto: sin archivos en el lote actual | Text: no files in current batch |
| `Presentation.15` | `Scout.App` | `SavedFilesBatchCheck` |  archivos guardados · revisión del lote:  |  saved files · batch check:  |
| `Presentation.16` | `Scout.App` | `NativeMediaDisabledSelected` | Multimedia nativa desactivada para el motor elegido | Native media disabled for the selected engine |
| `Presentation.17` | `Scout.App` | `MediaReadingSavedIndex` | Multimedia: consultando el índice guardado | Media: reading the saved index |
| `Presentation.18` | `Scout.App` | `NativeMediaNoPass` | Medios nativos: sin pasada en esta sesión | Native media: no pass in this session |
| `Presentation.19` | `Scout.App` | `MediaCouldNotRead` | Multimedia: no se pudo consultar el estado guardado ·  | Media: could not read saved status ·  |
| `Presentation.20` | `Scout.App` | `FolderNoLongerAvailable` | La carpeta ya no está disponible dentro de las carpetas permitidas. | The folder is no longer available within the allowed folders. |
| `Presentation.21` | `Scout.App` | `LocalFolder` | Carpeta local | Local folder |
| `Presentation.22` | `Scout.App` | `FileUnavailable` | El archivo no está disponible. | The file is unavailable. |
| `Presentation.23` | `Scout.App` | `FileNoLongerAvailableWithin` | El archivo ya no está disponible dentro de las carpetas permitidas. | The file is no longer available within the allowed folders. |
| `Presentation.24` | `Scout.App` | `HTMLDocumentBrowsingInside` | Documento HTML · navegación dentro de Scout | HTML document · browsing inside Scout |
| `Presentation.25` | `Scout.App` | `LocalPlayback` | Reproducción local | Local playback |
| `Presentation.26` | `Scout.App` | `FormatsDependWindowsCodecs` |  · formatos según códecs de Windows |  · formats depend on Windows codecs |
| `Presentation.27` | `Scout.App` | `NoExtractedTextIndex` | No hay texto extraído en el índice. Abre el documento con Enter desde los resultados. | No extracted text in the index. Open the document with Enter from the results. |
| `Presentation.28` | `Scout.App` | `FormatHasNoPreview` | Este formato no tiene vista previa. Puedes abrirlo con su aplicación habitual. | This format has no preview. Open it with its usual application. |
| `Presentation.29` | `Scout.App` | `PreviewUnavailableYouCan` | Vista previa no disponible · puedes volver a intentarlo | Preview unavailable · you can retry |
| `Presentation.30` | `Scout.App` | `CouldNotDisplayPreview` | No se pudo mostrar la vista previa:  | Could not display preview:  |
| `Presentation.31` | `Scout.App` | `WindowsCouldNotPlay` | Windows no pudo reproducir este formato:  | Windows could not play this format:  |
| `Presentation.32` | `Scout.App` | `Mute` | Silencio | Mute |
| `Presentation.33` | `Scout.App` | `CodeLines` | Código · líneas {0}–{1} | Code · lines {0}–{1} |
| `Presentation.34` | `Scout.App` | `PixelsCheckerboardShowsTransparency` | {0:N0} × {1:N0} píxeles · fondo cuadriculado para ver transparencia ·  | {0:N0} × {1:N0} pixels · checkerboard shows transparency ·  |
| `Presentation.35` | `Scout.App` | `SearchMeaningUnavailableText` | La búsqueda por significado no está disponible. Se conservan los resultados de texto. | Search by meaning is unavailable. Text results are retained. |
| `Presentation.36` | `Scout.App` | `SearchError` | Error de búsqueda:  | Search error:  |
| `Presentation.37` | `Scout.App` | `PauseIndexingWaitFinish` | Pausa la indexación y espera a que termine antes de cambiar carpetas. | Pause indexing and wait for it to finish before changing folders. |
| `Presentation.38` | `Scout.App` | `FolderNoLongerAvailableOutside` | Esta carpeta ya no está disponible o está fuera de las carpetas permitidas. | This folder is no longer available or is outside the allowed folders. |
| `Presentation.39` | `Scout.App` | `CommandNoLongerAvailable` | Este comando ya no está disponible. | This command is no longer available. |
| `Presentation.40` | `Scout.App` | `QuitScout` | ¿Salir de Scout? | Quit Scout? |
| `Presentation.41` | `Scout.App` | `SearchMeaning` | Buscar por significado: «{0}» | Search by meaning: “{0}” |
| `Presentation.42` | `Scout.App` | `PressEnterQueryLocal` | Pulsa Enter para consultar el modelo local | Press Enter to query the local model |
| `Presentation.43` | `Scout.App` | `InvalidSettingsTarget` | Destino de Configuración inválido. | Invalid Settings target. |
| `Presentation.44` | `Scout.App` | `WindowsCouldNotOpen` | Windows no pudo abrir esa sección de Configuración. | Windows could not open that Settings section. |
| `Presentation.45` | `Scout.App` | `CouldNotStartNTFS` | No se pudo iniciar la preparación NTFS. | Could not start NTFS setup. |
| `Presentation.46` | `Scout.App` | `PreviewLimited` | <br>[Vista previa limitada] | <br>[Preview limited] |
| `Presentation.47` | `Scout.App` | `Folder` | Carpeta<br><br> | Folder<br><br> |
| `Presentation.48` | `Scout.App` | `PressEnterResultsOpen` | <br><br>Pulsa Enter desde los resultados para abrirla en el Explorador. | <br><br>Press Enter in the results to open it in File Explorer. |
| `Presentation.49` | `Scout.App` | `MatchResultExcerpt` | Coincidencia / fragmento del resultado:<br> | Match / result excerpt:<br> |
| `Presentation.50` | `Scout.App` | `CurrentCatalogMedia` | <br>Multimedia vigente del catálogo:  | <br>Current catalog media:  |
| `Presentation.51` | `Scout.App` | `TextFragments` | <br>Fragmentos de texto:  | <br>Text fragments:  |
| `Presentation.52` | `Scout.App` | `ScanStillDiscoveringChanges` | <br>El barrido sigue descubriendo cambios; los siguientes lotes se incorporan automáticamente. | <br>The scan is still discovering changes; subsequent batches are incorporated automatically. |
| `Presentation.53` | `Scout.App` | `EmptyZeroByteFiles` | <br>Sin contenido: {0:N0} archivos de 0 bytes · fuera de la cola hasta que cambien | <br>Empty: {0:N0} zero-byte files · out of the queue until changed |
| `Presentation.54` | `Scout.App` | `ErrorsBatchDeferredAnother` | <br>Con error en este lote: {0:N0} · aplazados para otra pasada: {1:N0} | <br>Errors in this batch: {0:N0} · deferred to another pass: {1:N0} |
| `Remaining.0` | `Scout.App` | `OpenGoogle` | Abrir Google | Open Google |
| `Remaining.1` | `Scout.App` | `SearchGoogleSuggestion` | Buscar «{0}» en Google | Search Google for “{0}” |
| `Remaining.2` | `Scout.App` | `ScoutIndexingCore` | Núcleo de indexación de Scout | Scout indexing core |
| `Remaining.3` | `Scout.App` | `MFTUSNPartNormal` | MFT/USN forma parte del funcionamiento normal de Scout en unidades NTFS locales. Scout prepara su componente de acceso al disco y lo conecta automáticamente en cada inicio. | MFT/USN is part of normal Scout operation on local NTFS drives. Scout prepares its disk-access component and connects it automatically at each startup. |
| `Remaining.4` | `Scout.App` | `WindowsRequestsAuthorizationPrepare` | Windows solicita autorización para preparar o reparar ese componente. La interfaz sigue usando permisos normales. Si falta autorización, la preparación queda pendiente y Scout lo indica; el índice guardado sigue disponible. | Windows requests authorization to prepare or repair this component. The interface keeps normal permissions. Without authorization, setup remains pending and Scout indicates it; the saved index remains available. |
| `Remaining.5` | `Scout.App` | `CompleteScoutSetup` | Completar preparación de Scout | Complete Scout setup |
| `Remaining.6` | `Scout.App` | `CheckConnection` | Comprobar conexión | Check connection |
| `Remaining.7` | `Scout.App` | `CoreConnected` | Núcleo conectado | Core connected |
| `Remaining.8` | `Scout.App` | `RepairScoutComponent` | Reparar componente de Scout | Repair Scout component |
| `Remaining.9` | `Scout.App` | `PreparingNTFSCoreWaiting` | Preparando el núcleo NTFS · esperando autorización de Windows… | Preparing NTFS core · waiting for Windows authorization… |
| `Remaining.10` | `Scout.App` | `BackScout` | Volver a Scout | Back to Scout |
| `Remaining.11` | `Scout.App` | `IndexingCore` | Núcleo de indexación | Indexing core |
| `Remaining.12` | `Scout.App` | `NTFSCoreConnectedMFT` | Núcleo NTFS conectado · MFT/USN verificado | NTFS core connected · MFT/USN verified |
| `Remaining.13` | `Scout.App` | `NTFSCoreNoFolders` | Núcleo NTFS · sin carpetas seleccionadas | NTFS core · no folders selected |
| `Remaining.14` | `Scout.App` | `SelectedFoldersRequireCompatible` | Las carpetas seleccionadas requieren acceso compatible | Selected folders require compatible access |
| `Remaining.15` | `Scout.App` | `NTFSCoreAwaitingAuthorization` | Núcleo NTFS pendiente de autorización · funcionamiento limitado | NTFS core awaiting authorization · limited operation |
| `Remaining.16` | `Scout.App` | `ScoutNTFSComponentMissing` | Falta el componente NTFS de Scout · preparación incompleta | Scout NTFS component missing · setup incomplete |
| `Remaining.17` | `Scout.App` | `CheckingNTFSCore` | Comprobando el núcleo NTFS | Checking NTFS core |
| `Remaining.18` | `Scout.App` | `PreparingNTFSCore` | Preparando el núcleo NTFS | Preparing NTFS core |
| `Remaining.19` | `Scout.App` | `NTFSCoreNeedsAttention` | Núcleo NTFS requiere atención · funcionamiento limitado | NTFS core needs attention · limited operation |
| `Remaining.20` | `Scout.App` | `NTFSCorePendingCheck` | Núcleo NTFS pendiente de comprobar | NTFS core pending check |
| `Remaining.21` | `Scout.App` | `IndexingStatus` | Estado de indexación | Indexing status |
| `Remaining.22` | `Scout.App` | `FileNotCurrentCatalog` | El archivo no figura en el catálogo actual. | The file is not in the current catalog. |
| `Remaining.23` | `Scout.App` | `AccessFileNotAuthorized` | No hay acceso autorizado a este archivo. No se muestran sus datos guardados. | Access to this file is not authorized. Its saved data is not shown. |
| `Remaining.24` | `Scout.App` | `FileUnavailableAtLocation` | El archivo no está disponible en esa ubicación. No se muestran datos históricos. | The file is unavailable at that location. Historical data is not shown. |
| `Remaining.25` | `Scout.App` | `LocationOfflineFileNot` | La ubicación está desconectada o el archivo no está descargado. No se ha intentado descargarlo. | The location is offline or the file is not downloaded. No download was attempted. |
| `Remaining.26` | `Scout.App` | `PathCannotInspectedAs` | No se puede inspeccionar esta ruta como archivo. | This path cannot be inspected as a file. |
| `Remaining.27` | `Scout.App` | `CompleteTextAccordingCurrent` | Texto completo según el contrato de extracción vigente. | Complete text according to the current extraction contract. |
| `Remaining.28` | `Scout.App` | `TextAvailablePartialCoverage` | Texto disponible con cobertura parcial. | Text available with partial coverage. |
| `Remaining.29` | `Scout.App` | `CurrentExtractionFoundNo` | La extracción actual no encontró texto. | The current extraction found no text. |
| `Remaining.30` | `Scout.App` | `TextExtractionUnavailableFormat` | Este formato no tiene extracción de texto disponible. | Text extraction is unavailable for this format. |
| `Remaining.31` | `Scout.App` | `ExtractionWasSkippedDue` | La extracción fue omitida por sus límites o política. | Extraction was skipped due to limits or policy. |
| `Remaining.32` | `Scout.App` | `SavedTextNeedsReview` | El texto guardado necesita revisión: cambió el archivo o el contrato de extracción. | Saved text needs review: the file or extraction contract changed. |
| `Remaining.33` | `Scout.App` | `SavedDataHasNot` | Hay datos guardados cuya vigencia no está acreditada para esta revisión. | Saved data has not been verified as current for this revision. |
| `Remaining.34` | `Scout.App` | `NameAvailableTextExtraction` | Nombre disponible; extracción de texto pendiente. | Name available; text extraction pending. |
| `Remaining.35` | `Scout.App` | `TextChannelCharacterLimit` | Se alcanzó el límite de caracteres del canal de texto. | The text channel character limit was reached. |
| `Remaining.36` | `Scout.App` | `OnlyNumberPagesAllowed` | Solo se procesó el número de páginas permitido por este contrato. | Only the number of pages allowed by this contract was processed. |
| `Remaining.37` | `Scout.App` | `FileExceedsSizeAllowed` | El archivo supera el tamaño permitido para esta extracción. | The file exceeds the size allowed for this extraction. |
| `Remaining.38` | `Scout.App` | `InternalOfficeContentExceeds` | El contenido interno de Office supera el límite de expansión permitido. | Internal Office content exceeds the allowed expansion limit. |
| `Remaining.39` | `Scout.App` | `ExpectedTextEntryWas` | No se encontró la entrada de texto esperada dentro del documento Office. | The expected text entry was not found inside the Office document. |
| `Remaining.40` | `Scout.App` | `ContentWasIdentifiedAs` | El contenido se identificó como binario, no como texto legible. | Content was identified as binary rather than readable text. |
| `Remaining.41` | `Scout.App` | `LegacyTextHasNo` | El texto heredado no incluye un registro de cobertura verificable. | Legacy text has no verifiable coverage record. |
| `Remaining.42` | `Scout.App` | `SavedRecordDoesNot` | El registro guardado no acredita esta revisión del archivo. | The saved record does not verify this file revision. |
| `Remaining.43` | `Scout.App` | `AvailableExtractorVersionDiffers` | La versión del extractor disponible es distinta de la usada para el texto guardado. | The available extractor version differs from the one used for the saved text. |
| `Remaining.44` | `Scout.App` | `NameAlreadyCatalogContent` | El nombre ya está en el catálogo; el contenido aún espera su turno. | The name is already in the catalog; content is still waiting for its turn. |
| `Remaining.45` | `Scout.App` | `SizeBytesSavedText` | Tamaño: {0:N0} bytes · texto guardado: {1:N0} caracteres | Size: {0:N0} bytes · saved text: {1:N0} characters |
| `Remaining.46` | `Scout.App` | `NotRecorded` | sin registrar | not recorded |
| `Remaining.47` | `Scout.App` | `ViewChecksCatalogText` | Esta vista comprueba el catálogo y el canal de texto. La semántica, OCR, audio y video no se dan por completados a partir de este estado. | This view checks the catalog and text channel. Semantic indexing, OCR, audio, and video are not assumed complete from this status. |
| `Remaining.48` | `Scout.App` | `CouldNotCheckFile` | No se pudo comprobar el estado del archivo ·  | Could not check file status ·  |
| `Remaining.49` | `Scout.App` | `Active` | activo | active |
| `Remaining.50` | `Scout.App` | `Enabled` | activadas | enabled |
| `Remaining.51` | `Scout.App` | `Disabled` | desactivadas | disabled |
| `Remaining.52` | `Scout.App` | `LastFailure` |  · último fallo:  |  · last failure:  |
| `Remaining.53` | `Scout.App` | `PendingFailure` |  · fallo pendiente:  |  · pending failure:  |
| `Remaining.54` | `Scout.App` | `VerifiedRoots` |  · raíces verificadas  |  · verified roots  |
| `Remaining.55` | `Scout.App` | `MaintenanceCancellation` | Cancelación del mantenimiento:  | Maintenance cancellation:  |
| `Remaining.56` | `Scout.App` | `LocalQueryPreferences` | Preferencias locales de consulta:  | Local query preferences:  |
| `Remaining.57` | `Scout.App` | `ResourceManager` | Gestor de recursos:  | Resource manager:  |
| `Diagnostics.InferencePolicy` | `Scout.App` | `InferencePolicyLine` |  · inferencia GPU: {0}, lotes de {1}; GPU de otros programas: {2} |  · GPU inference: {0}, batches of {1}; other programs' GPU: {2} |
| `Remaining.58` | `Scout.App` | `Batches` |  · lotes <=  |  · batches <=  |
| `Remaining.59` | `Scout.App` | `BackgroundAdmission` |  · admisión de fondo <=  |  · background admission <=  |
| `Remaining.60` | `Scout.App` | `OwnReadWriteBudgets` |  · presupuestos propios de lectura/escritura  |  · own read/write budgets  |
| `Remaining.61` | `Scout.App` | `Publications` |  publicaciones ·  |  publications ·  |
| `Remaining.62` | `Scout.App` | `Changed` |  con cambios ·  |  changed ·  |
| `Remaining.63` | `Scout.App` | `CardsBuilt` |  fichas construidas ·  |  cards built ·  |
| `Remaining.64` | `Scout.App` | `BackdropApplications` |  aplicaciones del fondo |  backdrop applications |
| `Remaining.65` | `Scout.App` | `UpdatingSample` | Actualizando muestra… | Updating sample… |
| `Remaining.66` | `Scout.App` | `UpdatingProcessSample` | Actualizando muestra de procesos… | Updating process sample… |
| `Remaining.67` | `Scout.App` | `PrimaryWindowsDedicatedThread` | Principal: Windows (hilo dedicado activo; recepción no certificada)<br>Alternativo: {0} ({1})<br>{2} | Primary: Windows (dedicated thread active; reception not certified)<br>Alternative: {0} ({1})<br>{2} |
| `Remaining.68` | `Scout.App` | `PrimaryWindowsKeyAlone` | Principal: {0} ({1})<br>Windows sola: desactivada / no disponible | Primary: {0} ({1})<br>Windows key alone: disabled / unavailable |
| `Remaining.69` | `Scout.App` | `VerifiedNTFSRootsCompatible` | <br>Raíces NTFS verificadas: {0}/{1} · acceso compatible: {2} | <br>Verified NTFS roots: {0}/{1} · compatible access: {2} |
| `Remaining.70` | `Scout.App` | `WindowsDidNotAuthorize` | <br>Windows no autorizó la preparación. Puedes completarla aquí cuando estés listo. | <br>Windows did not authorize setup. You can complete it here when ready. |
| `Remaining.71` | `Scout.App` | `RevisionExtractionVersionExtraction` | Revisión: {0} · versión de extracción: {1}<br>Perfil de extracción: {2}<br>Proveedor de identidad: {3} | Revision: {0} · extraction version: {1}<br>Extraction profile: {2}<br>Identity provider: {3} |
| `Remaining.72` | `Scout.App` | `CurrentLastCheckHeading` | COMPROBACIÓN ACTUAL / ÚLTIMA<br> | CURRENT / LAST CHECK<br> |
| `Remaining.73` | `Scout.App` | `DeferredMediaTextHeading` | <br><br>MULTIMEDIA Y TEXTO APLAZADOS<br> | <br><br>DEFERRED MEDIA AND TEXT<br> |
| `Remaining.74` | `Scout.App` | `ExcludedFromChecking` | <br><br>Excluidas de la comprobación:  | <br><br>Excluded from checking:  |
| `Remaining.75` | `Scout.App` | `EntriesFilesFoldersContents` |  entradas (archivos o carpetas; no cuenta su contenido). Las exclusiones no son errores. |  entries (files or folders; contents are not counted). Exclusions are not errors. |
| `Remaining.76` | `Scout.App` | `MiBPerSecondNotQuotas` |  MiB/s (no son cuotas del dispositivo)<br> |  MiB/s (not device quotas)<br> |
| `Remaining.77` | `Scout.App` | `LocalIndexEntries` | <br>Entradas en índice local:  | <br>Local index entries:  |
| `Remaining.78` | `Scout.App` | `FileStatus` | <br>Estado de archivos:  | <br>File status:  |
| `Remaining.79` | `Scout.App` | `LastSearchUntilList` | <br>Última búsqueda hasta asignar lista ( | <br>Last search until list assigned ( |
| `Remaining.80` | `Scout.App` | `FirstResults` | ): primeros resultados  | ): first results  |
| `Remaining.81` | `Scout.App` | `FirstLocalFile` |  · primer archivo local  |  · first local file  |
| `Remaining.82` | `Scout.App` | `Complete` |  · completa  |  · complete  |
| `Remaining.83` | `Scout.App` | `DetectedApplications` | <br>Aplicaciones detectadas:  | <br>Detected applications:  |
| `Remaining.84` | `Scout.App` | `LastApplicationScan` | <br>Última revisión de apps:  | <br>Last application scan:  |
| `Remaining.85` | `Scout.App` | `ApplicationError` | <br>Error de apps:  | <br>Application error:  |
| `Remaining.86` | `Scout.App` | `Glass` | <br>Cristal:  | <br>Glass:  |
| `Remaining.87` | `Scout.App` | `WindowsIdentity` | <br>Identidad de Windows:  | <br>Windows identity:  |
| `PreviewExtra.0` | `Scout.App` | `SearchSettings` | Buscar en ajustes | Search settings |
| `PreviewExtra.1` | `Scout.App` | `ChangesCouldNotSaved` | No se pudieron guardar los cambios. Revisa los ajustes e inténtalo de nuevo. | Changes could not be saved. Review settings and try again. |
| `PreviewExtra.2` | `Scout.App` | `SettingOnlyUsedPyTorch` | Este ajuste sólo se usa con PyTorch FP32. El motor seleccionado usa Dispositivo del motor nativo. | This setting is only used with PyTorch FP32. The selected engine uses Native engine device. |
| `PreviewExtra.3` | `Scout.App` | `YouCanSaveChange` | Puedes guardar este cambio ahora. El trabajo en curso conserva su configuración; las siguientes tareas usarán la nueva. | You can save this change now. Work in progress keeps its configuration; subsequent tasks will use the new one. |
| `PreviewExtra.4` | `Scout.App` | `BrowserBack` | Anterior | Back |
| `PreviewExtra.5` | `Scout.App` | `BrowserForward` | Siguiente | Forward |
| `PreviewExtra.6` | `Scout.App` | `ViewSource` | Ver código | View source |
| `PreviewExtra.7` | `Scout.App` | `Document` | Documento | Document |
| `PreviewExtra.8` | `Scout.App` | `Reload` | Recargar | Reload |
| `PreviewExtra.9` | `Scout.App` | `LoadingHTMLDocument` | Cargando documento HTML… | Loading HTML document… |
| `PreviewExtra.10` | `Scout.App` | `LinkRequiresAnotherApplication` | Este enlace requiere otra aplicación. | This link requires another application. |
| `Preview.PageOffline` | `Scout.App` | `PreviewPageOffline` | Este enlace va a internet y la vista previa funciona sin conexión. | This link goes online, and the preview works offline. |
| `PreviewExtra.11` | `Scout.App` | `PreviewDoesNotSave` | La vista previa no guarda descargas. | The preview does not save downloads. |
| `PreviewExtra.12` | `Scout.App` | `CouldNotLoadPage` | No se pudo cargar la página:  | Could not load page:  |
| `PreviewExtra.13` | `Scout.App` | `ViewerStoppedReturnResults` | El visor se interrumpió. Vuelve a los resultados y abre el documento de nuevo. | The viewer stopped. Return to results and open the document again. |
| `PreviewExtra.14` | `Scout.App` | `ViewPage` | Ver página | View page |
| `PreviewExtra.15` | `Scout.App` | `CouldNotReadSource` | No se pudo leer el código:  | Could not read source:  |
| `PreviewExtra.16` | `Scout.App` | `LoadingLocalPDF` | Cargando PDF local… | Loading local PDF… |
| `PreviewExtra.17` | `Scout.App` | `OCRPage` | OCR · página  | OCR · page  |
| `PreviewExtra.18` | `Scout.App` | `UnsupportedPDFPageCount` | Número de páginas PDF incompatible. | Unsupported PDF page count. |
| `PreviewExtra.19` | `Scout.App` | `DocumentHasPageCount` | El documento no tiene un número de páginas compatible con esta vista. | The document has a page count unsupported by this view. |
| `PreviewExtra.20` | `Scout.App` | `DocumentViewScrollRead` | Vista del documento · Desplázate para leer | Document view · Scroll to read |
| `PreviewExtra.21` | `Scout.App` | `ReturnToResultPage` | Volver a la página del resultado; no hay un pasaje localizado para resaltar. | Return to the result's page; no located passage is available to highlight. |
| `PreviewExtra.22` | `Scout.App` | `MatchHasNotBeen` | No se ha localizado la coincidencia. | The match has not been located. |
| `PreviewExtra.23` | `Scout.App` | `VisualMatch` | Coincidencia visual | Visual match |
| `PreviewExtra.24` | `Scout.App` | `TextMatch` | Coincidencia de texto | Text match |
| `PreviewExtra.25` | `Scout.App` | `DocumentViewCouldNot` | Vista del documento · No se pudo localizar el fragmento | Document view · Could not locate the excerpt |
| `PreviewExtra.26` | `Scout.App` | `PDFChangedReopenPreview` | El PDF cambió; vuelve a abrir su vista previa. | The PDF changed; reopen its preview. |
| `PreviewExtra.27` | `Scout.App` | `PDFChangedDuringPreview` | El PDF cambió durante la vista previa. | The PDF changed during preview. |
| `PreviewExtra.28` | `Scout.App` | `DocumentWasClosed` | El documento se cerró. | The document was closed. |
| `PreviewExtra.29` | `Scout.App` | `CouldNotRefreshPDF` | No se pudo actualizar la vista PDF:  | Could not refresh PDF view:  |
| `PreviewExtra.30` | `Scout.App` | `RetryingVisiblePages` | Reintentando páginas visibles… | Retrying visible pages… |
| `PreviewExtra.31` | `Scout.App` | `PageNumberShort` | Pág. {0} | Page {0} |
| `PreviewExtra.32` | `Scout.App` | `LoadingPage` | Cargando página {0}… | Loading page {0}… |
| `PreviewExtra.33` | `Scout.App` | `TitleAtPage` | {0} · página {1:N0} | {0} · page {1:N0} |
| `PreviewExtra.34` | `Scout.App` | `PageNoLocatedPassage` | {0} · página {1:N0} · Sin pasaje localizado para resaltar | {0} · page {1:N0} · No located passage to highlight |
| `PreviewExtra.35` | `Scout.App` | `PageCountOf` | de {0} | of {0} |
| `PreviewExtra.36` | `Scout.App` | `CouldNotLoadPageNumber` | No se pudo cargar la página {0}: {1} | Could not load page {0}: {1} |
| `PreviewExtra.37` | `Scout.App` | `EnterPageBetween` | Escribe una página entre 1 y {0}. | Enter a page between 1 and {0}. |
| `PreviewExtra.38` | `Scout.App` | `PercentDividesBy100` |  · % = dividir entre 100 |  · % = divide by 100 |
| `PreviewExtra.39` | `Scout.App` | `EnterCopy` |  · Enter para copiar |  · Enter to copy |
| `PreviewExtra.40` | `Scout.App` | `CheckExpression` |  · Revisa la expresión |  · Check the expression |
| `PreviewExtra.41` | `Scout.App` | `TypeOperationAgainCalculate` | Vuelve a escribir la operación para calcularla. | Type the operation again to calculate it. |
| `PreviewExtra.42` | `Scout.App` | `ResultCopied` | Resultado copiado. | Result copied. |
| `PreviewExtra.43` | `Scout.App` | `ClipboardBusyTryAgain` | El portapapeles está ocupado. Inténtalo de nuevo. | The clipboard is busy. Try again. |
| `PreviewExtra.44` | `Scout.App` | `CannotDivideZero` | No se puede dividir entre cero | Cannot divide by zero |
| `PreviewExtra.45` | `Scout.App` | `OperationHasNoValid` | La operación no tiene resultado real válido | The operation has no valid real result |
| `PreviewExtra.46` | `Scout.App` | `ResultOutsideSupportedRange` | El resultado está fuera del rango admitido | The result is outside the supported range |
| `PreviewExtra.47` | `Scout.App` | `ExpressionExceedsCalculationLimit` | La expresión supera el límite de cálculo | The expression exceeds the calculation limit |
| `PreviewExtra.48` | `Scout.App` | `InvalidMathematicalExpression` | Expresión matemática no válida | Invalid mathematical expression |
| `PreviewExtra.49` | `Scout.App` | `PDFPageTextRecorded` | Texto PDF por páginas: {0} · {1:N0}/{2:N0} páginas registradas · {3:N0} documentos incompletos | PDF page text: {0} · {1:N0}/{2:N0} recorded pages · {3:N0} incomplete documents |
| `PreviewExtra.50` | `Scout.App` | `TotalsStillUnknown` |  · {0:N0} totales aún desconocidos |  · {0:N0} totals still unknown |
| `PreviewExtra.51` | `Scout.App` | `TotalsPDFsOpenedSo` |  · totales de PDF abiertos hasta ahora |  · totals for PDFs opened so far |
| `PreviewExtra.52` | `Scout.App` | `PDFText` | Texto PDF · {0} | PDF text · {0} |
| `PreviewExtra.53` | `Scout.App` | `PDFTextPending` | Texto PDF pendiente:  | PDF text pending:  |
| `PreviewExtra.54` | `Scout.App` | `SavedMediaFilesVisual` | Multimedia guardada: {0:N0} archivos · {1:N0} unidades visuales/texto/audio · {2:N0} coberturas parciales (vigencia y acceso se verifican al buscar) | Saved media: {0:N0} files · {1:N0} visual/text/audio units · {2:N0} partial coverages (currency and access are checked when searching) |
| `PreviewExtra.55` | `Scout.App` | `SourceViewLimited` | <br>[Vista de código limitada] | <br>[Source view limited] |
| `PreviewExtra.56` | `Scout.App` | `PageCouldNotLoad` | Página {0} · No se pudo cargar<br>Usa Reintentar | Page {0} · Could not load<br>Use Retry |
| `PreviewExtra.57` | `Scout.App` | `VisualSemanticPDFPages` | <br>PDF visual y semántico por páginas: {0} · {1:N0}/{2:N0} páginas registradas · {3:N0} documentos por continuar | <br>Visual and semantic PDF pages: {0} · {1:N0}/{2:N0} recorded pages · {3:N0} documents to continue |
| `PreviewExtra.58` | `Scout.App` | `AudioVideoTimeline` | <br>Audio/video · línea temporal: {0} · {1:F1}/{2:F1} s examinados · {3} archivos por continuar; video por frames muestreados | <br>Audio/video timeline: {0} · {1:F1}/{2:F1} s examined · {3} files to continue; video uses sampled frames |
| `Diagnostics.Template.0` | `Scout.App` | `CoordinationActiveUnitsWaiting` | Coordinación: {0} unidades activas · {1} esperando · {2} fallos · {3} cancelaciones · {4} admisiones rechazadas | Coordination: {0} active units · {1} waiting · {2} failures · {3} cancellations · {4} rejected admissions |
| `Diagnostics.Template.1` | `Scout.App` | `AdditionalPayloadReservedMiB` | <br>Payload adicional reservado: {0:F2}/{1:F2} MiB · fondo {2}/{3}. No incluye memoria residente del modelo ni mide la cola física del disco. | <br>Additional payload reserved: {0:F2}/{1:F2} MiB · background {2}/{3}. Excludes resident model memory and does not measure the physical disk queue. |
| `Diagnostics.Template.2` | `Scout.App` | `ActiveWaitingCompletedFailures` | <br>{0}: {1} activas · {2} esperando · {3} terminadas · {4} fallos · última espera {5:F1} ms · ejecución {6:F1} ms | <br>{0}: {1} active · {2} waiting · {3} completed · {4} failures · last wait {5:F1} ms · run {6:F1} ms |
| `Diagnostics.Template.3` | `Scout.App` | `PDFTextActiveQueued` | Texto PDF: {0} activo · {1} en cola · {2} fallos · {3} cancelaciones · {4} rechazos<br> | PDF text: {0} active · {1} queued · {2} failures · {3} cancellations · {4} rejections<br> |
| `Diagnostics.Template.4` | `Scout.App` | `CombinedHealthComponentsPending` | Salud conjunta: {0} componentes con fallo pendiente; las actividades por componente pueden pertenecer a una misma operación física.<br> | Combined health: {0} components with a pending failure; per-component activities may belong to the same physical operation.<br> |
| `Diagnostics.Template.5` | `Scout.App` | `ActiveSuccessesHistoricalFailures` | {0}: {1} · {2} activas · {3} éxitos · {4} fallos históricos · {5} recuperaciones · {6} aplazadas | {0}: {1} · {2} active · {3} successes · {4} historical failures · {5} recoveries · {6} deferred |
| `Diagnostics.Template.6` | `Scout.App` | `MaintenanceSupervisionOperationsComponents` | Supervisión de mantenimiento: {0} operaciones · {1} componentes pendientes de recuperación<br> | Maintenance supervision: {0} operations · {1} components awaiting recovery<br> |
| `Diagnostics.Template.7` | `Scout.App` | `BlockedRunProgressedFailures` | {0}: {1} · bloqueo {2} · {3} ejecutados · {4} con avance · {5} fallos · {6} cancelaciones · próxima revisión: {7} | {0}: {1} · blocked by {2} · {3} run · {4} progressed · {5} failures · {6} cancellations · next check: {7} |
| `Diagnostics.Template.8` | `Scout.App` | `SemanticResultRefreshPublished` | Actualización de resultados semánticos: {0} publicadas · {1} fallos · {2} | Semantic result refresh: {0} published · {1} failures · {2} |
| `Diagnostics.Template.9` | `Scout.App` | `BackgroundMediaRelocationLocations` | Reubicación multimedia en segundo plano: {0} ubicaciones revisadas · {1} almacenes reubicados · {2:F1} MiB verificados · {3} continuaciones · {4} revisiones terminadas<br> | Background media relocation: {0} locations checked · {1} stores relocated · {2:F1} MiB verified · {3} continuations · {4} completed sweeps<br> |
| `Diagnostics.Template.10` | `Scout.App` | `TextReconciliationLastCandidates` | Reconciliación textual (última): {0} candidatas · {1} lotes · máximo {2}/128 · {3:F1} ms · {4} · {5} lotes aplazados<br> | Text reconciliation (last): {0} candidates · {1} batches · maximum {2}/128 · {3:F1} ms · {4} · {5} deferred batches<br> |
| `Diagnostics.Template.11` | `Scout.App` | `TextRelocationLastCandidates` | Reubicación textual (última): {0} candidatas · {1} lotes · {2} reubicadas · {3:F1} ms<br> | Text relocation (last): {0} candidates · {1} batches · {2} relocated · {3:F1} ms<br> |
| `Diagnostics.Template.12` | `Scout.App` | `IntegrityAfterEventLoss` | Integridad tras pérdida de eventos: {0} · {1} observadas · {2} conservadas · {3} invalidadas en esa revisión · {4} lotes<br> | Integrity after event loss: {0} · {1} observed · {2} preserved · {3} invalidated in that check · {4} batches<br> |
| `Diagnostics.Template.13` | `Scout.App` | `CrossDomainDispatchActive` | Despacho entre dominios: {0} turnos activos · {1} esperando · {2} de metadatos · {3} concedidos · {4} cancelaciones · {5} rechazos<br> | Cross-domain dispatch: {0} active turns · {1} waiting · {2} metadata · {3} granted · {4} cancellations · {5} rejections<br> |
| `Diagnostics.Template.18` | `Scout.App` | `WorkGraphQueryTimes` | Grafo de trabajo: {0:N0} consultas de candidatos · media {1:F1} ms · recientes {2:F1} ms · máximo {3:F0} ms<br> | Work graph: {0:N0} candidate queries · average {1:F1} ms · recent {2:F1} ms · max {3:F0} ms<br> |
| `Diagnostics.Template.19` | `Scout.App` | `ContentReadThroughput` | Lectura de contenido: {0:F0} archivos/min (últimos 10 min) · {1:N0} leídos en esta sesión<br> | Content reading: {0:F0} files/min (last 10 min) · {1:N0} read this session<br> |
| `Diagnostics.Template.20` | `Scout.App` | `StorageCompactionPasses` | Compactación de almacenamiento: {0} pasadas · {1} con avance · {2} fallos · próxima: {3} | Storage compaction: {0} passes · {1} progressed · {2} failures · next: {3} |
| `Diagnostics.Template.21` | `Scout.App` | `StorageCompactionDatabaseLine` |   {0}: devueltos {1:F1} MB · libres {2:F1} MB |   {0}: returned {1:F1} MB · free {2:F1} MB |
| `Diagnostics.Template.22` | `Scout.App` | `StorageCompactionLastPass` | Última compactación {0:HH:mm:ss}: devueltos {1:F1} MB · libres {2:F1} MB | Last compaction {0:HH:mm:ss}: returned {1:F1} MB · free {2:F1} MB |
| `Diagnostics.Label.29` | `Scout.App` | `StorageCompactionYielded` |  · cedió a otro escritor |  · yielded to another writer |
| `Diagnostics.Template.14` | `Scout.App` | `ModelLifetimeLoadedSession` | Vida del modelo: {0} sesión cargada · {1} esperando · {2} creadas · {3} retiradas · {4} fallos · retiro en curso: {5} | Model lifetime: {0} loaded session · {1} waiting · {2} created · {3} retired · {4} failures · retiring: {5} |
| `Diagnostics.Template.15` | `Scout.App` | `CatalogGenerationActiveQueued` | Catálogo · generación {0}: {1} activas · {2} en cola · {3} fallos · {4} cancelaciones · {5} rechazos | Catalog · generation {0}: {1} active · {2} queued · {3} failures · {4} cancellations · {5} rejections |
| `Diagnostics.Template.16` | `Scout.App` | `ReconciliationActiveQueuedRoot` | <br>Reconciliación: {0} activa · {1} en cola · {2} confirmaciones de raíz · {3} fallos · {4} cancelaciones | <br>Reconciliation: {0} active · {1} queued · {2} root confirmations · {3} failures · {4} cancellations |
| `Diagnostics.Template.17` | `Scout.App` | `InferenceActiveWaitingMiB` | <br>Inferencia: {0} activa · {1} esperando · {2:F2} MiB de payload en admisión · {3} fallos · {4} cancelaciones · {5} rechazos | <br>Inference: {0} active · {1} waiting · {2:F2} MiB admission payload · {3} failures · {4} cancellations · {5} rejections |
| `Diagnostics.Label.18` | `Scout.App` | `Available` | disponible | available |
| `Diagnostics.Label.19` | `Scout.App` | `ReadingIndexes` | leyendo índices | reading indexes |
| `Diagnostics.Label.20` | `Scout.App` | `Waiting` | en espera | waiting |
| `Diagnostics.Label.21` | `Scout.App` | `Unchanged` | sin cambios | unchanged |
| `Diagnostics.Label.22` | `Scout.App` | `FullReview` | revisión completa | full review |
| `Diagnostics.Label.23` | `Scout.App` | `Checking` | revisando | checking |
| `Diagnostics.Label.24` | `Scout.App` | `LastCheck` | última revisión | last check |
| `Diagnostics.Label.25` | `Scout.App` | `Yes` | sí | yes |
| `Diagnostics.Label.26` | `Scout.App` | `FromUIRequestIncluding` | Desde solicitud UI, incluye debounce | From UI request, including debounce |
| `Diagnostics.Label.27` | `Scout.App` | `InternalQueryExcludingDebounce` | Consulta interna, sin debounce | Internal query, excluding debounce |
| `Diagnostics.Label.28` | `Scout.App` | `InternalQuery` | Consulta interna | Internal query |
| `Diagnostics.OriginalNotice` | `Scout.App` | `DiagnosticsOriginalNotice` | Los detalles del motor y de Windows conservan sus mensajes originales. | Engine and Windows details retain their original messages. |
| `Progress.0` | `Scout.App` | `NoSemanticTask` | Sin tarea semántica | No semantic task |
| `Progress.1` | `Scout.App` | `CouldNotReleaseSearch` | No se pudo liberar la caché de búsqueda:  | Could not release search cache:  |
| `Progress.2` | `Scout.App` | `EnableSemanticSearchPreferences` | Activa la búsqueda semántica en Preferencias > Semántica. | Enable semantic search in Preferences > Semantic. |
| `Progress.3` | `Scout.App` | `CouldNotSavePause` | No se pudo persistir la pausa:  | Could not save pause state:  |
| `Progress.4` | `Scout.App` | `IndexingTaskQueryVerification` | Ya hay una tarea de índice, consulta o verificación activa. | An indexing task, query, or verification is already active. |
| `Progress.5` | `Scout.App` | `PreparingFilePlan` | Preparando plan de archivos… | Preparing file plan… |
| `Progress.6` | `Scout.App` | `SavedIndexUpDate` | Índice guardado al día · no se generarán embeddings | Saved index up to date · no embeddings will be generated |
| `Progress.7` | `Scout.App` | `Saving` | Guardando ·  | Saving ·  |
| `Progress.8` | `Scout.App` | `FilePendingDueError` | Archivo pendiente por error ·  | File pending due to error ·  |
| `Progress.9` | `Scout.App` | `FileChangedDeferredWithout` | Archivo modificado, diferido o sin texto · pendiente en la siguiente pasada:  | File changed, deferred, or without text · pending next pass:  |
| `Progress.10` | `Scout.App` | `TaskStoppedSavedDocuments` | Tarea detenida · se conservan documentos y fragmentos guardados. Reanuda con Indexar por significado. | Task stopped · saved documents and fragments are retained. Resume with Index by meaning. |
| `Progress.11` | `Scout.App` | `SemanticErrorSeeDiagnostics` | Error semántico · consulta el diagnóstico | Semantic error · see diagnostics |
| `Progress.12` | `Scout.App` | `SemanticQueryAlreadyActive` | Ya hay una consulta semántica activa. | A semantic query is already active. |
| `Progress.13` | `Scout.App` | `QueryCancelled` | Consulta cancelada. | Query cancelled. |
| `Progress.14` | `Scout.App` | `PreparingMedia` | Preparando multimedia ·  | Preparing media ·  |
| `Progress.15` | `Scout.App` | `ImagePrefix` | Imagen ·  | Image ·  |
| `Progress.16` | `Scout.App` | `ImageLowercase` | imagen | image |
| `Progress.17` | `Scout.App` | `SelectiveOCR` | OCR selectivo | Selective OCR |
| `Progress.18` | `Scout.App` | `TextLowercase` | texto | text |
| `Progress.19` | `Scout.App` | `RecognizedText` | texto reconocido | recognized text |
| `Progress.20` | `Scout.App` | `PageLowercase` | página | page |
| `Progress.21` | `Scout.App` | `ShortcutUsePreviousFavorites` | Un atajo está ocupado. Se conservan los favoritos anteriores. | A shortcut is in use. Previous favorites are retained. |
| `Progress.22` | `Scout.App` | `FavoriteChangesWereNot` | No se guardaron los cambios de favoritos:  | Favorite changes were not saved:  |
| `Progress.23` | `Scout.App` | `Favorite` | Favorito ·  | Favorite ·  |
| `Progress.24` | `Scout.App` | `HiddenSuggestionsWereNot` | No se guardaron las sugerencias ocultas:  | Hidden suggestions were not saved:  |
| `Progress.25` | `Scout.App` | `FavoriteCommandUnavailable` | El comando de este favorito ya no está disponible. | This favorite's command is no longer available. |
| `Progress.26` | `Scout.App` | `Estimated` |  estimado |  estimated |
| `Progress.27` | `Scout.App` | `TotalBeingDiscovered` | total en descubrimiento ·  | total being discovered ·  |
| `Progress.28` | `Scout.App` | `NamesAvailable` | Nombres disponibles | Names available |
| `Progress.29` | `Scout.App` | `ContinuingPendingWorkFiles` | Continuando pendiente · {0:N0} archivos ya guardados · {1:N0} fragmentos recuperables | Continuing pending work · {0:N0} files already saved · {1:N0} recoverable fragments |
| `Progress.30` | `Scout.App` | `ProcessingFragment` | Procesando · {0} · fragmento {1}/{2} | Processing · {0} · fragment {1}/{2} |
| `Progress.Names` | `Scout.App` | `ReadingFileNames` | Aprendiendo los nombres de los archivos · {0:N0} de {1:N0} | Learning file names · {0:N0} of {1:N0} |
| `Progress.31` | `Scout.App` | `ProgressSavedFirstFragments` | Avance guardado · {0} · primeros {1} fragmentos; completará después de otros archivos (aún no disponible por significado) | Progress saved · {0} · first {1} fragments; will finish after other files (not yet available by meaning) |
| `Progress.32` | `Scout.App` | `PassCompletedFilesSaved` | Pasada terminada · {0:N0} archivos guardados · multimedia pendiente; consulta su estado de procesamiento | Pass completed · {0:N0} files saved · media pending; check its processing status |
| `Progress.33` | `Scout.App` | `BatchSavedFileTasks` | Lote guardado · {0} tareas de archivo revisadas · continuará automáticamente | Batch saved · {0} file tasks checked · will continue automatically |
| `Progress.34` | `Scout.App` | `PassCompletedSavedFiles` | Pasada terminada · {0:N0} guardados · {1:N0} archivos pendientes por cambios, disponibilidad o presupuesto; se conservará el avance | Pass completed · {0:N0} saved · {1:N0} files pending due to changes, availability, or budget; progress is retained |
| `Progress.35` | `Scout.App` | `SemanticIndexReadyFiles` | Índice semántico listo · {0:N0}/{1:N0} archivos · {2} con error | Semantic index ready · {0:N0}/{1:N0} files · {2} with errors |
| `Progress.36` | `Scout.App` | `SelectiveOCRPage` | OCR selectivo · {0} · página {1} | Selective OCR · {0} · page {1} |
| `Progress.37` | `Scout.App` | `PDFPagesSaved` | PDF · {0} · {1} páginas guardadas | PDF · {0} · {1} pages saved |
| `Progress.38` | `Scout.App` | `PDFPage` | PDF · {0} · página {1:N0}/{2:N0} · {3} | PDF · {0} · page {1:N0}/{2:N0} · {3} |
| `Progress.39` | `Scout.App` | `PDFPagesAvailableOCR` | PDF · {0} · páginas disponibles · OCR pendiente de reintento | PDF · {0} · pages available · OCR pending retry |
| `Progress.40` | `Scout.App` | `MediaProgress` | Multimedia · {0} · {1:F1} s · {2} | Media · {0} · {1:F1} s · {2} |
| `Progress.41` | `Scout.App` | `MediaProgressSaved` | Multimedia · {0} · {1:F1}% · {2:F1}/{3:F1} s guardados | Media · {0} · {1:F1}% · {2:F1}/{3:F1} s saved |
| `Progress.42` | `Scout.App` | `CheckedNewChangedErrors` | {0:N0} revisados · {1:N0} nuevos/cambios · {2} con error | {0:N0} checked · {1:N0} new/changed · {2} with errors |
| `Progress.43` | `Scout.App` | `NameCatalogUpDateIssues` | Catálogo de nombres al día con incidencias · {0} con error · contenido en su propia cola | Name catalog up to date with issues · {0} with errors · content in its own queue |
| `Clipboard.PathCopied` | `Scout.App` | `ClipboardPathCopied` | Ruta copiada. | Path copied. |
| `Pdf.CopySelection` | `Scout.App` | `PdfCopySelection` | Copiar selección | Copy selection |
| `Pdf.OcrPage` | `Scout.App` | `PdfOcrPage` | Reconocer texto de esta página | Recognize this page's text |
| `Pdf.OcrRunning` | `Scout.App` | `PdfOcrRunning` | Reconociendo texto localmente en esta página… | Recognizing this page's text locally… |
| `Pdf.OcrEmpty` | `Scout.App` | `PdfOcrEmpty` | No se reconoció texto. Revisa que Windows tenga instalado un idioma OCR y que la página sea legible. | No text was recognized. Check that Windows has an OCR language installed and that the page is readable. |
| `Pdf.OcrReady` | `Scout.App` | `PdfOcrReady` | Texto OCR listo para seleccionar por palabras y copiar; puede contener errores de reconocimiento. El PDF no se modificó. | OCR text is ready for word selection and copying; recognition may contain errors. The PDF was not modified. |
| `Pdf.OcrLimit` | `Scout.App` | `PdfOcrLimit` | Límite de 64 páginas OCR en esta vista. Abre de nuevo el documento para reconocer otras páginas. | This preview has reached its 64-page OCR limit. Reopen the document to recognize other pages. |
| `Pdf.SelectPage` | `Scout.App` | `PdfSelectPage` | Seleccionar texto de esta página · Ctrl+A | Select this page's text · Ctrl+A |
| `Pdf.NoSelectableText` | `Scout.App` | `PdfNoSelectableText` | Esta página no contiene texto seleccionable; puede ser una imagen escaneada. El OCR es necesario para copiar su texto. | This page has no selectable text; it may be a scanned image. OCR is needed to copy its text. |
| `Pdf.TextUnavailable` | `Scout.App` | `PdfTextUnavailable` | No se pudo preparar la selección de texto. | Text selection could not be prepared. |
| `Pdf.SelectionLimit` | `Scout.App` | `PdfSelectionLimit` | La selección supera el límite de 256 páginas o dos millones de caracteres. Selecciona una parte menor. | The selection exceeds 256 pages or two million characters. Select a smaller section. |
| `Pdf.Changed` | `Scout.App` | `PdfChanged` | El PDF cambió; vuelve a abrir su vista previa. | The PDF changed; reopen its preview. |
| `Pdf.Copied` | `Scout.App` | `PdfCopied` | Texto seleccionado copiado. | Selected text copied. |
| `Pdf.CopyFailed` | `Scout.App` | `PdfCopyFailed` | No se pudo copiar el texto seleccionado. | Could not copy the selected text. |
| `Storage.DriveHeading` | `Scout.App` | `StorageDriveHeading` | {0} usados de {1} | {0} used of {1} |
| `Storage.OfTotal` | `Scout.App` | `StorageOfTotal` | usados de {0} | used of {0} |
| `Cleanup.Title` | `Scout.App` | `CleanupTitle` | Revisar limpieza | Review cleanup |
| `Cleanup.ReviewTemp` | `Scout.App` | `CleanupReviewTemp` | Revisar temporales | Review temporary files |
| `Cleanup.ReviewFiles` | `Scout.App` | `CleanupReviewFiles` | Revisar estos archivos | Review these files |
| `Cleanup.Explanation` | `Scout.App` | `CleanupExplanation` | Elige archivos y revisa sus rutas antes de confirmar. Sólo se admiten archivos personales locales o temporales del usuario; se protegen Scout, modelos, bases de datos, ejecutables, claves y enlaces. Los temporales ofrecidos tienen al menos 7 días. Nada está seleccionado automáticamente. Máximo 100 archivos por operación. Enviar a la Papelera permite restaurarlos; no equivale a espacio liberado. | Choose files and review their paths before confirming. Only local personal files or user temporary files are allowed; Scout, models, databases, executables, keys, and links are protected. Suggested temporary files are at least 7 days old. Nothing is selected automatically. Maximum 100 files per operation. Moving to the Recycle Bin allows restoration; it does not mean space has been freed. |
| `Cleanup.Confirm` | `Scout.App` | `CleanupConfirm` | ¿Enviar estos {0} archivos ({1} de tamaño lógico) a la Papelera de Windows? Se volverán a comprobar sus rutas e identidad. Los archivos cambiados, protegidos o en uso se omitirán. No se vaciará la Papelera. | Move these {0} files ({1} logical size) to the Windows Recycle Bin? Paths and identity will be checked again. Changed, protected, or in-use files will be skipped. The Recycle Bin will not be emptied. |
| `Cleanup.Send` | `Scout.App` | `CleanupSend` | Enviar {0} a la Papelera | Move {0} to Recycle Bin |
| `Cleanup.Back` | `Scout.App` | `CleanupBack` | Volver al almacenamiento | Back to storage |
| `Cleanup.OpenBin` | `Scout.App` | `CleanupOpenBin` | Abrir Papelera para restaurar | Open Recycle Bin to restore |
| `Cleanup.OpenFailed` | `Scout.App` | `CleanupOpenFailed` | No se pudo abrir la Papelera. | Could not open the Recycle Bin. |
| `Cleanup.Reading` | `Scout.App` | `CleanupReading` | Preparando la revisión… | Preparing review… |
| `Cleanup.Review` | `Scout.App` | `CleanupReview` | {0:N0} archivos para revisar · {1:N0} elementos omitidos. Selecciona únicamente los que quieras retirar. | {0:N0} files to review · {1:N0} entries skipped. Select only those you want to remove. |
| `Cleanup.Limited` | `Scout.App` | `CleanupLimited` | La revisión está limitada; no representa todos los archivos del disco. | This review is limited; it does not represent every file on the disk. |
| `Cleanup.ReadFailed` | `Scout.App` | `CleanupReadFailed` | No se pudo preparar la revisión. No se ha borrado nada. | Could not prepare the review. Nothing has been deleted. |
| `Cleanup.Working` | `Scout.App` | `CleanupWorking` | Comprobando y enviando la selección a la Papelera… | Checking and moving the selection to the Recycle Bin… |
| `Cleanup.Result` | `Scout.App` | `CleanupResult` | {0} archivos enviados a la Papelera · {1} omitidos. La Papelera no se ha vaciado; puedes restaurarlos desde ella. | {0} files moved to Recycle Bin · {1} skipped. The Recycle Bin was not emptied; you can restore them there. |
| `Cleanup.Failed` | `Scout.App` | `CleanupFailed` | La operación no pudo completarse. Revisa la Papelera; no se reintentará con borrado permanente. | The operation could not complete. Check the Recycle Bin; permanent deletion will not be attempted. |
| `Storage.Available` | `Scout.App` | `StorageAvailable` | {0} disponibles | {0} available |
| `Storage.ShortFiles` | `Scout.App` | `StorageShortFiles` | {0:N0} archivos medidos | {0:N0} measured files |
| `Storage.Largest` | `Scout.App` | `StorageLargest` | Mayor: {0} ({1}) | Largest: {0} ({1}) |
| `Storage.UnattributedHint` | `Scout.App` | `StorageUnattributedHint` | Espacio usado que este análisis no ha atribuido a una categoría. Incluye ubicaciones no examinadas y diferencias entre tamaño lógico y físico. | Used space this scan has not attributed to a category. Includes unexamined locations and differences between logical and physical sizes. |
| `Storage.Legend.Programs` | `Scout.App` | `StorageLegendPrograms` | Programas | Apps |
| `Storage.Legend.Development` | `Scout.App` | `StorageLegendDevelopment` | Desarrollo | Developer |
| `Storage.Legend.Images` | `Scout.App` | `StorageLegendImages` | Imágenes | Photos |
| `Storage.Legend.Video` | `Scout.App` | `StorageLegendVideo` | Video | Movies |
| `Storage.Legend.Documents` | `Scout.App` | `StorageLegendDocuments` | Documentos | Documents |
| `Storage.Legend.Audio` | `Scout.App` | `StorageLegendAudio` | Audio | Music |
| `Storage.Legend.Data` | `Scout.App` | `StorageLegendData` | Datos | Data |
| `Storage.Legend.Archives` | `Scout.App` | `StorageLegendArchives` | Comprimidos | Archives |
| `Storage.Legend.Caches` | `Scout.App` | `StorageLegendCaches` | Cachés | Caches |
| `Storage.Legend.Trash` | `Scout.App` | `StorageLegendTrash` | Papelera | Trash |
| `Storage.Category.Trash` | `Scout.App` | `StorageCategoryTrash` | Papelera | Recycle Bin |
| `Storage.TrashHint` | `Scout.App` | `StorageTrashHint` | Papelera de este usuario: {0} · {1:N0} elementos. Ábrela para revisar o restaurar. | This user's Recycle Bin: {0} · {1:N0} items. Open it to review or restore. |
| `Storage.Legend.Scout` | `Scout.App` | `StorageLegendScout` | Scout | Scout |
| `Storage.Legend.OtherFiles` | `Scout.App` | `StorageLegendOtherFiles` | Otros archivos | Other files |
| `Storage.Legend.Other` | `Scout.App` | `StorageLegendOther` | Sin clasificar | Unclassified |
| `Storage.Legend.Free` | `Scout.App` | `StorageLegendFree` | Disponible | Available |
| `Storage.Analyzing` | `Scout.App` | `StorageAnalyzing` | Clasificando almacenamiento · {0:N0} archivos medidos… | Classifying storage · {0:N0} files measured… |
| `Storage.ExpandedScan` | `Scout.App` | `StorageExpandedScan` | Análisis ampliado | Extended analysis |
| `Storage.ExpandedScanHint` | `Scout.App` | `StorageExpandedScanHint` | Amplía el análisis general hasta dos minutos. Salir de esta vista cancela el análisis. | Extends the general analysis to up to two minutes. Leaving this view cancels it. |
| `Storage.SelectCategory` | `Scout.App` | `StorageSelectCategory` | Selecciona una categoría para ver su detalle. | Select a category to see its details. |
| `Storage.MeasuredFiles` | `Scout.App` | `StorageMeasuredFiles` | {0:N0} archivos medidos en las carpetas analizadas. | {0:N0} files measured in the analyzed folders. |
| `Storage.ReportedSize` | `Scout.App` | `StorageReportedSize` | Windows reporta {0} | Windows reports {0} |
| `Storage.UnreportedSize` | `Scout.App` | `StorageUnreportedSize` | Tamaño no reportado por Windows | Size not reported by Windows |
| `Storage.ProgramCount` | `Scout.App` | `StorageProgramCount` | Programas instalados · {0} | Installed programs · {0} |
| `Storage.RegistryNote` | `Scout.App` | `StorageRegistryNote` | Programas con registro de desinstalación de Windows. El tamaño reportado es una estimación del instalador; no se suma a los bytes medidos. Puede no incluir todas las apps de Microsoft Store. | Programs registered with Windows uninstall information. Reported size is an installer estimate and is not added to measured bytes. This may not include every Microsoft Store app. |
| `Storage.AnalysisScope` | `Scout.App` | `StorageAnalysisScope` | {0:N0} archivos clasificados · {1:N0} accesos no disponibles · {2:N0} enlaces omitidos. Tamaños lógicos de carpetas personales, programas y trabajo; el resto permanece sin atribuir. No se borra nada. | {0:N0} files classified · {1:N0} inaccessible entries · {2:N0} skipped links. Logical sizes from personal, program, and work folders; the remainder stays unattributed. Nothing is deleted. |
| `Storage.AnalysisLimited` | `Scout.App` | `StorageAnalysisLimited` | Análisis parcial por límite de tiempo o entradas. | Partial analysis due to time or entry limit. |
| `Storage.Category.Programs` | `Scout.App` | `StorageCategoryPrograms` | Programas | Programs |
| `Storage.Category.Video` | `Scout.App` | `StorageCategoryVideo` | Video | Video |
| `Storage.Category.Audio` | `Scout.App` | `StorageCategoryAudio` | Audio | Audio |
| `Storage.Category.Images` | `Scout.App` | `StorageCategoryImages` | Imágenes | Images |
| `Storage.Category.Documents` | `Scout.App` | `StorageCategoryDocuments` | Documentos | Documents |
| `Storage.Category.Development` | `Scout.App` | `StorageCategoryDevelopment` | Desarrollo y modelos | Development and models |
| `Storage.Category.Data` | `Scout.App` | `StorageCategoryData` | Datos y bases de datos | Data and databases |
| `Storage.Category.Archives` | `Scout.App` | `StorageCategoryArchives` | Comprimidos e imágenes de disco | Archives and disk images |
| `Storage.Category.Caches` | `Scout.App` | `StorageCategoryCaches` | Cachés y temporales | Caches and temporary files |
| `Storage.Category.Scout` | `Scout.App` | `StorageCategoryScout` | Scout | Scout |
| `Storage.Category.OtherFiles` | `Scout.App` | `StorageCategoryOtherFiles` | Otros archivos medidos | Other measured files |
| `Settings.BackdropOff` | `Scout.App` | `SettingsBackdropOff` | Fondo sólido seleccionado. | Solid background selected. |
| `Window.SettingsOpenedHint` | `Scout.App` | `WindowSettingsOpenedHint` | Scout: página abierta. Windows no expuso un control único para resaltar. | Scout: page opened. Windows did not expose a unique control to highlight. |
| `Settings.BackdropActive` | `Scout.App` | `SettingsBackdropActive` | Material de Windows activo · tinte {0}%. | Windows backdrop active · tint {0}%. |
| `Settings.BackdropUnavailable` | `Scout.App` | `SettingsBackdropUnavailable` | Windows está usando un fondo sólido. Revisa sus efectos de transparencia y el alto contraste. | Windows is using a solid background. Check its transparency effects and high contrast settings. |
| `Category.Settings` | `Scout.Core` | `CategorySettings` | Ajustes | Settings |
| `Category.Folders` | `Scout.Core` | `CategoryFolders` | Carpetas | Folders |
| `Group.Calculator` | `Scout.App` | `GroupCalculator` | Calculadora | Calculator |
| `Group.ByMeaning` | `Scout.App` | `GroupByMeaning` | Por significado | By meaning |
| `Group.BestMatch` | `Scout.App` | `GroupBestMatch` | Mejor coincidencia | Top hit |
| `Group.AlsoIn` | `Scout.App` | `GroupAlsoIn` | También en | Also on |
| `Kind.Calculator` | `Scout.Core` | `KindCalculator` | Calculadora | Calculator |
| `Phase.CheckingChanges` | `Scout.Core` | `PhaseCheckingChanges` | Comprobando cambios | Checking for changes |
| `Phase.MftNamesAvailable` | `Scout.Core` | `PhaseMftNamesAvailable` | Nombres MFT disponibles | MFT names available |
| `Phase.UpdatingContent` | `Scout.Core` | `PhaseUpdatingContent` | Actualizando contenido | Updating content |
| `Phase.UpdatingBatchContent` | `Scout.Core` | `PhaseUpdatingBatchContent` | Actualizando contenido del lote | Updating batch content |
| `Settings.TintAccessible` | `Scout.App` | `SettingsTintAccessible` | Oscurecimiento del cristal | Glass tint level |
| `Shortcut.NeedsResult` | `Scout.App` | `ShortcutNeedsResult` | Elige primero un resultado. | Choose a result first. |
| `Shortcut.NotForResult` | `Scout.App` | `ShortcutNotForResult` | {0} no sirve con este resultado. | {0} does not work with this result. |
| `Settings.ShortcutInvalid` | `Scout.App` | `SettingsShortcutInvalid` | Usa modificadores + letra, número, Espacio o F1–F11. | Use modifiers plus a letter, number, Space or F1–F11. |
| `Settings.EnginePathsPending` | `Scout.App` | `SettingsEnginePathsPending` | Consulta el estado para verificar el motor. La búsqueda de nombres y texto no lo necesita. | Check the status to verify the engine. Name and text search do not need it. |
| `AppPreview.StartMenu` | `Scout.App` | `AppPreviewStartMenu` | Acceso del menú Inicio | Start menu shortcut |
| `AppPreview.PowerShell` | `Scout.App` | `AppPreviewPowerShell` | PowerShell moderno · carpeta personal | Modern PowerShell · home folder |
| `AppPreview.Registered` | `Scout.App` | `AppPreviewRegistered` | Aplicación registrada en Windows | App registered in Windows |
| `AppPreview.Store` | `Scout.App` | `AppPreviewStore` | Catálogo de aplicaciones de Windows | Windows app catalog |
| `Media.VisualContent` | `Scout.Core` | `MediaVisualContent` | Contenido visual | Visual content |
| `Media.VisualPage` | `Scout.Core` | `MediaVisualPage` | Página visual | Visual page |
| `Media.PdfText` | `Scout.Core` | `MediaPdfText` | Texto PDF | PDF text |
| `Media.PageOcrText` | `Scout.Core` | `MediaPageOcrText` | Texto OCR de página | Page OCR text |
| `Media.Audio` | `Scout.Core` | `MediaAudio` | Audio | Audio |
| `Media.VideoFrame` | `Scout.Core` | `MediaVideoFrame` | Frame de video | Video frame |
| `Media.Generic` | `Scout.Core` | `MediaGeneric` | Medio | Media |
| `Media.AtPage` | `Scout.Core` | `MediaAtPage` |  · página {0} |  · page {0} |
| `Media.AtInstant` | `Scout.Core` | `MediaAtInstant` |  · instante {0} s |  · at {0} s |
| `Media.Span` | `Scout.Core` | `MediaSpan` |  · {0}–{1} s |  · {0}–{1} s |
| `Media.Coverage` | `Scout.Core` | `MediaCoverage` |  · cobertura  |  · coverage  |
| `Media.ProjectorMissing` | `Scout.Core` | `MediaProjectorMissing` | Medios pendientes: falta instalar el proyector multimodal emparejado | Media pending: the paired multimodal projector is not installed |
| `Media.ToolsMissing` | `Scout.Core` | `MediaToolsMissing` | Medios pendientes: falta el manifiesto verificado de FFmpeg/ffprobe | Media pending: the verified FFmpeg/ffprobe manifest is missing |
| `Media.PassSummary` | `Scout.Core` | `MediaPassSummary` | Medios: {0}/{1} archivos guardados · {2} unidades calculadas · {3} reutilizadas · {4} errores; límites y cobertura por resultado | Media: {0}/{1} files saved · {2} units computed · {3} reused · {4} errors; limits and coverage per result |
| `Media.FilePending` | `Scout.Core` | `MediaFilePending` | Archivo multimedia pendiente: {0} · {1} · reintento automático en {2} min. | Media file pending: {0} · {1} · automatic retry in {2} min. |
| `Media.PreparationFailed` | `Scout.Core` | `MediaPreparationFailed` | Multimedia pendiente: no se pudo preparar el procesamiento ·  | Media pending: processing could not be prepared ·  |
| `Status.LocalIndexPrefix` | `Scout.App` | `StatusLocalIndexPrefix` | Índice local:  | Local index:  |
| `MediaReport.Channels` | `Scout.App` | `MediaReportChannels` | Canales multimedia locales: OCR {0} · ASR {1} | Local media channels: OCR {0} · ASR {1} |
| `MediaReport.Enabled` | `Scout.App` | `MediaReportEnabled` | habilitado | enabled |
| `MediaReport.Disabled` | `Scout.App` | `MediaReportDisabled` | desactivado | disabled |
| `MediaReport.AsrEnabled` | `Scout.App` | `MediaReportAsrEnabled` | habilitado; el motor se verifica al extraer, independientemente de la semántica | enabled; the engine is verified during extraction, independently of semantic search |
| `MediaReport.Transcription` | `Scout.App` | `MediaReportTranscription` | Transcripción literal: {0} | Literal transcription: {0} |
| `MediaReport.TranscriptionReady` | `Scout.App` | `MediaReportTranscriptionReady` | motores locales configurados; pendientes de verificación al procesar | local engines configured; verified when processing |
| `MediaReport.TranscriptionMissing` | `Scout.App` | `MediaReportTranscriptionMissing` | motor no disponible: prepara FFmpeg, whisper.cpp y su modelo local | engine unavailable: set up FFmpeg, whisper.cpp and its local model |
| `MediaReport.TranscriptionOff` | `Scout.App` | `MediaReportTranscriptionOff` | Transcripción literal desactivada | Literal transcription disabled |
| `MediaReport.PdfOcr` | `Scout.App` | `MediaReportPdfOcr` | OCR selectivo por página PDF: {0} | Selective PDF page OCR: {0} |
| `MediaReport.PdfOcrEnabled` | `Scout.App` | `MediaReportPdfOcrEnabled` | habilitado; usa idiomas instalados | enabled; uses installed languages |
| `MediaReport.OcrLanguages` | `Scout.App` | `MediaReportOcrLanguages` | Idiomas OCR instalados: {0} | Installed OCR languages: {0} |
| `MediaReport.OcrLanguagesUnavailable` | `Scout.App` | `MediaReportOcrLanguagesUnavailable` | no disponibles en esta sesión | unavailable in this session |
| `MediaReport.Multimodal` | `Scout.App` | `MediaReportMultimodal` | Multimedia EmbeddingGemma 2: {0} | EmbeddingGemma 2 media: {0} |
| `MediaReport.MultimodalEnabled` | `Scout.App` | `MediaReportMultimodalEnabled` | habilitada para motor nativo; requiere proyector verificado | enabled for the native engine; requires a verified projector |
| `MediaReport.MultimodalDisabled` | `Scout.App` | `MediaReportMultimodalDisabled` | desactivada | disabled |
| `Engine.PowerPending` | `Scout.App` | `EnginePowerPending` | Pendiente | Pending |
| `Engine.PythonNotApplicable` | `Scout.App` | `EnginePythonNotApplicable` | No aplica al motor nativo | Not applicable to the native engine |
| `Telemetry.NoSample` | `Scout.App` | `TelemetryNoSample` | sin muestra | no sample |
| `Telemetry.Names` | `Scout.App` | `TelemetryNames` | Nombres (ejecución) | Names (run) |
| `Telemetry.Lexical` | `Scout.App` | `TelemetryLexical` | Texto (ejecución del lector) | Text (reader run) |
| `Telemetry.Semantic` | `Scout.App` | `TelemetrySemantic` | Significado (preparación + inferencia + recuperación) | Meaning (preparation + inference + retrieval) |
| `Telemetry.LexicalFirst` | `Scout.App` | `TelemetryLexicalFirst` | Frase exacta disponible (sin esperar texto amplio) | Exact phrase available (without waiting for broad text) |
| `Telemetry.Interactive` | `Scout.App` | `TelemetryInteractive` | Interactiva completa (incluye debounce y espera híbrida) | Full interactive (includes debounce and hybrid wait) |
| `Telemetry.Background` | `Scout.App` | `TelemetryBackground` | Actualización en segundo plano | Background refresh |
| `Telemetry.Stage` | `Scout.App` | `TelemetryStage` | {0}: p50 {1} · p95 {2} · ventana {3} completadas · canceladas {4} · fallidas {5} · candidatos última {6} | {0}: p50 {1} · p95 {2} · window {3} completed · cancelled {4} · failed {5} · last candidates {6} |
| `Telemetry.Header` | `Scout.App` | `TelemetryHeader` | Medición de esta sesión (ventana máxima 512 por vía; no certifica objetivos):<br> | This session's measurements (at most 512 per path; does not certify targets):<br> |
| `Telemetry.SavedHeader` | `Scout.App` | `TelemetrySavedHeader` | Historial guardado (suma sesiones y versiones anteriores de Scout; no dice cómo va hoy):<br> | Saved history (adds up earlier sessions and versions of Scout; it does not say how today is going):<br> |
| `Telemetry.Repairs` | `Scout.App` | `TelemetryRepairs` | <br>Reparaciones sin texto nuevo: {0} · texto anterior conservado; se reintenta al cambiar archivo o extractor. | <br>Repairs without new text: {0} · previous text kept; retried when the file or extractor changes. |
| `Command.VolumeAt` | `Scout.Core` | `CommandVolumeAt` | Volumen al {0}% | Volume at {0}% |
| `Command.VolumeDetail` | `Scout.Core` | `CommandVolumeDetail` | Ajusta el volumen del dispositivo predeterminado. | Adjust the default device's volume. |
| `Command.BrightnessAt` | `Scout.Core` | `CommandBrightnessAt` | Brillo al {0}% | Brightness at {0}% |
| `Command.BrightnessDetail` | `Scout.Core` | `CommandBrightnessDetail` | Compatible con pantallas que expongan control de brillo WMI. | Compatible with displays that expose WMI brightness controls. |
| `Command.WinSettingsDetail` | `Scout.Core` | `CommandWinSettingsDetail` | Abrir Configuración de Windows > {0} > {1}. | Open Windows Settings > {0} > {1}. |
| `Command.PreferenceDetail` | `Scout.Core` | `CommandPreferenceDetail` | Abrir este ajuste de Scout. | Open this Scout setting. |
| `Command.Confirm` | `Scout.Core` | `CommandConfirm` | ¿{0}?<br>{1} | {0}?<br>{1} |
| `Hotkey.Space` | `Scout.Core` | `HotkeySpace` | Espacio | Space |
| `Command.lock.Title` | `Scout.Core` | `CommandLockTitle` | Bloquear equipo | Lock computer |
| `Command.lock.Detail` | `Scout.Core` | `CommandLockDetail` | Bloquea tu sesión de Windows. | Lock your Windows session. |
| `Command.restart.Title` | `Scout.Core` | `CommandRestartTitle` | Reiniciar equipo | Restart computer |
| `Command.restart.Detail` | `Scout.Core` | `CommandRestartDetail` | Guarda tu trabajo antes de continuar. | Save your work before continuing. |
| `Command.shutdown.Title` | `Scout.Core` | `CommandShutdownTitle` | Apagar equipo | Shut down computer |
| `Command.shutdown.Detail` | `Scout.Core` | `CommandShutdownDetail` | Guarda tu trabajo antes de continuar. | Save your work before continuing. |
| `Command.sleep.Title` | `Scout.Core` | `CommandSleepTitle` | Suspender equipo | Sleep computer |
| `Command.sleep.Detail` | `Scout.Core` | `CommandSleepDetail` | Suspende según la configuración del equipo. | Sleep according to this computer's power settings. |
| `Command.hibernate.Title` | `Scout.Core` | `CommandHibernateTitle` | Hibernar equipo | Hibernate computer |
| `Command.hibernate.Detail` | `Scout.Core` | `CommandHibernateDetail` | Requiere que Windows tenga habilitada la hibernación. | Requires hibernation to be enabled in Windows. |
| `Command.signout.Title` | `Scout.Core` | `CommandSignoutTitle` | Cerrar sesión | Sign out |
| `Command.signout.Detail` | `Scout.Core` | `CommandSignoutDetail` | Solicita cerrar la sesión actual sin forzar las apps. | Request sign-out without forcing apps to close. |
| `Command.desktop.Title` | `Scout.Core` | `CommandDesktopTitle` | Mostrar escritorio | Show desktop |
| `Command.desktop.Detail` | `Scout.Core` | `CommandDesktopDetail` | Alterna entre escritorio y ventanas. | Switch between the desktop and windows. |
| `Command.close-active.Title` | `Scout.Core` | `CommandCloseActiveTitle` | Cerrar la app anterior | Close previous app |
| `Command.close-active.Detail` | `Scout.Core` | `CommandCloseActiveDetail` | Solicita cerrar la ventana que usabas antes de abrir Scout. | Request to close the window you used before opening Scout. |
| `Command.close-all.Title` | `Scout.Core` | `CommandCloseAllTitle` | Cerrar todas las apps | Close all apps |
| `Command.close-all.Detail` | `Scout.Core` | `CommandCloseAllDetail` | Solicita cerrar las ventanas visibles. No termina procesos por la fuerza. | Request to close visible windows. Processes are not forcibly terminated. |
| `Command.close-others.Title` | `Scout.Core` | `CommandCloseOthersTitle` | Cerrar apps excepto la anterior | Close apps except previous |
| `Command.close-others.Detail` | `Scout.Core` | `CommandCloseOthersDetail` | Conserva la ventana anterior y solicita cerrar las demás. | Keep the previous window and request to close the others. |
| `Command.mute.Title` | `Scout.Core` | `CommandMuteTitle` | Silenciar / activar sonido | Mute / unmute sound |
| `Command.mute.Detail` | `Scout.Core` | `CommandMuteDetail` | Alterna el silencio del dispositivo de salida predeterminado. | Toggle mute for the default output device. |
| `Command.volume-up.Title` | `Scout.Core` | `CommandVolumeUpTitle` | Subir volumen 10% | Volume up 10% |
| `Command.volume-up.Detail` | `Scout.Core` | `CommandVolumeUpDetail` | Ajusta el volumen de salida. | Adjust output volume. |
| `Command.volume-down.Title` | `Scout.Core` | `CommandVolumeDownTitle` | Bajar volumen 10% | Volume down 10% |
| `Command.volume-down.Detail` | `Scout.Core` | `CommandVolumeDownDetail` | Ajusta el volumen de salida. | Adjust output volume. |
| `Command.play-pause.Title` | `Scout.Core` | `CommandPlayPauseTitle` | Reproducir / pausar | Play / pause |
| `Command.play-pause.Detail` | `Scout.Core` | `CommandPlayPauseDetail` | Envía la tecla multimedia de reproducción. | Send the media play/pause key. |
| `Command.media-next.Title` | `Scout.Core` | `CommandMediaNextTitle` | Siguiente pista | Next track |
| `Command.media-next.Detail` | `Scout.Core` | `CommandMediaNextDetail` | Envía la tecla multimedia de siguiente pista. | Send the next-track media key. |
| `Command.media-prev.Title` | `Scout.Core` | `CommandMediaPrevTitle` | Pista anterior | Previous track |
| `Command.media-prev.Detail` | `Scout.Core` | `CommandMediaPrevDetail` | Envía la tecla multimedia de pista anterior. | Send the previous-track media key. |
| `Command.clipboard-clear.Title` | `Scout.Core` | `CommandClipboardClearTitle` | Limpiar portapapeles | Clear clipboard |
| `Command.clipboard-clear.Detail` | `Scout.Core` | `CommandClipboardClearDetail` | Borra el contenido actual del portapapeles. | Clear the current clipboard contents. |
| `Command.recycle-empty.Title` | `Scout.Core` | `CommandRecycleEmptyTitle` | Vaciar papelera | Empty Recycle Bin |
| `Command.recycle-empty.Detail` | `Scout.Core` | `CommandRecycleEmptyDetail` | Windows muestra su confirmación de eliminación. | Windows displays its deletion confirmation. |
| `Command.settings.Title` | `Scout.Core` | `CommandSettingsTitle` | Configuración de Windows | Windows Settings |
| `Command.settings.Detail` | `Scout.Core` | `CommandSettingsDetail` | Abrir configuración. | Open Settings. |
| `Command.settings-sound.Title` | `Scout.Core` | `CommandSettingsSoundTitle` | Ajustes de sonido | Sound settings |
| `Command.settings-sound.Detail` | `Scout.Core` | `CommandSettingsSoundDetail` | Dispositivos y audio. | Audio and devices. |
| `Command.settings-display.Title` | `Scout.Core` | `CommandSettingsDisplayTitle` | Ajustes de pantalla | Display settings |
| `Command.settings-display.Detail` | `Scout.Core` | `CommandSettingsDisplayDetail` | Resolución, escala y pantallas. | Resolution, scaling, and displays. |
| `Command.settings-wifi.Title` | `Scout.Core` | `CommandSettingsWifiTitle` | Ajustes de Wi-Fi | Wi-Fi settings |
| `Command.settings-wifi.Detail` | `Scout.Core` | `CommandSettingsWifiDetail` | Conexiones inalámbricas. | Wireless connections. |
| `Command.settings-bluetooth.Title` | `Scout.Core` | `CommandSettingsBluetoothTitle` | Ajustes de Bluetooth | Bluetooth settings |
| `Command.settings-bluetooth.Detail` | `Scout.Core` | `CommandSettingsBluetoothDetail` | Dispositivos Bluetooth. | Bluetooth devices. |
| `Command.settings-power.Title` | `Scout.Core` | `CommandSettingsPowerTitle` | Ajustes de energía | Power settings |
| `Command.settings-power.Detail` | `Scout.Core` | `CommandSettingsPowerDetail` | Batería y energía. | Battery and power. |
| `Command.settings-apps.Title` | `Scout.Core` | `CommandSettingsAppsTitle` | Aplicaciones instaladas | Installed apps |
| `Command.settings-apps.Detail` | `Scout.Core` | `CommandSettingsAppsDetail` | Administrar aplicaciones desde Windows. | Manage applications in Windows. |
| `Command.taskmgr.Title` | `Scout.Core` | `CommandTaskmgrTitle` | Administrador de tareas | Task Manager |
| `Command.taskmgr.Detail` | `Scout.Core` | `CommandTaskmgrDetail` | Procesos y rendimiento. | Processes and performance. |
| `Command.explorer.Title` | `Scout.Core` | `CommandExplorerTitle` | Explorador de archivos | File Explorer |
| `Command.explorer.Detail` | `Scout.Core` | `CommandExplorerDetail` | Abre el Explorador. | Open File Explorer. |
| `Command.terminal.Title` | `Scout.Core` | `CommandTerminalTitle` | Abrir terminal | Open terminal |
| `Command.terminal.Detail` | `Scout.Core` | `CommandTerminalDetail` | Abre PowerShell 7 si está instalado; si falta, Windows PowerShell. | Open PowerShell 7 if installed; otherwise Windows PowerShell. |
| `Command.screenshot.Title` | `Scout.Core` | `CommandScreenshotTitle` | Recorte de pantalla | Snipping Tool |
| `Command.screenshot.Detail` | `Scout.Core` | `CommandScreenshotDetail` | Abre la herramienta de recorte de Windows. | Open the Windows snipping tool. |
| `Command.downloads.Title` | `Scout.Core` | `CommandDownloadsTitle` | Descargas | Downloads |
| `Command.downloads.Detail` | `Scout.Core` | `CommandDownloadsDetail` | Abrir carpeta Descargas. | Open the Downloads folder. |
| `Command.documents.Title` | `Scout.Core` | `CommandDocumentsTitle` | Documentos | Documents |
| `Command.documents.Detail` | `Scout.Core` | `CommandDocumentsDetail` | Abrir carpeta Documentos. | Open the Documents folder. |
| `Command.desktop-folder.Title` | `Scout.Core` | `CommandDesktopFolderTitle` | Carpeta Escritorio | Desktop folder |
| `Command.desktop-folder.Detail` | `Scout.Core` | `CommandDesktopFolderDetail` | Abrir carpeta Escritorio. | Open the Desktop folder. |
| `Command.scout-folders.Title` | `Scout.Core` | `CommandScoutFoldersTitle` | Carpetas de proyectos | Project folders |
| `Command.scout-folders.Detail` | `Scout.Core` | `CommandScoutFoldersDetail` | Elegir qué carpetas indexar. | Choose which folders to index. |
| `Command.scout-index.Title` | `Scout.Core` | `CommandScoutIndexTitle` | Actualizar índice | Refresh index |
| `Command.scout-index.Detail` | `Scout.Core` | `CommandScoutIndexDetail` | Reanudar y revisar cambios. | Resume and check for changes. |
| `Command.scout-pause.Title` | `Scout.Core` | `CommandScoutPauseTitle` | Pausar indexación | Pause indexing |
| `Command.scout-pause.Detail` | `Scout.Core` | `CommandScoutPauseDetail` | Pausa también las actualizaciones automáticas. | Also pause automatic updates. |
| `Command.scout-exit.Title` | `Scout.Core` | `CommandScoutExitTitle` | Salir de Scout | Quit Scout |
| `Command.scout-exit.Detail` | `Scout.Core` | `CommandScoutExitDetail` | Cierra Scout y libera el atajo. | Close Scout and release its shortcut. |
| `Command.magnifier.Title` | `Scout.Core` | `CommandMagnifierTitle` | Lupa | Magnifier |
| `Command.magnifier.Detail` | `Scout.Core` | `CommandMagnifierDetail` | Abre la Lupa de Windows para ampliar la pantalla. | Open Windows Magnifier to enlarge the screen. |
| `Command.on-screen-keyboard.Title` | `Scout.Core` | `CommandOnScreenKeyboardTitle` | Teclado en pantalla | On-Screen Keyboard |
| `Command.on-screen-keyboard.Detail` | `Scout.Core` | `CommandOnScreenKeyboardDetail` | Abre el teclado en pantalla de Windows. | Open the Windows on-screen keyboard. |
| `Command.narrator.Title` | `Scout.Core` | `CommandNarratorTitle` | Narrador | Narrator |
| `Command.narrator.Detail` | `Scout.Core` | `CommandNarratorDetail` | Abre el lector de pantalla Narrador de Windows. | Open the Windows Narrator screen reader. |
| `Command.character-map.Title` | `Scout.Core` | `CommandCharacterMapTitle` | Mapa de caracteres | Character Map |
| `Command.character-map.Detail` | `Scout.Core` | `CommandCharacterMapDetail` | Abre el mapa de caracteres de Windows para consultar y copiar símbolos. | Open Windows Character Map to view and copy symbols. |
| `Command.windows-calculator.Title` | `Scout.Core` | `CommandWindowsCalculatorTitle` | Calculadora de Windows | Windows Calculator |
| `Command.windows-calculator.Detail` | `Scout.Core` | `CommandWindowsCalculatorDetail` | Abre la aplicación Calculadora de Windows. | Open the Windows Calculator app. |
| `Command.notepad.Title` | `Scout.Core` | `CommandNotepadTitle` | Bloc de notas | Notepad |
| `Command.notepad.Detail` | `Scout.Core` | `CommandNotepadDetail` | Abre el Bloc de notas de Windows. | Open Windows Notepad. |
| `Command.disk-cleanup.Title` | `Scout.Core` | `CommandDiskCleanupTitle` | Liberador de espacio en disco | Disk Cleanup |
| `Command.disk-cleanup.Detail` | `Scout.Core` | `CommandDiskCleanupDetail` | Abre la herramienta de Windows; tú eliges qué revisar o eliminar. | Open the Windows tool; you choose what to review or delete. |
| `Command.device-manager.Title` | `Scout.Core` | `CommandDeviceManagerTitle` | Administrador de dispositivos | Device Manager |
| `Command.device-manager.Detail` | `Scout.Core` | `CommandDeviceManagerDetail` | Consulta dispositivos, controladores y su estado en Windows. | View devices, drivers, and their status in Windows. |
| `Command.disk-management.Title` | `Scout.Core` | `CommandDiskManagementTitle` | Administración de discos | Disk Management |
| `Command.disk-management.Detail` | `Scout.Core` | `CommandDiskManagementDetail` | Abre las unidades y particiones. Windows controla los permisos para modificarlas. | Open drives and partitions. Windows controls permissions to modify them. |
| `Command.event-viewer.Title` | `Scout.Core` | `CommandEventViewerTitle` | Visor de eventos | Event Viewer |
| `Command.event-viewer.Detail` | `Scout.Core` | `CommandEventViewerDetail` | Consulta los registros y eventos de Windows. | View Windows logs and events. |
| `Command.services.Title` | `Scout.Core` | `CommandServicesTitle` | Servicios de Windows | Windows Services |
| `Command.services.Detail` | `Scout.Core` | `CommandServicesDetail` | Consulta los servicios. Windows solicita los permisos necesarios al realizar cambios. | View services. Windows requests the permissions needed for changes. |
| `Command.computer-management.Title` | `Scout.Core` | `CommandComputerManagementTitle` | Administración de equipos | Computer Management |
| `Command.computer-management.Detail` | `Scout.Core` | `CommandComputerManagementDetail` | Abre las herramientas de administración del equipo. | Open computer administration tools. |
| `Command.system-information.Title` | `Scout.Core` | `CommandSystemInformationTitle` | Información del sistema | System Information |
| `Command.system-information.Detail` | `Scout.Core` | `CommandSystemInformationDetail` | Consulta el hardware, los componentes y la configuración del sistema. | View hardware, components, and system configuration. |
| `Command.resource-monitor.Title` | `Scout.Core` | `CommandResourceMonitorTitle` | Monitor de recursos | Resource Monitor |
| `Command.resource-monitor.Detail` | `Scout.Core` | `CommandResourceMonitorDetail` | Consulta el uso de CPU, memoria, disco y red. | View CPU, memory, disk, and network usage. |
| `Command.control-panel.Title` | `Scout.Core` | `CommandControlPanelTitle` | Panel de control | Control Panel |
| `Command.control-panel.Detail` | `Scout.Core` | `CommandControlPanelDetail` | Abre el Panel de control clásico de Windows. | Open the classic Windows Control Panel. |
| `Command.windows-terminal.Title` | `Scout.Core` | `CommandWindowsTerminalTitle` | Windows Terminal | Windows Terminal |
| `Command.windows-terminal.Detail` | `Scout.Core` | `CommandWindowsTerminalDetail` | Abre Windows Terminal; si no está disponible, abre PowerShell. | Open Windows Terminal; if unavailable, open PowerShell. |
| `Command.scout-updates.Title` | `Scout.Core` | `CommandScoutUpdatesTitle` | Buscar actualizaciones de Scout | Check for Scout updates |
| `Command.scout-updates.Detail` | `Scout.Core` | `CommandScoutUpdatesDetail` | Comprobar nuevas versiones en el canal público firmado. | Check new versions on the signed public channel. |
| `Command.scout-about.Title` | `Scout.Core` | `CommandScoutAboutTitle` | Acerca de Scout | About Scout |
| `Command.scout-about.Detail` | `Scout.Core` | `CommandScoutAboutDetail` | Información y versión de la aplicación. | Application information and version. |
| `Command.scout-status.Title` | `Scout.Core` | `CommandScoutStatusTitle` | Estado y diagnóstico de Scout | Scout status and diagnostics |
| `Command.scout-status.Detail` | `Scout.Core` | `CommandScoutStatusDetail` | Progreso, dispositivo, memoria y detalles técnicos. | Progress, device, memory, and technical details. |
| `Command.scout-preferences.Title` | `Scout.Core` | `CommandScoutPreferencesTitle` | Preferencias de Scout | Scout preferences |
| `Command.scout-preferences.Detail` | `Scout.Core` | `CommandScoutPreferencesDetail` | Atajo, apariencia y búsqueda local. | Shortcut, appearance, and local search. |
| `Command.scout-appearance.Title` | `Scout.Core` | `CommandScoutAppearanceTitle` | Apariencia de Scout | Scout appearance |
| `Command.scout-appearance.Detail` | `Scout.Core` | `CommandScoutAppearanceDetail` | Cristal, tipografía y movimiento. | Glass, typography, and motion. |
| `Command.scout-identity.Title` | `Scout.Core` | `CommandScoutIdentityTitle` | Identidad de Scout | Scout identity |
| `Command.scout-identity.Detail` | `Scout.Core` | `CommandScoutIdentityDetail` | Color e identidad visual de la mascota. | Mascot color and visual identity. |
| `Command.scout-semantic-settings.Title` | `Scout.Core` | `CommandScoutSemanticSettingsTitle` | Ajustes de semántica de Scout | Scout semantic settings |
| `Command.scout-semantic-settings.Detail` | `Scout.Core` | `CommandScoutSemanticSettingsDetail` | Dispositivo, alcance y procesamiento local. | Device, scope, and local processing. |
| `Command.scout-favorites.Title` | `Scout.Core` | `CommandScoutFavoritesTitle` | Gestionar favoritos | Manage favorites |
| `Command.scout-favorites.Detail` | `Scout.Core` | `CommandScoutFavoritesDetail` | Fijados y frecuentes. | Pinned and frequent items. |
| `Command.scout-widgets.Detail` | `Scout.Core` | `CommandScoutWidgetsDetail` | Temporizador, lo que lees, tu equipo y tus páginas. | Timer, what you are reading, this computer and your pages. |
| `Command.scout-ntfs.Title` | `Scout.Core` | `CommandScoutNtfsTitle` | Lectura rápida del disco | Fast disk reading |
| `Command.scout-ntfs.Detail` | `Scout.Core` | `CommandScoutNtfsDetail` | Mira cómo está y dale permiso si le falta. | See how it is and give it permission if it needs it. |
| `Command.scout-storage.Title` | `Scout.Core` | `CommandScoutStorageTitle` | Almacenamiento de Scout | Scout storage |
| `Command.scout-storage.Detail` | `Scout.Core` | `CommandScoutStorageDetail` | Aplicación, índices y modelos. | Application, indexes, and models. |
| `Command.scout-models.Title` | `Scout.Core` | `CommandScoutModelsTitle` | Modelos de Scout | Scout models |
| `Command.scout-models.Detail` | `Scout.Core` | `CommandScoutModelsDetail` | Los que escriben lo que dictas y leen tus archivos. | The ones that write what you dictate and read your files. |
| `Command.scout-voice.Title` | `Scout.Core` | `CommandScoutVoiceTitle` | Voz y dictado de Scout | Scout voice and dictation |
| `Command.scout-voice.Detail` | `Scout.Core` | `CommandScoutVoiceDetail` | «Hey Scout», micrófono e idioma. | “Hey Scout”, microphone, and language. |
| `Command.scout-search-settings.Title` | `Scout.Core` | `CommandScoutSearchTitle` | Ajustes de búsqueda de Scout | Scout search settings |
| `Command.scout-search-settings.Detail` | `Scout.Core` | `CommandScoutSearchDetail` | Qué busca Scout y qué recuerda. | What Scout searches and remembers. |
| `Command.scout-widget-settings.Title` | `Scout.Core` | `CommandScoutWidgetSettingsTitle` | Ajustes de widgets de Scout | Scout widget settings |
| `Command.scout-widget-settings.Detail` | `Scout.Core` | `CommandScoutWidgetSettingsDetail` | Qué aparece en los widgets y tus páginas. | What the widgets show, and your pages. |
| `Command.scout-center.Title` | `Scout.Core` | `CommandScoutCenterTitle` | Centrar ventana de Scout | Center Scout window |
| `Command.scout-center.Detail` | `Scout.Core` | `CommandScoutCenterDetail` | Centrar Scout en el área disponible de la pantalla actual. | Center Scout in the current screen's available area. |
| `Command.scout-resume.Title` | `Scout.Core` | `CommandScoutResumeTitle` | Reanudar indexación local | Resume local indexing |
| `Command.scout-resume.Detail` | `Scout.Core` | `CommandScoutResumeDetail` | Continuar el índice de archivos y sus actualizaciones automáticas. | Continue the file index and its automatic updates. |
| `Command.scout-refresh-apps.Title` | `Scout.Core` | `CommandScoutRefreshAppsTitle` | Actualizar lista de apps | Refresh app list |
| `Command.scout-refresh-apps.Detail` | `Scout.Core` | `CommandScoutRefreshAppsDetail` | Revisar las aplicaciones y sus accesos disponibles. | Check applications and their available shortcuts. |
| `Command.scout-semantic-start.Title` | `Scout.Core` | `CommandScoutSemanticStartTitle` | Indexar por significado | Index by meaning |
| `Command.scout-semantic-start.Detail` | `Scout.Core` | `CommandScoutSemanticStartDetail` | Iniciar o continuar los fragmentos pendientes. | Start or continue pending fragments. |
| `Command.scout-semantic-pause.Title` | `Scout.Core` | `CommandScoutSemanticPauseTitle` | Pausar semántica | Pause semantic indexing |
| `Command.scout-semantic-pause.Detail` | `Scout.Core` | `CommandScoutSemanticPauseDetail` | Conserva el progreso guardado. | Keep saved progress. |
| `Command.scout-semantic-resume.Title` | `Scout.Core` | `CommandScoutSemanticResumeTitle` | Reanudar semántica | Resume semantic indexing |
| `Command.scout-semantic-resume.Detail` | `Scout.Core` | `CommandScoutSemanticResumeDetail` | Continuar la tarea pausada. | Continue the paused task. |
| `Command.scout-semantic-cancel.Title` | `Scout.Core` | `CommandScoutSemanticCancelTitle` | Cancelar tarea semántica | Cancel semantic task |
| `Command.scout-semantic-cancel.Detail` | `Scout.Core` | `CommandScoutSemanticCancelDetail` | Detener el procesamiento conservando los fragmentos guardados. | Stop processing and keep saved fragments. |
| `Command.scout-release-model.Title` | `Scout.Core` | `CommandScoutReleaseModelTitle` | Liberar modelo de memoria | Release model from memory |
| `Command.scout-release-model.Detail` | `Scout.Core` | `CommandScoutReleaseModelDetail` | Descargar el motor cuando no hay tareas ni consultas activas. | Unload the engine when no tasks or queries are active. |
| `Command.scout-mode-maximum.Title` | `Scout.Core` | `CommandScoutModeMaximumTitle` | Activar Máximo rendimiento | Enable Maximum performance |
| `Command.scout-mode-maximum.Detail` | `Scout.Core` | `CommandScoutModeMaximumDetail` | Rampa rápida y máximo rendimiento de lotes e I/O en llama.cpp. | Fast ramp and full batch and I/O throughput in llama.cpp. |
| `Command.scout-mode-balanced.Title` | `Scout.Core` | `CommandScoutModeBalancedTitle` | Activar modo Automático | Enable Automatic mode |
| `Command.scout-mode-balanced.Detail` | `Scout.Core` | `CommandScoutModeBalancedDetail` | Cede al instante ante tu actividad y escala al estar en reposo. | Yields immediately to your activity and scales up when idle. |
| `Command.scout-mode-economy.Title` | `Scout.Core` | `CommandScoutModeEconomyTitle` | Activar modo Ligero | Enable Light mode |
| `Command.scout-mode-economy.Detail` | `Scout.Core` | `CommandScoutModeEconomyDetail` | Menor uso de disco, CPU y lotes pequeños con retiro rápido del motor. | Lower disk, CPU and batch usage with faster engine retirement. |
| `Command.win:visual.Title` | `Scout.Core` | `CommandWinVisualTitle` | Efectos de transparencia y animaciones | Transparency and animation effects |
| `Command.win:taskbar.Title` | `Scout.Core` | `CommandWinTaskbarTitle` | Barra de tareas | Taskbar |
| `Command.win:colors.Title` | `Scout.Core` | `CommandWinColorsTitle` | Colores y modo oscuro | Colors and dark mode |
| `Command.win:background.Title` | `Scout.Core` | `CommandWinBackgroundTitle` | Fondo de escritorio | Desktop background |
| `Command.win:themes.Title` | `Scout.Core` | `CommandWinThemesTitle` | Temas de Windows | Windows themes |
| `Command.win:start.Title` | `Scout.Core` | `CommandWinStartTitle` | Menú Inicio | Start menu |
| `Command.win:lockscreen.Title` | `Scout.Core` | `CommandWinLockscreenTitle` | Pantalla de bloqueo | Lock screen |
| `Command.win:fonts.Title` | `Scout.Core` | `CommandWinFontsTitle` | Fuentes y tipografías | Fonts and typography |
| `Command.win:display.Title` | `Scout.Core` | `CommandWinDisplayTitle` | Pantalla, escala y resolución | Display, scaling, and resolution |
| `Command.win:display-resolution.Title` | `Scout.Core` | `CommandWinDisplayResolutionTitle` | Resolución de pantalla | Display resolution |
| `Command.win:display-scale.Title` | `Scout.Core` | `CommandWinDisplayScaleTitle` | Escala de pantalla | Display scaling |
| `Command.win:display-brightness.Title` | `Scout.Core` | `CommandWinDisplayBrightnessTitle` | Brillo de pantalla | Display brightness |
| `Command.win:sound.Title` | `Scout.Core` | `CommandWinSoundTitle` | Sonido y dispositivos de audio | Sound and audio devices |
| `Command.win:sound-input.Title` | `Scout.Core` | `CommandWinSoundInputTitle` | Dispositivo de entrada de audio | Audio input device |
| `Command.win:sound-output.Title` | `Scout.Core` | `CommandWinSoundOutputTitle` | Dispositivo de salida de audio | Audio output device |
| `Command.win:notifications.Title` | `Scout.Core` | `CommandWinNotificationsTitle` | Notificaciones | Notifications |
| `Command.win:power.Title` | `Scout.Core` | `CommandWinPowerTitle` | Energía y batería | Power and battery |
| `Command.win:energysaver.Title` | `Scout.Core` | `CommandWinEnergySaverTitle` | Ahorro de energía | Energy saver |
| `Command.win:airplane.Title` | `Scout.Core` | `CommandWinAirplaneTitle` | Modo avión | Airplane mode |
| `Command.toggle-wifi.Title` | `Scout.Core` | `CommandToggleWifiTitle` | Activar o desactivar Wi-Fi | Turn Wi-Fi on or off |
| `Command.toggle-bluetooth.Title` | `Scout.Core` | `CommandToggleBluetoothTitle` | Activar o desactivar Bluetooth | Turn Bluetooth on or off |
| `Command.toggle-hotspot.Title` | `Scout.Core` | `CommandToggleHotspotTitle` | Activar o desactivar zona con cobertura inalámbrica | Turn mobile hotspot on or off |
| `Command.toggle-theme.Title` | `Scout.Core` | `CommandToggleThemeTitle` | Cambiar entre tema oscuro y claro | Switch between dark and light theme |
| `Command.toggle.Detail` | `Scout.Core` | `CommandToggleDetail` | Cambia el ajuste sin abrir Configuración. | Changes the setting without opening Settings. |
| `Command.toggle-theme.Detail` | `Scout.Core` | `CommandToggleThemeDetail` | Cambia el modo de Windows y de las apps. | Changes the Windows and app mode. |
| `Command.project-pc.Title` | `Scout.Core` | `CommandProjectPcTitle` | Proyectar: solo pantalla del PC | Project: PC screen only |
| `Command.project-duplicate.Title` | `Scout.Core` | `CommandProjectDuplicateTitle` | Proyectar: duplicar | Project: duplicate |
| `Command.project-extend.Title` | `Scout.Core` | `CommandProjectExtendTitle` | Proyectar: extender | Project: extend |
| `Command.project-second.Title` | `Scout.Core` | `CommandProjectSecondTitle` | Proyectar: solo segunda pantalla | Project: second screen only |
| `Command.project.Detail` | `Scout.Core` | `CommandProjectDetail` | Cambia cómo se usan las pantallas conectadas. | Changes how connected screens are used. |
| `Command.cast.Title` | `Scout.Core` | `CommandCastTitle` | Transmitir a una pantalla inalámbrica | Cast to a wireless display |
| `Command.cast.Detail` | `Scout.Core` | `CommandCastDetail` | Abre el panel Transmitir de Windows. | Opens the Windows Cast panel. |
| `QuickToggle.On` | `Scout.App` | `QuickToggleOn` | Activado | On |
| `QuickToggle.Off` | `Scout.App` | `QuickToggleOff` | Desactivado | Off |
| `QuickToggle.Dark` | `Scout.App` | `QuickToggleDark` | Tema oscuro | Dark theme |
| `QuickToggle.Light` | `Scout.App` | `QuickToggleLight` | Tema claro | Light theme |
| `QuickToggle.Unavailable` | `Scout.App` | `QuickToggleUnavailable` | No disponible en este equipo | Not available on this PC |
| `QuickToggle.Denied` | `Scout.App` | `QuickToggleDenied` | Windows no permitió cambiarlo; se abrió su página | Windows did not allow the change; its page was opened |
| `QuickToggle.Projected` | `Scout.App` | `QuickToggleProjected` | Modo de pantalla aplicado | Display mode applied |
| `Command.win:storage.Title` | `Scout.Core` | `CommandWinStorageTitle` | Almacenamiento | Storage |
| `Command.win:multitasking.Title` | `Scout.Core` | `CommandWinMultitaskingTitle` | Multitarea y ajuste de ventanas | Multitasking and window snapping |
| `Command.win:about.Title` | `Scout.Core` | `CommandWinAboutTitle` | Acerca de este equipo | About this PC |
| `Command.win:network.Title` | `Scout.Core` | `CommandWinNetworkTitle` | Red e Internet | Network and Internet |
| `Command.win:network-advanced.Title` | `Scout.Core` | `CommandWinNetworkAdvancedTitle` | Configuración avanzada de red | Advanced network settings |
| `Command.win:network-properties.Title` | `Scout.Core` | `CommandWinNetworkPropertiesTitle` | Dirección IP y DNS | IP address and DNS |
| `Command.win:network-properties.Detail` | `Scout.Core` | `CommandWinNetworkPropertiesDetail` | Abrir las propiedades de la conexión disponible para consultar su IP y DNS; si hay varias conexiones, puede requerir seleccionarla. | Open the available connection's properties to view its IP address and DNS; with multiple connections, you may need to select one. |
| `Command.win:wifi.Title` | `Scout.Core` | `CommandWinWifiTitle` | Wi-Fi | Wi-Fi |
| `Command.win:wifi-random.Title` | `Scout.Core` | `CommandWinWifiRandomTitle` | Direcciones de hardware aleatorias Wi-Fi | Random Wi-Fi hardware addresses |
| `Command.win:ethernet.Title` | `Scout.Core` | `CommandWinEthernetTitle` | Ethernet | Ethernet |
| `Command.win:vpn.Title` | `Scout.Core` | `CommandWinVpnTitle` | VPN | VPN |
| `Command.win:proxy.Title` | `Scout.Core` | `CommandWinProxyTitle` | Proxy | Proxy |
| `Command.win:hotspot.Title` | `Scout.Core` | `CommandWinHotspotTitle` | Zona con cobertura inalámbrica móvil | Mobile hotspot |
| `Command.win:bluetooth.Title` | `Scout.Core` | `CommandWinBluetoothTitle` | Bluetooth y dispositivos | Bluetooth and devices |
| `Command.win:printers.Title` | `Scout.Core` | `CommandWinPrintersTitle` | Impresoras y escáneres | Printers and scanners |
| `Command.win:mouse.Title` | `Scout.Core` | `CommandWinMouseTitle` | Mouse y puntero | Mouse and pointer |
| `Command.win:touchpad.Title` | `Scout.Core` | `CommandWinTouchpadTitle` | Panel táctil | Touchpad |
| `Command.win:usb.Title` | `Scout.Core` | `CommandWinUsbTitle` | Dispositivos USB | USB devices |
| `Command.win:apps.Title` | `Scout.Core` | `CommandWinAppsTitle` | Aplicaciones instaladas | Installed apps |
| `Command.win:defaultapps.Title` | `Scout.Core` | `CommandWinDefaultappsTitle` | Aplicaciones predeterminadas | Default apps |
| `Command.win:startup.Title` | `Scout.Core` | `CommandWinStartupTitle` | Aplicaciones de inicio | Startup apps |
| `Command.win:accounts.Title` | `Scout.Core` | `CommandWinAccountsTitle` | Tu cuenta | Your account |
| `Command.win:signin.Title` | `Scout.Core` | `CommandWinSigninTitle` | Opciones de inicio de sesión | Sign-in options |
| `Command.win:users.Title` | `Scout.Core` | `CommandWinUsersTitle` | Otros usuarios | Other users |
| `Command.win:date.Title` | `Scout.Core` | `CommandWinDateTitle` | Fecha y hora | Date and time |
| `Command.win:language.Title` | `Scout.Core` | `CommandWinLanguageTitle` | Idioma y región | Language and region |
| `Command.win:microphone.Title` | `Scout.Core` | `CommandWinMicrophoneTitle` | Privacidad del micrófono | Microphone privacy |
| `Command.win:camera.Title` | `Scout.Core` | `CommandWinCameraTitle` | Privacidad de la cámara | Camera privacy |
| `Command.win:location.Title` | `Scout.Core` | `CommandWinLocationTitle` | Ubicación y permisos | Location and permissions |
| `Command.win:security.Title` | `Scout.Core` | `CommandWinSecurityTitle` | Seguridad de Windows | Windows Security |
| `Command.win:update.Title` | `Scout.Core` | `CommandWinUpdateTitle` | Windows Update | Windows Update |
| `Command.win:recovery.Title` | `Scout.Core` | `CommandWinRecoveryTitle` | Recuperación de Windows | Windows recovery |
| `Command.win:textsize.Title` | `Scout.Core` | `CommandWinTextsizeTitle` | Tamaño del texto | Text size |
| `Command.win:magnifier.Title` | `Scout.Core` | `CommandWinMagnifierTitle` | Configuración de la Lupa | Magnifier settings |
| `Command.win:contrast.Title` | `Scout.Core` | `CommandWinContrastTitle` | Temas de contraste | Contrast themes |
| `Command.win:keyboard.Title` | `Scout.Core` | `CommandWinKeyboardTitle` | Teclado y accesibilidad | Keyboard and accessibility |
| `Command.win:captions.Title` | `Scout.Core` | `CommandWinCaptionsTitle` | Subtítulos | Captions |
| `Command.win:gaming.Title` | `Scout.Core` | `CommandWinGamingTitle` | Modo Juego | Game Mode |
| `Command.win:clipboard.Title` | `Scout.Core` | `CommandWinClipboardTitle` | Configuración del portapapeles | Clipboard settings |
| `Settings.LanguageHint.Brief` | `Scout.App` | `SettingsLanguageHintBrief` | Menús y mensajes de Scout. | Scout's menus and messages. |
| `Updates.CheckHint` | `Scout.App` | `UpdatesCheckHint` | Consulta si hay una versión nueva. | See whether a new version is out. |
| `Settings.NtfsHint.Brief` | `Scout.App` | `SettingsNtfsHintBrief` | Cómo está y si le falta algún permiso. | How it is and whether it needs a permission. |
| `Settings.FavoritesHint.Brief` | `Scout.App` | `SettingsFavoritesHintBrief` | Según lo que abres desde Scout. | Based on what you open from Scout. |
| `Settings.LearningHint.Brief` | `Scout.App` | `SettingsLearningHintBrief` | Sólo en este equipo, hasta 90 días. Al desactivarlo se borra. | Only on this PC, for up to 90 days. Turning it off erases it. |
| `Settings.LocalSearchHint.Brief` | `Scout.App` | `SettingsLocalSearchHintBrief` | Borra lo aprendido de tus búsquedas. | Erase what Scout learned from your searches. |
| `Settings.OcrHint.Brief` | `Scout.App` | `SettingsOcrHintBrief` | Reconoce texto en imágenes y PDF escaneados. | Recognizes text in images and scanned PDFs. |
| `Settings.PdfOcrHint.Brief` | `Scout.App` | `SettingsPdfOcrHintBrief` | Lee páginas escaneadas e imágenes dentro de PDF con texto. | Reads scanned pages and images inside PDFs with text. |
| `Settings.MediaHint.Brief` | `Scout.App` | `SettingsMediaHintBrief` | Busca imágenes, páginas PDF, audio y video con el motor nativo. | Finds images, PDF pages, audio and video with the native engine. |
| `Settings.AudioHint.Brief` | `Scout.App` | `SettingsAudioHintBrief` | Busca por lo que se dice. Requiere transcripción local. | Finds spoken words. Requires local transcription. |
| `Settings.EngineHint.Brief` | `Scout.App` | `SettingsEngineHintBrief` | El nativo crea su propio índice; el de FP32 se conserva. | The native engine builds its own index; the FP32 one is kept. |
| `Settings.NativeOnlyHint.Brief` | `Scout.App` | `SettingsNativeOnlyHintBrief` | Esta edición usa llama.cpp; los índices FP32 se conservan. | This edition uses llama.cpp; FP32 indexes are kept. |
| `Settings.EngineInstalled` | `Scout.App` | `SettingsEngineInstalled` | Motor local instalado. | Local engine installed. |
| `Settings.NativeDeviceHint.Brief` | `Scout.App` | `SettingsNativeDeviceHintBrief` | Auto usa la GPU dedicada con corriente y la CPU con batería. | Auto uses the dedicated GPU when plugged in and the CPU on battery. |
| `Settings.RuntimeHint.Brief` | `Scout.App` | `SettingsRuntimeHintBrief` | Déjalo vacío para usar el instalado. | Leave empty to use the installed one. |
| `Settings.ModelHint.Brief` | `Scout.App` | `SettingsModelHintBrief` | Modelo GGUF Q8. Déjalo vacío para usar el instalado. | GGUF Q8 model. Leave empty to use the installed one. |
| `Settings.PathsHint.Brief` | `Scout.App` | `SettingsPathsHintBrief` | Se comprueban al usar el motor. | Checked when the engine runs. |
| `Settings.EnginePathsPending.Brief` | `Scout.App` | `SettingsEnginePathsPendingBrief` | Aún sin comprobar. | Not checked yet. |
| `Settings.EnginePending` | `Scout.App` | `SettingsEnginePending` | Motor pendiente: {0} | Engine pending: {0} |
| `Settings.EngineRuntimeLabel` | `Scout.App` | `SettingsEngineRuntimeLabel` | Ejecutable | Executable |
| `Settings.EngineModelLabel` | `Scout.App` | `SettingsEngineModelLabel` | Modelo | Model |
| `Settings.FP32Hint.Brief` | `Scout.App` | `SettingsFP32HintBrief` | Sólo PyTorch FP32. CUDA fuerza NVIDIA. | PyTorch FP32 only. CUDA forces NVIDIA. |
| `Settings.ScopeHint.Brief` | `Scout.App` | `SettingsScopeHintBrief` | Documentos omite código y datos. | Documents skips code and data. |
| `Settings.ProcessingHint.Brief` | `Scout.App` | `SettingsProcessingHintBrief` | Recursos de CPU, disco y motor en segundo plano. | Background CPU, disk, and engine resources. |
| `About.Summary` | `Scout.App` | `AboutSummary` | Archivos, apps y acciones en un solo buscador para Windows. | Files, apps and actions in one search box for Windows. |
| `About.Version` | `Scout.App` | `AboutVersion` | Versión {0} · sin firma de editor | Version {0} · not publisher-signed |
| `Empty.IndexHint.Brief` | `Scout.App` | `EmptyIndexHintBrief` | Puedes buscar en Internet mientras se prepara. | You can search the web while it gets ready. |
| `Empty.PendingHint.Brief` | `Scout.App` | `EmptyPendingHintBrief` | Aún se está leyendo contenido. Prueba con el nombre o busca en Internet. | Content is still being read. Try the name or search the web. |
| `Storage.LocalScope.Brief` | `Scout.App` | `StorageLocalScopeBrief` | {0:N0} archivos medidos · {1:N0} sólo en la nube · {2:N0} sin tamaño | {0:N0} files measured · {1:N0} cloud-only · {2:N0} without size |
| `Storage.AnalysisScope.Brief` | `Scout.App` | `StorageAnalysisScopeBrief` | {0:N0} archivos clasificados · {1:N0} sin acceso · {2:N0} enlaces omitidos | {0:N0} files classified · {1:N0} inaccessible · {2:N0} links skipped |
| `Storage.MeasuredAt.Brief` | `Scout.App` | `StorageMeasuredAtBrief` | Medido: {0} | Measured: {0} |
| `Command.window-maximize.Title` | `Scout.Core` | `CommandWindowMaximizeTitle` | Maximizar ventana anterior | Maximize previous window |
| `Command.window-maximize.Detail` | `Scout.Core` | `CommandWindowMaximizeDetail` | Maximiza la ventana que usabas antes de abrir Scout. | Maximize the window you used before opening Scout. |
| `Command.window-minimize.Title` | `Scout.Core` | `CommandWindowMinimizeTitle` | Minimizar ventana anterior | Minimize previous window |
| `Command.window-minimize.Detail` | `Scout.Core` | `CommandWindowMinimizeDetail` | Minimiza la ventana que usabas antes de abrir Scout. | Minimize the window you used before opening Scout. |
| `Command.window-restore.Title` | `Scout.Core` | `CommandWindowRestoreTitle` | Restaurar ventana anterior | Restore previous window |
| `Command.window-restore.Detail` | `Scout.Core` | `CommandWindowRestoreDetail` | Restaura el tamaño y posición normales de la ventana anterior. | Restore the previous window to its normal size and position. |
| `Command.window-snap-left.Title` | `Scout.Core` | `CommandWindowSnapLeftTitle` | Acoplar ventana a la izquierda | Snap previous window left |
| `Command.window-snap-left.Detail` | `Scout.Core` | `CommandWindowSnapLeftDetail` | Ajusta la ventana anterior a la mitad izquierda de su pantalla. | Snap the previous window to the left half of its screen. |
| `Command.window-snap-right.Title` | `Scout.Core` | `CommandWindowSnapRightTitle` | Acoplar ventana a la derecha | Snap previous window right |
| `Command.window-snap-right.Detail` | `Scout.Core` | `CommandWindowSnapRightDetail` | Ajusta la ventana anterior a la mitad derecha de su pantalla. | Snap the previous window to the right half of its screen. |
| `Settings.Models` | `Scout.App` | `SettingsModels` | Modelos | Models |
| `Settings.ModelsHint` | `Scout.App` | `SettingsModelsHint` | Modelos locales para transcribir audio y video. | Local models for audio and video transcription. |
| `Models.Title` | `Scout.App` | `ModelsTitle` | Modelos de Scout | Scout models |
| `Models.Intro` | `Scout.App` | `ModelsIntro` | Descarga modelos opcionales para transcribir audio y video. Solo se descargan cuando lo pides. | Download optional models for audio and video transcription. Downloads only start when you request them. |
| `Models.Speech` | `Scout.App` | `ModelsSpeech` | Transcripción de audio y vídeo | Audio and video transcription |
| `Models.Dictation` | `Scout.App` | `ModelsDictation` | Dictado | Dictation |
| `Models.DictationSpanish` | `Scout.App` | `ModelsDictationSpanish` | Escribe en español mientras hablas y sin tarjeta gráfica. Con otro idioma, Scout dicta con el modelo de transcripción. | Writes Spanish as you speak, without a graphics card. In any other language, Scout dictates with the transcription model. |
| `Models.DictationEarlier` | `Scout.App` | `ModelsDictationEarlier` | El que escribía en español antes de TinyASR. Se usa solo mientras no descargues TinyASR; después puedes quitarlo. | The one that wrote Spanish before TinyASR. It is used only until you download TinyASR; after that you can remove it. |
| `Models.DictationCareful` | `Scout.App` | `ModelsDictationCareful` | Repasa la frase completa cuando terminas de hablar y corrige nombres y órdenes. Funciona junto con TinyASR, sin internet, y usa la tarjeta gráfica si hay una. | Hears the whole phrase again when you finish speaking and corrects names and commands. Works together with TinyASR, offline, and uses the graphics card if there is one. |
| `Models.InUse` | `Scout.App` | `ModelsInUse` | En uso: {0} | In use: {0} |
| `Models.Automatic` | `Scout.App` | `ModelsAutomatic` | Automático | Automatic |
| `Models.AutomaticHint` | `Scout.App` | `ModelsAutomaticHint` | Elige el mejor modelo instalado para tu equipo. | Picks the best installed model for your computer. |
| `Models.Bundled` | `Scout.App` | `ModelsBundled` | Incluido con Scout | Included with Scout |
| `Models.Installed` | `Scout.App` | `ModelsInstalled` | Descargado | Downloaded |
| `Models.NotInstalled` | `Scout.App` | `ModelsNotInstalled` | No descargado | Not downloaded |
| `Models.Partial` | `Scout.App` | `ModelsPartial` | Descarga interrumpida: {0} de {1} | Download interrupted: {0} of {1} |
| `Models.Downloading` | `Scout.App` | `ModelsDownloading` | Descargando… {0} de {1} | Downloading… {0} of {1} |
| `Models.Download` | `Scout.App` | `ModelsDownload` | Descargar | Download |
| `Models.Resume` | `Scout.App` | `ModelsResume` | Continuar descarga | Resume download |
| `Models.Cancel` | `Scout.App` | `ModelsCancel` | Cancelar | Cancel |
| `Models.Use` | `Scout.App` | `ModelsUse` | Usar | Use |
| `Models.Remove` | `Scout.App` | `ModelsRemove` | Quitar | Remove |
| `Models.Failed` | `Scout.App` | `ModelsFailed` | No se pudo descargar: {0} | Download failed: {0} |
| `Models.Recommended` | `Scout.App` | `ModelsRecommended` | Recomendado para este equipo | Recommended for this computer |
| `Models.HardwareAny` | `Scout.App` | `ModelsHardwareAny` | Rápido en cualquier equipo; precisión básica. | Fast on any computer; basic accuracy. |
| `Models.HardwareCpu` | `Scout.App` | `ModelsHardwareCpu` | Más preciso; adecuado sin tarjeta gráfica. | More accurate; suited to computers without a graphics card. |
| `Models.HardwareGpu` | `Scout.App` | `ModelsHardwareGpu` | El más preciso; requiere tarjeta gráfica. | Most accurate; requires a graphics card. |
| `Group.FileNames` | `Scout.App` | `GroupFileNames` | Archivos · nombre | Files · name |
| `Group.FilePaths` | `Scout.App` | `GroupFilePaths` | Archivos · ruta | Files · path |
| `Group.ContentMatches` | `Scout.App` | `GroupContentMatches` | Coincidencias de contenido | Content matches |
| `Group.ProgramFiles` | `Scout.App` | `GroupProgramFiles` | Archivos de programas | Program files |
| `Group.Libraries` | `Scout.App` | `GroupLibraries` | Contenido · bibliotecas | Content · libraries |
| `PdfEvidence.Exact` | `Scout.Core` | `PdfEvidenceExact` | Fragmento del resultado localizado en el documento | Result passage located in the document |
| `PdfEvidence.Prefix` | `Scout.Core` | `PdfEvidencePrefix` | Inicio del fragmento localizado en el documento | Start of the passage located in the document |
| `PdfEvidence.Keywords` | `Scout.Core` | `PdfEvidenceKeywords` | Palabras de tu búsqueda | Terms from your search |
| `PdfEvidence.NotFound` | `Scout.Core` | `PdfEvidenceNotFound` | No se encontró el fragmento exacto en la página | Exact passage not found on this page |
| `Media.TimelineSavedDetail` | `Scout.Core` | `MediaTimelineSavedDetail` | Línea temporal guardada: {0:F1}/{1:F1} s · {2} | Saved timeline: {0:F1}/{1:F1} s · {2} |
| `Media.PdfSemanticPagesDetail` | `Scout.Core` | `MediaPdfSemanticPagesDetail` | {0:N0}/{1:N0} páginas procesadas | {0:N0}/{1:N0} pages processed |
| `App.DataDirectoryMissingArg` | `Scout.App` | `AppDataDirectoryMissingArg` | Falta la carpeta para --data-directory. | Missing folder for --data-directory. |
| `App.DataDirectoryTitle` | `Scout.App` | `AppDataDirectoryTitle` | Carpeta de datos de Scout | Scout data folder |
| `App.StartupFailedTitle` | `Scout.App` | `AppStartupFailedTitle` | Scout no pudo iniciar | Scout could not start |
| `Wizard.SearchAbsent` | `Scout.App` | `WizardSearchAbsent` | Windows Search (WSearch) no está instalado. No hay riesgo de indexación duplicada. | Windows Search (WSearch) is not installed. No duplicate indexing detected. |
| `Wizard.SearchActive` | `Scout.App` | `WizardSearchActive` | Windows Search (WSearch) está activo y puede indexar en paralelo con Scout. Puedes desactivarlo opcionalmente (reversible, requiere UAC). | Windows Search (WSearch) is active and may index in parallel with Scout. You can optionally disable it (reversible, requires UAC). |
| `Wizard.SearchTurnOff` | `Scout.App` | `WizardSearchTurnOff` | Desactivar Windows Search (UAC) | Disable Windows Search (UAC) |
| `Wizard.SearchOff` | `Scout.App` | `WizardSearchOff` | Windows Search (WSearch) está desactivado y detenido. Scout indexa sin competir con WSearch. | Windows Search (WSearch) is disabled and stopped. Scout indexes without competing with WSearch. |
| `Wizard.SearchTurnOn` | `Scout.App` | `WizardSearchTurnOn` | Restaurar Windows Search (UAC) | Restore Windows Search (UAC) |
| `Wizard.SearchManual` | `Scout.App` | `WizardSearchManual` | Windows Search (WSearch) está detenido en modo Manual. Sin riesgo automático de indexación duplicada. | Windows Search (WSearch) is stopped and set to Manual. No automatic duplicate indexing risk. |
| `Wizard.VoiceKnown` | `Scout.App` | `WizardVoiceKnown` | Perfil de voz configurado (3 muestras). Puedes reentrenarlo cuando quieras. | Voice profile enrolled (3 samples). You can re-train at any time. |
| `Wizard.VoiceUnknown` | `Scout.App` | `WizardVoiceUnknown` | Sin entrenar todavía. Nunca se guarda audio crudo. | Not trained yet. Raw audio is never stored. |
| `Wizard.ThemeSystem` | `Scout.App` | `WizardThemeSystem` | Sistema (automático) | System (automatic) |
| `Wizard.ThemeLight` | `Scout.App` | `WizardThemeLight` | Claro | Light |
| `Wizard.ThemeDark` | `Scout.App` | `WizardThemeDark` | Oscuro | Dark |
| `Wizard.LanguageAuto` | `Scout.App` | `WizardLanguageAuto` | Detección automática | Automatic detection |
| `Wizard.LanguageSpanish` | `Scout.App` | `WizardLanguageSpanish` | Español (es) | Spanish (es) |
| `Wizard.LanguageEnglish` | `Scout.App` | `WizardLanguageEnglish` | Inglés (en) | English (en) |
| `Wizard.Back` | `Scout.App` | `WizardBack` | Atrás | Back |
| `Wizard.ThemeLabel` | `Scout.App` | `WizardThemeLabel` | Tema visual | Visual theme |
| `Wizard.Glass` | `Scout.App` | `WizardGlass` | Refracción óptica Liquid Glass (opcional) | Liquid Glass optical refraction (optional) |
| `Wizard.GlassNote` | `Scout.App` | `WizardGlassNote` | Activada por defecto. Scout captura localmente el fondo detrás de la ventana para calcular la refracción óptica en tiempo real; ninguna imagen sale de tu equipo. | On by default. Scout locally captures the desktop backdrop behind the window for real-time refraction; no images ever leave your PC. |
| `Wizard.ShortcutNote` | `Scout.App` | `WizardShortcutNote` | Puedes cambiar el atajo en cualquier momento desde Preferencias. | You can customize your shortcut anytime in Preferences. |
| `Wizard.SearchHeader` | `Scout.App` | `WizardSearchHeader` | Coexistencia con Windows Search (WSearch) | Windows Search (WSearch) coexistence |
| `Wizard.VoiceLanguage` | `Scout.App` | `WizardVoiceLanguage` | Idioma de dictado y voz | Voice & dictation language |
| `Wizard.Noise` | `Scout.App` | `WizardNoise` | Supresión de ruido local (fast-dpdfnet) | Local noise suppression (fast-dpdfnet) |
| `Wizard.Wake` | `Scout.App` | `WizardWake` | Activar detección de voz «Hey Scout» | Enable "Hey Scout" wake word |
| `Wizard.WakeProfile` | `Scout.App` | `WizardWakeProfile` | Perfil de voz «Hey Scout» | "Hey Scout" voice profile |
| `Wizard.WakeRecord` | `Scout.App` | `WizardWakeRecord` | Entrenar (3 muestras) | Train (3 samples) |
| `Wizard.Media` | `Scout.App` | `WizardMedia` | Now Playing y controles rápidos | Now Playing & quick sliders |
| `Wizard.MediaNote` | `Scout.App` | `WizardMediaNote` | Controla tu música activa (SMTC), volumen y brillo directamente desde la barra de Scout. | Control active media (SMTC), system volume, and screen brightness directly from Scout. |
| `Wizard.WebWidgets` | `Scout.App` | `WizardWebWidgets` | Widgets web opcionales (opt-in) | Optional Web Widgets (opt-in) |
| `Wizard.WebWidgetsNote` | `Scout.App` | `WizardWebWidgetsNote` | Se descargan automáticamente tras inactividad para mantener Scout ligero. | Automatically unloaded when idle to keep Scout lightweight. |
| `Wizard.Finish` | `Scout.App` | `WizardFinish` | Finalizar | Finish |
| `Wizard.Next` | `Scout.App` | `WizardNext` | Siguiente | Next |
| `Wizard.Skip` | `Scout.App` | `WizardSkip` | Omitir | Skip |
| `Wizard.Step` | `Scout.App` | `WizardStep` | PASO {0} DE {1} | STEP {0} OF {1} |
| `Wizard.TitleWelcome` | `Scout.App` | `WizardTitleWelcome` | Bienvenido a Scout | Welcome to Scout |
| `Wizard.NoteWelcome` | `Scout.App` | `WizardNoteWelcome` | Personaliza apariencia, atajos, voz y widgets en menos de un minuto. | Personalize appearance, shortcuts, voice, and widgets in under a minute. |
| `Wizard.TitleOpen` | `Scout.App` | `WizardTitleOpen` | Activación y sistema | Activation & System |
| `Wizard.NoteOpen` | `Scout.App` | `WizardNoteOpen` | Elige un atajo global cómodo y revisa la coexistencia con Windows Search. | Pick a comfortable global shortcut and review Windows Search coexistence. |
| `Wizard.TitleVoice` | `Scout.App` | `WizardTitleVoice` | Voz y «Hey Scout» | Voice & "Hey Scout" |
| `Wizard.NoteVoice` | `Scout.App` | `WizardNoteVoice` | Configura dictado local, supresión de ruido y activación por voz en 3 muestras. | Configure local dictation, noise suppression, and optional 3-sample wake word. |
| `Wizard.TitleReady` | `Scout.App` | `WizardTitleReady` | Widgets y listo | Widgets & Ready |
| `Wizard.NoteReady` | `Scout.App` | `WizardNoteReady` | Elige widgets web opcionales y empieza a usar Scout. | Choose optional Web Widgets and start searching with Scout. |
| `Voice.Sample.Short` | `Scout.App` | `VoiceSampleShort` | Fue muy corta. Di la frase completa. | It was too short. Say the whole phrase. |
| `Voice.Sample.Quiet` | `Scout.App` | `VoiceSampleQuiet` | Casi no se oyó. Acércate al micrófono o sube su volumen en Windows. | It was barely heard. Move closer to the microphone or raise its volume in Windows. |
| `Voice.Sample.Limit` | `Scout.App` | `VoiceSampleLimit` | Ya no hacen falta más. Guarda tu voz o empieza de nuevo. | No more are needed. Save your voice or start over. |
| `Voice.Sample.Failed` | `Scout.App` | `VoiceSampleFailed` | No salió bien. Grábala otra vez. | That did not work. Record it again. |
| `NowPlaying.System` | `Scout.App` | `NowPlayingSystem` | Audio del equipo | PC audio |
| `Error.Missing` | `Scout.App` | `ErrorMissing` | Ya no está donde estaba. Puede que se haya movido o borrado. | It is no longer where it was. It may have been moved or deleted. |
| `Error.NoPermission` | `Scout.App` | `ErrorNoPermission` | Windows no dio permiso. | Windows did not allow it. |
| `Error.NoApp` | `Scout.App` | `ErrorNoApp` | Ningún programa de este equipo lo abre. | No program on this PC opens it. |
| `Error.Cancelled` | `Scout.App` | `ErrorCancelled` | Se canceló. | It was cancelled. |
| `Error.InUse` | `Scout.App` | `ErrorInUse` | Otro programa lo está usando. Ciérralo y vuelve a intentar. | Another program is using it. Close it and try again. |
| `Error.DiskFull` | `Scout.App` | `ErrorDiskFull` | No queda espacio en el disco. | The disk is full. |
| `Error.NoConnection` | `Scout.App` | `ErrorNoConnection` | No hay conexión. | There is no connection. |
| `Error.TooSlow` | `Scout.App` | `ErrorTooSlow` | Tardó demasiado. Vuelve a intentar. | It took too long. Try again. |
| `Error.Unknown` | `Scout.App` | `ErrorUnknown` | Algo falló. Vuelve a intentar. | Something went wrong. Try again. |
| `App.ExitFailedTitle` | `Scout.App` | `AppExitFailedTitle` | Scout no pudo cerrarse bien | Scout could not close properly |
| `Setup.OpenScoutFailed` | `Scout.Setup` | `SetupOpenScoutFailed` | No se pudo abrir Scout | Scout could not be opened |
| `Setup.OpenSiteFailed` | `Scout.Setup` | `SetupOpenSiteFailed` | No se pudo abrir la página | The page could not be opened |
| `Preview.ImageTooHeavy` | `Scout.App` | `PreviewImageTooHeavy` | La imagen pesa más de 40 MB y no se muestra aquí. | The image is over 40 MB and is not shown here. |
| `Preview.ImageBroken` | `Scout.App` | `PreviewImageBroken` | La imagen está dañada o no se puede leer. | The image is damaged or cannot be read. |
| `Error.SystemKey` | `Scout.App` | `ErrorSystemKey` | Windows no aceptó la tecla. | Windows did not accept the key. |
| `Error.HookRefused` | `Scout.App` | `ErrorHookRefused` | Windows no permitió usar este atajo. Elige otro o abre Scout desde la bandeja. | Windows did not allow this shortcut. Choose another or open Scout from the tray. |
| `Error.NotHtml` | `Scout.App` | `ErrorNotHtml` | Este archivo no es una página web. | This file is not a web page. |
| `Error.Dictation` | `Scout.App` | `ErrorDictation` | No se pudo terminar el dictado. {0} | Dictation could not finish. {0} |
| `Error.Browser` | `Scout.App` | `ErrorBrowser` | No se pudo abrir la página dentro de Scout. {0} | The page could not be opened inside Scout. {0} |
| `Launcher.Compact.Querying` | `Scout.App` | `CompactStatusQuerying` | Consultando | Searching |
| `Launcher.Compact.UpdatingFiles` | `Scout.App` | `CompactStatusUpdatingFiles` | Actualizando archivos | Updating files |
| `Launcher.Compact.SemanticPaused` | `Scout.App` | `CompactStatusSemanticPaused` | Semántica pausada | Semantic paused |
| `Launcher.Compact.SemanticActive` | `Scout.App` | `CompactStatusSemanticActive` | Procesando semántica | Processing semantics |
| `Launcher.Compact.DragHint` | `Scout.App` | `CompactDragHint` | {0} · Arrastra para mover. Escribe estado para ver el progreso. | {0} · Drag to move. Type status to view progress. |
| `Settings.Apply.WindowNotReady` | `Scout.App` | `PreferencesWindowNotReady` | La ventana aún no está lista para aplicar cambios. | The window is not ready to apply changes yet. |
| `Settings.Apply.HotkeyBusy` | `Scout.App` | `PreferencesHotkeyBusy` | La combinación está ocupada. Se conserva el atajo anterior. | That shortcut is already in use. The previous shortcut was kept. |
| `Settings.Apply.Partial` | `Scout.App` | `PreferencesApplyPartial` | Ajustes guardados; reinicia Scout para aplicarlos por completo. {0} | Settings saved; restart Scout to finish applying them. {0} |
| `Settings.Apply.StartupRollbackFailed` | `Scout.App` | `PreferencesStartupRollbackFailed` |  No se pudo restaurar el inicio de Windows: {0} |  Could not restore Windows startup: {0} |
| `Settings.Apply.SaveFailedDetail` | `Scout.App` | `PreferencesSaveFailedWithDetail` | No se guardaron los cambios: {0}{1} | Changes were not saved: {0}{1} |
| `Folders.SavedPresentationPending` | `Scout.App` | `FoldersSavedPresentationPending` | Las carpetas se guardaron; falta actualizar su presentación: {0} | Folders were saved; their display still needs updating: {0} |
| `Folders.SaveFailed` | `Scout.App` | `FoldersSaveFailed` | No se guardaron los cambios de carpetas: {0} | Folder changes were not saved: {0} |
| `Media.AsrEnginesUnavailable` | `Scout.Core` | `MediaAsrEnginesUnavailable` | Motores de transcripción no disponibles: {0} | Transcription engines unavailable: {0} |
| `Media.SessionPerformance` | `Scout.Core` | `NativeMediaSessionPerformance` | Multimedia acumulada en esta sesión: lectores/OCR {0:F0} ms · inferencia {1:F0} ms. La recuperación se mide por consulta; las muestras de recursos corresponden a fronteras de lote. | Media accumulated in this session: decoders/OCR {0:F0} ms · inference {1:F0} ms. Retrieval is measured per query; resource samples are taken at batch boundaries. |
| `Semantic.Summary.Searching` | `Scout.App` | `SemanticSummarySearching` | Buscando por significado · los resultados de texto siguen disponibles | Searching by meaning · text results remain available |
| `Semantic.Summary.Paused` | `Scout.App` | `SemanticSummaryPaused` | Semántica pausada | Semantic indexing paused |
| `Semantic.Summary.Batch` | `Scout.App` | `SemanticSummaryBatch` | Semántica · {0} tareas de archivo del lote | Semantic · {0} batch file tasks |
| `Semantic.Eta.CalculatingUnavailable` | `Scout.App` | `SemanticEtaCalculatingUnavailable` | Calculando / no disponible | Calculating / unavailable |
| `Semantic.Detail.NotStarted` | `Scout.App` | `SemanticDetailNotStarted` | Sin iniciar | Not started |
| `Semantic.Detail.WorkerUnloaded` | `Scout.App` | `SemanticDetailWorkerUnloaded` | Worker descargado | Worker unloaded |
| `Semantic.Detail.NotStartedPid` | `Scout.App` | `SemanticDetailNotStartedPid` | No iniciado | Not started |
| `Semantic.Details.Counters` | `Scout.App` | `SemanticDetailsCounters` | Archivos completos reutilizados al iniciar: {0:N0}<br>Fragmentos guardados recuperables al iniciar: {1:N0}<br>Archivos modificados durante la tarea, pendientes: {2:N0}<br>Documentos largos esperando segunda pasada: {3:N0} (primeros 30 fragmentos guardados, aún no buscables hasta completar)<br>Fragmentos calculados por el modelo: {4:N0}<br>Fragmentos de contenido idéntico reutilizados: {5:N0}<br>Reutilizados de caché global: {6:N0} · duplicados del mismo lote: {7:N0} | Complete files reused at start: {0:N0}<br>Recoverable saved fragments at start: {1:N0}<br>Files modified during task, pending: {2:N0}<br>Long documents waiting for second pass: {3:N0} (first 30 fragments saved, not searchable until complete)<br>Fragments computed by model: {4:N0}<br>Identical content fragments reused: {5:N0}<br>Reused from global cache: {6:N0} · batch duplicates: {7:N0} |
| `Semantic.Details.Pipeline` | `Scout.App` | `SemanticDetailsPipeline` | Cola durable (unidades por documento): {0}<br>Etapa: {1}<br>Perfilado de la pasada (etapas solapadas): espera de lectura {2:F1} s · carga {3:F1} s · embeddings {4:F1} s · SQLite {5:F1} s | Durable queue (units per document): {0}<br>Stage: {1}<br>Pass profiling (overlapping stages): read wait {2:F1} s · load {3:F1} s · embeddings {4:F1} s · SQLite {5:F1} s |
| `Semantic.Details.Timing` | `Scout.App` | `SemanticDetailsTiming` | Último microlote del motor: {0}<br>Tiempo transcurrido: {1}<br>Restante estimado: {2}<br>Velocidad estimada: {3} fragmentos/s<br>Con error en este lote: {4} | Last engine micro-batch: {0}<br>Elapsed time: {1}<br>Estimated remaining: {2}<br>Estimated speed: {3} fragments/s<br>Errors in this batch: {4} |
| `Semantic.Details.Config` | `Scout.App` | `SemanticDetailsConfig` | Última actividad: {0}<br>Modo: {1}<br>Alcance elegido: {2} (se aplica al plan nuevo) | Last activity: {0}<br>Mode: {1}<br>Selected scope: {2} (applies to new plan) |
| `Semantic.Details.Worker` | `Scout.App` | `SemanticDetailsWorker` | Dispositivo: {0}<br>Política de alimentación: {1}<br>Memoria del motor: {2}<br>Última sesión: {3}<br>Motor: {4}<br>Perfil: {5}<br>Modelo: {6}<br>Índice: {7} | Device: {0}<br>Power policy: {1}<br>Engine memory: {2}<br>Last session: {3}<br>Engine: {4}<br>Profile: {5}<br>Model: {6}<br>Index: {7} |
| `Semantic.Details.Process` | `Scout.App` | `SemanticDetailsProcess` | PID del motor de significado: {0} (es un proceso aparte; no es la ventana)<br>RAM del motor de significado: {1}<br>RAM de su proceso principal: {2:F0} MB<br>RAM de la ventana de Scout: {6:F0} MB<br>Python: {3}<br>Último error: {4}<br>Diagnóstico del proceso: {5} | Meaning engine PID: {0} (a separate process; not the window)<br>Meaning engine RAM: {1}<br>Its main process RAM: {2:F0} MB<br>Scout window RAM: {6:F0} MB<br>Python: {3}<br>Last error: {4}<br>Process diagnostics: {5} |
| `Window.Memory.Now` | `Scout.App` | `WindowMemoryNow` | Memoria propia de la ventana, ahora ({4}): {0:F0} MB = datos {1:F0} + reserva de .NET {2:F0} + dibujo, controladores y páginas {3:F0} | Window's own memory, now ({4}): {0:F0} MB = data {1:F0} + .NET reserve {2:F0} + drawing, drivers and pages {3:F0} |
| `Window.Memory.Hidden` | `Scout.App` | `WindowMemoryHidden` | La última vez con Scout oculto ({4}, llevaba {5:F1} min): {0:F0} MB = datos {1:F0} + reserva de .NET {2:F0} + dibujo, controladores y páginas {3:F0} | Last time with Scout hidden ({4}, for {5:F1} min): {0:F0} MB = data {1:F0} + .NET reserve {2:F0} + drawing, drivers and pages {3:F0} |
| `Backdrop.NotRequested` | `Scout.App` | `BackdropNotRequested` | No solicitado | Not requested |
| `Backdrop.AcrylicAccepted` | `Scout.App` | `BackdropAcrylicAccepted` | Acrylic activo · DWM tipo {0} · composición NC {1} · tinte {2}% | Acrylic active · DWM type {0} · NC composition {1} · tint {2}% |
| `Backdrop.SolidSelected` | `Scout.App` | `BackdropSolidSelected` | Fondo sólido seleccionado | Solid background selected |
| `Backdrop.RequiresWin11` | `Scout.App` | `BackdropRequiresWin11` | Requiere Windows 11 22H2 | Requires Windows 11 22H2 |
| `Backdrop.TransparencyDisabled` | `Scout.App` | `BackdropTransparencyDisabled` | Transparencia desactivada en Windows | Transparency effects disabled in Windows |
| `Backdrop.HighContrast` | `Scout.App` | `BackdropHighContrast` | Alto contraste activo | High contrast active |
| `Backdrop.TransparentWindow` | `Scout.App` | `BackdropTransparentWindow` | Fondo sólido · esta ventana no admite transparencia | Solid background · this window does not support transparency |
| `Backdrop.SolidDwm` | `Scout.App` | `BackdropSolidDwm` | Fondo sólido · DWM tipo {0} · composición NC {1} · 0x{2:X8} | Solid background · DWM type {0} · NC composition {1} · 0x{2:X8} |
| `Journal.NativePriorityPrefix` | `Scout.App` | `ChangeJournalNativePrefix` | Prioridad MFT/USN · {0} | MFT/USN priority · {0} |
| `Journal.FallbackPrefix` | `Scout.App` | `ChangeJournalFallbackPrefix` | Reconciliación/fallback · {0} | Reconciliation/fallback · {0} |
| `Journal.NtfsPendingFallback` | `Scout.App` | `ChangeJournalNtfsPendingFallback` | NTFS pendiente; FileSystemWatcher + Win32 activos | NTFS pending; FileSystemWatcher + Win32 active |
| `Journal.PendingValue` | `Scout.App` | `PendingValueLower` | pendiente | pending |
| `Journal.DiscoveryLine` | `Scout.App` | `ChangeJournalDiscoveryLine` | Descubrimiento: {0} | Discovery: {0} |
| `Journal.QueueDescription` | `Scout.App` | `ChangeJournalQueueDescription` | Cola SQLite con generaciones; eventos verificados se confirman por ruta; gaps requieren reconciliación. | Generation-based SQLite queue; verified events confirm per path; gaps trigger reconciliation. |
| `Journal.Uninitialized` | `Scout.App` | `ChangeJournalUninitialized` | Journal no inicializado | Change journal not initialized |
| `Journal.ActiveStatus` | `Scout.App` | `ChangeJournalActiveStatus` | Journal activo; recibos exactos por ruta y barrido completo para gaps | Journal active; exact per-path receipts and full sweep for gaps |
| `Journal.PendingStatus` | `Scout.App` | `ChangeJournalPendingStatus` | Journal pendiente: {0} | Journal pending: {0} |
| `Journal.GenerationStatus` | `Scout.App` | `ChangeJournalGenerationStatus` | Generación {0}; eventos pendientes {1}; gaps {2}: {3} | Generation {0}; pending events {1}; gaps {2}: {3} |
| `Journal.ErrorIncompleteClose` | `Scout.App` | `ChangeJournalIncompleteClose` | Cierre del diario incompleto; se reconciliará al iniciar: {0} | Incomplete journal shutdown; it will reconcile at startup: {0} |
| `Startup.ReportSummary` | `Scout.App` | `StartupReportSummary` | Arranque: evento Loaded {0:F0} ms (no mide el primer píxel) · apps disponibles {1:F0} ms · apertura/migración SQLite {2:F0} ms<br>Índice listo: {3}<br>Error de arranque: {4} | Startup: Loaded event {0:F0} ms (not first pixel) · apps ready {1:F0} ms · SQLite open/migration {2:F0} ms<br>Index ready: {3}<br>Startup error: {4} |
| `Startup.StorageConversionHeader` | `Scout.App` | `StartupStorageConversionHeader` | Conversión única de almacenamiento: | One-time storage conversion: |
| `Startup.StorageConversionInterrupted` | `Scout.App` | `StartupStorageConversionInterrupted` | interrumpida: {0} | interrupted: {0} |
| `Shell.IdentityRefreshed` | `Scout.App` | `ShellIdentityRefreshed` | Ventana, bandeja y propiedades de tarea actualizadas; {0} accesos revisados. Caché anclada: verificar en Windows. | Window, tray and task properties updated; {0} shortcuts checked. Pinned cache: verify in Windows. |
| `Process.TreePartialLimit` | `Scout.App` | `ProcessTreeLimitedPartial` | Árbol limitado a 12 procesos; muestra parcial. | Process tree limited to 12 processes; partial sample. |
| `Telemetry.NoSampleSaved` | `Scout.App` | `TelemetryNoSampleSaved` | Aún sin guardar muestra | No sample saved yet |
| `Telemetry.LocalSaved` | `Scout.App` | `TelemetryLocalSaved` | Agregados locales guardados · sin consultas, rutas ni extractos | Local aggregates saved · no queries, paths or excerpts |
| `Telemetry.LocalSaveFailed` | `Scout.App` | `TelemetryLocalSaveFailed` | No se pudieron guardar los agregados; muestra en memoria disponible | Could not save aggregates; in-memory sample remains available |
| `Telemetry.TimingHeader` | `Scout.App` | `TelemetryTimingHeader` | <br>Desglose de esta sesión por etapa (ventana 512; tiempos reales sin debounce salvo Debounce):<br> | <br>This session's stage breakdown (window 512; execution times excluding debounce except Debounce):<br> |
| `Telemetry.TimingRow` | `Scout.App` | `TelemetryTimingRow` | {0} ({1} muestras · {2} completadas · {3} canceladas): Debounce {4} · Launcher {5} · First {6} · LocalFirst {7} · Complete {8} | {0} ({1} samples · {2} completed · {3} cancelled): Debounce {4} · Launcher {5} · First {6} · LocalFirst {7} · Complete {8} |
| `Telemetry.ScopeAll` | `Scout.App` | `TelemetryScopeAll` | Todas | All |
| `Telemetry.ScopeTyped` | `Scout.App` | `TelemetryScopeTyped` | Escritura rápida | Typed |
| `Telemetry.ScopeInternal` | `Scout.App` | `TelemetryScopeInternal` | Interna | Internal |
| `Telemetry.ScopeBackground` | `Scout.App` | `TelemetryScopeBackground` | Segundo plano | Background |
| `Build.FileIdentityLine` | `Scout.App` | `BuildFileIdentityLine` | Identidad de archivos: {0} · lecturas Rust: {1} | File identity: {0} · Rust reads: {1} |
| `Setup.Installer.Title` | `Scout.Setup` | `SetupInstallerWindowTitle` | Scout — Instalación | Scout — Setup |
| `Setup.Installer.Label` | `Scout.Setup` | `SetupInstallerLabel` | Instalador | Installer |
| `Setup.Installer.WelcomeTitle` | `Scout.Setup` | `SetupWelcomeTitle` | Bienvenido a<br>Scout | Welcome to<br>Scout |
| `Setup.Installer.WelcomeSubtitle` | `Scout.Setup` | `SetupWelcomeSubtitle` | Tu búsqueda, a un instante de distancia. | Your search, just a moment away. |
| `Setup.Installer.Continue` | `Scout.Setup` | `SetupContinue` | Continuar | Continue |
| `Setup.Installer.ConfigTitle` | `Scout.Setup` | `SetupConfigTitle` | Personaliza Scout | Personalize Scout |
| `Setup.Installer.ConfigSubtitle` | `Scout.Setup` | `SetupConfigSubtitle` | Vamos a dejar todo listo para ti. | Let's get everything ready. |
| `Setup.Installer.PathCaption` | `Scout.Setup` | `SetupPathCaption` | Ubicación por usuario | User installation location |
| `Setup.Installer.ChangePath` | `Scout.Setup` | `SetupChangePath` | Cambiar | Change |
| `Setup.Installer.ChooseFolderTitle` | `Scout.Setup` | `SetupChooseFolderTitle` | Elige una carpeta dedicada a Scout dentro de tu perfil de usuario. | Choose a dedicated Scout folder in your user profile. |
| `Setup.Installer.ColorCaption` | `Scout.Setup` | `SetupColorCaption` | Elige tu color | Choose your color |
| `Setup.Installer.ColorHint` | `Scout.Setup` | `SetupColorHint` | Tus demás ajustes se conservan. | Your other settings are preserved. |
| `Setup.Installer.CreateShortcut` | `Scout.Setup` | `SetupCreateShortcut` | Crear acceso directo en el escritorio | Create a desktop shortcut |
| `Setup.Installer.StartWithWindows` | `Scout.Setup` | `SetupStartWithWindows` | Iniciar Scout con Windows | Start Scout with Windows |
| `Setup.Installer.StartWithWindowsTooltip` | `Scout.Setup` | `SetupStartWithWindowsTooltip` | Puedes cambiar esta opción después en Ajustes. | You can change this later in Settings. |
| `Setup.Installer.IndexHint` | `Scout.Setup` | `SetupIndexHint` | Luego eliges tus carpetas en Scout. | You choose your folders later, in Scout. |
| `Setup.Installer.Back` | `Scout.Setup` | `SetupBack` | Atrás | Back |
| `Setup.Installer.Install` | `Scout.Setup` | `SetupInstall` | Instalar | Install |
| `Setup.Installer.ProgressTitle` | `Scout.Setup` | `SetupProgressTitle` | Instalando Scout | Installing Scout |
| `Setup.Installer.UpdatingTitle` | `Scout.Setup` | `SetupUpdatingTitle` | Actualizando Scout | Updating Scout |
| `Setup.Installer.PermissionTitle` | `Scout.Setup` | `SetupPermissionTitle` | Scout instalado;<br>integración pendiente | Scout installed;<br>integration pending |
| `Setup.Installer.PermissionDescription` | `Scout.Setup` | `SetupPermissionDescription` | Scout está instalado, pero falta completar su integración con Windows. | Scout is installed, but Windows integration still needs to be completed. |
| `Setup.Installer.PermissionFact1` | `Scout.Setup` | `SetupPermissionFact1` | • Tu índice y tus preferencias se conservan | • Your index and preferences are preserved |
| `Setup.Installer.PermissionFact2` | `Scout.Setup` | `SetupPermissionFact2` | • Completa la autorización desde Scout cuando estés listo | • Complete authorization from Scout when ready |
| `Setup.Installer.Details` | `Scout.Setup` | `SetupDetails` | Ver detalles | Details |
| `Setup.Installer.MissingTitle` | `Scout.Setup` | `SetupMissingTitle` | Qué falta | What is missing |
| `Setup.Installer.OpenSite` | `Scout.Setup` | `SetupOpenSite` | Abrir sitio | Open site |
| `Setup.Installer.Exit` | `Scout.Setup` | `SetupExit` | Salir | Exit |
| `Setup.Installer.FinishTitle` | `Scout.Setup` | `SetupFinishTitle` | Scout está instalado | Scout is installed |
| `Setup.Installer.OpenScout` | `Scout.Setup` | `SetupOpenScout` | Abrir Scout | Open Scout |
| `Setup.Installer.TryAgain` | `Scout.Setup` | `SetupTryAgain` | Volver a intentar | Try again |
| `Setup.Installer.StageValidating` | `Scout.Setup` | `SetupStageValidating` | Validando el paquete | Validating package |
| `Setup.Installer.StageCopying` | `Scout.Setup` | `SetupStageCopying` | Copiando archivos | Copying files |
| `Setup.Installer.StageVerifying` | `Scout.Setup` | `SetupStageVerifying` | Verificando archivos | Verifying files |
| `Setup.Installer.StageCommitting` | `Scout.Setup` | `SetupStageCommitting` | Finalizando instalación | Finalizing installation |
| `Setup.Installer.StageRollingBack` | `Scout.Setup` | `SetupStageRollingBack` | Restaurando la instalación anterior | Restoring previous installation |
| `Setup.Installer.StageRecovering` | `Scout.Setup` | `SetupStageRecovering` | Recuperando una operación interrumpida | Recovering interrupted operation |
| `Setup.Installer.StageVerified` | `Scout.Setup` | `SetupStageVerified` | Archivos verificados | Files verified |
| `Setup.Installer.StageConfiguringWindows` | `Scout.Setup` | `SetupStageConfiguringWindows` | Configurando integración con Windows | Configuring Windows integration |
| `Setup.Installer.StagePreparingIntegration` | `Scout.Setup` | `SetupStagePreparingIntegration` | Preparando la integración de Scout | Preparing Scout integration |
| `Setup.Installer.StageCancelling` | `Scout.Setup` | `SetupStageCancelling` | Cancelando instalación… | Cancelling installation… |
| `Setup.Installer.StageWaitingFinish` | `Scout.Setup` | `SetupStageWaitingFinish` | Esperando que termine la operación en curso | Waiting for the active operation to finish |
| `Setup.Installer.FilesProgress` | `Scout.Setup` | `SetupFilesProgress` | {0}/{1} archivos · {2} / {3} | {0}/{1} files · {2} / {3} |
| `Setup.Installer.MissingManifest` | `Scout.Setup` | `SetupMissingManifest` | Falta el manifiesto del paquete de instalación. | The installer package manifest is missing. |
| `Setup.Installer.UninstallRegPending` | `Scout.Setup` | `SetupUninstallRegPending` | Desinstalación en Windows pendiente:  | Windows uninstall registration pending:  |
| `Setup.Installer.CleanupBackupPending` | `Scout.Setup` | `SetupCleanupBackupPending` | Instalación lista; quedó un respaldo temporal por limpiar. | Installation ready; a temporary backup remains to be removed. |
| `Setup.Installer.AdditionalConfigPending` | `Scout.Setup` | `SetupAdditionalConfigPending` | La configuración adicional sigue pendiente. | Additional configuration remains pending. |
| `Setup.Installer.WindowsIntegrationPending` | `Scout.Setup` | `SetupWindowsIntegrationPending` | Integración de Windows pendiente:  | Windows integration pending:  |
| `Setup.Installer.KeyboardPrefix` | `Scout.Setup` | `SetupKeyboardPrefix` | Teclado:  | Keyboard:  |
| `Setup.Installer.CanceledTitle` | `Scout.Setup` | `SetupCanceledTitle` | Instalación cancelada | Installation canceled |
| `Setup.Installer.CanceledDescription` | `Scout.Setup` | `SetupCanceledDescription` | Instalación detenida. No se realizaron cambios. | Installation stopped. No changes were made. |
| `Setup.Installer.InstallFailedTitle` | `Scout.Setup` | `SetupInstallFailedTitle` | No se completó la instalación | Installation did not complete |
| `Setup.Installer.FailedDataPreserved` | `Scout.Setup` | `SetupFailedDataPreserved` | Tus índices, modelos y preferencias no se tocaron. | Your indexes, models, and preferences were not touched. |
| `Setup.Installer.FinishPreservedLead` | `Scout.Setup` | `SetupFinishPreservedLead` | Scout está listo. Tus índices y modelos se conservan. | Scout is ready. Your indexes and models are preserved. |
| `Setup.Installer.WindowsTextScale` | `Scout.Setup` | `SetupWindowsTextScale` | Texto de Windows: {0}% | Windows text size: {0}% |
| `Setup.Uninstaller.Title` | `Scout.Setup` | `SetupUninstallerWindowTitle` | Scout — Desinstalar | Scout — Uninstall |
| `Setup.Uninstaller.Label` | `Scout.Setup` | `SetupUninstallerLabel` | Desinstalador | Uninstaller |
| `Setup.Uninstaller.Headline` | `Scout.Setup` | `SetupUninstallerHeadline` | ¿Qué quieres hacer? | What would you like to do? |
| `Setup.Uninstaller.RepairTitle` | `Scout.Setup` | `SetupRepairTitle` | Reparar Scout | Repair Scout |
| `Setup.Uninstaller.RepairDetail` | `Scout.Setup` | `SetupRepairDetail` | Comprueba los archivos y vuelve a registrar Scout en Windows. | Checks the files and registers Scout with Windows again. |
| `Setup.Uninstaller.UninstallTitle` | `Scout.Setup` | `SetupUninstallTitle` | Desinstalar | Uninstall |
| `Setup.Uninstaller.UninstallDetail` | `Scout.Setup` | `SetupUninstallDetail` | Quita la app. Tus índices, modelos y preferencias se conservan. | Removes the app. Your indexes, models and preferences are kept. |
| `Setup.Uninstaller.EraseTitle` | `Scout.Setup` | `SetupEraseTitle` | Desinstalar y borrar mis datos | Uninstall and erase my data |
| `Setup.Uninstaller.EraseDetail` | `Scout.Setup` | `SetupEraseDetail` | También borra índices, modelos y preferencias de Scout. Tus documentos no se tocan. | Also erases Scout's indexes, models and preferences. Your documents are not touched. |
| `Setup.Uninstaller.EraseDetailWithSize` | `Scout.Setup` | `SetupEraseDetailWithSize` | También borra índices, modelos y preferencias de Scout ({0}). Tus documentos no se tocan. | Also erases Scout's indexes, models and preferences ({0}). Your documents are not touched. |
| `Setup.Uninstaller.EraseConfirm` | `Scout.Setup` | `SetupEraseConfirm` | Entiendo que esto no se puede deshacer. | I understand this cannot be undone. |
| `Setup.Uninstaller.RepairButton` | `Scout.Setup` | `SetupRepairButton` | Reparar | Repair |
| `Setup.Uninstaller.EraseButton` | `Scout.Setup` | `SetupEraseButton` | Desinstalar y borrar | Uninstall and erase |
| `Setup.Uninstaller.RepairingHeadline` | `Scout.Setup` | `SetupRepairingHeadline` | Reparando Scout | Repairing Scout |
| `Setup.Uninstaller.UninstallingHeadline` | `Scout.Setup` | `SetupUninstallingHeadline` | Desinstalando Scout | Uninstalling Scout |
| `Setup.Uninstaller.Preparing` | `Scout.Setup` | `SetupUninstallerPreparing` | Preparando… | Preparing… |
| `Setup.Uninstaller.RepairFinished` | `Scout.Setup` | `SetupRepairFinished` | Reparación terminada | Repair finished |
| `Setup.Uninstaller.RepairDamaged` | `Scout.Setup` | `SetupRepairDamaged` | Hay archivos dañados | Some files are damaged |
| `Setup.Uninstaller.UninstalledFinished` | `Scout.Setup` | `SetupUninstalledFinished` | Scout se desinstaló | Scout was uninstalled |
| `Setup.Uninstaller.RepairFailed` | `Scout.Setup` | `SetupRepairFailed` | No se completó la reparación | Repair did not complete |
| `Setup.Uninstaller.UninstallFailed` | `Scout.Setup` | `SetupUninstallFailed` | No se completó la desinstalación | Uninstall did not complete |
| `Setup.Uninstaller.NothingUnverifiedDeleted` | `Scout.Setup` | `SetupNothingUnverifiedDeleted` | No se borraron archivos ajenos a Scout. | No files outside Scout were deleted. |
| `Setup.Uninstaller.CheckingFiles` | `Scout.Setup` | `SetupCheckingFiles` | Comprobando archivos | Checking files |
| `Setup.Uninstaller.RegisteringWindows` | `Scout.Setup` | `SetupRegisteringWindows` | Registrando Scout en Windows | Registering Scout with Windows |
| `Setup.Uninstaller.WindowsRegistrationPending` | `Scout.Setup` | `SetupWindowsRegistrationPending` | Registro en Windows pendiente:  | Windows registration pending:  |
| `Setup.Uninstaller.PreparingKeyboard` | `Scout.Setup` | `SetupPreparingKeyboard` | Preparando el teclado | Preparing the keyboard |
| `Setup.Uninstaller.KeyboardNeedsAuth` | `Scout.Setup` | `SetupKeyboardNeedsAuth` | Integración de teclado pendiente de permiso. | Keyboard integration is awaiting permission. |
| `Setup.Uninstaller.FilesComplete` | `Scout.Setup` | `SetupFilesComplete` | Los archivos de Scout están completos. | Scout's files are complete. |
| `Setup.Uninstaller.FilesDamaged` | `Scout.Setup` | `SetupFilesDamaged` | {0} archivos están dañados o faltan. Ejecuta el instalador de Scout para restaurarlos. | {0} files are damaged or missing. Run the Scout installer to restore them. |
| `Setup.Uninstaller.ClosingScout` | `Scout.Setup` | `SetupClosingScout` | Cerrando Scout | Closing Scout |
| `Setup.Uninstaller.RemovingScout` | `Scout.Setup` | `SetupRemovingScout` | Retirando Scout | Removing Scout |
| `Setup.Uninstaller.ErasingData` | `Scout.Setup` | `SetupErasingData` | Borrando tus datos de Scout | Erasing your Scout data |
| `Setup.Uninstaller.ErasedDone` | `Scout.Setup` | `SetupErasedDone` | Scout se desinstaló y sus datos se borraron. | Scout was uninstalled and its data was erased. |
| `Setup.Uninstaller.ErasedPartial` | `Scout.Setup` | `SetupErasedPartial` | Scout se desinstaló. {0} elementos de datos estaban en uso y quedaron en {1}. | Scout was uninstalled. {0} data items were in use and remain in {1}. |
| `Setup.Uninstaller.DataKept` | `Scout.Setup` | `SetupDataKept` | Tus índices, modelos y preferencias se conservaron. | Your indexes, models and preferences were kept. |
| `Setup.Uninstaller.KeyboardRemovalPending` | `Scout.Setup` | `SetupKeyboardRemovalPending` | No se quitó el auxiliar de teclado porque faltó permiso. | Keyboard helper removal was skipped without permission. |
| `Setup.Uninstaller.NtfsRemovalPending` | `Scout.Setup` | `SetupNtfsRemovalPending` | No se quitó el servicio NTFS porque requiere permiso de administrador. | NTFS service removal requires administrator permission. |
| `Setup.Uninstaller.RecoveryRetained` | `Scout.Setup` | `SetupRecoveryRetained` | Copia temporal de recuperación conservada (limpieza pendiente):<br> | Temporary recovery copy retained (cleanup pending):<br> |
| `Setup.Uninstaller.FatalMessage` | `Scout.Setup` | `SetupUninstallerFatalMessage` | No se completó la desinstalación. Se conservaron los archivos restantes.<br><br> | Uninstall did not complete. Remaining files were preserved.<br><br> |
| `Setup.Integration.StartupPending` | `Scout.Setup` | `SetupStartupPending` | Inicio automático pendiente:  | Startup pending:  |
| `Setup.Integration.ShortcutPending` | `Scout.Setup` | `SetupShortcutPending` | Acceso directo pendiente:  | Shortcut pending:  |
| `Setup.Integration.ExitScoutFirst` | `Scout.Setup` | `SetupExitScoutFirst` | Cierra Scout desde la bandeja del sistema antes de continuar. | Exit Scout from the system tray before continuing. |
| `Setup.Integration.ChooseDedicatedFolder` | `Scout.Setup` | `SetupChooseDedicatedFolder` | Elige una carpeta local para Scout dentro de tu usuario. | Choose a local folder for Scout inside your user profile. |
| `Setup.Integration.SeparateDataFolder` | `Scout.Setup` | `SetupSeparateDataFolder` | La aplicación debe instalarse separada de la carpeta de datos de Scout. | Install the application separately from Scout's data folder. |
| `Setup.Integration.ShortcutCreatorUnavailable` | `Scout.Setup` | `SetupShortcutCreatorUnavailable` | Windows no ofrece el creador de accesos directos. | The Windows shortcut creator is unavailable. |
| `Setup.Integration.NoFreeShortcutName` | `Scout.Setup` | `SetupNoFreeShortcutName` | No hay un nombre libre para el acceso directo. | No unused shortcut name is available. |
| `Setup.Integration.MissingNtfsComponent` | `Scout.Setup` | `SetupMissingNtfsComponent` | Falta el componente NTFS en este paquete. Usa un instalador completo para repararlo. | This package is missing the NTFS component. Use a full installer to repair it. |
| `Setup.Integration.CannotPrepareNtfs` | `Scout.Setup` | `SetupCannotPrepareNtfs` | No se pudo preparar el núcleo NTFS. | The NTFS component could not be prepared. |
| `Setup.Integration.NtfsPrepPendingCode` | `Scout.Setup` | `SetupNtfsPrepPendingCode` | Preparación NTFS pendiente ({0}). | NTFS preparation pending ({0}). |
| `Setup.Integration.MissingDotnetRuntime` | `Scout.Setup` | `SetupMissingDotnetRuntime` | Scout lo necesita para abrir. | Scout needs it to open. |
| `Setup.Integration.RuntimeCheckFailed` | `Scout.Setup` | `SetupRuntimeCheckFailed` | No se pudo comprobar el runtime de Scout: {0} | Scout runtime could not be checked: {0} |
| `Setup.Integration.MissingWebView2` | `Scout.Setup` | `SetupMissingWebView2` | El navegador integrado puede requerir preparación. | The built-in browser may need preparation. |
| `Setup.Integration.NoLinkedSettingsOrShortcuts` | `Scout.Setup` | `SetupNoLinkedSettingsOrShortcuts` | No se escriben preferencias o accesos directos a través de enlaces. | Preferences and shortcuts cannot be written through links. |
| `Setup.Integration.StartupErrorTitle` | `Scout.Setup` | `SetupStartupErrorTitle` | Scout Setup no pudo iniciar | Scout Setup could not start |
| `Setup.Integration.StartupErrorPrefix` | `Scout.Setup` | `SetupStartupErrorPrefix` | No se pudo iniciar Scout Setup.<br><br> | Could not start Scout Setup.<br><br> |
| `Setup.Integration.CleanupPendingTitle` | `Scout.Setup` | `SetupCleanupPendingTitle` | Scout — Limpieza pendiente | Scout — Cleanup pending |
| `Setup.Integration.CleanupFontsFailed` | `Scout.Setup` | `SetupCleanupFontsFailed` | No se pudo quitar la carpeta temporal de fuentes.<br> | Could not remove the temporary fonts folder.<br> |
| `Setup.Integration.KeyboardComponentMissing` | `Scout.Setup` | `SetupKeyboardComponentMissing` | Falta el componente de teclado en este paquete. Repara con un instalador completo. | This package is missing the keyboard component. Repair with a full installer. |
| `Setup.Integration.KeyboardPendingCode` | `Scout.Setup` | `SetupKeyboardPendingCode` | Integración de teclado pendiente ({0}). | Keyboard integration pending ({0}). |
| `Setup.Common.Minimize` | `Scout.Setup` | `SetupMinimize` | Minimizar | Minimize |
| `Setup.Common.Close` | `Scout.Setup` | `SetupClose` | Cerrar | Close |
| `Setup.Common.ChangeLanguage` | `Scout.Setup` | `SetupChangeLanguage` | Cambiar idioma | Change language |
| `Setup.Color.Violet` | `Scout.Setup` | `SetupColorViolet` | Violeta | Violet |
| `Setup.Color.Cyan` | `Scout.Setup` | `SetupColorCyan` | Cian | Cyan |
| `Setup.Color.Coral` | `Scout.Setup` | `SetupColorCoral` | Coral | Coral |
| `Setup.Color.Amber` | `Scout.Setup` | `SetupColorAmber` | Ámbar | Amber |
| `KeyBridge.TaskDescription` | `Scout.KeyBridge` | `KeyBridgeTaskDescription` | Auxiliar de Scout para detectar el atajo en ventanas de administrador. | Scout helper for detecting the shortcut in elevated windows. |
| `KeyBridge.UacRequired` | `Scout.KeyBridge` | `KeyBridgeUacRequired` | Se requiere permiso de administrador para preparar el auxiliar del atajo. | Administrator permission is required to set up the shortcut helper. |
| `Health.Ok` | `Scout.App` | `HealthOk` | Todo funciona y está al día. | Everything works and is up to date. |
| `Health.Working` | `Scout.App` | `HealthWorking` | Todo funciona; Scout sigue indexando en segundo plano. | Everything works; Scout keeps indexing in the background. |
| `Health.Attention` | `Scout.App` | `HealthAttention` | Hay algo que conviene revisar. | Something is worth a look. |
| `Health.Files` | `Scout.App` | `HealthFiles` | Archivos | Files |
| `Health.FilesPreparing` | `Scout.App` | `HealthFilesPreparing` | Preparando el catálogo de tus carpetas. | Preparing the catalog of your folders. |
| `Health.FilesReading` | `Scout.App` | `HealthFilesReading` | {0} archivos; leyendo el contenido de {1}. | {0} files; reading the content of {1}. |
| `Health.FilesReady` | `Scout.App` | `HealthFilesReady` | {0} archivos buscables por nombre y contenido. | {0} files searchable by name and content. |
| `Health.Meaning` | `Scout.App` | `HealthMeaning` | Búsqueda por significado | Search by meaning |
| `Health.MeaningOff` | `Scout.App` | `HealthMeaningOff` | Desactivada en Preferencias. | Turned off in Preferences. |
| `Health.MeaningFailed` | `Scout.App` | `HealthMeaningFailed` | La última tarea terminó con un error; Scout la reintentará sola. | The last task ended with an error; Scout will retry it on its own. |
| `Health.MeaningPending` | `Scout.App` | `HealthMeaningPending` | {0} elementos por procesar. | {0} items to process. |
| `Health.MeaningReady` | `Scout.App` | `HealthMeaningReady` | Todo procesado. | Everything processed. |
| `Health.MeaningAllReady` | `Scout.App` | `HealthMeaningAllReady` | Todo procesado, también los nombres de los archivos. | Everything processed, file names included. |
| `Health.MeaningNames` | `Scout.App` | `HealthMeaningNames` | El texto ya está completo. Faltan {0} nombres de archivos; Scout los aprende cuando no lo usas. | The text is complete. {0} file names are left; Scout learns them while you are not using it. |
| `Health.Pace` | `Scout.App` | `HealthPace` | Ritmo: {0} en la última hora (unas {1} restantes a este ritmo). | Pace: {0} in the last hour (about {1} left at this pace). |
| `Health.PaceStarting` | `Scout.App` | `HealthPaceStarting` | Empezando. | Starting. |
| `Health.PaceWaiting` | `Scout.App` | `HealthPaceWaiting` | Sin avance en la última hora. | No progress in the last hour. |
| `Health.Engine` | `Scout.App` | `HealthEngine` | Motor | Engine |
| `Health.EngineIdle` | `Scout.App` | `HealthEngineIdle` | En reposo; se inicia cuando hay trabajo. | Idle; it starts when there is work. |
| `Health.EngineGpu` | `Scout.App` | `HealthEngineGpu` | Funcionando en la tarjeta gráfica ({0}). | Running on the graphics card ({0}). |
| `Health.EngineCpu` | `Scout.App` | `HealthEngineCpu` | Funcionando en el procesador ({0}). | Running on the processor ({0}). |
| `Health.EngineBatterySuffix` | `Scout.App` | `HealthEngineBatterySuffix` | en batería | on battery |
| `Health.Speech` | `Scout.App` | `HealthSpeech` | Transcripción de audio y vídeo | Audio and video transcription |
| `Health.SpeechGpu` | `Scout.App` | `HealthSpeechGpu` | {0}, en la tarjeta gráfica. | {0}, on the graphics card. |
| `Health.SpeechCpu` | `Scout.App` | `HealthSpeechCpu` | {0}, en el procesador. | {0}, on the processor. |
| `Health.SpeechBetter` | `Scout.App` | `HealthSpeechBetter` | Usando {0}. {1} transcribe mucho mejor en este equipo ({2} MB). | Using {0}. {1} transcribes much better on this computer ({2} MB). |
| `Health.SpeechDownloading` | `Scout.App` | `HealthSpeechDownloading` | Descargando {0}… {1} % | Downloading {0}… {1}% |
| `Health.SpeechDownload` | `Scout.App` | `HealthSpeechDownload` | Descargar y usar | Download and use |
| `Health.Problems` | `Scout.App` | `HealthProblems` | Errores recientes | Recent errors |
| `Health.Failures` | `Scout.App` | `HealthFailures` | {0} en la última hora ({1}); Scout los reintenta solo. | {0} in the last hour ({1}); Scout retries them on its own. |
| `Health.Responsiveness` | `Scout.App` | `HealthResponsiveness` | Respuesta de la ventana | Window responsiveness |
| `Health.Stalls` | `Scout.App` | `HealthStalls` | Se bloqueó {0} vez/veces en la última hora; la más larga, {1} s a las {2}. | It froze {0} time(s) in the last hour; the longest, {1} s at {2}. |
| `Health.NoStalls` | `Scout.App` | `HealthNoStalls` | Sin bloqueos en la última hora. | No freezes in the last hour. |
| `StatusTile.RetainedCount` | `Scout.App` | `StatusTileRetainedCount` | {0:N0} retenidos | {0:N0} retained |
| `StatusTile.BlockedCount` | `Scout.App` | `StatusTileBlockedCount` | {0:N0} bloqueados | {0:N0} blocked |
| `StatusTile.InaccessibleCount` | `Scout.App` | `StatusTileInaccessibleCount` | {0:N0} omitidos / sin acceso | {0:N0} skipped / inaccessible |
| `Diagnostics.EventsHeading` | `Scout.App` | `DiagnosticsEventsHeading` | <br>Eventos de diagnóstico: | <br>Diagnostic events: |
| `Preview.PillSemantic` | `Scout.App` | `PillReasonSemantic` | Por significado | By meaning |
| `Preview.PillText` | `Scout.App` | `PillReasonExactText` | Texto coincidente | Text match |
| `Preview.PillName` | `Scout.App` | `PillReasonName` | Por nombre | Filename match |
| `Preview.PillCodeLine` | `Scout.App` | `PillReasonCodeLine` | Código · línea {0} | Code · line {0} |
| `Preview.PillCode` | `Scout.App` | `PillReasonCode` | Código | Code |
| `Preview.PillPdfPage` | `Scout.App` | `PillReasonPdfPage` | PDF · pág. {0} | PDF · p. {0} |
| `Preview.PillImageOcr` | `Scout.App` | `PillReasonImageOcr` | Texto en imagen | Text in image |
| `Preview.PillImageVisual` | `Scout.App` | `PillReasonImageVisual` | Imagen visual | Visual image |
| `Preview.PillAudioMoment` | `Scout.App` | `PillReasonAudioMoment` | Audio en {0} | Audio at {0} |
| `Preview.PillVideoMoment` | `Scout.App` | `PillReasonVideoMoment` | Video en {0} | Video at {0} |
| `Preview.PillVideoFrame` | `Scout.App` | `PillReasonVideoFrame` | Fotograma · {0} | Frame · {0} |
| `Preview.ThumbnailMatchedPage` | `Scout.App` | `ThumbnailMatchedPage` | Vista previa · pág. {0} | Preview · page {0} |
| `Preview.ThumbnailVideoFrame` | `Scout.App` | `ThumbnailVideoFrame` | Fotograma · {0} | Frame · {0} |
| `Preview.EnterButton` | `Scout.App` | `PreviewEnterButton` | Vista previa · ↵ | Preview · ↵ |
| `Preview.OpenDefaultAppHint` | `Scout.App` | `OpenWithDefaultApp` | Abrir en aplicación predeterminada | Open in default app |
| `Preview.JumpToMatch` | `Scout.App` | `PreviewJumpToMatch` | Ir a coincidencia | Jump to match |
| `Preview.MatchCount` | `Scout.App` | `PreviewMatchCount` | {0} coincidencias | {0} matches |
| `Preview.OneMatch` | `Scout.App` | `PreviewOneMatch` | 1 coincidencia | 1 match |
| `Preview.FoundAt` | `Scout.App` | `PreviewFoundAt` | Aparece en {0} | Found at {0} |
| `Preview.FoundByName` | `Scout.App` | `PreviewFoundByName` | Coincide por el nombre | Matches by name |
| `Preview.CodeLine` | `Scout.App` | `PreviewCodeLine` | Línea {0} | Line {0} |
| `Preview.MatchedMoments` | `Scout.App` | `PreviewMatchedMoments` | Momentos coincidentes: | Matched moments: |
| `Preview.EmptyDocument` | `Scout.App` | `PreviewEmptyDocument` | El documento no contiene texto legible. | The document contains no readable text. |
| `Models.Semantic` | `Scout.App` | `ModelsSemantic` | Búsqueda semántica (modelos GGUF) | Semantic search (GGUF models) |
| `Models.SemanticIntro` | `Scout.App` | `ModelsSemanticIntro` | Elige el modelo de embeddings para buscar por significado. El modelo incluido es EmbeddingGemma 2 (Q8_0, 256D) y cada modelo conserva su propio índice vectorial. | Choose the embedding model for meaning search. The bundled model is EmbeddingGemma 2 (Q8_0, 256D), and each model keeps its own vector index. |
| `Models.SemanticInUse` | `Scout.App` | `ModelsSemanticInUse` | Modelo semántico activo: {0} | Active semantic model: {0} |
| `Models.SemanticProfile` | `Scout.App` | `ModelsSemanticProfile` | Perfil e índice: {0} | Profile and index: {0} |
| `Models.SemanticProfilePending` | `Scout.App` | `ModelsSemanticProfilePending` | Índice 256D · pendiente de verificación en la próxima pasada | 256D index · pending verification on next pass |
| `Models.UseBundled` | `Scout.App` | `ModelsUseBundled` | Usar modelo incluido | Use bundled model |
| `Models.ChooseLocalGguf` | `Scout.App` | `ModelsChooseLocalGguf` | Elegir archivo GGUF local… | Choose local GGUF file… |
| `Models.LocalGgufFilter` | `Scout.App` | `ModelsLocalGgufFilter` | Modelos GGUF (*.gguf)\|*.gguf | GGUF models (*.gguf)\|*.gguf |
| `Models.LocalGgufValidating` | `Scout.App` | `ModelsLocalGgufValidating` | Validando cabecera GGUF y huella SHA-256… | Validating GGUF header and SHA-256 fingerprint… |
| `Models.LocalGgufTitle` | `Scout.App` | `ModelsLocalGgufTitle` | Modelo GGUF local seleccionado | Selected local GGUF model |
| `Models.LocalGgufDetails` | `Scout.App` | `ModelsLocalGgufDetails` | {0} · arquitectura {1} · {2}D → 256D · {3} · SHA-256 {4} | {0} · {1} architecture · {2}D → 256D · {3} · SHA-256 {4} |
| `Models.LocalGgufInvalid` | `Scout.App` | `ModelsLocalGgufInvalid` | El archivo GGUF no es válido: {0} | The GGUF file is not valid: {0} |
| `Models.LocalGgufMissing` | `Scout.App` | `ModelsLocalGgufMissing` | El archivo GGUF configurado ya no existe en disco: {0} | The configured GGUF file no longer exists on disk: {0} |
| `Models.SemanticSpecMultimodal` | `Scout.App` | `ModelsSemanticSpecMultimodal` | {0}D → 256D · {1} · texto, imagen y audio (proyector multimodal) | {0}D → 256D · {1} · text, image, and audio (multimodal projector) |
| `Models.SemanticSpecTextOnly` | `Scout.App` | `ModelsSemanticSpecTextOnly` | {0}D → 256D · {1} · solo texto y código (mantiene búsqueda léxica y voz) | {0}D → 256D · {1} · text and code only (keeps lexical search and speech) |
| `Models.ActiveNow` | `Scout.App` | `ModelsActiveNow` | Activo | Active |
| `Models.SemanticApplied` | `Scout.App` | `ModelsSemanticApplied` | Modelo semántico actualizado. Se usará en la próxima búsqueda o pasada de indexación. | Semantic model updated. It will be used on the next search or indexing pass. |
| `Models.SemanticAppliedBusy` | `Scout.App` | `ModelsSemanticAppliedBusy` | Modelo semántico guardado. Se aplicará al terminar la tarea actual. | Semantic model saved. It will apply when the current task finishes. |
| `Models.ReprocessTitle` | `Scout.App` | `ModelsReprocessTitle` | Reprocesar índice semántico | Reprocess semantic index |
| `Models.ReprocessHint` | `Scout.App` | `ModelsReprocessHint` | Borra los vectores semánticos aprendidos y la cola semántica para recalcularlos desde cero con el modelo activo. Conserva tus archivos, el catálogo de nombres/contenido, preferencias y modelos descargados. | Deletes learned semantic vectors and the semantic queue to recompute them from scratch with the active model. Keeps your files, name/content catalog, preferences, and downloaded models. |
| `Models.ReprocessButton` | `Scout.App` | `ModelsReprocessButton` | Reprocesar índice semántico (borrar vectores aprendidos) | Reprocess semantic index (delete learned vectors) |
| `Models.ReprocessConfirm` | `Scout.App` | `ModelsReprocessConfirm` | ¿Borrar todos los vectores semánticos aprendidos y volver a calcular el índice desde cero?<br><br>No se borrarán tus archivos originales, el catálogo de nombres y texto, tus preferencias ni los modelos descargados. | Delete all learned semantic vectors and rebuild the semantic index from scratch?<br><br>Your original files, name and text catalog, preferences, and downloaded models will not be deleted. |
| `Models.ReprocessBusy` | `Scout.App` | `ModelsReprocessBusy` | Detén o espera a que termine la búsqueda o indexación semántica activa antes de reprocesar. | Stop or wait for the active semantic search or indexing task to finish before reprocessing. |
| `Models.ReprocessRunning` | `Scout.App` | `ModelsReprocessRunning` | Limpiando vectores aprendidos y reiniciando la cola semántica… | Clearing learned vectors and resetting the semantic queue… |
| `Models.ReprocessClearedDisabled` | `Scout.App` | `ModelsReprocessClearedDisabled` | Vectores semánticos borrados. Activa la búsqueda por significado en Preferencias para volver a generarlos. | Semantic vectors cleared. Enable meaning search in Preferences to rebuild them. |
| `Models.ReprocessFailed` | `Scout.App` | `ModelsReprocessFailed` | No se pudo reiniciar el índice semántico: {0} | Could not reset the semantic index: {0} |
| `Media.ProjectorIncompatibleModel` | `Scout.Core` | `MediaProjectorIncompatibleModel` | El modelo semántico GGUF activo es de solo texto; el índice visual/audio nativo requiere EmbeddingGemma 2. | The active GGUF semantic model is text-only; native visual/audio indexing requires EmbeddingGemma 2. |
| `Preview.PillSlide` | `Scout.App` | `PillReasonSlide` | Diapositiva {0} | Slide {0} |
| `Preview.PillSheet` | `Scout.App` | `PillReasonSheet` | Hoja {0} | Sheet {0} |
| `Preview.PillSheetRow` | `Scout.App` | `PillReasonSheetRow` | Hoja {0} · fila {1} | Sheet {0} · row {1} |
| `Preview.PillSection` | `Scout.App` | `PillReasonSection` | Sección: {0} | Section: {0} |
| `Preview.PillWordDoc` | `Scout.App` | `PillReasonWordDoc` | Documento Word | Word document |
| `Preview.WordHeadingCount` | `Scout.App` | `PreviewWordHeadingCount` | {0} secciones | {0} sections |
| `Preview.SlideCount` | `Scout.App` | `PreviewSlideCount` | {0} diapositivas | {0} slides |
| `Preview.SlideHeader` | `Scout.App` | `PreviewSlideHeader` | Diapositiva {0} | Slide {0} |
| `Preview.SlideSpeakerNotes` | `Scout.App` | `PreviewSlideSpeakerNotes` | Notas del orador | Speaker notes |
| `Preview.SheetCount` | `Scout.App` | `PreviewSheetCount` | {0} hojas | {0} sheets |
| `Preview.SheetRowLabel` | `Scout.App` | `PreviewSheetRowLabel` | Fila {0} | Row {0} |
| `Preview.SheetEmpty` | `Scout.App` | `PreviewSheetEmpty` | Hoja sin celdas con datos. | Sheet has no data cells. |
| `Video.Back` | `Scout.App` | `VideoBack` | Atrasar 10 segundos | Back 10 seconds |
| `Video.Forward` | `Scout.App` | `VideoForward` | Adelantar 10 segundos | Forward 10 seconds |
| `Video.Replay` | `Scout.App` | `VideoReplay` | Repetir | Replay |
| `Video.FullScreen` | `Scout.App` | `VideoFullScreen` | Pantalla completa | Full screen |
| `Video.LeaveFullScreen` | `Scout.App` | `VideoLeaveFullScreen` | Salir de pantalla completa | Leave full screen |
| `Video.Opening` | `Scout.App` | `VideoOpening` | Abriendo… | Opening… |
| `Video.CannotPlay` | `Scout.App` | `VideoCannotPlay` | Windows no puede abrir este archivo | Windows cannot open this file |
| `Video.CannotPlayWhy` | `Scout.App` | `VideoCannotPlayWhy` | Puede que le falte un códec, por ejemplo HEVC, o que el archivo esté dañado. | A codec may be missing, for example HEVC, or the file may be damaged. |
| `Video.SoundOnly` | `Scout.App` | `VideoSoundOnly` | Windows solo encontró sonido en este archivo | Windows only found sound in this file |
| `Video.OpenOutside` | `Scout.App` | `VideoOpenOutside` | Abrir con otro programa | Open with another program |
| `Preview.OnePage` | `Scout.App` | `PreviewOnePage` | 1 página | 1 page |
| `Preview.Pages` | `Scout.App` | `PreviewPages` | {0} páginas | {0} pages |
| `Preview.PageStarts` | `Scout.App` | `PreviewPageStarts` | Página {0} | Page {0} |
| `Preview.OpenInWindows` | `Scout.App` | `PreviewOpenInWindows` | Abrir en Windows | Open in Windows |
| `Preview.FolderMatches` | `Scout.App` | `PreviewFolderMatches` | Coincide con «{0}» | Matches “{0}” |
| `Preview.Recent` | `Scout.App` | `PreviewRecent` | Lo más reciente | Most recent |
| `Preview.FolderEmpty` | `Scout.App` | `PreviewFolderEmpty` | Esta carpeta está vacía | This folder is empty |
| `Preview.FolderOutside` | `Scout.App` | `PreviewFolderOutside` | Scout no busca en esta carpeta, por eso no enseña lo que tiene. | Scout does not search this folder, so its contents are not shown. |
| `Preview.OneItem` | `Scout.App` | `PreviewOneItem` | 1 elemento | 1 item |
| `Preview.Items` | `Scout.App` | `PreviewItems` | {0:N0} elementos | {0:N0} items |
| `Preview.Version` | `Scout.App` | `PreviewVersion` | Versión {0} | Version {0} |
| `Preview.WindowsApp` | `Scout.App` | `PreviewWindowsApp` | Aplicación de Windows | Windows app |
| `Preview.OneSheet` | `Scout.App` | `PreviewOneSheet` | 1 hoja | 1 sheet |
| `Preview.Sheets` | `Scout.App` | `PreviewSheets` | {0} hojas | {0} sheets |
| `Preview.OneSlide` | `Scout.App` | `PreviewOneSlide` | 1 diapositiva | 1 slide |
| `Preview.Slides` | `Scout.App` | `PreviewSlides` | {0} diapositivas | {0} slides |
| `Preview.OneLine` | `Scout.App` | `PreviewOneLine` | 1 línea | 1 line |
| `Preview.Lines` | `Scout.App` | `PreviewLines` | {0} líneas | {0} lines |
| `Preview.Fit` | `Scout.App` | `PreviewFit` | Ajustar | Fit |
| `Preview.ActualSize` | `Scout.App` | `PreviewActualSize` | Tamaño real | Actual size |
| `Preview.WrapLines` | `Scout.App` | `PreviewWrapLines` | Ajustar líneas | Wrap lines |
| `Preview.None` | `Scout.App` | `PreviewNone` | Este formato no tiene vista previa | This format has no preview |
| `Preview.NoneHint` | `Scout.App` | `PreviewNoneHint` | Ábrelo con su programa de siempre | Open it with its usual program |
| `Preview.Failed` | `Scout.App` | `PreviewFailed` | No se pudo mostrar la vista previa | The preview could not be shown |
| `Preview.FindInDocument` | `Scout.App` | `PreviewFindInDocument` | Buscar en el documento | Find in document |
| `Preview.PreviousMatch` | `Scout.App` | `PreviewPreviousMatch` | Coincidencia anterior | Previous match |
| `Preview.NextMatch` | `Scout.App` | `PreviewNextMatch` | Coincidencia siguiente | Next match |
| `Preview.FindWithinPages` | `Scout.App` | `PreviewFindWithinPages` | en {0} páginas | in {0} pages |
| `Preview.More` | `Scout.App` | `PreviewMore` | Más | More |
| `Preview.Copy` | `Scout.App` | `PreviewCopy` | Copiar | Copy |
| `Pdf.WholePage` | `Scout.App` | `PdfWholePage` | Página completa | Whole page |
| `Pdf.CopyPage` | `Scout.App` | `PdfCopyPage` | Copiar la página | Copy the page |
| `Pdf.Rotate` | `Scout.App` | `PdfRotate` | Girar | Rotate |
| `Pdf.BackToResult` | `Scout.App` | `PdfBackToResult` | Volver al resultado | Back to the result |
| `Pdf.ScannedPage` | `Scout.App` | `PdfScannedPage` | Esta página es una imagen. ¿Reconocer el texto? | This page is an image. Recognize its text? |
| `Pdf.Size` | `Scout.App` | `PdfSize` | Tamaño | Size |
| `Preview.PreviousSlide` | `Scout.App` | `PreviewPreviousSlide` | Anterior | Previous |
| `Preview.NextSlide` | `Scout.App` | `PreviewNextSlide` | Siguiente | Next |
| `StatusTile.ScopeDocuments` | `Scout.App` | `StatusTileScopeDocuments` | Alcance: Solo documentos ({0:N0} fuera de alcance) | Scope: Documents only ({0:N0} outside scope) |
| `StatusTile.ScopeDocumentsAll` | `Scout.App` | `StatusTileScopeDocumentsAll` | Alcance: Solo documentos | Scope: Documents only |
| `StatusTile.ScopeAll` | `Scout.App` | `StatusTileScopeAll` | Alcance: Todo el catálogo | Scope: Full catalog |
| `StatusTile.MediaScopeDocuments` | `Scout.App` | `StatusTileMediaScopeDocuments` | Alcance: Solo PDF (imágenes y audio omitidos) | Scope: PDFs only (images and audio omitted) |
| `Health.MeaningScopeDocuments` | `Scout.App` | `HealthMeaningScopeDocuments` | Alcance: Documentos ({0:N0}/{1:N0}) | Scope: Documents ({0:N0}/{1:N0}) |
| `Models.CudaTitle` | `Scout.App` | `ModelsCudaTitle` | Aceleración NVIDIA CUDA | NVIDIA CUDA Acceleration |
| `Models.CudaDetail` | `Scout.App` | `ModelsCudaDetail` | Si tu equipo tiene tarjeta gráfica NVIDIA, Scout descarga y activa automáticamente el motor CUDA verificado (~627 MB) en segundo plano sin interrumpir las búsquedas. | If your PC has an NVIDIA graphics card, Scout automatically downloads and enables the verified CUDA runtime (~627 MB) in the background without interrupting search. |
| `Models.CudaAutoToggle` | `Scout.App` | `ModelsCudaAutoToggle` | Instalar automáticamente soporte CUDA al detectar GPU NVIDIA | Automatically install CUDA support when an NVIDIA GPU is detected |
| `Models.CudaDownloading` | `Scout.App` | `ModelsCudaDownloading` | Descargando soporte NVIDIA CUDA: {0} de {1} | Downloading NVIDIA CUDA support: {0} of {1} |
| `Models.CudaInstalling` | `Scout.App` | `ModelsCudaInstalling` | Verificando e instalando soporte NVIDIA CUDA… | Verifying and installing NVIDIA CUDA support… |
| `Models.CudaReady` | `Scout.App` | `ModelsCudaReady` | Soporte NVIDIA CUDA instalado y listo. | NVIDIA CUDA support is installed and ready. |
| `Models.CudaReadyActive` | `Scout.App` | `ModelsCudaReadyActive` | Activo con NVIDIA CUDA ({0}). | Active on NVIDIA CUDA ({0}). |
| `Models.CudaPending` | `Scout.App` | `ModelsCudaPending` | Se descargará en automático al detectar una GPU NVIDIA compatible (o cuando quieras desde aquí). | Will download automatically when a compatible NVIDIA GPU is detected (or whenever you start it here). |
| `Models.CudaFailed` | `Scout.App` | `ModelsCudaFailed` | No se pudo preparar CUDA: {0} | Could not prepare CUDA: {0} |
| `Models.CudaInstallNow` | `Scout.App` | `ModelsCudaInstallNow` | Instalar CUDA ahora | Install CUDA now |
| `Models.CudaRetry` | `Scout.App` | `ModelsCudaRetry` | Reintentar instalación CUDA | Retry CUDA install |
| `Preview.ShellLoading` | `Scout.App` | `PreviewShellLoading` | Cargando vista previa del Explorador… | Loading Explorer preview… |
| `Preview.ShellLoadingNote` | `Scout.App` | `PreviewShellLoadingNote` | Cargando vista previa ·  | Loading Explorer preview ·  |
| `Preview.ShellNotePrefix` | `Scout.App` | `PreviewShellNotePrefix` | Vista previa del Explorador ·  | Explorer preview ·  |
| `Preview.ToggleToMatches` | `Scout.App` | `PreviewToggleToMatches` | Ver coincidencias | View matches |
| `Preview.ToggleToVisual` | `Scout.App` | `PreviewToggleToVisual` | Vista visual | Visual view |
| `Preview.SlideJumpMatch` | `Scout.App` | `PreviewSlideJumpMatch` | Diapositiva {0} · Ir a coincidencia | Slide {0} · Jump to match |
| `Preview.SheetJumpMatch` | `Scout.App` | `PreviewSheetJumpMatch` | Hoja {0} · Ir a coincidencia | Sheet {0} · Jump to match |
| `Preview.JumpToMatches` | `Scout.App` | `PreviewJumpToMatches` | Ir a coincidencias | Jump to matches |
| `Preview.ViewMatchedExcerpt` | `Scout.App` | `PreviewViewMatchedExcerpt` | Ver fragmento | View matched excerpt |
| `Preview.LegacyOfficeFallback` | `Scout.App` | `PreviewLegacyOfficeFallback` | No se pudo mostrar la vista previa nativa de este documento de Office. | This legacy Office document could not be rendered natively. |
| `Preview.OmittedPreviousLines` | `Scout.App` | `PreviewOmittedPreviousLines` | … ({0:N0} líneas anteriores omitidas) | … ({0:N0} previous lines omitted) |
| `Setup.Integration.ShortcutDescription` | `Scout.Setup` | `SetupShortcutDescription` | Scout — búsqueda local | Scout — local search |
| `Updates.ChannelTitle` | `Scout.App` | `UpdatesChannelTitle` | Canal de actualizaciones | Update channel |
| `Updates.ChannelHint` | `Scout.App` | `UpdatesChannelHint` | Elige si Scout detecta cualquier lanzamiento público (alfa, beta y estable) o solo versiones estables. | Choose whether Scout detects any public release (alpha, beta, and stable) or stable releases only. |
| `Updates.ChannelAll` | `Scout.App` | `UpdatesChannelAll` | Todos (alfa, beta y estable) | All (alpha, beta, and stable) |
| `Updates.ChannelStable` | `Scout.App` | `UpdatesChannelStable` | Solo estable | Stable only |
| `Voice.Dictate` | `Scout.App` | `VoiceDictate` | Dictar | Dictate |
| `Voice.DictateHint` | `Scout.App` | `VoiceDictateHint` | Dictar búsqueda por voz | Dictate search by voice |
| `Voice.DictateStopHint` | `Scout.App` | `VoiceDictateStopHint` | Detener dictado y transcribir (Esc cancela) | Stop dictation and transcribe (Esc cancels) |
| `Voice.Transcribing` | `Scout.App` | `VoiceTranscribing` | Transcribiendo dictado… | Transcribing dictation… |
| `Voice.ErrorMicDenied` | `Scout.App` | `VoiceErrorMicDenied` | Sin permiso para usar el micrófono. Revisa la privacidad de Windows. | No permission to use the microphone. Check Windows privacy settings. |
| `Voice.ErrorMicUnavailable` | `Scout.App` | `VoiceErrorMicUnavailable` | No se encontró un micrófono activo disponible. | No active microphone is available. |
| `Voice.ErrorRuntimeUnavailable` | `Scout.App` | `VoiceErrorRuntimeUnavailable` | Falta el motor de voz: la carpeta «runtime» tiene que estar junto a Scout. | The speech engine is missing: the "runtime" folder must be next to Scout. |
| `Voice.Preparing` | `Scout.App` | `VoicePreparing` | Te escucho, preparando la voz… | Listening, getting the voice ready… |
| `Voice.Listening` | `Scout.App` | `VoiceListening` | Te escucho… | Listening… |
| `Voice.NoSpeech` | `Scout.App` | `VoiceNoSpeech` | No entendí ninguna palabra. Prueba más cerca del micrófono. | No words were understood. Try closer to the microphone. |
| `Voice.NoAudio` | `Scout.App` | `VoiceNoAudio` | No llega sonido de «{0}». Elige otro micrófono en Ajustes, Voz. | No sound is coming from "{0}". Choose another microphone in Settings, Voice. |
| `Voice.ErrorRuntimeDamaged` | `Scout.App` | `VoiceErrorRuntimeDamaged` | El motor de voz está incompleto o dañado. Vuelve a copiar la carpeta «runtime» junto a Scout. | The speech engine is incomplete or damaged. Copy the "runtime" folder next to Scout again. |
| `Voice.ErrorGeneric` | `Scout.App` | `VoiceErrorGeneric` | No se pudo completar el dictado ({0}). | Dictation could not be completed ({0}). |
| `Voice.EnrollmentTitle` | `Scout.App` | `VoiceEnrollmentTitle` | Configurar «Hey Scout» | Set up "Hey Scout" |
| `Voice.EnrollmentSaved` | `Scout.App` | `VoiceEnrollmentSaved` | Perfil de voz «Hey Scout» guardado. | "Hey Scout" voice profile saved. |
| `Settings.LiquidRefraction` | `Scout.App` | `SettingsLiquidRefraction` | Cristal líquido | Liquid glass |
| `Settings.LiquidRefractionHint` | `Scout.App` | `SettingsLiquidRefractionHint` | Refracta el fondo detrás de Scout. Mientras esté activo, excluye a Scout de capturas de pantalla. | Refracts the backdrop behind Scout. While active, excludes Scout from screen capture. |
| `Settings.WakeWord` | `Scout.App` | `SettingsWakeWord` | Escucha local «Hey Scout» | "Hey Scout" local wake word |
| `Settings.WakeWordHint` | `Scout.App` | `SettingsWakeWordHint` | Activa el dictado local al decir «Hey Scout». Requiere configurar tu perfil de 3 muestras, se pausa en ahorro de batería y Windows mostrará el ícono de micrófono en la barra de tareas mientras escucha. | Starts local dictation when you say "Hey Scout". Requires a 3-sample voice profile, pauses on Battery Saver, and Windows will show the taskbar microphone icon while listening. |
| `Settings.SpeechEnhancer` | `Scout.App` | `SettingsSpeechEnhancer` | Supresión de ruido de voz | Speech noise suppression |
| `Settings.SpeechEnhancerHint` | `Scout.App` | `SettingsSpeechEnhancerHint` | Filtra ruido ambiental en tiempo real antes de transcribir o detectar «Hey Scout». | Filters background noise in real time before transcribing or detecting "Hey Scout". |
| `Settings.SpeechLanguage` | `Scout.App` | `SettingsSpeechLanguage` | Idioma del dictado | Dictation language |
| `Settings.SpeechLanguageHint` | `Scout.App` | `SettingsSpeechLanguageHint` | Idioma preferido para el reconocimiento de voz local. | Preferred language for local speech recognition. |
| `Settings.VoiceEnrollment` | `Scout.App` | `SettingsVoiceEnrollment` | Perfil de voz «Hey Scout» | "Hey Scout" voice profile |
| `Settings.VoiceEnrollmentHint` | `Scout.App` | `SettingsVoiceEnrollmentHint` | Di «Hey Scout» tres veces para crear tu perfil local. | Say “Hey Scout” three times to create your local profile. |
| `Settings.VoiceEnrollmentConfigure` | `Scout.App` | `SettingsVoiceEnrollmentConfigure` | Entrenar voz… | Enroll voice… |
| `Settings.VoiceEnrollmentReady` | `Scout.App` | `SettingsVoiceEnrollmentReady` | Perfil listo · volver a grabar | Profile ready · re-enroll |
| `Settings.WindowsSearch` | `Scout.App` | `SettingsWindowsSearch` | Búsqueda de Windows (WSearch) | Windows Search (WSearch) |
| `Settings.WindowsSearchHint` | `Scout.App` | `SettingsWindowsSearchHint` | Estado de coexistencia con el indexador de Windows. Cualquier cambio es opcional y reversible. | Coexistence status with the Windows indexer. Any change is optional and reversible. |
| `Settings.WindowsSearchDisable` | `Scout.App` | `SettingsWindowsSearchDisable` | Desactivar WSearch… | Disable WSearch… |
| `Settings.WindowsSearchRestore` | `Scout.App` | `SettingsWindowsSearchRestore` | Restaurar WSearch… | Restore WSearch… |
| `Settings.WindowsSearchConfirmDisable` | `Scout.App` | `SettingsWindowsSearchConfirmDisable` | ¿Desactivar el servicio Windows Search (WSearch)? Esto requiere confirmación de administrador (UAC) y puede revertirse en cualquier momento.<br><br>Comandos:<br>{0} | Disable the Windows Search (WSearch) service? This requires administrator confirmation (UAC) and can be reversed at any time.<br><br>Commands:<br>{0} |
| `Settings.WindowsSearchConfirmRestore` | `Scout.App` | `SettingsWindowsSearchConfirmRestore` | ¿Restaurar el servicio Windows Search (WSearch) a inicio automático retrasado? Esto requiere confirmación de administrador (UAC).<br><br>Comandos:<br>{0} | Restore the Windows Search (WSearch) service to Automatic (Delayed Start)? This requires administrator confirmation (UAC).<br><br>Commands:<br>{0} |
| `Settings.WindowsSearchUnavailable` | `Scout.App` | `SettingsWindowsSearchUnavailable` | No instalado | Not installed |
| `Settings.WebWidgets` | `Scout.App` | `SettingsWebWidgets` | Accesos web | Web shortcuts |
| `Settings.WebWidgetsHint` | `Scout.App` | `SettingsWebWidgetsHint` | Avisan dos páginas como máximo, cuando ya las abriste alguna vez. Sin «Texto», el aviso solo dice cuántos mensajes hay. | Two pages at most announce news, once you have opened them. Without “Text”, the notice only says how many messages there are. |
| `Settings.OwnWidgets` | `Scout.App` | `SettingsOwnWidgets` | Widgets de Scout | Scout widgets |
| `Settings.OwnWidgetsHint` | `Scout.App` | `SettingsOwnWidgetsHint` | Salen con su atajo o al escribir «widgets» en la barra. | They show with their shortcut, or by typing “widgets” in the bar. |
| `Settings.WidgetOn` | `Scout.App` | `SettingsWidgetOn` | Encendido | On |
| `Settings.WidgetTells` | `Scout.App` | `SettingsWidgetTells` | Avisar | Notify |
| `Settings.WidgetQuotes` | `Scout.App` | `SettingsWidgetQuotes` | Texto | Text |
| `Settings.WidgetTasks` | `Scout.App` | `SettingsWidgetTasks` | Lo que Scout está haciendo | What Scout is doing |
| `Settings.WidgetTimer` | `Scout.App` | `SettingsWidgetTimer` | Temporizador | Timer |
| `Settings.WidgetReading` | `Scout.App` | `SettingsWidgetReading` | Seguir leyendo | Keep reading |
| `Settings.WidgetMachine` | `Scout.App` | `SettingsWidgetMachine` | Estado del equipo | This computer |
| `Settings.WidgetAgenda` | `Scout.App` | `SettingsWidgetAgenda` | Tu siguiente cita | Your next appointment |
| `Settings.WidgetAgendaHint` | `Scout.App` | `SettingsWidgetAgendaHint` | Pega la dirección secreta de tu calendario. En Google Calendar, desde la computadora: Configuración, tu calendario, «Integrar el calendario», «Dirección secreta en formato iCal». Quien tenga esa dirección puede ver tu calendario; Scout la guarda cifrada con tu usuario de Windows. | Paste the secret address of your calendar. In Google Calendar, on a computer: Settings, your calendar, “Integrate calendar”, “Secret address in iCal format”. Whoever has that address can see your calendar; Scout keeps it encrypted with your Windows user. |
| `Settings.CalendarLink` | `Scout.App` | `SettingsCalendarLink` | Dirección secreta del calendario | Secret address of the calendar |
| `Settings.CalendarConnect` | `Scout.App` | `SettingsCalendarConnect` | Conectar | Connect |
| `Settings.CalendarForget` | `Scout.App` | `SettingsCalendarForget` | Desconectar | Disconnect |
| `Settings.CalendarFailed` | `Scout.App` | `SettingsCalendarFailed` | No se pudo cambiar. Inténtalo otra vez. | It could not be changed. Try again. |
| `Settings.WidgetCopied` | `Scout.App` | `SettingsWidgetCopied` | Lo último que copiaste | Last things you copied |
| `Settings.WidgetCopiedNote` | `Scout.App` | `SettingsWidgetCopiedNote` | Los últimos cinco textos viven solo en la memoria y se borran al cerrar Scout. Un programa puede marcar una contraseña para que nadie la guarde, y Scout respeta esa marca. No todos la ponen: una contraseña copiada a mano desde una nota sí aparecería. | The last five texts live only in memory and are gone when Scout closes. A program can mark a password so nobody keeps it, and Scout respects that mark. Not all of them do: a password copied by hand from a note would show up. |
| `Tone.Wood` | `Scout.App` | `ToneWood` | Madera | Wood |
| `Tone.Marimba` | `Scout.App` | `ToneMarimba` | Marimba | Marimba |
| `Tone.Kalimba` | `Scout.App` | `ToneKalimba` | Kalimba | Kalimba |
| `Tone.Harp` | `Scout.App` | `ToneHarp` | Arpa | Harp |
| `Tone.Keys` | `Scout.App` | `ToneKeys` | Teclas | Keys |
| `Tone.Own` | `Scout.App` | `ToneOwn` | Uno tuyo | Your own |
| `Tone.Silence` | `Scout.App` | `ToneSilence` | Silencio | Silence |
| `Settings.TimerOnScreen` | `Scout.App` | `SettingsTimerOnScreen` | Temporizador en pantalla | Timer on screen |
| `Settings.TimerOnScreenHint` | `Scout.App` | `SettingsTimerOnScreenHint` | Mientras corre queda a la vista, también con Scout escondido. Muévelo y se queda donde lo sueltes, o lánzalo a una esquina o a media orilla. Se esconde cuando algo ocupa toda la pantalla. | While it runs it stays in sight, also with Scout hidden. Move it and it stays where you let it go, or throw it to a corner or the middle of a side. It hides when something fills the whole screen. |
| `Settings.TimerTone` | `Scout.App` | `SettingsTimerTone` | Tono del temporizador | Timer tone |
| `Settings.TimerToneHint` | `Scout.App` | `SettingsTimerToneHint` | Suena al elegirlo. Al final se repite hasta que respondas, un minuto como máximo. | It plays when you choose it. At the end it repeats until you answer, for a minute at most. |
| `Settings.TimerToneFile` | `Scout.App` | `SettingsTimerToneFile` | Tu sonido | Your sound |
| `Settings.TimerToneFileHint` | `Scout.App` | `SettingsTimerToneFileHint` | Una canción o un sonido de tu equipo. Si lo mueves o lo borras, suena Madera. | A song or a sound on your computer. If you move or delete it, Wood plays. |
| `Settings.TimerToneListen` | `Scout.App` | `SettingsTimerToneListen` | Escuchar | Listen |
| `Settings.TimerTonePick` | `Scout.App` | `SettingsTimerTonePick` | Elegir archivo… | Choose a file… |
| `Settings.TimerTonePickTitle` | `Scout.App` | `SettingsTimerTonePickTitle` | Elige un sonido | Choose a sound |
| `Settings.TimerToneFiles` | `Scout.App` | `SettingsTimerToneFiles` | Sonidos\|*.mp3;*.wav;*.m4a;*.wma;*.aac;*.flac | Sounds\|*.mp3;*.wav;*.m4a;*.wma;*.aac;*.flac |
| `Menu.Widgets` | `Scout.App` | `MenuWidgets` | Widgets | Widgets |
| `Menu.WebWidgets` | `Scout.App` | `MenuWebWidgets` | Widgets web | Web widgets |
| `Settings.MascotWizard` | `Scout.App` | `SettingsMascotWizard` | Asistente de configuración (Mascota) | Setup wizard (Mascot) |
| `Settings.MascotWizardHint` | `Scout.App` | `SettingsMascotWizardHint` | Configura tema, atajo, voz y widgets en cuatro pasos guiados. | Configure theme, shortcut, voice, and widgets in four guided steps. |
| `Settings.MascotWizardOpen` | `Scout.App` | `SettingsMascotWizardOpen` | Abrir asistente | Open wizard |
| `Settings.WhatsNew` | `Scout.App` | `SettingsWhatsNew` | Novedades de la versión | What's new in this version |
| `Settings.WhatsNewHint` | `Scout.App` | `SettingsWhatsNewHint` | Consulta los cambios destacados de esta versión de Scout. | Review the highlighted changes in this version of Scout. |
| `Settings.WhatsNewOpen` | `Scout.App` | `SettingsWhatsNewOpen` | Ver novedades de la versión | View release highlights |
| `Wizard.Title` | `Scout.App` | `WizardTitle` | Asistente de Scout | Scout setup wizard |
| `WhatsNew.Title` | `Scout.App` | `WhatsNewTitle` | Novedades de Scout | What's new in Scout |
| `Greeting.Title` | `Scout.App` | `GreetingTitle` | Hola de nuevo | Hello again |
| `Greeting.Version` | `Scout.App` | `GreetingVersion` | Scout se actualizó a la versión {0}. Tus ajustes y cuentas siguen igual. | Scout was updated to version {0}. Your settings and accounts are as you left them. |
| `Greeting.Start` | `Scout.App` | `GreetingStart` | Empezar | Start |
| `Greeting.Everything` | `Scout.App` | `GreetingEverything` | Ver todo lo nuevo | See everything new |
| `Greeting.0140.Widgets` | `Scout.App` | `Greeting0140Widgets` | Widgets a un toque | Widgets one click away |
| `Greeting.0140.WidgetsNote` | `Scout.App` | `Greeting0140WidgetsNote` | WhatsApp, tu música y tu calendario se abren dentro de Scout. | WhatsApp, your music and your calendar open inside Scout. |
| `Greeting.0140.Voice` | `Scout.App` | `Greeting0140Voice` | Habla en vez de escribir | Speak instead of typing |
| `Greeting.0140.VoiceNote` | `Scout.App` | `Greeting0140VoiceNote` | Toca el micrófono y di qué quieres buscar. | Press the microphone and say what to search for. |
| `Greeting.0140.Look` | `Scout.App` | `Greeting0140Look` | Fotos y documentos sin salir | Photos and documents without leaving |
| `Greeting.0140.LookNote` | `Scout.App` | `Greeting0140LookNote` | Filtra los resultados y míralos aquí mismo. | Filter the results and look at them right here. |
| `Legal.Terms` | `Scout.App` | `LegalTerms` | Términos | Terms |
| `Legal.Privacy` | `Scout.App` | `LegalPrivacy` | Privacidad | Privacy |
| `Legal.Licenses` | `Scout.App` | `LegalLicenses` | Licencias | Licenses |
| `Legal.Title` | `Scout.App` | `LegalTitle` | Términos, privacidad y licencias | Terms, privacy and licenses |
| `Legal.Agree` | `Scout.App` | `LegalAgree` | Al instalar aceptas los {0}. Lee también la {1} y las {2}. | By installing you accept the {0}. See also {1} and {2}. |
| `Legal.AgreeTerms` | `Scout.App` | `LegalAgreeTerms` | términos | terms |
| `Legal.AgreePrivacy` | `Scout.App` | `LegalAgreePrivacy` | privacidad | privacy |
| `Legal.AgreeLicenses` | `Scout.App` | `LegalAgreeLicenses` | licencias | licenses |
| `Legal.TermsWhat` | `Scout.App` | `LegalTermsWhat` | Qué es Scout | What Scout is |
| `Legal.TermsWhatText` | `Scout.App` | `LegalTermsWhatText` | Scout busca y abre lo que tienes en tu PC. Es gratis y de código abierto, con licencia Apache 2.0: puedes usarlo, copiarlo y cambiarlo. Si algo de aquí choca con esa licencia, vale la licencia. | Scout finds and opens what is on your PC. It is free and open source under the Apache 2.0 license: you may use it, copy it and change it. If anything here conflicts with that license, the license applies. |
| `Legal.TermsWarranty` | `Scout.App` | `LegalTermsWarranty` | Sin garantía | No warranty |
| `Legal.TermsWarrantyText` | `Scout.App` | `LegalTermsWarrantyText` | Scout se entrega tal como está. Hasta donde la ley lo permite, su autor no responde por daños ni por datos perdidos. Guarda una copia de lo que te importa. | Scout is provided as is. As far as the law allows, its author is not liable for damages or lost data. Keep a copy of what matters to you. |
| `Legal.TermsActions` | `Scout.App` | `LegalTermsActions` | Lo que le pides | What you ask it to do |
| `Legal.TermsActionsText` | `Scout.App` | `LegalTermsActionsText` | Scout puede abrir y mover archivos, enviarlos a la papelera y cambiar ajustes de Windows cuando se lo pides. Revisa lo que dice antes de confirmar. | Scout can open and move files, send them to the recycle bin and change Windows settings when you ask. Read what it says before you confirm. |
| `Legal.TermsOthers` | `Scout.App` | `LegalTermsOthers` | Servicios de otras empresas | Services of other companies |
| `Legal.TermsOthersText` | `Scout.App` | `LegalTermsOthersText` | WhatsApp, Spotify, Apple Music, Google y las demás páginas tienen sus propias condiciones. Scout solo las muestra: no las representa ni responde por ellas. | WhatsApp, Spotify, Apple Music, Google and the other pages have their own terms. Scout only shows them: it does not represent them or answer for them. |
| `Legal.PrivacyLocal` | `Scout.App` | `LegalPrivacyLocal` | Lo tuyo se queda en tu PC | What is yours stays on your PC |
| `Legal.PrivacyLocalText` | `Scout.App` | `LegalPrivacyLocalText` | Scout no tiene cuentas ni servidores propios, y no envía estadísticas a su autor. El índice de tus archivos, tus ajustes y lo último que abriste se guardan en tu usuario de Windows. | Scout has no accounts or servers of its own, and sends no statistics to its author. The index of your files, your settings and what you opened last are kept in your Windows user. |
| `Legal.PrivacyVoice` | `Scout.App` | `LegalPrivacyVoice` | Tu voz | Your voice |
| `Legal.PrivacyVoiceText` | `Scout.App` | `LegalPrivacyVoiceText` | El dictado y «Hey Scout» funcionan en tu PC, sin enviar audio a internet. Las grabaciones no se conservan. Si entrenas «Hey Scout», tu perfil de voz se guarda cifrado en la carpeta de Scout. | Dictation and “Hey Scout” run on your PC and send no audio to the internet. Recordings are not kept. If you train “Hey Scout”, your voice profile is kept encrypted in the Scout folder. |
| `Legal.PrivacyScreen` | `Scout.App` | `LegalPrivacyScreen` | Pantalla, teclado y lo que copias | Screen, keyboard and what you copy |
| `Legal.PrivacyScreenText` | `Scout.App` | `LegalPrivacyScreenText` | Para dibujar el cristal, Scout mira la pantalla detrás de su ventana y no la guarda. Del teclado solo busca tus atajos. «Lo último que copiaste» viene apagado; si lo enciendes, se olvida al cerrar Scout. | To draw the glass, Scout looks at the screen behind its window and does not keep it. From the keyboard it only looks for your shortcuts. “Last copied” starts off; if you turn it on, it is forgotten when Scout closes. |
| `Legal.PrivacyInternet` | `Scout.App` | `LegalPrivacyInternet` | Cuándo usa internet | When it uses the internet |
| `Legal.PrivacyInternetText` | `Scout.App` | `LegalPrivacyInternetText` | Para buscar actualizaciones, bajar modelos y piezas de GitHub y Hugging Face, leer el calendario que conectes y mostrar las páginas que enciendas. Si buscas en internet, tu búsqueda va a Google. Esos sitios ven tu dirección de internet. El aviso de actualizaciones se apaga en Ajustes. | To look for updates, download models and parts from GitHub and Hugging Face, read the calendar you connect and show the pages you turn on. If you search the web, your search goes to Google. Those sites see your internet address. Update notices can be turned off in Settings. |
| `Legal.PrivacyWeb` | `Scout.App` | `LegalPrivacyWeb` | Páginas dentro de Scout | Pages inside Scout |
| `Legal.PrivacyWebText` | `Scout.App` | `LegalPrivacyWebText` | Las muestra WebView2, de Microsoft. Incluye Microsoft Defender SmartScreen, que recopila información tuya y la envía a Microsoft según su declaración de privacidad: aka.ms/privacy. WebView2 también envía a Microsoft datos de diagnóstico. Tus sesiones y las contraseñas que decidas guardar quedan en tu PC. | They are shown by Microsoft WebView2. It includes Microsoft Defender SmartScreen, which collects and sends your information to Microsoft as described in its privacy statement: aka.ms/privacy. WebView2 also sends diagnostic data to Microsoft. Your sessions and any passwords you choose to save stay on your PC. |
| `Legal.PrivacyErase` | `Scout.App` | `LegalPrivacyErase` | Cómo borrarlo | How to erase it |
| `Legal.PrivacyEraseText` | `Scout.App` | `LegalPrivacyEraseText` | Al desinstalar puedes elegir que se borren también tus datos de Scout. | When you uninstall you can choose to erase your Scout data too. |
| `Legal.LicensesScout` | `Scout.App` | `LegalLicensesScout` | El programa | The program |
| `Legal.LicensesScoutText` | `Scout.App` | `LegalLicensesScoutText` | Scout, licencia Apache 2.0. © 2026 Alexis Pérez. | Scout, Apache License 2.0. © 2026 Alexis Pérez. |
| `Legal.LicensesParts` | `Scout.App` | `LegalLicensesParts` | Piezas | Parts |
| `Legal.LicensesPartsText` | `Scout.App` | `LegalLicensesPartsText` | .NET, EF Core, NAudio, ONNX Runtime, llama.cpp, whisper.cpp, Silero VAD y DigUp (MIT). SQLitePCLRaw, PdfPig, sherpa-onnx y TinyASR (Apache 2.0). PDFium (BSD y Apache 2.0). SQLite (dominio público). WebView2 (Microsoft). | .NET, EF Core, NAudio, ONNX Runtime, llama.cpp, whisper.cpp, Silero VAD and DigUp (MIT). SQLitePCLRaw, PdfPig, sherpa-onnx and TinyASR (Apache 2.0). PDFium (BSD and Apache 2.0). SQLite (public domain). WebView2 (Microsoft). |
| `Legal.LicensesTools` | `Scout.App` | `LegalLicensesTools` | Programas aparte | Separate programs |
| `Legal.LicensesToolsText` | `Scout.App` | `LegalLicensesToolsText` | FFmpeg (GPL 3.0), para leer audio y video, y Poppler (GPL 2.0 o posterior), para leer PDF. Su código está en ffmpeg.org y poppler.freedesktop.org. | FFmpeg (GPL 3.0), to read audio and video, and Poppler (GPL 2.0 or later), to read PDFs. Their source code is at ffmpeg.org and poppler.freedesktop.org. |
| `Legal.LicensesLook` | `Scout.App` | `LegalLicensesLook` | Letra e iconos | Typefaces and icons |
| `Legal.LicensesLookText` | `Scout.App` | `LegalLicensesLookText` | Google Sans e Inter (SIL OFL 1.1). Material Symbols de Google (Apache 2.0), Lucide (ISC) y Tabler (MIT). | Google Sans and Inter (SIL OFL 1.1). Google Material Symbols (Apache 2.0), Lucide (ISC) and Tabler (MIT). |
| `Legal.LicensesModels` | `Scout.App` | `LegalLicensesModels` | Modelos | Models |
| `Legal.LicensesModelsText` | `Scout.App` | `LegalLicensesModelsText` | EmbeddingGemma 2 de Google (Apache 2.0) y Whisper de OpenAI (MIT). Los que descargues después conservan su propia licencia. | Google EmbeddingGemma 2 (Apache 2.0) and OpenAI Whisper (MIT). The ones you download later keep their own license. |
| `Legal.Texts` | `Scout.App` | `LegalTexts` | Ver los textos completos | See the full texts |
| `Legal.TextsFailed` | `Scout.App` | `LegalTextsFailed` | No se pudo abrir la carpeta de licencias | The licenses folder could not be opened |
| `NowPlaying.Toggle` | `Scout.App` | `NowPlayingToggle` | Mostrar u ocultar Reproduciendo ahora | Show or hide Now Playing |
| `NowPlaying.Title` | `Scout.App` | `NowPlayingTitle` | Reproduciendo ahora | Now Playing |
| `NowPlaying.PlayPause` | `Scout.App` | `NowPlayingPlayPause` | Reproducir o pausar | Play or pause |
| `NowPlaying.Previous` | `Scout.App` | `NowPlayingPrevious` | Pista anterior | Previous track |
| `NowPlaying.Next` | `Scout.App` | `NowPlayingNext` | Pista siguiente | Next track |
| `NowPlaying.NothingPlaying` | `Scout.App` | `NowPlayingNothingPlaying` | Nada en reproducción | Nothing playing |
| `Settings.LiquidRefractionCaptureNote` | `Scout.App` | `SettingsLiquidRefractionCaptureNote` | F8 · Copiar una captura     Ctrl+F8 · Guardar PNG     Mayús+F8 · Pausar para Recortes (30 s) | F8 · Copy a screenshot     Ctrl+F8 · Save PNG     Shift+F8 · Pause for Snipping Tool (30 s) |
| `Settings.LiquidGlassSection` | `Scout.App` | `SettingsLiquidGlassSection` | Cristal líquido | Liquid Glass |
| `Settings.GlassRelief` | `Scout.App` | `GlassRelief` | Relieve del cristal | Glass relief |
| `Settings.GlassReliefHint` | `Scout.App` | `GlassReliefHint` | Luz y profundidad en los bordes. | Light and depth at the edges. |
| `Settings.GlassIntensity` | `Scout.App` | `SettingsGlassIntensity` | Intensidad del cristal | Glass intensity |
| `Settings.GlassIntensityHint` | `Scout.App` | `SettingsGlassIntensityHint` | Al bajar de 15 % se difumina el fondo sin deformarlo. Usa F8 para capturar Scout. | Below 15%, the background blurs without distortion. Use F8 to capture Scout. |
| `Settings.FrostedGlass` | `Scout.App` | `SettingsFrostedGlass` | Cristal esmerilado | Frosted glass |
| `Settings.LiquidGlass` | `Scout.App` | `SettingsLiquidGlass` | Cristal líquido | Liquid glass |
| `Settings.GlassIntensityValue` | `Scout.App` | `SettingsGlassIntensityValue` | {0} % · Cristal esmerilado | {0}% · Frosted glass |
| `Settings.LiquidGlassIntensityValue` | `Scout.App` | `SettingsLiquidGlassIntensityValue` | {0} % · Cristal líquido | {0}% · Liquid glass |
| `Settings.IconPackMaterial` | `Scout.App` | `SettingsIconPackMaterial` | Material Symbols (relleno) | Material Symbols (filled) |
| `Settings.IconPackOpenMoji` | `Scout.App` | `SettingsIconPackOpenMoji` | OpenMoji (categorías) | OpenMoji (categories) |
| `Settings.IconPackHint` | `Scout.App` | `SettingsIconPackHint` | Elige el estilo de iconos vectoriales para controles y categorías (Lucide, Tabler, Material Symbols y OpenMoji). | Choose the vector icon style for controls and categories (Lucide, Tabler, Material Symbols, and OpenMoji). |
| `Settings.Accent.ShellCyan` | `Scout.App` | `AccentNameShellCyan` | Azul Scout | Scout blue |
| `Settings.Accent.ShellViolet` | `Scout.App` | `AccentNameShellViolet` | Índigo | Indigo |
| `Settings.Accent.Cyan` | `Scout.App` | `AccentNameCyan` | Turquesa | Turquoise |
| `Settings.Accent.Violet` | `Scout.App` | `AccentNameViolet` | Lavanda | Lavender |
| `Settings.Accent.Amber` | `Scout.App` | `AccentNameAmber` | Ámbar | Amber |
| `Settings.Accent.Coral` | `Scout.App` | `AccentNameCoral` | Coral | Coral |
| `Settings.VoicePage` | `Scout.App` | `VoicePage` | Voz | Voice |
| `Settings.WebPage` | `Scout.App` | `WebPage` | Widgets | Widgets |
| `Settings.SpeechSpanish` | `Scout.App` | `SpeechSpanish` | Español | Spanish |
| `Settings.SpeechEnglish` | `Scout.App` | `SpeechEnglish` | Inglés | English |
| `Settings.Microphone` | `Scout.App` | `SettingsMicrophone` | Micrófono | Microphone |
| `Settings.MicrophoneHint` | `Scout.App` | `SettingsMicrophoneHint` | Dispositivo de entrada de audio para dictado y «Hey Scout». | Audio input device for dictation and "Hey Scout". |
| `Settings.MicrophoneDefault` | `Scout.App` | `SettingsMicrophoneDefault` | Predeterminado del sistema | System default |
| `Settings.TalkPlace` | `Scout.App` | `SettingsTalkPlace` | Dónde te escucha | Where it listens |
| `Settings.TalkPlaceHint` | `Scout.App` | `SettingsTalkPlaceHint` | Cuando le hablas sin tener Scout abierto. | When you talk to Scout without having it open. |
| `Settings.Modes` | `Scout.App` | `SettingsModes` | Tus modos | Your modes |
| `Settings.ModesHint` | `Scout.App` | `SettingsModesHint` | Dices o escribes el nombre y Scout hace todo lo demás. | Say or type the name and Scout does all the rest. |
| `Mode.Add` | `Scout.App` | `ModeAdd` | Agregar un modo | Add a mode |
| `Mode.Name` | `Scout.App` | `ModeName` | Nombre del modo | Name of the mode |
| `Mode.Does` | `Scout.App` | `ModeDoes` | Qué hace. Escríbelo como se lo pedirías, con comas o «y» | What it does. Write it as you would ask for it, with commas or “and” |
| `Mode.Understood` | `Scout.App` | `ModeUnderstood` | Hará: {0} | It will do: {0} |
| `Mode.NotUnderstood` | `Scout.App` | `ModeNotUnderstood` | No entiendo «{0}» | I don’t understand “{0}” |
| `Mode.Study` | `Scout.App` | `ModeStudy` | Modo estudio | Study mode |
| `Mode.StudyDoes` | `Scout.App` | `ModeStudyDoes` | baja el volumen al 20 y pon un temporizador de 25 minutos | set the volume to 20 and set a timer for 25 minutes |
| `Mode.Sleep` | `Scout.App` | `ModeSleep` | Modo dormir | Sleep mode |
| `Mode.SleepDoes` | `Scout.App` | `ModeSleepDoes` | pon pausa y baja el brillo al 20 | pause the music and set the brightness to 20 |
| `Settings.LowerMusic` | `Scout.App` | `SettingsLowerMusic` | Bajar la música con otras aplicaciones | Lower the music for other apps |
| `Settings.LowerMusicHint` | `Scout.App` | `SettingsLowerMusicHint` | Cuando usan el micrófono, como Chrome o una llamada. Si le hablas a Scout, baja siempre. | When they use the microphone, such as Chrome or a call. When you talk to Scout, it always goes down. |
| `TalkPlace.Capsule` | `Scout.App` | `TalkPlaceCapsule` | Una pieza | One piece |
| `TalkPlace.Edge` | `Scout.App` | `TalkPlaceEdge` | Se asoma | Peeks out |
| `Voice.Opening` | `Scout.App` | `VoiceOpening` | Abriendo {0} | Opening {0} |
| `Voice.StudioSubtitle` | `Scout.App` | `VoiceStudioSubtitle` | Graba 3 tonos breves para que Scout reconozca tu voz. Nunca se guarda audio. | Record 3 quick tones so Scout learns your voice. Raw audio is never saved. |
| `Voice.StudioStep1Tone` | `Scout.App` | `VoiceStudioStep1Tone` | Voz normal | Normal voice |
| `Voice.StudioStep1Prompt` | `Scout.App` | `VoiceStudioStep1Prompt` | «Hey Scout» | "Hey Scout" |
| `Voice.StudioStep2Tone` | `Scout.App` | `VoiceStudioStep2Tone` | Voz suave / baja | Soft / quiet voice |
| `Voice.StudioStep2Prompt` | `Scout.App` | `VoiceStudioStep2Prompt` | «Oye Scout» | "Hey Scout" (softly) |
| `Voice.StudioStep3Tone` | `Scout.App` | `VoiceStudioStep3Tone` | Tono natural | Natural tone |
| `Voice.StudioStep3Prompt` | `Scout.App` | `VoiceStudioStep3Prompt` | «Hey Scout, abre mis archivos» | "Hey Scout, open my files" |
| `Voice.StudioMemoryLabel` | `Scout.App` | `VoiceStudioMemoryLabel` | Memoria de huella vocal | Voiceprint memory |
| `Voice.StudioTranscriptPlaceholder` | `Scout.App` | `VoiceStudioTranscriptPlaceholder` | Transcripción en vivo: tus palabras aparecerán aquí al hablar… | Live transcript: your words will appear here as you speak… |
| `Voice.StudioTranscriptOffline` | `Scout.App` | `VoiceStudioTranscriptOffline` | Captura acústica activa · di la frase del paso actual | Acoustic capture active · say the phrase for the current step |
| `Voice.StudioRecord` | `Scout.App` | `VoiceStudioRecord` | Grabar | Record |
| `Voice.StudioStop` | `Scout.App` | `VoiceStudioStop` | Detener | Stop |
| `Voice.StudioRetry` | `Scout.App` | `VoiceStudioRetry` | Reintentar | Retry |
| `Voice.StudioSave` | `Scout.App` | `VoiceStudioSave` | Guardar perfil | Save profile |
| `Voice.StudioPromptReady` | `Scout.App` | `VoiceStudioPromptReady` | Paso {0}/3 · Pulsa Grabar y di {1} ({2}). | Step {0}/3 · Press Record and say {1} ({2}). |
| `Voice.StudioListening` | `Scout.App` | `VoiceStudioListening` | Escuchando… di {0} ({1}). | Listening… say {0} ({1}). |
| `Voice.StudioSampleCaptured` | `Scout.App` | `VoiceStudioSampleCaptured` | Muestra {0}/3 guardada en memoria. Siguiente: {1}. | Sample {0}/3 saved to memory. Next: {1}. |
| `Voice.StudioAllCaptured` | `Scout.App` | `VoiceStudioAllCaptured` | ¡Perfil completo al 100 %! Pulsa Guardar perfil para activar «Hey Scout». | Profile 100% complete! Press Save profile to enable "Hey Scout". |
| `Voice.StudioZeroSignalWarning` | `Scout.App` | `VoiceStudioZeroSignalWarning` | Sin señal del micrófono… verifica que no esté silenciado. | No microphone signal… check that it is not muted. |
| `Voice.StudioMicNoSignal` | `Scout.App` | `VoiceStudioMicNoSignal` | Sin señal de audio | No audio signal |
| `Ask.CloseOne` | `Scout.App` | `AskCloseOne` | ¿Cerrar «{0}»? | Close “{0}”? |
| `Ask.CloseOneAfter` | `Scout.App` | `AskCloseOneAfter` | La app puede pedirte guardar cambios antes de cerrarse. | The app may ask you to save changes before it closes. |
| `Ask.CloseMany` | `Scout.App` | `AskCloseMany` | ¿Cerrar {0} ventanas? | Close {0} windows? |
| `Ask.CloseManyAfter` | `Scout.App` | `AskCloseManyAfter` | Las apps pueden pedirte guardar cambios. Ninguna se cierra a la fuerza. | Apps may ask you to save changes. None is forced to close. |
| `Ask.CloseAction` | `Scout.App` | `AskCloseAction` | Cerrar ventanas | Close windows |
| `Ask.CloseOneAction` | `Scout.App` | `AskCloseOneAction` | Cerrar ventana | Close window |
| `Ask.QuitAfter` | `Scout.App` | `AskQuitAfter` | Deja de responder a su atajo hasta que lo abras otra vez. | Its shortcut stops working until you open it again. |
| `Ask.Quit` | `Scout.App` | `AskQuit` | Salir | Quit |
| `Ask.Recycle` | `Scout.App` | `AskRecycle` | ¿Mandar {0} archivos a la papelera? | Move {0} files to the Recycle Bin? |
| `Ask.RecycleOne` | `Scout.App` | `AskRecycleOne` | ¿Mandar 1 archivo a la papelera? | Move 1 file to the Recycle Bin? |
| `Ask.RecycleAfter` | `Scout.App` | `AskRecycleAfter` | Son {0}. Puedes recuperarlos desde la papelera de Windows. Los que hayan cambiado o estén en uso se quedan donde están. | They take up {0}. You can restore them from the Windows Recycle Bin. Any that changed or are in use stay where they are. |
| `Ask.RecycleAction` | `Scout.App` | `AskRecycleAction` | Mandar a la papelera | Move to Recycle Bin |
| `Ask.Reprocess` | `Scout.App` | `AskReprocess` | ¿Borrar lo aprendido y empezar de cero? | Erase what was learned and start over? |
| `Ask.ReprocessAfter` | `Scout.App` | `AskReprocessAfter` | Scout vuelve a leer tus documentos para buscar por significado. Tus archivos, tus preferencias y los modelos descargados no se borran. | Scout reads your documents again to search by meaning. Your files, preferences and downloaded models are not deleted. |
| `Ask.ReprocessAction` | `Scout.App` | `AskReprocessAction` | Borrar y empezar | Erase and start over |
| `Ask.WindowsSearchOff` | `Scout.App` | `AskWindowsSearchOff` | ¿Desactivar la búsqueda de Windows? | Turn off Windows Search? |
| `Ask.WindowsSearchOffAfter` | `Scout.App` | `AskWindowsSearchOffAfter` | Windows te va a pedir permiso de administrador. Puedes volver a activarla cuando quieras. | Windows will ask for administrator permission. You can turn it back on at any time. |
| `Ask.WindowsSearchOffAction` | `Scout.App` | `AskWindowsSearchOffAction` | Desactivar | Turn off |
| `Ask.WindowsSearchOn` | `Scout.App` | `AskWindowsSearchOn` | ¿Activar otra vez la búsqueda de Windows? | Turn Windows Search back on? |
| `Ask.WindowsSearchOnAfter` | `Scout.App` | `AskWindowsSearchOnAfter` | Windows te va a pedir permiso de administrador. Arranca sola un poco después de encender el equipo. | Windows will ask for administrator permission. It starts by itself shortly after the computer turns on. |
| `Ask.WindowsSearchOnAction` | `Scout.App` | `AskWindowsSearchOnAction` | Activar | Turn on |
| `Page.Add` | `Scout.App` | `PageAdd` | Añadir | Add |
| `Page.Undo` | `Scout.App` | `PageUndo` | Deshacer | Undo |
| `Page.MoveHelp` | `Scout.App` | `PageMoveHelp` | Arrastra para mover, o usa Alt y las flechas | Drag to move, or use Alt and the arrow keys |
| `Page.FolderRemoved` | `Scout.App` | `PageFolderRemoved` | Scout deja de buscar en {0}. Tus archivos no se borran. | Scout stops searching in {0}. Your files are not deleted. |
| `Page.ExclusionRemoved` | `Scout.App` | `PageExclusionRemoved` | Scout vuelve a buscar en {0}. | Scout searches in {0} again. |
| `Page.FolderKeeps` | `Scout.App` | `PageFolderKeeps` | Quitar de la lista. Tus archivos no se borran | Remove from the list. Your files are not deleted |
| `Page.ExclusionHint` | `Scout.App` | `PageExclusionHint` | Scout no busca en estas carpetas, aunque estén dentro de otra que sí. | Scout does not search in these folders, even inside one it does search. |
| `Page.NoFolders` | `Scout.App` | `PageNoFolders` | Todavía no hay carpetas. Añade una y Scout busca en sus documentos. | No folders yet. Add one and Scout searches its documents. |
| `Page.NoExclusions` | `Scout.App` | `PageNoExclusions` | No hay carpetas excluidas. | There are no excluded folders. |
| `Status.UpdateFiles` | `Scout.App` | `StatusUpdateFiles` | Actualizar | Update |
| `Status.Analyze` | `Scout.App` | `StatusAnalyze` | Analizar | Analyze |
| `Frames.Title` | `Scout.App` | `FramesTitle` | Fluidez: pantalla a {0} Hz · hilo de la ventana al {1} % | Smoothness: {0} Hz screen · window thread at {1} % |
| `Frames.Line` | `Scout.App` | `FramesLine` | {0}: {1} cuadros por segundo · 95 de cada 100 en {6} ms · {7} % pierden su turno · {2} % tarde · {3} tropiezos · el peor, {4} ms · {5} s | {0}: {1} frames per second · 95 in 100 within {6} ms · {7} % miss their turn · {2} % late · {3} stumbles · worst {4} ms · {5} s |
| `Frames.Glass` | `Scout.App` | `FramesGlass` | Cristal: el fondo llega en {0} ms, {1} cuadros · en reposo, {2} fondos nuevos en {3} s | Glass: the background arrives in {0} ms, {1} frames · at rest, {2} new backgrounds in {3} s |
| `Frames.None` | `Scout.App` | `FramesNone` | Fluidez: todavía sin datos | Smoothness: no data yet |
| `Log.Save` | `Scout.App` | `LogSave` | Guardar registro | Save log |
| `Log.SaveHint` | `Scout.App` | `LogSaveHint` | Cuánto tarda y cuánta memoria usa Scout. No lleva lo que escribes, dices o abres. | How long Scout takes and how much memory it uses. It has nothing of what you type, say or open. |
| `Log.Saved` | `Scout.App` | `LogSaved` | Registro guardado en Descargas | Log saved in Downloads |
| `Log.Show` | `Scout.App` | `LogShow` | Ver | Show |
| `Status.CopyReport` | `Scout.App` | `StatusCopyReport` | Copiar informe | Copy report |
| `Update.See` | `Scout.App` | `UpdateSee` | Ver | View |
| `Cleanup.SendMany` | `Scout.App` | `CleanupSendMany` | Mandar {0} archivos a la papelera | Move {0} files to the Recycle Bin |
| `Cleanup.SendOne` | `Scout.App` | `CleanupSendOne` | Mandar 1 archivo a la papelera | Move 1 file to the Recycle Bin |
| `Ask.RemoveModel` | `Scout.App` | `AskRemoveModel` | ¿Quitar {0}? | Remove {0}? |
| `Ask.RemoveModelAfter` | `Scout.App` | `AskRemoveModelAfter` | Se liberan {0}. Puedes descargarlo otra vez cuando quieras. | This frees {0}. You can download it again at any time. |
| `Ask.RemoveModelAction` | `Scout.App` | `AskRemoveModelAction` | Quitar modelo | Remove model |
| `Models.InUseNow` | `Scout.App` | `ModelsInUseNow` | En uso | In use |
| `Browser.EscapeHint` | `Scout.App` | `BrowserEscapeHint` | Esc vuelve a los resultados | Esc goes back to the results |
| `Browser.Secure` | `Scout.App` | `BrowserSecure` | Conexión segura | Secure connection |
| `Ask.ForgetLearning` | `Scout.App` | `AskForgetLearning` | ¿Olvidar lo que Scout aprendió de tus búsquedas? | Forget what Scout learned from your searches? |
| `Ask.ForgetLearningAfter` | `Scout.App` | `AskForgetLearningAfter` | Los resultados vuelven a su orden de siempre. Tus archivos y tus favoritos no se borran. | Results go back to their usual order. Your files and favorites are not deleted. |
| `Ask.ReplaceTimer` | `Scout.App` | `AskReplaceTimer` | ¿Empezar un temporizador de {0}? | Start a timer of {0}? |
| `Ask.ReplaceTimerAfter` | `Scout.App` | `AskReplaceTimerAfter` | Ya hay uno de {0} en marcha y este ocupa su lugar. | One of {0} is already running, and this one takes its place. |
| `Ask.ReplaceTimerAction` | `Scout.App` | `AskReplaceTimerAction` | Cambiar | Replace |
| `Ask.PageOff` | `Scout.App` | `AskPageOff` | ¿Apagar {0}? | Turn off {0}? |
| `Ask.PageOffAfter` | `Scout.App` | `AskPageOffAfter` | Se cierra su sesión en Scout. Si la enciendes otra vez, tendrás que entrar de nuevo. | Its session in Scout closes. If you turn it back on, you will have to sign in again. |
| `Ask.PageOffShared` | `Scout.App` | `AskPageOffShared` | Se cierra su sesión en Scout. La cuenta sigue abierta para {0}. | Its session in Scout closes. The account stays open for {0}. |
| `Ask.PageOffAction` | `Scout.App` | `AskPageOffAction` | Apagar | Turn off |
| `Status.Page` | `Scout.App` | `StatusPage` | Estado de Scout | Scout status |
| `Snapshot.Saved` | `Scout.App` | `SnapshotSaved` | Imagen guardada en Imágenes, carpeta Scout | Image saved in Pictures, Scout folder |
| `Snapshot.Failed` | `Scout.App` | `SnapshotFailed` | No se pudo guardar la imagen. Revisa que haya espacio en el disco. | The image could not be saved. Check that there is free disk space. |
| `Disk.Title` | `Scout.App` | `DiskTitle` | Lectura del disco | Disk reading |
| `Disk.Ready` | `Scout.App` | `DiskReady` | Conectada | Connected |
| `Disk.ReadyWhy` | `Scout.App` | `DiskReadyWhy` | Scout se entera de lo que cambia sin recorrer tus carpetas. | Scout learns what changes without going through your folders. |
| `Disk.ReadySome` | `Scout.App` | `DiskReadySome` | Scout se entera solo de lo que cambia. Algunas carpetas no lo permiten y las recorre, que tarda más. | Scout learns what changes on its own. Some folders do not allow it, so it goes through them, which takes longer. |
| `Disk.NoFolders` | `Scout.App` | `DiskNoFolders` | Sin carpetas | No folders |
| `Disk.NoFoldersWhy` | `Scout.App` | `DiskNoFoldersWhy` | Elige en qué carpetas busca Scout. | Choose which folders Scout searches. |
| `Disk.Compatible` | `Scout.App` | `DiskCompatible` | Funciona, un poco más lenta | Working, a bit slower |
| `Disk.CompatibleWhy` | `Scout.App` | `DiskCompatibleWhy` | Tus carpetas están en unidades que no avisan de los cambios, así que Scout las recorre. | Your folders are on drives that do not report changes, so Scout goes through them. |
| `Disk.Missing` | `Scout.App` | `DiskMissing` | Falta prepararla | Needs to be set up |
| `Disk.MissingWhy` | `Scout.App` | `DiskMissingWhy` | Windows te pedirá permiso una vez. Mientras tanto puedes buscar, pero Scout tarda más en ver los cambios. | Windows will ask for permission once. Meanwhile you can search, but Scout takes longer to see changes. |
| `Disk.Declined` | `Scout.App` | `DiskDeclined` | La última vez no se dio el permiso. | Permission was not given last time. |
| `Disk.NotReady` | `Scout.App` | `DiskNotReady` | La lectura del disco no está lista. Puedes buscar, pero Scout tarda más en ver los cambios. | Disk reading is not ready. You can search, but Scout takes longer to see changes. |
| `Disk.Repair` | `Scout.App` | `DiskRepair` | Necesita una reparación | Needs a repair |
| `Disk.Checking` | `Scout.App` | `DiskChecking` | Comprobando… | Checking… |
| `Disk.CheckingWhy` | `Scout.App` | `DiskCheckingWhy` | Puedes buscar mientras tanto. | You can search meanwhile. |
| `Disk.Preparing` | `Scout.App` | `DiskPreparing` | Preparando… | Setting up… |
| `Disk.PreparingWhy` | `Scout.App` | `DiskPreparingWhy` | Acepta el permiso de Windows si aparece. | Accept the Windows permission if it appears. |
| `Disk.PrepareAction` | `Scout.App` | `DiskPrepareAction` | Preparar | Set up |
| `Disk.RepairAction` | `Scout.App` | `DiskRepairAction` | Reparar | Repair |
| `Disk.Check` | `Scout.App` | `DiskCheck` | Comprobar la lectura del disco | Check disk reading |
| `Disk.Component` | `Scout.App` | `DiskComponent` | Instalar el componente de lectura | Install the reading component |
| `Disk.ComponentUpdate` | `Scout.App` | `DiskComponentUpdate` | Actualizar el componente de lectura | Update the reading component |
| `Updates.CheckShort` | `Scout.App` | `UpdatesCheckShort` | Buscar | Check |
| `Updates.Yours` | `Scout.App` | `UpdatesYours` | Tienes Scout {0}. | You have Scout {0}. |
| `Updates.IsOut` | `Scout.App` | `UpdatesIsOut` | Scout {0} está disponible | Scout {0} is available |
| `Updates.NotLooked` | `Scout.App` | `UpdatesNotLooked` | Busca si hay una versión nueva | Check for a new version |
| `Updates.NoChannel` | `Scout.App` | `UpdatesNoChannel` | Esta copia de Scout no busca actualizaciones | This copy of Scout does not check for updates |
| `Updates.CouldNot` | `Scout.App` | `UpdatesCouldNot` | No se pudo comprobar | Could not check |
| `Updates.CouldNotWhy` | `Scout.App` | `UpdatesCouldNotWhy` | Revisa tu conexión e inténtalo otra vez. Scout sigue funcionando. | Check your connection and try again. Scout keeps working. |
| `Updates.Promise` | `Scout.App` | `UpdatesPromise` | Scout te pregunta antes de instalar nada. Tus archivos, modelos y ajustes se conservan. | Scout asks before installing anything. Your files, models and settings are kept. |
| `Pending.Reading` | `Scout.App` | `PendingReading` | Revisando tus archivos… | Checking your files… |
| `Pending.Failed` | `Scout.App` | `PendingFailed` | No se pudo revisar la lista | The list could not be checked |
| `Pending.FailedWhy` | `Scout.App` | `PendingFailedWhy` | Tus archivos no cambian. Vuelve a entrar para intentarlo otra vez. | Your files are not changed. Open this again to retry. |
| `Pending.None` | `Scout.App` | `PendingNone` | No hay archivos pendientes | No pending files |
| `Pending.NoneWhy` | `Scout.App` | `PendingNoneWhy` | Scout ya leyó todo lo que puede leer. | Scout has read everything it can. |
| `Pending.One` | `Scout.App` | `PendingOne` | Un archivo por revisar | One file to look at |
| `Pending.Many` | `Scout.App` | `PendingMany` | {0} archivos por revisar | {0} files to look at |
| `Pending.ManyWhy` | `Scout.App` | `PendingManyWhy` | Los encuentras por su nombre. Falta leer lo que tienen dentro. | You can find them by name. What is inside them has not been read. |
| `Pending.More` | `Scout.App` | `PendingMore` | y {0} más | and {0} more |
| `Pending.GroupFailed` | `Scout.App` | `PendingGroupFailed` | No se pudieron leer | Could not be read |
| `Pending.GroupAccess` | `Scout.App` | `PendingGroupAccess` | Sin permiso para leerlos | No permission to read them |
| `Pending.GroupAway` | `Scout.App` | `PendingGroupAway` | No están disponibles ahora | Not available now |
| `Pending.GroupRetry` | `Scout.App` | `PendingGroupRetry` | Scout lo intentará otra vez | Scout will try again |
| `Pending.GroupWaiting` | `Scout.App` | `PendingGroupWaiting` | Esperan su turno | Waiting for their turn |
| `Pending.GroupKept` | `Scout.App` | `PendingGroupKept` | Se conserva lo último que se leyó | The last text read is kept |
| `Pending.GroupExcluded` | `Scout.App` | `PendingGroupExcluded` | Excluidos en Ajustes | Excluded in Settings |
| `FileStatus.Complete` | `Scout.App` | `FileStatusComplete` | Scout lee todo el texto de este archivo | Scout reads all the text in this file |
| `FileStatus.CompleteWhy` | `Scout.App` | `FileStatusCompleteWhy` | Lo encuentras por su nombre y por lo que dice. | You can find it by its name and by what it says. |
| `FileStatus.Partial` | `Scout.App` | `FileStatusPartial` | Scout lee una parte de este archivo | Scout reads part of this file |
| `FileStatus.PartialWhy` | `Scout.App` | `FileStatusPartialWhy` | Lo encuentras por su nombre y por esa parte. | You can find it by its name and by that part. |
| `FileStatus.Empty` | `Scout.App` | `FileStatusEmpty` | Este archivo no tiene texto que leer | This file has no text to read |
| `FileStatus.Unsupported` | `Scout.App` | `FileStatusUnsupported` | De este tipo de archivo no se lee el texto | Text is not read from this kind of file |
| `FileStatus.Skipped` | `Scout.App` | `FileStatusSkipped` | Scout no lee el texto de este archivo | Scout does not read the text in this file |
| `FileStatus.ByName` | `Scout.App` | `FileStatusByName` | Lo encuentras por su nombre. | You can find it by its name. |
| `FileStatus.Stale` | `Scout.App` | `FileStatusStale` | Scout tiene que leerlo otra vez | Scout has to read it again |
| `FileStatus.StaleWhy` | `Scout.App` | `FileStatusStaleWhy` | El archivo o la forma de leerlo cambió. Mientras tanto usa lo último que leyó. | The file or the way of reading it changed. Meanwhile it uses the last text it read. |
| `FileStatus.Waiting` | `Scout.App` | `FileStatusWaiting` | Scout todavía no lee este archivo | Scout has not read this file yet |
| `FileStatus.WaitingWhy` | `Scout.App` | `FileStatusWaitingWhy` | Ya lo encuentras por su nombre. El texto espera su turno. | You can already find it by its name. The text is waiting for its turn. |
| `FileStatus.Outside` | `Scout.App` | `FileStatusOutside` | Este archivo no está en la búsqueda | This file is not in the search |
| `FileStatus.OutsideWhy` | `Scout.App` | `FileStatusOutsideWhy` | Está fuera de tus carpetas o Scout aún no lo ha visto. | It is outside your folders or Scout has not seen it yet. |
| `FileStatus.Restricted` | `Scout.App` | `FileStatusRestricted` | Scout no puede leer este archivo | Scout cannot read this file |
| `FileStatus.RestrictedWhy` | `Scout.App` | `FileStatusRestrictedWhy` | Windows o tus carpetas elegidas no lo permiten. | Windows or your chosen folders do not allow it. |
| `FileStatus.Missing` | `Scout.App` | `FileStatusMissing` | El archivo ya no está ahí | The file is no longer there |
| `FileStatus.MissingWhy` | `Scout.App` | `FileStatusMissingWhy` | Se movió, cambió de nombre o se borró. | It was moved, renamed or deleted. |
| `FileStatus.Offline` | `Scout.App` | `FileStatusOffline` | El archivo no está disponible ahora | The file is not available now |
| `FileStatus.OfflineWhy` | `Scout.App` | `FileStatusOfflineWhy` | Su unidad está desconectada o el archivo no está descargado. Scout no lo descarga. | Its drive is disconnected or the file is not downloaded. Scout does not download it. |
| `FileStatus.NotFile` | `Scout.App` | `FileStatusNotFile` | Aquí no hay un archivo que revisar | There is no file to check here |
| `FileStatus.NotFileWhy` | `Scout.App` | `FileStatusNotFileWhy` | Solo se puede revisar un archivo a la vez. | Only one file can be checked at a time. |
| `FileStatus.TooLong` | `Scout.App` | `FileStatusTooLong` | Es muy largo y se lee solo el principio. | It is very long, so only the beginning is read. |
| `FileStatus.TooManyPages` | `Scout.App` | `FileStatusTooManyPages` | Tiene muchas páginas y se leen solo las primeras. | It has many pages, so only the first ones are read. |
| `FileStatus.TooBig` | `Scout.App` | `FileStatusTooBig` | Pesa más de lo que Scout lee. Lo encuentras por su nombre. | It is larger than Scout reads. You can find it by its name. |
| `FileStatus.NoText` | `Scout.App` | `FileStatusNoText` | No se encontró texto dentro del documento. | No text was found inside the document. |
| `FileStatus.Binary` | `Scout.App` | `FileStatusBinary` | Por dentro no es texto. Lo encuentras por su nombre. | It is not text inside. You can find it by its name. |
| `FileStatus.Failed` | `Scout.App` | `FileStatusFailed` | No se pudo revisar el archivo. Inténtalo otra vez. | The file could not be checked. Try again. |
| `Legacy.NtfsTitle` | `Scout.App` | `LegacyNtfsTitle` | Núcleo de indexación NTFS | NTFS indexing core |
| `Legacy.NtfsMenu` | `Scout.App` | `LegacyNtfsMenu` | Indexación rápida NTFS… | Fast NTFS indexing… |
| `Result.Gone` | `Scout.App` | `ResultGone` | No se encontró en ese lugar. Puede haberse movido o borrado. | It was not found there. It may have been moved or deleted. |
| `Storage.Left` | `Scout.App` | `StorageLeft` | Quedan {0} libres | {0} free |
| `Storage.LeftOf` | `Scout.App` | `StorageLeftOf` | de {0} en el disco {1} | of {0} on drive {1} |
| `Storage.DriveUnknown` | `Scout.App` | `StorageDriveUnknown` | No se pudo leer este disco | This drive could not be read |
| `Storage.CleanTitle` | `Scout.App` | `StorageCleanTitle` | Libera espacio | Free up space |
| `Storage.CleanWhy` | `Scout.App` | `StorageCleanWhy` | Revisa los archivos temporales y elige cuáles quitar. Van a la papelera. | Look through the temporary files and choose which to remove. They go to the Recycle Bin. |
| `Storage.MoreKinds` | `Scout.App` | `StorageMoreKinds` | Ver {0} más | Show {0} more |
| `Storage.SomeLeft` | `Scout.App` | `StorageSomeLeft` | Faltó revisar una parte del disco. | Part of the drive was not checked. |
| `Storage.UsedAndFree` | `Scout.App` | `StorageUsedAndFree` | {0} usados · {1} libres | {0} used · {1} free |
| `Storage.ProgramsNote` | `Scout.App` | `StorageProgramsNote` | El tamaño es el que informa cada programa y puede no ser exacto. | The size is the one each program reports and may not be exact. |
| `Cleanup.Intro` | `Scout.App` | `CleanupIntro` | Elige qué quieres quitar. Va a la papelera y puedes recuperarlo. | Choose what to remove. It goes to the Recycle Bin and you can get it back. |
| `Cleanup.Protects` | `Scout.App` | `CleanupProtects` | Qué no se toca | What is never touched |
| `Cleanup.Bin` | `Scout.App` | `CleanupBin` | Abrir la papelera | Open the Recycle Bin |
| `Cleanup.Nothing` | `Scout.App` | `CleanupNothing` | No hay nada que quitar. | There is nothing to remove. |
| `Cleanup.FoundOne` | `Scout.App` | `CleanupFoundOne` | 1 archivo, {0} | 1 file, {0} |
| `Cleanup.Found` | `Scout.App` | `CleanupFound` | {0} archivos, {1} en total | {0} files, {1} in total |
| `Favorite.Removed` | `Scout.App` | `FavoriteRemoved` | Quitado de favoritos. | Removed from favorites. |
| `Suggestion.Hidden` | `Scout.App` | `SuggestionHidden` | Scout ya no lo sugiere. | Scout no longer suggests it. |
| `Undo.Failed` | `Scout.App` | `UndoFailed` | No se pudo deshacer. | It could not be undone. |
| `Edit.Cut` | `Scout.App` | `EditCut` | Cortar | Cut |
| `Edit.Paste` | `Scout.App` | `EditPaste` | Pegar | Paste |
| `Edit.SelectAll` | `Scout.App` | `EditSelectAll` | Seleccionar todo | Select all |
| `Empty.NothingWith` | `Scout.App` | `EmptyNothingWith` | Nada con “{0}”. | Nothing with “{0}”. |
| `Empty.Meant` | `Scout.App` | `EmptyMeant` | ¿Buscas “{0}”? | Did you mean “{0}”? |
| `Storage.Duplicates` | `Scout.App` | `StorageDuplicates` | Buscar archivos repetidos | Find repeated files |
| `Storage.Clutter` | `Scout.App` | `StorageClutter` | Buscar lo que ya no usas | Find what you no longer use |
| `Ask.Unify` | `Scout.App` | `AskUnify` | ¿Guardar una sola vez {0} archivos repetidos? | Keep {0} repeated files only once? |
| `Ask.UnifyAfter` | `Scout.App` | `AskUnifyAfter` | Se liberan {0}. Los archivos siguen en su lugar, pero comparten el mismo contenido: si cambias uno, cambian los demás. | This frees {0}. The files stay where they are but share the same content: changing one changes the others. |
| `Ask.UnifyAction` | `Scout.App` | `AskUnifyAction` | Guardar una vez | Keep once |
| `Repeated.Title` | `Scout.App` | `RepeatedTitle` | Archivos repetidos | Repeated files |
| `Repeated.Intro` | `Scout.App` | `RepeatedIntro` | Son copias idénticas. Mándalas a la papelera, o guarda el contenido una sola vez y deja cada archivo en su lugar. | These are identical copies. Move them to the Recycle Bin, or keep the content once and leave each file where it is. |
| `Repeated.Reading` | `Scout.App` | `RepeatedReading` | Buscando copias idénticas en tus carpetas… | Looking for identical copies in your folders… |
| `Repeated.Nothing` | `Scout.App` | `RepeatedNothing` | No hay archivos repetidos. | There are no repeated files. |
| `Repeated.Keeps` | `Scout.App` | `RepeatedKeeps` | Se queda el de {0} | The one in {0} stays |
| `Repeated.UnifyMany` | `Scout.App` | `RepeatedUnifyMany` | Guardar una sola vez ({0}) | Keep only once ({0}) |
| `Repeated.Unifying` | `Scout.App` | `RepeatedUnifying` | Dejando un solo contenido para las copias… | Leaving one content for the copies… |
| `Repeated.Unified` | `Scout.App` | `RepeatedUnified` | {0} archivos ya comparten su contenido. Se liberaron {1}. | {0} files now share their content. {1} freed. |
| `Repeated.Skipped` | `Scout.App` | `RepeatedSkipped` | {0} se quedaron como estaban. | {0} were left as they were. |
| `Clutter.Title` | `Scout.App` | `ClutterTitle` | Lo que ya no usas | What you no longer use |
| `Clutter.Intro` | `Scout.App` | `ClutterIntro` | Temporales, registros, instaladores viejos y carpetas vacías. Tú eliges qué va a la papelera. | Temporary files, logs, old installers and empty folders. You choose what goes to the Recycle Bin. |
| `Clutter.Reading` | `Scout.App` | `ClutterReading` | Buscando lo que ya no usas en tus carpetas… | Looking for what you no longer use in your folders… |
| `Clutter.Found` | `Scout.App` | `ClutterFound` | {0} elementos, {1} en total | {0} items, {1} in total |
| `Clutter.FoundOne` | `Scout.App` | `ClutterFoundOne` | 1 elemento, {0} | 1 item, {0} |
| `Clutter.Partial` | `Scout.App` | `ClutterPartial` | Hay más por revisar: la búsqueda se detuvo para no tardar. | There is more to look at: the search stopped so as not to take long. |
| `Clutter.Failed` | `Scout.App` | `ClutterFailed` | No se pudo terminar la búsqueda. No se ha borrado nada. | The search could not finish. Nothing was deleted. |
| `Clutter.SelectAll` | `Scout.App` | `ClutterSelectAll` | Elegir todo | Choose all |
| `Clutter.Again` | `Scout.App` | `ClutterAgain` | Buscar otra vez | Search again |
| `Clutter.Send` | `Scout.App` | `ClutterSend` | Mandar a la papelera ({0}) | Move to the Recycle Bin ({0}) |
| `Clutter.Sent` | `Scout.App` | `ClutterSent` | {0} a la papelera, {1} en total. | {0} to the Recycle Bin, {1} in total. |
| `Clutter.KindTemporary` | `Scout.App` | `ClutterKindTemporary` | Temporal | Temporary |
| `Clutter.KindLog` | `Scout.App` | `ClutterKindLog` | Registro | Log |
| `Clutter.KindInstaller` | `Scout.App` | `ClutterKindInstaller` | Instalador o comprimido | Installer or archive |
| `Clutter.KindBuild` | `Scout.App` | `ClutterKindBuild` | Se vuelve a crear al compilar | Created again when building |
| `Clutter.KindExtracted` | `Scout.App` | `ClutterKindExtracted` | Comprimido que ya abriste | Archive already extracted |
| `Clutter.KindEmpty` | `Scout.App` | `ClutterKindEmpty` | Carpeta vacía | Empty folder |
| `Clutter.KindOther` | `Scout.App` | `ClutterKindOther` | Sin uso | Not in use |
| `NowPlaying.Nothing` | `Scout.App` | `NowPlayingNothing` | No hay música sonando. | No music is playing. |
| `Results.One` | `Scout.App` | `ResultsOne` | 1 resultado. | 1 result. |
| `Results.Many` | `Scout.App` | `ResultsMany` | {0} resultados. | {0} results. |
| `Settings.GlassPreview` | `Scout.App` | `SettingsGlassPreview` | Así se ve | How it looks |
| `Settings.GlassPreviewHint` | `Scout.App` | `SettingsGlassPreviewHint` | La barra sobre un fondo de ejemplo. Cambia al mover lo de abajo. | The bar over a sample background. It changes as you move what is below. |
| `Account.None` | `Scout.App` | `AccountNone` | Sin sesión | Not signed in |
| `Account.In` | `Scout.App` | `AccountIn` | Con sesión | Signed in |
| `Account.Opened` | `Scout.App` | `AccountOpened` | Ya la abriste | Already opened |
| `Account.Refused` | `Scout.App` | `AccountRefused` | No te dejó entrar | It did not let you in |
| `Account.SignIn` | `Scout.App` | `AccountSignIn` | Iniciar sesión | Sign in |
| `Account.SignOut` | `Scout.App` | `AccountSignOut` | Cerrar sesión | Sign out |
| `Account.Open` | `Scout.App` | `AccountOpen` | Abrir | Open |
| `Account.Retry` | `Scout.App` | `AccountRetry` | Reintentar | Retry |
| `Account.Private` | `Scout.App` | `AccountPrivate` | Scout no ve tu contraseña | Scout does not see your password |
| `Account.Blocked` | `Scout.App` | `AccountBlocked` | ¿No te deja entrar? | Not letting you in? |
| `Account.Outside` | `Scout.App` | `AccountOutside` | Abrir en tu navegador | Open in your browser |
| `Account.RefusedTitle` | `Scout.App` | `AccountRefusedTitle` | {0} no te dejó entrar aquí | {0} did not let you in here |
| `Account.RefusedDetail` | `Scout.App` | `AccountRefusedDetail` | Algunos servicios no aceptan navegadores dentro de otra app. Puedes usarlo en tu navegador de siempre. | Some services do not accept browsers inside another app. You can use it in your usual browser. |
| `Account.RefusedCalendar` | `Scout.App` | `AccountRefusedCalendar` | Para ver tu siguiente cita aquí, pega el enlace de tu calendario en Ajustes. | To see your next appointment here, paste the link of your calendar in Settings. |
| `Account.AskOut` | `Scout.App` | `AccountAskOut` | ¿Cerrar la sesión de {0}? | Sign out of {0}? |
| `Account.AskOutAfter` | `Scout.App` | `AccountAskOutAfter` | Para volver a usarla en Scout tendrás que entrar de nuevo. | To use it in Scout again you will have to sign in. |
| `Account.AskOutToo` | `Scout.App` | `AccountAskOutToo` | También se cierra la de {0}, porque usan la misma cuenta. | {0} is signed out too, because they use the same account. |
| `Account.AskOutBrowser` | `Scout.App` | `AccountAskOutBrowser` | También se cierra en el navegador de Scout. | It is signed out in the browser of Scout too. |
| `Account.OutFailed` | `Scout.App` | `AccountOutFailed` | No se pudo cerrar la sesión de {0}. Inténtalo otra vez. | {0} could not be signed out. Try again. |
| `Services.Title` | `Scout.App` | `ServicesTitle` | Tus servicios | Your services |
| `Services.Why` | `Scout.App` | `ServicesWhy` | Lo haces una vez y quedan listos en tus widgets. Scout nunca ve tu contraseña. | You do it once and they are ready in your widgets. Scout never sees your password. |
| `Services.Where` | `Scout.App` | `ServicesWhere` | Siempre está en Ajustes, Widgets | It is always in Settings, Widgets |
| `Permission.Copied` | `Scout.App` | `PermissionCopied` | ¿Dejar que {0} lea lo que copiaste? | Let {0} read what you copied? |
| `Permission.CopiedAfter` | `Scout.App` | `PermissionCopiedAfter` | Podrá leer lo que tengas copiado cada vez que lo abras. Scout recuerda tu respuesta. | It will be able to read what you have copied whenever you open it. Scout remembers your answer. |
| `Permission.Notices` | `Scout.App` | `PermissionNotices` | ¿Dejar que {0} te mande avisos? | Let {0} send you notices? |
| `Permission.NoticesAfter` | `Scout.App` | `PermissionNoticesAfter` | Scout recuerda tu respuesta para esta página. | Scout remembers your answer for this page. |
| `Permission.Allow` | `Scout.App` | `PermissionAllow` | Permitir | Allow |
| `Permission.Refuse` | `Scout.App` | `PermissionRefuse` | No permitir | Do not allow |
| `Settings.Permissions` | `Scout.App` | `SettingsPermissions` | Permisos de las páginas | Page permissions |
| `Settings.PermissionsHint` | `Scout.App` | `SettingsPermissionsHint` | Lo que contestaste cuando una página te lo pidió. Puedes cambiarlo cuando quieras. | What you answered when a page asked. You can change it whenever you want. |
| `Settings.PermissionsNone` | `Scout.App` | `SettingsPermissionsNone` | Ninguna página ha pedido leer lo que copiaste ni mandarte avisos. | No page has asked to read what you copied or to send you notices. |
| `Settings.PermissionCopied` | `Scout.App` | `SettingsPermissionCopied` | Leer lo copiado | Read copied |
| `Settings.PermissionAgain` | `Scout.App` | `SettingsPermissionAgain` | Volver a preguntar | Ask again |
| `NowPlaying.Seek` | `Scout.App` | `NowPlayingSeek` | Avance de la canción | Song position |
| `NowPlaying.TimeOf` | `Scout.App` | `NowPlayingTimeOf` | {0} de {1} | {0} of {1} |
| `NowPlaying.SeekRefused` | `Scout.App` | `NowPlayingSeekRefused` | Esta aplicación no dejó mover la canción. | This app did not let the song be moved. |
| `Search.Completion` | `Scout.App` | `SearchCompletion` | Tabulador o flecha derecha para completar: {0} | Tab or right arrow to complete: {0} |
| `Voice.Volume` | `Scout.App` | `VoiceVolume` | Volumen al {0} % | Volume at {0}% |
| `Voice.Brightness` | `Scout.App` | `VoiceBrightness` | Brillo al {0} % | Brightness at {0}% |
| `Voice.NoVolume` | `Scout.App` | `VoiceNoVolume` | No se pudo cambiar el volumen | Could not change the volume |
| `Voice.NoBrightness` | `Scout.App` | `VoiceNoBrightness` | No se pudo cambiar el brillo | Could not change the brightness |
| `Voice.NoApplication` | `Scout.App` | `VoiceNoApplication` | No encontré «{0}» entre tus aplicaciones | «{0}» is not among your applications |
| `Voice.Muted` | `Scout.App` | `VoiceMuted` | Sonido silenciado | Sound muted |
| `Voice.Sounding` | `Scout.App` | `VoiceSounding` | Sonido activado | Sound on |
| `Voice.NothingPlaying` | `Scout.App` | `VoiceNothingPlaying` | No hay nada sonando | Nothing is playing |
| `Voice.Paused` | `Scout.App` | `VoicePaused` | Música en pausa | Music paused |
| `Voice.Playing` | `Scout.App` | `VoicePlaying` | Música en marcha | Music playing |
| `Voice.Next` | `Scout.App` | `VoiceNext` | Siguiente canción | Next song |
| `Voice.Previous` | `Scout.App` | `VoicePrevious` | Canción anterior | Previous song |
| `Voice.Hotspot` | `Scout.App` | `VoiceHotspot` | Punto de acceso | Hotspot |
| `Voice.ClipboardCleared` | `Scout.App` | `VoiceClipboardCleared` | Portapapeles vacío | Clipboard cleared |
| `Voice.NoDelete` | `Scout.App` | `VoiceNoDelete` | Scout no borra archivos por voz | Scout does not delete files by voice |
| `Voice.NoSend` | `Scout.App` | `VoiceNoSend` | Scout no manda mensajes por voz | Scout does not send messages by voice |
| `Page.Leave` | `Scout.App` | `PageLeave` | ¿Salir de {0}? | Leave {0}? |
| `Page.LeaveAfter` | `Scout.App` | `PageLeaveAfter` | Puede que no se guarde lo que estabas haciendo ahí. | What you were doing there may not be saved. |
| `Page.LeaveAction` | `Scout.App` | `PageLeaveAction` | Salir | Leave |
| `Page.Stay` | `Scout.App` | `PageStay` | Quedarme | Stay |
| `Page.Says` | `Scout.App` | `PageSays` | {0} dice | {0} says |
| `Page.Accept` | `Scout.App` | `PageAccept` | Aceptar | OK |
| `Empty.InFilter` | `Scout.App` | `EmptyInFilter` | Nada en {0}. | Nothing in {0}. |
| `Empty.Elsewhere` | `Scout.App` | `EmptyElsewhere` | Hay {0} en {1}. | There are {0} in {1}. |
| `Empty.ElsewhereOne` | `Scout.App` | `EmptyElsewhereOne` | Hay 1 en {0}. | There is 1 in {0}. |
| `Empty.ElsewhereMany` | `Scout.App` | `EmptyElsewhereMany` | Hay más de {0} en {1}. | There are more than {0} in {1}. |
| `Empty.SeeThem` | `Scout.App` | `EmptySeeThem` | Ver los {0} | See all {0} |
| `Empty.SeeIt` | `Scout.App` | `EmptySeeIt` | Verlo | See it |
| `Empty.SeeMany` | `Scout.App` | `EmptySeeMany` | Verlos | See them |
| `Group.Opened` | `Scout.App` | `GroupOpened` | Lo último que abriste | Last opened |
| `Group.MostUsed` | `Scout.App` | `GroupMostUsed` | Lo que más usas | Most used |
| `Opened.Now` | `Scout.App` | `OpenedNow` | hace un momento | just now |
| `Opened.Minutes` | `Scout.App` | `OpenedMinutes` | hace {0} min | {0} min ago |
| `Opened.Hours` | `Scout.App` | `OpenedHours` | hace {0} h | {0} h ago |
| `Opened.Yesterday` | `Scout.App` | `OpenedYesterday` | ayer | yesterday |
| `Opened.Days` | `Scout.App` | `OpenedDays` | hace {0} días | {0} days ago |
| `Opened.Clear` | `Scout.App` | `OpenedClear` | Borrar todo | Clear all |
| `Opened.Cleared` | `Scout.App` | `OpenedCleared` | Lista borrada | List cleared |
| `Settings.Opened` | `Scout.App` | `SettingsOpened` | Lo último que abriste | Last opened |
| `Settings.Opened.Hint` | `Scout.App` | `SettingsOpenedHint` | Aparece al bajar con la flecha sin escribir nada. Se guarda solo en este equipo. | Shows when you press the Down arrow without typing. It stays on this computer. |
| `Ask.ClearCopied` | `Scout.App` | `AskClearCopied` | ¿Vaciar los {0} textos que copiaste? | Clear the {0} texts you copied? |
| `Ask.ClearCopiedOne` | `Scout.App` | `AskClearCopiedOne` | ¿Vaciar el texto que copiaste? | Clear the text you copied? |
| `Ask.ClearCopied.After` | `Scout.App` | `AskClearCopiedAfter` | Se borran de esta lista y no se pueden recuperar. | They are deleted from this list and cannot be recovered. |
| `Ask.ClearCopied.AfterOne` | `Scout.App` | `AskClearCopiedAfterOne` | Se borra de esta lista y no se puede recuperar. | It is deleted from this list and cannot be recovered. |
| `Ask.ClearCopied.Action` | `Scout.App` | `AskClearCopiedAction` | Vaciar lo copiado | Clear what I copied |
| `Copied.Removed` | `Scout.App` | `CopiedRemoved` | Texto quitado | Text removed |
| `Shortcut.ShiftKey` | `Scout.App` | `ShortcutShiftKey` | Mayús | Shift |
| `Shortcut.Actions` | `Scout.App` | `ShortcutActions` | Menú de acciones | Actions menu |
| `Shortcut.Talk` | `Scout.App` | `ShortcutTalk` | Hablarle a Scout | Talk to Scout |
| `Shortcut.TalkHint` | `Scout.App` | `ShortcutTalkHint` | Escucha sin que digas «Hey Scout». | It listens without you saying “Hey Scout”. |
| `Shortcut.PreviewName` | `Scout.App` | `ShortcutPreviewName` | Vista previa | Preview |
| `Shortcut.RevealName` | `Scout.App` | `ShortcutRevealName` | Mostrar en su carpeta | Show in its folder |
| `Shortcut.CopyName` | `Scout.App` | `ShortcutCopyName` | Copiar la ruta | Copy the path |
| `Shortcut.InformationName` | `Scout.App` | `ShortcutInformationName` | Información | Information |
| `Shortcut.ElevateName` | `Scout.App` | `ShortcutElevateName` | Abrir como administrador | Open as administrator |
| `Shortcut.ToggleHint` | `Scout.App` | `ShortcutToggleHint` | Abrir o cerrar. | Open or close. |
| `Shortcut.SettingsHint` | `Scout.App` | `ShortcutSettingsHint` | Abrir la configuración de Scout. | Open the settings of Scout. |
| `Shortcut.ActionsHint` | `Scout.App` | `ShortcutActionsHint` | Lo que se puede hacer con un resultado o con Scout. | What can be done with a result or with Scout. |
| `Shortcut.PreviewHint` | `Scout.App` | `ShortcutPreviewHint` | Verlo sin abrirlo. | See it without opening it. |
| `Shortcut.RevealHint` | `Scout.App` | `ShortcutRevealHint` | Abrir el lugar donde está guardado. | Open the place where it is kept. |
| `Shortcut.CopyHint` | `Scout.App` | `ShortcutCopyHint` | Copiar dónde está, o su enlace. | Copy where it is, or its link. |
| `Shortcut.InformationHint` | `Scout.App` | `ShortcutInformationHint` | Tamaño, fecha y lugar. | Size, date and place. |
| `Shortcut.ElevateHint` | `Scout.App` | `ShortcutElevateHint` | Solo para aplicaciones. | Only for applications. |
| `Shortcut.Mine` | `Scout.App` | `ShortcutMine` | Agregar comandos | Add commands |
| `Shortcut.MineHint` | `Scout.App` | `ShortcutMineHint` | Agrega uno y ponle sus teclas. A una aplicación o un archivo se le ponen al anclarlo. | Add one and give it its keys. An application or a file gets them when you pin it. |
| `Shortcut.Add` | `Scout.App` | `ShortcutAdd` | Agregar un comando | Add a command |
| `Shortcut.Remove` | `Scout.App` | `ShortcutRemove` | Quitar {0} | Remove {0} |
| `Shortcut.Timer` | `Scout.App` | `ShortcutTimer` | Temporizador | Timer |
| `Shortcut.OpenPage` | `Scout.App` | `ShortcutOpenPage` | Abrir {0} | Open {0} |
| `Shortcut.Restore` | `Scout.App` | `ShortcutRestore` | Atajos de fábrica | Original shortcuts |
| `Shortcut.RestoreHint` | `Scout.App` | `ShortcutRestoreHint` | Devuelve los de Scout. Tus comandos se quedan. | Brings back the ones of Scout. Your commands stay. |
| `Shortcut.RestoreAction` | `Scout.App` | `ShortcutRestoreAction` | Restaurar | Restore |
| `Shortcut.OnlyInScout` | `Scout.App` | `ShortcutOnlyInScout` | Solo en Scout | Only in Scout |
| `Shortcut.Everywhere` | `Scout.App` | `ShortcutEverywhere` | En todo Windows | All of Windows |
| `Shortcut.Press` | `Scout.App` | `ShortcutPress` | Presiona las teclas | Press the keys |
| `Shortcut.None` | `Scout.App` | `ShortcutNone` | Sin atajo | No shortcut |
| `Shortcut.Taken` | `Scout.App` | `ShortcutTaken` | {0} ya es de «{1}». | {0} already belongs to “{1}”. |
| `Shortcut.TakenFavorite` | `Scout.App` | `ShortcutTakenFavorite` | {0} ya es de tu favorito «{1}». | {0} already belongs to your favorite “{1}”. |
| `Shortcut.Swap` | `Scout.App` | `ShortcutSwap` | Intercambiarlos | Swap them |
| `Shortcut.Writes` | `Scout.App` | `ShortcutWrites` | Esa tecla sirve para escribir. Súmale Ctrl o Alt. | That key is for writing. Add Ctrl or Alt. |
| `Shortcut.Reserved` | `Scout.App` | `ShortcutReserved` | {0} ya tiene un uso fijo. Elige otra. | {0} already has a fixed use. Choose another one. |
| `Shortcut.WritesSymbols` | `Scout.App` | `ShortcutWritesSymbols` | Ctrl Alt con una letra escribe símbolos, como @. Elige otra. | Ctrl Alt with a letter writes symbols, such as @. Choose another one. |
| `Shortcut.Unsupported` | `Scout.App` | `ShortcutUnsupported` | Usa una letra, un número, Espacio, Enter o F1 a F12. | Use a letter, a number, Space, Enter or F1 to F12. |
| `Shortcut.TakesFromOthers` | `Scout.App` | `ShortcutTakesFromOthers` | {0} dejará de servir en tus otros programas. Con Mayús no se la quitas a casi ninguno. | {0} will stop working in your other programs. With Shift, almost none of them loses it. |
| `Shortcut.NotEverywhere` | `Scout.App` | `ShortcutNotEverywhere` | Para usarlo en todo Windows, ponle Ctrl o Alt con una letra, un número, Espacio o F1 a F11. | To use it in all of Windows, give it Ctrl or Alt with a letter, a number, Space or F1 to F11. |
| `Shortcut.Busy` | `Scout.App` | `ShortcutBusy` | Otra aplicación ya usa {0}. Con Scout abierto sí responde. | Another application already uses {0}. It still answers with Scout open. |
| `Group.InScout` | `Scout.App` | `GroupInScout` | Con Scout abierto | With Scout open |
| `Group.OnResult` | `Scout.App` | `GroupOnResult` | Con un resultado elegido | With a chosen result |
| `Group.MyCommands` | `Scout.App` | `GroupMyCommands` | Tus comandos | Your commands |
| `Group.Restore` | `Scout.App` | `GroupRestore` | Volver al inicio | Start over |
<!-- END_TRANSLATION_INDEX -->
