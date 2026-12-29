using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using Scout;
using Scout.Core;
namespace Scout{/* The launcher is not in this program; the glass only asks it whether it is moving. */sealed class MainWindow:Window{internal bool IslandsInMotion=>false;}}
internal static class Program
{
    [STAThread] static void Main()
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
        app.Resources["UiFont"]=new FontFamily(new Uri(Path.Combine(root,"src/Scout.App/Assets/Fonts/")),"./#Inter");
        foreach(var (key,color) in new[]{("Ink","#ECEDEE"),("Muted","#A6A7B5"),("BorderBrush","#3D3E48"),("HoverBrush","#383944"),("SurfaceBrush","#25252D"),("RaisedBrush","#30313A"),("Accent","#8C79FF"),("AccentInk","#151323"),("AccentSoft","#38334F"),("SelectionBrush","#3B3655"),("FocusBrush","#B1A4FF")})app.Resources[key]=(Brush)new BrushConverter().ConvertFromString(color)!;
        var windowStyle=new Style(typeof(Window));windowStyle.Setters.Add(new Setter(Window.ForegroundProperty,app.Resources["Ink"]));windowStyle.Setters.Add(new Setter(Window.FontFamilyProperty,app.Resources["UiFont"]));app.Resources["ScoutWindow"]=windowStyle;
        AccentTheme.Apply(app.Resources,"ShellViolet");
        app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(File.OpenRead(Path.Combine(root,"src/Scout.App/Assets/Controls/Theme.xaml"))));
        app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(File.OpenRead(Path.Combine(root,"src/Scout.App/Assets/Controls/Lucide.xaml"))));
        app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(File.OpenRead(Path.Combine(root,"src/Scout.App/Assets/Controls/MaterialSymbols.xaml"))));
        XNamespace w="http://schemas.microsoft.com/winfx/2006/xaml/presentation",x="http://schemas.microsoft.com/winfx/2006/xaml";
        var iconStyle=new XElement(XDocument.Load(Path.Combine(root,"src/Scout.App/App.xaml")).Descendants(w+"Style").Single(e=>(string?)e.Attribute(x+"Key")=="IconButton"));iconStyle.SetAttributeValue(XNamespace.Xmlns+"x",x.NamespaceName);app.Resources["IconButton"]=XamlReader.Parse(iconStyle.ToString());
        var scrollStyle=new XElement(XDocument.Load(Path.Combine(root,"src/Scout.App/App.xaml")).Descendants(w+"Style").Single(e=>(string?)e.Attribute("TargetType")=="ScrollBar"));scrollStyle.SetAttributeValue(XNamespace.Xmlns+"x",x.NamespaceName);app.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)]=XamlReader.Parse(scrollStyle.ToString());
        int checks=0;void Check(bool ok,string message){if(!ok)throw new Exception(message);checks++;Console.WriteLine("PASS "+message);}
        var settings=new ScoutSettings{Typeface="Arial",SemanticDevice="CUDA",SemanticScope="Documentos",SemanticMode="Máximo rendimiento",MonitorMode="Anterior",IconPack="Tabler",BrandColor="Coral",UseWindowsKey=true,StartWithWindows=true,CompactLauncher=false,AutomaticFavorites=false,SmoothScrolling=false,SemanticEnabled=true,UseBackdrop=true,UseAnimations=false,BackdropTint=47,HotkeyModifiers=6,HotkeyKey=0x50};
        settings.SemanticBackend="LlamaCpp";settings.SemanticNativeDevice="Integrada";settings.SemanticNativeRuntimePath="C:/native/llama-server.exe";settings.SemanticNativeModelPath="C:/native/model.gguf";
        int storageCreated=0;
        var page=new PreferencesWindow(settings,PreferenceSection.Appearance,storageContentFactory:()=>{storageCreated++;return new TextBlock{Text="storage-fixture"};});var content=(FrameworkElement)page.Content;page.Content=null;var host=new Grid{Background=(Brush)app.Resources["SurfaceBrush"]};host.SetResourceReference(TextBlock.ForegroundProperty,"Ink");host.SetResourceReference(TextBlock.FontFamilyProperty,"UiFont");host.Children.Add(content);
        Check(storageCreated==0,"Opening preferences does not start a storage measurement");
        Check(page.Typeface=="Arial"&&page.Device=="CUDA"&&page.Scope=="Documentos"&&page.SemanticMode=="Máximo rendimiento"&&page.BrandColor=="Coral"&&page.MonitorMode=="Anterior"&&page.IconPack=="Tabler"&&page.Tint==47&&!page.Animations&&!page.Smooth&&page.Modifiers==6&&page.VirtualKey==0x50,"All sections snapshot stored preferences before editing");
        int saves=0;page.Changed=()=>saves++;
        page.CaptureStarted=()=>{};page.CaptureEnded=()=>{};
        Layout(host,730,550);
        var entryRows=((System.Collections.IEnumerable)typeof(PreferencesWindow).GetField("entries",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(page)!).Cast<object>().Select(e=>(FrameworkElement)e.GetType().GetField("Item3")!.GetValue(e)!).ToArray();
        IEnumerable<DependencyObject> WalkAll()=>Walk(content).Concat(entryRows.SelectMany(Walk)).Distinct();
        var controls=WalkAll().OfType<Control>().ToArray();var rows=WalkAll().OfType<Scout.Glass.LiquidSegments>().ToArray();
        Button FindNavButton(string label)=>controls.OfType<Button>().Single(b=>b.Content is StackPanel&&AutomationProperties.GetName(b)==label);
        Check(controls.OfType<Button>().Where(b=>b.Content is StackPanel sp&&sp.Children.Count==2&&sp.Children[1] is TextBlock&&AutomationProperties.GetAcceleratorKey(b)!="Esc").All(b=>((StackPanel)b.Content).Children[0] is Viewbox||((StackPanel)b.Content).Children[0] is Grid marks&&marks.Children.Count==2&&marks.Children.OfType<Viewbox>().Count()==2),"Preferences sidebar buttons use unified Material Symbols icons instead of Segoe MDL2 glyphs");
        Check(page.Backend=="LlamaCpp"&&page.NativeDevice=="Integrada"&&page.NativeRuntimePath==settings.SemanticNativeRuntimePath&&page.NativeModelPath==settings.SemanticNativeModelPath,"Appearance editing preserves native backend, device and artifact paths");
        var backendChoice=controls.OfType<ComboBox>().Single(c=>AutomationProperties.GetName(c)=="Motor");
        page.SetEngineBusy(true);Check(backendChoice.IsEnabled&&backendChoice.ToolTip?.ToString()?.Contains("guardar este cambio ahora")==true,"Active semantic work permits saving a backend choice for later tasks");Check(rows.Where(c=>AutomationProperties.GetName(c) is "Alcance del siguiente plan" or "Procesamiento").All(c=>c.IsEnabled),"Scope and processing stay editable while semantic work is active");page.SetEngineBusy(false);
        var referenceChoice=rows.Single(c=>AutomationProperties.GetName(c)=="Dispositivo FP32");
        Check(((Border)((Grid)referenceChoice.Parent).Parent).Visibility==Visibility.Collapsed,"Native edition hides inactive FP32 control without changing its saved value");
        Check(!WalkAll().OfType<Expander>().Single().IsExpanded,"Custom engine paths are collapsed under advanced configuration");
        page.SetBackdropStatus(true,false,"fixture: rejected native material");
        Check(page.Backdrop&&WalkAll().OfType<TextBlock>().Any(t=>t.Text.StartsWith("Windows está usando un fondo sólido")),"Requested transparency is distinguished from Windows actually applying a solid fallback");
        page.SetBackdropStatus(true,true,"fixture: accepted native material");
        Check(WalkAll().OfType<TextBlock>().Any(t=>t.Text.StartsWith("Material de Windows activo")),"Preferences report the effective material separately from the switch");
        Check(!referenceChoice.IsEnabled&&referenceChoice.ToolTip?.ToString()?.Contains("PyTorch FP32")==true&&ToolTipService.GetShowOnDisabled(referenceChoice),"Inactive engine control explains its dependency even while disabled");
        page.Backend="Pytorch";page.NativeDevice="CPU";page.RestoreEngineSettings(settings);
        Check(page.Backend=="LlamaCpp"&&page.NativeDevice=="Integrada"&&backendChoice.SelectedItem?.ToString()=="llama.cpp Q8 · experimental"&&saves==0,"Rejected backend change restores controls without another save");
        page.Modifiers=2;page.VirtualKey=0x41;page.RestoreHotkey(settings.HotkeyModifiers,settings.HotkeyKey);
        var hotkeyEditor=controls.OfType<ShortcutKeys>().Single(c=>c.Name=="HotkeyCapture");
        Check(page.Modifiers==6&&page.VirtualKey==0x50&&hotkeyEditor.Chord==new KeyChord(6,0x50)&&Walk(hotkeyEditor).OfType<TextBlock>().Select(t=>t.Text).SequenceEqual(ShortcutMap.Caps(new(6,0x50),"es-MX")),"Rejected shortcut restores snapshot and editor so later settings can save");
        Check(!controls.OfType<Button>().Any(b=>b.Content?.ToString() is "Guardar cambios" or "Cancelar")&&controls.OfType<Button>().Any(b=>b.Content?.ToString()?.StartsWith("Listo")==true),"Immediate preferences have one completion action and no save/cancel pair");
        var motion=controls.OfType<CheckBox>().Single(c=>AutomationProperties.GetName(c)=="Movimiento");motion.IsChecked=true;
        Check(page.Animations&&saves==1&&page.Device=="CUDA"&&!page.Smooth&&page.BrandColor=="Coral","Motion toggle saves immediately without overwriting other sections");
        Check(Walk(content).OfType<TextBlock>().Any(t=>t.Text=="Aplicando…")&&!Walk(content).OfType<TextBlock>().Any(t=>t.Text=="✓ Guardado"),"Saved state waits for host confirmation");
        page.SetSaveStatus(true);Check(Walk(content).OfType<TextBlock>().Any(t=>t.Text=="✓ Guardado"),"Host confirms durable save");
        page.SetSaveStatus(false,"Disco no disponible");Check(Walk(content).OfType<TextBlock>().Any(t=>t.Text=="No se pudo guardar"&&Equals(t.ToolTip,"Disco no disponible")),"Save failure remains visible with its reason");
        Check(Walk(content).OfType<TextBlock>().Any(t=>t.Text=="Disco no disponible"&&t.Visibility==Visibility.Visible)&&!page.GoBack(),"Save failure has a visible reason while keeping navigation available");
        page.SetSavedForNextTasks();Check(Walk(content).OfType<TextBlock>().Any(t=>t.Text=="✓ Guardado · próximas tareas")&&Walk(content).OfType<Button>().Single(b=>Equals(b.Content,"Reintentar")).Visibility==Visibility.Collapsed,"Deferred application confirms durable save without an error or retry action");
        page.SetApplyError("Reinicio requerido");Check(Walk(content).OfType<TextBlock>().Any(t=>t.Text=="Guardado · aplicación pendiente"),"Persisted setting with runtime failure is distinct from a failed write");
        page.SetSaveStatus(true);
        bool savedAnimations=settings.UseAnimations;
        try{page.SaveTo(settings,_=>throw new IOException("simulated disk failure"));throw new Exception("Failed save accepted");}catch(IOException){}
        Check(settings.UseAnimations==savedAnimations,"Failed durable write cannot mutate live preferences or leak through a later unrelated save");
        string isolated=Path.Combine(Path.GetTempPath(),"Scout-preference-checks-"+Guid.NewGuid().ToString("N"));
        page.SaveTo(settings,value=>value.Save(isolated));
        Check(ScoutSettings.Load(isolated).UseAnimations&&settings.UseAnimations,"Successful durable write updates both reopened profile and live settings");
        var ocr=controls.OfType<CheckBox>().Single(c=>AutomationProperties.GetName(c)=="Leer texto de imágenes");
        ocr.IsChecked=!settings.Media.OcrEnabled;int beforeRestore=saves;page.RestoreMediaSettings(settings);
        Check(page.Media.OcrEnabled==settings.Media.OcrEnabled&&ocr.IsChecked==settings.Media.OcrEnabled&&saves==beforeRestore,"Rejected media change restores controls without recursively saving or blocking unrelated changes");
        saves=1;
        var slider=controls.OfType<Slider>().Single(c=>c.Name=="BackdropTint");slider.Value=50;slider.Value=51;slider.Value=52;
        Check(saves==1&&page.Tint==52,"Slider snapshots latest value without saving every drag tick");
        Pump(280);Check(saves==2,"Slider coalesces changes into one save after 200 ms");
        var glassSlider=controls.OfType<Slider>().Single(c=>c.Name=="LiquidGlassIntensity");glassSlider.Value=0;glassSlider.Value=45;
        Check(page.LiquidGlassIntensity==45&&page.LiquidRefraction,"Liquid glass intensity slider syncs progressive refraction (>=15% liquid, <15% frosted)");
        glassSlider.Value=0;Check(page.LiquidGlassIntensity==0&&!page.LiquidRefraction,"Lowering glass intensity to 0% smoothly returns to frosted glass");
        slider.Value=54;page.GoBack();Check(saves==3&&page.Tint==54,"Leaving preferences flushes the final pending slider value");Pump(260);Check(saves==3,"Flushed timer cannot save after navigation away");
        PreferenceSection? changedSection=null;page.SectionChanged=value=>changedSection=value;
        FindNavButton("General").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Layout(host,730,550);
        Check(changedSection==PreferenceSection.General&&motion.Parent is Grid motionRow&&((Border)motionRow.Parent).Visibility==Visibility.Collapsed,"Horizontal navigation changes section and notifies host title");
        var filter=controls.OfType<TextBox>().Single(c=>c.Name=="SettingsFilter");filter.Text="tipografia";Layout(host,730,550);
        var hint=Walk(content).OfType<TextBlock>().Single(c=>c.Name=="SettingsFilterHint");
        host.UseLayoutRounding=true;host.SnapsToDevicePixels=true;
        var filterEvidence=Path.Combine(root,"docs/qa-local-14");Directory.CreateDirectory(filterEvidence);
        foreach(double scale in new[]{1d,1.25d,1.5d})
        {
            VisualTreeHelper.SetRootDpi(host,new DpiScale(scale,scale));filter.Clear();Layout(host,730,550);
            double placeholderX=hint.TranslatePoint(new Point(),host).X;
            SaveFilter(host,filter,scale,Path.Combine(filterEvidence,$"filter-empty-{scale*100:F0}.png"));
            filter.Text="tipografia";Layout(host,730,550);var character=filter.GetRectFromCharacterIndex(0);
            double typedX=filter.TranslatePoint(character.Location,host).X;
            Check(VisualTreeHelper.GetDpi(host).DpiScaleX==scale&&VisualTreeHelper.GetDpi(filter).DpiScaleX==scale&&!character.IsEmpty&&Math.Abs(typedX-placeholderX)*scale<=1.01,$"Filter placeholder and native first character align within one physical pixel at {scale*100:F0}% (typed {typedX:F2}, hint {placeholderX:F2} DIP)");
            SaveFilter(host,filter,scale,Path.Combine(filterEvidence,$"filter-text-{scale*100:F0}.png"));
        }
        VisualTreeHelper.SetRootDpi(host,new DpiScale(1,1));Layout(host,730,550);
        foreach(string title in new[]{"Ejecutable nativo","Modelo nativo"})
        {
            filter.Text=title;Layout(host,730,550);var field=controls.OfType<TextBox>().Single(c=>AutomationProperties.GetName(c)==title);field.CaretIndex=0;field.ScrollToHome();Layout(host,730,550);
            Check(WalkAll().OfType<Expander>().Single().IsExpanded,"Settings search reveals the advanced path field "+title);
            var first=field.GetRectFromCharacterIndex(0);double expected=field.Padding.Left+field.BorderThickness.Left+2;
            Check(!first.IsEmpty&&Math.Abs(first.X-expected)<=1,$"Ordinary {title} input applies padding once (native text x{first.X:F1}, expected {expected:F1} DIP)");
        }
        filter.Text="tipografia";Layout(host,730,550);
        var font=controls.OfType<ComboBox>().Single(c=>AutomationProperties.GetName(c)=="Tipografía");
        Check(((Border)((Grid)font.Parent).Parent).Visibility==Visibility.Visible&&((Border)((Grid)motion.Parent).Parent).Visibility==Visibility.Collapsed,"Accent-insensitive filter finds settings across sections");
        filter.Text="zzzzzz";Layout(host,730,550);Check(Walk(content).OfType<TextBlock>().Single(t=>t.Text=="No hay ajustes que coincidan.").Visibility==Visibility.Visible,"Empty search offers a visible result state");
        filter.Clear();FindNavButton("Apariencia").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Layout(host,730,550);
        Check(font.SelectedItem?.ToString()=="Arial"&&motion.IsChecked==true&&slider.Value==54,"Filtering and section navigation preserve edited values");
        var output=Path.Combine(root,"docs/qa-local-9");Directory.CreateDirectory(output);
        font.SelectedItem="Inter";slider.Value=35;page.Flush();page.SetSaveStatus(true);Render(host,730,470,Path.Combine(output,"preferences-appearance.png"));Render(host,570,550,Path.Combine(output,"preferences-appearance-narrow.png"));
        var full=MakeHeader(host,root);Render(full,760,540,Path.Combine(output,"preferences-appearance-header.png"));Render(full,680,540,Path.Combine(output,"preferences-appearance-header-680.png"));
        Check(rows.Length>=5&&controls.Concat<FrameworkElement>(rows).Where(c=>c is ComboBox or CheckBox or Slider or Scout.Glass.LiquidSegments).All(c=>!string.IsNullOrWhiteSpace(AutomationProperties.GetName(c))),"Preference controls have accessible names");
        page.Changed=()=>page.SetSaveStatus(false,"simulated final flush failure");slider.Value=36;
        Check(page.GoBack(),"Navigation keeps the editor visible when its final pending save fails");
        page.SetResolvedEnginePaths("missing-runtime","missing-model");
        var pathTexts=WalkAll().OfType<TextBlock>().Select(t=>t.Text).ToList();
        Check(pathTexts.Contains("Ejecutable")&&pathTexts.Contains("Modelo")&&pathTexts.Count(t=>t=="no disponible")==2,"Missing semantic artifacts are explicit, one compact line each");
        var existing=Path.Combine(Path.GetTempPath(),"Scout-preference-checks-"+Guid.NewGuid().ToString("N")+"-llama-server.exe");File.WriteAllText(existing,"");
        try
        {
            page.SetResolvedEnginePaths(existing,"missing-model");
            var runtimeLine=WalkAll().OfType<DockPanel>().Single(d=>d.Children.OfType<TextBlock>().Any(t=>t.Text=="Ejecutable"));
            Check(runtimeLine.Children.OfType<TextBlock>().Any(t=>t.Text==Path.GetFileName(existing))&&Equals(runtimeLine.ToolTip,existing)&&runtimeLine.ContextMenu is not null,"Resolved engine path shows the file name, with the full path in its tooltip and copy menu");
        }
        finally{File.Delete(existing);}
        page.SetResolvedEnginePaths("","","fixture access denied");
        Check(WalkAll().OfType<TextBlock>().Any(t=>t.Text=="Motor pendiente: fixture access denied"),"Engine path resolution failure is shown in the interface language");
        page.Changed=null;
        var theme=rows.Single(c=>AutomationProperties.GetName(c)=="Tema");
        var language=rows.Single(c=>AutomationProperties.GetName(c)=="Idioma de la interfaz");
        theme.SelectedKey="Claro";language.SelectedKey="English (US)";
        page.SaveTo(settings,value=>value.Save(isolated));
        Check(ScoutSettings.Load(isolated).ThemeMode=="Claro"&&ScoutSettings.Load(isolated).UILanguage=="en-US","Theme and chosen interface language persist through the real preference controls");
        Check(page.SemanticMode=="Máximo rendimiento"&&page.Scope=="Documentos","Translated presentation preserves canonical engine option values");
        UiText.Configure("en-US");page.RefreshLanguage();ThemePalette.Apply(app.Resources,"Claro","ShellCyan",new(true,false));
        // Application resources invalidate through the window tree. The earlier
        // detached layout fixture deliberately has no presentation host.
        var languageHost=new Window{Content=host,Width=730,Height=550,ShowInTaskbar=false,ShowActivated=false};
        host.SetResourceReference(Panel.BackgroundProperty,"SurfaceBrush");UiText.Configure("en-US");page.RefreshLanguage();
        Layout(host,730,550);Pump(20);
        Check(WalkAll().OfType<TextBlock>().Any(t=>t.Text=="Theme")&&Walk(content).OfType<Button>().Any(b=>AutomationProperties.GetName(b)=="Appearance"),"Open preferences update translated labels without replacing control values");
        Check(VisualLabels(theme).Contains("Light")&&theme.SelectedKey=="Claro","Selected theme displays English while its stored value stays canonical");
        filter.Text="theme";Layout(host,730,550);Check(((Border)((Grid)theme.Parent).Parent).Visibility==Visibility.Visible,"English settings search finds the theme control");
        // A Scout setting command types its title into the filter in the interface language; the row must still match.
        var hiddenRows=(HashSet<FrameworkElement>)typeof(PreferencesWindow).GetField("hiddenRows",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(page)!;
        FrameworkElement[] RowsNamed(UiString title)=>WalkAll().OfType<FrameworkElement>().Where(c=>AutomationProperties.GetName(c)==UiText.Get(title)&&(c.Parent is Grid{Parent:Border}||entryRows.Contains(c))).Select(c=>c.Parent is Grid{Parent:Border b}?(FrameworkElement)b:c).ToArray();
        foreach(var focusLanguage in new[]{"en-US","es-MX"})
        {
            UiText.Configure(focusLanguage);page.RefreshLanguage();
            var missing=ScoutPreferenceCatalog.All.Where(target=>{page.FocusSetting(target.Title);Layout(host,730,550);var rows=RowsNamed(target.Title);return !rows.Any(row=>row.Visibility==Visibility.Visible)&&!rows.Any(hiddenRows.Contains);}).Select(target=>target.Id).ToList();
            Check(filter.Text==UiText.Get(ScoutPreferenceCatalog.All[^1].Title)&&missing.Count==0,"Every Scout setting command finds its row through the "+focusLanguage+" filter: "+string.Join(", ",missing));
        }
        UiText.Configure("en-US");page.RefreshLanguage();filter.Text="";Layout(host,730,550);
        filter.Text="";page.SetSaveStatus(true);Render(host,730,550,Path.Combine(output,"preferences-light-en.png"));
        FindNavButton("Storage").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Layout(host,730,550);
        Check(storageCreated==1&&Walk(content).OfType<TextBlock>().Any(t=>t.Text=="storage-fixture"&&t.Visibility==Visibility.Visible),"Storage is hosted inside preferences and created on first navigation");
        FindNavButton("Appearance").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        FindNavButton("Storage").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(storageCreated==1&&page.Typeface=="Inter","Switching settings sections preserves edits and the storage view");
        page.Completed=_=>{};page.Close();languageHost.Close();Console.WriteLine($"{checks} preferences checks passed.");app.Shutdown();
    }
    static IEnumerable<DependencyObject> Walk(DependencyObject node)
    {
        var seen=new HashSet<DependencyObject>();return Visit(node);
        IEnumerable<DependencyObject> Visit(DependencyObject current)
        {
            if(!seen.Add(current))yield break;yield return current;
            if(current is Visual)for(int i=0;i<VisualTreeHelper.GetChildrenCount(current);i++)foreach(var child in Visit(VisualTreeHelper.GetChild(current,i)))yield return child;
            foreach(object child in LogicalTreeHelper.GetChildren(current))if(child is DependencyObject dependency)foreach(var item in Visit(dependency))yield return item;
        }
    }
    static FrameworkElement MakeHeader(FrameworkElement content,string root)
    {
        XNamespace w="http://schemas.microsoft.com/winfx/2006/xaml/presentation",x="http://schemas.microsoft.com/winfx/2006/xaml";
        var source=XDocument.Load(Path.Combine(root,"src/Scout.App/Ventana/MainWindow.xaml"));var markup=new XElement(source.Descendants(w+"Grid").Single(e=>(string?)e.Attribute(x+"Name")=="HeaderDragRegion"));markup.SetAttributeValue(XNamespace.Xmlns+"x",x.NamespaceName);
        foreach(var mascot in markup.Descendants().Where(e=>e.Name.LocalName=="MascotView").ToList())mascot.ReplaceWith(new XElement(w+"Image",new XAttribute(x+"Name","BrandMascot"),new XAttribute("Width",30),new XAttribute("Height",30),new XAttribute("VerticalAlignment","Center"),new XAttribute("IsHitTestVisible",false)));
        foreach(var halo in markup.Descendants().Where(e=>e.Name.LocalName=="ActivityHalo").ToList())halo.Remove();
        // The music button keeps its size; Scout.Startup.Checks --entrance draws it.
        foreach(var bars in markup.Descendants().Where(e=>e.Name.LocalName=="PlayingBars").ToList())bars.ReplaceWith(new XElement(w+"Border",new XAttribute("Width",36),new XAttribute("Height",32)));
        foreach(var imageSource in markup.Descendants(w+"Image").Attributes("Source").ToList())imageSource.Remove();
        foreach(var attr in markup.DescendantsAndSelf().Attributes().Where(a=>a.Name.LocalName is "MouseLeftButtonDown" or "TextChanged" or "Click" or "SelectionChanged").ToList())attr.Remove();
        var header=(Grid)XamlReader.Parse(markup.ToString());((Image)header.FindName("BrandMascot")).Source=BrandArt.Vector("ShellViolet");((Grid)header.FindName("SearchHeader")).Visibility=Visibility.Collapsed;((DockPanel)header.FindName("PageHeader")).Visibility=Visibility.Visible;((TextBlock)header.FindName("PageTitle")).Text="Apariencia";((ColumnDefinition)header.FindName("ModeColumn")).Width=new GridLength(0);
        content.Width=double.NaN;content.Height=double.NaN;var grid=new Grid();grid.RowDefinitions.Add(new(){Height=new GridLength(60)});grid.RowDefinitions.Add(new());grid.Children.Add(header);var body=new Border{Padding=new Thickness(12,4,12,12),Child=content};Grid.SetRow(body,1);grid.Children.Add(body);
        var frame=new Border{BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(9),Child=grid};frame.SetResourceReference(Border.BackgroundProperty,"SurfaceBrush");frame.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");frame.SetResourceReference(TextBlock.ForegroundProperty,"Ink");frame.SetResourceReference(TextBlock.FontFamilyProperty,"UiFont");return frame;
    }
    static void Layout(FrameworkElement root,int width,int height){root.Width=width;root.Height=height;for(int i=0;i<3;i++){root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();}}
    static void Render(FrameworkElement root,int width,int height,string path){Layout(root,width,height);var surface=new DrawingVisual();using(var context=surface.RenderOpen())context.DrawRectangle((Brush)Application.Current.FindResource("SurfaceBrush"),null,new Rect(0,0,width,height));var image=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);image.Render(surface);image.Render(root);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var file=File.Create(path);encoder.Save(file);}
    static void SaveFilter(FrameworkElement root,TextBox filter,double scale,string path)
    {
        var image=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*scale),(int)Math.Ceiling(root.ActualHeight*scale),96*scale,96*scale,PixelFormats.Pbgra32);image.Render(root);
        var bounds=filter.TransformToAncestor(root).TransformBounds(new Rect(filter.RenderSize));int left=(int)Math.Floor(bounds.Left*scale),top=(int)Math.Floor(bounds.Top*scale);
        var crop=new CroppedBitmap(image,new Int32Rect(left,top,(int)Math.Ceiling(bounds.Right*scale)-left,(int)Math.Ceiling(bounds.Bottom*scale)-top));var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(crop));using var stream=File.Create(path);encoder.Save(stream);
    }
    static void Pump(int milliseconds){var frame=new DispatcherFrame();var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(milliseconds)};timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};timer.Start();Dispatcher.PushFrame(frame);}
    static IEnumerable<string> VisualLabels(DependencyObject root)
    {if(root is TextBlock text)yield return text.Text;for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(string label in VisualLabels(VisualTreeHelper.GetChild(root,i)))yield return label;}
}
namespace Scout
{
    // The editor is hosted as content in production. This test shell deliberately
    // excludes MainWindow, native hooks, settings writes and semantic processes.
    internal static class SemanticEngineSession { internal static bool ReferenceAvailable=>false; }
    // No microphones and no reading of pictures here: Settings is drawn with what Windows answers through these.
    public sealed record CaptureDeviceInfo(string Id,string FriendlyName,bool IsDefault);
    internal static class AudioCaptureService { internal static IReadOnlyList<CaptureDeviceInfo> EnumerateMicrophones()=>[]; }
    internal static class MediaContentReader { internal static string[] InstalledOcrLanguages=>[]; }
    internal class InternalPageWindow:Window
    {
        internal Action<bool>? Completed;
        internal virtual bool GoBack()=>false;
        internal void Complete(bool value)=>Completed?.Invoke(value);
    }
}
