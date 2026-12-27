namespace Scout.Core;

/// <summary>One immutable native 256D query representation, without a model/session or source
/// proof. Replays retrieval against fresh eligibility; never relocates or encodes.</summary>
public sealed class SavedSemanticQuery
{
    readonly float[] textVector,mediaVector;
    public SearchDocumentRequest Request {get;}
    public string Profile {get;}
    public string MediaProfile {get;}
    public int Dimension {get;}
    public SavedSemanticQuery(SearchDocumentRequest request,string profile,int dimension,float[] textVector,string mediaProfile,float[] mediaVector)
    {
        ArgumentNullException.ThrowIfNull(request);ArgumentNullException.ThrowIfNull(request.Filter);ArgumentNullException.ThrowIfNull(request.Query);ArgumentException.ThrowIfNullOrWhiteSpace(profile);ArgumentException.ThrowIfNullOrWhiteSpace(mediaProfile);
        if(dimension!=256)throw new ArgumentOutOfRangeException(nameof(dimension));
        this.textVector=SemanticMath.Normalize(textVector,dimension);this.mediaVector=SemanticMath.Normalize(mediaVector,256);
        Profile=profile;MediaProfile=mediaProfile;Dimension=dimension;
        Request=request with{Filter=request.Filter with{Filters=Array.AsReadOnly(request.Filter.Filters.ToArray())}};
    }
    public async Task<IReadOnlyList<SemanticHit>> SearchAsync(IndexStore index,SemanticStore vectors,MultimodalStore media,
        Func<string,bool> inScope,CancellationToken token,SemanticStore? legacy=null,string? legacyProfile=null)
    {
        ArgumentNullException.ThrowIfNull(inScope);
        using var admission=await BackendOrchestrator.Process.AcquireAsync(BackendWorkKind.Query,token).ConfigureAwait(false);
        return await Task.Run<IReadOnlyList<SemanticHit>>(()=>
        {
            var eligible=index.CreateSemanticEligibility(token);
            var admits=FileUse.Meant(Request.Query,Request.Filter.HasFilters,eligible.CanAdmit,path=>eligible.TryGetDocument(path,out var known)?known.Root:null);
            var live=eligible.Documents.Where(d=>Request.Filter.Matches(d)&&inScope(d.Path)).ToDictionary(d=>d.Path,StringComparer.OrdinalIgnoreCase);
            var current=vectors.CurrentPaths(live.Values,Profile);
            var text=vectors.Search(textVector,Profile,Dimension,Request.Root,token,current,limit:Request.ResultLimit,canAdmit:admits);
            if(legacy is not null&&legacyProfile is not null)
            {
                var oldCurrent=legacy.CurrentPaths(live.Values,legacyProfile);
                var old=legacy.Search(textVector,legacyProfile,Dimension,Request.Root,token,oldCurrent,limit:Request.ResultLimit,canAdmit:admits);
                var preferred=text.Select(h=>h.Hit.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                text=MediaQuery.Interleave(text,old.Where(h=>!preferred.Contains(h.Hit.Path)).ToArray(),Request.ResultLimit);
            }
            text=text.Select(h=>live.TryGetValue(h.Hit.Path,out var doc)&&index.IsCurrent(doc)?(h.Hit.StampUtcTicks>0?h:h with{Hit=h.Hit with{StampUtcTicks=doc.Stamp}}):null).Where(h=>h is not null).Select(h=>h!).ToList();
            var mediaIntent=MediaQuery.DetectIntent(Request.Query,Request.Filter);
            var multimedia=media.Search(mediaVector,MediaProfile,Request.Root,d=>Request.Filter.Matches(d.Path,d.Stamp,d.Bytes)&&inScope(d.Path)
                &&index.IsMediaCurrent(new(d.Path,d.Title,d.Root,d.Stamp,d.Bytes,RevisionEpoch:d.RevisionEpoch)),token,MediaQuery.WantsAudio(Request.Query),textVector,Request.ResultLimit,mediaIntent);
            token.ThrowIfCancellationRequested();return MediaQuery.Interleave(text,multimedia,mediaIntent,Request.ResultLimit);
        },token).ConfigureAwait(false);
    }
}
