using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    readonly SemaphoreSlim queryAffinityGate=new(1,1);
    QueryAffinityStore? queryAffinity;
    long queryAffinityPolicyRevision;
    string queryAffinityError="";
    string QueryAffinityPath=>Path.Combine(ScoutSettings.DataDirectory,"query-preferences.sqlite");
    async Task<IReadOnlyList<Hit>> ApplyQueryAffinityAsync(string query,IReadOnlyList<Hit> hits,CancellationToken token)
    {
        if(!settings.QueryLearningEnabled||hits.Count<2||!File.Exists(QueryAffinityPath))return hits;
        long revision=Interlocked.Read(ref queryAffinityPolicyRevision);
        await queryAffinityGate.WaitAsync(token);
        try
        {
            var result=await Task.Run(()=>
            {
                if(!settings.QueryLearningEnabled||revision!=Interlocked.Read(ref queryAffinityPolicyRevision))return hits;
                queryAffinity??=new QueryAffinityStore(QueryAffinityPath);
                var head=queryAffinity.Reorder(query,store,hits.Take(HybridSearch.MaximumResults).ToArray(),token);
                // Some runtimes throw when Concat materializes Skip past the end
                // of an IList. Copy the bounded head and optional tail explicitly.
                if(hits.Count<=HybridSearch.MaximumResults)return head;
                var combined=new Hit[hits.Count];
                for(int i=0;i<head.Count;i++)combined[i]=head[i];
                for(int i=head.Count;i<hits.Count;i++)combined[i]=hits[i];
                return (IReadOnlyList<Hit>)combined;
            },token);
            queryAffinityError="";return result;
        }
        catch(Exception error)when(error is SqliteException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {queryAffinityError=error.GetType().Name;return hits;}
        finally{queryAffinityGate.Release();}
    }
    Task LearnQuerySelectionAsync(string query,ResultItem item)=>backendActivities.RunAsync(async()=>
    {
        if(!settings.QueryLearningEnabled||item.Hit.Kind!=HitKinds.File||query.Length is 0 or >256)return;
        long revision=Interlocked.Read(ref queryAffinityPolicyRevision);
        await queryAffinityGate.WaitAsync(ntfsAccessLifetime.Token);
        try
        {
            await Task.Run(()=>
            {
                if(!settings.QueryLearningEnabled||revision!=Interlocked.Read(ref queryAffinityPolicyRevision))return;
                queryAffinity??=new QueryAffinityStore(QueryAffinityPath);
                queryAffinity.RecordSelection(query,store,item.Hit.Path,true,ntfsAccessLifetime.Token);
            },ntfsAccessLifetime.Token);
            queryAffinityError="";
        }
        catch(OperationCanceledException)when(ntfsAccessLifetime.IsCancellationRequested){}
        catch(Exception error)when(error is SqliteException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {queryAffinityError=error.GetType().Name;}
        finally{queryAffinityGate.Release();}
    });
    Task ForgetQueryPreferencesAsync(string? query=null)=>backendActivities.RunAsync(async()=>
    {
        Interlocked.Increment(ref queryAffinityPolicyRevision);
        await queryAffinityGate.WaitAsync();
        try
        {
            if(File.Exists(QueryAffinityPath))await Task.Run(()=>
            {
                queryAffinity??=new QueryAffinityStore(QueryAffinityPath);
                if(query is null)queryAffinity.Clear();else queryAffinity.ForgetQuery(query,store);
            });
            queryAffinityError="";if(!exiting)Notify("Preferencias de búsqueda olvidadas. Se aplicará a las próximas consultas.");
        }
        catch(Exception error)when(error is SqliteException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {queryAffinityError=error.GetType().Name;if(!exiting)Notify("No se pudieron borrar las preferencias de búsqueda: "+queryAffinityError);}
        finally{queryAffinityGate.Release();}
    });
}
