using System.Windows;
using System.Windows.Controls;
using Scout.Core;
internal static partial class Program
{
    static async Task RunStatusPanelChecks(Scout.MainWindow window)
    {
        var settings=(ScoutSettings)Get(window,"settings")!;settings.SemanticEnabled=true;settings.SemanticBackend="LlamaCpp";
        Scout.StatusView Open()
        {
            Call(window,"ShowDiagnostics");
            var host=(Decorator)Get(window,"InternalPageHost")!;
            return LanguageWalk(host.Child).OfType<Scout.StatusView>().Single();
        }
        string Text(Scout.StatusView panel,string name)=>((TextBlock)panel.FindName(name)).Text;
        Button Button(Scout.StatusView panel,string caption)=>((Panel)panel.FindName("Actions")).Children.OfType<Button>().Concat(((Panel)panel.FindName("TechnicalActions")).Children.OfType<Button>()).Concat(new[]{"FileAction","SemanticAction","MediaAction"}.Select(name=>(Button)panel.FindName(name))).First(b=>b.Content as string==caption);
        Set(window,"indexingBusy",true);var scan=Open();
        Check(Text(scan,"Phase").Contains("Comprobando archivos"),"status reports file scan as active without a semantic task");
        Check(((ProgressBar)scan.FindName("Progress")).IsIndeterminate,"file scan displays indeterminate activity");
        Check(Text(scan,"Timing").Contains("Barrido de archivos")&&Text(scan,"Timing").Contains("sin tarea iniciada"),"scan timing is separate from idle semantic timing");
        Check(((Button)scan.FindName("SemanticAction")).IsEnabled&&Text(scan,"ActionHint").Length==0,"semantic action remains available during file scanning (the running scan is already in the summary, not repeated as a hint)");
        Set(window,"fileProgressPercent",42.5);var measured=Open();
        Check(!((ProgressBar)measured.FindName("Progress")).IsIndeterminate&&((ProgressBar)measured.FindName("Progress")).Value==42.5,"known file progress is rendered as a determinate percentage");
        Set(window,"semanticBusy",true);var both=Open();
        Check(Text(both,"Phase").Contains("Comprobando archivos")&&Text(both,"Phase").Contains("Indexación semántica"),"simultaneous activities are both represented");
        Set(window,"indexingBusy",false);Set(window,"semanticBusy",false);Set(window,"applyingFileChanges",true);var changes=Open();
        Check(Text(changes,"Phase").Contains("Aplicando cambios"),"incremental file updates are represented as active");
        Set(window,"applyingFileChanges",false);var idle=Open();
        Check(Text(idle,"Phase").Contains("Sin tareas activas")&&Button(idle,"Verificar motor").IsEnabled,"idle native profile can be verified independently from indexing");
        await Task.Delay(100);Call(window,"CloseInternalPage",true);
        settings.SemanticNativeRuntimePath=System.IO.Path.Combine(Environment.CurrentDirectory,".evaluation/llama-b11671-vulkan/llama-server.exe");
        settings.SemanticNativeModelPath=System.IO.Path.Combine(Environment.CurrentDirectory,".evaluation/embeddinggemma-2-Q8_0.gguf");
        await ((Task)Call(window,"VerifySemanticProfile")!).WaitAsync(TimeSpan.FromMinutes(3));
        Check((string)Get(window,"semanticError")! == ""&&Get(window,"semanticVerifiedProfile") is string,"verify action resolves the actual llama.cpp profile");
        Check(Get(window,"semanticStore") is SemanticStore vectors&&vectors.Count()==0&&(int)Get(window,"fragmentEncoded")! == 0,"profile verification does not generate document embeddings");
        await (Task)Get(window,"semanticRelease")!;
        Check(Get(window,"semanticWorker") is null,"profile verification retires its owned model after completion");
    }
}
