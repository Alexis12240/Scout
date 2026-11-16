using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    SemanticStore? semanticStore;SemanticWorker? semanticWorker;
    CancellationTokenSource? semanticCancellation,queryCancellation;
    bool semanticBusy,queryBusy,semanticPaused;
    DateTime semanticLastUse=DateTime.UtcNow,lastSemanticActivity=DateTime.UtcNow;
    string semanticStatus="Sin tarea semántica",semanticError="";
    int semanticDone,semanticTotal,fragmentDone,fragmentTotal,semanticErrors,semanticAlreadySaved,fragmentRestored,semanticDeferred;
    double secondsPerFragment;int measuredBatches;
    readonly Stopwatch semanticElapsed=new();
    string lastWorkerReport="Sin sesión de modelo en esta ejecución";
    void ReleaseWorker(){if(semanticWorker is null)return;lastWorkerReport=semanticWorker.DeviceDescription+"\n"+semanticWorker.Telemetry;semanticWorker.Dispose();semanticWorker=null;}
    void ReleaseIdleModel(){if((!semanticBusy||semanticPaused)&&!queryBusy&&semanticWorker is not null&&!semanticWorker.RequestActive&&DateTime.UtcNow-semanticLastUse>TimeSpan.FromSeconds(semanticPaused?30:60)){ReleaseWorker();}}
    SemanticStore Vectors=>semanticStore??=new SemanticStore(Path.Combine(ScoutSettings.DataDirectory,"semantic.sqlite"));
    SemanticWorker Worker
    {
        get
        {
            if(semanticWorker is null){semanticWorker=new SemanticWorker(Path.Combine(ScoutSettings.DataDirectory,"semantic-runtime",".venv","Scripts","python.exe")){DevicePolicy=settings.SemanticDevice,Threads=settings.SemanticMode=="Equilibrado"?4:2};semanticWorker.Progress=phase=>{semanticStatus=phase;lastSemanticActivity=DateTime.UtcNow;UpdateStatus();};}
            return semanticWorker;
        }
    }
    bool SemanticEnabled(){if(settings.SemanticEnabled)return true;Notify("Activa la búsqueda semántica en Preferencias > Semántica.");return false;}
    static int ChunkCount(int characters)=>characters<=0?0:characters<=3000?1:1+(int)Math.Ceiling((characters-3000)/2650.0);
    void ToggleSemanticPause(){semanticPaused=!semanticPaused;semanticLastUse=DateTime.UtcNow;UpdateStatus();}
    async Task WaitForIndexTurn(CancellationToken token)
    {while(semanticPaused||queryBusy){token.ThrowIfCancellationRequested();await Task.Delay(150,token);}semanticLastUse=DateTime.UtcNow;}
    bool InSemanticScope(string path)=>settings.SemanticScope!="Documentos"||new[]{".pdf",".docx",".odt",".txt",".md",".rst",".tex"}.Contains(Path.GetExtension(path).ToLowerInvariant());
    async Task IndexSemantic()
    {
        if(!SemanticEnabled())return;if(semanticBusy||indexingBusy||queryBusy){Notify("Ya hay una tarea de índice o consulta activa.");return;}
        await IndexNow();if(exiting||semanticBusy)return;
        semanticBusy=true;semanticPaused=false;semanticCancellation=new();var token=semanticCancellation.Token;
        semanticDone=fragmentDone=fragmentTotal=semanticErrors=measuredBatches=semanticAlreadySaved=fragmentRestored=semanticDeferred=0;secondsPerFragment=0;semanticError="";semanticElapsed.Restart();semanticStatus="Preparando plan de archivos…";UpdateStatus();
        try
        {
            var metadata=await Worker.Info(token);var profile=metadata.Profile??throw new InvalidOperationException("Falta el perfil del modelo.");
            var allDocuments=await Task.Run(store.Documents,token);
            await Task.Run(()=>Vectors.Reconcile(allDocuments),token);
            var documents=allDocuments.Where(d=>InSemanticScope(d.Path)).ToList();semanticTotal=documents.Count;
            var pending=new List<IndexedDocument>();
            var current=await Task.Run(()=>Vectors.CurrentPaths(documents,profile),token);
            foreach(var doc in documents){token.ThrowIfCancellationRequested();if(current.Contains(doc.Path))semanticDone++;else{pending.Add(doc);fragmentTotal+=ChunkCount(doc.Characters);}}
            semanticAlreadySaved=semanticDone;
            fragmentRestored=await Task.Run(()=>Vectors.PendingCount(pending,profile,SemanticWorker.Dimension),token);
            semanticStatus=pending.Count==0?"Índice guardado al día · no se generarán embeddings":$"Continuando pendiente · {semanticAlreadySaved:N0} archivos ya guardados · {fragmentRestored:N0} fragmentos recuperables";UpdateStatus();
            foreach(var doc in pending)
            {
                await WaitForIndexTurn(token);var body=await Task.Run(()=>store.DocumentBodySnapshot(doc),token);
                if(string.IsNullOrWhiteSpace(body)){semanticDeferred++;semanticDone++;continue;}
                var chunks=SemanticMath.Chunks(body);fragmentTotal+=chunks.Count-ChunkCount(doc.Characters);var cached=await Task.Run(()=>Vectors.Pending(doc,profile,SemanticWorker.Dimension),token);var vectors=new List<float[]>();
                int offset=0;bool changed=false;
                while(offset<chunks.Count)
                {
                    await WaitForIndexTurn(token);
                    if(!await Task.Run(()=>store.IsCurrent(doc),token)){changed=true;break;}
                    if(cached.TryGetValue(offset,out var saved)){vectors.Add(saved);fragmentDone++;offset++;continue;}
                    int size=settings.SemanticMode=="Equilibrado"?4:1;
                    int take=Math.Min(size,chunks.Count-offset);for(int j=1;j<take;j++)if(cached.ContainsKey(offset+j)){take=j;break;}
                    semanticStatus=$"Procesando · {doc.Title} · fragmento {offset+1}/{chunks.Count}";UpdateStatus();
                    var texts=chunks.Skip(offset).Take(take).Select(c=>"title: "+doc.Title+" | text: "+c).ToArray();var watch=Stopwatch.StartNew();
                    var batch=await Worker.Embed(texts,"document",token);watch.Stop();
                    // First batch can include model download/loading, so it is excluded from ETA.
                    if(measuredBatches++>0){double rate=watch.Elapsed.TotalSeconds/take;secondsPerFragment=secondsPerFragment==0?rate:secondsPerFragment*.75+rate*.25;}
                    // A file can change while the model is busy; never checkpoint new text
                    // under the old snapshot signature or replace a newer index entry.
                    if(!await Task.Run(()=>store.IsCurrent(doc),token)){changed=true;break;}
                    int start=offset;await Task.Run(()=>Vectors.SavePending(doc,profile,start,batch,SemanticWorker.Dimension),token);
                    vectors.AddRange(batch);offset+=take;fragmentDone+=take;lastSemanticActivity=semanticLastUse=DateTime.UtcNow;UpdateStatus();
                    if(settings.SemanticMode!="Equilibrado")await Task.Delay(100,token);
                }
                if(changed||!await Task.Run(()=>store.IsCurrent(doc),token)){semanticStatus="Archivo modificado durante la tarea · pendiente en la siguiente pasada: "+doc.Title;semanticDeferred++;semanticDone++;UpdateStatus();continue;}
                semanticStatus="Guardando · "+doc.Title;await Task.Run(()=>{Vectors.Put(doc,profile,chunks,vectors,SemanticWorker.Dimension);},token);semanticDone++;UpdateStatus();
            }
            semanticStatus=semanticDeferred>0?$"Pasada terminada · {semanticDone-semanticErrors-semanticDeferred:N0} guardados · {semanticDeferred:N0} archivos cambiaron: vuelve a indexar para incorporarlos":$"Índice semántico listo · {semanticDone:N0}/{semanticTotal:N0} archivos · {semanticErrors} omitidos";Notify(semanticStatus);
        }
        catch(OperationCanceledException){semanticStatus="Tarea detenida · se conservan documentos y fragmentos guardados. Reanuda con Indexar por significado.";Notify(semanticStatus);}
        catch(Exception ex){semanticError=ex.Message;semanticStatus="Error semántico · consulta el diagnóstico";Notify(ex.Message);}
        finally{semanticElapsed.Stop();semanticLastUse=DateTime.UtcNow;semanticBusy=false;semanticPaused=false;semanticCancellation.Dispose();semanticCancellation=null;if(!queryBusy)ReleaseWorker();UpdateStatus();}
    }
    async Task SemanticSearch(string query)
    {
        if(!SemanticEnabled())return;if(queryBusy){Notify("Ya hay una consulta semántica activa.");return;}
        if(Vectors.Count()==0){Notify("Aún no hay documentos semánticos terminados. Consulta el panel de progreso.");return;}
        var revision=searchRevision;var root=RootFilter.SelectedIndex>0?RootFilter.SelectedItem as string:null;
        queryBusy=true;queryCancellation=new();var token=queryCancellation.Token;UpdateStatus();
        try
        {
            var info=await Worker.Info(token);var profile=info.Profile??throw new InvalidOperationException("Falta el perfil del modelo.");var vector=(await Worker.Embed(new[]{query},"query",token))[0];
            var hits=await Task.Run(()=>Vectors.Search(vector,profile,SemanticWorker.Dimension,root,token),token);
            var live=await Task.Run(store.Documents,token);var current=await Task.Run(()=>Vectors.CurrentPaths(live,profile),token);hits=hits.Where(h=>InSemanticScope(h.Hit.Path)&&current.Contains(h.Hit.Path)).ToList();
            if(exiting||revision!=searchRevision)return;
            semanticResultsVisible=true;scroller?.Stop();var view=new ListCollectionView(hits.Select(h=>new ResultItem(h.Hit,"Por significado")).ToList());view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));Results.ItemsSource=view;if(hits.Count>0)Results.SelectedIndex=0;EmptyState.Visibility=hits.Count==0?Visibility.Visible:Visibility.Collapsed;
        }
        catch(OperationCanceledException){Notify("Consulta cancelada.");}
        catch(Exception ex){semanticError=ex.Message;Notify(ex.Message);}
        finally{queryBusy=false;queryCancellation.Dispose();queryCancellation=null;semanticLastUse=DateTime.UtcNow;UpdateStatus();}
    }
    string SemanticSummary()=>queryBusy?"Consulta semántica · el índice espera su turno":semanticBusy?(semanticPaused?"Semántica pausada":$"Semántica · {semanticDone:N0}/{semanticTotal:N0} archivos · {fragmentDone:N0}/{fragmentTotal:N0} fragmentos"):semanticStatus;
    string SemanticDetails()
    {
        var eta=semanticBusy&&!semanticPaused&&secondsPerFragment>0?Personalization.Duration(Math.Max(0,fragmentTotal-fragmentDone)*secondsPerFragment):"Calculando / no disponible";
        return $"{SemanticSummary()}\n\nArchivos completos reutilizados al iniciar: {semanticAlreadySaved:N0}\nFragmentos guardados recuperables al iniciar: {fragmentRestored:N0}\nArchivos modificados durante la tarea, pendientes: {semanticDeferred:N0}\nEtapa: {semanticStatus}\nTiempo transcurrido: {Personalization.Duration(semanticElapsed.Elapsed.TotalSeconds)}\nRestante estimado: {eta}\nVelocidad estimada: {(secondsPerFragment>0?(1/secondsPerFragment).ToString("F2"):"—")} fragmentos/s\nOmitidos/errores: {semanticErrors}\nÚltima actividad: {lastSemanticActivity.ToLocalTime():T}\nModo: {settings.SemanticMode}\nAlcance elegido: {settings.SemanticScope} (se aplica al plan nuevo)\n\nDispositivo: {semanticWorker?.DeviceDescription??"Sin iniciar"}\nMemoria del motor: {semanticWorker?.Telemetry??"Worker descargado"}\nÚltima sesión: {lastWorkerReport}\nModelo: {SemanticWorker.Model}\nPID propio: {semanticWorker?.ProcessId?.ToString()??"No iniciado"}\nRAM del proceso iniciado: {(semanticWorker?.MemoryBytes??0)/1048576.0:F0} MB (puede existir un intérprete hijo)\nPython: {semanticWorker?.PythonPath??"No iniciado"}\nÚltimo error: {semanticError}\nDiagnóstico del proceso: {semanticWorker?.LastDiagnostic??"—"}";
    }
}
