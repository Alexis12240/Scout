using Microsoft.Data.Sqlite;
using Scout.Core;
static class RepairAttemptChecks
{
 public static async Task Run()
 {
  string root=Path.Combine(Path.GetTempPath(),"Scout-Repair-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);int checks=0;
  void Check(bool ok,string label){if(!ok)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
  try
  {
   string file=Path.Combine(root,"script-only.html"),database=Path.Combine(root,"index.sqlite");File.WriteAllText(file,"<html><script>const invisible=42;</script></html>");
   var index=new IndexStore(database);await index.UpdatePathsAsync([file],[root]);
   void Legacy()
   {
    using var db=new SqliteConnection("Data Source="+database);db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE files SET body='legacy preservedword',body_stamp=stamp,body_version=0 WHERE path=$p";c.Parameters.AddWithValue("$p",file);c.ExecuteNonQuery();
   }
   Legacy();await index.IndexAsync([root],null,default);
   Check(index.RetainedRepairCount()==1,"empty repair is recorded against its source and extractor revision");
   Check(index.DocumentBody(file).Contains("preservedword"),"empty repair preserves prior searchable text");
   var marker=File.ReadAllText(index.IssueReportPath);Check(marker.Length==0,"no_text is not reported as a decoder failure");
   index=new IndexStore(database);await index.IndexAsync([root],null,default);
   Check(index.RetainedRepairCount()==1&&File.ReadAllText(index.IssueReportPath).Length==0,"reopening and sweeping do not replay the same empty repair");
   using(var db=new SqliteConnection("Data Source="+database)){db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE catalog_repair_attempt SET version=-1";c.ExecuteNonQuery();}
   await index.IndexAsync([root],null,default);Check(index.RetainedRepairCount()==1,"extractor version change admits a fresh attempt");
   File.WriteAllText(file,"<html><p>fresh searchable content restored</p></html>");await index.UpdatePathsAsync([file],[root]);await index.IndexAsync([root],null,default);
   Check(index.DocumentBody(file).Contains("fresh searchable content")&&index.RetainedRepairCount()==0,"source changes resume extraction and invalidate the retained attempt");
   Console.WriteLine(checks+" repair checks passed");
  }
  finally{try{Directory.Delete(root,true);}catch(IOException){}}
 }
}
