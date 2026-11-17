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

        // Orphaned child rows at $new must not cause UNIQUE constraint failure on MoveVerified / RelocateVerified.
        string orphanMedia=Path.Combine(temporary,"orphan-media.sqlite");
        var orphanSidecar=new MultimodalStore(orphanMedia);
        var orphanOld=fixture.Pdf with{Path=Path.Combine(fixture.Root,"orphan-old.pdf"),RevisionEpoch=1};
        var orphanNew=orphanOld with{Path=Path.Combine(fixture.Root,"orphan-new.pdf"),RevisionEpoch=2};
        using(var mdb=new SqliteConnection("Data Source="+orphanMedia))
        {
            mdb.Open();
            using var mc=mdb.CreateCommand();
            mc.CommandText="INSERT INTO derived_source_proof(path,stamp,bytes,epoch,hash) VALUES($p,$s,$b,$e,$h)";
            mc.Parameters.AddWithValue("$p",orphanOld.Path);mc.Parameters.AddWithValue("$s",orphanOld.Stamp);mc.Parameters.AddWithValue("$b",orphanOld.Bytes);mc.Parameters.AddWithValue("$e",orphanOld.RevisionEpoch);mc.Parameters.AddWithValue("$h",new string('A',64));mc.ExecuteNonQuery();
        }
        orphanSidecar.PublishPdfPage(new(orphanOld.Path,orphanOld.Title,orphanOld.Root,orphanOld.Stamp,orphanOld.Bytes,"media","complete","fixture",orphanOld.RevisionEpoch),
            1,1,[new("vis","pdf_visual",1,null,null,vector)],()=>true,"proc",orphanSidecar.PrepareSourceProof(orphanOld,default));
        using(var mdb=new SqliteConnection("Data Source="+orphanMedia))
        {
            mdb.Open();
            using var mc=mdb.CreateCommand();
            mc.CommandText="INSERT INTO media_units(path,ordinal,payload,vector) VALUES($new,0,'{}',zeroblob(1024))";
            mc.Parameters.AddWithValue("$new",orphanNew.Path);mc.ExecuteNonQuery();
            bool moved=(bool)typeof(DerivedMediaRelocation).GetMethod("MoveVerified",BindingFlags.Static|BindingFlags.NonPublic)!
                .Invoke(null,[mdb,"media_documents",new[]{"media_units","pdf_progress","media_timeline","derived_source_proof","derived_revision"},orphanOld.Path,orphanNew,(Func<bool>)(()=>true),CancellationToken.None,false])!;
            check(moved&&orphanSidecar.IsCurrent(orphanNew,"media","proc"),"MoveVerified purges orphaned child rows at $new before moving $old");
        }
        string orphanTranscripts=Path.Combine(temporary,"orphan-transcripts.sqlite");
        var transcriptStore=new TranscriptStore(orphanTranscripts);
        var wavOld=orphanOld with{Path=Path.Combine(fixture.Root,"orphan-old.wav")};
        var wavNew=wavOld with{Path=Path.Combine(fixture.Root,"orphan-new.wav"),RevisionEpoch=2};
        using(var tdb=new SqliteConnection("Data Source="+orphanTranscripts))
        {
            tdb.Open();
            using var tc=tdb.CreateCommand();
            tc.CommandText="INSERT INTO derived_source_proof(path,stamp,bytes,epoch,hash) VALUES($p,$s,$b,$e,$h),($new,$s,$b,$e,$h)";
            tc.Parameters.AddWithValue("$p",wavOld.Path);tc.Parameters.AddWithValue("$new",wavNew.Path);tc.Parameters.AddWithValue("$s",wavOld.Stamp);tc.Parameters.AddWithValue("$b",wavOld.Bytes);tc.Parameters.AddWithValue("$e",wavOld.RevisionEpoch);tc.Parameters.AddWithValue("$h",new string('B',64));tc.ExecuteNonQuery();
        }
        var wavProof=new MultimodalStore(orphanMedia).PrepareSourceProof(wavOld,default);
        using(var mdb=new SqliteConnection("Data Source="+orphanMedia))
        {
            mdb.Open();using var mc=mdb.CreateCommand();
            mc.CommandText="INSERT INTO derived_source_proof(path,stamp,bytes,epoch,hash) VALUES($p,$s,$b,$e,$h)";
            mc.Parameters.AddWithValue("$p",wavOld.Path);mc.Parameters.AddWithValue("$s",wavOld.Stamp);mc.Parameters.AddWithValue("$b",wavOld.Bytes);mc.Parameters.AddWithValue("$e",wavOld.RevisionEpoch);mc.Parameters.AddWithValue("$h",new string('B',64));mc.ExecuteNonQuery();
            wavProof=orphanSidecar.PrepareSourceProof(wavOld,default);
        }
        transcriptStore.Put(wavOld,"speech",0,5,new("hola",[]),()=>true,wavProof);
        using(var tdb=new SqliteConnection("Data Source="+orphanTranscripts))
        {
            tdb.Open();
            bool moved=(bool)typeof(TranscriptStore).GetMethod("RelocateVerified",BindingFlags.Static|BindingFlags.NonPublic)!
                .Invoke(null,[tdb,wavOld.Path,wavNew,(Func<bool>)(()=>true),CancellationToken.None])!;
            check(moved&&transcriptStore.Contains(wavNew,"speech",0),"TranscriptStore.RelocateVerified purges orphaned proof row at $new before moving $old");
        }
        string hashDb=Path.Combine(temporary,"hash-index.sqlite");
        _ = new ResumableFileHashStore(hashDb);
        using(var hdb=new SqliteConnection("Data Source="+hashDb))
        {
            hdb.Open();using var hc=hdb.CreateCommand();
            hc.CommandText="SELECT 1 FROM sqlite_master WHERE type='index' AND name='file_hash_path'";
            check(hc.ExecuteScalar() is not null,"ResumableFileHashStore creates file_hash_path index on file_hash_checkpoint(path)");
        }
    }
}
