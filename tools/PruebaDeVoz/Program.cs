using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Windows;
using Scout.Core;

namespace Scout.VoiceTrial;

internal static class Program
{
    [STAThread]
    static int Main(string[] arguments)
    {
        string data = Path.Combine(AppContext.BaseDirectory, "datos");
        // Its own profile: nothing is written in the one of Scout.
        ScoutSettings.ConfigureDataDirectory(Path.Combine(data, "perfil"));
        var store = new ModelStore(ScoutSettings.ModelsDirectory);
        // For the cloud: «--frases lista.tsv» writes them, «--probar carpeta resultado.txt» hears the recordings of a folder, without a window.
        if (arguments is ["--frases", var list])
        {
            File.WriteAllLines(list, Phrases.All.Select(one => one.Id + "\t" + one.Group + "\t" + one.Say), new UTF8Encoding(false));
            return 0;
        }

        if (arguments is ["--probar", var folder, var result])
        {
            // The engines change the current folder, so it is resolved before.
            result = Path.GetFullPath(result);
            try
            {
                using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                foreach (var model in new[] { ModelCatalog.SpanishDictation, ModelCatalog.CarefulHearing })
                    if (!store.Installed(model)) store.DownloadAsync(model, client, null, default).GetAwaiter().GetResult();
                string report = Trial.RunAsync(new Recordings(Path.GetFullPath(folder)), store, (text, _) => { try { File.WriteAllText(result + ".paso", text); } catch (IOException) { } }, default).GetAwaiter().GetResult();
                File.WriteAllText(result, report);
                return report.Contains("NO SE PUDO PROBAR", StringComparison.Ordinal) ? 1 : 0;
            }
            catch (Exception error)
            {
                File.WriteAllText(result, error.ToString());
                return 1;
            }
        }

        var application = new Application();
        application.DispatcherUnhandledException += (_, e) => { e.Handled = true; MessageBox.Show(e.Exception.Message, "Prueba de voz de Scout"); };
        return application.Run(new TrialWindow(store, new Recordings(Path.Combine(data, "grabaciones"))));
    }
}
