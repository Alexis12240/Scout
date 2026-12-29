using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

internal static class Program
{
 [STAThread]static void Main()
 {
  var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../src/Scout.App"));
  XNamespace w="http://schemas.microsoft.com/winfx/2006/xaml/presentation",x="http://schemas.microsoft.com/winfx/2006/xaml";
  var app=new Application();
  var resources=XDocument.Load(Path.Combine(root,"App.xaml")).Descendants(w+"ResourceDictionary").First();
  resources.SetAttributeValue(XNamespace.Xmlns+"x",x.NamespaceName);
  foreach(var source in resources.Descendants().Attributes("Source"))source.Value=new Uri(Path.Combine(root,source.Value)).AbsoluteUri;
  resources.Elements(w+"BitmapImage").Remove();
  resources.Elements(w+"FontFamily").Single().Value="Segoe UI";
  app.Resources=(ResourceDictionary)XamlReader.Parse(resources.ToString());
  Scout.ThemePalette.Apply(app.Resources,"Oscuro","ShellCyan",new(false,false));
  var retainedStyle=new Style(typeof(TextBlock));retainedStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty,new DynamicResourceExtension("Ink")));retainedStyle.Seal();
  var retainedText=new TextBlock{Style=retainedStyle,Text="Vista que sigue abierta"};
  var retainedSurface=Scout.ThemePalette.UseTheme(new Border(),Border.BackgroundProperty,"RaisedBrush");
  var legacyBrush=new SolidColorBrush(Colors.White);var legacyStyle=new Style(typeof(TextBlock));legacyStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty,legacyBrush));legacyStyle.Seal();
  if(!legacyBrush.IsFrozen)throw new Exception("No se reprodujo el congelado de brushes de la implementación anterior.");
  var panel=new StackPanel{Margin=new Thickness(24),Width=460};panel.Children.Add(retainedText);panel.Children.Add(retainedSurface);
  var heading=new TextBlock{FontSize=23,Margin=new Thickness(0,0,0,18)};heading.SetResourceReference(TextBlock.ForegroundProperty,"Ink");panel.Children.Add(heading);
  var primary=new Button{Content="Listo ↵",Style=(Style)app.Resources["PrimaryButton"],HorizontalAlignment=HorizontalAlignment.Left};panel.Children.Add(primary);
  var secondary=new Button{Content="Cancelar",Style=(Style)app.Resources["SecondaryButton"],HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(2,12,2,12)};panel.Children.Add(secondary);
  var toggle=new TestToggle{Content="Transparencia",IsChecked=true,Style=(Style)app.Resources["SettingsToggle"],Margin=new Thickness(0,12,0,12)};panel.Children.Add(toggle);
  var slider=new Slider{Minimum=30,Maximum=85,Value=35,Style=(Style)app.Resources["ModernSlider"],Margin=new Thickness(0,12,0,12)};panel.Children.Add(slider);
  var combo=new ComboBox{Margin=new Thickness(0,12,0,12)};combo.Items.Add("Inter");combo.Items.Add("Segoe UI");combo.SelectedIndex=0;panel.Children.Add(combo);
  var input=new TextBox{Text="Buscar en ajustes…",Margin=new Thickness(0,12,0,12)};panel.Children.Add(input);
  var disabled=new Button{Content="Núcleo conectado",IsEnabled=false,Style=(Style)app.Resources["PrimaryButton"],HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,12,0,12)};panel.Children.Add(disabled);
  var expander=new Expander{Header="Detalles técnicos",Content=new TextBlock{Text="Contenido técnico"},Margin=new Thickness(0,6,0,0)};panel.Children.Add(expander);
  var surface=new Border{Child=panel};surface.SetResourceReference(Border.BackgroundProperty,"SurfaceBrush");
  // Resource changes are broadcast to application Windows. Attach the controls
  // to a real, hidden HWND instead of testing an unattached visual tree.
  const int CanvasWidth=508,CanvasHeight=680;
  var host=new Window{Content=surface,Width=CanvasWidth,Height=CanvasHeight,WindowStyle=WindowStyle.None};new System.Windows.Interop.WindowInteropHelper(host).EnsureHandle();
  var colors=new[]{"ShellCyan","ShellViolet","Cyan","Violet","Amber","Coral"};
  foreach(var mode in new[]{"Oscuro","Claro","Oscuro"})foreach(var color in colors)
  {
   Scout.ThemePalette.Apply(app.Resources,mode,color,new(false,false));heading.Text="Controles · "+mode+" · "+color;Layout(surface,CanvasWidth,CanvasHeight);
   Color accent=Paint("Accent"),ink=Paint("AccentInk");
   if(((SolidColorBrush)retainedText.Foreground).Color!=Paint("Ink"))throw new Exception("Vista abierta conserva tinta del tema anterior.");
   if(((SolidColorBrush)retainedSurface.Background).Color!=Paint("RaisedBrush"))throw new Exception("Superficie abierta conserva tema anterior.");
   if(Scout.AccentTheme.Contrast(accent,Paint("SurfaceBrush"))<4.5)throw new Exception(mode+color+": acento ilegible sobre superficie.");
   foreach(var text in new[]{"Ink","Muted"})foreach(var background in new[]{"SurfaceBrush","RaisedBrush","MenuBrush","SelectionBrush","HoverBrush"})if(Scout.AccentTheme.Contrast(Paint(text),Paint(background))<4.5)throw new Exception(mode+color+": contraste insuficiente en "+text+"/"+background);
   foreach(var key in new[]{"Accent","AccentHover","AccentPressed"})if(Scout.AccentTheme.Contrast(Paint(key),ink)<4.5)throw new Exception(color+": contraste insuficiente en "+key);
   if(((SolidColorBrush)primary.Background).Color!=Paint("ButtonAccent")||((SolidColorBrush)primary.Foreground).Color!=Paint("ButtonAccentInk")||Scout.AccentTheme.Contrast(Paint("ButtonAccent"),Paint("ButtonAccentInk"))<4.5)throw new Exception(color+": botón existente no se actualiza.");
   foreach(var control in new Control[]{toggle,input,combo})if(((SolidColorBrush)control.Foreground).Color!=Paint("Ink"))throw new Exception("Control foreground stale: "+control.GetType().Name);
   var track=(Border)toggle.Template.FindName("Track",toggle);
   if(((SolidColorBrush)track.Background).Color!=accent)throw new Exception(color+": switch existente no se actualiza.");
   var disabledChrome=(Border)disabled.Template.FindName("Chrome",disabled);
   // A button that cannot be used keeps no accent: the color would promise something.
   if(disabled.Opacity!=.45||((SolidColorBrush)disabledChrome.Background).Color!=Paint("ButtonDisabled")||((SolidColorBrush)disabled.Foreground).Color!=Paint("Ink"))throw new Exception(mode+color+": PrimaryButton apagado conserva color.");
   if(((SolidColorBrush)secondary.Background).Color!=Paint("ButtonFill"))throw new Exception(mode+color+": un botón con nombre se quedó sin relleno.");
   var expanderToggle=(ToggleButton)expander.Template.FindName("ExpanderToggle",expander);
   if(expanderToggle is null||((SolidColorBrush)expanderToggle.Foreground).Color!=Paint("Ink"))throw new Exception(mode+color+": ExpanderToggle no propaga Ink.");
   var sliderTrack=(Track)slider.Template.FindName("PART_Track",slider);if(sliderTrack.Thumb is null||sliderTrack.DecreaseRepeatButton is null||sliderTrack.IncreaseRepeatButton is null)throw new Exception("Slider perdió partes nativas.");
   slider.Value=72;Layout(surface,CanvasWidth,CanvasHeight);if(sliderTrack.Value!=72)throw new Exception("Slider no sincroniza valor.");slider.Value=35;
   var popup=(Popup)combo.Template.FindName("PART_Popup",combo);if(((SolidColorBrush)((Border)combo.Template.FindName("DropSurface",combo)).Background).Color!=Paint("MenuBrush"))throw new Exception("Popup existente conserva superficie del tema anterior.");if(popup is null||combo.SelectedItem as string!="Inter")throw new Exception("ComboBox perdió selección o popup.");
   toggle.Toggle();Layout(surface,CanvasWidth,CanvasHeight);if(toggle.IsChecked!=false||((FrameworkElement)toggle.Template.FindName("Thumb",toggle)).HorizontalAlignment!=HorizontalAlignment.Left)throw new Exception("Switch no apaga.");toggle.Toggle();Layout(surface,CanvasWidth,CanvasHeight);
   input.IsInactiveSelectionHighlightEnabled=true;input.SelectAll();Layout(surface,CanvasWidth,CanvasHeight);
   if(((SolidColorBrush)input.SelectionTextBrush).Color!=Paint("Ink")||input.SelectionOpacity>.5)throw new Exception(color+": selección puede tapar el texto.");
   var selectedSurface=new RenderTargetBitmap(CanvasWidth,CanvasHeight,96,96,PixelFormats.Pbgra32);selectedSurface.Render(surface);
   var inputOrigin=input.TransformToAncestor(surface).Transform(new Point());
   var selected=new CroppedBitmap(selectedSurface,new Int32Rect((int)Math.Ceiling(inputOrigin.X),(int)Math.Ceiling(inputOrigin.Y),(int)Math.Floor(input.ActualWidth),(int)Math.Floor(input.ActualHeight)));
   var pixels=new byte[selected.PixelWidth*selected.PixelHeight*4];selected.CopyPixels(pixels,selected.PixelWidth*4,0);int glyphPixels=0;
   for(int p=0;p<pixels.Length;p+=4)if((mode=="Oscuro"?pixels[p]>180&&pixels[p+1]>180&&pixels[p+2]>180:pixels[p]<110&&pixels[p+1]<110&&pixels[p+2]<110)&&pixels[p+3]>200)glyphPixels++;
   var selectedEncoder=new PngBitmapEncoder();selectedEncoder.Frames.Add(BitmapFrame.Create(selected));using(var selectedFile=File.Create(Path.Combine(AppContext.BaseDirectory,"selection-"+mode+"-"+color+".png")))selectedEncoder.Save(selectedFile);
   if(glyphPixels<50)throw new Exception(color+": texto seleccionado no legible en render ("+glyphPixels+" píxeles claros).");
   input.Select(input.Text.Length,0);input.IsInactiveSelectionHighlightEnabled=false;
   var bitmap=new RenderTargetBitmap(CanvasWidth,CanvasHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
   foreach(var control in new FrameworkElement[]{retainedText,toggle,combo,input,expander})
   {
    var origin=control.TransformToAncestor(surface).Transform(new Point());
    var clip=new CroppedBitmap(bitmap,new Int32Rect((int)Math.Ceiling(origin.X),(int)Math.Ceiling(origin.Y),(int)Math.Min(200,Math.Floor(control.ActualWidth)),(int)Math.Floor(control.ActualHeight)));
    var textPixels=new byte[clip.PixelWidth*clip.PixelHeight*4];clip.CopyPixels(textPixels,clip.PixelWidth*4,0);var currentInk=Paint("Ink");int visibleInk=0;
    for(int p=0;p<textPixels.Length;p+=4)if(Math.Abs(textPixels[p]-currentInk.B)<35&&Math.Abs(textPixels[p+1]-currentInk.G)<35&&Math.Abs(textPixels[p+2]-currentInk.R)<35&&textPixels[p+3]>200)visibleInk++;
    if(visibleInk<15)throw new Exception(mode+": render con tinta obsoleta en "+control.GetType().Name+" ("+visibleInk+")");
   }
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"theme-"+mode+"-"+color+".png"));encoder.Save(stream);
   Console.WriteLine($"PASS {mode} {color}: recursos dinámicos en controles existentes, contraste >=4.5 en normal/hover/pressed, switch, slider, selección, expander y disabled.");
  }
  if(((SolidColorBrush)primary.Background).Color!=Paint("ButtonAccent"))throw new Exception("Se perdió actualización dinámica.");
  Scout.ThemePalette.Apply(app.Resources,"Oscuro","ShellCyan",new(false,true));Layout(surface,CanvasWidth,CanvasHeight);
  var hcChrome=(Border)disabled.Template.FindName("Chrome",disabled);
  if(((SolidColorBrush)hcChrome.Background).Color!=Paint("ButtonDisabled")||((SolidColorBrush)hcChrome.BorderBrush).Color!=SystemColors.WindowTextColor||((SolidColorBrush)disabled.Foreground).Color!=Paint("Ink"))throw new Exception("Alto contraste: PrimaryButton disabled perdió colores del sistema.");
  var hcExpander=(ToggleButton)expander.Template.FindName("ExpanderToggle",expander);
  if(((SolidColorBrush)hcExpander.Foreground).Color!=Paint("Ink"))throw new Exception("Alto contraste: Expander perdió Ink.");
  Console.WriteLine("PASS HighContrast: PrimaryButton disabled y Expander usan colores de alto contraste.");
  Scout.ThemePalette.Apply(app.Resources,"Oscuro","ShellCyan",new(false,false));
  RenderButtons();
  RenderResults();
  RenderEdges();
  PlaceBesideBar();
  RenderWidgets();
  PageIconChecks.Run();
  RenderNotice();
  PlaceNotice();PlaceTimer();RenderTimerCapsule();
  RenderWebFrames();
  GrowWelcomes();RenderMusicWelcome();RenderCalendarWelcome();
  RenderNews();
  RenderCopied();RenderNotes();
  HearCopies();
  RenderAgenda();
  KeepCalendar();
  RenderSwitches();
  host.Close();app.Shutdown();
  // One sheet with every family in every state, over the darkest and the lightest panel there is.
  void RenderButtons()
  {
   var sheet=new StackPanel{Orientation=Orientation.Vertical};sheet.Resources.MergedDictionaries.Add(Scout.ThemePalette.Glass);
   foreach(byte level in new byte[]{8,84})
   {
    var grid=new System.Windows.Controls.Primitives.UniformGrid{Columns=4,Margin=new Thickness(20,12,20,12)};
    foreach(var family in new[]{"PrimaryButton","SecondaryButton","QuietButton","LabelButton","DestroyButton","LargePrimaryButton","LargeButton"})
     for(int state=0;state<4;state++)
     {
      object content=family switch{"DestroyButton"=>"Mandar a la papelera","QuietButton"=>"Volver","LabelButton"=>"3 de 12","PrimaryButton" or "LargePrimaryButton"=>"Abrir",_=>"Vista previa"};
      var button=new Button{Content=content,Tag=state,IsEnabled=state!=3,HorizontalAlignment=HorizontalAlignment.Center};button.SetResourceReference(FrameworkElement.StyleProperty,family);grid.Children.Add(button);
     }
    sheet.Children.Add(new Border{Background=new SolidColorBrush(Color.FromRgb(level,level,level)),Child=grid});
   }
   host.Content=sheet;Layout(sheet,640,680);
   foreach(var button in sheet.Children.OfType<Border>().SelectMany(row=>((Panel)row.Child).Children.OfType<Button>()))
   {
    if(button.Template.FindName("Chrome",button) is not Border||button.Template.FindName("Light",button) is not Border light)throw new Exception("Un botón perdió sus capas.");
    if(button.ActualHeight<32)throw new Exception("Un botón responde en menos de 32 de alto: "+button.ActualHeight);
    // The pointer cannot be moved here, so its light is set as the triggers would.
    bool main=button.Template.FindName("Behind",button) is Border;
    if((int)button.Tag is 1 or 2)light.Opacity=main?(int)button.Tag*.08:(double)button.FindResource((int)button.Tag==1?"ButtonHoverLight":"ButtonPressLight");
    if(main&&(int)button.Tag==2)((Border)button.Template.FindName("Halo",button)).Opacity=1;
   }
   Layout(sheet,640,680);
   var bitmap=new RenderTargetBitmap(1280,1360,192,192,PixelFormats.Pbgra32);bitmap.Render(sheet);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"buttons.png"));encoder.Save(stream);
   Console.WriteLine("PASS Botones: todas las familias conservan sus capas y responden en 32 de alto o más.");
  }
  // The rows as the launcher draws them: the tall one selected, and with the selection already on another row.
  void RenderResults()
  {
   var list=XDocument.Load(Path.Combine(root,"Ventana","MainWindow.xaml")).Descendants(w+"ListBox").Single(e=>(string?)e.Attribute(x+"Name")=="Results");
   var source=new XElement(w+"ListBox",new XAttribute(XNamespace.Xmlns+"x",x.NamespaceName),new XAttribute(XNamespace.Xmlns+"glass","clr-namespace:Scout.Glass"),list.Element(w+"ListBox.Resources"),list.Element(w+"ListBox.ItemTemplate"));
   source.Descendants().Attributes("Click").Remove();
   source.Descendants(w+"Setter").Where(e=>((string?)e.Attribute("Property"))?.StartsWith("glass:")==true).Remove();
   var sheet=new StackPanel();sheet.Resources.MergedDictionaries.Add(Scout.ThemePalette.Glass);
   var lists=new List<ListBox>();
   foreach(int selected in new[]{0,1})
   {
    var rows=(ListBox)XamlReader.Parse(source.ToString().Replace("\"clr-namespace:Scout.Glass\"","\"clr-namespace:Scout.Glass;assembly="+typeof(Scout.Glass.RowInTurn).Assembly.GetName().Name+"\""));rows.Background=Brushes.Transparent;rows.BorderThickness=new Thickness(0);
    rows.ItemsSource=new[]{new TestRow("Presupuesto 2026.xlsx","Documentos","Archivo",true),new TestRow("Presupuesto viejo.xlsx","Documentos","Archivo",false),new TestRow("Presupuestos","Documentos","Carpeta",false)};
    rows.SelectedIndex=selected;lists.Add(rows);
    sheet.Children.Add(new Border{Background=new SolidColorBrush(Color.FromRgb(20,20,20)),Padding=new Thickness(0,12,0,12),Child=rows});
   }
   host.Content=sheet;Layout(sheet,640,440);
   for(int i=0;i<lists.Count;i++)
   {
    var heights=Enumerable.Range(0,3).Select(n=>((FrameworkElement)lists[i].ItemContainerGenerator.ContainerFromIndex(n)).ActualHeight).ToArray();
    if(heights[0]<70||heights[1]>=60||heights[1]!=heights[2])throw new Exception("La mejor coincidencia no es la única fila alta: "+string.Join(", ",heights));
    var shown=Find<Button>(lists[i]).Where(b=>Shown(b)).ToArray();
    if(shown.Length!=1)throw new Exception("La fila alta debe enseñar un solo botón y enseña "+shown.Length);
    bool tinted=((SolidColorBrush)shown[0].Background).Color==Paint("ButtonAccent");
    if(tinted!=(i==0))throw new Exception("El botón de la fila alta lleva color solo mientras está elegida.");
   }
   var bitmap=new RenderTargetBitmap(1280,880,192,192,PixelFormats.Pbgra32);bitmap.Render(sheet);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"results.png"));encoder.Save(stream);
   Console.WriteLine("PASS Resultados: una sola fila alta, con un botón que lleva color mientras está elegida.");
  }
  // The widgets with everything to say, and with nothing: then only the shortcuts are left and the window is short.
  void RenderWidgets()
  {
   var now=new DateTime(2026,12,26,11,5,0);
   // A made-up icon, kept and read back: the first page has its own and the rest keep their drawing.
   string iconFolder=Path.Combine(AppContext.BaseDirectory,"icons-check");if(Directory.Exists(iconFolder))Directory.Delete(iconFolder,true);
   var pages=Scout.Core.WebWidgetCatalog.Presets;var drawing=new DrawingVisual();
   using(var context=drawing.RenderOpen()){context.DrawEllipse(Brushes.SeaGreen,null,new Point(16,16),16,16);context.DrawEllipse(Brushes.White,null,new Point(16,16),7,7);}
   var picture=new RenderTargetBitmap(32,32,96,96,PixelFormats.Pbgra32);picture.Render(drawing);
   var pictureEncoder=new PngBitmapEncoder();pictureEncoder.Frames.Add(BitmapFrame.Create(picture));using var png=new MemoryStream();pictureEncoder.Save(png);
   if(!new Scout.PageIcons(iconFolder).Keep(pages[0],png.ToArray()))throw new Exception("No se guardó el icono de la página.");
   if(new Scout.PageIcons(iconFolder).Keep(pages[1],[1,2,3]))throw new Exception("Se guardó un icono que no se puede leer.");
   File.WriteAllBytes(Path.Combine(iconFolder,pages[2].Id+".png"),[4,5,6]);
   var icons=new Scout.PageIcons(iconFolder);icons.Load(pages);
   if(icons.Find(pages[0]) is null||pages.Skip(1).Any(page=>icons.Find(page) is not null))throw new Exception("Los iconos guardados no se leen bien.");
   if(Scout.PageIcons.Owner("https://calendar.google.com/calendar/u/0/r")?.Id!="google-calendar"||Scout.PageIcons.Owner("https://accounts.google.com/signin") is not null||Scout.PageIcons.Owner("https://outlook.live.com/mail/") is not null)throw new Exception("Un icono se le daría a otra página.");
   if(!Scout.PageIcons.HasCount("(3) WhatsApp")||Scout.PageIcons.HasCount("WhatsApp"))throw new Exception("No se distingue el icono con número.");
   Scout.WidgetsContent Fill(bool full)
   {
    var widgets=new Scout.WidgetsContent{Width=400,Margin=new Thickness(16),VerticalAlignment=VerticalAlignment.Top};
    widgets.ShowShortcuts([..Scout.Core.WebWidgetCatalog.Presets.Take(4)],full?null:icons.Find);
    if(!full)return widgets;
    widgets.ShowTask(new(Scout.ScoutTaskKind.Meaning,"Análisis semántico","144 de 214 documentos",144/214d,Others:2),false);
    var clock=now;var timer=new Scout.ScoutTimer(()=>clock);timer.Start(TimeSpan.FromMinutes(25),"estudio");clock=clock.AddSeconds(396);widgets.ShowTimer(timer);
    widgets.ShowReading(new(@"C:\Documentos\Informe de actividades del segundo semestre.pdf",3,12,now.AddDays(-1).ToUniversalTime()),now);
    widgets.ShowMachine(new("C",121L<<30,476L<<30,.41,TimeSpan.FromMinutes(130)));
    return widgets;
   }
   var full=Fill(true);var empty=Fill(false);
   // The first day: everything on and nothing to say yet. Each one tells what it is for, and the timer can be started.
   var first=Fill(false);first.ShowTimer(new Scout.ScoutTimer(()=>now));first.ShowReading(null,now,hint:true);first.AskForCalendar("Falta conectar tu calendario.");
   first.ShowCopied([],"Apagado: Scout no mira lo que copias.",off:true);first.ShowMachine(new("C",121L<<30,476L<<30,.41,TimeSpan.FromMinutes(130)));
   var row=new StackPanel{Orientation=Orientation.Horizontal};row.Resources.MergedDictionaries.Add(Scout.ThemePalette.Glass);
   foreach(var widgets in new[]{full,empty,first})row.Children.Add(new Border{CornerRadius=new CornerRadius(30),Margin=new Thickness(16),VerticalAlignment=VerticalAlignment.Top,Background=new SolidColorBrush(Color.FromRgb(20,20,20)),Child=widgets});
   var sheet=new Border{Background=new SolidColorBrush(Color.FromRgb(70,80,96)),Child=row};
   host.Content=sheet;Layout(sheet,1395,785);
   {
    var asked=new List<TimeSpan>();first.TimerStartRequested+=asked.Add;int on=0;first.CopiedTurnedOn+=()=>on++;
    var choices=Find<Button>(first).Where(b=>Shown(b)&&System.Windows.Automation.AutomationProperties.GetName(b).StartsWith("Temporizador de")).ToArray();
    foreach(var choice in choices)choice.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    first.CopiedTurnOn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    if(!asked.SequenceEqual([TimeSpan.FromMinutes(5),TimeSpan.FromMinutes(10),TimeSpan.FromMinutes(25),TimeSpan.FromHours(1)])||choices.Any(b=>b.ActualHeight<32||b.ActualWidth<70)||on!=1)throw new Exception("El temporizador no se puede empezar desde los widgets, o lo copiado no se puede encender.");
    if(first.ActualHeight>745||first.ReadingCard.Visibility==Visibility.Visible||first.ReadingEmpty.Visibility!=Visibility.Visible)throw new Exception($"Los widgets sin datos miden {first.ActualHeight} o no dicen para qué son.");
   }
   if(empty.ActualHeight>210||full.ActualHeight<600||full.ActualHeight>715)throw new Exception($"La ventana de widgets mide {full.ActualHeight} llena y {empty.ActualHeight} vacía.");
   foreach(var widgets in new[]{full,empty})
   {
    var buttons=Find<Button>(widgets).Where(b=>Shown(b)).ToArray();
    if(buttons.Length!=(ReferenceEquals(widgets,full)?12:7))throw new Exception("Los widgets enseñan "+buttons.Length+" botones.");
    if(buttons.Any(b=>b.ActualHeight<32||string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(b))))throw new Exception("Un botón de los widgets es chico o no tiene nombre.");
   }
   {
    // A connected calendar with nothing coming says so and does not ask to be connected again.
    var free=new Scout.WidgetsContent();free.ShowFreeAgenda("Nada para hoy ni mañana.");
    bool told=free.AgendaSection.Visibility==Visibility.Visible&&free.AgendaAsk.Visibility==Visibility.Visible&&free.AgendaConnect.Visibility!=Visibility.Visible;
    free.AskForCalendar("Falta conectar tu calendario.");
    if(!told||free.AgendaConnect.Visibility!=Visibility.Visible)throw new Exception("La agenda sin citas se confunde con la que falta conectar.");
   }
   foreach(var page in Scout.Core.WebWidgetCatalog.Presets.Take(4))if(!Find<TextBlock>(empty).Any(t=>t.Text==page.Title&&t.ActualHeight>0))throw new Exception("Falta el nombre de "+page.Title);
   if(Find<Image>(empty).Count(i=>i.ActualWidth==22)!=1||Find<Image>(full).Any())throw new Exception("Cada acceso lleva el icono de su página, o su dibujo si no lo tiene.");
   {
    // The cross asks to remove the timer, and without a timer its card goes away.
    int removed=0;full.TimerRemoveRequested+=()=>removed++;
    full.TimerRemove.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    var gone=new Scout.WidgetsContent();var left=new Scout.ScoutTimer(()=>now);left.Start(TimeSpan.FromMinutes(5),null);gone.ShowTimer(left);bool shown=gone.TimerSection.Visibility==Visibility.Visible;left.Clear();gone.ShowTimer(left);
    if(removed!=1||!shown||gone.TimerRunning.Visibility!=Visibility.Collapsed||gone.TimerIdle.Visibility!=Visibility.Visible)throw new Exception("La equis no quita el temporizador.");
   }
   if(Math.Abs(full.DriveBar.Value-121/476d)>.001||Math.Abs(full.BatteryBar.Value-.41)>.001||full.DriveBar.ActualWidth<100||Math.Abs(full.DriveBar.ActualWidth-full.BatteryBar.ActualWidth)>.5)throw new Exception($"Las barras del equipo no marcan lo que queda o no miden lo mismo: {full.DriveBar.ActualWidth} y {full.BatteryBar.ActualWidth}.");
   {
    int closed=0;full.CloseRequested+=()=>closed++;full.CloseButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    if(closed!=1||!Shown(full.CloseButton))throw new Exception("La equis de los widgets no se ve o no los cierra.");
   }
   {
    // Put in order: one row for each card, dragged to its place, and the order is told whole.
    void Press(Button button)=>button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    var place=new Scout.WidgetsContent{Width=400};place.ShowShortcuts([..Scout.Core.WebWidgetCatalog.Presets.Take(4)]);
    place.ShowOrder([],id=>id!="agenda");
    IReadOnlyList<string>? told=null;int times=0;place.Arranged+=now=>{told=now;times++;};
    var black=new Border{Background=new SolidColorBrush(Color.FromRgb(20,20,20)),VerticalAlignment=VerticalAlignment.Top,Child=place};black.Resources.MergedDictionaries.Add(Scout.ThemePalette.Glass);
    host.Content=black;Press(place.ArrangeButton);Layout(black,400,520);
    var lines=place.ArrangeRows.Children.Cast<Border>().ToArray();
    if(!place.IsArranging||Shown(place.Cards)||lines.Length!=7||lines.Any(r=>r.ActualHeight<44))throw new Exception("Ordenar no enseña una fila por tarjeta.");
    var machine=lines.Single(r=>(string)r.Tag=="machine");
    place.Lift(machine,10);place.DragTo(75);
    if(told is not null)throw new Exception("El orden se guarda antes de soltar.");
    Layout(black,400,520);
    var moving=new RenderTargetBitmap(800,1040,192,192,PixelFormats.Pbgra32);moving.Render(black);
    var drawn=new PngBitmapEncoder();drawn.Frames.Add(BitmapFrame.Create(moving));using(var arranging=File.Create(Path.Combine(AppContext.BaseDirectory,"arranging.png")))drawn.Save(arranging);
    place.Drop();
    if(times!=1||!told!.SequenceEqual(["agenda","tasks","machine","timer","notes","reading","copied","open"]))throw new Exception("Al soltar quedó: "+string.Join(",",told??[]));
    place.Lift(machine,10);place.DragTo(9999);place.Drop();
    if(told[^1]!="machine")throw new Exception("Arrastrar hasta abajo no la deja al final.");
    place.Lift(machine,10);place.Drop();
    if(times!=2)throw new Exception("Soltar en el mismo lugar guarda otra vez.");
    Press(place.ArrangeDone);
    if(place.IsArranging||!place.Movable.Children.Cast<FrameworkElement>().Select(c=>c.Name).SequenceEqual(["AgendaSection","TaskSection","TimerSection","NotesSection","ReadingSection","CopiedSection","OpenSection","MachineSection"]))throw new Exception("Las tarjetas no quedan en el orden elegido.");
    host.Content=sheet;Layout(sheet,1395,785);
   }
   if(Find<Slider>(full).Any())throw new Exception("Volumen y brillo ya no van en los widgets.");
   full.ShowTask(new(Scout.ScoutTaskKind.Files,"Índice de archivos","Buscando cambios",null),false);
   if(Find<TextBlock>(full).Any(t=>t.Text.EndsWith('%')&&t.Text.Length<6))throw new Exception("Sin dato real no debe haber porcentaje.");
   full.ShowTask(new(Scout.ScoutTaskKind.Meaning,"Análisis semántico","144 de 214 documentos",144/214d,Others:2),false);Layout(sheet,1395,785);
   var bitmap=new RenderTargetBitmap(2790,1570,192,192,PixelFormats.Pbgra32);bitmap.Render(sheet);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"widgets.png"));encoder.Save(stream);
   Console.WriteLine("PASS Widgets: llena y vacía, sin volumen ni reproductor, y sin porcentaje cuando no hay dato.");
  }
  // What opens beside the bar does not land on a page the user pinned there.
  void PlaceBesideBar()
  {
   var page=new Size(400,520);const double gap=12;
   Rect wide=new(0,0,1920,1032),laptop=new(0,0,1536,816),small=new(0,0,1280,672);
   foreach(var area in new[]{wide,laptop,small})
   {
    var bar=new Rect((area.Width-710)/2,40,710,74);
    bool sides=bar.Right+gap+page.Width<=area.Right;
    var first=Scout.BesideBar.Place(bar,page,area,gap,[]);var one=new Rect(first.Corner,page);
    if(sides?one.X!=bar.Right+gap||one.Y!=bar.Y||first.FromRight:one.Right!=bar.Right||one.Y<bar.Bottom||!first.FromRight)throw new Exception($"La primera ventanita no va en su lugar en {area.Width}: {one}.");
    var second=Scout.BesideBar.Place(bar,page,area,gap,[one]);var two=new Rect(second.Corner,page);
    // Two of 400 do not fit under a bar of 710; there the second goes where it always did.
    if(sides){if(Rect.Intersect(one,two) is{Width:>1,Height:>1}||two.Right!=bar.Left-gap||!second.FromRight)throw new Exception($"Una ventanita se abre encima de la anclada en {area.Width}: {two}.");}
    else if(two!=one)throw new Exception($"Sin lugar libre no va donde siempre: {two}.");
    if(!area.Contains(one)||!area.Contains(two))throw new Exception("Una ventanita se sale de la pantalla.");
   }
   var narrow=new Rect(285,40,710,74);
   var held=new Rect(Scout.BesideBar.Place(narrow,new(340,400),small,gap,[]).Corner,new Size(340,400));
   var free=Scout.BesideBar.Place(narrow,new(340,400),small,gap,[held]);
   if(free.Corner!=new Point(285,held.Y)||free.FromRight)throw new Exception("Debajo de la barra caben dos chicas, una a cada lado.");
   {
    // Pinned over the results it goes to the free side; with both taken, or without room, there is none.
    var bar=new Rect(413,40,710,74);Rect right=new(1135,40,400,520),left=new(1,40,400,520);
    if(Scout.BesideBar.Side(bar,page,laptop,gap,[])!=right.TopLeft||Scout.BesideBar.Side(bar,page,laptop,gap,[right])!=left.TopLeft||Scout.BesideBar.Side(bar,page,laptop,gap,[right,left]) is not null||Scout.BesideBar.Side(narrow,page,small,gap,[]) is not null)throw new Exception("La ventanita anclada no se hace a un lado como debe.");
   }
   {
    // From the widgets a wide page stays over the place they had, on either side, without covering the bar or leaving the screen.
    var chat=new Size(780,620);
    foreach(var area in new[]{wide,laptop,small})foreach(double top in new[]{40.0,Math.Round(area.Height*0.16),area.Bottom-110})
    {
     var bar=new Rect((area.Width-710)/2,top,710,74);
     var start=Scout.BesideBar.Place(bar,new(400,560),area,gap,[]);var widgets=new Rect(start.Corner,new Size(400,560));
     var born=Scout.BesideBar.InPlace(widgets,bar,chat,area,gap,[]);var at=new Rect(born.Corner,born.Size);
     double left=Math.Max(area.Bottom-bar.Bottom,bar.Top-area.Top)-gap;
     if(left>=chat.Height*0.75&&at.Height!=Math.Min(chat.Height,left)||at.Width!=chat.Width)throw new Exception($"La página no toma el alto que cabe en {area.Width}, barra en {top}: {at}.");
     if(!area.Contains(at)||left>=chat.Height*0.75&&Scout.BesideBar.Covers(at,bar)||at.Left>widgets.Left||at.Right<widgets.Right-1)throw new Exception($"La página no se queda donde estaban los widgets en {area.Width}, barra en {top}: {at}, widgets {widgets}.");
     var narrower=new Rect(Scout.BesideBar.InPlace(widgets,bar,page,area,gap,[]).Corner,page);
     if(start.Corner.Y==bar.Y&&narrower.TopLeft!=widgets.TopLeft)throw new Exception($"Una página que cabe junto a la barra cambia de esquina: {narrower}.");
    }
    var middle=new Rect(605,60,710,74);var beside=new Rect(1327,60,400,790);
    var grown=Scout.BesideBar.InPlace(beside,middle,chat,wide,gap,[]);
    if(grown.Corner!=new Point(1128,146)||grown.FromRight)throw new Exception($"WhatsApp no crece donde estaban los widgets: {grown}.");
    var mirrored=Scout.BesideBar.InPlace(new Rect(193,60,400,790),middle,chat,wide,gap,[]);
    if(mirrored.Corner!=new Point(12,146)||!mirrored.FromRight)throw new Exception($"A la izquierda no hace lo mismo: {mirrored}.");
    var pinned=new Rect(1500,200,400,520);
    if(Scout.BesideBar.Covers(new(Scout.BesideBar.InPlace(beside,middle,chat,wide,gap,[pinned]).Corner,chat),pinned))throw new Exception("La página que crece tapa una anclada.");
   }
   Console.WriteLine("PASS Junto a la barra: lo que se abre no tapa una ventanita anclada mientras haya otro lugar.");
  }
  // The fifth icon with one page and with two, what the capsule says, and the news inside the widgets.
  void RenderNews()
  {
   var pages=Scout.Core.WebWidgetCatalog.Presets;
   var one=new Scout.NewsBell();one.Show(pages[0],null,3,false);
   var two=new Scout.NewsBell();two.Show(null,null,5,false);
   var many=new Scout.NewsBell();many.Show(pages[3],null,120,false);
   int pressed=0;foreach(var bell in new[]{one,two,many})bell.Pressed+=()=>pressed++;
   var said=new Scout.NoticeContent();said.Show(new("ChatGlyph",pages[0].Title,Scout.WebNap.Words(pages[0],3,false),"Abrir"));
   var widgets=new Scout.WidgetsContent{Width=400};
   widgets.ShowNews([new(pages[0],Scout.WebNap.Words(pages[0],3,false)),new(pages[3],Scout.WebNap.Words(pages[3],2,false))],_=>null);
   widgets.ShowShortcuts([..pages.Take(4)]);
   Border Black(FrameworkElement child,double radius)=>new(){CornerRadius=new CornerRadius(radius),Margin=new Thickness(12),HorizontalAlignment=HorizontalAlignment.Left,Background=new SolidColorBrush(Color.FromRgb(20,20,20)),Child=child};
   var bells=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(12),Children={one,two,many}};
   var sheet=new StackPanel{Background=new SolidColorBrush(Color.FromRgb(70,80,96)),Children={Black(bells,30),Black(new Border{Width=Scout.NoticeContent.CapsuleWidth,Child=said},31),Black(widgets,30)}};sheet.Resources.MergedDictionaries.Add(Scout.ThemePalette.Glass);
   host.Content=sheet;Layout(sheet,424,560);
   if(one.Number!="3"||two.Number!="5"||many.Number!="99+")throw new Exception("La cuenta del icono de avisos no es la suya.");
   foreach(var bell in new[]{one,two,many})
   {
    if(bell.Button.ActualHeight<32||string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(bell.Button)))throw new Exception("El icono de avisos es chico o no tiene nombre.");
    bell.Button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   }
   if(pressed!=3)throw new Exception("El icono de avisos no responde.");
   string? opened=null;widgets.WebOpened+=page=>opened=page.Id;
   Find<Button>(widgets).First(b=>System.Windows.Automation.AutomationProperties.GetName(b).Contains("sin leer")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   if(opened!=pages[0].Id)throw new Exception("La novedad no abre su página.");
   var bitmap=new RenderTargetBitmap(848,1120,192,192,PixelFormats.Pbgra32);bitmap.Render(sheet);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"news.png"));encoder.Save(stream);
   Console.WriteLine("PASS Avisos web: un solo icono con su cuenta, la cápsula y las novedades de la lista.");
  }
  // What was copied, in its rows: a path, a link, a text of several lines and one that does not fit.
  void RenderCopied()
  {
   var texts=new Scout.CopiedTexts();
   foreach(string text in new[]{"Comprar café y pilas AA",new string('x',300),"Hola:\n\n  te mando el avance del informe\n  y las fotos","https://es.wikipedia.org/wiki/Vidrio",@"C:\Documentos\Informe de actividades del segundo semestre.pdf"})texts.Add(text);
   var widgets=new Scout.WidgetsContent{Width=400};widgets.ShowShortcuts([..Scout.Core.WebWidgetCatalog.Presets.Take(4)]);
   widgets.ShowCopied([]);
   var sheet=new Border{Background=new SolidColorBrush(Color.FromRgb(70,80,96)),Child=new Border{CornerRadius=new CornerRadius(30),Margin=new Thickness(12),VerticalAlignment=VerticalAlignment.Top,Background=new SolidColorBrush(Color.FromRgb(20,20,20)),Child=widgets}};sheet.Resources.MergedDictionaries.Add(Scout.ThemePalette.Glass);
   host.Content=sheet;Layout(sheet,424,525);double empty=widgets.ActualHeight;
   widgets.ShowCopied(texts.Items);Layout(sheet,424,525);
   if(empty>210||widgets.ActualHeight>495)throw new Exception($"Lo copiado mide {widgets.ActualHeight}, y vacío {empty}.");
   var rows=Find<Button>(widgets).Where(b=>System.Windows.Automation.AutomationProperties.GetName(b).StartsWith("Volver a copiar")).ToArray();
   if(rows.Length!=5||rows.Any(b=>b.ActualHeight<36||b.ActualHeight>52))throw new Exception("Las filas de lo copiado no son cinco o no miden lo suyo: "+string.Join(", ",rows.Select(b=>b.ActualHeight)));
   string? again=null;widgets.CopyAgain=text=>{again=text;return Task.FromResult(true);};
   rows[1].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   if(again!=texts.Items[1]||Find<TextBlock>(rows[1]).Count(t=>t.Text=="Copiado")!=1)throw new Exception("Tocar una fila no la vuelve a copiar o no lo dice.");
   var bitmap=new RenderTargetBitmap(848,1050,192,192,PixelFormats.Pbgra32);bitmap.Render(sheet);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"copied.png"));encoder.Save(stream);
   {
    // The cross of a row shows with the pointer over it, and only takes that text.
    var cross=Find<Button>(widgets).Where(b=>System.Windows.Automation.AutomationProperties.GetName(b).StartsWith("Quitar de lo copiado")).ToArray();
    string? gone=null;widgets.CopiedRemoved+=text=>gone=text;again=null;
    cross[2].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    if(cross.Length!=5||cross.Any(b=>b.Visibility!=Visibility.Hidden)||gone!=texts.Items[2]||again is not null)throw new Exception("La equis de una fila no quita solo ese texto.");
    var over=(Grid)VisualTreeHelper.GetParent(cross[0]);over.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0){RoutedEvent=System.Windows.Input.Mouse.MouseEnterEvent});
    Layout(sheet,424,525);
    if(cross[0].Visibility!=Visibility.Visible||cross[0].ActualHeight<32)throw new Exception("La equis no sale al pasar el puntero.");
    bitmap=new RenderTargetBitmap(848,1050,192,192,PixelFormats.Pbgra32);bitmap.Render(sheet);
    encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var hovered=File.Create(Path.Combine(AppContext.BaseDirectory,"copied-over.png"));encoder.Save(hovered);
   }
   widgets.CopiedCleared+=texts.Clear;texts.Changed+=()=>widgets.ShowCopied(texts.Items);
   Find<Button>(widgets).Single(b=>b.Content as string=="Vaciar").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   if(texts.Items.Count>0||Find<Button>(widgets).Any(b=>System.Windows.Automation.AutomationProperties.GetName(b).StartsWith("Volver a copiar")))throw new Exception("Vaciar no borra lo copiado.");
   Console.WriteLine("PASS Copiado: cinco filas, volver a copiar y vaciar.");
  }
  // What is still to come and what was written down; with nothing of that there is no card.
  void RenderNotes()
  {
   var widgets=new Scout.WidgetsContent{Width=400};
   if(widgets.NotesSection.Visibility!=Visibility.Collapsed)throw new Exception("Sin recordatorios ni notas la tarjeta no debe salir.");
   var now=new DateTime(2026,12,28,15,40,0);string Hour(int hour)=>now.Date.AddHours(hour).ToString("t",System.Globalization.CultureInfo.GetCultureInfo(Scout.UiText.Language));DateTime At(int days,int hour)=>now.Date.AddDays(days).AddHours(hour).ToUniversalTime();
   Scout.Reminder doctor=new(At(0,17),"Llamar al doctor",false);
   widgets.ShowNotes([doctor,new(At(1,7),"",true),new(At(18,9),"Pagar la luz y revisar que el recibo venga a nombre de la empresa",false)],["Comprar leche","El taller cierra a las seis y hay que llevar la factura, las llaves y el papel que dieron la última vez"],now);
   var sheet=new Border{Background=new SolidColorBrush(Color.FromRgb(70,80,96)),Child=new Border{CornerRadius=new CornerRadius(30),Margin=new Thickness(12),VerticalAlignment=VerticalAlignment.Top,Background=new SolidColorBrush(Color.FromRgb(20,20,20)),Child=widgets}};sheet.Resources.MergedDictionaries.Add(Scout.ThemePalette.Glass);
   host.Content=sheet;Layout(sheet,424,560);
   var says=Find<TextBlock>(widgets.NotesRows).Select(t=>t.Text).ToArray();
   if(widgets.NotesRows.Children.Count!=5||!says.Contains("Hoy, "+Hour(17))||!says.Contains("Mañana, "+Hour(7))||!says.Contains("Alarma"))throw new Exception("Los recordatorios y las notas no dicen lo suyo: "+string.Join(" | ",says));
   var bitmap=new RenderTargetBitmap(848,1120,192,192,PixelFormats.Pbgra32);bitmap.Render(sheet);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"notes.png"));encoder.Save(stream);
   string? copied=null;Scout.Reminder? gone=null;widgets.CopyAgain=text=>{copied=text;return Task.FromResult(true);};widgets.ReminderRemoved+=one=>gone=one;
   void Press(string name)=>Find<Button>(widgets).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==name).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   Press("Copiar la nota: Comprar leche");Press("Quitar el recordatorio: Llamar al doctor");
   if(copied!="Comprar leche"||gone!=doctor)throw new Exception("Tocar una nota no la copia, o la equis no quita ese recordatorio.");
   Console.WriteLine("PASS Recordatorios y notas: cinco filas, copiar y quitar.");
  }
  // The next appointment with a place, with a call, and without a calendar.
  void RenderAgenda()
  {
   var now=new DateTimeOffset(new DateTime(2026,12,26,11,5,0,DateTimeKind.Local));
   var place=new Scout.WidgetsContent{Width=400};place.ShowAgenda(new("a","Asesoría de residencia",now.AddMinutes(25),"Sala 4"),now,"",true);
   var call=new Scout.WidgetsContent{Width=400};call.ShowAgenda(new("b","Revisión del proyecto con un título que no cabe en la tarjeta",now.AddMinutes(8),"",Call:"https://meet.google.com/abc-defg-hij"),now,"Te aviso a las 11:12",false);
   var ask=new Scout.WidgetsContent{Width=400};ask.AskForCalendar("Falta conectar tu calendario.");
   var none=new Scout.WidgetsContent{Width=400};none.HideAgenda();
   var said=new Scout.NoticeContent();said.Show(new("CalendarGlyph","Asesoría de residencia","en 10 minutos · Sala 4","Ver mapa"));
   var sheet=new StackPanel{Background=new SolidColorBrush(Color.FromRgb(70,80,96))};sheet.Resources.MergedDictionaries.Add(Scout.ThemePalette.Glass);
   var all=new[]{place,call,ask,none};
   foreach(var widgets in all){widgets.ShowShortcuts([]);sheet.Children.Add(new Border{CornerRadius=new CornerRadius(30),Margin=new Thickness(12),Background=new SolidColorBrush(Color.FromRgb(20,20,20)),Child=widgets});}
   sheet.Children.Insert(0,new Border{Width=Scout.NoticeContent.CapsuleWidth,CornerRadius=new CornerRadius(31),Margin=new Thickness(12),Background=new SolidColorBrush(Color.FromRgb(20,20,20)),Child=said});
   host.Content=sheet;Layout(sheet,424,1120);
   string Seen(FrameworkElement from)=>string.Join("|",Find<Button>(from).Where(b=>Shown(b)&&b.Content is string).Select(b=>(string)b.Content));
   if(Seen(place)!="Ver mapa|Posponer"||Seen(call)!="Entrar"||Seen(ask)!="Conectar"||Seen(none)!="")throw new Exception($"Los botones de la cita no son los suyos: {Seen(place)}, {Seen(call)}, {Seen(ask)}, {Seen(none)}");
   if(all.SelectMany(widgets=>Find<Button>(widgets)).Any(b=>Shown(b)&&b.ActualHeight<32))throw new Exception("Un botón de la cita es chico.");
   int asked=0,opened=0,later=0;ask.CalendarRequested+=()=>asked++;place.AppointmentOpened+=_=>opened++;place.AppointmentPostponed+=_=>later++;
   foreach(var button in Find<Button>(place).Concat(Find<Button>(ask)).Where(b=>Shown(b)&&b.Content is string).ToArray())button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   if((asked,opened,later)!=(1,1,1))throw new Exception("Un botón de la cita no responde.");
   var bitmap=new RenderTargetBitmap(848,2240,192,192,PixelFormats.Pbgra32);bitmap.Render(sheet);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"agenda.png"));encoder.Save(stream);
   Console.WriteLine("PASS Cita: con lugar, con videollamada, sin calendario y sin citas.");
  }
  // The widgets in Settings, and the notices of the computer and the tasks.
  void RenderSwitches()
  {
   var off=new List<string>();int asked=0;
   Scout.WidgetSwitch On(string name,bool on,Func<bool>? may=null)=>new(on,value=>{if(!value)off.Add(name);},may);
   var switches=new Scout.WidgetSwitches([Scout.Core.UiStrings.SettingsWidgetOn,Scout.Core.UiStrings.SettingsWidgetTells,Scout.Core.UiStrings.SettingsWidgetQuotes],
   [
    new(null,"WhatsApp Web",On("whatsapp",true,()=>++asked>1),On("avisar",true),On("texto",false)),
    new(null,"Spotify",On("spotify",true),null,null),
    new(null,"Google Calendar",On("calendar",false),On("avisar",true),On("texto",false))
   ]);
   var notices=new[]{new Scout.Notice("CheckGlyph","Análisis semántico listo","214 documentos","Ver"),new Scout.Notice("WarningGlyph","Queda 15 % de batería","unos 40 minutos","Ajustes",Warns:true),new Scout.Notice("WarningGlyph","El disco C está casi lleno","42 GB libres","Ajustes",Warns:true)}
    .Select(said=>{var content=new Scout.NoticeContent();content.Show(said);return content;}).ToArray();
   var sheet=new StackPanel{Background=new SolidColorBrush(Color.FromRgb(70,80,96))};sheet.Resources.MergedDictionaries.Add(Scout.ThemePalette.Glass);
   foreach(var notice in notices)sheet.Children.Add(new Border{Width=Scout.NoticeContent.CapsuleWidth,CornerRadius=new CornerRadius(31),Margin=new Thickness(12,12,12,0),Background=new SolidColorBrush(Color.FromRgb(20,20,20)),Child=notice});
   sheet.Children.Add(new Border{Margin=new Thickness(12),Padding=new Thickness(16),CornerRadius=new CornerRadius(18),Background=new SolidColorBrush(Color.FromRgb(20,20,20)),Child=switches});
   host.Content=sheet;Layout(sheet,560,440);
   var checks=Find<CheckBox>(switches).ToArray();
   if(checks.Length!=7||checks.Any(c=>string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(c))||c.ActualHeight<20))throw new Exception("Los interruptores de los widgets no son siete, o alguno es chico o no tiene nombre.");
   if(!checks[1].IsEnabled||checks[5].IsEnabled)throw new Exception("Avisar solo cuenta con el widget encendido.");
   checks[0].IsChecked=false;
   if(checks[0].IsChecked!=true||off.Count>0||!checks[1].IsEnabled)throw new Exception("Decir que no debía dejar la página encendida.");
   checks[0].IsChecked=false;checks[3].IsChecked=false;
   if(!off.SequenceEqual(["whatsapp","spotify"])||asked!=2||checks[1].IsEnabled)throw new Exception("Apagar un widget no se nota.");
   checks[0].IsChecked=true;Layout(sheet,560,440);
   if(!notices.Select(n=>((SolidColorBrush)((System.Windows.Shapes.Path)n.FindName("Icon")).Fill).Color==Color.FromRgb(0xFF,0xB9,0x28)).SequenceEqual([false,true,true]))throw new Exception("El ámbar va solo en el icono de lo que advierte.");
   var bitmap=new RenderTargetBitmap(1120,880,192,192,PixelFormats.Pbgra32);bitmap.Render(sheet);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"switches.png"));encoder.Save(stream);
   Console.WriteLine("PASS Interruptores: encender, avisar y texto, preguntando antes de cerrar una sesión, y avisos del equipo.");
  }
  // The link of the calendar: checked before it is kept, encrypted by Windows, read again without a connection, and forgotten.
  void KeepCalendar()
  {
   string folder=Path.Combine(AppContext.BaseDirectory,"calendar-check");if(Directory.Exists(folder))Directory.Delete(folder,true);
   const string link="https://calendario.example/ical/secreto-123/basic.ics";
   var web=new FakeWeb();
   var feed=new Scout.CalendarFeed(folder,web);
   var problems=System.Threading.Tasks.Task.Run(async()=>
   {
    var found=new List<Scout.CalendarProblem>{await feed.Connect("hola"),await feed.Connect("http://calendario.example/a.ics")};
    web.Answer="<!DOCTYPE html>";found.Add(await feed.Connect(link));
    web.Status=System.Net.HttpStatusCode.NotFound;found.Add(await feed.Connect(link));
    web.Status=null;found.Add(await feed.Connect(link));
    return found;
   }).Result;
   if(!problems.SequenceEqual([Scout.CalendarProblem.NotALink,Scout.CalendarProblem.NotALink,Scout.CalendarProblem.NotACalendar,Scout.CalendarProblem.Refused,Scout.CalendarProblem.Offline]))throw new Exception("Las fallas del calendario se dicen mal: "+string.Join(", ",problems));
   if(feed.Connected||Directory.Exists(folder))throw new Exception("Se guardó un enlace que no sirve.");
   web.Status=System.Net.HttpStatusCode.OK;web.Answer="BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:a\r\nSUMMARY:Cita secreta\r\nDTSTART:"+DateTime.UtcNow.AddHours(3).ToString("yyyyMMdd'T'HHmmss'Z'")+"\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
   if(System.Threading.Tasks.Task.Run(()=>feed.Connect(link.Replace("https:","webcal:"))).Result!=Scout.CalendarProblem.None||feed.Agenda.Count!=1)throw new Exception("No se leyó el calendario.");
   var files=Directory.GetFiles(folder);
   if(files.Length!=2||files.Any(file=>System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains("secret")))throw new Exception("El enlace o las citas quedaron a la vista en el disco.");
   web.Status=null;
   var later=new Scout.CalendarFeed(folder,web);
   System.Threading.Tasks.Task.Run(async()=>{await later.Load();await later.Refresh();}).Wait();
   if(!later.Connected||later.Agenda.Count!=1||later.Problem!=Scout.CalendarProblem.Offline||later.ReadAt is null)throw new Exception("Sin conexión no se usa lo último que se leyó.");
   System.Threading.Tasks.Task.Run(later.Forget).Wait();
   if(later.Connected||later.Agenda.Count>0||Directory.GetFiles(folder).Length>0)throw new Exception("Desconectar no borra el calendario.");
   Console.WriteLine("PASS Calendario: enlace comprobado, cifrado, leído sin conexión y borrado al desconectar.");
  }
  // The clipboard of Windows for real: what is copied is heard, and what carries the mark of a password is not.
  void HearCopies()
  {
   var heard=new System.Collections.Concurrent.ConcurrentQueue<string>();
   void Copy(string text,string? mark=null,int value=0)
   {
    var data=new DataObject();data.SetData(DataFormats.UnicodeText,text);
    if(mark is not null)data.SetData(mark,new MemoryStream(BitConverter.GetBytes(value)));
    Clipboard.SetDataObject(data,true);System.Threading.Thread.Sleep(400);
   }
   using(new Scout.ClipboardWatch((text,_)=>heard.Enqueue(text)))
   {
    System.Threading.Thread.Sleep(600);
    Copy("uno");
    Copy("secreto a","ExcludeClipboardContentFromMonitorProcessing",1);
    Copy("secreto b","CanIncludeInClipboardHistory",0);
    Copy("secreto c","Clipboard Viewer Ignore",1);
    Copy("dos","CanIncludeInClipboardHistory",1);
    // Many in a row: listening must never make a copy fail.
    for(int n=0;n<25;n++)Clipboard.SetDataObject("tres",true);
    System.Threading.Thread.Sleep(600);
   }
   System.Threading.Thread.Sleep(400);
   Copy("después");
   string all=string.Join("|",heard.Distinct());
   if(all!="uno|dos|tres")throw new Exception("Del portapapeles se oyó: "+all);
   Console.WriteLine("PASS Portapapeles: oye lo copiado, respeta las marcas de contraseña y calla al apagarse.");
  }
  // What Scout shows before a calendar: what comes next, nothing for the week, and a calendar without its link.
  void RenderCalendarWelcome()
  {
   var sheet=new StackPanel{Orientation=Orientation.Horizontal,Background=new SolidColorBrush(Color.FromRgb(70,80,96))};sheet.Resources.MergedDictionaries.Add(Scout.ThemePalette.Glass);
   var now=new DateTimeOffset(DateTime.Today.AddHours(11).AddMinutes(5));
   Scout.Appointment One(string title,DateTimeOffset at)=>new(title,title,at);
   var glances=new[]
   {
    new Scout.CalendarGlance([One("Junta con el equipo",now.AddMinutes(25)),One("Comida con un nombre tan largo que no cabe en la ventanita",now.AddHours(3)),One("",now.AddDays(1))]),
    new Scout.CalendarGlance([],"Nada con hora en los próximos siete días. Los eventos de todo el día están en el calendario."),
    new Scout.CalendarGlance([],"Conecta el enlace de este calendario y aquí saldrán tus próximos eventos.",Connect:true)
   };
   var heights=new List<double>();var asked=new List<string>();int resized=0;
   foreach(var glance in glances)
   {
    var page=Scout.Core.WebWidgetCatalog.FindById(heights.Count==1?"outlook-calendar":"google-calendar")!;var welcome=new Scout.CalendarWelcome();
    welcome.OpenRequested+=()=>asked.Add("abrir");welcome.NewRequested+=()=>asked.Add("nuevo");welcome.ConnectRequested+=()=>asked.Add("conectar");
    var frame=new Scout.WebWidgetFrame{Welcome=welcome};frame.ShowPage(page,null);frame.ShowState(Scout.WebPageState.Opening);frame.ShowWelcome(true);welcome.Show(glance,now);
    welcome.Resized+=()=>resized++;welcome.Show(glance,now.AddSeconds(20));
    var place=new Border{Width=400,CornerRadius=new CornerRadius(28),Margin=new Thickness(12),Background=new SolidColorBrush(Color.FromRgb(20,20,20)),VerticalAlignment=VerticalAlignment.Top,Child=frame};
    sheet.Children.Add(place);Layout(sheet,1272,420);heights.Add(place.Height=frame.HeightWithWelcome(400));
   }
   host.Content=sheet;Layout(sheet,1272,420);
   if(resized>0)throw new Exception("La portada del calendario cambia de tamaño sin que cambie nada.");
   if(heights[0]<=heights[1]||heights.Max()>396||heights.Min()<180)throw new Exception("La portada del calendario mide mal: "+string.Join(", ",heights));
   foreach(var welcome in Find<Scout.CalendarWelcome>(sheet))
   {
    var buttons=Find<Button>(welcome).Where(b=>Shown(b)).ToArray();
    if(buttons.Any(b=>b.ActualHeight<30||string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(b))&&b.Content is not string))throw new Exception("Un botón de la portada del calendario es chico o no tiene nombre.");
    foreach(var button in buttons)button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   }
   if(!asked.SequenceEqual(["abrir","nuevo","abrir","nuevo","conectar","abrir","nuevo"]))throw new Exception("Los botones de la portada del calendario piden: "+string.Join(", ",asked));
   if(!Find<TextBlock>(sheet).Any(text=>text.Text=="Cita sin título"))throw new Exception("Una cita sin título se queda en blanco.");
   var bitmap=new RenderTargetBitmap(2544,840,192,192,PixelFormats.Pbgra32);bitmap.Render(sheet);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"calendar-welcome.png"));encoder.Save(stream);
   Console.WriteLine("PASS Portada de calendario: lo que sigue, la semana libre y el enlace por conectar, con sus botones.");
  }
  // What arrives with the welcome already measured or on screen, as the song does on opening, has to have its room.
  void GrowWelcomes()
  {
   var now=new DateTimeOffset(DateTime.Today.AddHours(11));
   var song=new Scout.Core.NowPlayingSnapshot(true,"Spotify","Spotify","Noche de verano","Los Faroles","",Scout.Core.MediaPlaybackState.Paused,true,true,true,TimeSpan.FromSeconds(80),TimeSpan.FromSeconds(210));
   Scout.Appointment[] events=[new("a","Junta",now.AddMinutes(25)),new("b","Comida",now.AddHours(3)),new("c","Dentista",now.AddDays(1))];
   foreach(bool seen in new[]{false,true})
   {
    var music=new Scout.MusicWelcome();var spotify=Scout.Core.WebWidgetCatalog.FindById("spotify-web")!;music.ShowPage(spotify);
    Grow("música",seen,spotify,music,()=>music.ShowTrack(song),()=>music.ShowTrack(Scout.Core.NowPlayingSnapshot.Empty));
    var dates=new Scout.CalendarWelcome();
    void Reading()=>dates.Show(new Scout.CalendarGlance([],"Leyendo tu calendario…"),now);
    Reading();
    Grow("calendario",seen,Scout.Core.WebWidgetCatalog.FindById("google-calendar")!,dates,()=>dates.Show(new Scout.CalendarGlance(events),now),Reading);
   }
   Console.WriteLine("PASS Portadas: lo que llega después de abrir tiene su lugar, y al irse se acortan.");

   void Grow(string name,bool seen,Scout.Core.WebWidgetDescriptor page,FrameworkElement welcome,Action more,Action less)
   {
    var frame=new Scout.WebWidgetFrame{Welcome=welcome};frame.ShowPage(page,null);frame.ShowState(Scout.WebPageState.Opening);frame.ShowWelcome(true);
    var place=new Border{Width=400,VerticalAlignment=VerticalAlignment.Top,Child=frame};place.Resources.MergedDictionaries.Add(Scout.ThemePalette.Glass);
    host.Content=place;double before=place.Height=frame.HeightWithWelcome(400);
    if(seen)Layout(place,400,420);
    more();double grown=place.Height=frame.HeightWithWelcome(400);
    Layout(place,400,420);
    var last=Find<Button>(welcome).Last(b=>Shown(b));double bottom=last.TranslatePoint(new Point(0,last.ActualHeight),place).Y;
    less();double after=frame.HeightWithWelcome(400);
    if(grown<before+60||bottom>grown||after!=before)throw new Exception($"La portada de {name} se queda cortada{(seen?" con la ventana a la vista":"")}: mide {before}, luego {grown} con el último botón hasta {bottom:0}, y al final {after}.");
   }
  }
  // What Scout shows before a page of music: with a song, with one that a change would cut, and with nothing.
  void RenderMusicWelcome()
  {
   var sheet=new StackPanel{Orientation=Orientation.Horizontal,Background=new SolidColorBrush(Color.FromRgb(70,80,96))};sheet.Resources.MergedDictionaries.Add(Scout.ThemePalette.Glass);
   var playing=new Scout.Core.NowPlayingSnapshot(true,"MSEdge","Microsoft Edge","Noche de verano","Los Faroles","",Scout.Core.MediaPlaybackState.Playing,true,true,true,TimeSpan.FromSeconds(80),TimeSpan.FromSeconds(210));
   var heights=new List<double>();var chosen=new List<string>();
   foreach(var id in new[]{"spotify-web","apple-music-web","youtube-music"})
   {
    var page=Scout.Core.WebWidgetCatalog.FindById(id)!;var welcome=new Scout.MusicWelcome();welcome.ShowPage(page);welcome.Chosen+=chosen.Add;
    var frame=new Scout.WebWidgetFrame{Welcome=welcome};frame.ShowPage(page,null);frame.ShowState(Scout.WebPageState.Opening);frame.ShowWelcome(true);
    if(id!="youtube-music")welcome.ShowTrack(playing);
    if(id=="apple-music-web")welcome.PagePlays=true;
    var place=new Border{Width=400,CornerRadius=new CornerRadius(28),Margin=new Thickness(12),Background=new SolidColorBrush(Color.FromRgb(20,20,20)),VerticalAlignment=VerticalAlignment.Top,Child=frame};
    sheet.Children.Add(place);Layout(sheet,1272,420);
    heights.Add(place.Height=frame.HeightWithWelcome(400));
   }
   host.Content=sheet;Layout(sheet,1272,420);
   if(heights[0]<=heights[2]+60||heights[1]<=heights[0]||heights[1]>396)throw new Exception("La portada de música no cambia de alto con lo que enseña: "+string.Join(", ",heights));
   foreach(var welcome in Find<Scout.MusicWelcome>(sheet))
   {
    var buttons=Find<Button>(welcome).Where(b=>Shown(b)).ToArray();
    bool song=!ReferenceEquals(welcome,Find<Scout.MusicWelcome>(sheet).Last());
    if(buttons.Length!=(song?6:3)||buttons.Any(b=>b.ActualHeight<40||string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(b))))throw new Exception("A la portada le falta un botón, es chico o no tiene nombre: "+string.Join(", ",buttons.Select(b=>System.Windows.Automation.AutomationProperties.GetName(b)+" "+b.ActualHeight)));
    if(Find<TextBlock>(welcome).Any(text=>text.Text.Contains("Edge")))throw new Exception("La portada llama Edge a una página de Scout.");
    buttons.Last().RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   }
   if(chosen.Count!=3||chosen.Any(address=>!address.StartsWith("https://",StringComparison.Ordinal)))throw new Exception("Los atajos de la portada no llevan a la página.");
   // The page was left behind playing: forward, or its song, goes back to it without loading it again.
   var left=Find<Scout.WebWidgetFrame>(sheet).ElementAt(1);left.ShowWelcome(true,left:true);Layout(sheet,1272,420);
   if(!Find<Button>(left).Any(b=>Shown(b)&&b.Name=="Forward"&&b.IsEnabled))throw new Exception("De la portada no se puede volver a la página que quedó detrás.");
   // Once in the page, the arrow is there from the start: it goes back to the welcome.
   var entered=Find<Scout.WebWidgetFrame>(sheet).First();entered.ShowWelcome(false);Layout(sheet,1272,420);
   if(Find<Button>(entered).Count(b=>Shown(b)&&b.Name is "Back" or "Home"&&b.IsHitTestVisible)!=2||Find<Scout.MusicWelcome>(entered).Any(w=>w.IsVisible))throw new Exception("De la página no se puede volver a la portada.");
   entered.ShowWelcome(true);Layout(sheet,1272,420);
   var bitmap=new RenderTargetBitmap(2544,840,192,192,PixelFormats.Pbgra32);bitmap.Render(sheet);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"music-welcome.png"));encoder.Save(stream);
   Console.WriteLine("PASS Portada de música: buscar, lo que suena y tres atajos; se acorta sin canción y se puede volver a ella.");
  }
  // The window of a web page in what it says by itself, and with a page, which here is only a grey block.
  void RenderWebFrames()
  {
   var sheet=new StackPanel{Orientation=Orientation.Horizontal,Background=new SolidColorBrush(Color.FromRgb(70,80,96))};sheet.Resources.MergedDictionaries.Add(Scout.ThemePalette.Glass);
   var frames=new List<Scout.WebWidgetFrame>();
   foreach(var (state,width) in new[]{(Scout.WebPageState.Opening,320),(Scout.WebPageState.Offline,320),(Scout.WebPageState.Ready,400)})
   {
    var frame=new Scout.WebWidgetFrame();frame.ShowPage(Scout.Core.WebWidgetCatalog.Presets[frames.Count],null);frame.ShowState(state);frames.Add(frame);
    if(state==Scout.WebPageState.Ready){frame.ShowPinned(true);((Border)frame.Slot).Background=new SolidColorBrush(Color.FromRgb(96,100,108));}
    sheet.Children.Add(new Border{Width=width,Height=360,CornerRadius=new CornerRadius(28),Margin=new Thickness(12),Background=new SolidColorBrush(Color.FromRgb(20,20,20)),Child=frame});
   }
   host.Content=sheet;Layout(sheet,1112,384);
   int closed=0;
   foreach(var frame in frames)
   {
    // Without a welcome to go back to, the icon is only an icon.
    var shown=Find<Button>(frame).Where(b=>Shown(b)&&b.IsHitTestVisible).ToArray();
    if(shown.Length!=(ReferenceEquals(frame,frames[1])?4:3))throw new Exception("La ventanita web enseña "+shown.Length+" botones.");
    if(shown.Any(b=>b.ActualHeight<30||string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(b))&&b.Content is not string))throw new Exception("Un botón de la ventanita es chico o no tiene nombre.");
    if(frame.Slot.ActualWidth<290||frame.Slot.ActualHeight<280)throw new Exception("La página quedó sin espacio.");
    frame.CloseRequested+=()=>closed++;
    shown.Single(b=>b.Name=="CloseButton").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   }
   if(closed!=3)throw new Exception("La equis de la ventanita no cierra.");
   // Somewhere to go back to: the arrows show, and leave room for the name even in the smallest window.
   int back=0;var moved=frames[0];moved.BackRequested+=()=>back++;moved.ShowHistory(true,true);frames[2].ShowHistory(true,false);Layout(sheet,1112,384);
   var arrows=Find<Button>(moved).Where(b=>Shown(b)&&b.Name is "Back" or "Forward").ToArray();
   if(arrows.Length!=2||arrows.Any(b=>string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(b))))throw new Exception("La ventanita no enseña atrás y adelante.");
   arrows.Single(b=>b.Name=="Back").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   if(back!=1||Find<TextBlock>(moved).Single(text=>text.Name=="Title").ActualWidth<40)throw new Exception("Atrás no responde o el nombre de la página se quedó sin lugar.");
   // Not let in: there is a way out, and it is the main button.
   int outside=0,refused=0;var stuck=frames[1];stuck.ShowPage(Scout.Core.WebWidgetCatalog.FindById("google-calendar")!,null);stuck.ShowState(Scout.WebPageState.Refused);
   var entering=frames[2];entering.ShowSignIn(true);stuck.OutsideRequested+=()=>outside++;entering.RefusalRequested+=()=>refused++;
   Layout(sheet,1112,384);
   var click=new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent);
   Find<Button>(stuck).Single(b=>b.Name=="Outside"&&Shown(b)).RaiseEvent(click);Find<Button>(entering).Single(b=>b.Name=="Blocked"&&Shown(b)).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   if(outside!=1||refused!=1||!Find<TextBlock>(stuck).Any(text=>text.Text.StartsWith("Google ",StringComparison.Ordinal)))throw new Exception("La ventanita no ofrece salida cuando no deja entrar.");
   if(entering.Slot.ActualHeight<250)throw new Exception("La fila de entrada le quita demasiado a la página.");
   var bitmap=new RenderTargetBitmap(2224,768,192,192,PixelFormats.Pbgra32);bitmap.Render(sheet);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"web-widget.png"));encoder.Save(stream);
   Console.WriteLine("PASS Ventanita web: abriendo, sin conexión y con página, con sus botones.");
  }
  // The capsule of the timer, and one whose texts do not fit.
  void RenderNotice()
  {
   var sheet=new StackPanel{Background=new SolidColorBrush(Color.FromRgb(70,80,96))};sheet.Resources.MergedDictionaries.Add(Scout.ThemePalette.Glass);
   int acted=0,dismissed=0;
   foreach(var notice in new Scout.Notice[]{new("TimerGlyph","Se acabó el tiempo","25 minutos · estudio","5 más",Stays:true),new("TimerGlyph","Se acabó el tiempo","1 hora y 30 minutos · repaso general de todo el semestre, hace 12 min","5 más",Stays:true)})
   {
    var said=new Scout.NoticeContent();said.Show(notice);said.Acted+=()=>acted++;said.Dismissed+=()=>dismissed++;
    sheet.Children.Add(new Border{Width=Scout.NoticeContent.CapsuleWidth,Height=62,CornerRadius=new CornerRadius(31),Margin=new Thickness(16),Background=new SolidColorBrush(Color.FromRgb(20,20,20)),Child=said});
   }
   host.Content=sheet;Layout(sheet,416,188);
   foreach(var said in Find<Scout.NoticeContent>(sheet))
   {
    var button=Find<Button>(said).Single(b=>b.Name=="Action");var close=Find<Button>(said).Single(b=>b.Name=="Dismiss");
    if(close.ActualHeight<32||close.TranslatePoint(new Point(close.ActualWidth,0),said).X>Scout.NoticeContent.CapsuleWidth-10||button.TranslatePoint(new Point(button.ActualWidth,0),said).X>close.TranslatePoint(new Point(),said).X)throw new Exception("La equis del aviso no cabe.");
    if(button.ActualHeight<32||button.TranslatePoint(new Point(button.ActualWidth,0),said).X>Scout.NoticeContent.CapsuleWidth-10)throw new Exception("El botón del aviso no cabe.");
    if(Find<TextBlock>(said).Where(t=>t.Text.Length>0).Any(t=>t.ActualHeight<12))throw new Exception("El aviso perdió un texto.");
    button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   }
   if(acted!=2||dismissed!=0)throw new Exception("El botón del aviso no debe quitarlo sin hacer lo suyo.");
   foreach(var said in Find<Scout.NoticeContent>(sheet))Find<Button>(said).Single(b=>b.Name=="Dismiss").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   if(acted!=2||dismissed!=2)throw new Exception("La equis del aviso solo lo cierra.");
   var bitmap=new RenderTargetBitmap(832,376,192,192,PixelFormats.Pbgra32);bitmap.Render(sheet);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"notice.png"));encoder.Save(stream);
   Console.WriteLine("PASS Aviso: icono, dos líneas y un botón, también con textos largos.");
  }
  // The timer on the screen: where the user left it, and out of the way of the rest.
  void PlaceNotice()
  {
   var size=new Size(384,62);const double gap=12;Rect screen=new(0,0,1536,816),bar=new(418,200,700,70);
   Point At(Rect here,int row,params Rect[] open)=>Scout.NoticeSlot.Find(size,screen,here,open,row,gap);
   Rect Under(Rect here,double height)=>new(here.Left,here.Bottom+gap,here.Width,height);
   if(At(bar,0)!=new Point(734,282)||At(bar,1)!=new Point(734,356))throw new Exception("Con la barra sola, el aviso va debajo.");
   if(At(bar,0,Under(bar,500))!=new Point(734,126)||At(bar,1,Under(bar,500))!=new Point(734,52))throw new Exception("Con los resultados abiertos, el aviso va arriba de la barra.");
   var high=bar;high.Y=20;
   if(At(high,0,Under(high,500))!=new Point(734,614))throw new Exception("Sin lugar arriba, el aviso va debajo de los resultados.");
   foreach(double top in new double[]{0,20,60,73,74,200,400,600,746})
    foreach(double left in new double[]{0,418,836})
     foreach(double height in new double[]{0,64,300,500,700})
     {
      var here=new Rect(left,top,700,70);var open=height==0?[]:new[]{Under(here,height)};var at=new Rect(At(here,0,open),size);
      if(!screen.Contains(at)||Scout.BesideBar.Covers(at,here)||open.Any(island=>Scout.BesideBar.Covers(at,island)))throw new Exception($"El aviso tapa algo de Scout: {at}, barra {here}, abierto {height}.");
     }
   var small=new Rect(0,0,760,600);var filled=new Rect(30,20,700,70);var last=Scout.NoticeSlot.Find(size,small,filled,[new(30,102,700,480)],0,gap);
   if(!small.Contains(new Rect(last,size))||Scout.BesideBar.Covers(new(last,size),filled))throw new Exception($"Sin lugar en ninguna parte, el aviso tapa la barra: {last}.");
   Console.WriteLine("PASS Lugar del aviso: bajo la barra sola, y sin tapar los resultados cuando se abren.");
  }
  void PlaceTimer()
  {
   var size=new Size(186,44);const double margin=16,gap=12;Rect screen=new(0,0,1536,816);
   Point Find(double across,double height,params Rect[] taken)=>Scout.TimerPlace.Find(size,screen,across,height,margin,gap,taken).Corner;
   void Same(Point found,double x,double y,string what){if(Math.Abs(found.X-x)>0.01||Math.Abs(found.Y-y)>0.01)throw new Exception($"{what}: {found}, y no {x},{y}.");}
   const double right=1536-16-186,low=816-12-44,middle=(1536-186)/2.0,half=(816-44)/2.0;
   Same(Find(1,0.75),right,12+0.75*(low-12),"El temporizador no va donde se dejó");
   Same(Find(0,0),16,12,"La esquina de arriba");Same(Find(0,1),16,low,"La esquina de abajo");Same(Find(0.5,1),middle,low,"Abajo al centro");Same(Find(0.5,0),middle,12,"Arriba al centro");
   double at=12+0.75*(low-12);
   var page=new Rect(1100,500,420,200);var aside=Find(1,0.75,page);
   if(aside.X!=right||aside.Y!=page.Top-gap-44&&aside.Y!=page.Bottom+gap)throw new Exception($"El temporizador no se aparta por su orilla: {aside}.");
   Same(Find(1,0.75,page,new Rect(1100,page.Bottom+20,420,90)),right,page.Top-gap-44,"El temporizador se mete donde no cabe");
   Same(Find(1,0.75,new Rect(1100,0,436,816)),16,at,"Con su orilla llena, el temporizador va a la otra");
   Same(Find(1,0.75,screen),right,at,"Sin ningún lugar libre se queda en el suyo");
   var below=new Rect(700,700,300,100);Same(Find(0.5,1,below),below.Left-gap-186,low,"Abajo no se aparta por su orilla");
   var bar=new Rect(418,100,700,70);var free=new Point(middle,110);double across=(free.X-16)/(right-16),down=(free.Y-12)/(low-12);
   Same(Find(across,down),free.X,free.Y,"Dejado suelto no se queda ahí");Same(Find(across,down,bar),free.X,bar.Top-gap-44,"Suelto, no va al lugar libre más cercano");
   (double Across,double Height) Put(double x,double y,Vector thrown=default)=>Scout.TimerPlace.Keep(new(new Point(x,y),size),thrown,screen,margin,gap);
   foreach(var (x,y) in new[]{(400.0,300.0),(middle,low-60),(60.0,500.0)}){var (keptX,keptY)=Put(x,y);Same(Find(keptX,keptY),x,y,"Movido despacio no se queda donde se suelta");}
   Same(Find(Put(24,300).Across,Put(24,300).Height),16,300,"Junto a la orilla no se pega a ella");
   // Thrown from the same place to the eight, and never to where the hand was.
   foreach(var (speed,x,y,where) in new[]{(new Vector(-2400,-1600),16.0,12.0,"arriba a la izquierda"),(new Vector(0,-1500),middle,12.0,"arriba al centro"),(new Vector(2400,-1600),right,12.0,"arriba a la derecha"),(new Vector(-2400,0),16.0,half,"en medio a la izquierda"),
    (new Vector(2400,0),right,half,"en medio a la derecha"),(new Vector(-2400,1600),16.0,low,"abajo a la izquierda"),(new Vector(0,1500),middle,low,"abajo al centro"),(new Vector(2400,1600),right,low,"abajo a la derecha")})
   {var (landX,landY)=Put(middle+20,half-15,speed*Scout.TimerPlace.Reach);Same(Find(landX,landY),x,y,"Lanzado, no llega "+where);}
   var other=new Rect(1536,-200,1920,1032);var kept=Scout.TimerPlace.Keep(new(1550,300,186,44),default,other,margin,gap);
   var back=Scout.TimerPlace.Find(size,other,kept.Across,kept.Height,margin,gap,[]).Corner;Same(back,1552,300,"Soltado en otra pantalla no se queda a la misma altura");
   if(Put(1500,-900) is not(1,0))throw new Exception("Soltado fuera de la pantalla no vuelve a ella.");
   Console.WriteLine("PASS Temporizador en pantalla: se queda donde se suelta, lanzado va a las esquinas y al medio de cada orilla, y se aparta de lo que haya.");
  }
  void RenderTimerCapsule()
  {
   var now=new DateTime(2026,12,28,12,0,0,DateTimeKind.Utc);var sheet=new WrapPanel{Background=new SolidColorBrush(Color.FromRgb(70,80,96))};sheet.Resources.MergedDictionaries.Add(Scout.ThemePalette.Glass);
   foreach(var (left,total,paused,open) in new[]{(18.4,25.0,false,false),(18.4,25.0,false,true),(4.0,25.0,true,true),(0.0,25.0,false,false),(82.5,90.0,false,false),(82.5,90.0,false,true)})
   {
    var clock=now;var timer=new Scout.ScoutTimer(()=>clock);timer.Start(TimeSpan.FromMinutes(total),null);clock=now.AddMinutes(total-left);if(paused)timer.Pause();
    var capsule=new Scout.TimerCapsuleContent();capsule.Show(timer,false);capsule.Uncover(open?1:0);capsule.Width=open?capsule.Open:capsule.Closed;
    sheet.Children.Add(new Border{Width=capsule.Width,Height=44,CornerRadius=new CornerRadius(22),Margin=new Thickness(12),Background=new SolidColorBrush(Color.FromRgb(20,20,20)),Child=capsule});
   }
   host.Content=sheet;Layout(sheet,460,204);
   foreach(var capsule in Find<Scout.TimerCapsuleContent>(sheet))
   {
    var time=Find<TextBlock>(capsule).Single();double end=time.TranslatePoint(new Point(time.ActualWidth,0),capsule).X;
    if(end>capsule.Closed-10||end<capsule.Closed-22)throw new Exception($"El tiempo «{time.Text}» no cabe bien en su cápsula: termina en {end:0} de {capsule.Closed:0}.");
    if(capsule.Width==capsule.Open&&(capsule.Pause.TranslatePoint(new Point(),capsule).X<end+4||capsule.Remove.TranslatePoint(new Point(32,0),capsule).X>capsule.Open-4))throw new Exception("Los botones del temporizador no caben.");
   }
   var bitmap=new RenderTargetBitmap(920,408,192,192,PixelFormats.Pbgra32);bitmap.Render(sheet);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"timer-capsule.png"));encoder.Save(stream);
   Console.WriteLine("PASS Temporizador en pantalla: anillo, tiempo y dos botones, también con horas.");
  }
  // A list cut at both ends, and the same list resting at the top, inside a window that asks for the band.
  void RenderEdges()
  {
   ListBox Rows()
   {
    var rows=new ListBox{Height=200,Background=Brushes.Transparent,BorderThickness=new Thickness(0),ItemsSource=Enumerable.Range(1,40).Select(n=>"Presupuesto "+n+".xlsx").ToArray()};
    ScrollViewer.SetHorizontalScrollBarVisibility(rows,ScrollBarVisibility.Disabled);VirtualizingPanel.SetScrollUnit(rows,ScrollUnit.Pixel);return rows;
   }
   // First as it is without a graphics card; whether this machine has one does not matter, because each half asks for its own.
   var given=Scout.Glass.ScrollEdge.Softness;Scout.Glass.ScrollEdge.Softness=null;
   var middle=Rows();var start=Rows();var none=Rows();var fits=Rows();fits.ItemsSource=new[]{"Una","Dos"};Scout.Glass.ScrollEdge.SetSize(none,0);
   var sheet=new StackPanel{Background=new SolidColorBrush(Color.FromRgb(20,20,20))};sheet.Resources.MergedDictionaries.Add(Scout.ThemePalette.Glass);
   foreach(var rows in new[]{middle,start,none,fits})sheet.Children.Add(new Border{Margin=new Thickness(12),Child=rows});
   Scout.Glass.ScrollEdge.SetSize(sheet,24);
   host.Content=sheet;Layout(sheet,420,900);
   Find<ScrollViewer>(middle).First().ScrollToVerticalOffset(210);Layout(sheet,420,900);
   LinearGradientBrush? MaskOf(ListBox rows)
   {
    var viewer=Find<ScrollViewer>(rows).First();
    if(viewer.OpacityMask is not null)throw new Exception("La máscara tapa también la barra de desplazamiento.");
    return Find<ScrollContentPresenter>(viewer).First().OpacityMask as LinearGradientBrush;
   }
   byte At(LinearGradientBrush mask,double offset)=>mask.GradientStops.Single(stop=>Math.Abs(stop.Offset-offset)<1e-6).Color.A;
   var both=MaskOf(middle)??throw new Exception("Una lista a medio recorrido no se disuelve.");
   if(At(both,0)!=0||At(both,1)!=0)throw new Exception("La orilla no llega a cero.");
   var band=both.GradientStops.Where(stop=>stop.Offset<.5).Max(stop=>stop.Offset)*both.EndPoint.Y;
   if(Math.Abs(band-24)>.5)throw new Exception("La franja mide "+band+" y no 24.");
   var top=MaskOf(start)??throw new Exception("La lista que sigue abajo no se disuelve.");
   if(At(top,0)!=255||At(top,1)!=0)throw new Exception("Arriba del todo la primera fila debe verse completa.");
   // With the arrows the list moves once: the first drawing already leaves the row clear of the band.
   foreach(var chosen in new[]{17,18,12,11,39,0})
   {
    middle.SelectedIndex=chosen;middle.ScrollIntoView(middle.SelectedItem);middle.UpdateLayout();
    var row=(FrameworkElement)middle.ItemContainerGenerator.ContainerFromIndex(chosen);
    var content=Find<ScrollContentPresenter>(middle).First();var viewer=Find<ScrollViewer>(middle).First();
    double from=row.TransformToAncestor(content).Transform(new Point()).Y,past=content.ActualHeight-from-row.ActualHeight;
    if((from<23.5&&viewer.VerticalOffset>.5)||(past<23.5&&viewer.VerticalOffset<viewer.ScrollableHeight-.5)||from<-.5||past<-.5)
     throw new Exception($"La fila {chosen} queda a {from:0.#} de arriba y {past:0.#} de abajo después de un solo paso.");
   }
   if(MaskOf(none) is not null||MaskOf(fits) is not null)throw new Exception("Hay máscara donde no toca.");
   var bitmap=new RenderTargetBitmap(840,1800,192,192,PixelFormats.Pbgra32);bitmap.Render(sheet);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"edges.png"));encoder.Save(stream);
   Console.WriteLine("PASS Orillas: 24 de franja hasta cero, primera fila completa y barra de desplazamiento intacta.");
   // The same two lists where there is a graphics card: the band goes out of focus and the rest stays as it was, to the last pixel.
   byte[] Pixels(ListBox rows,out int wide,out int high)
   {
    wide=(int)rows.ActualWidth;high=(int)rows.ActualHeight;var drawn=new DrawingVisual();
    using(var to=drawn.RenderOpen())to.DrawRectangle(new VisualBrush(rows){Stretch=Stretch.None},null,new Rect(0,0,wide,high));
    var whole=new RenderTargetBitmap(wide,high,96,96,PixelFormats.Pbgra32);whole.Render(drawn);var bytes=new byte[wide*high*4];whole.CopyPixels(bytes,wide*4,0);return bytes;
   }
   // In the middle of its way, and at several points of a row, so that some words are always inside the band.
   int w=0,h=0;double[] places=[200,206,212,218];
   byte[][] Along()=>places.Select(place=>{Find<ScrollViewer>(middle).First().ScrollToVerticalOffset(place);Layout(sheet,420,900);return Pixels(middle,out w,out h);}).ToArray();
   var sharp=Along();
   var program=new System.Windows.Media.Effects.PixelShader();
   using(var text=File.OpenRead(Path.Combine(root,"Glass/ScrollEdge.ps")))program.SetStreamSource(text);
   program.Freeze();Scout.Glass.ScrollEdge.Softness=program;
   try
   {
    foreach(var rows in new[]{middle,start}){var viewer=Find<ScrollViewer>(rows).First();double at=viewer.VerticalOffset;viewer.ScrollToVerticalOffset(at+60);Layout(sheet,420,900);viewer.ScrollToVerticalOffset(at);Layout(sheet,420,900);}
    if(MaskOf(middle) is not null||((FrameworkElement)VisualTreeHelper.GetParent(Find<ScrollContentPresenter>(middle).First())).Effect is not Scout.Glass.ScrollSoftness)throw new Exception("La orilla no se desenfoca donde la máquina puede.");
    if(MaskOf(none) is not null||MaskOf(fits) is not null)throw new Exception("Hay orilla donde no toca.");
    var soft=Along();
    int Contrast(byte[] of,int y){int sum=0;for(int x=1;x<w;x++)sum+=Math.Abs(of[(y*w+x)*4+3]-of[(y*w+x-1)*4+3]);return sum;}
    int Off(int y){int most=0;for(int n=0;n<places.Length;n++)for(int x=0;x<w*4;x++)most=Math.Max(most,Math.Abs(soft[n][y*w*4+x]-sharp[n][y*w*4+x]));return most;}
    int Band(byte[][] of)=>of.Sum(one=>Enumerable.Range(6,14).Sum(y=>Contrast(one,y)));
    int centre=Enumerable.Range(26,h-52).Max(Off),crisp=Band(sharp),blurred=Band(soft);
    if(centre>2)throw new Exception($"Fuera de la franja la lista cambió {centre}.");
    if(crisp==0||blurred>crisp*.75)throw new Exception($"La franja no se desenfoca: {crisp} antes y {blurred} ahora.");
    if(soft.Any(one=>Enumerable.Range(0,w).Any(x=>one[x*4+3]>6||one[((h-1)*w+x)*4+3]>6)))throw new Exception("Desenfocada, la orilla no llega a cero.");
    var picture=new RenderTargetBitmap(840,1800,192,192,PixelFormats.Pbgra32);picture.Render(sheet);
    var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(picture));using var file=File.Create(Path.Combine(AppContext.BaseDirectory,"edges-soft.png"));png.Save(file);
    Console.WriteLine($"PASS Orillas desenfocadas: contraste de la franja de {crisp} a {blurred} y el centro intacto.");
   }
   finally{Scout.Glass.ScrollEdge.Softness=given;}
  }
  // The window is never shown, so IsVisible is always false here.
  static bool Shown(DependencyObject? node)
  {
   for(;node is not null;node=VisualTreeHelper.GetParent(node))if(node is UIElement{Visibility:not Visibility.Visible} and not Window)return false;
   return true;
  }
  static IEnumerable<T> Find<T>(DependencyObject parent) where T:DependencyObject
  {
   for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
   {
    var child=VisualTreeHelper.GetChild(parent,i);if(child is T match)yield return match;
    foreach(var inner in Find<T>(child))yield return inner;
   }
  }
  Color Paint(string key)=>((SolidColorBrush)app.Resources[key]).Color;
 }
 static void Layout(FrameworkElement root,double width,double height){root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ContextIdle);}
 sealed class TestRow(string title,string place,string kind,bool best)
 {
  public string Title=>title;public string Subtitle=>place;public string Kind=>kind;public string? HoverPath=>null;
  public string BestDetail=>place+" · 12 dic 2026";public string BestAction=>"Abrir";public bool IsBest=>best;public bool IsToggle=>false;public bool ToggleChecked=>false;
  public Scout.Core.Hit Hit{get;}=new(title,"C:/"+title,place,"",kind);
  public ImageSource? Icon=>null;public Geometry VectorIcon{get;}=Geometry.Parse("M6,2 L15,2 L20,7 L20,22 L6,22 Z M15,2 L15,7 L20,7");public bool FilledIcon=>false;public string? StateBadgeText=>null;
  public Visibility FallbackVisibility=>Visibility.Visible;public Visibility KindVisibility=>Visibility.Visible;public Visibility BestActionVisibility=>Visibility.Visible;
  public Visibility RunningVisibility=>Visibility.Collapsed;public Visibility StateBadgeVisibility=>Visibility.Collapsed;public Visibility ToggleVisibility=>Visibility.Collapsed;
 }
 /// <summary>Stands for the internet; without a status there is no connection.</summary>
 sealed class FakeWeb : System.Net.Http.HttpMessageHandler
 {
  internal System.Net.HttpStatusCode? Status=System.Net.HttpStatusCode.OK;internal string Answer="";
  protected override System.Threading.Tasks.Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request,System.Threading.CancellationToken cancel)
   =>Status is {} status?System.Threading.Tasks.Task.FromResult(new System.Net.Http.HttpResponseMessage(status){Content=new System.Net.Http.StringContent(Answer)}):throw new System.Net.Http.HttpRequestException("Sin conexión.");
 }
 sealed class TestToggle : CheckBox{internal void Toggle()=>OnToggle();}
}
