using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout.Core;
internal static partial class Program
{
    [DllImport("dwmapi.dll",EntryPoint="DwmGetWindowAttribute")]static extern int ReadThemeDwm(IntPtr window,int attribute,out int value,int size);
    static async Task RunThemeTransitionChecks(Scout.MainWindow window,string root)
    {
        var settings=(ScoutSettings)Get(window,"settings")!;string oldMode=settings.ThemeMode;bool oldGlass=settings.UseBackdrop;int oldTint=settings.BackdropTint;
        window.ManualInitialization=true;new WindowInteropHelper(window).EnsureHandle();
        var popup=new Scout.MaterialWindow{Width=300,Height=160,Style=(Style)Application.Current.FindResource("ScoutWindow")};
        var popupHandle=new WindowInteropHelper(popup).EnsureHandle();
        try
        {
            settings.ThemeMode="Oscuro";settings.UseBackdrop=true;settings.BackdropTint=30;Call(window,"ApplyTheme");
            var heldIcon=Scout.ThemePalette.UseTheme(new Border{Width=24,Height=24},Border.BackgroundProperty,"IconSurfaceBrush");
            var style=new Style(typeof(TextBlock));style.Setters.Add(new Setter(TextBlock.ForegroundProperty,new DynamicResourceExtension("Ink")));style.Seal();
            var retainedText=new TextBlock{Text="Ventana abierta durante el cambio",Style=style,Margin=new Thickness(12)};var popupContent=new StackPanel();popupContent.Children.Add(heldIcon);popupContent.Children.Add(retainedText);popup.Surface.Child=popupContent;
            Call(window,"OpenPreferences",PreferenceSection.Appearance);
            var page=((Border)Get(window,"InternalPageHost")!).Child;
            var selector=ThemeLogical(page).OfType<ComboBox>().First();var modes=ThemeLogical(page).OfType<Scout.Glass.LiquidSegments>().Single(row=>System.Windows.Automation.AutomationProperties.GetName(row)==Scout.UiText.Get(Scout.Core.UiStrings.SettingsTheme));
            foreach(string mode in new[]{"Claro","Oscuro","Claro"})
            {
                modes.SelectedKey=mode;
                await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Render);
                Check(settings.ThemeMode==mode&&ReferenceEquals(page,((Border)Get(window,"InternalPageHost")!).Child),"actual theme selector changes existing preferences without rebuilding page: "+mode);
                Check(((SolidColorBrush)heldIcon.Background).Color==Scout.ThemePalette.Brush("IconSurfaceBrush").Color,"existing icon background follows current theme: "+mode);
                Check(((SolidColorBrush)retainedText.Foreground).Color==Scout.ThemePalette.Brush("Ink").Color,"sealed style foreground follows current theme: "+mode);
                var mainTint=((SolidColorBrush)((Border)Get(window,"BarTint")!).Background).Color;
                var popupTint=((SolidColorBrush)popup.Surface.Background).Color;
                ReadThemeDwm(popupHandle,20,out int dark,4);ReadThemeDwm(popupHandle,38,out int material,4);
                Check(mainTint==popupTint&&mainTint.A==76&&dark==(mode=="Oscuro"?1:0)&&material==3,"main and already-open popup use matching 30% material and DWM theme: "+mode);
                selector.ApplyTemplate();var dropdown=(System.Windows.Controls.Primitives.Popup)selector.Template.FindName("PART_Popup",selector);
                var dropdownSurface=(Border)selector.Template.FindName("DropSurface",selector);
                Check(((SolidColorBrush)dropdownSurface.Background).Color==((SolidColorBrush)Scout.ThemePalette.OnGlass("MenuBrush")!).Color,"a drop-down of the preferences lives on the launcher and stays dark: "+mode);
                var surface=(FrameworkElement)Get(window,"Surface")!;surface.Measure(new Size(800,620));surface.Arrange(new Rect(0,0,800,620));surface.UpdateLayout();
                var bitmap=new RenderTargetBitmap(800,620,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var file=File.Create(Path.Combine(root,"theme-live-"+mode+".png")))encoder.Save(file);
            }
            Call(window,"CloseInternalPage",true);
            using var preview=new Scout.PreviewView(settings);
            Check(preview.Background is SolidColorBrush brush&&brush.Color.A==0,"preview chrome does not cover the shared window material with opaque theme paint");
            foreach(int tint in new[]{50,85})
            {
                settings.BackdropTint=tint;Call(window,"ApplyWindowMaterials");
                Check(((SolidColorBrush)popup.Surface.Background).Color.A==(byte)(tint*255/100),"material preference propagates to existing popup: "+tint);
            }
            settings.UseBackdrop=false;Call(window,"ApplyWindowMaterials");
            ReadThemeDwm(popupHandle,38,out int solid,4);
            Check(((SolidColorBrush)popup.Surface.Background).Color.A==255&&solid==1,"disabled glass is opaque in both actual native window and client surface");
            phases.Add(new{phase="theme-live-transition",open_page_reused=true,tints=new[]{30,50,85},native_backdrop=3,solid_fallback=1,renders=new[]{"theme-live-Claro.png","theme-live-Oscuro.png"}});
        }
        finally{Call(window,"CloseInternalPage",true);popup.Close();settings.ThemeMode=oldMode;settings.UseBackdrop=oldGlass;settings.BackdropTint=oldTint;Call(window,"ApplyTheme");settings.Save();}
    }
    static IEnumerable<DependencyObject> ThemeLogical(DependencyObject root)
    {
        yield return root;
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())foreach(var descendant in ThemeLogical(child))yield return descendant;
    }
}
