using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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
    internal Action? CaptureStarted { get; set; }
    internal Action? CaptureEnded { get; set; }
    internal Action? Changed { get; set; }
    internal Action? OpenNtfs { get; set; }
    internal Action? OpenModels { get; set; }
    internal Action? ForgetQueryPreferences { get; set; }
    internal Action? OpenUpdates { get; set; }
    internal Func<bool>? IsKeyBridgeInstalled { get; set; }
    internal Func<bool>? CanPrepareKeyBridge { get; set; }
    internal Func<Task<bool>>? ToggleKeyBridge { get; set; }
    internal Action<PreferenceSection>? SectionChanged { get; set; }
    internal uint Modifiers,VirtualKey;
    internal string Typeface,Device,Scope,SemanticMode,MonitorMode,IconPack,BrandShape,BrandColor,SelectedTheme,UILanguage,UpdateMode,UpdateChannel;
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
    readonly Button retrySave=new(){Content=UiText.Get(UiStrings.SettingsRetry),Margin=new Thickness(8,0,0,0),Visibility=Visibility.Collapsed};
    readonly TextBlock saveStatus=new(){Text=UiText.Get(UiStrings.SettingsAutoSave),FontSize=11,VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock empty=new(){Text=UiText.Get(UiStrings.SettingsEmpty),Margin=new Thickness(4,24,4,24)};
    readonly TextBlock saveError=new(){TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new Thickness(2,0,2,10),Visibility=Visibility.Collapsed};
    // Resolved engine files: one compact line each (file name; full path in tooltip and copy menu).
    readonly StackPanel nativePathStatus=new(){Width=235};
    readonly TextBlock backdropFeedback=new(){TextWrapping=TextWrapping.Wrap,FontSize=11,Margin=new Thickness(0,4,0,0),Visibility=Visibility.Collapsed};
    bool backdropRequested,backdropEffective;
    string backdropReason="";
    readonly TextBox filter=new(){Name="SettingsFilter",ToolTip=UiText.Get(UiStrings.SearchSettings),Margin=new Thickness(0,4,0,12)};
    readonly StackPanel rows=new();
    readonly List<(PreferenceSection Section,string Search,FrameworkElement Row)> entries=new();
    readonly Dictionary<PreferenceSection,Button> sections=new();
    readonly List<ComboBox> choices=new();
    readonly Dictionary<ComboBox,Func<string,UiString?>?> choiceLabels=new();
    // Stored OCR language for automatic selection.
    const string AutomaticOcrLanguage="";
    readonly Dictionary<FrameworkElement,UiString> accessibleNames=new();
    readonly Func<FrameworkElement>? storageFactory;
    readonly HashSet<FrameworkElement> hiddenRows=new();
    FrameworkElement? storageContent;
    Expander? advancedEngine;
    string resolvedRuntime="",resolvedModel="";
    string? resolvedError;
    bool enginePathsResolved;
    readonly List<FrameworkElement> advancedEngineRows=new();
    Action? updateMascot;
    TextBox? shortcutEditor;
    PreferenceSection section;bool pending,lastSaveSucceeded=true;
    internal PreferencesWindow(ScoutSettings settings,PreferenceSection initialSection=PreferenceSection.General,string[]? ocrLanguages=null,Func<FrameworkElement>? storageContentFactory=null)
    {
        storageFactory=storageContentFactory;
        // Snapshot all sections before creating controls. An edit must never
        // overwrite another section with an uninitialized field's default.
        Modifiers=settings.HotkeyModifiers;VirtualKey=settings.HotkeyKey;
        Typeface=settings.Typeface;Device=settings.SemanticDevice;Scope=settings.SemanticScope;SemanticMode=SemanticModes.Normalize(settings.SemanticMode);
        MonitorMode=settings.MonitorMode;IconPack=settings.IconPack;BrandShape="Scout";BrandColor=settings.BrandColor;SelectedTheme=settings.ThemeMode;UILanguage=ScoutLocalization.NormalizeLanguage(settings.UILanguage);UpdateMode=settings.UpdateCheckMode;UpdateChannel=UpdateChannels.Normalize(settings.UpdateChannel);
        Backend=settings.SemanticBackend;NativeDevice=settings.SemanticNativeDevice;NativeRuntimePath=settings.SemanticNativeRuntimePath;NativeModelPath=settings.SemanticNativeModelPath;
        Media=System.Text.Json.JsonSerializer.Deserialize<MediaOptions>(System.Text.Json.JsonSerializer.Serialize(settings.Media))??new();
        Smooth=settings.SmoothScrolling;Semantic=settings.SemanticEnabled;Backdrop=settings.UseBackdrop;UseWindowsKey=settings.UseWindowsKey;
        Startup=settings.StartWithWindows;Compact=settings.CompactLauncher;AutoFavorites=settings.AutomaticFavorites;QueryLearning=settings.QueryLearningEnabled;Animations=settings.UseAnimations;Tint=settings.BackdropTint;
        section=initialSection;
        Style=(Style)Application.Current.FindResource("ScoutWindow");Title="Scout · "+UiText.Get(PreferenceSections.Label(section));Width=760;Height=620;MinWidth=600;MinHeight=420;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        this.UseTheme(Control.ForegroundProperty,"Ink");
        var root=new DockPanel{Margin=new Thickness(14,2,14,8)};root.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,"Ink");Content=root;
        var footer=new Grid{Margin=new Thickness(0,14,0,0)};footer.ColumnDefinitions.Add(new());footer.ColumnDefinitions.Add(new(){Width=GridLength.Auto});DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var state=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        var esc=new TextBlock{Text="Esc",FontSize=11,Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center};esc.SetResourceReference(TextBlock.ForegroundProperty,"Muted");state.Children.Add(esc);
        var back=new Button{Content=UiText.Get(UiStrings.WindowBack),Padding=new Thickness(4,5,8,5)};back.Click+=(_,_)=>Finish();state.Children.Add(back);saveStatus.SetResourceReference(TextBlock.ForegroundProperty,"Muted");footer.Children.Add(state);
        var done=new Button{Content=UiText.Get(UiStrings.SettingsDone),MinWidth=108,IsDefault=true};done.SetResourceReference(StyleProperty,"PrimaryButton");done.Click+=(_,_)=>Finish();Grid.SetColumn(done,1);footer.Children.Add(done);
        var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var navigationLine=new DockPanel{Margin=new Thickness(0,0,0,8)};top.Children.Add(navigationLine);
        var stateChip=new Border{Child=saveStatus,Padding=new Thickness(8,5,8,5),CornerRadius=new CornerRadius(8),BorderThickness=new Thickness(1),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)};stateChip.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");DockPanel.SetDock(stateChip,Dock.Right);navigationLine.Children.Add(stateChip);
        var navigation=new WrapPanel();navigationLine.Children.Add(navigation);
        foreach(var name in PreferenceSections.All)
        {
            var button=new Button{Content=UiText.Get(PreferenceSections.Label(name)),Padding=new Thickness(10,6,10,6),Margin=new Thickness(0,0,5,0)};
            button.Click+=(_,_)=>SelectSection(name);sections.Add(name,button);navigation.Children.Add(button);
        }
        AutomationProperties.SetName(filter,UiText.Get(UiStrings.SearchSettings));accessibleNames[filter]=UiStrings.SearchSettings;filter.ToolTip=UiText.Get(UiStrings.SearchSettings);filter.Padding=new Thickness(34,9,10,9);var searchLine=new Grid();top.Children.Add(searchLine);searchLine.Children.Add(filter);
        var searchIcon=UiIcons.CreateIcon("SearchIcon",14,"Muted",1.6);searchIcon.HorizontalAlignment=HorizontalAlignment.Left;searchIcon.Margin=new Thickness(12,4,0,12);searchLine.Children.Add(searchIcon);
        // Align with the native text origin: padding + border + TextBoxView's
        // two-DIP editing inset, rather than compensating with duplicate padding.
        var hint=new TextBlock{Name="SettingsFilterHint",Text=UiText.Get(UiStrings.SettingsFilter),Margin=new Thickness(37,4,10,12),VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};hint.SetResourceReference(TextBlock.ForegroundProperty,"Muted");searchLine.Children.Add(hint);filter.TextChanged+=(_,_)=>hint.Visibility=filter.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        saveError.SetResourceReference(TextBlock.ForegroundProperty,"Ink");top.Children.Add(saveError);
        retrySave.Click+=(_,_)=>{pending=true;Flush();};state.Children.Add(retrySave);
        root.Children.Add(new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        Choice(PreferenceSection.General,UiStrings.SettingsLanguage,UiStrings.SettingsLanguageHintBrief,"\uE774",new[]{ScoutLocalization.DisplayName("es-MX"),ScoutLocalization.DisplayName("en-US")},ScoutLocalization.DisplayName(UILanguage),value=>UILanguage=value==ScoutLocalization.DisplayName("en-US")?"en-US":"es-MX");
        Choice(PreferenceSection.Appearance,UiStrings.SettingsTheme,UiStrings.SettingsThemeHint,"\uE790",new[]{ThemeModes.System,ThemeModes.Light,ThemeModes.Dark},SelectedTheme,value=>SelectedTheme=value,ThemeModes.Label);
        Choice(PreferenceSection.General,UiStrings.UpdatesTitle,UiStrings.UpdatesPreferenceHint,"\uE895",new[]{UpdateModes.Notify,UpdateModes.Manual},UpdateMode==UpdateModes.Manual?UpdateModes.Manual:UpdateModes.Notify,value=>UpdateMode=value,UpdateModes.Label);
        Choice(PreferenceSection.General,UiStrings.UpdatesChannelTitle,UiStrings.UpdatesChannelHint,"\uE895",new[]{UpdateChannels.All,UpdateChannels.Stable},UpdateChannels.Normalize(UpdateChannel),value=>UpdateChannel=value,UpdateChannels.Label);
        var updates=new Button{Content=UiText.Get(UiStrings.UpdatesNow),MinWidth=150};updates.Click+=(_,_)=>{Flush();OpenUpdates?.Invoke();};Row(PreferenceSection.General,UiStrings.UpdatesCheck,UiStrings.UpdatesCheckHint,"\uE895",updates);
        Choice(PreferenceSection.Appearance,UiStrings.SettingsFont,UiStrings.SettingsFontHint,"Aa",new[]{"Inter","Segoe UI","Arial"},Typeface,value=>Typeface=value);
        Toggle(PreferenceSection.Appearance,UiStrings.SettingsTransparency,UiStrings.SettingsTransparencyHint,"\uE790",Backdrop,value=>Backdrop=value,backdropFeedback);
        var tintPanel=new Grid{Width=300};tintPanel.ColumnDefinitions.Add(new());tintPanel.ColumnDefinitions.Add(new(){Width=new GridLength(45)});
        var tint=new Slider{Name="BackdropTint",Minimum=30,Maximum=85,Value=Math.Clamp(Tint,30,85),TickFrequency=1,IsSnapToTickEnabled=true,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,0)};tint.SetResourceReference(StyleProperty,"ModernSlider");tintPanel.Children.Add(tint);
        var percent=new TextBlock{Text=$"{tint.Value:F0}%",VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right}.UseTheme(TextBlock.ForegroundProperty,"Ink");Grid.SetColumn(percent,1);tintPanel.Children.Add(percent);
        Row(PreferenceSection.Appearance,UiStrings.SettingsTint,UiStrings.SettingsTintHint,"\uE706",tintPanel,"cristal opacidad fondo");AutomationProperties.SetName(tint,UiText.Get(UiStrings.SettingsTintAccessible));accessibleNames[tint]=UiStrings.SettingsTintAccessible;
        tint.ValueChanged+=(_,_)=>{Tint=(int)tint.Value;percent.Text=$"{Tint}%";MarkChanged(true);};
        Toggle(PreferenceSection.Appearance,UiStrings.SettingsMotion,UiStrings.SettingsMotionHint,"\uE768",Animations,value=>Animations=value);
        Choice(PreferenceSection.General,UiStrings.SettingsMonitor,UiStrings.SettingsMonitorHint,"\uE7F4",new[]{MonitorModes.Cursor,MonitorModes.Primary,MonitorModes.Previous},MonitorMode,value=>MonitorMode=value,MonitorModes.Label);
        Toggle(PreferenceSection.General,UiStrings.SettingsWindowsKey,UiStrings.SettingsWindowsKeyHint,"\uE782",UseWindowsKey,value=>UseWindowsKey=value);
        var keyBridgeButton=new Button{MinWidth=130};
        void RefreshKeyBridgeButton()
        {
            bool installed=IsKeyBridgeInstalled?.Invoke()==true;
            bool available=installed||CanPrepareKeyBridge?.Invoke()==true;
            keyBridgeButton.IsEnabled=available&&ToggleKeyBridge is not null;
            keyBridgeButton.Content=UiText.Get(installed?UiStrings.SettingsKeyBridgeRemove:available?UiStrings.SettingsKeyBridgePrepare:UiStrings.SettingsKeyBridgeUnavailable);
        }
        RefreshKeyBridgeButton();
        keyBridgeButton.Click+=async(_, _)=>
        {
            if(ToggleKeyBridge is null)return;
            keyBridgeButton.IsEnabled=false;
            try{await ToggleKeyBridge();}
            finally{RefreshKeyBridgeButton();}
        };
        Row(PreferenceSection.General,UiStrings.SettingsKeyBridge,UiStrings.SettingsKeyBridgeHint,"\uE782",keyBridgeButton,"tecla windows auxiliar keybridge elevado uac");
        var shortcut=new TextBox{Name="HotkeyCapture",Text=Hotkeys.Describe(Modifiers,VirtualKey,UiText.Language),IsReadOnly=true,MinWidth=190,VerticalContentAlignment=VerticalAlignment.Center};
        shortcutEditor=shortcut;
        Row(PreferenceSection.General,UiStrings.SettingsShortcut,UiStrings.SettingsShortcutHint,"\uE765",shortcut,"teclado acceso rapido");
        shortcut.GotKeyboardFocus+=(_,_)=>CaptureStarted?.Invoke();shortcut.LostKeyboardFocus+=(_,_)=>CaptureEnded?.Invoke();
        shortcut.PreviewKeyDown+=(_,e)=>
        {
            var key=e.Key==Key.System?e.SystemKey:e.Key;if(key==Key.Escape){e.Handled=true;shortcut.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));return;}e.Handled=true;
            if(key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)return;
            uint native=0;if((Keyboard.Modifiers&ModifierKeys.Alt)!=0)native|=1;if((Keyboard.Modifiers&ModifierKeys.Control)!=0)native|=2;if((Keyboard.Modifiers&ModifierKeys.Shift)!=0)native|=4;if((Keyboard.Modifiers&ModifierKeys.Windows)!=0)native|=8;
            uint vk=(uint)KeyInterop.VirtualKeyFromKey(key);if(!Hotkeys.Valid(native,vk)){shortcut.ToolTip=UiText.Get(UiStrings.SettingsShortcutInvalid);return;}
            Modifiers=native;VirtualKey=vk;shortcut.Text=Hotkeys.Describe(native,vk,UiText.Language);MarkChanged();
        };
        Toggle(PreferenceSection.General,UiStrings.SettingsStartup,UiStrings.SettingsStartupHint,"\uE72D",Startup,value=>Startup=value);
        var ntfs=new Button{Content=UiText.Get(UiStrings.SettingsConfigure),MinWidth=112};
        ntfs.Click+=(_,_)=>{Flush();OpenNtfs?.Invoke();};
        Row(PreferenceSection.General,UiStrings.SettingsNtfs,UiStrings.SettingsNtfsHintBrief,"\uE8B7",ntfs,"MFT USN permisos disco");
        Toggle(PreferenceSection.General,UiStrings.SettingsCompact,UiStrings.SettingsCompactHint,"\uE721",Compact,value=>Compact=value);
        Toggle(PreferenceSection.General,UiStrings.SettingsFavorites,UiStrings.SettingsFavoritesHintBrief,"\uE734",AutoFavorites,value=>AutoFavorites=value);
        Toggle(PreferenceSection.General,UiStrings.SettingsLearning,UiStrings.SettingsLearningHintBrief,"\uE734",QueryLearning,value=>QueryLearning=value);
        var forgetQueries=new Button{Content=UiText.Get(UiStrings.SettingsForget),MinWidth=150};forgetQueries.Click+=(_,_)=>ForgetQueryPreferences?.Invoke();
        Row(PreferenceSection.General,UiStrings.SettingsLocalSearch,UiStrings.SettingsLocalSearchHintBrief,"\uE8BB",forgetQueries,"privacidad historial consultas olvidar");
        Toggle(PreferenceSection.General,UiStrings.SettingsScroll,UiStrings.SettingsScrollHint,"\uE8CB",Smooth,value=>Smooth=value);
        Choice(PreferenceSection.General,UiStrings.SettingsIcons,UiStrings.SettingsIconHint,"\uE8A9",new[]{"Lucide","Tabler"},IconPack,value=>IconPack=value);
        Toggle(PreferenceSection.Semantic,UiStrings.SettingsMeaning,UiStrings.SettingsMeaningHint,"\uE8D4",Semantic,value=>Semantic=value);
        Toggle(PreferenceSection.Semantic,UiStrings.SettingsOcr,UiStrings.SettingsOcrHintBrief,"\uE8B9",Media.OcrEnabled,value=>Media.OcrEnabled=value);
        Toggle(PreferenceSection.Semantic,UiStrings.SettingsPdfOcr,UiStrings.SettingsPdfOcrHintBrief,"\uE8B9",Media.PdfSelectiveOcrEnabled,value=>Media.PdfSelectiveOcrEnabled=value);
        var languages=ocrLanguages??Array.Empty<string>();
        Choice(PreferenceSection.Semantic,UiStrings.SettingsImageLanguage,languages.Length==0?UiStrings.SettingsOcrMissing:UiStrings.SettingsOcrLanguageHint,"\uE8C1",new[]{AutomaticOcrLanguage}.Concat(languages).ToArray(),Media.OcrLanguage,value=>Media.OcrLanguage=value,value=>value==AutomaticOcrLanguage?UiStrings.SettingsAuto:null);
        Toggle(PreferenceSection.Semantic,UiStrings.SettingsMedia,UiStrings.SettingsMediaHintBrief,"\uE8B9",Media.NativeMultimodalEnabled,value=>Media.NativeMultimodalEnabled=value);
        Toggle(PreferenceSection.Semantic,UiStrings.SettingsAudio,UiStrings.SettingsAudioHintBrief,"\uE720",Media.AsrEnabled,value=>Media.AsrEnabled=value);
        var models=new Button{Content=UiText.Get(UiStrings.SettingsConfigure),MinWidth=112};
        models.Click+=(_,_)=>{Flush();OpenModels?.Invoke();};
        Row(PreferenceSection.Semantic,UiStrings.SettingsModels,UiStrings.SettingsModelsHint,"\uE896",models,"modelos descargar whisper transcripción voz models download speech");
        var backend=Choice(PreferenceSection.Semantic,UiStrings.SettingsEngine,SemanticEngineSession.ReferenceAvailable?UiStrings.SettingsEngineHintBrief:UiStrings.SettingsNativeOnlyHintBrief,"\uE945",SemanticEngineSession.ReferenceAvailable||Backend!="LlamaCpp"?new[]{"PyTorch FP32","llama.cpp Q8 · experimental"}:new[]{"llama.cpp Q8 · experimental"},Backend=="LlamaCpp"?"llama.cpp Q8 · experimental":"PyTorch FP32",value=>Backend=value.StartsWith("llama.cpp",StringComparison.Ordinal)?"LlamaCpp":"Pytorch");engineControls.Add(backend);
        restoreEngineControls.Add(()=>backend.SelectedItem=Backend=="LlamaCpp"?"llama.cpp Q8 · experimental":"PyTorch FP32");
        bool nativeOnly=!SemanticEngineSession.ReferenceAvailable&&Backend=="LlamaCpp";
        if(nativeOnly)
        {
            HideEngineRow(backend);
            Row(PreferenceSection.Semantic,UiStrings.SettingsEngine,UiStrings.SettingsEngineInstalled,"\uE945",new TextBlock{Text="llama.cpp · GGUF Q8",TextWrapping=TextWrapping.Wrap,MaxWidth=235}.UseTheme(TextBlock.ForegroundProperty,"Ink"));
        }
        var nativeDevice=Choice(PreferenceSection.Semantic,UiStrings.SettingsNativeDevice,UiStrings.SettingsNativeDeviceHintBrief,"\uE7F4",new[]{NativeDevices.Auto,NativeDevices.AutoIntegrated,NativeDevices.Gpu,NativeDevices.Nvidia,NativeDevices.Integrated,NativeDevices.Cpu},NativeDevice,value=>NativeDevice=value,NativeDevices.Label);engineControls.Add(nativeDevice);restoreEngineControls.Add(()=>nativeDevice.SelectedItem=NativeDevice);
        TextBox EnginePath(UiString title,UiString detail,string value,Action<string> assign)
        {
            var input=new TextBox{Text=value,Width=235,ToolTip=UiText.Get(detail)};Row(PreferenceSection.Semantic,title,detail,"\uE8B7",input);engineControls.Add(input);
            var hint=new TextBlock{IsHitTestVisible=false,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right,Width=211,Margin=new Thickness(0,0,12,0),Visibility=value.Length==0?Visibility.Visible:Visibility.Collapsed};
            UiText.Bind(hint,TextBlock.TextProperty,UiStrings.AutomaticDetection);hint.SetResourceReference(TextBlock.ForegroundProperty,"Muted");Grid.SetColumn(hint,2);((Grid)input.Parent).Children.Add(hint);
            input.TextChanged+=(_,_)=>{hint.Visibility=input.Text.Length==0?Visibility.Visible:Visibility.Collapsed;assign(input.Text.Trim());MarkChanged(true);};
            restoreEngineControls.Add(()=>input.Text=title==UiStrings.SettingsRuntime?NativeRuntimePath:NativeModelPath);return input;
        }
        var runtimeInput=EnginePath(UiStrings.SettingsRuntime,UiStrings.SettingsRuntimeHintBrief,NativeRuntimePath,value=>NativeRuntimePath=value);
        var modelInput=EnginePath(UiStrings.SettingsModel,UiStrings.SettingsModelHintBrief,NativeModelPath,value=>NativeModelPath=value);
        ShowEnginePaths();var resolvedPaths=Row(PreferenceSection.Semantic,UiStrings.SettingsPaths,UiStrings.SettingsPathsHintBrief,"\uE945",nativePathStatus);
        var advancedContent=new StackPanel();
        foreach(var row in new[]{EngineRow(runtimeInput),EngineRow(modelInput),resolvedPaths}){rows.Children.Remove(row);advancedContent.Children.Add(row);advancedEngineRows.Add(row);}
        advancedEngine=new Expander{Content=advancedContent,Margin=new Thickness(0,12,0,6),Padding=new Thickness(0,6,0,6)}.UseTheme(Control.ForegroundProperty,"Ink");
        UiText.Bind(advancedEngine,HeaderedContentControl.HeaderProperty,UiStrings.AdvancedEngineConfiguration);
        entries.Add((PreferenceSection.Semantic,Ranking.Normalize("configuración avanzada advanced engine runtime model rutas paths "+string.Join(" ",entries.Where(e=>advancedEngineRows.Contains(e.Row)).Select(e=>e.Search))),advancedEngine));rows.Children.Add(advancedEngine);
        var referenceDevice=Choice(PreferenceSection.Semantic,UiStrings.SettingsFP32,UiStrings.SettingsFP32HintBrief,"\uE7F4",new[]{"Auto","CPU","CUDA"},Device,value=>Device=value);referenceDeviceChoice=referenceDevice;engineControls.Add(referenceDevice);restoreEngineControls.Add(()=>referenceDevice.SelectedItem=Device);
        var scopeChoice=Choice(PreferenceSection.Semantic,UiStrings.SettingsScope,UiStrings.SettingsScopeHintBrief,"\uE8B7",new[]{SemanticScopes.All,SemanticScopes.Documents},Scope,value=>Scope=value,SemanticScopes.Label);engineControls.Add(scopeChoice);restoreEngineControls.Add(()=>scopeChoice.SelectedItem=Scope);
        var modeChoice=Choice(PreferenceSection.Semantic,UiStrings.SettingsProcessing,UiStrings.SettingsProcessingHintBrief,"\uE945",new[]{SemanticModes.Economy,SemanticModes.Balanced,SemanticModes.Maximum},SemanticMode,value=>SemanticMode=value,SemanticModes.Label,"ligero economico ahorro automatico equilibrado maximo rendimiento light automatic maximum");engineControls.Add(modeChoice);restoreEngineControls.Add(()=>modeChoice.SelectedItem=SemanticMode);
        if(nativeOnly){HideEngineRow(referenceDevice);}
        Choice(PreferenceSection.Identity,UiStrings.SettingsColor,UiStrings.SettingsColorHint,"\uE790",new[]{"ShellCyan","ShellViolet","Cyan","Violet","Amber","Coral"},BrandColor,value=>BrandColor=value);
        var mascot=new Image{Source=BrandArt.Vector(BrandColor),Width=56,Height=56,HorizontalAlignment=HorizontalAlignment.Right};Row(PreferenceSection.Identity,UiStrings.SettingsMascot,UiStrings.SettingsMascotHint,"\uE734",mascot);
        updateMascot=()=>mascot.Source=BrandArt.Vector(BrandColor);
        foreach(var control in engineControls)engineTooltips[control]=control.ToolTip;UpdateEngineAvailability();
        rows.Children.Add(empty);empty.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        filter.TextChanged+=(_,_)=>ApplyFilter();saveTimer.Tick+=(_,_)=>Flush();Closed+=(_,_)=>{Flush();CaptureEnded?.Invoke();};SelectSection(section,false);
        foreach(var pair in sections)UiText.Bind(pair.Value,ContentControl.ContentProperty,PreferenceSections.Label(pair.Key));
        UiText.Bind(back,ContentControl.ContentProperty,UiStrings.WindowBack);UiText.Bind(done,ContentControl.ContentProperty,UiStrings.SettingsDone);
        UiText.Bind(retrySave,ContentControl.ContentProperty,UiStrings.SettingsRetry);UiText.Bind(empty,TextBlock.TextProperty,UiStrings.SettingsEmpty);
        UiText.Bind(hint,TextBlock.TextProperty,UiStrings.SettingsFilter);UiText.Bind(saveStatus,TextBlock.TextProperty,UiStrings.SettingsAutoSave);
        UiText.Bind(ntfs,ContentControl.ContentProperty,UiStrings.SettingsConfigure);UiText.Bind(forgetQueries,ContentControl.ContentProperty,UiStrings.SettingsForget);UiText.Bind(updates,ContentControl.ContentProperty,UiStrings.UpdatesNow);
    }
    FrameworkElement Row(PreferenceSection group,UiString title,UiString detail,string icon,FrameworkElement control,string aliases="",TextBlock? extra=null)
    {
        var border=new Border{BorderThickness=new Thickness(0,1,0,0),Padding=new Thickness(1,12,1,12),MinHeight=74};border.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        var grid=new Grid();grid.ColumnDefinitions.Add(new(){Width=new GridLength(36)});grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});border.Child=grid;
        var glyph=UiIcons.CreateIcon(icon,19,"Ink",1.65);glyph.HorizontalAlignment=HorizontalAlignment.Left;grid.Children.Add(glyph);
        var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,18,0)};Grid.SetColumn(text,1);grid.Children.Add(text);
        var label=new TextBlock{FontSize=15,TextWrapping=TextWrapping.Wrap};label.SetResourceReference(TextBlock.ForegroundProperty,"Ink");UiText.Bind(label,TextBlock.TextProperty,title);text.Children.Add(label);var note=new TextBlock{FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)};UiText.Bind(note,TextBlock.TextProperty,detail);note.SetResourceReference(TextBlock.ForegroundProperty,"Muted");text.Children.Add(note);
        if(extra is not null){extra.SetResourceReference(TextBlock.ForegroundProperty,"Muted");text.Children.Add(extra);}
        control.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(control,2);grid.Children.Add(control);AutomationProperties.SetName(control,UiText.Get(title));accessibleNames[control]=title;
        // The filter matches both languages, plus the Spanish section name.
        entries.Add((group,Ranking.Normalize(Spanish(PreferenceSections.Label(group))+" "+Spanish(title)+" "+Spanish(detail)+" "+aliases+" "+ScoutLocalization.Text(title,"en-US")+" "+ScoutLocalization.Text(detail,"en-US")),border));rows.Children.Add(border);return border;
    }
    void Toggle(PreferenceSection group,UiString title,UiString detail,string icon,bool value,Action<bool> assign,TextBlock? extra=null)
    {
        var check=new CheckBox{IsChecked=value,Content="",HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center};check.SetResourceReference(StyleProperty,"SettingsToggle");Row(group,title,detail,icon,check,extra:extra);
        check.Checked+=(_,_)=>{assign(true);MarkChanged();};check.Unchecked+=(_,_)=>{assign(false);MarkChanged();};
        if(group==PreferenceSection.Semantic&&title!=UiStrings.SettingsMeaning)restoreMediaControls.Add(()=>check.IsChecked=
        title==UiStrings.SettingsOcr?Media.OcrEnabled:title==UiStrings.SettingsPdfOcr?Media.PdfSelectiveOcrEnabled:title==UiStrings.SettingsMedia?Media.NativeMultimodalEnabled:title==UiStrings.SettingsAudio?Media.AsrEnabled:check.IsChecked);
    }
    ComboBox Choice(PreferenceSection group,UiString title,UiString detail,string icon,string[] options,string value,Action<string> assign,Func<string,UiString?>? label=null,string aliases="")
    {
        var choice=new ComboBox{MinWidth=190,MaxWidth=235,VerticalContentAlignment=VerticalAlignment.Center};
        choice.ItemTemplate=ChoiceLabelTemplate(label);choiceLabels[choice]=label;
        foreach(var option in options)choice.Items.Add(option);if(!choice.Items.Contains(value))choice.Items.Add(value);choice.SelectedItem=value;
        choices.Add(choice);
        Row(group,title,detail,icon,choice,aliases);choice.SelectionChanged+=(_,_)=>{assign((string)choice.SelectedItem);updateMascot?.Invoke();UpdateEngineAvailability();MarkChanged();};
        if(title==UiStrings.SettingsImageLanguage)restoreMediaControls.Add(()=>choice.SelectedItem=Media.OcrLanguage);
        return choice;
    }
    void SelectSection(PreferenceSection value,bool notify=true)
    {
        if(value==PreferenceSection.Storage&&storageContent is null)
        {
            storageContent=storageFactory?.Invoke()??new TextBlock{Text=UiText.Get(UiStrings.TrayStorage),Margin=new Thickness(0,16,0,0)}.UseTheme(TextBlock.ForegroundProperty,"Ink");
            entries.Add((PreferenceSection.Storage,"almacenamiento storage disco disk scout espacio space",storageContent));rows.Children.Add(storageContent);
        }
        section=value;Title="Scout · "+UiText.Get(PreferenceSections.Label(value));foreach(var entry in sections){if(entry.Key==section)entry.Value.SetResourceReference(BackgroundProperty,"AccentSoft");else entry.Value.Background=Brushes.Transparent;}
        ApplyFilter();if(notify)SectionChanged?.Invoke(value);
    }
    internal void RefreshLanguage()
    {
        foreach(var choice in choices){choice.ItemTemplate=ChoiceLabelTemplate(choiceLabels[choice]);choice.Items.Refresh();}
        foreach(var entry in accessibleNames)AutomationProperties.SetName(entry.Key,UiText.Get(entry.Value));
        if(shortcutEditor is not null)shortcutEditor.Text=Hotkeys.Describe(Modifiers,VirtualKey,UiText.Language);
        ShowEnginePaths();
        if(backdropFeedback.Visibility==Visibility.Visible)SetBackdropStatus(backdropRequested,backdropEffective,backdropReason);
        Title="Scout · "+UiText.Get(PreferenceSections.Label(section));SectionChanged?.Invoke(section);
    }
    // Options are stored values; an option with a label shows it in the current language.
    static DataTemplate ChoiceLabelTemplate(Func<string,UiString?>? labels)
    {
        var label=new FrameworkElementFactory(typeof(TextBlock));label.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding{Converter=new ChoiceLabelConverter(labels)});return new DataTemplate{VisualTree=label};
    }
    static FrameworkElement EngineRow(FrameworkElement control)=>(FrameworkElement)((FrameworkElement)control.Parent).Parent;
    void HideEngineRow(FrameworkElement control){var row=EngineRow(control);hiddenRows.Add(row);row.Visibility=Visibility.Collapsed;}
    // The filter shows the title in the interface language; rows match both languages.
    internal void FocusSetting(UiString title){filter.Text=UiText.Get(title);ApplyFilter();}
    static string Spanish(UiString text)=>ScoutLocalization.Text(text,"es-MX");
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
        pending=true;saveError.Visibility=Visibility.Collapsed;saveStatus.Text=UiText.Get(debounce?UiStrings.PendingApplication:UiStrings.Applying);retrySave.Visibility=Visibility.Collapsed;saveTimer.Stop();if(debounce)saveTimer.Start();else Flush();
    }
    internal void SetSaveStatus(bool saved,string? error=null)
    {
        lastSaveSucceeded=saved;retrySave.Visibility=saved?Visibility.Collapsed:Visibility.Visible;
        saveStatus.Text=UiText.Get(saved?UiStrings.SettingsSaved:UiStrings.SettingsSaveFailed);saveStatus.ToolTip=error;AutomationProperties.SetHelpText(saveStatus,error??"");
        saveError.Text=error??UiText.Get(UiStrings.ChangesCouldNotSaved);saveError.Visibility=saved?Visibility.Collapsed:Visibility.Visible;AutomationProperties.SetHelpText(saveError,saveError.Text);
    }
    internal void RestoreHotkey(uint modifiers,uint virtualKey)
    {
        Modifiers=modifiers;VirtualKey=virtualKey;
        if(shortcutEditor is not null)shortcutEditor.Text=Hotkeys.Describe(modifiers,virtualKey,UiText.Language);
    }
    internal void SetResolvedEnginePaths(string runtime,string model,string? error=null)
    {
        resolvedRuntime=runtime;resolvedModel=model;resolvedError=error;enginePathsResolved=true;ShowEnginePaths();
    }
    void ShowEnginePaths()
    {
        nativePathStatus.Children.Clear();string help;
        if(!enginePathsResolved)nativePathStatus.Children.Add(PathNote(help=UiText.Get(UiStrings.SettingsEnginePathsPendingBrief)));
        else if(resolvedError is not null)nativePathStatus.Children.Add(PathNote(help=UiText.Get(UiStrings.SettingsEnginePending,resolvedError)));
        else
        {
            nativePathStatus.Children.Add(PathLine(UiStrings.SettingsEngineRuntimeLabel,resolvedRuntime));nativePathStatus.Children.Add(PathLine(UiStrings.SettingsEngineModelLabel,resolvedModel));
            help=UiText.Get(UiStrings.SettingsEngineRuntimeLabel)+": "+PathOrUnavailable(resolvedRuntime)+"\n"+UiText.Get(UiStrings.SettingsEngineModelLabel)+": "+PathOrUnavailable(resolvedModel);
        }
        AutomationProperties.SetName(nativePathStatus,UiText.Get(UiStrings.SettingsPaths));AutomationProperties.SetHelpText(nativePathStatus,help);
    }
    static string PathOrUnavailable(string path)=>System.IO.File.Exists(path)?path:UiText.Get(UiStrings.UnavailableLowercase);
    static TextBlock PathNote(string text){var note=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,FontSize=12};note.SetResourceReference(TextBlock.ForegroundProperty,"Muted");return note;}
    // Label and file name on one line; the full path is in the tooltip and can be copied.
    static FrameworkElement PathLine(UiString label,string path)
    {
        bool exists=System.IO.File.Exists(path);
        var line=new DockPanel{Margin=new Thickness(0,1,0,1),Background=Brushes.Transparent,ToolTip=exists?path:null};
        var caption=new TextBlock{Text=UiText.Get(label),FontSize=12,MinWidth=64,Margin=new Thickness(0,0,8,0)};caption.SetResourceReference(TextBlock.ForegroundProperty,"Muted");line.Children.Add(caption);
        var value=new TextBlock{Text=exists?System.IO.Path.GetFileName(path):UiText.Get(UiStrings.UnavailableLowercase),FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis};value.SetResourceReference(TextBlock.ForegroundProperty,exists?"Ink":"Muted");line.Children.Add(value);
        if(exists)
        {
            var copy=new MenuItem{Header=UiText.Get(UiStrings.MenuCopyPath)};copy.Click+=(_,_)=>{try{Clipboard.SetText(path);}catch(System.Runtime.InteropServices.ExternalException){}};
            line.ContextMenu=new ContextMenu{Items={copy}};
        }
        return line;
    }
    internal void SetBackdropStatus(bool requested,bool effective,string reason)
    {
        backdropRequested=requested;backdropEffective=effective;backdropReason=reason;backdropFeedback.Visibility=Visibility.Visible;
        backdropFeedback.Text=UiText.Get(!requested?UiStrings.SettingsBackdropOff:effective?UiStrings.SettingsBackdropActive:UiStrings.SettingsBackdropUnavailable,Tint);
        backdropFeedback.ToolTip=reason;
    }
    internal void SetApplyError(string error)
    {
        SetSaveStatus(false,error);saveStatus.Text=UiText.Get(UiStrings.SavedApplicationPending);retrySave.Visibility=Visibility.Collapsed;
    }
    internal void SetSavedForNextTasks()
    {
        string translated=UiText.Get(UiStrings.ChangesSavedWorkProgress);SetSaveStatus(true);saveStatus.Text=UiText.Get(UiStrings.SavedNextTasks);saveStatus.ToolTip=translated;
        saveError.Text=translated;saveError.Visibility=Visibility.Visible;
        AutomationProperties.SetHelpText(saveStatus,translated);AutomationProperties.SetHelpText(saveError,translated);
    }
    sealed class ChoiceLabelConverter(Func<string,UiString?>? labels):System.Windows.Data.IValueConverter
    {
        public object Convert(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>value is string option&&labels?.Invoke(option) is {} label?UiText.Get(label):value;
        public object ConvertBack(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>System.Windows.Data.Binding.DoNothing;
    }
    internal void SetEngineBusy(bool busy){engineBusy=busy;UpdateEngineAvailability();}
    void UpdateEngineAvailability()
    {
        foreach(var control in engineControls)
        {
            bool referenceInactive=ReferenceEquals(control,referenceDeviceChoice)&&Backend=="LlamaCpp";
            control.IsEnabled=!referenceInactive;
            control.ToolTip=referenceInactive?UiText.Get(UiStrings.SettingOnlyUsedPyTorch):engineBusy?UiText.Get(UiStrings.YouCanSaveChange):engineTooltips.GetValueOrDefault(control);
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
        settings.Typeface=Typeface;settings.SmoothScrolling=Smooth;settings.UseAnimations=Animations;settings.ThemeMode=SelectedTheme;settings.UILanguage=UILanguage;settings.UpdateCheckMode=UpdateMode;settings.UpdateChannel=UpdateChannels.Normalize(UpdateChannel);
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
        Device=settings.SemanticDevice;SemanticMode=SemanticModes.Normalize(settings.SemanticMode);Scope=settings.SemanticScope;
        restoringEngine=true;try{foreach(var restore in restoreEngineControls)restore();}finally{restoringEngine=false;}
    }
    internal void Flush(){saveTimer.Stop();if(!pending)return;pending=false;Changed?.Invoke();}
    void Finish(){bool saving=pending;Flush();if(saving&&!lastSaveSucceeded)return;CaptureEnded?.Invoke();Complete(true);}
    internal override bool GoBack(){bool saving=pending;Flush();if(saving&&!lastSaveSucceeded)return true;CaptureEnded?.Invoke();return false;}
}
