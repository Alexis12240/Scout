using System.Diagnostics;
namespace Scout.Core;

public readonly record struct SemanticNamePassResult(int Saved,int Remaining);

/// <summary>Gives a name vector to every indexed document that lacks one, new or from before names had one. It saves
/// batch by batch: stopping it, closing Scout or running out of time loses at most one batch, and the next pass goes on.</summary>
public static class SemanticNamePass
{
    public const int BatchSize=16;

    /// <param name="wait">Called before every batch: it returns when Scout may use the computer again.</param>
    /// <param name="budget">How long one pass may take; null for no limit.</param>
    public static async Task<SemanticNamePassResult> RunAsync(SemanticStore store,string profile,int dimension,
        Func<string[],CancellationToken,Task<float[][]>> embed,Func<CancellationToken,Task> wait,Action<int,int>? progress,TimeSpan? budget,CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(store);ArgumentNullException.ThrowIfNull(embed);ArgumentNullException.ThrowIfNull(wait);
        int total=await Task.Run(()=>store.UnnamedCount(profile,dimension),token).ConfigureAwait(false),saved=0,done=0;
        if(total==0)return default;
        var elapsed=Stopwatch.StartNew();string after="";
        while(budget is null||elapsed.Elapsed<budget)
        {
            await wait(token).ConfigureAwait(false);token.ThrowIfCancellationRequested();
            var work=await Task.Run(()=>store.Unnamed(profile,dimension,after,BatchSize),token).ConfigureAwait(false);
            if(work.Count==0)break;
            progress?.Invoke(done,total);
            var vectors=await embed(work.Select(w=>w.Input).ToArray(),token).ConfigureAwait(false);
            if(vectors.Length!=work.Count)throw new InvalidDataException("Cantidad de vectores incorrecta.");
            // One name the model cannot place must not keep the others out.
            var usable=Enumerable.Range(0,work.Count).Where(i=>Usable(vectors[i],dimension)).ToArray();
            saved+=await Task.Run(()=>store.PutNames(profile,dimension,usable.Select(i=>work[i]).ToArray(),usable.Select(i=>vectors[i]).ToArray()),token).ConfigureAwait(false);
            after=work[^1].Path;done+=work.Count;
        }
        progress?.Invoke(Math.Min(done,total),total);
        return new(saved,Math.Max(0,total-done));
    }

    static bool Usable(float[]? vector,int dimension)
    {
        if(vector is null||vector.Length!=dimension)return false;
        double norm=0;foreach(float value in vector){if(!float.IsFinite(value))return false;norm+=(double)value*value;}
        return Math.Sqrt(norm)>=1e-12;
    }
}
