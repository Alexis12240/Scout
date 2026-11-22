using Microsoft.Data.Sqlite;
using Scout.Core;
static class RepairAttemptChecks
{
 public static async Task Run()
 {
  string temporary=Path.Combine(Path.GetTempPath(),"Scout-Repair-"+Guid.NewGuid().ToString("N")),root=Path.Combine(temporary,"corpus");Directory.CreateDirectory(root);int checks=0;
  void Check(bool ok,string label){if(!ok)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
  try
  {
   string file=Path.Combine(root,"script-only.html"),database=Path.Combine(temporary,"index.sqlite");File.WriteAllText(file,"<html><script>const invisible=42;</script></html>");
   var index=new IndexStore(database);await index.UpdatePathsAsync([file],[root]);
   void Legacy()
   {
    using var db=new SqliteConnection("Data Source="+database);db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE files SET body='legacy preservedword',body_stamp=stamp,body_version=0 WHERE path=$p";c.Parameters.AddWithValue("$p",file);c.ExecuteNonQuery();
   }
   async Task IndexAllAsync()
   {
    await index.IndexMetadataAsync([root],null,default);
    await index.ContinueExtractionAsync(TimeSpan.FromSeconds(5),16);
   }
   Legacy();await IndexAllAsync();
   Check(index.RetainedRepairCount()==1,"empty repair is recorded against its source and extractor revision");
   Check(index.DocumentBody(file).Contains("preservedword"),"empty repair preserves prior searchable text");
   var marker=File.ReadAllText(index.IssueReportPath);Check(marker.Length==0,"no_text is not reported as a decoder failure");
   index=new IndexStore(database);await IndexAllAsync();
   Check(index.RetainedRepairCount()==1&&File.ReadAllText(index.IssueReportPath).Length==0,"reopening and sweeping do not replay the same empty repair");
   using(var db=new SqliteConnection("Data Source="+database)){db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE catalog_repair_attempt SET version=-1";c.ExecuteNonQuery();}
   using(var db=new SqliteConnection("Data Source="+index.WorkGraphPath)){db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE work_node SET retry_at=0";c.ExecuteNonQuery();}
   await IndexAllAsync();Check(index.RetainedRepairCount()==1,"extractor version change admits a fresh attempt");
   File.WriteAllText(file,"<html><p>fresh searchable content restored</p></html>");await index.UpdatePathsAsync([file],[root]);await IndexAllAsync();
   Check(index.DocumentBody(file).Contains("fresh searchable content")&&index.RetainedRepairCount()==0,"source changes resume extraction and invalidate the retained attempt");
   Console.WriteLine(checks+" repair checks passed");
  }
  finally{SqliteConnection.ClearAllPools();try{Directory.Delete(temporary,true);}catch(IOException){}}
 }
}
