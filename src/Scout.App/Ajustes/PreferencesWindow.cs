using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;
internal sealed partial class PreferencesWindow : InternalPageWindow
{
    static readonly Type? LiquidThumbType=typeof(PreferencesWindow).Assembly.GetType("Scout.Glass.LiquidThumb");
    static readonly MethodInfo? GetLiquidThumbEnabledMethod=LiquidThumbType?.GetMethod("GetIsEnabled",BindingFlags.Public|BindingFlags.Static,null,new[]{typeof(DependencyObject)},null);
    static readonly MethodInfo? SetLiquidThumbEnabledMethod=LiquidThumbType?.GetMethod("SetIsEnabled",BindingFlags.Public|BindingFlags.Static,null,new[]{typeof(DependencyObject),typeof(bool)},null);
    static readonly Type? LiquidBrushesType=typeof(PreferencesWindow).Assembly.GetType("Scout.Glass.LiquidBrushes");
    static readonly MethodInfo? CreatePanelTintMethod=LiquidBrushesType?.GetMethod("CreatePanelTint",BindingFlags.Public|BindingFlags.Static,null,new[]{typeof(bool?)},null);
    static readonly SolidColorBrush DarkGlassDivider=CreateFrozenBrush(Color.FromArgb(0x22,0xFF,0xFF,0xFF));
    static readonly SolidColorBrush LightGlassDivider=CreateFrozenBrush(Color.FromArgb(0x1E,0x0F,0x17,0x2A));
    // White over the glass, by percentage. Nothing here is darker than what it lies on.
    static readonly TimeSpan SavedStays=TimeSpan.FromSeconds(2);
    static SolidColorBrush CreateFrozenBrush(Color color){var b=new SolidColorBrush(color);b.Freeze();return b;}
    static void EnableLiquidThumb(Control control)
    {
        if(SetLiquidThumbEnabledMethod is null||SystemParameters.HighContrast||ThemePalette.HighContrast)return;
        if(GetLiquidThumbEnabledMethod?.Invoke(null,new object[]{control}) is true)return;
        SetLiquidThumbEnabledMethod.Invoke(null,new object[]{control,true});
    }
    static Brush? TryCreatePanelTint()=>CreatePanelTintMethod?.Invoke(null,new object?[]{null}) as Brush;
    internal Action? CaptureStarted { get; set; }
    internal Action? CaptureEnded { get; set; }
    internal Action? Changed { get; set; }
    internal Action? OpenNtfs { get; set; }
    internal Action? OpenModels { get; set; }
    internal Action? ForgetQueryPreferences { get; set; }
    internal Action? OpenUpdates { get; set; }
    internal Action? OpenVoiceEnrollment { get; set; }
    internal Action? OpenMascotWizard { get; set; }
    internal Action? OpenWhatsNew { get; set; }
    Func<WindowsSearchPlanKind,Task<bool>>? applyWindowsSearchPlan;
    internal Func<WindowsSearchPlanKind,Task<bool>>? ApplyWindowsSearchPlan
    {
        get => applyWindowsSearchPlan;
        set { applyWindowsSearchPlan=value; refreshWindowsSearchUi?.Invoke(); }
    }
    Action? refreshWindowsSearchUi;
    internal Func<bool>? IsKeyBridgeInstalled { get; set; }
    /// <summary>It works, but it is from before the key could be held.</summary>
    internal Func<bool>? IsKeyBridgeOld { get; set; }
    /// <summary>The helper is set up, but for another copy of Scout.</summary>
    internal Func<bool>? IsKeyBridgeElsewhere { get; set; }
    internal Func<(bool Connected,string Text)>? CalendarStatus { get; set; }
    /// <summary>Gives back what went wrong, or null.</summary>
    internal Func<string,Task<string?>>? ConnectCalendar { get; set; }
    internal Func<Task>? ForgetCalendar { get; set; }
    internal Action RefreshCalendar { get; private set; }=()=>{};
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
    internal bool Smooth,Semantic,Backdrop,LiquidRefraction,WakeWordEnabled,SpeechEnhancerEnabled,LowerMusic,UseWindowsKey,HoldWindowsToTalk,Startup,Compact,AutoFavorites,LastOpened,Animations,QueryLearning;
    internal string Entrance=EntranceModes.Capsule,WidgetBounce=WidgetBounces.Soft;
    internal string SpeechLanguage,MicrophoneId,TalkPlace;
    internal List<string> EnabledWebWidgets,EnabledOwnWidgets,QuietWidgets,QuotingWidgets;
    internal string TimerTone,TimerToneFile;
    internal bool TimerOnScreen;
    /// <summary>Plays a tone of the timer once.</summary>
    internal Action<string,string>? TryTone { get; set; }
    /// <summary>Asked before a page is turned off, with the pages that are on.</summary>
    internal Func<string,IReadOnlyList<string>,bool>? MayTurnOffPage { get; set; }
    /// <summary>How the account of a web page is, its icon, and what its button does.</summary>
    internal Func<string,WebAccount>? AccountOf { get; set; }
    internal Func<WebWidgetDescriptor,System.Windows.Media.Imaging.BitmapSource?>? PageIcon { get; set; }
    internal Action<string>? PressAccount { get; set; }
    internal Action RefreshAccounts { get; private set; }=()=>{};
    /// <summary>What was answered to each page, and changing it; with nothing, the page asks again.</summary>
    internal Func<IReadOnlyList<PageAnswer>>? PermissionsNow { get; set; }
    internal Action<string,PageAsk,bool?>? ChangePermission { get; set; }
    internal Action RefreshPermissions { get; private set; }=()=>{};
    internal bool FrostFromDesktop;
    internal int Tint,LiquidGlassIntensity,GlassRelief;
    Action? refreshGlassIntensityLabel;
    Button? voiceEnrollmentButton;
    bool hasVoiceProfile;
    readonly DispatcherTimer saveTimer=new(){Interval=TimeSpan.FromMilliseconds(200)};
    readonly Button retrySave=new(){Content=UiText.Get(UiStrings.SettingsRetry),Margin=new Thickness(8,0,0,0),Visibility=Visibility.Collapsed};
    readonly TextBlock saveStatus=new(){Text=UiText.Get(UiStrings.SettingsAutoSave),FontSize=12.5,Opacity=0,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock empty=new(){Text=UiText.Get(UiStrings.SettingsEmpty),Margin=new Thickness(4,24,4,24)};
    readonly TextBlock saveError=new(){TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new Thickness(2,0,2,10),Visibility=Visibility.Collapsed};
    // Resolved engine files: one compact line each (file name; full path in tooltip and copy menu).
    readonly StackPanel nativePathStatus=new(){Width=235*Glass.TextScale.Row};
    readonly GlassPreview glassPreview=new();
    readonly TextBlock backdropFeedback=new(){TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new Thickness(0,4,0,0),Visibility=Visibility.Collapsed};
    bool backdropRequested,backdropEffective;
    string backdropReason="";
    readonly TextBox filter=new(){Name="SettingsFilter",ToolTip=UiText.Get(UiStrings.SearchSettings)};
    readonly StackPanel rows=new();
    readonly List<Border> rowBorders=new();
    readonly DispatcherTimer savedTimer=new(){Interval=SavedStays};
    readonly Dictionary<FrameworkElement,UiString> groupOf=new();
    readonly Dictionary<PreferenceSection,(FrameworkElement Plain,FrameworkElement Accent,TextBlock Caption)> sectionMarks=new();
    readonly List<StackPanel> cards=new();
    List<FrameworkElement> shownRows=new();string shownTitles="";
    readonly List<(PreferenceSection Section,string Search,FrameworkElement Row)> entries=new();
    readonly Dictionary<PreferenceSection,Button> sections=new();
    readonly List<ComboBox> choices=new();
    ComboBox? colorChoice;
    // What is seen in place of a list when its options are few and short.
    readonly Dictionary<ComboBox,Scout.Glass.LiquidSegments> choiceRows=new();
    internal bool CloseOpenChoice()
    {
        var open=choices.FirstOrDefault(c=>c.IsDropDownOpen);
        if(open is null)return false;
        open.IsDropDownOpen=false;
        open.Focus();
        return true;
    }
    readonly Dictionary<ComboBox,Func<string,UiString?>?> choiceLabels=new();
    readonly Dictionary<ComboBox,Func<string,string?>?> choiceDisplayTexts=new();
    // Stored OCR language for automatic selection.
    const string AutomaticOcrLanguage="";
    readonly Dictionary<FrameworkElement,UiString> accessibleNames=new();
    readonly HashSet<FrameworkElement> hiddenRows=new();
    Expander? advancedEngine;
    string resolvedRuntime="",resolvedModel="";
    string? resolvedError;
    bool enginePathsResolved;
    readonly List<FrameworkElement> advancedEngineRows=new();
    Action? updateMascot;
    PreferenceSection section;bool pending,lastSaveSucceeded=true;
    internal PreferencesWindow(ScoutSettings settings,PreferenceSection initialSection=PreferenceSection.General,string[]? ocrLanguages=null,Func<FrameworkElement>? storageContentFactory=null,Func<FrameworkElement>? statusContentFactory=null)
    {
        // Reading the disk or what Scout is doing costs something, so these two are built when someone goes to see them.
        lateSections[PreferenceSection.Status]=new("estado diagnostico diagnosticos progreso indice tarea tareas scout status diagnostics progress index task",statusContentFactory??(()=>Missing(UiStrings.StatusPage)));
        lateSections[PreferenceSection.Storage]=new("almacenamiento storage disco disk scout espacio space",storageContentFactory??(()=>Missing(UiStrings.TrayStorage)));
        static FrameworkElement Missing(UiString name)=>new TextBlock{Text=UiText.Get(name),Margin=new Thickness(0,16,0,0)}.UseTheme(TextBlock.ForegroundProperty,"Ink");
        // Snapshot all sections before creating controls. An edit must never
        // overwrite another section with an uninitialized field's default.
        Modifiers=settings.HotkeyModifiers;VirtualKey=settings.HotkeyKey;ReadShortcuts(settings);ReadModes(settings);
        Typeface=settings.Typeface;Device=settings.SemanticDevice;Scope=settings.SemanticScope;SemanticMode=SemanticModes.Normalize(settings.SemanticMode);
        MonitorMode=settings.MonitorMode;IconPack=settings.IconPack;BrandShape="Scout";BrandColor=settings.BrandColor;SelectedTheme=settings.ThemeMode;UILanguage=ScoutLocalization.NormalizeLanguage(settings.UILanguage);UpdateMode=settings.UpdateCheckMode;UpdateChannel=UpdateChannels.Normalize(settings.UpdateChannel);
        Backend=settings.SemanticBackend;NativeDevice=settings.SemanticNativeDevice;NativeRuntimePath=settings.SemanticNativeRuntimePath;NativeModelPath=settings.SemanticNativeModelPath;
        Media=System.Text.Json.JsonSerializer.Deserialize<MediaOptions>(System.Text.Json.JsonSerializer.Serialize(settings.Media))??new();
        FrostFromDesktop=settings.FrostFromDesktop;Smooth=settings.SmoothScrolling;Semantic=settings.SemanticEnabled;Backdrop=settings.UseBackdrop;LiquidRefraction=settings.LiquidRefraction;LiquidGlassIntensity=Math.Clamp(settings.LiquidGlassIntensity,0,100);if(LiquidGlassIntensity==0&&LiquidRefraction)LiquidGlassIntensity=65;LiquidRefraction=LiquidGlassIntensity>=15;
        WakeWordEnabled=settings.WakeWordEnabled;SpeechEnhancerEnabled=settings.SpeechEnhancerEnabled;SpeechLanguage=string.IsNullOrWhiteSpace(settings.SpeechLanguage)?"auto":settings.SpeechLanguage;MicrophoneId=settings.MicrophoneId??"";TalkPlace=TalkPlaces.Normalize(settings.TalkPlace);LowerMusic=settings.LowerMusicForOthers;
        EnabledWebWidgets=[..settings.EnabledWebWidgets];EnabledOwnWidgets=[..settings.EnabledOwnWidgets];QuietWidgets=[..settings.QuietWidgets];QuotingWidgets=[..settings.QuotingWidgets];
        WidgetBounce=WidgetBounces.Normalize(settings.WidgetBounce);TimerTone=TimerTones.Normalize(settings.TimerTone);TimerToneFile=settings.TimerToneFile??"";TimerOnScreen=settings.TimerOnScreen;
        hasVoiceProfile=!string.IsNullOrWhiteSpace(settings.WakeWordProfileJson);
        UseWindowsKey=settings.UseWindowsKey;HoldWindowsToTalk=settings.HoldWindowsToTalk;
        Startup=settings.StartWithWindows;Compact=settings.CompactLauncher;AutoFavorites=settings.AutomaticFavorites;LastOpened=settings.ShowLastOpened;QueryLearning=settings.QueryLearningEnabled;Animations=settings.UseAnimations;Entrance=EntranceModes.Normalize(settings.Entrance);Tint=settings.BackdropTint;
        section=initialSection;
        Style=(Style)Application.Current.FindResource("ScoutWindow");Title="Scout · "+UiText.Get(PreferenceSections.Label(section));Width=760;Height=620;MinWidth=600;MinHeight=420;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        this.UseTheme(Control.ForegroundProperty,"Ink");
        var root=new DockPanel{Margin=new Thickness(14,2,14,8)};root.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,"Ink");Content=root;
        var footer=new Grid{Margin=new Thickness(0,14,0,0)};footer.ColumnDefinitions.Add(new());footer.ColumnDefinitions.Add(new(){Width=GridLength.Auto});DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var state=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        var backLabel=new TextBlock{VerticalAlignment=VerticalAlignment.Center};
        var esc=new TextBlock{Text="Esc",FontSize=12,VerticalAlignment=VerticalAlignment.Center};
        var keycap=new Border{Padding=new Thickness(6,1,6,1),CornerRadius=new CornerRadius(5),Margin=new Thickness(8,0,0,0),Child=esc,VerticalAlignment=VerticalAlignment.Center};
        keycap.SetResourceReference(Border.BackgroundProperty,"ChipBrush");
        var backContent=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        backContent.Children.Add(backLabel);backContent.Children.Add(keycap);
        var back=new Button{Content=backContent,MinWidth=108};back.SetResourceReference(StyleProperty,"QuietButton");
        AutomationProperties.SetAcceleratorKey(back,"Esc");
        back.Click+=(_,_)=>Finish();state.Children.Add(back);
        saveStatus.SetResourceReference(TextBlock.ForegroundProperty,"Muted");footer.Children.Add(state);
        var done=new Button{Content=UiText.Get(UiStrings.SettingsDone),MinWidth=108,IsDefault=true};done.SetResourceReference(StyleProperty,"PrimaryButton");done.Click+=(_,_)=>Finish();Grid.SetColumn(done,1);footer.Children.Add(done);
        var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        // The status starts on the same line as the settings, under it the sections and their groups.
        var navigationLine=new Grid{Margin=new Thickness(0,0,0,16)};top.Children.Add(navigationLine);
        navigationLine.ColumnDefinitions.Add(new(){Width=new GridLength(SectionsWidth)});navigationLine.ColumnDefinitions.Add(new());navigationLine.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        saveStatus.Margin=new Thickness(4,0,12,0);Grid.SetColumn(saveStatus,1);
        // Large text leaves no room between the title and the search.
        if(Glass.TextScale.IsLarge)state.Children.Add(saveStatus);else navigationLine.Children.Add(saveStatus);
        savedTimer.Tick+=(_,_)=>{savedTimer.Stop();if(!pending&&lastSaveSucceeded)ShowStatus(false);};
        var navigation=new StackPanel{Width=SectionsWidth-16,Margin=new Thickness(0,0,16,0)};
        var sectionScroll=new ScrollViewer{Content=navigation,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};Glass.ScrollEdge.SetSize(sectionScroll,16);root.Children.Add(sectionScroll);
        var heading=new TextBlock{FontSize=20,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0,0,0)};
        UiText.Bind(heading,TextBlock.TextProperty,UiStrings.KindSettings);
        navigationLine.Children.Add(heading);
        foreach(var name in PreferenceSections.All)
        {
            var button=new Button{Content=UiText.Get(PreferenceSections.Label(name)),Padding=new Thickness(12,7,8,7),MinHeight=36,HorizontalContentAlignment=HorizontalAlignment.Left,BorderThickness=new Thickness(0),Margin=new Thickness(0,0,0,4)};button.SetResourceReference(StyleProperty,"QuietButton");
            button.Click+=(_,_)=>{filter.Clear();SelectSection(name);contentViewer?.ScrollToTop();};sections.Add(name,button);navigation.Children.Add(button);
        }
        AutomationProperties.SetName(filter,UiText.Get(UiStrings.SearchSettings));accessibleNames[filter]=UiStrings.SearchSettings;filter.ToolTip=UiText.Get(UiStrings.SearchSettings);filter.Padding=new Thickness(34,7,10,7);var searchLine=new Grid{Width=236*Glass.TextScale.Row,Margin=new Thickness(0,0,6,0)};Grid.SetColumn(searchLine,2);navigationLine.Children.Add(searchLine);searchLine.Children.Add(filter);
        var searchIcon=UiIcons.CreateMaterialIcon("search",15,"Muted");searchIcon.HorizontalAlignment=HorizontalAlignment.Left;searchIcon.VerticalAlignment=VerticalAlignment.Center;searchIcon.Margin=new Thickness(12,0,0,0);searchLine.Children.Add(searchIcon);
        // Align with the native text origin: padding + border + TextBoxView's
        // two-DIP editing inset, rather than compensating with duplicate padding.
        var hint=new TextBlock{Name="SettingsFilterHint",Text=UiText.Get(UiStrings.SettingsFilter),Margin=new Thickness(37,0,10,0),VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};hint.SetResourceReference(TextBlock.ForegroundProperty,"Muted");searchLine.Children.Add(hint);filter.TextChanged+=(_,_)=>hint.Visibility=filter.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        saveError.SetResourceReference(TextBlock.ForegroundProperty,"Ink");top.Children.Add(saveError);
        retrySave.Click+=(_,_)=>{pending=true;Flush();};state.Children.Add(retrySave);
        var contentScroll=new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        contentViewer=contentScroll;
        // The room of the bar is always kept: cards never change width between sections.
        rows.SetBinding(MarginProperty,new System.Windows.Data.Binding(nameof(ScrollViewer.ComputedVerticalScrollBarVisibility)){Source=contentScroll,Converter=new BarRoomConverter()});
        rows.MaxWidth=640*Glass.TextScale.Row;
        root.Children.Add(contentScroll);
        Choice(PreferenceSection.General,UiStrings.SettingsLanguage,UiStrings.SettingsLanguageHintBrief,"material:globe",new[]{ScoutLocalization.DisplayName("es-MX"),ScoutLocalization.DisplayName("en-US")},ScoutLocalization.DisplayName(UILanguage),value=>UILanguage=value==ScoutLocalization.DisplayName("en-US")?"en-US":"es-MX");
        Choice(PreferenceSection.Appearance,UiStrings.SettingsTheme,UiStrings.SettingsThemeHint,"material:palette",new[]{ThemeModes.System,ThemeModes.Light,ThemeModes.Dark},SelectedTheme,value=>SelectedTheme=value,ThemeModes.Label);
        Choice(PreferenceSection.Appearance,UiStrings.SettingsColor,UiStrings.SettingsColorHintBrief,"material:palette",new[]{"ShellCyan","ShellViolet","Cyan","Violet","Amber","Coral"},BrandColor,value=>BrandColor=value,option=>option switch {"ShellCyan"=>UiStrings.AccentNameShellCyan,"ShellViolet"=>UiStrings.AccentNameShellViolet,"Cyan"=>UiStrings.AccentNameCyan,"Violet"=>UiStrings.AccentNameViolet,"Amber"=>UiStrings.AccentNameAmber,"Coral"=>UiStrings.AccentNameCoral,_=>null});
        Choice(PreferenceSection.Updates,UiStrings.UpdatesTitle,UiStrings.UpdatesPreferenceHint,"material:changelog",new[]{UpdateModes.Notify,UpdateModes.Manual},UpdateMode==UpdateModes.Manual?UpdateModes.Manual:UpdateModes.Notify,value=>UpdateMode=value,UpdateModes.Label);
        Choice(PreferenceSection.Updates,UiStrings.UpdatesChannelTitle,UiStrings.UpdatesChannelHint,"material:changelog",new[]{UpdateChannels.All,UpdateChannels.Stable},UpdateChannels.Normalize(UpdateChannel),value=>UpdateChannel=value,UpdateChannels.Label);
        var updates=new Button{Content=UiText.Get(UiStrings.UpdatesCheck),MinWidth=150};updates.Click+=(_,_)=>{Flush();OpenUpdates?.Invoke();};Row(PreferenceSection.Updates,UiStrings.UpdatesCheck,UiStrings.UpdatesCheckHint,"material:changelog",updates);
        var mascotWizard=new Button{Content=UiText.Get(UiStrings.SettingsMascotWizardOpen),MinWidth=150};mascotWizard.Click+=(_,_)=>{Flush();OpenMascotWizard?.Invoke();};Row(PreferenceSection.General,UiStrings.SettingsMascotWizard,UiStrings.SettingsMascotWizardHint,"material:wizard",mascotWizard,"asistente configuracion mascota onboarding wizard setup");
        var whatsNew=new Button{Content=UiText.Get(UiStrings.SettingsWhatsNewOpen),MinWidth=150};whatsNew.Click+=(_,_)=>{Flush();OpenWhatsNew?.Invoke();};Row(PreferenceSection.Updates,UiStrings.SettingsWhatsNew,UiStrings.SettingsWhatsNewHint,"material:changelog",whatsNew,"novedades version cambios release notes whats new");
        Row(PreferenceSection.Appearance,UiStrings.SettingsGlassPreview,UiStrings.SettingsGlassPreviewHint,"material:sparkles",glassPreview,"muestra vista previa preview sample");
        Toggle(PreferenceSection.Appearance,UiStrings.SettingsTransparency,UiStrings.SettingsTransparencyHintBrief,"material:layers",Backdrop,value=>{Backdrop=value;ShowGlassRows();ApplyFilter();},backdropFeedback);
        var tint=new Slider{Name="BackdropTint",Minimum=TintStops[0].Value,Maximum=TintStops[^1].Value,Value=Math.Clamp(Tint,TintStops[0].Value,TintStops[^1].Value),TickFrequency=1,IsSnapToTickEnabled=true,VerticalAlignment=VerticalAlignment.Center};tint.SetResourceReference(StyleProperty,"ModernSlider");tint.Margin=OnTheTitleLine;EnableLiquidThumb(tint);
        glassRows[0]=Row(PreferenceSection.Appearance,UiStrings.SettingsTint,UiStrings.SettingsTintHintBrief,"material:brightness",TintPanel(tint),"cristal opacidad fondo oscurecimiento");AutomationProperties.SetName(tint,UiText.Get(UiStrings.SettingsTintAccessible));accessibleNames[tint]=UiStrings.SettingsTintAccessible;
        tint.ValueChanged+=(_,_)=>{Tint=(int)tint.Value;MarkChanged(true);};
        var glassPanel=new StackPanel{Width=300*Glass.TextScale.Row};
        var glassSlider=new Slider{Name="LiquidGlassIntensity",Minimum=0,Maximum=100,Value=LiquidGlassIntensity,TickFrequency=5,IsSnapToTickEnabled=true,VerticalAlignment=VerticalAlignment.Center};glassSlider.SetResourceReference(StyleProperty,"ModernSlider");glassSlider.Margin=OnTheTitleLine;EnableLiquidThumb(glassSlider);
        var glassValueLabel=new TextBlock();
        void UpdateGlassIntensityLabel(){int pct=Math.Clamp(LiquidGlassIntensity,0,100);glassValueLabel.Text=$"{pct} %";}
        refreshGlassIntensityLabel=UpdateGlassIntensityLabel;
        UpdateGlassIntensityLabel();
        glassPanel.Children.Add(WithValue(glassSlider,glassValueLabel));
        var glassCaptureNote=new TextBlock{FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)}.UseTheme(TextBlock.ForegroundProperty,"Muted");
        UiText.Bind(glassCaptureNote,TextBlock.TextProperty,UiStrings.SettingsLiquidRefractionCaptureNote);
        glassPanel.Children.Add(glassCaptureNote);
        glassRows[1]=Row(PreferenceSection.Appearance,UiStrings.SettingsGlassIntensity,UiStrings.SettingsGlassIntensityHint,"material:sparkles",glassPanel,"cristal liquido esmerilado frosted liquid glass refraction refraccion");
        AutomationProperties.SetName(glassSlider,UiText.Get(UiStrings.SettingsGlassIntensity));accessibleNames[glassSlider]=UiStrings.SettingsGlassIntensity;
        glassSlider.ValueChanged+=(_,_)=>{FrostFromDesktop=LiquidRefraction||FrostFromDesktop;LiquidGlassIntensity=(int)Math.Round(glassSlider.Value);LiquidRefraction=LiquidGlassIntensity>=15;UpdateGlassIntensityLabel();MarkChanged(true);};
        GlassRelief=Math.Clamp(settings.GlassRelief,0,100);
        var edge=new Slider{Name="GlassRelief",Minimum=0,Maximum=100,Value=GlassRelief,TickFrequency=1,IsSnapToTickEnabled=true};
        edge.SetResourceReference(StyleProperty,"ModernSlider");edge.Margin=OnTheTitleLine;
        EnableLiquidThumb(edge);
        AutomationProperties.SetName(edge,UiText.Get(UiStrings.GlassRelief));
        accessibleNames[edge]=UiStrings.GlassRelief;
                var edgeValue=new TextBlock{Text=$"{GlassRelief} %"};
        var edgePanel=WithValue(edge,edgeValue);
        glassRows[2]=Row(PreferenceSection.Appearance,UiStrings.GlassRelief,UiStrings.GlassReliefHint,"material:layers",edgePanel,"relieve bordes glass depth");ShowGlassRows();ShowGlassPreview();
        edge.ValueChanged+=(_,_)=>{GlassRelief=(int)Math.Round(edge.Value);edgeValue.Text=$"{GlassRelief} %";MarkChanged(true);};
        Choice(PreferenceSection.Appearance,UiStrings.SettingsFont,UiStrings.SettingsFontHint,"Aa",new[]{"Google Sans","Inter","Segoe UI","Arial"},Typeface,value=>Typeface=value);
        Toggle(PreferenceSection.Appearance,UiStrings.SettingsMotion,UiStrings.SettingsMotionHint,"material:play",Animations,value=>Animations=value);
        Choice(PreferenceSection.Appearance,UiStrings.SettingsEntrance,UiStrings.SettingsEntranceHint,"material:layers",EntranceModes.All,Entrance,value=>Entrance=value,EntranceModes.Label,"capsula entrada salida animacion capsule open close");
        Choice(PreferenceSection.General,UiStrings.SettingsMonitor,UiStrings.SettingsMonitorHint,"\uE7F4",new[]{MonitorModes.Cursor,MonitorModes.Primary,MonitorModes.Previous},MonitorMode,value=>MonitorMode=value,MonitorModes.Label);
        AddOpeningRow();
        Toggle(PreferenceSection.Shortcuts,UiStrings.SettingsWindowsKey,UiStrings.SettingsWindowsKeyHint,"\uE782",UseWindowsKey,value=>UseWindowsKey=value);
        Toggle(PreferenceSection.Shortcuts,UiStrings.SettingsHoldWindows,UiStrings.SettingsHoldWindowsHint,"material:mic",HoldWindowsToTalk,value=>HoldWindowsToTalk=value);
        var keyBridgeButton=new Button{MinWidth=130};
        var keyBridgeElsewhere=new TextBlock{FontSize=12.5,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)};
        UiText.Bind(keyBridgeElsewhere,TextBlock.TextProperty,UiStrings.SettingsKeyBridgeElsewhere);
        void RefreshKeyBridgeButton()
        {
            bool installed=IsKeyBridgeInstalled?.Invoke()==true;
            bool available=installed||CanPrepareKeyBridge?.Invoke()==true;
            keyBridgeButton.IsEnabled=available&&ToggleKeyBridge is not null;
            bool old=installed&&HoldWindowsToTalk&&IsKeyBridgeOld?.Invoke()==true;
            bool elsewhere=!installed&&IsKeyBridgeElsewhere?.Invoke()==true;
            UiText.Bind(keyBridgeElsewhere,TextBlock.TextProperty,old?UiStrings.SettingsKeyBridgeOld:UiStrings.SettingsKeyBridgeElsewhere);
            keyBridgeElsewhere.Visibility=elsewhere||old?Visibility.Visible:Visibility.Collapsed;
            keyBridgeButton.Content=UiText.Get(old?UiStrings.SettingsKeyBridgeUpdate:installed?UiStrings.SettingsKeyBridgeRemove:!available?UiStrings.SettingsKeyBridgeUnavailable:elsewhere?UiStrings.SettingsKeyBridgeMove:UiStrings.SettingsKeyBridgePrepare);
        }
        RefreshKeyBridgeButton();
        keyBridgeButton.Click+=async(_, _)=>
        {
            if(ToggleKeyBridge is null)return;
            keyBridgeButton.IsEnabled=false;
            try{await ToggleKeyBridge();}
            finally{RefreshKeyBridgeButton();}
        };
        Row(PreferenceSection.Shortcuts,UiStrings.SettingsKeyBridge,UiStrings.SettingsKeyBridgeHint,"\uE782",keyBridgeButton,"tecla windows auxiliar keybridge elevado uac administrador de tareas inicio",keyBridgeElsewhere);
        AddShortcutRows();
        Toggle(PreferenceSection.General,UiStrings.SettingsStartup,UiStrings.SettingsStartupHint,"\uE72D",Startup,value=>Startup=value);
        var ntfs=new Button{Content=UiText.Get(UiStrings.UpdateSee),MinWidth=112};
        ntfs.Click+=(_,_)=>{Flush();OpenNtfs?.Invoke();};
        Row(PreferenceSection.Search,UiStrings.SettingsNtfs,UiStrings.SettingsNtfsHintBrief,"material:folder",ntfs,"MFT USN NTFS núcleo indexación permisos disco");
        Toggle(PreferenceSection.Appearance,UiStrings.SettingsCompact,UiStrings.SettingsCompactHint,"material:compact",Compact,value=>Compact=value);
        Toggle(PreferenceSection.Search,UiStrings.SettingsFavorites,UiStrings.SettingsFavoritesHintBrief,"material:star",AutoFavorites,value=>AutoFavorites=value);
        Toggle(PreferenceSection.Search,UiStrings.SettingsOpened,UiStrings.SettingsOpenedHint,"material:folder",LastOpened,value=>LastOpened=value);
        Toggle(PreferenceSection.Search,UiStrings.SettingsLearning,UiStrings.SettingsLearningHintBrief,"material:star",QueryLearning,value=>QueryLearning=value);
        var forgetQueries=new Button{Content=ButtonContent.WithTrash(UiText.Get(UiStrings.SettingsForget)),MinWidth=150};forgetQueries.SetResourceReference(StyleProperty,"DestroyButton");forgetQueries.Click+=(_,_)=>ForgetQueryPreferences?.Invoke();
        Row(PreferenceSection.Search,UiStrings.SettingsLocalSearch,UiStrings.SettingsLocalSearchHintBrief,"material:close",forgetQueries,"privacidad historial consultas olvidar");
        Toggle(PreferenceSection.Appearance,UiStrings.SettingsScroll,UiStrings.SettingsScrollHint,"material:sliders",Smooth,value=>Smooth=value);
        Choice(PreferenceSection.Appearance,UiStrings.SettingsIcons,UiStrings.SettingsIconHint,"material:sliders",new[]{"Lucide","Tabler","Material Symbols"},IconPack,value=>IconPack=value);
        var enrollButton=new Button{MinWidth=150};
        voiceEnrollmentButton=enrollButton;
        RefreshVoiceEnrollmentStatus(hasVoiceProfile);
        enrollButton.Click+=(_,_)=>{Flush();OpenVoiceEnrollment?.Invoke();};
        Row(PreferenceSection.Voice,UiStrings.SettingsVoiceEnrollment,UiStrings.SettingsVoiceEnrollmentHint,"material:mic",enrollButton,"hey scout voz perfil voice enrollment");
        Toggle(PreferenceSection.Voice,UiStrings.SettingsWakeWord,UiStrings.SettingsWakeWordHint,"material:mic",WakeWordEnabled,value=>WakeWordEnabled=value);
        Choice(PreferenceSection.Voice,UiStrings.SettingsTalkPlace,UiStrings.SettingsTalkPlaceHint,"material:mic",TalkPlaces.All,TalkPlace,value=>TalkPlace=value,TalkPlaces.Label,"voz hablar escucha capsula asoma orilla voice talk listen capsule edge");
        AddModeRows();
        Toggle(PreferenceSection.Voice,UiStrings.SettingsLowerMusic,UiStrings.SettingsLowerMusicHint,"material:mic",LowerMusic,value=>LowerMusic=value);
        Toggle(PreferenceSection.Voice,UiStrings.SettingsSpeechEnhancer,UiStrings.SettingsSpeechEnhancerHint,"material:mic",SpeechEnhancerEnabled,value=>SpeechEnhancerEnabled=value);
        Choice(PreferenceSection.Voice,UiStrings.SettingsSpeechLanguage,UiStrings.SettingsSpeechLanguageHint,"material:globe",new[]{"auto","es","en"},SpeechLanguage,value=>SpeechLanguage=value,value=>value switch{"auto"=>UiStrings.SettingsAuto,"es"=>UiStrings.SpeechSpanish,"en"=>UiStrings.SpeechEnglish,_=>null},"voz dictado idioma voice dictation language");
        var microphoneNames=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var microphoneOptions=new List<string>{""};
        // Drawn with what Windows answered last; what has changed since then is added when it answers again.
        var facts=WindowsFacts.Last;
        void Microphones(IEnumerable<CaptureDeviceInfo> found,Action<string> add)
        {
            foreach(var microphone in found)
            {
                if(string.IsNullOrWhiteSpace(microphone.Id)||microphoneNames.ContainsKey(microphone.Id))continue;
                microphoneNames[microphone.Id]=string.IsNullOrWhiteSpace(microphone.FriendlyName)?microphone.Id:microphone.FriendlyName;
                add(microphone.Id);
            }
        }
        Microphones(facts.Microphones,microphoneOptions.Add);
        var microphoneChoice=Choice(
            PreferenceSection.Voice,
            UiStrings.SettingsMicrophone,
            UiStrings.SettingsMicrophoneHint,
            "material:mic",
            microphoneOptions.ToArray(),
            MicrophoneId,
            value=>MicrophoneId=value,
            value=>string.IsNullOrEmpty(value)?UiStrings.SettingsMicrophoneDefault:null,
            "microfono microphone dispositivo entrada audio input device voz voice",
            value=>microphoneNames.TryGetValue(value,out var name)?name:null);

        var wsearchNote=new TextBlock{TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new Thickness(0,4,0,0)};
        var wsearchButton=new Button{MinWidth=150};
        var wsearchStatus=facts.Search;
        async Task AskWindowsAgain()
        {
            var now=await WindowsFacts.Read();
            wsearchStatus=now.Search;RefreshWindowsSearchUi();
            Microphones(now.Microphones,id=>{if(!microphoneChoice.Items.Contains(id))microphoneChoice.Items.Add(id);else microphoneChoice.Items.Refresh();});
        }
        void RefreshWindowsSearchUi()
        {
            // The advisor explains itself in English; these are the sentences the wizard uses for the same states.
            wsearchNote.Text=UiText.Get(!wsearchStatus.ServiceInstalled?UiStrings.WizardSearchAbsent
                :wsearchStatus.CanOfferOptInDisable?UiStrings.WizardSearchActive
                :wsearchStatus.StartMode==WindowsSearchStartMode.Disabled?UiStrings.WizardSearchOff:UiStrings.WizardSearchManual);
            if(!wsearchStatus.ServiceInstalled)
            {
                wsearchButton.Content=UiText.Get(UiStrings.SettingsWindowsSearchUnavailable);
                wsearchButton.IsEnabled=false;
            }
            else if(wsearchStatus.CanOfferOptInDisable)
            {
                wsearchButton.Content=UiText.Get(UiStrings.SettingsWindowsSearchDisable);
                wsearchButton.IsEnabled=ApplyWindowsSearchPlan is not null;
            }
            else
            {
                wsearchButton.Content=UiText.Get(UiStrings.SettingsWindowsSearchRestore);
                wsearchButton.IsEnabled=ApplyWindowsSearchPlan is not null;
            }
        }
        refreshWindowsSearchUi=RefreshWindowsSearchUi;
        RefreshWindowsSearchUi();
        wsearchButton.Click+=async(_, _)=>
        {
            if(ApplyWindowsSearchPlan is null||!wsearchStatus.ServiceInstalled)return;
            wsearchButton.IsEnabled=false;
            try
            {
                var kind=wsearchStatus.CanOfferOptInDisable?WindowsSearchPlanKind.Disable:WindowsSearchPlanKind.Restore;
                await ApplyWindowsSearchPlan(kind);
            }
            finally{await AskWindowsAgain();}
        };
        AskWindowsAgain().Observe("settings-windows");
        Row(PreferenceSection.Search,UiStrings.SettingsWindowsSearch,UiStrings.SettingsWindowsSearchHint,"material:search",wsearchButton,"windows search wsearch indexador",wsearchNote);
        AddWidgetRows();
        Toggle(PreferenceSection.Semantic,UiStrings.SettingsMeaning,UiStrings.SettingsMeaningHint,"material:sparkles",Semantic,value=>Semantic=value);
        Toggle(PreferenceSection.Semantic,UiStrings.SettingsOcr,UiStrings.SettingsOcrHintBrief,"material:image",Media.OcrEnabled,value=>Media.OcrEnabled=value);
        Toggle(PreferenceSection.Semantic,UiStrings.SettingsPdfOcr,UiStrings.SettingsPdfOcrHintBrief,"material:image",Media.PdfSelectiveOcrEnabled,value=>Media.PdfSelectiveOcrEnabled=value);
        var languages=ocrLanguages??Array.Empty<string>();
        Choice(PreferenceSection.Semantic,UiStrings.SettingsImageLanguage,languages.Length==0?UiStrings.SettingsOcrMissing:UiStrings.SettingsOcrLanguageHint,"material:globe",new[]{AutomaticOcrLanguage}.Concat(languages).ToArray(),Media.OcrLanguage,value=>Media.OcrLanguage=value,value=>value==AutomaticOcrLanguage?UiStrings.SettingsAuto:null);
        Toggle(PreferenceSection.Semantic,UiStrings.SettingsMedia,UiStrings.SettingsMediaHintBrief,"material:image",Media.NativeMultimodalEnabled,value=>Media.NativeMultimodalEnabled=value);
        Toggle(PreferenceSection.Semantic,UiStrings.SettingsAudio,UiStrings.SettingsAudioHintBrief,"material:mic",Media.AsrEnabled,value=>Media.AsrEnabled=value);
        var models=new Button{Content=UiText.Get(UiStrings.SettingsConfigure),MinWidth=112};
        models.Click+=(_,_)=>{Flush();OpenModels?.Invoke();};
        Row(PreferenceSection.Semantic,UiStrings.SettingsModels,UiStrings.SettingsModelsHint,"material:database",models,"modelos descargar whisper transcripción voz models download speech");
        var backend=Choice(PreferenceSection.Semantic,UiStrings.SettingsEngine,SemanticEngineSession.ReferenceAvailable?UiStrings.SettingsEngineHintBrief:UiStrings.SettingsNativeOnlyHintBrief,"material:settings",SemanticEngineSession.ReferenceAvailable||Backend!="LlamaCpp"?new[]{"PyTorch FP32","llama.cpp Q8 · experimental"}:new[]{"llama.cpp Q8 · experimental"},Backend=="LlamaCpp"?"llama.cpp Q8 · experimental":"PyTorch FP32",value=>Backend=value.StartsWith("llama.cpp",StringComparison.Ordinal)?"LlamaCpp":"Pytorch");engineControls.Add(backend);
        restoreEngineControls.Add(()=>backend.SelectedItem=Backend=="LlamaCpp"?"llama.cpp Q8 · experimental":"PyTorch FP32");
        bool nativeOnly=!SemanticEngineSession.ReferenceAvailable&&Backend=="LlamaCpp";
        if(nativeOnly)
        {
            HideEngineRow(backend);
            Row(PreferenceSection.Semantic,UiStrings.SettingsEngine,UiStrings.SettingsEngineInstalled,"material:settings",new TextBlock{Text="llama.cpp · GGUF Q8",TextWrapping=TextWrapping.Wrap,MaxWidth=235}.UseTheme(TextBlock.ForegroundProperty,"Ink"));
        }
        var nativeDevice=Choice(PreferenceSection.Semantic,UiStrings.SettingsNativeDevice,UiStrings.SettingsNativeDeviceHintBrief,"\uE7F4",new[]{NativeDevices.Auto,NativeDevices.AutoIntegrated,NativeDevices.Gpu,NativeDevices.Nvidia,NativeDevices.Integrated,NativeDevices.Cpu},NativeDevice,value=>NativeDevice=value,NativeDevices.Label);engineControls.Add(nativeDevice);restoreEngineControls.Add(()=>nativeDevice.SelectedItem=NativeDevice);
        TextBox EnginePath(UiString title,UiString detail,string value,Action<string> assign)
        {
            var input=new TextBox{Text=value,Width=235*Glass.TextScale.Row,ToolTip=UiText.Get(detail)};Row(PreferenceSection.Semantic,title,detail,"material:folder",input);engineControls.Add(input);
            var hint=new TextBlock{IsHitTestVisible=false,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(13,0,12,0),Visibility=value.Length==0?Visibility.Visible:Visibility.Collapsed};
            UiText.Bind(hint,TextBlock.TextProperty,UiStrings.AutomaticDetection);hint.SetResourceReference(TextBlock.ForegroundProperty,"Muted");Grid.SetRow(hint,1);Grid.SetColumnSpan(hint,2);((Grid)input.Parent).Children.Add(hint);
            input.TextChanged+=(_,_)=>{hint.Visibility=input.Text.Length==0?Visibility.Visible:Visibility.Collapsed;assign(input.Text.Trim());MarkChanged(true);};
            restoreEngineControls.Add(()=>input.Text=title==UiStrings.SettingsRuntime?NativeRuntimePath:NativeModelPath);return input;
        }
        var runtimeInput=EnginePath(UiStrings.SettingsRuntime,UiStrings.SettingsRuntimeHintBrief,NativeRuntimePath,value=>NativeRuntimePath=value);
        var modelInput=EnginePath(UiStrings.SettingsModel,UiStrings.SettingsModelHintBrief,NativeModelPath,value=>NativeModelPath=value);
        ShowEnginePaths();var resolvedPaths=Row(PreferenceSection.Semantic,UiStrings.SettingsPaths,UiStrings.SettingsPathsHintBrief,"material:settings",nativePathStatus);
        var advancedContent=new StackPanel();
        foreach(var row in new[]{EngineRow(runtimeInput),EngineRow(modelInput),resolvedPaths}){groupOf.Remove(row);advancedContent.Children.Add(row);advancedEngineRows.Add(row);}
        advancedEngine=new Expander{Content=advancedContent,Margin=new Thickness(0,12,0,6),Padding=new Thickness(0,6,0,6)}.UseTheme(Control.ForegroundProperty,"Ink");
        UiText.Bind(advancedEngine,HeaderedContentControl.HeaderProperty,UiStrings.AdvancedEngineConfiguration);
        entries.Add((PreferenceSection.Semantic,Ranking.Normalize("configuración avanzada advanced engine runtime model rutas paths "+string.Join(" ",entries.Where(e=>advancedEngineRows.Contains(e.Row)).Select(e=>e.Search))),advancedEngine));
        var referenceDevice=Choice(PreferenceSection.Semantic,UiStrings.SettingsFP32,UiStrings.SettingsFP32HintBrief,"\uE7F4",new[]{"Auto","CPU","CUDA"},Device,value=>Device=value);referenceDeviceChoice=referenceDevice;engineControls.Add(referenceDevice);restoreEngineControls.Add(()=>referenceDevice.SelectedItem=Device);
        var scopeChoice=Choice(PreferenceSection.Semantic,UiStrings.SettingsScope,UiStrings.SettingsScopeHintBrief,"material:folder",new[]{SemanticScopes.All,SemanticScopes.Documents},Scope,value=>Scope=value,SemanticScopes.Label);engineControls.Add(scopeChoice);restoreEngineControls.Add(()=>scopeChoice.SelectedItem=Scope);
        var modeChoice=Choice(PreferenceSection.Semantic,UiStrings.SettingsProcessing,UiStrings.SettingsProcessingHintBrief,"material:sliders",new[]{SemanticModes.Economy,SemanticModes.Balanced,SemanticModes.Maximum},SemanticMode,value=>SemanticMode=value,SemanticModes.Label,"ligero economico ahorro automatico equilibrado maximo rendimiento light automatic maximum");engineControls.Add(modeChoice);restoreEngineControls.Add(()=>modeChoice.SelectedItem=SemanticMode);
        if(nativeOnly){HideEngineRow(referenceDevice);}
        var mascot=new MascotView{Width=94,Height=94,HorizontalAlignment=HorizontalAlignment.Center};
        var identity=new StackPanel{Margin=new Thickness(0,4,0,6)};
        identity.Children.Add(mascot);
        var palette=Swatches(34);palette.HorizontalAlignment=HorizontalAlignment.Center;palette.Margin=new Thickness(0,10,0,4);
        identity.Children.Add(palette);
        var colorLabel=new TextBlock{HorizontalAlignment=HorizontalAlignment.Center,FontSize=14.5};
        identity.Children.Add(colorLabel);
        updateMascot=()=>{
            mascot.SetColor(BrandColor);
            MarkSwatches();
            colorLabel.Text=UiText.Get(choiceLabels[colorChoice]!(BrandColor)!);
        };
        colorChoice!.SelectionChanged+=(_,_)=>mascot.Greet();
        mascot.IsVisibleChanged+=(_,_)=>{if(mascot.IsVisible)mascot.Greet();};
        mascot.MouseEnter+=(_,_)=>mascot.Selection();
        updateMascot();
        AutomationProperties.SetName(identity,UiText.Get(UiStrings.SettingsMascot));
        accessibleNames[identity]=UiStrings.SettingsMascot;
        entries.Add((PreferenceSection.Identity,Ranking.Normalize("mascota identidad color scout mascot identity "+Spanish(UiStrings.SettingsMascot)+" "+ScoutLocalization.Text(UiStrings.SettingsMascot,"en-US")),identity));
        foreach(var control in engineControls)engineTooltips[control]=control.ToolTip;UpdateEngineAvailability();
        empty.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        filter.TextChanged+=(_,_)=>ApplyFilter();saveTimer.Tick+=(_,_)=>Flush();Closed+=(_,_)=>{Flush();savedTimer.Stop();CaptureEnded?.Invoke();};SelectSection(section,false);
        foreach(var pair in sections)
        {
            var line=new StackPanel{Orientation=Orientation.Horizontal};
            var iconName=pair.Key switch
            {
                PreferenceSection.General=>"settings",
                PreferenceSection.Status=>"info",
                PreferenceSection.Shortcuts=>"keyboard",
                PreferenceSection.Search=>"search",
                PreferenceSection.Semantic=>"sparkles",
                PreferenceSection.Updates=>"refresh",
                PreferenceSection.Appearance=>"palette",
                PreferenceSection.Storage=>"drive",
                PreferenceSection.Voice=>"mic",
                PreferenceSection.Widgets=>"widgets",
                PreferenceSection.Identity=>"mascot",
                _=>"search"
            };
            // The color says where you are: only the current section has it.
            var glyph=UiIcons.CreateMaterialIcon(iconName,17,"Ink");var current=UiIcons.CreateMaterialIcon(iconName,17,"Accent");
            line.Children.Add(new Grid{Margin=new Thickness(0,0,10,0),VerticalAlignment=VerticalAlignment.Center,Children={glyph,current}});
            var caption=new TextBlock{MaxWidth=(SectionsWidth-16-47)/Glass.TextScale.Current,FontSize=14.5,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
            sectionMarks[pair.Key]=(glyph,current,caption);
            UiText.Bind(caption,TextBlock.TextProperty,PreferenceSections.Label(pair.Key));
            UiText.Bind(pair.Value,AutomationProperties.NameProperty,PreferenceSections.Label(pair.Key));
            line.Children.Add(caption);pair.Value.Content=line;
        }
        MarkSection();
        UiText.Bind(backLabel,TextBlock.TextProperty,UiStrings.WindowBack);UiText.Bind(back,AutomationProperties.NameProperty,UiStrings.WindowBack);UiText.Bind(done,ContentControl.ContentProperty,UiStrings.SettingsDone);
        UiText.Bind(retrySave,ContentControl.ContentProperty,UiStrings.SettingsRetry);UiText.Bind(empty,TextBlock.TextProperty,UiStrings.SettingsEmpty);
        UiText.Bind(hint,TextBlock.TextProperty,UiStrings.SettingsFilter);UiText.Bind(saveStatus,TextBlock.TextProperty,UiStrings.SettingsAutoSave);
        UiText.Bind(ntfs,ContentControl.ContentProperty,UiStrings.UpdateSee);UiText.Bind((TextBlock)((Panel)forgetQueries.Content).Children[1],TextBlock.TextProperty,UiStrings.SettingsForget);UiText.Bind(updates,ContentControl.ContentProperty,UiStrings.UpdatesCheck);
        UiText.Bind(mascotWizard,ContentControl.ContentProperty,UiStrings.SettingsMascotWizardOpen);UiText.Bind(whatsNew,ContentControl.ContentProperty,UiStrings.SettingsWhatsNewOpen);
    }
    static double SectionsWidth=>200*Glass.TextScale.Current;
    // Three named stops, and nothing between them once the pointer lets go. A value saved before stays until it is moved.
    const int RecommendedTint=60;
    static readonly (int Value,UiString Name)[] TintStops=[(30,UiStrings.TintClear),(RecommendedTint,UiStrings.TintNormal),(85,UiStrings.TintDeep)];
    // The rail starts under the first letter of the title: the slider keeps 8 at each side of it.
    static readonly Thickness OnTheTitleLine=new(-8,0,-8,0);
    // What the glass is like only matters while there is glass. The values stay as they were for when it comes back.
    readonly FrameworkElement[] glassRows=new FrameworkElement[3];
    void ShowGlassRows(){foreach(var row in glassRows)if(row is not null){if(Backdrop)hiddenRows.Remove(row);else hiddenRows.Add(row);}}
    // The value goes to the right of its slider, with digits of one width so it does not dance.
    static Grid WithValue(Slider slider,TextBlock value)
    {
        var panel=new Grid();panel.ColumnDefinitions.Add(new());panel.ColumnDefinitions.Add(new(){Width=new GridLength(112*Glass.TextScale.Current)});panel.Children.Add(slider);
        value.FontSize=12.5;value.HorizontalAlignment=HorizontalAlignment.Right;value.VerticalAlignment=VerticalAlignment.Center;value.UseTheme(TextBlock.ForegroundProperty,"Muted");
        System.Windows.Documents.Typography.SetNumeralAlignment(value,FontNumeralAlignment.Tabular);Grid.SetColumn(value,1);panel.Children.Add(value);return panel;
    }
    static FrameworkElement TintPanel(Slider slider)
    {
        const double thumb=32;
        var panel=new Grid();panel.ColumnDefinitions.Add(new());panel.ColumnDefinitions.Add(new(){Width=new GridLength(112*Glass.TextScale.Current)});
        panel.RowDefinitions.Add(new(){Height=GridLength.Auto});panel.RowDefinitions.Add(new(){Height=new GridLength(8+20*Glass.TextScale.Current)});panel.Children.Add(slider);
        var advised=new TextBlock{FontSize=12.5,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center}.UseTheme(TextBlock.ForegroundProperty,"Muted");
        UiText.Bind(advised,TextBlock.TextProperty,UiStrings.TintRecommended);Grid.SetColumn(advised,1);panel.Children.Add(advised);
        var names=new Canvas{IsHitTestVisible=false};Grid.SetRow(names,1);panel.Children.Add(names);
        var labels=new List<TextBlock>();var dots=new List<System.Windows.Shapes.Ellipse>();
        foreach(var stop in TintStops)
        {
            var dot=new System.Windows.Shapes.Ellipse{Width=3,Height=3,Opacity=0.6};dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Ink");dots.Add(dot);names.Children.Add(dot);
            var label=new TextBlock{FontSize=12.5};UiText.Bind(label,TextBlock.TextProperty,stop.Name);labels.Add(label);names.Children.Add(label);
            label.SizeChanged+=(_,_)=>Place();
        }
        void Place()
        {
            double width=names.ActualWidth;if(width<=thumb)return;
            for(int i=0;i<labels.Count;i++)
            {
                double at=thumb/2+(width-thumb)*(TintStops[i].Value-slider.Minimum)/(slider.Maximum-slider.Minimum);
                Canvas.SetLeft(dots[i],at-1.5);Canvas.SetTop(dots[i],0);
                Canvas.SetLeft(labels[i],Math.Clamp(at-labels[i].DesiredSize.Width/2,0,Math.Max(0,width-labels[i].DesiredSize.Width)));Canvas.SetTop(labels[i],8);
            }
        }
        void Mark()
        {
            for(int i=0;i<labels.Count;i++){bool here=TintStops[i].Value==(int)slider.Value;labels[i].SetResourceReference(TextBlock.ForegroundProperty,here?"Ink":"Muted");labels[i].FontWeight=here?FontWeights.SemiBold:FontWeights.Normal;}
            advised.Visibility=(int)slider.Value==RecommendedTint?Visibility.Visible:Visibility.Hidden;
        }
        void Settle(){if(!slider.IsMouseCaptureWithin)slider.Value=TintStops.MinBy(stop=>Math.Abs(stop.Value-slider.Value)).Value;}
        names.SizeChanged+=(_,_)=>Place();slider.ValueChanged+=(_,_)=>Mark();Mark();
        slider.LostMouseCapture+=(_,_)=>slider.Dispatcher.BeginInvoke(new Action(Settle),DispatcherPriority.Input);
        slider.PreviewKeyDown+=(_,e)=>
        {
            bool? up=e.Key switch{Key.Right or Key.Up or Key.PageUp=>true,Key.Left or Key.Down or Key.PageDown=>false,_=>null};
            if(up is not bool more)return;
            e.Handled=true;var next=more?TintStops.Where(stop=>stop.Value>slider.Value):TintStops.Reverse().Where(stop=>stop.Value<slider.Value);
            foreach(var stop in next){slider.Value=stop.Value;break;}
        };
        return panel;
    }
    void AddWidgetRows()
    {
        WidgetSwitch On(List<string> list,string id,Func<bool>? mayTurnOff=null)=>new(Has(list,id),on=>Set(list,id,on),mayTurnOff);
        WidgetSwitch Tells(string id)=>new(!Has(QuietWidgets,id),on=>Set(QuietWidgets,id,!on));
        bool Has(List<string> list,string id)=>list.Contains(id,StringComparer.OrdinalIgnoreCase);
        void Set(List<string> list,string id,bool on)
        {
            list.RemoveAll(known=>string.Equals(known,id,StringComparison.OrdinalIgnoreCase));
            if(on)list.Add(id);
            MarkChanged();
        }
        WidgetLine Own(UiString name,string id,bool tells)=>new(name,UiText.Get(name),On(EnabledOwnWidgets,id),tells?Tells(id):null);

        // Said in sight, not in a tooltip: a password can end up in the list of what was copied.
        var copiedNote=new TextBlock{FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,0)};UiText.Bind(copiedNote,TextBlock.TextProperty,UiStrings.SettingsWidgetCopiedNote);
        Row(PreferenceSection.Widgets,UiStrings.SettingsOwnWidgets,UiStrings.SettingsOwnWidgetsHint,"material:widgets",Lively(new WidgetSwitches([UiStrings.SettingsWidgetOn,UiStrings.SettingsWidgetTells],
        [
            Own(UiStrings.SettingsWidgetAgenda,ScoutSettings.AgendaWidget,true),
            Own(UiStrings.SettingsWidgetTasks,"tasks",true),
            Own(UiStrings.SettingsWidgetTimer,"timer",true),
            Own(UiStrings.SettingsWidgetReading,"reading",false),
            Own(UiStrings.SettingsWidgetMachine,"machine",true),
            Own(UiStrings.SettingsWidgetCopied,ScoutSettings.CopiedWidget,false)
        ])),"temporizador bateria disco portapapeles copiado cita timer battery drive clipboard",copiedNote);
        AddTimerRows();
        AddCalendarRow();
        var pages=Lively(new WidgetSwitches([UiStrings.SettingsWidgetOn,UiStrings.SettingsWidgetTells,UiStrings.SettingsWidgetQuotes],
            [..WebWidgetCatalog.Presets.Select(page=>new WidgetLine(null,page.Title,On(EnabledWebWidgets,page.Id,()=>MayTurnOffPage?.Invoke(page.Id,EnabledWebWidgets)??true),
                page.IconKey=="music"?null:Tells(page.Id),page.IconKey=="music"?null:On(QuotingWidgets,page.Id)){Account=new(page.Title,()=>AccountOf?.Invoke(page.Id)??WebAccount.None,()=>PressAccount?.Invoke(page.Id),signOut:true),Badge=()=>PageBadge.Make(page,PageIcon?.Invoke(page))})]));
        RefreshAccounts=pages.Refresh;
        Row(PreferenceSection.Widgets,UiStrings.SettingsWebWidgets,UiStrings.SettingsWebWidgetsHint,"material:widgets",pages,"iniciar cerrar sesion cuenta sign in account whatsapp spotify apple music calendar widgets web avisos notices");
        var permissions=new PermissionLines(()=>PermissionsNow?.Invoke()??[],(site,what,allowed)=>ChangePermission?.Invoke(site,what,allowed),EnableLiquidThumb);
        permissions.Refresh();
        RefreshPermissions=permissions.Refresh;
        Row(PreferenceSection.Widgets,UiStrings.SettingsPermissions,UiStrings.SettingsPermissionsHint,"material:widgets",permissions,"permisos portapapeles copiar pegar avisos notificaciones paginas sitios clipboard notifications sites browser navegador");
    }
    static WidgetSwitches Lively(WidgetSwitches switches){foreach(var check in switches.Children.OfType<CheckBox>())EnableLiquidThumb(check);return switches;}
    void AddTimerRows()
    {
        Choice(PreferenceSection.Widgets,UiStrings.SettingsWidgetBounce,UiStrings.SettingsWidgetBounceHint,"material:layers",WidgetBounces.All,WidgetBounce,value=>WidgetBounce=value,WidgetBounces.Label,"rebote animacion bounce spring");
        Toggle(PreferenceSection.Widgets,UiStrings.SettingsTimerOnScreen,UiStrings.SettingsTimerOnScreenHint,"material:timer",TimerOnScreen,value=>TimerOnScreen=value);
        var listen=new Button{MinWidth=88,Margin=new Thickness(0,0,8,0),IsEnabled=TimerTone!=TimerTones.Silence};
        UiText.Bind(listen,ContentControl.ContentProperty,UiStrings.SettingsTimerToneListen);
        listen.Click+=(_,_)=>TryTone?.Invoke(TimerTone,TimerToneFile);
        var name=new TextBlock{FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,3,0,0)};
        ComboBox? tones=null;
        bool returning=false;
        tones=Choice(PreferenceSection.Widgets,UiStrings.SettingsTimerTone,UiStrings.SettingsTimerToneHint,"material:timer",TimerTones.All,TimerTone,value=>
        {
            if(returning)return;
            string before=TimerTone;
            if(value==TimerTones.Own&&TimerToneFile.Length==0&&!Pick())
            {
                returning=true;
                try{tones!.SelectedItem=before;}finally{returning=false;}
                return;
            }
            Take(value);
        },TimerTones.Label,"alarma sonido temporizador campana alarm sound ringtone timer",beside:listen);
        var pick=new Button{MinWidth=120};
        UiText.Bind(pick,ContentControl.ContentProperty,UiStrings.SettingsTimerTonePick);
        pick.Click+=(_,_)=>
        {
            if(!Pick())return;
            if(TimerTone==TimerTones.Own){Take(TimerTones.Own);MarkChanged();}
            else tones.SelectedItem=TimerTones.Own;
        };
        Row(PreferenceSection.Widgets,UiStrings.SettingsTimerToneFile,UiStrings.SettingsTimerToneFileHint,"material:timer",pick,"mp3 cancion archivo alarma song file",name);
        ShowName();

        void Take(string tone){TimerTone=tone;listen.IsEnabled=tone!=TimerTones.Silence;TryTone?.Invoke(tone,TimerToneFile);}
        void ShowName(){name.Text=System.IO.Path.GetFileName(TimerToneFile);name.Visibility=name.Text.Length>0?Visibility.Visible:Visibility.Collapsed;}
        bool Pick()
        {
            var dialog=new Microsoft.Win32.OpenFileDialog{Title=UiText.Get(UiStrings.SettingsTimerTonePickTitle),Filter=UiText.Get(UiStrings.SettingsTimerToneFiles),CheckFileExists=true};
            if(dialog.ShowDialog(Window.GetWindow(this))!=true||dialog.FileName.Length==0)return false;
            TimerToneFile=dialog.FileName;ShowName();
            return true;
        }
    }
    void AddCalendarRow()
    {
        // Whoever has the link sees the calendar, so it is not written in the open either.
        var link=new PasswordBox{BorderThickness=new Thickness(0),Background=Brushes.Transparent,FontSize=12.5,VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(12,0,12,0),MinHeight=34};
        link.SetResourceReference(ForegroundProperty,"Ink");link.SetResourceReference(PasswordBox.CaretBrushProperty,"Ink");
        UiText.Bind(link,AutomationProperties.NameProperty,UiStrings.SettingsCalendarLink);
        var field=new Border{Child=link,CornerRadius=new CornerRadius(17),Margin=new Thickness(0,0,8,0)}.UseTheme(Border.BackgroundProperty,"GlassControlFill");
        var button=new Button{MinWidth=96,Margin=new Thickness(0)};DockPanel.SetDock(button,Dock.Right);
        var status=new TextBlock{FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)};
        bool busy=false;
        RefreshCalendar=()=>
        {
            var (connected,text)=CalendarStatus?.Invoke()??(false,"");
            field.Visibility=connected?Visibility.Collapsed:Visibility.Visible;
            button.Content=UiText.Get(connected?UiStrings.SettingsCalendarForget:UiStrings.SettingsCalendarConnect);
            button.IsEnabled=!busy&&(connected||link.Password.Length>0);
            Say(text);
        };
        void Say(string text){status.Text=text;status.Visibility=text.Length>0?Visibility.Visible:Visibility.Collapsed;}
        link.PasswordChanged+=(_,_)=>button.IsEnabled=!busy&&link.Password.Length>0;
        link.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Enter&&button.IsEnabled){e.Handled=true;Press();}};
        button.Click+=(_,_)=>Press();
        Row(PreferenceSection.Widgets,UiStrings.SettingsWidgetAgenda,UiStrings.SettingsWidgetAgendaHint,"material:description",new DockPanel{Children={button,field}},"calendario google outlook ical calendar",status);
        RefreshCalendar();

        async void Press()
        {
            if(busy)return;
            busy=true;button.IsEnabled=false;
            string? trouble=null;
            try
            {
                if(CalendarStatus?.Invoke().Connected==true){if(ForgetCalendar is {} forget)await forget();}
                else if(ConnectCalendar is {} connect)
                {
                    trouble=await connect(link.Password);
                    if(trouble is null)link.Clear();
                }
            }
            catch(Exception){trouble=UiText.Get(UiStrings.SettingsCalendarFailed);}
            finally{busy=false;RefreshCalendar();}
            if(trouble is not null)Say(trouble);
        }
    }
    readonly List<(string Id,Border Ring)> swatches=new();
    // The colors are the content here, so each one is seen and none is hidden in a list.
    WrapPanel Swatches(double size)
    {
        var palette=new WrapPanel();
        foreach(string id in colorChoice!.Items)
        {
            var name=choiceLabels[colorChoice]!(id)!;
            var ring=new Border{Width=size,Height=size,CornerRadius=new CornerRadius(size/2),Padding=new Thickness(3),BorderThickness=new Thickness(2),
                Child=new System.Windows.Shapes.Ellipse{Fill=BrandArt.Paint(id)}};
            swatches.Add((id,ring));
            var swatch=new Button{Content=ring,Padding=new Thickness(2),Margin=new Thickness(0),BorderThickness=new Thickness(0)};swatch.SetResourceReference(StyleProperty,"QuietButton");
            UiText.Bind(swatch,AutomationProperties.NameProperty,name);
            UiText.Bind(swatch,ToolTipProperty,name);
            swatch.Click+=(_,_)=>colorChoice.SelectedItem=id;
            palette.Children.Add(swatch);
        }
        return palette;
    }
    void MarkSwatches()
    {
        foreach(var (id,ring) in swatches)
            if(id==BrandColor)ring.SetResourceReference(Border.BorderBrushProperty,"Ink");
            else ring.BorderBrush=Brushes.Transparent;
    }
    bool searching;
    void MarkSection()
    {
        foreach(var (key,button) in sections)
        {
            bool here=key==section&&!searching;
            if(here)button.SetResourceReference(BackgroundProperty,"ButtonFill");else button.Background=Brushes.Transparent;
            if(!sectionMarks.TryGetValue(key,out var mark))continue;
            mark.Plain.Visibility=here?Visibility.Hidden:Visibility.Visible;mark.Accent.Visibility=here?Visibility.Visible:Visibility.Hidden;
            mark.Caption.FontWeight=here?FontWeights.SemiBold:FontWeights.Medium;
        }
    }
    static readonly (UiString Name,UiString[] Titles)[] Groups=
    [
        (UiStrings.GroupScout,[UiStrings.SettingsLanguage,UiStrings.SettingsMonitor,UiStrings.SettingsStartup]),
        (UiStrings.GroupGlass,[UiStrings.SettingsGlassPreview,UiStrings.SettingsTransparency,UiStrings.SettingsTint,UiStrings.SettingsGlassIntensity,UiStrings.GlassRelief]),
        (UiStrings.GroupColorMotion,[UiStrings.SettingsTheme,UiStrings.SettingsColor,UiStrings.SettingsMotion,UiStrings.SettingsEntrance,UiStrings.SettingsScroll]),
        (UiStrings.GroupTextIcons,[UiStrings.SettingsFont,UiStrings.SettingsIcons,UiStrings.SettingsCompact]),
        (UiStrings.GroupLearning,[UiStrings.SettingsFavorites,UiStrings.SettingsOpened,UiStrings.SettingsLearning,UiStrings.SettingsLocalSearch]),
        (UiStrings.GroupFiles,[UiStrings.SettingsNtfs,UiStrings.SettingsWindowsSearch]),
        (UiStrings.GroupAnalysis,[UiStrings.SettingsMeaning,UiStrings.SettingsScope,UiStrings.SettingsOcr,UiStrings.SettingsPdfOcr,UiStrings.SettingsImageLanguage,UiStrings.SettingsMedia,UiStrings.SettingsAudio]),
        (UiStrings.GroupEngine,[UiStrings.SettingsModels,UiStrings.SettingsEngine,UiStrings.SettingsNativeDevice,UiStrings.SettingsFP32,UiStrings.SettingsProcessing]),
        (UiStrings.GroupOpening,[UiStrings.SettingsShortcut,UiStrings.ShortcutTalk,UiStrings.SettingsWindowsKey,UiStrings.SettingsHoldWindows,UiStrings.SettingsKeyBridge]),
        (UiStrings.GroupInScout,[UiStrings.MenuWidgets,UiStrings.NowPlayingTitle,UiStrings.KindSettings,UiStrings.ShortcutActions]),
        (UiStrings.GroupMyCommands,[UiStrings.ShortcutMine]),
        (UiStrings.GroupOnResult,[UiStrings.ShortcutPreviewName,UiStrings.ShortcutRevealName,UiStrings.ShortcutCopyName,UiStrings.ShortcutInformationName,UiStrings.ShortcutElevateName]),
        (UiStrings.GroupRestore,[UiStrings.ShortcutRestore]),
        (UiStrings.GroupHeyScout,[UiStrings.SettingsVoiceEnrollment,UiStrings.SettingsWakeWord,UiStrings.SettingsTalkPlace]),
        (UiStrings.GroupModes,[UiStrings.SettingsModes]),
        (UiStrings.GroupDictation,[UiStrings.SettingsMicrophone,UiStrings.SettingsSpeechLanguage,UiStrings.SettingsSpeechEnhancer,UiStrings.SettingsLowerMusic]),
        (UiStrings.GroupVersions,[UiStrings.UpdatesTitle,UiStrings.UpdatesChannelTitle,UiStrings.UpdatesCheck]),
        (UiStrings.GroupGettingToKnow,[UiStrings.SettingsMascotWizard,UiStrings.SettingsWhatsNew]),
        (UiStrings.SettingsOwnWidgets,[UiStrings.SettingsOwnWidgets,UiStrings.SettingsWidgetBounce,UiStrings.SettingsTimerOnScreen,UiStrings.SettingsTimerTone,UiStrings.SettingsTimerToneFile,UiStrings.SettingsWidgetAgenda]),
        (UiStrings.SettingsWebWidgets,[UiStrings.SettingsWebWidgets,UiStrings.SettingsPermissions])
    ];
    FrameworkElement Row(PreferenceSection group,UiString title,UiString detail,string icon,FrameworkElement control,string aliases="",TextBlock? extra=null)
    {
        _=icon;
        var border=new Border{BorderThickness=new Thickness(0),Padding=new Thickness(0,12,0,12),MinHeight=52,Background=Brushes.Transparent};border.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");rowBorders.Add(border);
        var grid=new Grid();grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});border.Child=grid;
        var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,20,0)};grid.Children.Add(text);
        var label=new TextBlock{FontSize=14.5,FontWeight=FontWeights.Medium,TextWrapping=TextWrapping.Wrap};label.SetResourceReference(TextBlock.ForegroundProperty,"Ink");UiText.Bind(label,TextBlock.TextProperty,title);text.Children.Add(label);var note=new TextBlock{FontSize=12.5,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,0)};UiText.Bind(note,TextBlock.TextProperty,detail);note.SetResourceReference(TextBlock.ForegroundProperty,"Muted");text.Children.Add(note);
        AutomationProperties.SetHelpText(control,UiText.Get(detail));
        if(extra is not null){extra.SetResourceReference(TextBlock.ForegroundProperty,"Muted");text.Children.Add(extra);}
        control.VerticalAlignment=VerticalAlignment.Center;if(control is Panel and not WrapPanel || control.Width>220 || control.MinWidth>220 || Glass.TextScale.IsLarge&&control is not CheckBox)
        {
            grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
            grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
            Grid.SetRow(control,1);Grid.SetColumnSpan(control,2);
            control.Width=double.NaN;control.Margin=new Thickness(0,10,0,0);
            control.HorizontalAlignment=control is Button or ComboBox or WrapPanel or Glass.LiquidSegments?HorizontalAlignment.Right:HorizontalAlignment.Stretch;
        }
        else
        {
            // Every control ends on the same line. The switch has room around its track, for the glass thumb, that the others do not.
            Grid.SetColumn(control,1);control.HorizontalAlignment=HorizontalAlignment.Right;
            control.Margin=new Thickness(0,0,control is CheckBox?-4:0,0);
        }
        grid.Children.Add(control);AutomationProperties.SetName(control,UiText.Get(title));accessibleNames[control]=title;
        // The filter matches both languages, plus the Spanish section name.
        entries.Add((group,Ranking.Normalize(Spanish(PreferenceSections.Label(group))+" "+Spanish(title)+" "+Spanish(detail)+" "+aliases+" "+ScoutLocalization.Text(title,"en-US")+" "+ScoutLocalization.Text(detail,"en-US")),border));
        foreach(var candidate in Groups)if(candidate.Titles.Contains(title)){groupOf[border]=candidate.Name;break;}
        return border;
    }
    void Toggle(PreferenceSection group,UiString title,UiString detail,string icon,bool value,Action<bool> assign,TextBlock? extra=null)
    {
        var check=new CheckBox{IsChecked=value,Content="",HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center};check.SetResourceReference(StyleProperty,"SettingsToggle");EnableLiquidThumb(check);Row(group,title,detail,icon,check,extra:extra);
        check.Checked+=(_,_)=>{assign(true);MarkChanged();};check.Unchecked+=(_,_)=>{assign(false);MarkChanged();};
        if(group==PreferenceSection.Semantic&&title!=UiStrings.SettingsMeaning)restoreMediaControls.Add(()=>check.IsChecked=
        title==UiStrings.SettingsOcr?Media.OcrEnabled:title==UiStrings.SettingsPdfOcr?Media.PdfSelectiveOcrEnabled:title==UiStrings.SettingsMedia?Media.NativeMultimodalEnabled:title==UiStrings.SettingsAudio?Media.AsrEnabled:check.IsChecked);
    }
    ComboBox Choice(PreferenceSection group,UiString title,UiString detail,string icon,string[] options,string value,Action<string> assign,Func<string,UiString?>? label=null,string aliases="",Func<string,string?>? displayText=null,Button? beside=null)
    {
        var choice=new ComboBox{MinWidth=beside is null?190:140,MaxWidth=235*Glass.TextScale.Current,VerticalContentAlignment=VerticalAlignment.Center};
        if(title==UiStrings.SettingsColor)colorChoice=choice;
        choice.ItemTemplate=ChoiceLabelTemplate(label,choice==colorChoice,displayText);choiceLabels[choice]=label;choiceDisplayTexts[choice]=displayText;
        foreach(var option in options)choice.Items.Add(option);if(!choice.Items.Contains(value))choice.Items.Add(value);choice.SelectedItem=value;
        choices.Add(choice);
        Row(group,title,detail,icon,choice==colorChoice?Swatches(28):FewAndShort(choice)?ChoiceRow(choice):beside is null?choice:new WrapPanel{Children={beside,choice}},aliases);if(beside is not null){AutomationProperties.SetName(choice,UiText.Get(title));accessibleNames[choice]=title;}choice.SelectionChanged+=(_,_)=>{assign((string)choice.SelectedItem);updateMascot?.Invoke();UpdateEngineAvailability();MarkChanged();};
        if(title==UiStrings.SettingsImageLanguage)restoreMediaControls.Add(()=>choice.SelectedItem=Media.OcrLanguage);
        return choice;
    }
    /// <summary>Two to four options that fit side by side in both languages.</summary>
    bool FewAndShort(ComboBox choice)
    {
        var options=choice.Items.Cast<string>().ToArray();
        return options.Length is >=2 and <=4&&options.Max(option=>Math.Max(OptionText(choice,option,"es-MX").Length,OptionText(choice,option,"en-US").Length))*options.Length<=36;
    }
    string OptionText(ComboBox choice,string option,string? language)=>choiceLabels[choice]?.Invoke(option) is {} text?ScoutLocalization.Text(text,language):choiceDisplayTexts[choice]?.Invoke(option)??option;
    Scout.Glass.LiquidSegments ChoiceRow(ComboBox choice)
    {
        var row=new Scout.Glass.LiquidSegments();choiceRows[choice]=row;NameChoice(choice);
        row.SelectedKey=(string)choice.SelectedItem;
        row.SelectionChanged+=(_,wanted)=>choice.SelectedItem=wanted;
        choice.SelectionChanged+=(_,_)=>row.SelectedKey=(string)choice.SelectedItem;
        row.SetBinding(IsEnabledProperty,new System.Windows.Data.Binding(nameof(IsEnabled)){Source=choice});
        row.SetBinding(ToolTipService.ShowOnDisabledProperty,new System.Windows.Data.Binding{Path=new PropertyPath(ToolTipService.ShowOnDisabledProperty),Source=choice});
        row.SetBinding(ToolTipProperty,new System.Windows.Data.Binding(nameof(ToolTip)){Source=choice});
        return row;
    }
    void NameChoice(ComboBox choice)
    {
        if(choiceRows.TryGetValue(choice,out var row))row.SetItems(choice.Items.Cast<string>().Select(option=>(option,OptionText(choice,option,UiText.Language))).ToArray());
    }
    ScrollViewer? contentViewer;
    sealed record LateSection(string Search,Func<FrameworkElement> Create);
    readonly Dictionary<PreferenceSection,LateSection> lateSections=new();
    void BuildLate(PreferenceSection value)
    {
        if(lateSections.Remove(value,out var late))entries.Add((value,late.Search,late.Create()));
    }
    void SelectSection(PreferenceSection value,bool notify=true)
    {
        // Another page takes the place of the one before; the same one again only stays.
        bool turns=notify&&section!=value&&IsVisible;
        BuildLate(value);
        section=value;Title="Scout · "+UiText.Get(PreferenceSections.Label(value));MarkSection();
        ApplyFilter();if(turns)Glass.Motion.Reveal(rows);if(notify)SectionChanged?.Invoke(value);
    }
    internal void ApplyGlassStyle(Brush? borderBrush)
    {
        bool useGlass=!SystemParameters.HighContrast&&!ThemePalette.HighContrast&&borderBrush is not null;
        if(useGlass)
        {
            if(TryCreatePanelTint() is {} tint)Background=tint;
        }
        else
        {
            SetResourceReference(Control.BackgroundProperty,"SurfaceBrush");
        }
        var dividerBrush=ThemePalette.GlassIsDark?DarkGlassDivider:LightGlassDivider;
        foreach(var border in rowBorders)
        {
            border.Background=Brushes.Transparent;
            if(useGlass)border.BorderBrush=dividerBrush;
            else border.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        }
    }
    internal void RefreshVoiceEnrollmentStatus(bool enrolled)
    {
        hasVoiceProfile=enrolled;
        if(voiceEnrollmentButton is not null)
            voiceEnrollmentButton.Content=UiText.Get(enrolled?UiStrings.SettingsVoiceEnrollmentReady:UiStrings.SettingsVoiceEnrollmentConfigure);
    }
    internal void RefreshLanguage()
    {
        updateMascot?.Invoke();
        foreach(var choice in choices){choice.ItemTemplate=ChoiceLabelTemplate(choiceLabels[choice],choice==colorChoice,choiceDisplayTexts.GetValueOrDefault(choice));choice.Items.Refresh();NameChoice(choice);}
        RefreshShortcutLanguage();DrawModes();
        foreach(var entry in accessibleNames)AutomationProperties.SetName(entry.Key,UiText.Get(entry.Value));
        RefreshVoiceEnrollmentStatus(hasVoiceProfile);
        refreshWindowsSearchUi?.Invoke();RefreshCalendar();
        ShowEnginePaths();
        refreshGlassIntensityLabel?.Invoke();
        ApplyFilter();
        if(backdropFeedback.Visibility==Visibility.Visible)SetBackdropStatus(backdropRequested,backdropEffective,backdropReason);
        Title="Scout · "+UiText.Get(PreferenceSections.Label(section));SectionChanged?.Invoke(section);
    }
    // Options are stored values; an option with a label shows it in the current language.
    static DataTemplate ChoiceLabelTemplate(Func<string,UiString?>? labels,bool swatches,Func<string,string?>? displayText=null)
    {
        var label=new FrameworkElementFactory(typeof(TextBlock));label.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding{Converter=new ChoiceLabelConverter(labels,displayText)});if(!swatches)return new DataTemplate{VisualTree=label};
        var row=new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
        var dot=new FrameworkElementFactory(typeof(System.Windows.Shapes.Ellipse));
        dot.SetValue(WidthProperty,13d);dot.SetValue(HeightProperty,13d);
        dot.SetValue(MarginProperty,new Thickness(0,0,9,0));
        dot.SetBinding(System.Windows.Shapes.Shape.FillProperty,new System.Windows.Data.Binding{Converter=new AccentBrushConverter()});
        row.AppendChild(dot);row.AppendChild(label);
        return new DataTemplate{VisualTree=row};
    }
    FrameworkElement EngineRow(FrameworkElement control)
    {
        if(control is ComboBox choice&&choiceRows.TryGetValue(choice,out var row))control=row;
        return (FrameworkElement)((FrameworkElement)control.Parent).Parent;
    }
    void HideEngineRow(FrameworkElement control){var row=EngineRow(control);hiddenRows.Add(row);row.Visibility=Visibility.Collapsed;}
    // The filter shows the title in the interface language; rows match both languages.
    internal void FocusSetting(UiString title){filter.Text=UiText.Get(title);ApplyFilter();}
    static string Spanish(UiString text)=>ScoutLocalization.Text(text,"es-MX");
    void ApplyFilter()
    {
        var tokens=Ranking.Normalize(filter.Text.Trim()).Split(' ',StringSplitOptions.RemoveEmptyEntries);int count=0;
        // A word or most of it, so the first letters do not set these two to work.
        if(tokens.Any(token=>token.Length>3))foreach(var late in lateSections.Where(late=>tokens.All(late.Value.Search.Contains)).ToList())BuildLate(late.Key);
        var visibleRows=new List<(PreferenceSection Section,FrameworkElement Row)>();
        foreach(var entry in entries)
        {
            bool visible=!hiddenRows.Contains(entry.Row)&&(tokens.Length==0?entry.Section==section:tokens.All(entry.Search.Contains));
            entry.Row.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
            if(visible){count++;if(!advancedEngineRows.Contains(entry.Row))visibleRows.Add((entry.Section,entry.Row));}
        }
        ShowRows(visibleRows,tokens.Length>0);
        // Results come from every section, so none is the current one while searching.
        if(searching!=tokens.Length>0){searching=tokens.Length>0;MarkSection();}
        if(tokens.Length>0&&advancedEngine is not null)advancedEngine.IsExpanded=advancedEngineRows.Any(row=>row.Visibility==Visibility.Visible);
        empty.Visibility=count==0?Visibility.Visible:Visibility.Collapsed;
    }
    // Only the rows in view are in the tree, so opening a section never loads the templates of the others.
    void ShowRows(List<(PreferenceSection Section,FrameworkElement Row)> visible,bool searching)
    {
        int Order(FrameworkElement row)=>groupOf.TryGetValue(row,out var name)?Array.FindIndex(Groups,group=>group.Name==name):Groups.Length;
        var ordered=visible.OrderBy(item=>searching?Array.IndexOf(PreferenceSections.All.ToArray(),item.Section):0).ThenBy(item=>Order(item.Row)).ToList();
        // Looking for something mixes the sections, so the title also says where each group lives.
        string titles=searching+ScoutLocalization.CurrentLanguage;
        if(rows.Children.Count>0&&titles==shownTitles&&ordered.Select(item=>item.Row).SequenceEqual(shownRows))return;
        shownTitles=titles;shownRows=ordered.Select(item=>item.Row).ToList();
        foreach(var card in cards)card.Children.Clear();cards.Clear();rows.Children.Clear();
        (PreferenceSection,UiString)? open=null;
        foreach(var (where,row) in ordered)
        {
            if(!groupOf.TryGetValue(row,out var name)){open=null;if(rows.Children.Count>0)row.Margin=new Thickness(0,12,0,0);rows.Children.Add(row);continue;}
            bool first=open!=(where,name);
            if(first)
            {
                open=(where,name);
                var title=new TextBlock{FontSize=12.5,Margin=new Thickness(16,rows.Children.Count==0?0:20,16,6),TextWrapping=TextWrapping.Wrap,Text=searching?UiText.Get(PreferenceSections.Label(where))+" · "+UiText.Get(name):UiText.Get(name)};
                title.SetResourceReference(TextBlock.ForegroundProperty,"Muted");AutomationProperties.SetHeadingLevel(title,AutomationHeadingLevel.Level2);rows.Children.Add(title);
                var list=new StackPanel();cards.Add(list);
                var box=new Border{Child=list,CornerRadius=new CornerRadius(13),Padding=new Thickness(16,4,16,4)};
                if(SystemParameters.HighContrast||ThemePalette.HighContrast){box.BorderThickness=new Thickness(1);box.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");}
                else box.SetResourceReference(Border.BackgroundProperty,"GlassControlFill");
                rows.Children.Add(box);
            }
            if(row is Border line)line.BorderThickness=new Thickness(0,first?0:1,0,0);
            cards[^1].Children.Add(row);
        }
        rows.Children.Add(empty);
    }
    void ShowStatus(bool on)
    {
        savedTimer.Stop();
        double from=saveStatus.Opacity,to=on?1:0;saveStatus.Opacity=to;
        var fade=Glass.Motion.Fade(to,from);fade.FillBehavior=System.Windows.Media.Animation.FillBehavior.Stop;
        saveStatus.BeginAnimation(OpacityProperty,on||!Animations||SystemParameters.HighContrast?null:fade);
    }
    void ShowGlassPreview()=>glassPreview.Show(Tint,LiquidGlassIntensity,GlassRelief,Backdrop,FrostFromDesktop);
    void MarkChanged(bool debounce=false)
    {
        ShowGlassPreview();
        if(restoringEngine)return;
        pending=true;saveError.Visibility=Visibility.Collapsed;saveStatus.Text=UiText.Get(debounce?UiStrings.PendingApplication:UiStrings.Applying);retrySave.Visibility=Visibility.Collapsed;ShowStatus(true);saveTimer.Stop();if(debounce)saveTimer.Start();else Flush();
    }
    internal void SetSaveStatus(bool saved,string? error=null)
    {
        lastSaveSucceeded=saved;retrySave.Visibility=saved?Visibility.Collapsed:Visibility.Visible;
        ShowStatus(true);if(saved)savedTimer.Start();
        saveStatus.Text=UiText.Get(saved?UiStrings.SettingsSaved:UiStrings.SettingsSaveFailed);saveStatus.ToolTip=error;AutomationProperties.SetHelpText(saveStatus,error??"");
        saveError.Text=error??UiText.Get(UiStrings.ChangesCouldNotSaved);saveError.Visibility=saved?Visibility.Collapsed:Visibility.Visible;AutomationProperties.SetHelpText(saveError,saveError.Text);
    }
    internal void RestoreHotkey(uint modifiers,uint virtualKey)
    {
        Modifiers=modifiers;VirtualKey=virtualKey;
        if(openingKeys is not null)openingKeys.Chord=Opening;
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
            var copy=new MenuItem{Header=UiText.Get(UiStrings.MenuCopyPath)};copy.Click+=async(_,_)=>{try{await SharedClipboard.SetText(path);}catch(System.Runtime.InteropServices.ExternalException){}};
            line.ContextMenu=new ContextMenu{Items={copy}};
        }
        return line;
    }
    internal void SetBackdropStatus(bool requested,bool effective,string reason)
    {
        backdropRequested=requested;backdropEffective=effective;backdropReason=reason;backdropFeedback.Visibility=requested&&!effective?Visibility.Visible:Visibility.Collapsed;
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
    /// <summary>Leaves free on the right what the scroll bar would take while there is none.</summary>
    sealed class BarRoomConverter:System.Windows.Data.IValueConverter
    {
        public object Convert(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>new Thickness(0,0,value is Visibility.Visible?0:SystemParameters.VerticalScrollBarWidth,0);
        public object ConvertBack(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>throw new NotSupportedException();
    }
    sealed class AccentBrushConverter:System.Windows.Data.IValueConverter
    {
        public object Convert(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>value is string color?BrandArt.Paint(color):Brushes.Transparent;
        public object ConvertBack(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>System.Windows.Data.Binding.DoNothing;
    }
    sealed class ChoiceLabelConverter(Func<string,UiString?>? labels,Func<string,string?>? displayText=null):System.Windows.Data.IValueConverter
    {
        public object Convert(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>value is string option?(labels?.Invoke(option) is {} label?UiText.Get(label):displayText?.Invoke(option)??option):value;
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
        settings.HotkeyModifiers=Modifiers;settings.HotkeyKey=VirtualKey;settings.Shortcuts=Shortcuts.Changed(shortcutsBefore,settings.Shortcuts);settings.Modes=KeptModes();
        settings.Typeface=Typeface;settings.SmoothScrolling=Smooth;settings.UseAnimations=Animations;settings.Entrance=Entrance;settings.ThemeMode=SelectedTheme;settings.UILanguage=UILanguage;settings.UpdateCheckMode=UpdateMode;settings.UpdateChannel=UpdateChannels.Normalize(UpdateChannel);
        settings.UseWindowsKey=UseWindowsKey;settings.HoldWindowsToTalk=HoldWindowsToTalk;settings.StartWithWindows=Startup;
        settings.SemanticMode=SemanticMode;settings.MonitorMode=MonitorMode;
        settings.SemanticScope=Scope;settings.SemanticDevice=Device;
        settings.SemanticBackend=Backend;settings.SemanticNativeDevice=NativeDevice;
        settings.SemanticNativeRuntimePath=NativeRuntimePath;settings.SemanticNativeModelPath=NativeModelPath;
        settings.Media=System.Text.Json.JsonSerializer.Deserialize<MediaOptions>(System.Text.Json.JsonSerializer.Serialize(Media))??new();
        settings.QueryLearningEnabled=QueryLearning;settings.AutomaticFavorites=AutoFavorites;settings.ShowLastOpened=LastOpened;settings.CompactLauncher=Compact;
        settings.GlassRelief=GlassRelief;settings.FrostFromDesktop=FrostFromDesktop;settings.BackdropTint=Tint;settings.UseBackdrop=Backdrop;settings.LiquidGlassIntensity=Math.Clamp(LiquidGlassIntensity,0,100);settings.LiquidRefraction=settings.LiquidGlassIntensity>=15;
        settings.WakeWordEnabled=WakeWordEnabled;settings.SpeechEnhancerEnabled=SpeechEnhancerEnabled;settings.SpeechLanguage=SpeechLanguage;settings.MicrophoneId=MicrophoneId;settings.TalkPlace=TalkPlace;settings.LowerMusicForOthers=LowerMusic;
        settings.EnabledWebWidgets=[..EnabledWebWidgets];settings.EnabledOwnWidgets=[..EnabledOwnWidgets];settings.QuietWidgets=[..QuietWidgets];settings.QuotingWidgets=[..QuotingWidgets];
        settings.WidgetBounce=WidgetBounce;settings.TimerTone=TimerTone;settings.TimerToneFile=TimerToneFile;settings.TimerOnScreen=TimerOnScreen;
        settings.IconPack=IconPack;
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
