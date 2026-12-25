using System.Reflection;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scout.Core;

internal static partial class Program
{
    static Task RunThemeModeChecks(Scout.MainWindow window,string root)
    {
        var settings=(ScoutSettings)Get(window,"settings")!;
        string originalTheme=settings.ThemeMode,originalLanguage=settings.UILanguage;
        var palette=typeof(Scout.App).Assembly.GetType("Scout.ThemePalette")!;
        var environment=typeof(Scout.App).Assembly.GetType("Scout.ThemeEnvironment")!;
        Color Paint(string key)=>((SolidColorBrush)Application.Current.FindResource(key)).Color;
        double Luminance(Color c)=>c.R+c.G+c.B;
        try
        {
            foreach(string mode in new[]{"Claro","Oscuro"})
            {
                settings.ThemeMode=mode;Call(window,"ApplyAppearance");
                Check((Luminance(Paint("SurfaceBrush"))>600)==(mode=="Claro"),mode+" changes the production window palette");
                Check((Luminance(Paint("Ink"))<200)==(mode=="Claro"),mode+" changes foreground with the surface");
                Call(window,"OpenPreferences",PreferenceSection.Appearance);
                var content=(FrameworkElement)((Border)Get(window,"InternalPageHost")!).Child;
                content.Measure(new Size(740,560));content.Arrange(new Rect(0,0,740,560));content.UpdateLayout();
                var backdrop=new DrawingVisual();using(var drawing=backdrop.RenderOpen())drawing.DrawRectangle((Brush)Application.Current.FindResource("SurfaceBrush"),null,new Rect(0,0,740,560));
                var image=new RenderTargetBitmap(740,560,96,96,PixelFormats.Pbgra32);image.Render(backdrop);image.Render(content);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
                using(var file=File.Create(Path.Combine(root,"preferences-"+mode+".png")))encoder.Save(file);
                Call(window,"CloseInternalPage",true);
            }
            var apply=palette.GetMethod("Apply",BindingFlags.Static|BindingFlags.NonPublic)!;
            foreach(bool systemLight in new[]{false,true})
            {
                apply.Invoke(null,new[]{Application.Current.Resources,"Sistema",settings.BrandColor,Activator.CreateInstance(environment,systemLight,false)!});
                Check((Luminance(Paint("SurfaceBrush"))>600)==systemLight,"System mode follows Windows light="+systemLight);
            }
            apply.Invoke(null,new[]{Application.Current.Resources,"Claro",settings.BrandColor,Activator.CreateInstance(environment,true,true)!});
            Check(Paint("SurfaceBrush")==SystemColors.WindowColor&&Paint("Ink")==SystemColors.WindowTextColor,"High contrast uses Windows system surfaces and text");
            foreach(string language in new[]{"en-US","es-MX"})
            {
                settings.UILanguage=language;Call(window,"ApplyUiLanguage");
                Check(string.Equals(window.Language.IetfLanguageTag,language,StringComparison.OrdinalIgnoreCase),"Production language follows explicit "+language);
                Check((string)Application.Current.FindResource("Ui.Search.Placeholder")==ScoutLocalization.Get(UiStrings.SearchPlaceholder,language),"Search chrome uses the selected language "+language);
                Call(window,"OpenPreferences",PreferenceSection.Appearance);
                Check(((TextBlock)Get(window,"PageTitle")!).Text==(language=="en-US"?"Appearance":"Apariencia"),"Preferences title uses the selected language "+language);
                Call(window,"CloseInternalPage",true);
            }
            Call(window,"InitializeReleaseUpdates");
            var checker=(ScoutUpdateChecker)Get(window,"releaseChecker")!;
            Check(checker.Snapshot.State==ScoutUpdateState.SourceNotConfigured,"Isolated WPF test host suppresses automatic update network requests");
            Call(window,"ShowReleaseUpdates");
            var updateContent=(FrameworkElement)((Border)Get(window,"InternalPageHost")!).Child;
            Check(UpdateText(updateContent).Any(text=>text.Contains("todavía no está configurado")),"Production update page explains the missing public channel");
            Call(window,"CloseInternalPage",true);
            settings.Save();var reopened=ScoutSettings.Load();
            Check(reopened.UILanguage==settings.UILanguage&&reopened.ThemeMode==settings.ThemeMode,"Theme and language survive profile save and reopen");
        }
        finally{settings.ThemeMode=originalTheme;settings.UILanguage=originalLanguage;Call(window,"ApplyAppearance");Call(window,"ApplyUiLanguage");settings.Save();}
        return Task.CompletedTask;
    }
    static IEnumerable<string> UpdateText(DependencyObject root)
    {
        if(root is TextBlock text)yield return text.Text;
        if(root is FrameworkElement element)foreach(object child in LogicalTreeHelper.GetChildren(element))if(child is DependencyObject dependency)foreach(var value in UpdateText(dependency))yield return value;
    }
}
