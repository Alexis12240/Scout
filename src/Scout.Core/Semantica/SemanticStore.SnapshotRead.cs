using Microsoft.Data.Sqlite;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
namespace Scout.Core;

public sealed partial class SemanticStore
{
    const int SnapshotReaders=4,PiecesPerReader=8,PiecewiseReadDocuments=1024;
    long piecewiseSnapshotReads;
    /// <summary>How many times an index entered memory through several readers at once.</summary>
    internal long PiecewiseSnapshotReads=>Interlocked.Read(ref piecewiseSnapshotReads);

    /// <summary>The documents of one profile inside a read that already began, by the range of their rows.</summary>
    readonly record struct SnapshotSource(SqliteConnection Connection,SqliteTransaction Transaction,string Identity,long Revision,bool IsPreRevision,string Profile,int Dimension,long Documents,long FirstRow,long LastRow);

    // The plus sign keeps the walk on the rows of the documents, the order in which their chunks were written.
    const string SnapshotChunks=" FROM semantic_documents d CROSS JOIN semantic_chunks c ON c.path COLLATE NOCASE=d.path WHERE +d.profile=$profile AND d.rowid BETWEEN $from AND $to";

    /// <summary>Chunks of the profile, counted in the indexes alone.</summary>
    long CountSnapshotChunks(SnapshotSource source,CancellationToken token)
    {
        long total=0;
        void Count(SqliteConnection connection,SqliteTransaction view,long from,long to)
        {
            using var command=SnapshotCommand(connection,view,source,from,to,"SELECT count(*)"+SnapshotChunks);
            using var cancel=token.Register(command.Cancel);
            Interlocked.Add(ref total,Convert.ToInt64(command.ExecuteScalar()));
        }
        if(!InPieces(source,Count,token)){total=0;Count(source.Connection,source.Transaction,source.FirstRow,source.LastRow);}
        return total;
    }

    /// <summary>Copies the vectors of the profile into <paramref name="blocks"/> and returns how many there were. The order
    /// of the rows never decides a result. <paramref name="rows"/> are those of the documents, ascending.</summary>
    int ReadSnapshotVectors(SnapshotSource source,long[] rows,VectorBlock[] blocks,long count,CancellationToken token)
    {
        int next=0,dimension=source.Dimension;
        void Read(SqliteConnection connection,SqliteTransaction view,long from,long to)
        {
            using var command=SnapshotCommand(connection,view,source,from,to,"SELECT d.rowid,c.ordinal,c.vector"+SnapshotChunks+" AND length(c.vector)=$bytes");
            command.Parameters.AddWithValue("$bytes",checked(dimension*sizeof(float)));
            using var cancel=token.Register(command.Cancel);using var reader=command.ExecuteReader();
            long current=0;int document=-1;
            while(reader.Read())
            {
                token.ThrowIfCancellationRequested();long row=reader.GetInt64(0);
                if(document<0||row!=current){document=Array.BinarySearch(rows,row);current=row;}
                int slot=Interlocked.Increment(ref next)-1;
                if(slot>=count)throw new InvalidOperationException("El snapshot semántico excede su reserva.");
                var block=blocks[slot/BlockRows];slot%=BlockRows;
                // Straight from SQLite's page: an array per row was as much memory again as the whole index.
                SQLitePCL.raw.sqlite3_column_blob(reader.Handle!,2).CopyTo(MemoryMarshal.AsBytes(block.Vectors.AsSpan(slot*dimension,dimension)));
                block.Documents[slot]=document;block.Ordinals[slot]=reader.GetInt32(1);
            }
        }
        if(InPieces(source,Read,token)){Interlocked.Increment(ref piecewiseSnapshotReads);return next;}
        next=0;Read(source.Connection,source.Transaction,source.FirstRow,source.LastRow);return next;
    }

    static readonly TimeSpan QuantizedRestAfterFailure=TimeSpan.FromMinutes(10);
    readonly CancellationTokenSource lifetime=new();
    Task? quantizedBuild;
    long quantizedRestUntil;

