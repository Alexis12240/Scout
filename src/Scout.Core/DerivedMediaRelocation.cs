using Microsoft.Data.Sqlite;
namespace Scout.Core;

public static class DerivedMediaRelocation
{
    public static int Relocate(IndexStore index,string mediaDatabase,IReadOnlyList<IndexedDocument> candidates,CancellationToken token=default)
        =>RelocateBounded(index,mediaDatabase,candidates,token,false);
    internal static int RelocateBounded(IndexStore index,string mediaDatabase,IReadOnlyList<IndexedDocument> candidates,CancellationToken token,bool completedOnly)
    {
        if(candidates.Count>128)throw new ArgumentOutOfRangeException(nameof(candidates));
        var live=candidates.ToDictionary(d=>d.Path,StringComparer.OrdinalIgnoreCase);int relocated=0;
        foreach(var move in index.MediaMovesForCandidates(candidates,token))
        {
            token.ThrowIfCancellationRequested();if(index.CatalogPathExists(move.OldPath)||!live.TryGetValue(move.NewPath,out var doc))continue;
            bool Current()=>index.IsMoveCurrent(move,doc,media:true);if(!Current())continue;
            if(Move(index.PdfTextPath,"pdf_sources",["pdf_pages","pdf_page_ocr","derived_source_proof","derived_revision"],move.OldPath,doc,Current,token,completedOnly:completedOnly)){relocated++;index.NotifyMediaRelocation();}
            bool speechMoved=TranscriptStore.Relocate(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(mediaDatabase))!,"transcripts.sqlite"),move.OldPath,doc,Current,token,completedOnly);
            if(speechMoved){relocated++;index.NotifyMediaRelocation();}
            if(Move(mediaDatabase,"media_documents",["media_units","pdf_progress","media_timeline","derived_source_proof","derived_revision"],move.OldPath,doc,Current,token,!speechMoved,completedOnly)){relocated++;index.NotifyMediaRelocation();}
        }
        return relocated;
    }
    public static int Relocate(IndexStore index,string mediaDatabase,CancellationToken token=default)
    {
        var moves=index.SemanticMoves(token);
        if(moves.Count==0)
        {
            return 0;
        }
        int relocated=0;
        string transcripts=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(mediaDatabase))!,"transcripts.sqlite");
        // Resolve live catalog metadata in bounded 128-path pages instead of
        // loading every media row from files on every relocation check.
        var candidates=moves
            .GroupBy(m=>m.NewPath,StringComparer.OrdinalIgnoreCase)
            .Where(g=>g.Count()==1)
            .Select(g=>g.Single())
            .Where(m=>MediaFormats.IsImage(m.NewPath)||MediaFormats.IsAudioVideo(m.NewPath)||Path.GetExtension(m.NewPath).Equals(".pdf",StringComparison.OrdinalIgnoreCase))
            .ToArray();
        foreach(var page in candidates.Chunk(128))
        {
            token.ThrowIfCancellationRequested();
            var paths=page.Select(m=>m.NewPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var live=index.CatalogMetadataForPaths(paths,textOnly:false,token).ToDictionary(d=>d.Path,StringComparer.OrdinalIgnoreCase);
            foreach(var move in page)
            {
                token.ThrowIfCancellationRequested();
                if(index.CatalogPathExists(move.OldPath)||!live.TryGetValue(move.NewPath,out var doc))
                {
                    continue;
                }
                bool Current()=>index.IsMoveCurrent(move,doc,media:true);
                if(!Current())
                {
                    continue;
                }
                if(Move(index.PdfTextPath,"pdf_sources",["pdf_pages","pdf_page_ocr","derived_source_proof","derived_revision"],move.OldPath,doc,Current,token)){relocated++;index.NotifyMediaRelocation();}
                bool speechMoved=TranscriptStore.Relocate(transcripts,move.OldPath,doc,Current,token);
                if(speechMoved){relocated++;index.NotifyMediaRelocation();}
                if(Move(mediaDatabase,"media_documents",["media_units","pdf_progress","media_timeline","derived_source_proof","derived_revision"],move.OldPath,doc,Current,token,!speechMoved)){relocated++;index.NotifyMediaRelocation();}
            }
        }
        return relocated;
    }
    static bool Move(string database,string parent,string[] children,string old,IndexedDocument doc,Func<bool> current,CancellationToken token,bool resetSpeech=false,bool completedOnly=false)
    {
        if(!File.Exists(database))return false;
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Pooling=false,DefaultTimeout=10}.ToString());db.Open();
        DerivedSourceProof.Initialize(db);
        // Cheap preconditions before the full-content proof: a move that cannot
        // commit (no source row, or destination already populated) must not
        // re-read and hash the original on every continuation sweep.
        // MoveVerified re-checks both inside its transaction.
        if(!MovePossible(db,parent,old,doc))return false;
        if(!DerivedSourceProof.Matches(db,old,doc,token,completedOnly))return false;
        return MoveVerified(db,parent,children,old,doc,current,token,resetSpeech);
    }
    static bool MovePossible(SqliteConnection db,string parent,string old,IndexedDocument doc)
    {
        using var c=db.CreateCommand();
        c.CommandText="SELECT 1 FROM sqlite_master WHERE type='table' AND name=$parent";c.Parameters.AddWithValue("$parent",parent);
        if(c.ExecuteScalar() is null)return false;
        c.CommandText=$"SELECT 1 FROM {parent} WHERE path=$old AND stamp=$stamp AND bytes=$bytes AND NOT EXISTS(SELECT 1 FROM {parent} WHERE path=$new)";
        c.Parameters.AddWithValue("$old",old);c.Parameters.AddWithValue("$new",doc.Path);c.Parameters.AddWithValue("$stamp",doc.Stamp);c.Parameters.AddWithValue("$bytes",doc.Bytes);
        return c.ExecuteScalar() is not null;
    }
    // Persistence-only boundary. The caller above has checked full-content proof;
    // no hashing occurs under the write transaction. Tests use synthetic evidence.
    static bool MoveVerified(SqliteConnection db,string parent,string[] children,string old,IndexedDocument doc,Func<bool> current,CancellationToken token,bool resetSpeech)
    {
        if(parent=="media_documents")MultimodalStore.InitializePdfOcrPending(db);
        using var tx=db.BeginTransaction();
        using var c=db.CreateCommand();c.Transaction=tx;c.Parameters.AddWithValue("$old",old);c.Parameters.AddWithValue("$new",doc.Path);c.Parameters.AddWithValue("$stamp",doc.Stamp);c.Parameters.AddWithValue("$bytes",doc.Bytes);
        c.CommandText=$"SELECT title FROM {parent} WHERE path=$old AND stamp=$stamp AND bytes=$bytes AND NOT EXISTS(SELECT 1 FROM {parent} WHERE path=$new)";if(c.ExecuteScalar() is not string previousTitle)return false;
        if(!current())return false;
        foreach(string table in children.Concat(parent=="media_documents"?["pdf_ocr_pending"]:Array.Empty<string>()).Distinct())
        {
            token.ThrowIfCancellationRequested();c.CommandText="SELECT 1 FROM sqlite_master WHERE type='table' AND name=$table";c.Parameters.AddWithValue("$table",table);bool exists=c.ExecuteScalar() is not null;c.Parameters.RemoveAt("$table");if(!exists)continue;
            // Parent absence at $new is already verified above; purge any orphaned
            // child rows at $new before moving $old so UNIQUE constraints never trip.
            c.CommandText=$"DELETE FROM {table} WHERE path=$new; UPDATE {table} SET path=$new WHERE path=$old";c.ExecuteNonQuery();
        }
        if(parent=="media_documents"&&Path.GetExtension(doc.Path).Equals(".pdf",StringComparison.OrdinalIgnoreCase)
            &&!string.Equals(previousTitle,doc.Title,StringComparison.Ordinal))
        {
            // Text inputs include the title. Keep raw visual units/cache, but no
            // old-title text link may remain searchable while pages are rebuilt.
            c.CommandText="""
                DELETE FROM media_units WHERE path=$new AND json_extract(payload,'$.Channel') IN ('pdf_text','pdf_ocr');
                UPDATE pdf_progress SET completed=0 WHERE path=$new;
                """;c.ExecuteNonQuery();
            c.CommandText="UPDATE media_documents SET coverage='partial',detail='Título cambiado; texto semántico PDF pendiente' WHERE path=$old";c.ExecuteNonQuery();
        }
        if(parent=="media_documents"&&resetSpeech&&MediaFormats.IsAudioVideo(doc.Path))
        {
            c.CommandText="SELECT 1 FROM sqlite_master WHERE type='table' AND name='media_timeline'";
            if(c.ExecuteScalar() is not null)
            {
                c.CommandText="SELECT processor FROM media_timeline WHERE path=$new";
                if(c.ExecuteScalar() is string processor&&!processor.EndsWith("|asr-off",StringComparison.Ordinal))
                {
                    c.CommandText="UPDATE media_timeline SET completed=0 WHERE path=$new;UPDATE media_documents SET coverage='partial',detail='Transcripción pendiente de verificar en la nueva ubicación' WHERE path=$old";c.ExecuteNonQuery();
                }
            }
        }
        c.CommandText="UPDATE derived_revision SET epoch=$epoch WHERE path=$new;UPDATE derived_source_proof SET epoch=$epoch WHERE path=$new";c.Parameters.AddWithValue("$epoch",doc.RevisionEpoch);c.ExecuteNonQuery();
        if(parent=="media_documents"){c.CommandText="UPDATE pdf_ocr_pending SET epoch=$epoch WHERE path=$new";c.ExecuteNonQuery();}
        c.CommandText=$"UPDATE {parent} SET path=$new,title=$title,root=$root WHERE path=$old";c.Parameters.AddWithValue("$title",doc.Title);c.Parameters.AddWithValue("$root",doc.Root);c.ExecuteNonQuery();
        token.ThrowIfCancellationRequested();if(!current())return false;tx.Commit();return true;
    }
}
