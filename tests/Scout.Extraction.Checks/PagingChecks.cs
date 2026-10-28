using Scout.Core;
static class PagingChecks
{
    public static async Task Run(string root,Action<bool,string> check)
    {
        string library=Path.Combine(root,"paged-library");Directory.CreateDirectory(library);
        for(int i=0;i<257;i++)await File.WriteAllTextAsync(Path.Combine(library,$"document-{i:000}.txt"),"paged fixture "+i);
        var index=new IndexStore(Path.Combine(root,"paged-index.sqlite"));var progress=new ProgressCapture();
        await index.IndexAsync([library],progress,default);
        var state=index.State();
        check(state.Names==257&&state.ContentReady==257&&state.Pending==0,"paged extraction drains more than one final batch without skipping sources");
        check(progress.Maximum<=128&&progress.SawEstimated,"content selection reports bounded pages instead of materializing the entire pending set");
        var snapshots=index.Documents().ToDictionary(d=>d.Path,d=>d.ContentVersion);
        await index.IndexAsync([library],null,default);
        check(index.State().Pending==0&&index.Documents().All(d=>snapshots[d.Path]==d.ContentVersion),"repeating a paged sweep preserves completed extraction versions");
        foreach(string file in Directory.EnumerateFiles(library).OrderBy(p=>p,StringComparer.Ordinal).Take(151).ToArray())File.Delete(file);
        await index.IndexAsync([library],null,default);
        check(index.State() is {Names:106,ContentReady:106,Pending:0},"paged stale reconciliation removes confirmed missing sources across multiple pages without skipping survivors");
    }
    sealed class ProgressCapture:IProgress<IndexProgress>
    {
        public int Maximum;public bool SawEstimated;
        public void Report(IndexProgress progress)
        {
            if(!progress.Current.StartsWith("Actualizando contenido",StringComparison.Ordinal))return;
            Maximum=Math.Max(Maximum,progress.Total);SawEstimated|=progress.Estimated;
        }
    }
}
