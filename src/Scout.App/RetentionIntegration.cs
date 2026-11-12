using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    async Task ApplyExplicitRetention()
    {
        var paths=await store.RemoveExcludedDerivativesAsync();
        if(paths.Count==0)return;
        await Task.Run(()=>
        {
            foreach(var database in Directory.EnumerateFiles(ScoutSettings.DataDirectory,"*.sqlite")
                .Where(p=>Path.GetFileName(p) is "semantic.sqlite" or "semantic-jobs.sqlite" or "semantic-multimodal.sqlite" || p.Equals(store.PdfTextPath,StringComparison.OrdinalIgnoreCase) || Path.GetFileName(p).StartsWith("semantic-native-",StringComparison.Ordinal)))
                DerivedRetention.RemoveDocumentLinks(database,paths);
        });
        recentQueryVectors.Clear();var cached=semanticStore;
        if(cached is not null)await Task.Run(cached.ClearSearchCache);
    }
}
