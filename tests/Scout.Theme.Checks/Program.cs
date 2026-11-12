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
  var disabled=new Button{Content="Opción no disponible",IsEnabled=false,Style=(Style)app.Resources["PrimaryButton"],HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,12,0,12)};panel.Children.Add(disabled);
  var surface=new Border{Child=panel};surface.SetResourceReference(Border.BackgroundProperty,"SurfaceBrush");
  // Resource changes are broadcast to application Windows. Attach the controls
  // to a real, hidden HWND instead of testing an unattached visual tree.
  var host=new Window{Content=surface,Width=508,Height=600,WindowStyle=WindowStyle.None};new System.Windows.Interop.WindowInteropHelper(host).EnsureHandle();
  var colors=new[]{"ShellCyan","ShellViolet","Cyan","Violet","Amber","Coral"};
  foreach(var mode in new[]{"Oscuro","Claro","Oscuro"})foreach(var color in colors)
  {
   Scout.ThemePalette.Apply(app.Resources,mode,color,new(false,false));heading.Text="Controles · "+mode+" · "+color;Layout(surface);
   Color accent=Paint("Accent"),ink=Paint("AccentInk");
   if(((SolidColorBrush)retainedText.Foreground).Color!=Paint("Ink"))throw new Exception("Vista abierta conserva tinta del tema anterior.");
   if(((SolidColorBrush)retainedSurface.Background).Color!=Paint("RaisedBrush"))throw new Exception("Superficie abierta conserva tema anterior.");
   if(Scout.AccentTheme.Contrast(accent,Paint("SurfaceBrush"))<4.5)throw new Exception(mode+color+": acento ilegible sobre superficie.");
   foreach(var text in new[]{"Ink","Muted"})foreach(var background in new[]{"SurfaceBrush","RaisedBrush","SelectionBrush","HoverBrush"})if(Scout.AccentTheme.Contrast(Paint(text),Paint(background))<4.5)throw new Exception(mode+color+": contraste insuficiente en "+text+"/"+background);
   foreach(var key in new[]{"Accent","AccentHover","AccentPressed"})if(Scout.AccentTheme.Contrast(Paint(key),ink)<4.5)throw new Exception(color+": contraste insuficiente en "+key);
   if(((SolidColorBrush)primary.Background).Color!=accent||((SolidColorBrush)primary.Foreground).Color!=ink)throw new Exception(color+": botón existente no se actualiza.");
   foreach(var control in new Control[]{toggle,input,combo})if(((SolidColorBrush)control.Foreground).Color!=Paint("Ink"))throw new Exception("Control foreground stale: "+control.GetType().Name);
   var track=(Border)toggle.Template.FindName("Track",toggle);
   if(((SolidColorBrush)track.Background).Color!=accent)throw new Exception(color+": switch existente no se actualiza.");
   var disabledChrome=(Border)disabled.Template.FindName("Chrome",disabled);if(disabledChrome.Opacity!=.42)throw new Exception("Estado disabled perdido.");
   var sliderTrack=(Track)slider.Template.FindName("PART_Track",slider);if(sliderTrack.Thumb is null||sliderTrack.DecreaseRepeatButton is null||sliderTrack.IncreaseRepeatButton is null)throw new Exception("Slider perdió partes nativas.");
   slider.Value=72;Layout(surface);if(sliderTrack.Value!=72)throw new Exception("Slider no sincroniza valor.");slider.Value=35;
   var popup=(Popup)combo.Template.FindName("PART_Popup",combo);if(((SolidColorBrush)((Border)popup.Child).Background).Color!=Paint("RaisedBrush"))throw new Exception("Popup existente conserva superficie del tema anterior.");if(popup is null||combo.SelectedItem as string!="Inter")throw new Exception("ComboBox perdió selección o popup.");
   toggle.Toggle();Layout(surface);if(toggle.IsChecked!=false||((FrameworkElement)toggle.Template.FindName("Thumb",toggle)).HorizontalAlignment!=HorizontalAlignment.Left)throw new Exception("Switch no apaga.");toggle.Toggle();Layout(surface);
   input.IsInactiveSelectionHighlightEnabled=true;input.SelectAll();Layout(surface);
   if(((SolidColorBrush)input.SelectionTextBrush).Color!=Paint("Ink")||input.SelectionOpacity>.5)throw new Exception(color+": selección puede tapar el texto.");
   var selectedSurface=new RenderTargetBitmap(508,600,96,96,PixelFormats.Pbgra32);selectedSurface.Render(surface);
   var inputOrigin=input.TransformToAncestor(surface).Transform(new Point());
   var selected=new CroppedBitmap(selectedSurface,new Int32Rect((int)Math.Ceiling(inputOrigin.X),(int)Math.Ceiling(inputOrigin.Y),(int)Math.Floor(input.ActualWidth),(int)Math.Floor(input.ActualHeight)));
   var pixels=new byte[selected.PixelWidth*selected.PixelHeight*4];selected.CopyPixels(pixels,selected.PixelWidth*4,0);int glyphPixels=0;
   for(int p=0;p<pixels.Length;p+=4)if((mode=="Oscuro"?pixels[p]>180&&pixels[p+1]>180&&pixels[p+2]>180:pixels[p]<110&&pixels[p+1]<110&&pixels[p+2]<110)&&pixels[p+3]>200)glyphPixels++;
   var selectedEncoder=new PngBitmapEncoder();selectedEncoder.Frames.Add(BitmapFrame.Create(selected));using(var selectedFile=File.Create(Path.Combine(AppContext.BaseDirectory,"selection-"+mode+"-"+color+".png")))selectedEncoder.Save(selectedFile);
   if(glyphPixels<50)throw new Exception(color+": texto seleccionado no legible en render ("+glyphPixels+" píxeles claros).");
   input.Select(input.Text.Length,0);input.IsInactiveSelectionHighlightEnabled=false;
   var bitmap=new RenderTargetBitmap(508,600,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
   foreach(var control in new FrameworkElement[]{retainedText,toggle,combo,input})
   {
    var origin=control.TransformToAncestor(surface).Transform(new Point());
    var clip=new CroppedBitmap(bitmap,new Int32Rect((int)Math.Ceiling(origin.X),(int)Math.Ceiling(origin.Y),(int)Math.Min(200,Math.Floor(control.ActualWidth)),(int)Math.Floor(control.ActualHeight)));
    var textPixels=new byte[clip.PixelWidth*clip.PixelHeight*4];clip.CopyPixels(textPixels,clip.PixelWidth*4,0);var currentInk=Paint("Ink");int visibleInk=0;
    for(int p=0;p<textPixels.Length;p+=4)if(Math.Abs(textPixels[p]-currentInk.B)<35&&Math.Abs(textPixels[p+1]-currentInk.G)<35&&Math.Abs(textPixels[p+2]-currentInk.R)<35&&textPixels[p+3]>200)visibleInk++;
    if(visibleInk<15)throw new Exception(mode+": render con tinta obsoleta en "+control.GetType().Name+" ("+visibleInk+")");
   }
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"theme-"+mode+"-"+color+".png"));encoder.Save(stream);
   Console.WriteLine($"PASS {mode} {color}: recursos dinámicos en controles existentes, contraste >=4.5 en normal/hover/pressed, switch, slider, selección y disabled.");
  }
  if(((SolidColorBrush)primary.Background).Color!=Paint("Accent"))throw new Exception("Se perdió actualización dinámica.");
  host.Close();app.Shutdown();
  Color Paint(string key)=>((SolidColorBrush)app.Resources[key]).Color;
 }
 static void Layout(FrameworkElement root){root.Measure(new Size(508,600));root.Arrange(new Rect(0,0,508,600));root.UpdateLayout();System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ContextIdle);}
 sealed class TestToggle : CheckBox{internal void Toggle()=>OnToggle();}
}
