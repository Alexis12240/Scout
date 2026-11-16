using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    SemanticStore? semanticStore;
    SemanticWorker? semanticWorker;
    CancellationTokenSource? semanticCancellation;
    bool semanticBusy;
    DateTime semanticLastUse=DateTime.UtcNow;
    void ReleaseIdleModel(){if(!semanticBusy && semanticWorker is not null && DateTime.UtcNow-semanticLastUse>TimeSpan.FromMinutes(3)){semanticWorker.Dispose();semanticWorker=null;}}
    SemanticStore Vectors=>semanticStore??=new SemanticStore(Path.Combine(ScoutSettings.DataDirectory,"semantic.sqlite"));
    SemanticWorker Worker=>semanticWorker??=new SemanticWorker(Path.Combine(ScoutSettings.DataDirectory,"semantic-runtime",".venv","Scripts","python.exe"));
    bool SemanticReady()
    {
        if(!settings.SemanticEnabled){Notify("Activa el módulo semántico en Apariencia y atajo. Requiere INSTALAR_SEMANTICA.cmd.");return false;}
        if(semanticBusy || indexingBusy){Notify("Espera o cancela la indexación actual antes de iniciar otra tarea.");return false;}
        return true;
    }
    async Task IndexSemantic()
    {
        if(!SemanticReady())return;
        // Complete the lexical snapshot before reading its document bodies.
        await IndexNow();if(!SemanticReady() || exiting)return;
        semanticBusy=true;semanticCancellation=new();var token=semanticCancellation.Token;
        try
        {
            Status.Text="Semántica · preparando modelo; primera descarga puede tardar…";
            var metadata=await Worker.Info(token);var profile=metadata.Profile??throw new InvalidOperationException("Falta el perfil del modelo.");
            var documents=await Task.Run(store.Documents,token);
            await Task.Run(()=>Vectors.Reconcile(documents),token);
            int completed=0,updated=0;
            foreach(var doc in documents)
            {
                token.ThrowIfCancellationRequested();completed++;
                if(await Task.Run(()=>Vectors.Current(doc,profile),token))continue;
                Status.Text=$"Semántica · {completed:N0}/{documents.Count:N0} · {doc.Title} · preparando fragmentos…";
                var body=await Task.Run(()=>store.DocumentBody(doc.Path),token);
                if(string.IsNullOrWhiteSpace(body))continue;
                var chunks=SemanticMath.Chunks(body);var vectors=new List<float[]>();
                for(int offset=0;offset<chunks.Count;offset+=4)
                {
                    Status.Text=$"Semántica · {completed:N0}/{documents.Count:N0} · {doc.Title} · fragmento {offset+1}/{chunks.Count}";
                    var texts=chunks.Skip(offset).Take(4).Select(c=>"title: "+doc.Title+" | text: "+c).ToArray();
                    vectors.AddRange(await Worker.Embed(texts,"document",token));
                }
                await Task.Run(()=>Vectors.Put(doc,profile,chunks,vectors,SemanticWorker.Dimension),token);updated++;
            }
            Notify($"Semántica lista: {Vectors.Count():N0} archivos; {updated:N0} actualizados. Elige Semántica y pulsa Enter para buscar.");
        }
        catch(OperationCanceledException){Notify("Tarea semántica cancelada. Se conservan los archivos ya procesados.");}
        catch(Exception ex){Notify("Semántica: "+ex.Message);}
        finally{semanticLastUse=DateTime.UtcNow;semanticBusy=false;semanticCancellation.Dispose();semanticCancellation=null;UpdateStatus();}
    }
    async Task SemanticSearch(string query)
    {
        if(!SemanticReady())return;
        if(Vectors.Count()==0){Notify("Primero elige Indexar por significado en Opciones.");return;}
        var revision=searchRevision;var root=RootFilter.SelectedIndex>0 ? RootFilter.SelectedItem as string : null;
        semanticBusy=true;semanticCancellation=new();var token=semanticCancellation.Token;
        try
        {
            Status.Text="Buscando por significado · cargando modelo si hace falta…";
            var info=await Worker.Info(token);var profile=info.Profile??throw new InvalidOperationException("Falta el perfil del modelo.");
            var vector=(await Worker.Embed(new[]{query},"query",token))[0];
            var hits=await Task.Run(()=>Vectors.Search(vector,profile,SemanticWorker.Dimension,root,token),token);
            // Suppress removed or changed files until their embeddings have been updated.
            var live=await Task.Run(()=>store.Documents().ToDictionary(d=>d.Path,StringComparer.OrdinalIgnoreCase),token);
            hits=hits.Where(h=>live.TryGetValue(h.Hit.Path,out var doc)&&Vectors.Current(doc,profile)).ToList();
            if(exiting || revision!=searchRevision)return;
            scroller?.Stop();var view=new ListCollectionView(hits.Select(h=>new ResultItem(h.Hit,"Por significado")).ToList());view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));Results.ItemsSource=view;
            if(hits.Count>0)Results.SelectedIndex=0;EmptyState.Visibility=hits.Count==0 ? Visibility.Visible : Visibility.Collapsed;
            if(hits.Count==0)Notify("No hay archivos semánticos vigentes en este filtro. Actualiza el índice por significado.");
        }
        catch(OperationCanceledException){Notify("Consulta cancelada.");}
        catch(Exception ex){Notify("Semántica: "+ex.Message);}
        finally{semanticLastUse=DateTime.UtcNow;semanticBusy=false;semanticCancellation.Dispose();semanticCancellation=null;UpdateStatus();}
    }
}
