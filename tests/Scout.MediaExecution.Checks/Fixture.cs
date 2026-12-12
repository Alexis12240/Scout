using Scout.Core;
using Microsoft.Data.Sqlite;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

sealed class Fixture:IDisposable
{
    public IndexStore Store=null!;public SemanticJobStore Jobs=null!;public MultimodalStore Sidecar=null!;public DurableWorkGraph Graph=null!;
    public IndexedDocument Doc=null!;public MediaPlanDefinition Definition=new("text","media",new(),10,false);
    public string MediaPath="",JobsPath="";public TimeProvider? Clock;
    public ImagePiece[] Pieces=[new([1,2,3,4])];public ImageReadState State=new("complete","fixture");
    public bool ReadDisposed,Current=true;public int Encoded,Reads,Prepared,RunCalls;
    public SemanticJobLease? Lease;public Action? OnWait;public Action<ImageActivity>? OnProgress;public Func<bool>? CurrentOverride;
    public Func<ImagePiece,CancellationToken,Task<ImageEncodedVector>>? Encode;
    public Func<MediaQuantumKind,SemanticJobLease,Action,CancellationToken,Task<bool>>? Run;
    public Func<CancellationToken,Task>? EntryWait;
    public string Key=>Convert.ToHexString(SHA256.HashData(Pieces[0].Bytes));
    public static async Task<Fixture> Create(string parent,string name,string extension=".png",TimeProvider? clock=null,TimeSpan? leaseDuration=null)
    {
        var f=new Fixture{Clock=clock};string root=Path.Combine(parent,name);Directory.CreateDirectory(root);string path=Path.Combine(root,"source"+extension);File.WriteAllBytes(path,new byte[16]);
        f.Store=new(Path.Combine(root,"index.sqlite"));f.Store.ConfigureAccess([root]);await f.Store.UpdatePathsAsync([path],[root]);f.Doc=f.Store.CatalogMetadataForPaths([path]).Single();
        f.MediaPath=Path.Combine(root,"media.sqlite");f.JobsPath=Path.Combine(root,"jobs.sqlite");
        f.Jobs=new(f.JobsPath,clock is null?null:()=>clock.GetUtcNow(),leaseDuration);f.Sidecar=new(f.MediaPath);f.Graph=new(f.Store.WorkGraphPath,clock);return f;
    }
    public bool IsCurrent(IndexedDocument doc)=>Current&&(CurrentOverride?.Invoke()??true)&&Store.IsMediaCurrent(doc);
    public async Task Process(SemanticJobLease lease,Action? checkpoint,CancellationToken token)
    {
        Lease=lease;ReadDisposed=false;
        async IAsyncEnumerable<ImagePiece> Read([EnumeratorCancellation]CancellationToken ct)
        {try{Reads++;foreach(var piece in Pieces){ct.ThrowIfCancellationRequested();await Task.Yield();yield return piece;}}finally{ReadDisposed=true;}}
        await new ImageMediaProcessor(Sidecar,Jobs,IsCurrent).RunAsync(Doc,Definition.Profile,lease,new()
        {
            Read=Read,State=()=>State,Wait=(_,renew)=>{OnWait?.Invoke();renew();return Task.CompletedTask;},GraphCheckpoint=checkpoint,
            CheckBudget=ct=>{ct.ThrowIfCancellationRequested();return Task.CompletedTask;},Progress=OnProgress,
            Encode=(piece,ct)=>{Encoded++;return Encode?.Invoke(piece,ct)??Task.FromResult(new ImageEncodedVector(Definition.Profile,Vector(),1));}
        },token);
    }
    public async Task Direct(CancellationToken token=default)
    {
        var lease=Jobs.Claim(Jobs.Enqueue(Doc,Definition.Profile,rebuildMissing:true))??throw new Exception("No fixture lease");
        try{await Process(lease,null,token);}finally{Jobs.Retry(lease);}
    }
    public Task<MediaUnitResult> Execute(CancellationToken token=default)
        =>new MediaUnitExecutor(Store,Jobs,Sidecar,Graph,Clock).RunAsync(Definition,Doc,new()
        {
            Wait=ct=>EntryWait?.Invoke(ct)??Task.CompletedTask,Preparing=()=>Prepared++,
            Run=async(kind,lease,check,ct)=>{RunCalls++;Lease=lease;if(Run is not null)return await Run(kind,lease!,check,ct);await Process(lease!,check,ct);return true;}
        },token);
    public string JobState()
    {using var db=new SqliteConnection("Data Source="+JobsPath);db.Open();using var c=db.CreateCommand();c.CommandText="SELECT state FROM semantic_job WHERE path=$p ORDER BY updated_ms DESC LIMIT 1";c.Parameters.AddWithValue("$p",Doc.Path);return c.ExecuteScalar() as string??"absent";}
    public void MediaSql(string sql)
    {using var db=new SqliteConnection("Data Source="+MediaPath);db.Open();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
    public static float[] Vector(){var v=new float[256];v[0]=1;return v;}
    public void Dispose()=>Jobs.Dispose();
}