    bool NeedsQuantizedBuild(SnapshotProbe probe)
        =>!readOnly&&probe is{Ready:null,IsPreRevision:false,DocumentCount:>0 and <=int.MaxValue,VectorCount:>0 and <=int.MaxValue}&&Environment.TickCount64>=quantizedRestUntil;

    /// <summary>Writes the reduced copy apart from who asked for it: every new letter cancels a search, and an index of a
    /// gigabyte was read from its beginning each time without ever being finished. The caller holds the search gate.</summary>
    Task? StartQuantizedBuild(string profile,int dimension)
    {
        if(quantizedBuild is {IsCompleted:false} running)return running;
        if(Volatile.Read(ref disposed)!=0)return null;
        var token=lifetime.Token;
        return quantizedBuild=Task.Run(()=>
        {
            bool done=false;
            try{done=BuildQuantized(profile,dimension,token);}
            catch(Exception error) when(error is OperationCanceledException or SqliteException or InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException){}
            if(done)Interlocked.Increment(ref quantizedBuilds);
            else quantizedRestUntil=Environment.TickCount64+(long)QuantizedRestAfterFailure.TotalMilliseconds;
        });
    }

    /// <summary>After many documents were read: an index too large to stay in memory gets its reduced copy now, and not when
    /// somebody is waiting for a search. Nothing is done when the copy still serves or the index fits.</summary>
    public bool PrepareLargeIndex(string profile,int dimension,CancellationToken token=default)
    {
        if(Volatile.Read(ref disposed)!=0||readOnly||searchCacheBudget==0||string.IsNullOrWhiteSpace(profile)||dimension<=0||!searchGate.Wait(0))return false;
        try
        {
            if(Volatile.Read(ref disposed)!=0)return false;
            using var db=Open();using var transaction=db.BeginTransaction(deferred:true);using var command=db.CreateCommand();command.Transaction=transaction;
            string identity;long revision;
            command.CommandText="SELECT identity,revision FROM semantic_search_revision WHERE singleton=1";
            using(var row=command.ExecuteReader()){if(!row.Read())return false;identity=row.GetString(0);revision=row.GetInt64(1);}
            if(FindQuantizedHeader(db,transaction,identity,revision,profile,dimension,token,out _) is not null)return false;
            command.CommandText="SELECT count(*),coalesce(min(rowid),0),coalesce(max(rowid),0) FROM semantic_documents WHERE profile=$profile";
            command.Parameters.AddWithValue("$profile",profile);SnapshotSource source;
            using(var row=command.ExecuteReader()){row.Read();source=new(db,transaction,identity,revision,false,profile,dimension,row.GetInt64(0),row.GetInt64(1),row.GetInt64(2));}
            long vectors=CountSnapshotChunks(source,token);
            return vectors*(dimension*4L+8)>searchCacheBudget&&NeedsQuantizedBuild(new(identity,revision,false,source.Documents,vectors))&&StartQuantizedBuild(profile,dimension) is not null;
        }
        catch(OperationCanceledException){return false;}
        catch(SqliteException){return false;}
        finally{searchGate.Release();}
    }

    bool BuildQuantized(string profile,int dimension,CancellationToken token)
    {
        using var db=Open();using var transaction=db.BeginTransaction(deferred:true);
        using var command=db.CreateCommand();command.Transaction=transaction;using var cancel=token.Register(command.Cancel);
        string identity;long revision;
        command.CommandText="SELECT identity,revision FROM semantic_search_revision WHERE singleton=1";
        using(var row=command.ExecuteReader()){if(!row.Read())return false;identity=row.GetString(0);revision=row.GetInt64(1);}
        command.CommandText="SELECT rowid,path,root FROM semantic_documents WHERE profile=$profile";
        command.Parameters.AddWithValue("$profile",profile);
        var found=new List<(long Row,SemanticQuantizedCache.DocumentMeta Document)>();
        using(var reader=command.ExecuteReader())while(reader.Read()){token.ThrowIfCancellationRequested();found.Add((reader.GetInt64(0),new(reader.GetString(1),reader.GetString(2))));}
        if(found.Count==0)return false;
        found.Sort((a,b)=>a.Row.CompareTo(b.Row));
        var rows=found.Select(one=>one.Row).ToArray();
        var source=new SnapshotSource(db,transaction,identity,revision,false,profile,dimension,rows.Length,rows[0],rows[^1]);
        long most=CountSnapshotChunks(source,token);
        if(most is <=0 or >int.MaxValue)return false;
        return SemanticQuantizedCache.TryBuild(SemanticQuantizedCache.GetCachePath(database),identity,revision,profile,dimension,
            found.Select(one=>one.Document).ToArray(),(int)most,writer=>ReadQuantizedVectors(source,rows,writer,token),token) is not null;
    }

