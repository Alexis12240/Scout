using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>A file confirmed by the change journal is read before the
/// path-ordered extraction backlog, and each maintenance turn reads a bounded
/// batch instead of a single file.</summary>
static class ExtractionPriorityChecks
{
    public static async Task Run()
    {
        var fixture=Path.Combine(Path.GetTempPath(),"ScoutExtractionPriority-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(fixture);
        int checks=0;void Check(bool ok,string label){if(!ok)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
        try
        {
            var root=Path.Combine(fixture,"Documents");Directory.CreateDirectory(root);
            for(int i=0;i<40;i++)File.WriteAllText(Path.Combine(root,$"a{i:000}.txt"),$"backlog_body_{i:000}");
            var store=new IndexStore(Path.Combine(fixture,"index.sqlite"));store.ConfigureAccess([root]);
            await store.IndexMetadataAsync([root],null,default);
            Check(store.State().Pending==40,"backlog fixture starts with every body pending");

            // Alphabetically last: the old one-file-per-tick path order would reach it last.
            var arrival=Path.Combine(root,"zz-download.txt");File.WriteAllText(arrival,"fresh_arrival_text");
            var receipts=await store.UpdateVerifiedPathsAsync([arrival],[root]);
            Check(receipts.Single() is {Confirmed:true,Changed:true}&&store.HasPriorityExtraction(),"a confirmed new file is queued ahead of the backlog");
            int attempted=await store.ContinueExtractionAsync(TimeSpan.Zero,1);
            Check(attempted==1&&store.Search("fresh_arrival_text").Single().Path==arrival,"the first extraction turn reads the new file, not the alphabetical backlog");
            Check(!store.HasPriorityExtraction()&&store.State().Pending==40,"the priority entry is consumed and the backlog is untouched");

            attempted=await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),8);
            Check(attempted==8&&store.State().Pending==32,"one turn reads a bounded batch rather than a single file");

            File.WriteAllText(Path.Combine(root,"a005.txt"),"edited_body_text");
            await store.UpdateVerifiedPathsAsync([Path.Combine(root,"a005.txt")],[root]);
            await store.ContinueExtractionAsync(TimeSpan.Zero,1);
            Check(store.Search("edited_body_text").Count==1,"an edited file is re-read first as well");

            for(int turn=0;turn<20&&await store.ContinueExtractionAsync();turn++){}
            Check(store.State().Pending==0&&!await store.ContinueExtractionAsync(),"default turns drain the backlog and then report idle");
            Console.WriteLine($"{checks} extraction priority checks passed.");
        }
        finally{SqliteConnection.ClearAllPools();try{Directory.Delete(fixture,true);}catch(IOException){}}
    }
}
