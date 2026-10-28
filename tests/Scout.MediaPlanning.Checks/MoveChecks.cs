using Scout.Core;
using Microsoft.Data.Sqlite;
using System.Reflection;
using System.Collections;

static class MoveChecks
{
    public static async Task Run(string temporary,Action<bool,string> check)
    {
        using var fixture=await Fixture.Create(temporary,"moves",2);
        string old=Path.Combine(fixture.Root,"old.pdf"),alternate=Path.Combine(fixture.Root,"alias.pdf"),competing=Path.Combine(fixture.Root,"other-old.pdf");
        using var db=new SqliteConnection("Data Source="+fixture.Database);db.Open();
        void Sql(string sql,string path)
        {using var c=db.CreateCommand();c.CommandText=sql;c.Parameters.AddWithValue("$path",path);c.Parameters.AddWithValue("$new",fixture.Pdf.Path);c.ExecuteNonQuery();}
        // Synthetic catalog relationships test SQL ambiguity only. No native file
        // identity is forged into a proof; publication still requires the real hash.
        Sql("UPDATE catalog_instance SET provider='win32_file_id' WHERE id=(SELECT file_id FROM catalog_location WHERE path=$new)",old);
        const string Missing="INSERT INTO catalog_location SELECT $path,root,file_id,revision_id,'missing',observed_at FROM catalog_location WHERE path=$new";
        Sql(Missing,old);
        int Count()
        {
            var method=typeof(IndexStore).GetMethod("MediaMovesForCandidates",BindingFlags.Instance|BindingFlags.NonPublic)!;
            return ((IEnumerable)method.Invoke(fixture.Store,new object[]{new[]{fixture.Pdf},CancellationToken.None})!).Cast<object>().Count();
        }
        check(Count()==1,"bounded relocation finds an unambiguous candidate without loading the full media catalog");
        Sql("INSERT INTO catalog_location SELECT $path,root,file_id,revision_id,'available',observed_at FROM catalog_location WHERE path=$new",alternate);
        check(Count()==0,"hard-link alternative outside the candidate page still blocks ambiguous relocation");
        Sql("DELETE FROM catalog_location WHERE path=$path",alternate);Sql(Missing,competing);
        check(Count()==0,"competing missing histories outside the candidate page also block relocation");
        Sql("DELETE FROM catalog_location WHERE path=$path",competing);
        var oldDoc=fixture.Pdf with{Path=old};var vector=new float[256];vector[0]=1;
        fixture.Sidecar.PublishPdfPage(new(old,oldDoc.Title,oldDoc.Root,oldDoc.Stamp,oldDoc.Bytes,"fixture","complete","synthetic"),1,1,[new("visual","pdf_visual",1,null,null,vector)],()=>true);
        check(DerivedMediaRelocation.Relocate(fixture.Store,fixture.MediaPath,[fixture.Pdf])==0&&fixture.Sidecar.IsCurrent(oldDoc,"fixture")&&!fixture.Sidecar.IsCurrent(fixture.Pdf,"fixture"),"candidate relocation cannot move stored pages without a source-bound full-content proof");
        bool bounded=false;try{DerivedMediaRelocation.Relocate(fixture.Store,fixture.MediaPath,Enumerable.Repeat(fixture.Pdf,129).ToArray());}catch(ArgumentOutOfRangeException){bounded=true;}
        check(bounded,"relocation refuses an unbounded candidate message before mutating any store");
    }
}