    /// <summary>The same walk as <see cref="ReadSnapshotVectors"/>, by the rows and with several readers.</summary>
    void ReadQuantizedVectors(SnapshotSource source,long[] rows,SemanticQuantizedCache.VectorWriter writer,CancellationToken token)
    {
        int dimension=source.Dimension;
        void Read(SqliteConnection connection,SqliteTransaction view,long from,long to)
        {
            using var command=SnapshotCommand(connection,view,source,from,to,"SELECT d.rowid,c.ordinal,c.vector"+SnapshotChunks+" AND length(c.vector)=$bytes");
            command.Parameters.AddWithValue("$bytes",checked(dimension*sizeof(float)));
            using var cancel=token.Register(command.Cancel);using var reader=command.ExecuteReader();
            var batch=writer.NewBatch();long current=0;int document=-1;
            while(reader.Read())
            {
                token.ThrowIfCancellationRequested();long row=reader.GetInt64(0);
                if(document<0||row!=current){document=Array.BinarySearch(rows,row);current=row;}
                batch.Add(MemoryMarshal.Cast<byte,float>(SQLitePCL.raw.sqlite3_column_blob(reader.Handle!,2)),document,reader.GetInt32(1));
            }
            batch.Flush();
        }
        if(InPieces(source,Read,token))return;
        writer.Restart();Read(source.Connection,source.Transaction,source.FirstRow,source.LastRow);
    }

    static SqliteCommand SnapshotCommand(SqliteConnection connection,SqliteTransaction view,SnapshotSource source,long from,long to,string text)
    {
        var command=connection.CreateCommand();command.Transaction=view;command.CommandText=text;
        command.Parameters.AddWithValue("$profile",source.Profile);command.Parameters.AddWithValue("$from",from);command.Parameters.AddWithValue("$to",to);
        return command;
    }

    /// <summary>Runs <paramref name="read"/> over the whole range with several connections at once: a first search waits for
    /// this, and one reader alone leaves the disk and the processor idle. False when it has to be done by the original
    /// connection: a small index, or one that changed since, because pieces of two versions are never mixed.</summary>
    bool InPieces(SnapshotSource source,Action<SqliteConnection,SqliteTransaction,long,long> read,CancellationToken token)
    {
        int readers=Math.Min(SnapshotReaders,Environment.ProcessorCount);
        if(source.IsPreRevision||readers<2||source.Documents<PiecewiseReadDocuments)return false;
        // Small pieces, so that one with long documents does not leave the other readers without work.
        int pieces=readers*PiecesPerReader,piece=-1;bool moved=false;
        long Start(int i)=>source.FirstRow+(long)((Int128)(source.LastRow-source.FirstRow+1)*i/pieces);
        try
        {
            Parallel.For(0,readers,new ParallelOptions{CancellationToken=token,MaxDegreeOfParallelism=readers},_=>
            {
                using var own=Open();using var view=own.BeginTransaction(deferred:true);
                using(var command=own.CreateCommand())
                {
                    command.Transaction=view;command.CommandText="SELECT identity,revision FROM semantic_search_revision WHERE singleton=1";
                    using var seen=command.ExecuteReader();
                    if(!seen.Read()||seen.GetString(0)!=source.Identity||seen.GetInt64(1)!=source.Revision){Volatile.Write(ref moved,true);return;}
                }
                while(!Volatile.Read(ref moved)&&Interlocked.Increment(ref piece) is var i&&i<pieces)
                    if(Start(i+1)>Start(i))read(own,view,Start(i),Start(i+1)-1);
            });
        }
        catch(AggregateException error){ExceptionDispatchInfo.Capture(error.Flatten().InnerExceptions[0]).Throw();}
        return !moved;
    }
}
