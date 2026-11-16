using System.Globalization;

namespace Scout.Core;

// Product chrome only. File contents, paths, Windows-provided names and engine
// diagnostics are never passed through an automatic translation mechanism.
public static partial class ScoutLocalization
{
    public static string NormalizeLanguage(string? value)=>value is "en" or "en-US"?"en-US":"es-MX";
    public static string DisplayName(string? value)=>NormalizeLanguage(value)=="en-US"?"English (US)":"Español (México)";
    static readonly Dictionary<string,(string Es,string En)> catalog=new(StringComparer.Ordinal)
    {
        ["Search.Placeholder"]=("Busca apps, archivos o comandos…","Search apps, files or commands…"),
        ["Search.Accessible"]=("Buscar apps, archivos o comandos","Search apps, files or commands"),
        ["Window.MoveHint"]=("Arrastra para mover Scout · Alt + arrastrar desde cualquier zona","Drag to move Scout · Alt + drag from anywhere"),
        ["Window.Move"]=("Mover ventana","Move window"),
        ["Window.BackHint"]=("Volver · Escape","Back · Escape"),["Window.Back"]=("Volver","Back"),
        ["Search.Mode"]=("Tipo de búsqueda","Search mode"),["Mode.All"]=("Todo","All"),["Mode.Favorites"]=("Favoritos","Favorites"),
        ["Mode.Apps"]=("Apps","Apps"),["Mode.Files"]=("Archivos","Files"),["Mode.System"]=("Sistema","System"),["Mode.Web"]=("Internet","Internet"),["Mode.Semantic"]=("Semántica","Semantic"),
        ["Settings.Options"]=("Opciones de Scout","Scout options"),["Window.HideHint"]=("Ocultar · Escape","Hide · Escape"),["Window.Hide"]=("Ocultar Scout","Hide Scout"),
        ["Search.Project"]=("Proyecto","Project"),["Search.AllFolders"]=("Todas las carpetas","All folders"),
        ["Empty.Title"]=("No se encontraron coincidencias locales","No local matches found"),["Empty.Searching"]=("Buscando coincidencias locales…","Searching for local matches…"),
        ["Empty.IndexUnavailable"]=("Índice local no disponible","Local index unavailable"),["Empty.Hint"]=("Prueba otro término o busca en Internet.","Try another term or search the web."),
        ["Empty.IndexHint"]=("El índice local aún no está disponible. Puedes buscar en Internet.","The local index is not available yet. You can search the web."),
        ["Empty.PendingHint"]=("Hay contenido pendiente de comprobar. Puedes buscar por nombre, revisar las carpetas incluidas en Estado o buscar en Internet.","Some content is still pending. Search by name, review included folders in Status, or search the web."),
        ["Empty.ScopeHint"]=("Prueba otro término, revisa las carpetas incluidas en Estado o busca en Internet.","Try another term, review included folders in Status, or search the web."),
        ["Search.Web"]=("Buscar en Internet","Search the web"),["Search.Google"]=("Buscar «{0}» en Google","Search Google for “{0}”"),
        ["Browser.Return"]=("Volver al lanzador","Back to launcher"),["Browser.ResultsHint"]=("Volver a los resultados · Escape","Back to results · Escape"),
        ["Browser.Previous"]=("Página anterior","Previous page"),["Browser.ReloadPage"]=("Recargar página","Reload page"),["Browser.Reload"]=("Recargar","Reload"),
        ["Browser.Address"]=("Dirección web","Web address"),["Browser.External"]=("Abrir en navegador habitual","Open in default browser"),
        ["Browser.AccountHint"]=("Para usar tu cuenta, abre esta página en tu navegador habitual.","To use your account, open this page in your default browser."),
        ["Browser.Initial"]=("Google integrado · Para iniciar sesión, usa Mi navegador","Built-in Google · To sign in, use your default browser"),
        ["Browser.Ready"]=("Google integrado · El acceso a tu cuenta requiere tu navegador habitual.","Built-in Google · Use your default browser to access your account."),
        ["Browser.Blocked"]=("Enlace externo bloqueado. Usa Mi navegador si necesitas abrir otra aplicación.","External link blocked. Use your default browser to open another application."),
        ["Browser.LoadError"]=("No se pudo cargar la página: {0}","Could not load the page: {0}"),["Browser.InitError"]=("No se pudo iniciar WebView2: {0}","Could not start WebView2: {0}"),
        ["Footer.ProgressHint"]=("Progreso y diagnóstico: doble clic. Arrastra para mover Scout","Progress and diagnostics: double-click. Drag to move Scout"),
        ["Footer.DiagnosticsHint"]=("Progreso y diagnóstico: doble clic.","Progress and diagnostics: double-click."),
        ["Footer.Searching"]=("Consultando por significado…","Searching by meaning…"),["Footer.Web"]=("Internet integrado","Built-in browser"),
        ["Footer.Paused"]=("Indexación pausada · detalles en Estado","Indexing paused · details in Status"),["Footer.Preparing"]=("Preparando índice local…","Preparing local index…"),
        ["Footer.Count"]=("{0:N0} archivos · {1}","{0:N0} files · {1}"),["Footer.ShortcutBusy"]=("Atajo ocupado: usa la bandeja","Shortcut unavailable: use the tray"),["Footer.NtfsPending"]=("NTFS pendiente","NTFS pending"),
        ["Action.Run"]=("Ejecutar","Run"),["Action.Search"]=("Buscar","Search"),["Action.Open"]=("Abrir","Open"),["Action.OpenEnter"]=("Abrir  ↵","Open  ↵"),["Action.Actions"]=("Acciones","Actions"),
        ["Actions.Close"]=("Cerrar acciones","Close actions"),["Actions.SearchHint"]=("Buscar acciones…","Search actions…"),["Actions.Search"]=("Buscar acciones","Search actions"),
        ["Actions.Keyboard"]=("Escribe para filtrar · Flechas para elegir · Enter para ejecutar · Escape para cerrar","Type to filter · Arrows to select · Enter to run · Escape to close"),
        ["Actions.Available"]=("Acciones disponibles","Available actions"),["Actions.EmptyAccessible"]=("Sin acciones coincidentes","No matching actions"),["Actions.Empty"]=("No hay acciones que coincidan","No matching actions"),["Actions.EmptyHint"]=("Prueba otra palabra o borra el filtro.","Try another word or clear the filter."),
        ["Tray.Title"]=("Scout · Bandeja","Scout · Tray"),["Tray.Description"]=("Lanzador y búsqueda local","Launcher and local search"),["Tray.Open"]=("Abrir Scout","Open Scout"),
        ["Tray.Diagnostics"]=("Progreso y diagnóstico","Progress and diagnostics"),["Tray.Storage"]=("Almacenamiento","Storage"),["Tray.Favorites"]=("Gestionar favoritos…","Manage favorites…"),
        ["Tray.Appearance"]=("Apariencia y atajo…","Appearance and shortcut…"),["Tray.Folders"]=("Carpetas de proyectos…","Project folders…"),
        ["Tray.Updating"]=("Actualizando índice…","Updating index…"),["Tray.Update"]=("Actualizar índice","Update index"),["Tray.SemanticIndex"]=("Indexar por significado","Index by meaning"),
        ["Tray.CancelSemantic"]=("Cancelar tarea semántica","Cancel semantic task"),["Tray.ReleaseModel"]=("Liberar modelo de memoria","Unload model from memory"),
        ["Tray.ModelBusy"]=("Cancela o espera la tarea semántica antes de liberar el modelo.","Cancel or wait for the semantic task before unloading the model."),
        ["Tray.Count"]=("Scout {0} · {1:N0} archivos","Scout {0} · {1:N0} files"),["About.Title"]=("Acerca de Scout","About Scout"),["Tray.Exit"]=("Salir de Scout","Exit Scout"),
        ["About.Done"]=("Listo","Done"),["About.Description"]=("Lanzador y búsqueda local para Windows.\n\nArchivos, aplicaciones y acciones en un mismo buscador.\nBúsqueda por significado con EmbeddingGemma 2 opcional.\n\nVersión {0} · desarrollo sin firma de editor.","Launcher and local search for Windows.\n\nFiles, applications and actions in one search box.\nOptional semantic search with EmbeddingGemma 2.\n\nVersion {0} · development build without publisher signing."),
        ["Kind.Settings"]=("Configuración","Settings"),["Kind.Application"]=("Aplicación","Application"),["Kind.Command"]=("Comando","Command"),["Kind.File"]=("Archivo","File"),["Kind.Folder"]=("Carpeta","Folder"),
        ["Group.Pinned"]=("Fijados","Pinned"),["Group.AutomaticFavorites"]=("Frecuentes","Frequent"),["Group.Suggestions"]=("Sugerencias","Suggestions"),["Group.Applications"]=("Aplicaciones","Applications"),["Group.Commands"]=("Comandos","Commands"),
        ["Group.Documents"]=("Documentos","Documents"),["Group.Audio"]=("Audio y video","Audio and video"),["Group.Text"]=("Coincidencias de texto","Text matches"),
        ["Menu.EditFavorite"]=("Editar favorito…","Edit favorite…"),["Menu.PinFavorite"]=("Fijar en favoritos…","Pin to favorites…"),["Menu.Personalize"]=("Personalizar","Customize"),
        ["Menu.HideSuggestion"]=("Ocultar sugerencia automática","Hide automatic suggestion"),["Menu.RemoveFavorite"]=("Quitar de favoritos","Remove from favorites"),["Menu.Preview"]=("Vista previa","Preview"),
        ["Menu.Result"]=("Resultado","Result"),["Menu.OpenRun"]=("Abrir / ejecutar","Open / run"),["Menu.Location"]=("Mostrar ubicación","Show location"),["Menu.Information"]=("Ver información","View information"),
        ["Menu.IndexState"]=("Estado de indexación","Indexing status"),["Menu.CopyPath"]=("Copiar ruta","Copy path"),["Menu.ForgetQuery"]=("Olvidar esta consulta","Forget this query"),["Menu.Privacy"]=("Privacidad","Privacy"),
        ["Menu.General"]=("General","General"),["Menu.Diagnostics"]=("Progreso y diagnóstico…","Progress and diagnostics…"),["Menu.Storage"]=("Almacenamiento…","Storage…"),["Menu.Preferences"]=("Preferencias · Apariencia y atajo…","Preferences · Appearance and shortcut…"),
        ["Menu.Center"]=("Centrar ventana","Center window"),["Menu.Index"]=("Índice","Index"),["Menu.Ntfs"]=("Indexación rápida NTFS…","Fast NTFS indexing…"),["Menu.Resume"]=("Reanudar indexación","Resume indexing"),["Menu.Pause"]=("Pausar indexación","Pause indexing"),
        ["Menu.RefreshApps"]=("Actualizar lista de apps","Refresh app list"),["Menu.ResumeSemantic"]=("Reanudar semántica","Resume semantic task"),["Menu.PauseSemantic"]=("Pausar semántica","Pause semantic task"),["Menu.OptionsTitle"]=("Scout · Opciones","Scout · Options"),["Menu.ActionsTitle"]=("Scout · Acciones","Scout · Actions"),
        ["Settings.Language"]=("Idioma de la interfaz","Interface language"),["Settings.LanguageHint"]=("El idioma elegido se conserva al actualizar Scout.","Your selected language is preserved when Scout is updated."),
        ["Settings.Appearance"]=("Apariencia","Appearance"),["Settings.Semantic"]=("Semántica","Semantic"),["Settings.Identity"]=("Identidad","Identity"),
        ["Settings.Theme"]=("Tema","Theme"),["Settings.ThemeHint"]=("Elige claro, oscuro o el tema de Windows.","Choose light, dark, or the Windows theme."),
        ["Settings.Light"]=("Claro","Light"),["Settings.Dark"]=("Oscuro","Dark"),["Settings.System"]=("Sistema","System"),
        ["Settings.Font"]=("Tipografía","Typeface"),["Settings.FontHint"]=("Fuente para la interfaz de Scout.","Font for the Scout interface."),
        ["Settings.Transparency"]=("Transparencia","Transparency"),["Settings.TransparencyHint"]=("Cristal y efectos de transparencia en Windows 11.","Glass and transparency effects in Windows 11."),
        ["Settings.Tint"]=("Oscurecimiento","Glass tint"),["Settings.TintHint"]=("Cuánto se oscurece el cristal de la interfaz.","How much tint is applied to the interface glass."),
        ["Settings.Back"]=("Volver","Back"),["Settings.Done"]=("Listo  ↵","Done  ↵"),["Settings.Retry"]=("Reintentar","Retry"),
        ["Settings.Filter"]=("Buscar en ajustes…","Search settings…"),["Settings.Empty"]=("No hay ajustes que coincidan.","No matching settings."),
        ["Settings.AutoSave"]=("Cambios automáticos","Changes saved automatically"),["Settings.Saved"]=("✓ Guardado","✓ Saved"),["Settings.SaveFailed"]=("No se pudo guardar","Could not save"),
        ["Settings.Monitor"]=("Monitor de apertura","Opening monitor"),["Settings.MainMonitor"]=("Principal","Primary"),["Settings.PreviousMonitor"]=("Anterior","Previous"),
        ["Settings.Icons"]=("Iconos de controles","Control icons"),["Settings.ImageLanguage"]=("Idioma del texto en imágenes","Image text language"),["Settings.Auto"]=("Automático","Automatic"),
        ["Settings.Meaning"]=("Búsqueda por significado","Search by meaning"),["Settings.Ocr"]=("Leer texto de imágenes","Read image text"),["Settings.PdfOcr"]=("OCR selectivo de páginas PDF","Selective PDF page OCR"),
        ["Settings.Media"]=("Contenido multimedia","Multimedia content"),["Settings.Audio"]=("Transcribir audio","Transcribe audio"),["Settings.Engine"]=("Motor","Engine"),
        ["Settings.NativeDevice"]=("Dispositivo del motor nativo","Native engine device"),["Settings.FP32"]=("Dispositivo FP32","FP32 device"),["Settings.Scope"]=("Alcance del siguiente plan","Next plan scope"),
        ["Settings.Processing"]=("Procesamiento","Processing"),["Settings.All"]=("Todo","All"),["Settings.Documents"]=("Documentos","Documents"),["Settings.Balanced"]=("Equilibrado","Balanced"),["Settings.Economy"]=("Economico","Economy"),["Settings.Performance"]=("Máximo rendimiento","Maximum performance"),
        ["Settings.Color"]=("Color de Scout","Scout color"),["Settings.Mascot"]=("Mascota de Scout","Scout mascot"),["Settings.Paths"]=("Rutas efectivas del motor","Effective engine paths"),
        ["Updates.Title"]=("Actualizaciones","Updates"),["Updates.Check"]=("Buscar actualizaciones","Check for updates"),["Updates.Now"]=("Comprobar ahora","Check now"),
        ["Updates.Notify"]=("Avisar","Notify me"),["Updates.PreferenceHint"]=("Scout avisa; tú decides cuándo instalar.","Scout notifies you; you choose when to install."),
        ["Updates.PrivacyHint"]=("Instalador público; tus archivos permanecen en tu PC.","Public installer; your files stay on your PC."),
        ["Updates.Notice"]=("Scout {0} está disponible. Abre el aviso para revisar la versión.","Scout {0} is available. Open this notice to review the release."),
        ["Updates.Policy"]=("Avisar y pedir confirmación antes de actualizar. El instalador será público y el código seguirá privado. Las actualizaciones conservarán tus archivos, índices, modelos y preferencias.","Notify and request confirmation before updating. The installer will be public and source code will remain private. Updates will preserve your files, indexes, models, and preferences."),
        ["Updates.Unconfigured"]=("El canal público todavía no está configurado. Scout no puede comprobar nuevas versiones hasta que se publique y verifique la fuente de distribución.","The public channel is not configured yet. Scout cannot check for new versions until the distribution source is published and verified."),
        ["Updates.Checking"]=("Comprobando versiones…","Checking for updates…"),["Updates.Current"]=("No hay actualizaciones publicadas para tu versión en este canal.","No updates are currently offered for your version on this channel."),
        ["Updates.Available"]=("Scout {0} está disponible. Puedes revisar los detalles de la versión.","Scout {0} is available. You can review the release details."),
        ["Updates.Failed"]=("No se pudo comprobar la versión. Puedes reintentar; Scout sigue disponible.","Could not check for updates. You can retry; Scout remains available."),
        ["Updates.Ready"]=("Puedes comprobar si hay una nueva versión.","You can check for a new version."),["Updates.OpenRelease"]=("Ver versión publicada","View published release"),["Updates.OpenFailed"]=("No se pudo abrir la página.","Could not open the page."),
        ["Settings.Motion"]=("Movimiento","Motion"),["Settings.MotionHint"]=("Animaciones y transiciones de la interfaz.","Interface animations and transitions."),
        ["Settings.MonitorHint"]=("Dónde aparece Scout al abrirlo.","Where Scout appears when opened."),
        ["Settings.WindowsKey"]=("Tecla Windows","Windows key"),["Settings.WindowsKeyHint"]=("Usar Windows sola para mostrar Scout.","Press the Windows key alone to show Scout."),
        ["Settings.Shortcut"]=("Atajo alternativo","Alternate shortcut"),["Settings.ShortcutHint"]=("Pulsa modificadores y una tecla para cambiarlo.","Press modifiers and a key to change it."),
        ["Settings.Startup"]=("Inicio automático","Start with Windows"),["Settings.StartupHint"]=("Iniciar Scout al entrar en Windows.","Start Scout when you sign in to Windows."),
        ["Settings.Ntfs"]=("Núcleo de indexación NTFS","NTFS indexing core"),["Settings.NtfsHint"]=("Componente integrado de Scout para MFT/USN. Consulta su estado o completa su autorización.","Scout's integrated MFT/USN component. Check its status or complete authorization."),
        ["Settings.Configure"]=("Configurar…","Configure…"),["Settings.Compact"]=("Barra compacta","Compact bar"),["Settings.CompactHint"]=("Abrir Scout como barra de búsqueda.","Open Scout as a search bar."),
        ["Settings.Favorites"]=("Favoritos automáticos","Automatic favorites"),["Settings.FavoritesHint"]=("Aprender de las aperturas realizadas desde Scout.","Learn from items opened through Scout."),
        ["Settings.Learning"]=("Recordar mis elecciones de búsqueda","Remember my search choices"),["Settings.LearningHint"]=("Guarda consultas y archivos elegidos sólo en este equipo, hasta 90 días. Desactivarlo borra este aprendizaje; la telemetría no guarda consultas.","Store queries and selected files only on this computer for up to 90 days. Turning this off deletes that learning; telemetry does not store queries."),
        ["Settings.LocalSearch"]=("Preferencias de búsqueda locales","Local search preferences"),["Settings.LocalSearchHint"]=("Elimina las asociaciones guardadas entre consultas y archivos.","Delete saved associations between queries and files."),["Settings.Forget"]=("Olvidar aprendizaje","Forget learning"),
        ["Settings.Scroll"]=("Desplazamiento suavizado","Smooth scrolling"),["Settings.ScrollHint"]=("Suavizar el recorrido de listas y paneles.","Smooth scrolling in lists and panels."),["Settings.IconHint"]=("Estilo de los botones y las acciones.","Style of buttons and actions."),
        ["Settings.MeaningHint"]=("Procesar los documentos localmente en tu PC.","Process documents locally on your PC."),
        ["Settings.OcrHint"]=("OCR local de imágenes y PDF sin texto. La siguiente actualización procesa los formatos pendientes con límites de páginas y tamaño.","Local OCR for images and PDFs without text. The next index refresh processes pending formats within page and size limits."),
        ["Settings.PdfOcrHint"]=("Reconocer páginas escaneadas y zonas de imagen de PDF mixtos; conserva texto, página y región sin reprocesar páginas confirmadas.","Recognize scanned pages and image regions in mixed PDFs; retain text, page, and region without reprocessing confirmed pages."),
        ["Settings.OcrMissing"]=("No hay idiomas OCR instalados en Windows.","No OCR languages are installed in Windows."),["Settings.OcrLanguageHint"]=("Usar un idioma ya instalado en Windows.","Use a language already installed in Windows."),
        ["Settings.MediaHint"]=("Buscar imágenes, páginas PDF, audio y frames de video con EmbeddingGemma 2. Requiere el motor nativo y sus componentes instalados; Indexar por significado incorpora los medios.","Search images, PDF pages, audio, and video frames with EmbeddingGemma 2. Requires the native engine and its installed components; semantic indexing incorporates media."),
        ["Settings.AudioHint"]=("Canal complementario para texto literal. Requiere los motores de transcripción locales configurados.","Additional channel for literal text. Requires configured local transcription engines."),
        ["Settings.EngineHint"]=("El nativo crea su propio índice. El progreso FP32 se conserva para volver al motor anterior.","The native engine creates its own index. FP32 progress is retained so you can return to the previous engine."),
        ["Settings.NativeOnlyHint"]=("Esta edición usa llama.cpp. Los índices FP32 anteriores se conservan; continuarlos requiere la compilación de referencia.","This edition uses llama.cpp. Previous FP32 indexes are retained; continuing them requires the reference build."),
        ["Settings.NativeDeviceHint"]=("Auto usa una GPU dedicada compatible con corriente y CPU en batería. Auto con integrada permite una GPU integrada al desconectar; también puedes elegir un dispositivo fijo.","Auto uses a compatible dedicated GPU on AC power and CPU on battery. Auto with integrated GPU allows an integrated GPU on battery; you can also choose a fixed device."),
        ["Settings.IntegratedAuto"]=("Auto con integrada","Auto with integrated GPU"),["Settings.Integrated"]=("Integrada","Integrated GPU"),
        ["Settings.Runtime"]=("Ejecutable nativo","Native executable"),["Settings.Model"]=("Modelo nativo","Native model"),
        ["Settings.RuntimeHint"]=("Vacío: detectar el runtime instalado. Si no está instalado, indica su ruta absoluta; la búsqueda de nombres y texto sigue disponible.","Leave empty to detect the installed runtime. If absent, specify its absolute path; name and text search remain available."),
        ["Settings.ModelHint"]=("Vacío: detectar el modelo GGUF Q8 instalado. No se descarga automáticamente; no es necesario para buscar nombres y texto.","Leave empty to detect the installed GGUF Q8 model. It is not downloaded automatically and is not needed for name and text search."),
        ["Settings.PathsHint"]=("Detectar archivos no confirma que el motor funcione. La verificación se realiza al usarlo.","Detecting files does not confirm that the engine works. It is verified when used."),
        ["Settings.FP32Hint"]=("Sólo para PyTorch FP32. Con llama.cpp usa Dispositivo del motor nativo. En FP32, Auto usa NVIDIA con corriente y CPU en batería; CUDA fuerza NVIDIA.","Only for PyTorch FP32. For llama.cpp use Native engine device. In FP32, Auto uses NVIDIA on AC power and CPU on battery; CUDA forces NVIDIA."),
        ["Settings.ScopeHint"]=("Documentos omite código y datos. Los cambios se guardan para las siguientes tareas.","Documents excludes code and data. Changes are saved for subsequent tasks."),
        ["Settings.ProcessingHint"]=("Se aplica a las siguientes tareas. Máximo rendimiento calibra los lotes de FP32; llama.cpp conserva su límite de tokens por entrada.","Applies to subsequent tasks. Maximum performance calibrates FP32 batches; llama.cpp retains its per-input token limit."),
        ["Settings.ColorHint"]=("Se aplica a la mascota, las ventanas, la bandeja y los accesos.","Applies to the mascot, windows, tray, and shortcuts."),["Settings.MascotHint"]=("El mismo símbolo en toda la aplicación.","The same symbol throughout the application."),
    };
    static ScoutLocalization() => AddSurfaceStrings(catalog);
    static partial void AddSurfaceStrings(Dictionary<string,(string Es,string En)> strings);
    public static IReadOnlyDictionary<string,string> Strings(string? language)
    {bool english=NormalizeLanguage(language)=="en-US";return catalog.ToDictionary(pair=>pair.Key,pair=>english?pair.Value.En:pair.Value.Es,StringComparer.Ordinal);}
    public static string Get(string key,string? language,params object[] arguments)
    {
        var entry=catalog.TryGetValue(key,out var value)?value:throw new KeyNotFoundException("Missing UI string: "+key);
        string text=NormalizeLanguage(language)=="en-US"?entry.En:entry.Es;
        return arguments.Length==0?text:string.Format(CultureInfo.GetCultureInfo(NormalizeLanguage(language)),text,arguments);
    }
    public static string TranslateLabel(string label,string? language)
    {
        if(NormalizeLanguage(language)!="en-US")return label;
        if(label.StartsWith("Windows · ",StringComparison.Ordinal))return "Windows · "+TranslateLabel(label[10..],language);
        foreach(var entry in catalog.Values)if(entry.Es==label)return entry.En;
        return label;
    }
}
