using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Scout;
using Scout.Core;

internal static partial class Program
{
    static async Task RunPreferencesBusyChecks(Scout.MainWindow window,string root)
    {
        window.ManualInitialization=true;
        new WindowInteropHelper(window).EnsureHandle();
        var settings=(ScoutSettings)Get(window,"settings")!;
        var flags=new[]{"indexingBusy","applyingFileChanges","semanticBusy","queryBusy","checkingSemanticProfile"};
        foreach(string flag in flags)
        {
            Set(window,flag,true);
            var page=new PreferencesWindow(settings,PreferenceSection.Semantic);
            try
            {
                page.SetEngineBusy(true);page.Changed=()=>Call(window,"ApplyPreferences",page);
                var content=(FrameworkElement)page.Content;content.Measure(new Size(760,620));content.Arrange(new Rect(0,0,760,620));content.UpdateLayout();
                var controls=PreferenceDescendants((DependencyObject)page.Content).OfType<CheckBox>().ToArray();
                var ocr=controls.Single(c=>AutomationProperties.GetName(c)=="Leer texto de imágenes");
                var audio=controls.Single(c=>AutomationProperties.GetName(c)=="Transcribir audio");
                bool desiredOcr=!settings.Media.OcrEnabled,desiredAudio=!settings.Media.AsrEnabled;
                ocr.IsChecked=desiredOcr;audio.IsChecked=desiredAudio;
                var reopened=ScoutSettings.Load();
                Check(settings.Media.OcrEnabled==desiredOcr&&settings.Media.AsrEnabled==desiredAudio&&
                    reopened.Media.OcrEnabled==desiredOcr&&reopened.Media.AsrEnabled==desiredAudio,
                    "OCR and audio persist immediately while "+flag+" ["+((TextBlock)Get(page,"saveStatus")!).Text+"; "+((TextBlock)Get(page,"saveError")!).Text+"]");
                Check(ocr.IsChecked==desiredOcr&&audio.IsChecked==desiredAudio&&((TextBlock)Get(page,"saveStatus")!).Text=="✓ Guardado · próximas tareas",
                    "busy save retains switches and explains next-task application: "+flag);
                var reopenedPage=new PreferencesWindow(reopened,PreferenceSection.Semantic);
                Check(reopenedPage.Media.OcrEnabled==desiredOcr&&reopenedPage.Media.AsrEnabled==desiredAudio,
                    "reopened preferences retain busy edits: "+flag);
                reopenedPage.Close();
            }
            finally{page.Changed=null;page.Close();Set(window,flag,false);}
        }
        // Hold the captured reader inside a real ContentReader.Read call while
        // the UI persists and installs another reader/version pair.
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string image=Path.Combine(root,"captured-reader.png");File.WriteAllBytes(image,[1]);
        ContentReader.ConfigureMedia((path,token)=>{entered.TrySetResult();release.Task.Wait(token);return new("old reader","fixture",101,ExtractionCoverage.Complete,"",[]);},_=>101);
        var captured=ContentReader.Capture();
        var extracting=Task.Run(()=>captured.Read(image,default));await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var editing=new PreferencesWindow(settings,PreferenceSection.Semantic);
        Set(window,"indexingBusy",true);
        try
        {
            editing.Media.OcrEnabled=!settings.Media.OcrEnabled;Call(window,"ApplyPreferences",editing);
            Check(captured.Version(image)==101&&ContentReader.Capture().Version(image)!=101,"active extraction retains its captured version while future work receives new settings");
        }
        finally{release.TrySetResult();Set(window,"indexingBusy",false);editing.Close();}
        Check((await extracting.WaitAsync(TimeSpan.FromSeconds(5))).BodyVersion==101,"in-flight extraction finishes with its original reader and version");

        var context=(SemanticEngineContext)Get(window,"engineContext")!;
        var configured=(SemanticEngineOptions)window.GetType().GetProperty("ConfiguredEngineOptions",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
        using(var active=context.Begin(SemanticEngineOperation.Index,configured))
        {
            Set(window,"semanticBusy",true);
            var page=new PreferencesWindow(settings,PreferenceSection.Semantic);
            try
            {
                page.NativeDevice=settings.SemanticNativeDevice=="CPU"?"Auto":"CPU";
                page.Scope=settings.SemanticScope=="Todo"?"Documentos":"Todo";
                Call(window,"ApplyPreferences",page);
                var next=(SemanticEngineOptions)window.GetType().GetProperty("ConfiguredEngineOptions",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
                Check(ScoutSettings.Load().SemanticNativeDevice==page.NativeDevice&&ScoutSettings.Load().SemanticScope==page.Scope,"engine and scope choices persist during semantic work");
                Check(active.Options==configured&&context.Resolve(next)==configured&&next.NativeDevice==page.NativeDevice,"active semantic operation keeps its engine snapshot after preferences change");
            }
            finally{page.Close();Set(window,"semanticBusy",false);}
        }
        var final=(SemanticEngineOptions)window.GetType().GetProperty("ConfiguredEngineOptions",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
        Check(context.Resolve(final)==final,"next semantic operation adopts saved engine configuration");
    }
    static IEnumerable<DependencyObject> PreferenceDescendants(DependencyObject node)
    {
        yield return node;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)foreach(var child in PreferenceDescendants(VisualTreeHelper.GetChild(node,i)))yield return child;
    }
}
