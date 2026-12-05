using System.Security.Cryptography;
namespace Scout.Core;

public sealed record ImagePiece(byte[] Bytes,string Channel="image_visual");
public sealed record ImageReadState(string Coverage,string Detail);
public sealed record ImageEncodedVector(string Profile,float[] Vector,double Milliseconds);
public sealed record ImageActivity(int Encoded=0,int Reused=0,double Milliseconds=0);
public sealed class ImageExecution
{
    public required Func<CancellationToken,IAsyncEnumerable<ImagePiece>> Read {get;init;}
    public required Func<ImageReadState> State {get;init;}
    public required Func<ImagePiece,CancellationToken,Task<ImageEncodedVector>> Encode {get;init;}
    public required Func<CancellationToken,Action,Task> Wait {get;init;}
    public required Func<CancellationToken,Task> CheckBudget {get;init;}
    public Action? GraphCheckpoint {get;init;}
    public Action<ImageActivity>? Progress {get;init;}
}

/// <summary>One bounded image quantum. Exact payload/profile cache, source proof,
/// job fencing and publication belong here; the caller owns the existing turn.</summary>
public sealed class ImageMediaProcessor(MultimodalStore sidecar,SemanticJobStore? jobs,Func<IndexedDocument,bool> current)
{
    public async Task RunAsync(IndexedDocument doc,string profile,SemanticJobLease? lease,ImageExecution host,CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        if(!MediaFormats.IsImage(doc.Path))throw new InvalidDataException("La fuente no pertenece al lector de imágenes.");
        bool Current()=>!token.IsCancellationRequested&&current(doc);
        void Check(){token.ThrowIfCancellationRequested();if(!current(doc))throw new SemanticSourceChangedException("La imagen cambió durante el trabajo.");}
        void SaveCheckpoint(int completed,Action save,bool commit=false)
        {
            if(jobs is not null&&lease is not null)jobs.Checkpoint(lease,completed,Current,save,commit);
            else{if(!Current())throw new SemanticSourceChangedException("La revisión del documento cambió durante el trabajo.");save();if(!Current())throw new SemanticSourceChangedException("La revisión cambió al publicar; el buscador la excluirá por firma.");host.GraphCheckpoint?.Invoke();}
        }
        Check();var proof=await Task.Run(()=>sidecar.PrepareSourceProof(doc,token),token);Check();
        var units=new List<MediaVectorUnit>(1);
        await foreach(var piece in host.Read(token).WithCancellation(token))
        {
            await host.Wait(token,()=>{if(jobs is not null&&lease is not null)jobs.Renew(lease);host.GraphCheckpoint?.Invoke();});Check();
            if(units.Count!=0||piece.Bytes is null||piece.Bytes.Length is <1 or >16*1024*1024||piece.Channel!="image_visual")
                throw new InvalidDataException("Unidad de imagen fuera de su contrato acotado.");
            string key=await Task.Run(()=>Convert.ToHexString(SHA256.HashData(piece.Bytes)),token);
            var vector=await Task.Run(()=>sidecar.CachedPublished(key,profile,doc),token);bool fresh=vector is null;double milliseconds=0;
            if(fresh)
            {
                await host.CheckBudget(token);Check();var result=await host.Encode(piece,token);await host.CheckBudget(token);Check();
                if(result.Profile!=profile||!double.IsFinite(result.Milliseconds)||result.Milliseconds<0)throw new InvalidDataException("Perfil o métricas de imagen incompatibles.");
                try{vector=SemanticMath.Normalize(result.Vector,SemanticModelContract.Dimension);}
                catch(ArgumentException error){throw new InvalidDataException("Vector de imagen inválido.",error);}
                milliseconds=result.Milliseconds;
            }
            Check();var saved=vector!;
            await Task.Run(()=>SaveCheckpoint(1,()=>sidecar.Cache(key,profile,saved)),token);
            units.Add(new(key,"image_visual",null,null,null,saved));host.Progress?.Invoke(new(fresh?1:0,fresh?0:1,milliseconds));
        }
        Check();var state=host.State();
        if(state.Coverage is not ("complete" or "partial" or "empty")||
            units.Count==0&&(state.Coverage!="empty"||doc.Bytes!=0)||units.Count>0&&state.Coverage=="empty")
            throw new InvalidDataException("El lector de imágenes no confirmó cobertura válida.");
        var document=new MediaDocumentState(doc.Path,doc.Title,doc.Root,doc.Stamp,doc.Bytes,profile,state.Coverage,state.Detail,doc.RevisionEpoch);
        await Task.Run(()=>SaveCheckpoint(units.Count,()=>sidecar.Publish(document,units,Current,proof),commit:true),token);
    }
}
