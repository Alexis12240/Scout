using Microsoft.Data.Sqlite;
using System.Text.Json;
namespace Scout.Core;

public sealed record MediaTimelineProgress(double Completed,double Duration);
public sealed partial class MultimodalStore
{
    static void InitializeContinuations(SqliteConnection db)
    {
        using var c=db.CreateCommand();c.CommandText="PRAGMA table_info(pdf_progress)";bool exists=false;using(var r=c.ExecuteReader())while(r.Read())exists|=r.GetString(1)=="processor";
        if(!exists){c.CommandText="ALTER TABLE pdf_progress ADD COLUMN processor TEXT NOT NULL DEFAULT ''";c.ExecuteNonQuery();}
        c.CommandText="CREATE TABLE IF NOT EXISTS media_timeline(path TEXT COLLATE NOCASE PRIMARY KEY,stamp INTEGER,bytes INTEGER,profile TEXT,duration REAL,completed REAL);CREATE INDEX IF NOT EXISTS media_documents_profile ON media_documents(profile)";c.ExecuteNonQuery();
        c.CommandText="PRAGMA table_info(media_timeline)";exists=false;using(var r=c.ExecuteReader())while(r.Read())exists|=r.GetString(1)=="processor";
        if(!exists){c.CommandText="ALTER TABLE media_timeline ADD COLUMN processor TEXT NOT NULL DEFAULT ''";c.ExecuteNonQuery();}
    }
    public MediaTimelineProgress TimelineProgress(IndexedDocument doc,string profile,string processor="")
    {
        using var db=Open();if(!DerivedRevision.Matches(db,doc))return new(0,0);using var c=db.CreateCommand();c.CommandText="SELECT completed,duration FROM media_timeline WHERE path=$p AND stamp=$s AND bytes=$b AND profile=$f AND processor=$processor";c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$s",doc.Stamp);c.Parameters.AddWithValue("$b",doc.Bytes);c.Parameters.AddWithValue("$f",profile);c.Parameters.AddWithValue("$processor",processor);using var r=c.ExecuteReader();return r.Read()?new(r.GetDouble(0),r.GetDouble(1)):new(0,0);
    }
    public (double Completed,double Duration,long Pending) TimelineState(string profile)
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT coalesce(sum(t.completed),0),coalesce(sum(t.duration),0),coalesce(sum(t.completed<t.duration),0) FROM media_timeline t JOIN media_documents d ON d.path=t.path AND d.stamp=t.stamp AND d.bytes=t.bytes AND d.profile=t.profile WHERE t.profile=$f";c.Parameters.AddWithValue("$f",profile);using var r=c.ExecuteReader();r.Read();return(r.GetDouble(0),r.GetDouble(1),r.GetInt64(2));
    }
    public void PublishTimeline(MediaDocumentState d,double expected,double end,double duration,IReadOnlyList<MediaVectorUnit> units,Func<bool> current,string processor="")
    {
        if(!double.IsFinite(end)||!double.IsFinite(duration)||expected<0||end<=expected||duration<end||units.Any(u=>u.StartSeconds is not double s||s<expected||s>=end||u.EndSeconds is not double e||e<s||e>end+.001))throw new InvalidDataException("Intervalo multimedia inválido.");
        if(!current())throw new IOException("Medio cambiado antes del intervalo.");using var db=Open();DerivedSourceProof.Capture(db,new(d.Path,d.Title,d.Root,d.Stamp,d.Bytes,RevisionEpoch:d.RevisionEpoch));using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;c.Parameters.AddWithValue("$p",d.Path);
        c.CommandText="SELECT stamp,bytes,profile FROM media_documents WHERE path=$p";bool same=false;using(var r=c.ExecuteReader())if(r.Read())same=r.GetInt64(0)==d.Stamp&&r.GetInt64(1)==d.Bytes&&r.GetString(2)==d.Profile;
        same&=DerivedRevision.Epoch(db,d.Path,tx)==d.RevisionEpoch;
        if(!same){c.CommandText="DELETE FROM media_units WHERE path=$p;DELETE FROM media_timeline WHERE path=$p";c.ExecuteNonQuery();}
        c.CommandText="SELECT completed FROM media_timeline WHERE path=$p AND processor=$processor";c.Parameters.AddWithValue("$processor",processor);var value=c.ExecuteScalar();double previous=value is null?0:Convert.ToDouble(value);if(Math.Abs(previous-expected)>.0001)throw new InvalidOperationException("Checkpoint temporal reemplazado.");
        // Old capped audio/video has no durable timeline. Rebuild its links from
        // exact cached/published vectors once; do not append duplicate timestamps.
        if(value is null){c.CommandText="DELETE FROM media_units WHERE path=$p";c.ExecuteNonQuery();}
        c.CommandText="SELECT coalesce(max(ordinal)+1,0) FROM media_units WHERE path=$p";int ordinal=Convert.ToInt32(c.ExecuteScalar());
        foreach(var unit in units)
        {
            var normalized=SemanticMath.Normalize(unit.Vector,256);var bytes=new byte[1024];Buffer.BlockCopy(normalized,0,bytes,0,bytes.Length);
            c.CommandText="INSERT INTO media_units VALUES($p,$n,$payload,$vector)";c.Parameters.AddWithValue("$n",ordinal++);c.Parameters.AddWithValue("$payload",JsonSerializer.Serialize(unit with{Vector=[]}));c.Parameters.AddWithValue("$vector",bytes);c.ExecuteNonQuery();c.Parameters.RemoveAt("$n");c.Parameters.RemoveAt("$payload");c.Parameters.RemoveAt("$vector");
        }
        c.CommandText="INSERT INTO media_documents VALUES($p,$title,$root,$s,$b,$f,$coverage,$detail) ON CONFLICT(path) DO UPDATE SET title=excluded.title,root=excluded.root,stamp=excluded.stamp,bytes=excluded.bytes,profile=excluded.profile,coverage=excluded.coverage,detail=excluded.detail";
        c.Parameters.AddWithValue("$title",d.Title);c.Parameters.AddWithValue("$root",d.Root);c.Parameters.AddWithValue("$s",d.Stamp);c.Parameters.AddWithValue("$b",d.Bytes);c.Parameters.AddWithValue("$f",d.Profile);c.Parameters.AddWithValue("$coverage",d.Coverage);c.Parameters.AddWithValue("$detail",d.Detail);c.ExecuteNonQuery();
        c.CommandText="INSERT INTO media_timeline(path,stamp,bytes,profile,duration,completed,processor) VALUES($p,$s,$b,$f,$duration,$end,$processor) ON CONFLICT(path) DO UPDATE SET stamp=excluded.stamp,bytes=excluded.bytes,profile=excluded.profile,duration=excluded.duration,completed=excluded.completed,processor=excluded.processor";c.Parameters.AddWithValue("$duration",duration);c.Parameters.AddWithValue("$end",end);c.ExecuteNonQuery();if(!current())throw new IOException("Medio cambiado al confirmar el intervalo.");DerivedRevision.Mark(db,tx,d.Path,d.RevisionEpoch);tx.Commit();
    }
}
