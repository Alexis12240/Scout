using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;
internal sealed class PreferencesWindow : InternalPageWindow
{
    internal Action? CaptureStarted,CaptureEnded,Changed;
    internal Action? OpenNtfs,ForgetQueryPreferences,OpenUpdates;
    internal Action<string>? SectionChanged;
    internal uint Modifiers,VirtualKey;
    internal string Typeface,Device,Scope,SemanticMode,MonitorMode,IconPack,BrandShape,BrandColor,SelectedTheme,UILanguage,UpdateMode;
    internal string Backend,NativeDevice,NativeRuntimePath,NativeModelPath;
    internal MediaOptions Media;
    readonly List<Control> engineControls=new();
    readonly List<Action> restoreEngineControls=new();
    readonly List<Action> restoreMediaControls=new();
    readonly Dictionary<Control,object?> engineTooltips=new();
    bool engineBusy;
    ComboBox? referenceDeviceChoice;
    bool restoringEngine;
    internal bool Smooth,Semantic,Backdrop,UseWindowsKey,Startup,Compact,AutoFavorites,Animations,QueryLearning;
    internal int Tint;
    readonly DispatcherTimer saveTimer=new(){Interval=TimeSpan.FromMilliseconds(200)};
    readonly Button retrySave=new(){Content="Reintentar",Margin=new Thickness(8,0,0,0),Visibility=Visibility.Collapsed};
    readonly TextBlock saveStatus=new(){Text="Cambios automáticos",FontSize=11,VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock empty=new(){Text="No hay ajustes que coincidan.",Margin=new Thickness(4,24,4,24)};
    readonly TextBlock saveError=new(){TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new Thickness(2,0,2,10),Visibility=Visibility.Collapsed};
    readonly TextBlock nativePathStatus=new(){Text="Consulta el estado para verificar el motor. La búsqueda de nombres y texto no lo necesita.",TextWrapping=TextWrapping.Wrap,MaxWidth=235,FontSize=11};
    readonly TextBlock backdropFeedback=new(){TextWrapping=TextWrapping.Wrap,FontSize=11,Margin=new Thickness(0,4,0,0),Visibility=Visibility.Collapsed};
    bool backdropRequested,backdropEffective;
    string backdropReason="";
    readonly TextBox filter=new(){Name="SettingsFilter",ToolTip="Buscar en ajustes",Margin=new Thickness(0,4,0,12)};
    readonly StackPanel rows=new();
    readonly List<(string Section,string Search,FrameworkElement Row)> entries=new();
    readonly Dictionary<string,Button> sections=new();
    readonly List<ComboBox> choices=new();
    readonly Dictionary<FrameworkElement,string> accessibleNames=new();
    static readonly string[] SectionNames={"General","Apariencia","Semántica","Almacenamiento","Identidad"};
    readonly Func<FrameworkElement>? storageFactory;
    readonly HashSet<FrameworkElement> hiddenRows=new();
    FrameworkElement? storageContent;
    Expander? advancedEngine;
    string resolvedRuntime="",resolvedModel="";
    string? resolvedError;
    readonly List<FrameworkElement> advancedEngineRows=new();
    Action? updateMascot;
    TextBox? shortcutEditor;
    string section;bool pending,lastSaveSucceeded=true;
    internal PreferencesWindow(ScoutSettings settings,string initialSection="General",string[]? ocrLanguages=null,Func<FrameworkElement>? storageContentFactory=null)
    {
        storageFactory=storageContentFactory;
        // Snapshot all sections before creating controls. An edit must never
        // overwrite another section with an uninitialized field's default.
        Modifiers=settings.HotkeyModifiers;VirtualKey=settings.HotkeyKey;
        Typeface=settings.Typeface;Device=settings.SemanticDevice;Scope=settings.SemanticScope;SemanticMode=settings.SemanticMode;
        MonitorMode=settings.MonitorMode;IconPack=settings.IconPack;BrandShape="Scout";BrandColor=settings.BrandColor;SelectedTheme=settings.ThemeMode;UILanguage=ScoutLocalization.NormalizeLanguage(settings.UILanguage);UpdateMode=settings.UpdateCheckMode;
        Backend=settings.SemanticBackend;NativeDevice=settings.SemanticNativeDevice;NativeRuntimePath=settings.SemanticNativeRuntimePath;NativeModelPath=settings.SemanticNativeModelPath;
        Media=System.Text.Json.JsonSerializer.Deserialize<MediaOptions>(System.Text.Json.JsonSerializer.Serialize(settings.Media))??new();
        Smooth=settings.SmoothScrolling;Semantic=settings.SemanticEnabled;Backdrop=settings.UseBackdrop;UseWindowsKey=settings.UseWindowsKey;
        Startup=settings.StartWithWindows;Compact=settings.CompactLauncher;AutoFavorites=settings.AutomaticFavorites;QueryLearning=settings.QueryLearningEnabled;Animations=settings.UseAnimations;Tint=settings.BackdropTint;
        section=SectionNames.Contains(initialSection)?initialSection:"General";
        Style=(Style)Application.Current.FindResource("ScoutWindow");Title="Scout · "+section;Width=760;Height=620;MinWidth=600;MinHeight=420;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(14,2,14,8)};Content=root;
        var footer=new Grid{Margin=new Thickness(0,14,0,0)};footer.ColumnDefinitions.Add(new());footer.ColumnDefinitions.Add(new(){Width=GridLength.Auto});DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var state=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        var esc=new TextBlock{Text="Esc",FontSize=11,Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center};esc.SetResourceReference(TextBlock.ForegroundProperty,"Muted");state.Children.Add(esc);
        var back=new Button{Content="Volver",Padding=new Thickness(4,5,8,5)};back.Click+=(_,_)=>Finish();state.Children.Add(back);saveStatus.SetResourceReference(TextBlock.ForegroundProperty,"Muted");footer.Children.Add(state);
        var done=new Button{Content="Listo  ↵",MinWidth=108,IsDefault=true};done.SetResourceReference(StyleProperty,"PrimaryButton");done.Click+=(_,_)=>Finish();Grid.SetColumn(done,1);footer.Children.Add(done);
        var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var navigationLine=new DockPanel{Margin=new Thickness(0,0,0,8)};top.Children.Add(navigationLine);
        var stateChip=new Border{Child=saveStatus,Padding=new Thickness(8,5,8,5),CornerRadius=new CornerRadius(8),BorderThickness=new Thickness(1),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)};stateChip.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");DockPanel.SetDock(stateChip,Dock.Right);navigationLine.Children.Add(stateChip);
        var navigation=new WrapPanel();navigationLine.Children.Add(navigation);
        foreach(var name in SectionNames)
        {
            var button=new Button{Content=name,Padding=new Thickness(10,6,10,6),Margin=new Thickness(0,0,5,0)};
            button.Click+=(_,_)=>SelectSection(name);sections.Add(name,button);navigation.Children.Add(button);
        }
        AutomationProperties.SetName(filter,UiText.TranslateLabel("Buscar en ajustes"));accessibleNames[filter]="Buscar en ajustes";filter.ToolTip=UiText.TranslateLabel("Buscar en ajustes");filter.Padding=new Thickness(34,9,10,9);var searchLine=new Grid();top.Children.Add(searchLine);searchLine.Children.Add(filter);
        var searchIcon=new TextBlock{Text="\uE721",FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=14,Margin=new Thickness(12,4,0,12),VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};searchIcon.SetResourceReference(TextBlock.ForegroundProperty,"Muted");searchLine.Children.Add(searchIcon);
        // Align with the native text origin: padding + border + TextBoxView's
        // two-DIP editing inset, rather than compensating with duplicate padding.
        var hint=new TextBlock{Name="SettingsFilterHint",Text="Buscar en ajustes…",Margin=new Thickness(37,4,10,12),VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};hint.SetResourceReference(TextBlock.ForegroundProperty,"Muted");searchLine.Children.Add(hint);filter.TextChanged+=(_,_)=>hint.Visibility=filter.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        saveError.SetResourceReference(TextBlock.ForegroundProperty,"Ink");top.Children.Add(saveError);
        retrySave.Click+=(_,_)=>{pending=true;Flush();};state.Children.Add(retrySave);
        root.Children.Add(new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        Choice("General","Idioma de la interfaz","El idioma elegido se conserva al actualizar Scout.","\uE774",new[]{"Español (México)","English (US)"},UILanguage=="en-US"?"English (US)":"Español (México)",value=>UILanguage=value=="English (US)"?"en-US":"es-MX");
        Choice("Apariencia","Tema","Elige claro, oscuro o el tema de Windows.","\uE790",new[]{"Sistema","Claro","Oscuro"},SelectedTheme,value=>SelectedTheme=value);
        Choice("General","Actualizaciones","Scout avisa; tú decides cuándo instalar.","\uE895",new[]{"Avisar","Manual"},UpdateMode=="Manual"?"Manual":"Avisar",value=>UpdateMode=value=="Manual"?"Manual":"Notify");
        var updates=new Button{Content=UiText.TranslateLabel("Comprobar ahora"),MinWidth=150};updates.Click+=(_,_)=>{Flush();OpenUpdates?.Invoke();};Row("General","Buscar actualizaciones","Instalador público; tus archivos permanecen en tu PC.","\uE895",updates);
        Choice("Apariencia","Tipografía","Fuente para la interfaz de Scout.","Aa",new[]{"Inter","Segoe UI","Arial"},Typeface,value=>Typeface=value);
        Toggle("Apariencia","Transparencia","Cristal y efectos de transparencia en Windows 11.","\uE790",Backdrop,value=>Backdrop=value,backdropFeedback);
        var tintPanel=new Grid{Width=300};tintPanel.ColumnDefinitions.Add(new());tintPanel.ColumnDefinitions.Add(new(){Width=new GridLength(45)});
        var tint=new Slider{Name="BackdropTint",Minimum=30,Maximum=85,Value=Math.Clamp(Tint,30,85),TickFrequency=1,IsSnapToTickEnabled=true,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,0)};tint.SetResourceReference(StyleProperty,"ModernSlider");tintPanel.Children.Add(tint);
        var percent=new TextBlock{Text=$"{tint.Value:F0}%",VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right};Grid.SetColumn(percent,1);tintPanel.Children.Add(percent);
        Row("Apariencia","Oscurecimiento","Cuánto se oscurece el cristal de la interfaz.","\uE706",tintPanel,"cristal opacidad fondo");AutomationProperties.SetName(tint,"Oscurecimiento del cristal");
        tint.ValueChanged+=(_,_)=>{Tint=(int)tint.Value;percent.Text=$"{Tint}%";MarkChanged(true);};
        Toggle("Apariencia","Movimiento","Animaciones y transiciones de la interfaz.","\uE768",Animations,value=>Animations=value);
        Choice("General","Monitor de apertura","Dónde aparece Scout al abrirlo.","\uE7F4",new[]{"Cursor","Principal","Anterior"},MonitorMode,value=>MonitorMode=value);
        Toggle("General","Tecla Windows","Usar Windows sola para mostrar Scout.","\uE782",UseWindowsKey,value=>UseWindowsKey=value);
        var shortcut=new TextBox{Name="HotkeyCapture",Text=Hotkeys.Describe(Modifiers,VirtualKey,UiText.Language),IsReadOnly=true,MinWidth=190,VerticalContentAlignment=VerticalAlignment.Center};
        shortcutEditor=shortcut;
        Row("General","Atajo alternativo","Pulsa modificadores y una tecla para cambiarlo.","\uE765",shortcut,"teclado acceso rapido");
        shortcut.GotKeyboardFocus+=(_,_)=>CaptureStarted?.Invoke();shortcut.LostKeyboardFocus+=(_,_)=>CaptureEnded?.Invoke();
        shortcut.PreviewKeyDown+=(_,e)=>
        {
            var key=e.Key==Key.System?e.SystemKey:e.Key;if(key==Key.Escape){e.Handled=true;shortcut.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));return;}e.Handled=true;
            if(key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)return;
            uint native=0;if((Keyboard.Modifiers&ModifierKeys.Alt)!=0)native|=1;if((Keyboard.Modifiers&ModifierKeys.Control)!=0)native|=2;if((Keyboard.Modifiers&ModifierKeys.Shift)!=0)native|=4;if((Keyboard.Modifiers&ModifierKeys.Windows)!=0)native|=8;
            uint vk=(uint)KeyInterop.VirtualKeyFromKey(key);if(!Hotkeys.Valid(native,vk)){shortcut.ToolTip="Usa modificadores + letra, número, Espacio o F1–F11.";return;}
            Modifiers=native;VirtualKey=vk;shortcut.Text=Hotkeys.Describe(native,vk,UiText.Language);MarkChanged();
        };
        Toggle("General","Inicio automático","Iniciar Scout al entrar en Windows.","\uE72D",Startup,value=>Startup=value);
        var ntfs=new Button{Content="Configurar…",MinWidth=112};
        ntfs.Click+=(_,_)=>{Flush();OpenNtfs?.Invoke();};
        Row("General","Núcleo de indexación NTFS","Componente integrado de Scout para MFT/USN. Consulta su estado o completa su autorización.","\uE8B7",ntfs,"MFT USN permisos disco");
        Toggle("General","Barra compacta","Abrir Scout como barra de búsqueda.","\uE721",Compact,value=>Compact=value);
        Toggle("General","Favoritos automáticos","Aprender de las aperturas realizadas desde Scout.","\uE734",AutoFavorites,value=>AutoFavorites=value);
        Toggle("General","Recordar mis elecciones de búsqueda","Guarda consultas y archivos elegidos sólo en este equipo, hasta 90 días. Desactivarlo borra este aprendizaje; la telemetría no guarda consultas.","\uE734",QueryLearning,value=>QueryLearning=value);
        var forgetQueries=new Button{Content="Olvidar aprendizaje",MinWidth=150};forgetQueries.Click+=(_,_)=>ForgetQueryPreferences?.Invoke();
        Row("General","Preferencias de búsqueda locales","Elimina las asociaciones guardadas entre consultas y archivos.","\uE8BB",forgetQueries,"privacidad historial consultas olvidar");
        Toggle("General","Desplazamiento suavizado","Suavizar el recorrido de listas y paneles.","\uE8CB",Smooth,value=>Smooth=value);
        Choice("General","Iconos de controles","Estilo de los botones y las acciones.","\uE8A9",new[]{"Lucide","Tabler"},IconPack,value=>IconPack=value);
        Toggle("Semántica","Búsqueda por significado","Procesar los documentos localmente en tu PC.","\uE8D4",Semantic,value=>Semantic=value);
        Toggle("Semántica","Leer texto de imágenes","OCR local de imágenes y PDF sin texto. La siguiente actualización procesa los formatos pendientes con límites de páginas y tamaño.","\uE8B9",Media.OcrEnabled,value=>Media.OcrEnabled=value);
        Toggle("Semántica","OCR selectivo de páginas PDF","Reconocer páginas escaneadas y zonas de imagen de PDF mixtos; conserva texto, página y región sin reprocesar páginas confirmadas.","\uE8B9",Media.PdfSelectiveOcrEnabled,value=>Media.PdfSelectiveOcrEnabled=value);
        var languages=ocrLanguages??Array.Empty<string>();
        Choice("Semántica","Idioma del texto en imágenes",languages.Length==0?"No hay idiomas OCR instalados en Windows.":"Usar un idioma ya instalado en Windows.","\uE8C1",new[]{"Automático"}.Concat(languages).ToArray(),Media.OcrLanguage.Length==0?"Automático":Media.OcrLanguage,value=>Media.OcrLanguage=value=="Automático"?"":value);
        Toggle("Semántica","Contenido multimedia","Buscar imágenes, páginas PDF, audio y frames de video con EmbeddingGemma 2. Requiere el motor nativo y sus componentes instalados; Indexar por significado incorpora los medios.","\uE8B9",Media.NativeMultimodalEnabled,value=>Media.NativeMultimodalEnabled=value);
        Toggle("Semántica","Transcribir audio","Canal complementario para texto literal. Requiere los motores de transcripción locales configurados.","\uE720",Media.AsrEnabled,value=>Media.AsrEnabled=value);
        var backend=Choice("Semántica","Motor",SemanticEngineSession.ReferenceAvailable?"El nativo crea su propio índice. El progreso FP32 se conserva para volver al motor anterior.":"Esta edición usa llama.cpp. Los índices FP32 anteriores se conservan; continuarlos requiere la compilación de referencia.","\uE945",SemanticEngineSession.ReferenceAvailable||Backend!="LlamaCpp"?new[]{"PyTorch FP32","llama.cpp Q8 · experimental"}:new[]{"llama.cpp Q8 · experimental"},Backend=="LlamaCpp"?"llama.cpp Q8 · experimental":"PyTorch FP32",value=>Backend=value.StartsWith("llama.cpp",StringComparison.Ordinal)?"LlamaCpp":"Pytorch");engineControls.Add(backend);
        restoreEngineControls.Add(()=>backend.SelectedItem=Backend=="LlamaCpp"?"llama.cpp Q8 · experimental":"PyTorch FP32");
        bool nativeOnly=!SemanticEngineSession.ReferenceAvailable&&Backend=="LlamaCpp";
        if(nativeOnly)
        {
            HideEngineRow(backend);
            Row("Semántica","Motor","Motor local instalado. Las rutas personalizadas están en la configuración avanzada.","\uE945",new TextBlock{Text="llama.cpp · GGUF Q8",TextWrapping=TextWrapping.Wrap,MaxWidth=235});
        }
        var nativeDevice=Choice("Semántica","Dispositivo del motor nativo","Auto usa una GPU dedicada compatible con corriente y CPU en batería. Auto con integrada permite una GPU integrada al desconectar; también puedes elegir un dispositivo fijo.","\uE7F4",new[]{"Auto","Auto con integrada","GPU","NVIDIA","Integrada","CPU"},NativeDevice,value=>NativeDevice=value);engineControls.Add(nativeDevice);restoreEngineControls.Add(()=>nativeDevice.SelectedItem=NativeDevice);
        TextBox EnginePath(string title,string detail,string value,Action<string> assign)
        {
            var input=new TextBox{Text=value,Width=235,ToolTip=UiText.TranslateLabel(detail)};Row("Semántica",title,detail,"\uE8B7",input);engineControls.Add(input);
            var hint=new TextBlock{IsHitTestVisible=false,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right,Width=211,Margin=new Thickness(0,0,12,0),Visibility=value.Length==0?Visibility.Visible:Visibility.Collapsed};
            UiText.BindLabel(hint,TextBlock.TextProperty,"Detección automática");hint.SetResourceReference(TextBlock.ForegroundProperty,"Muted");Grid.SetColumn(hint,2);((Grid)input.Parent).Children.Add(hint);
            input.TextChanged+=(_,_)=>{hint.Visibility=input.Text.Length==0?Visibility.Visible:Visibility.Collapsed;assign(input.Text.Trim());MarkChanged(true);};
            restoreEngineControls.Add(()=>input.Text=title=="Ejecutable nativo"?NativeRuntimePath:NativeModelPath);return input;
        }
        var runtimeInput=EnginePath("Ejecutable nativo","Vacío: detectar el runtime instalado. Si no está instalado, indica su ruta absoluta; la búsqueda de nombres y texto sigue disponible.",NativeRuntimePath,value=>NativeRuntimePath=value);
        var modelInput=EnginePath("Modelo nativo","Vacío: detectar el modelo GGUF Q8 instalado. No se descarga automáticamente; no es necesario para buscar nombres y texto.",NativeModelPath,value=>NativeModelPath=value);
        var resolvedPaths=Row("Semántica","Rutas efectivas del motor","Detectar archivos no confirma que el motor funcione. La verificación se realiza al usarlo.","\uE945",nativePathStatus);
        var advancedContent=new StackPanel();
        foreach(var row in new[]{EngineRow(runtimeInput),EngineRow(modelInput),resolvedPaths}){rows.Children.Remove(row);advancedContent.Children.Add(row);advancedEngineRows.Add(row);}
        advancedEngine=new Expander{Content=advancedContent,Margin=new Thickness(0,12,0,6),Padding=new Thickness(0,6,0,6)};
        UiText.BindLabel(advancedEngine,HeaderedContentControl.HeaderProperty,"Configuración avanzada del motor");
        entries.Add(("Semántica",Ranking.Normalize("configuración avanzada advanced engine runtime model rutas paths "+string.Join(" ",entries.Where(e=>advancedEngineRows.Contains(e.Row)).Select(e=>e.Search))),advancedEngine));rows.Children.Add(advancedEngine);
        var referenceDevice=Choice("Semántica","Dispositivo FP32","Sólo para PyTorch FP32. Con llama.cpp usa Dispositivo del motor nativo. En FP32, Auto usa NVIDIA con corriente y CPU en batería; CUDA fuerza NVIDIA.","\uE7F4",new[]{"Auto","CPU","CUDA"},Device,value=>Device=value);referenceDeviceChoice=referenceDevice;engineControls.Add(referenceDevice);restoreEngineControls.Add(()=>referenceDevice.SelectedItem=Device);
        var scopeChoice=Choice("Semántica","Alcance del siguiente plan","Documentos omite código y datos. Los cambios se guardan para las siguientes tareas.","\uE8B7",new[]{"Todo","Documentos"},Scope,value=>Scope=value);engineControls.Add(scopeChoice);restoreEngineControls.Add(()=>scopeChoice.SelectedItem=Scope);
        var modeChoice=Choice("Semántica","Procesamiento","Se aplica a las siguientes tareas. Máximo rendimiento calibra los lotes de FP32; llama.cpp conserva su límite de tokens por entrada.","\uE945",new[]{"Economico","Equilibrado","Máximo rendimiento"},SemanticMode,value=>SemanticMode=value);engineControls.Add(modeChoice);restoreEngineControls.Add(()=>modeChoice.SelectedItem=SemanticMode);
        if(nativeOnly){HideEngineRow(referenceDevice);HideEngineRow(modeChoice);}
        Choice("Identidad","Color de Scout","Se aplica a la mascota, las ventanas, la bandeja y los accesos.","\uE790",new[]{"ShellCyan","ShellViolet","Cyan","Violet","Amber","Coral"},BrandColor,value=>BrandColor=value);
        var mascot=new Image{Source=BrandArt.Vector(BrandColor),Width=56,Height=56,HorizontalAlignment=HorizontalAlignment.Right};Row("Identidad","Mascota de Scout","El mismo símbolo en toda la aplicación.","\uE734",mascot);
        updateMascot=()=>mascot.Source=BrandArt.Vector(BrandColor);
        foreach(var control in engineControls)engineTooltips[control]=control.ToolTip;UpdateEngineAvailability();
        rows.Children.Add(empty);empty.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        filter.TextChanged+=(_,_)=>ApplyFilter();saveTimer.Tick+=(_,_)=>Flush();Closed+=(_,_)=>{Flush();CaptureEnded?.Invoke();};SelectSection(section,false);
        foreach(var pair in sections)UiText.BindLabel(pair.Value,ContentControl.ContentProperty,pair.Key);
        UiText.BindLabel(back,ContentControl.ContentProperty,"Volver");UiText.BindLabel(done,ContentControl.ContentProperty,"Listo  ↵");
        UiText.BindLabel(retrySave,ContentControl.ContentProperty,"Reintentar");UiText.BindLabel(empty,TextBlock.TextProperty,"No hay ajustes que coincidan.");
        UiText.BindLabel(hint,TextBlock.TextProperty,"Buscar en ajustes…");UiText.BindLabel(saveStatus,TextBlock.TextProperty,"Cambios automáticos");
        UiText.BindLabel(ntfs,ContentControl.ContentProperty,"Configurar…");UiText.BindLabel(forgetQueries,ContentControl.ContentProperty,"Olvidar aprendizaje");UiText.BindLabel(updates,ContentControl.ContentProperty,"Comprobar ahora");
    }
    FrameworkElement Row(string group,string title,string detail,string icon,FrameworkElement control,string aliases="",TextBlock? extra=null)
    {
        var border=new Border{BorderThickness=new Thickness(0,1,0,0),Padding=new Thickness(1,12,1,12),MinHeight=74};border.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        var grid=new Grid();grid.ColumnDefinitions.Add(new(){Width=new GridLength(36)});grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});border.Child=grid;
        var glyph=new TextBlock{Text=icon,FontSize=22,VerticalAlignment=VerticalAlignment.Center};if(icon!="Aa")glyph.FontFamily=new FontFamily("Segoe MDL2 Assets");glyph.SetResourceReference(TextBlock.ForegroundProperty,"Ink");grid.Children.Add(glyph);
        var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,18,0)};Grid.SetColumn(text,1);grid.Children.Add(text);
        var label=new TextBlock{FontSize=15,TextWrapping=TextWrapping.Wrap};UiText.BindLabel(label,TextBlock.TextProperty,title);text.Children.Add(label);var note=new TextBlock{FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)};UiText.BindLabel(note,TextBlock.TextProperty,detail);note.SetResourceReference(TextBlock.ForegroundProperty,"Muted");text.Children.Add(note);
        if(extra is not null){extra.SetResourceReference(TextBlock.ForegroundProperty,"Muted");text.Children.Add(extra);}
        control.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(control,2);grid.Children.Add(control);AutomationProperties.SetName(control,UiText.TranslateLabel(title));accessibleNames[control]=title;
        entries.Add((group,Ranking.Normalize(group+" "+title+" "+detail+" "+aliases+" "+ScoutLocalization.TranslateLabel(title,"en-US")+" "+ScoutLocalization.TranslateLabel(detail,"en-US")),border));rows.Children.Add(border);return border;
    }
    void Toggle(string group,string title,string detail,string icon,bool value,Action<bool> assign,TextBlock? extra=null)
    {
        var check=new CheckBox{IsChecked=value,Content="",HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center};check.SetResourceReference(StyleProperty,"SettingsToggle");Row(group,title,detail,icon,check,extra:extra);
        check.Checked+=(_,_)=>{assign(true);MarkChanged();};check.Unchecked+=(_,_)=>{assign(false);MarkChanged();};
        if(group=="Semántica"&&title!="Búsqueda por significado")restoreMediaControls.Add(()=>check.IsChecked=title switch
        {"Leer texto de imágenes"=>Media.OcrEnabled,"OCR selectivo de páginas PDF"=>Media.PdfSelectiveOcrEnabled,"Contenido multimedia"=>Media.NativeMultimodalEnabled,"Transcribir audio"=>Media.AsrEnabled,_=>check.IsChecked});
    }
    ComboBox Choice(string group,string title,string detail,string icon,string[] options,string value,Action<string> assign)
    {
        var choice=new ComboBox{MinWidth=190,MaxWidth=235,VerticalContentAlignment=VerticalAlignment.Center};
        choice.ItemTemplate=ChoiceLabelTemplate();
        foreach(var option in options)choice.Items.Add(option);if(!choice.Items.Contains(value))choice.Items.Add(value);choice.SelectedItem=value;
        choices.Add(choice);
        Row(group,title,detail,icon,choice);choice.SelectionChanged+=(_,_)=>{assign((string)choice.SelectedItem);updateMascot?.Invoke();UpdateEngineAvailability();MarkChanged();};
        if(title=="Idioma del texto en imágenes")restoreMediaControls.Add(()=>choice.SelectedItem=Media.OcrLanguage.Length==0?"Automático":Media.OcrLanguage);
        return choice;
    }
    void SelectSection(string value,bool notify=true)
    {
        if(value=="Almacenamiento"&&storageContent is null)
        {
            storageContent=storageFactory?.Invoke()??new TextBlock{Text=UiText.TranslateLabel("Almacenamiento"),Margin=new Thickness(0,16,0,0)};
            entries.Add(("Almacenamiento","almacenamiento storage disco disk scout espacio space",storageContent));rows.Children.Add(storageContent);
        }
        section=value;Title="Scout · "+UiText.TranslateLabel(value);foreach(var entry in sections){if(entry.Key==section)entry.Value.SetResourceReference(BackgroundProperty,"AccentSoft");else entry.Value.Background=Brushes.Transparent;}
        ApplyFilter();if(notify)SectionChanged?.Invoke(value);
    }
    internal void RefreshLanguage()
    {
        foreach(var choice in choices){choice.ItemTemplate=ChoiceLabelTemplate();choice.Items.Refresh();}
        foreach(var entry in accessibleNames)AutomationProperties.SetName(entry.Key,UiText.TranslateLabel(entry.Value));
        if(shortcutEditor is not null)shortcutEditor.Text=Hotkeys.Describe(Modifiers,VirtualKey,UiText.Language);
        SetResolvedEnginePaths(resolvedRuntime,resolvedModel,resolvedError);
        if(backdropFeedback.Visibility==Visibility.Visible)SetBackdropStatus(backdropRequested,backdropEffective,backdropReason);
        Title="Scout · "+UiText.TranslateLabel(section);SectionChanged?.Invoke(section);
    }
    static DataTemplate ChoiceLabelTemplate()
    {
        var label=new FrameworkElementFactory(typeof(TextBlock));label.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding{Converter=new UiLabelConverter()});return new DataTemplate{VisualTree=label};
    }
    static FrameworkElement EngineRow(FrameworkElement control)=>(FrameworkElement)((FrameworkElement)control.Parent).Parent;
    void HideEngineRow(FrameworkElement control){var row=EngineRow(control);hiddenRows.Add(row);row.Visibility=Visibility.Collapsed;}
    internal void FocusSetting(string title){filter.Text=title;ApplyFilter();}
    void ApplyFilter()
    {
        var tokens=Ranking.Normalize(filter.Text.Trim()).Split(' ',StringSplitOptions.RemoveEmptyEntries);int count=0;
        foreach(var entry in entries){bool visible=!hiddenRows.Contains(entry.Row)&&(tokens.Length==0?entry.Section==section:tokens.All(entry.Search.Contains));entry.Row.Visibility=visible?Visibility.Visible:Visibility.Collapsed;if(visible)count++;}
        if(tokens.Length>0&&advancedEngine is not null)advancedEngine.IsExpanded=advancedEngineRows.Any(row=>row.Visibility==Visibility.Visible);
        empty.Visibility=count==0?Visibility.Visible:Visibility.Collapsed;
    }
    void MarkChanged(bool debounce=false)
    {
        if(restoringEngine)return;
        pending=true;saveError.Visibility=Visibility.Collapsed;saveStatus.Text=UiText.TranslateLabel(debounce?"Pendiente de aplicar":"Aplicando…");retrySave.Visibility=Visibility.Collapsed;saveTimer.Stop();if(debounce)saveTimer.Start();else Flush();
    }
    internal void SetSaveStatus(bool saved,string? error=null)
    {
        lastSaveSucceeded=saved;retrySave.Visibility=saved?Visibility.Collapsed:Visibility.Visible;
        saveStatus.Text=UiText.TranslateLabel(saved?"✓ Guardado":"No se pudo guardar");saveStatus.ToolTip=error;AutomationProperties.SetHelpText(saveStatus,error??"");
        saveError.Text=error??UiText.TranslateLabel("No se pudieron guardar los cambios. Revisa los ajustes e inténtalo de nuevo.");saveError.Visibility=saved?Visibility.Collapsed:Visibility.Visible;AutomationProperties.SetHelpText(saveError,saveError.Text);
    }
    internal void RestoreHotkey(uint modifiers,uint virtualKey)
    {
        Modifiers=modifiers;VirtualKey=virtualKey;
        if(shortcutEditor is not null)shortcutEditor.Text=Hotkeys.Describe(modifiers,virtualKey,UiText.Language);
    }
    internal void SetResolvedEnginePaths(string runtime,string model,string? error=null)
    {
        resolvedRuntime=runtime;resolvedModel=model;resolvedError=error;
        nativePathStatus.Text=error??UiText.Get("Settings.EnginePathsStatus",System.IO.File.Exists(runtime)?runtime:UiText.TranslateLabel("no disponible"),System.IO.File.Exists(model)?model:UiText.TranslateLabel("no disponible"));
        AutomationProperties.SetName(nativePathStatus,UiText.TranslateLabel("Rutas efectivas del motor"));AutomationProperties.SetHelpText(nativePathStatus,nativePathStatus.Text);
    }
    internal void SetBackdropStatus(bool requested,bool effective,string reason)
    {
        backdropRequested=requested;backdropEffective=effective;backdropReason=reason;backdropFeedback.Visibility=Visibility.Visible;
        backdropFeedback.Text=UiText.Get(!requested?"Settings.BackdropOff":effective?"Settings.BackdropActive":"Settings.BackdropUnavailable",Tint);
        backdropFeedback.ToolTip=reason;
    }
    internal void SetApplyError(string error)
    {
        SetSaveStatus(false,error);saveStatus.Text=UiText.TranslateLabel("Guardado · aplicación pendiente");retrySave.Visibility=Visibility.Collapsed;
    }
    internal void SetSavedForNextTasks()
    {
        const string detail="Los cambios están guardados. El trabajo en curso conserva su configuración; las siguientes tareas usarán los nuevos ajustes.";
        string translated=UiText.TranslateLabel(detail);SetSaveStatus(true);saveStatus.Text=UiText.TranslateLabel("✓ Guardado · próximas tareas");saveStatus.ToolTip=translated;
        saveError.Text=translated;saveError.Visibility=Visibility.Visible;
        AutomationProperties.SetHelpText(saveStatus,translated);AutomationProperties.SetHelpText(saveError,translated);
    }
    internal void SetEngineBusy(bool busy){engineBusy=busy;UpdateEngineAvailability();}
    void UpdateEngineAvailability()
    {
        foreach(var control in engineControls)
        {
            bool referenceInactive=ReferenceEquals(control,referenceDeviceChoice)&&Backend=="LlamaCpp";
            control.IsEnabled=!referenceInactive;
            control.ToolTip=referenceInactive?UiText.TranslateLabel("Este ajuste sólo se usa con PyTorch FP32. El motor seleccionado usa Dispositivo del motor nativo."):engineBusy?UiText.TranslateLabel("Puedes guardar este cambio ahora. El trabajo en curso conserva su configuración; las siguientes tareas usarán la nueva."):engineTooltips.GetValueOrDefault(control);
            ToolTipService.SetShowOnDisabled(control,true);
            AutomationProperties.SetHelpText(control,control.ToolTip?.ToString()??"");
        }
    }
    internal void RestoreMediaSettings(ScoutSettings settings)
    {
        Media=System.Text.Json.JsonSerializer.Deserialize<MediaOptions>(System.Text.Json.JsonSerializer.Serialize(settings.Media))??new();
        restoringEngine=true;try{foreach(var restore in restoreMediaControls)restore();}finally{restoringEngine=false;}
    }
    // Persist a complete independent candidate first. A failed disk write must
    // never leak edited settings into SaveBounds or another later save.
    internal void SaveTo(ScoutSettings settings,Action<ScoutSettings>? persist=null)
    {
        var candidate=System.Text.Json.JsonSerializer.Deserialize<ScoutSettings>(System.Text.Json.JsonSerializer.Serialize(settings))!;
        CopyTo(candidate);(persist??(value=>value.Save()))(candidate);CopyTo(settings);
    }
    void CopyTo(ScoutSettings settings)
    {
        settings.HotkeyModifiers=Modifiers;settings.HotkeyKey=VirtualKey;
        settings.Typeface=Typeface;settings.SmoothScrolling=Smooth;settings.UseAnimations=Animations;settings.ThemeMode=SelectedTheme;settings.UILanguage=UILanguage;settings.UpdateCheckMode=UpdateMode;
        settings.UseWindowsKey=UseWindowsKey;settings.StartWithWindows=Startup;
        settings.SemanticMode=SemanticMode;settings.MonitorMode=MonitorMode;
        settings.SemanticScope=Scope;settings.SemanticDevice=Device;
        settings.SemanticBackend=Backend;settings.SemanticNativeDevice=NativeDevice;
        settings.SemanticNativeRuntimePath=NativeRuntimePath;settings.SemanticNativeModelPath=NativeModelPath;
        settings.Media=System.Text.Json.JsonSerializer.Deserialize<MediaOptions>(System.Text.Json.JsonSerializer.Serialize(Media))??new();
        settings.QueryLearningEnabled=QueryLearning;settings.AutomaticFavorites=AutoFavorites;settings.CompactLauncher=Compact;
        settings.BackdropTint=Tint;settings.UseBackdrop=Backdrop;settings.IconPack=IconPack;
        settings.BrandShape="Scout";settings.BrandColor=BrandColor;settings.SemanticEnabled=Semantic;
    }
    internal void RestoreEngineSettings(ScoutSettings settings)
    {
        Backend=settings.SemanticBackend;NativeDevice=settings.SemanticNativeDevice;NativeRuntimePath=settings.SemanticNativeRuntimePath;NativeModelPath=settings.SemanticNativeModelPath;
        Device=settings.SemanticDevice;SemanticMode=settings.SemanticMode;Scope=settings.SemanticScope;
        restoringEngine=true;try{foreach(var restore in restoreEngineControls)restore();}finally{restoringEngine=false;}
    }
    internal void Flush(){saveTimer.Stop();if(!pending)return;pending=false;Changed?.Invoke();}
    void Finish(){bool saving=pending;Flush();if(saving&&!lastSaveSucceeded)return;CaptureEnded?.Invoke();Complete(true);}
    internal override bool GoBack(){bool saving=pending;Flush();if(saving&&!lastSaveSucceeded)return true;CaptureEnded?.Invoke();return false;}
}
