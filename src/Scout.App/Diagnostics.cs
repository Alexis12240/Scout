using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Threading.Tasks;
namespace Scout;
public partial class MainWindow
{
    readonly System.Diagnostics.Stopwatch fileScanElapsed=new();
    bool checkingSemanticProfile;
    Task VerifySemanticProfile()=>backendActivities.RunAsync(VerifySemanticProfileCore);
    async Task VerifySemanticProfileCore()
    {
        if(checkingSemanticProfile||semanticBusy||queryBusy)return;
        using var engineScope=engineContext.Begin(SemanticEngineOperation.Verification,ConfiguredEngineOptions);
        checkingSemanticProfile=true;semanticError="";
        try
        {
            var session=await ReadyWorker(System.Threading.CancellationToken.None);
            await session.Info(System.Threading.CancellationToken.None);
            await CheckResourceBudget(System.Threading.CancellationToken.None);
            await SessionVectorsAsync(session);
        }
        catch(Exception ex){semanticError="No se pudo verificar el motor: "+ex.Message;}
        finally{engineScope.Dispose();checkingSemanticProfile=false;if(!semanticBusy&&!queryBusy)ReleaseWorker();}
    }
    static string SearchDuration(double? milliseconds)=>milliseconds.HasValue?milliseconds.Value.ToString("F1")+" ms":"pendiente / no medida";
    static string BackendAdmissionReport()
    {
        var state=Scout.Core.BackendOrchestrator.Process.Snapshot;
        var budget=Scout.Core.ResourceGovernor.Process.WorkBudget;
        var lines=new System.Text.StringBuilder();
        lines.Append($"Coordinación: {state.Active} unidades activas · {state.Waiting} esperando · {state.Failed} fallos · {state.Cancelled} cancelaciones · {state.Rejected} admisiones rechazadas");
        lines.Append($"\nPayload adicional reservado: {state.Reservations.MemoryBytes/1048576.0:F2}/{budget.MemoryBytes/1048576.0:F2} MiB · fondo {state.BackgroundActive}/{budget.MaxConcurrent}. No incluye memoria residente del modelo ni mide la cola física del disco.");
        foreach(var domain in state.Domains)
            lines.Append($"\n{domain.Kind}: {domain.Active} activas · {domain.Waiting} esperando · {domain.Completed} terminadas · {domain.Failed} fallos · última espera {domain.LastQueueMilliseconds:F1} ms · ejecución {domain.LastRunMilliseconds:F1} ms"+
                (domain.LastFailureClass is null?"":" · último fallo: "+domain.LastFailureClass));
        return lines.ToString();
    }
    string CoordinatorReport()
    {
        var lines=new System.Text.StringBuilder();
        if(pdfTextCoordinator is not null)
        {
            var pdf=pdfTextCoordinator.Snapshot;
            lines.Append($"Texto PDF: {pdf.Active} activo · {pdf.Waiting} en cola · {pdf.Failed} fallos · {pdf.Cancelled} cancelaciones · {pdf.Rejected} rechazos\n");
        }
        lines.Append(NtfsRuntimeSummary()+" · raíces verificadas "+ntfsRuntime.Snapshot.VerifiedRoots+"/"+ntfsRuntime.Snapshot.NativeRoots+"\n");
        var health=coordinatorHealth.Capture(backgroundMaintenance.Snapshot);
        lines.Append($"Salud conjunta: {health.Faulted} componentes con fallo pendiente; las actividades por componente pueden pertenecer a una misma operación física.\n");
        foreach(var component in health.Coordinators.Components)
            lines.Append($"{component.Component}: {component.State} · {component.Active} activas · {component.Succeeded} éxitos · {component.Failed} fallos históricos · {component.Recovered} recuperaciones · {component.Deferred} aplazadas"+
                (component.CurrentFailureClass is null?"":" · fallo pendiente: "+component.CurrentFailureClass)+"\n");
        var maintenance=health.Maintenance;
        lines.Append($"Supervisión de mantenimiento: {maintenance.Active} operaciones · {maintenance.Faulted} componentes pendientes de recuperación\n");
        if(maintenance.CancellationFailureClass is {} closeFailure)lines.Append("Cancelación del mantenimiento: "+closeFailure+"\n");
        foreach(var domain in maintenance.Domains)
        {
            var p=domain.Poll;
            lines.Append($"{domain.Kind}: {domain.State} · bloqueo {domain.BlockReason} · {p.Started} ejecutados · {p.Advanced} con avance · {p.Failed} fallos · {p.Cancelled} cancelaciones · próxima revisión: {(p.NextAttempt==DateTimeOffset.MinValue?"disponible":p.NextAttempt.ToLocalTime().ToString("HH:mm:ss"))}"+
                (p.LastFailureClass is null?"":" · fallo pendiente: "+p.LastFailureClass)+"\n");
        }
        lines.Append("Preferencias locales de consulta: "+(settings.QueryLearningEnabled?"activadas":"desactivadas")+(queryAffinityError.Length==0?"":" · "+queryAffinityError)+"\n");
        var refresh=semanticRefreshPoll.Snapshot;
        lines.Append($"Actualización de resultados semánticos: {refresh.Advanced} publicadas · {refresh.Failed} fallos · {(refresh.Active?"leyendo índices":"en espera")}"+(refresh.LastFailureClass is null?"":" · fallo pendiente: "+refresh.LastFailureClass)+"\n");
        if(mediaRelocationMaintenance?.Snapshot is {} mediaRepair)
            lines.Append($"Reubicación multimedia en segundo plano: {mediaRepair.Examined} ubicaciones revisadas · {mediaRepair.Relocated} almacenes reubicados · {mediaRepair.HashBytes/1048576.0:F1} MiB verificados · {mediaRepair.Deferred} continuaciones · {mediaRepair.Sweeps} revisiones terminadas\n");
        if(semanticStore?.LastReconciliation is {} reconciliation)
            lines.Append($"Reconciliación textual (última): {reconciliation.Examined} candidatas · {reconciliation.Pages} lotes · máximo {reconciliation.MaxPageSize}/128 · {reconciliation.Milliseconds:F1} ms · {(reconciliation.Cached?"sin cambios":reconciliation.Incremental?"incremental":"revisión completa")} · {reconciliation.DeferredPages} lotes aplazados\n");
        if(semanticStore?.LastRelocation is {} relocation)
            lines.Append($"Reubicación textual (última): {relocation.ExaminedCandidates} candidatas · {relocation.Pages} lotes · {relocation.MovedDocuments} reubicadas · {relocation.Milliseconds:F1} ms\n");
        if(indexReady){var recovery=store.IntegrityRecovery;lines.Append($"Integridad tras pérdida de eventos: {(recovery.Active?"revisando":"última revisión")} · {recovery.Checked} observadas · {recovery.Preserved} conservadas · {recovery.Invalidated} invalidadas en esa revisión · {recovery.Pages} lotes\n");}
        if(indexReady&&Scout.Core.CrossDomainDispatcher.SnapshotFor(store.WorkGraphPath) is {} dispatch)
            lines.Append($"Despacho entre dominios: {dispatch.Active} turnos activos · {dispatch.Waiting} esperando · {dispatch.MetadataActive} de metadatos · {dispatch.Granted} concedidos · {dispatch.Cancelled} cancelaciones · {dispatch.Rejected} rechazos\n");
        if(modelSessions is not null)
        {
            var state=modelSessions.Snapshot;
            lines.Append($"Vida del modelo: {(state.Loaded?1:0)} sesión cargada · {state.Waiting} esperando · {state.Created} creadas · {state.Retired} retiradas · {state.Failed} fallos · retiro en curso: {(state.Retiring?"sí":"no")}");
        }
        if(catalogCoordinator is not null)
        {
            var state=catalogCoordinator.Snapshot;
            lines.Append($"Catálogo · generación {state.Generation}: {state.Active} activas · {state.Queued} en cola · {state.Failed} fallos · {state.Cancelled} cancelaciones · {state.Rejected} rechazos");
        }
        if(maintenanceCoordinator is not null)
        {
            var state=maintenanceCoordinator.Snapshot;
            lines.Append($"\nReconciliación: {(state.Active?1:0)} activa · {state.Queued} en cola · {state.ConfirmedRoots} confirmaciones de raíz · {state.Failed} fallos · {state.Cancelled} cancelaciones");
        }
        if(semanticWorker is not null)
        {
            var state=semanticWorker.Coordination;
            lines.Append($"\nInferencia: {state.Active} activa · {state.Waiting} esperando · {state.BufferedBytes/1048576.0:F2} MiB de payload en admisión · {state.Failed} fallos · {state.Cancelled} cancelaciones · {state.Rejected} rechazos");
        }
        return lines.ToString();
    }
    string ShortcutReport()
    {
        var fallback=Scout.Core.Hotkeys.Describe(settings.HotkeyModifiers,settings.HotkeyKey);
        var state=hotkeyAvailable?"activo":"no disponible";
        return windowsKey?.IsRunning==true?$"Principal: Windows (hilo dedicado activo; recepción no certificada)\nAlternativo: {fallback} ({state})\n{windowsKey.Report}":$"Principal: {fallback} ({state})\nWindows sola: desactivada / no disponible";
    }
    void ShowDiagnostics()
    {
        var panel=new StatusView();
        var summary=panel.Phase;var progress=panel.Progress;var buttons=panel.Actions;var detail=panel.Technical;
        Button Add(string label,Action run){var button=new Button{Content=label};button.Click+=(_,_)=>run();buttons.Children.Add(button);return button;}
        var pause=Add("Pausar",()=>{if(semanticBusy)ToggleSemanticPause();});var stop=Add("Detener tarea",StopSemanticIndexing);var cancel=Add("Cancelar consulta",()=>{InvalidateSearch();queryCancellation?.Cancel();});
        var retry=Add("Indexar / reanudar",async()=>await IndexSemantic());
        var verify=Add("Verificar motor",async()=>await VerifySemanticProfile());
        var retryMaintenance=Add("Reintentar mantenimiento",RetryBackgroundMaintenance);
        Add("Archivos pendientes",async()=>
        {
            if(!await EnsureIndexReady())return;
            var view=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Text="Consultando archivos y motivos…"};
            ShowInternalPage("Archivos pendientes y motivos",view);
            try
            {
            var report=await Task.Run(()=>
            {
                string files="";
                if(System.IO.File.Exists(store.IssueReportPath))
                {
                    var lines=new System.Text.StringBuilder();
                    using var input=new System.IO.FileStream(store.IssueReportPath,System.IO.FileMode.Open,System.IO.FileAccess.Read,System.IO.FileShare.ReadWrite|System.IO.FileShare.Delete);
                    using var reader=new System.IO.StreamReader(input);
                    while(reader.ReadLine() is string line)
                    {
                        try{using var issue=System.Text.Json.JsonDocument.Parse(line);var r=issue.RootElement;lines.AppendLine(r.GetProperty("path").GetString()).AppendLine(r.GetProperty("phase").GetString()+": "+r.GetProperty("reason").GetString()).AppendLine();}
                        catch(System.Text.Json.JsonException){ /* Last line may still be written by the scanner. */ }
                    }
                    files=lines.ToString();
                }
                string jobs=semanticJobs?.PendingIssues(System.Linq.Enumerable.Concat(store.Documents(),store.MediaDocuments()))??"";
                return "COMPROBACIÓN ACTUAL / ÚLTIMA\n"+(files.Length>0?files:"Sin errores registrados en esta comprobación.")+"\n\nMULTIMEDIA Y TEXTO APLAZADOS\n"+(jobs.Length>0?jobs:"Sin errores aplazados registrados.")+"\n\nExcluidas de la comprobación: "+store.ScanExcluded+" entradas (archivos o carpetas; no cuenta su contenido). Las exclusiones no son errores.";
            });
            view.Text=report;
            }
            catch(Exception ex){view.Text="No se pudo consultar la lista: "+ex.Message;}
        });
        string gpu="Tarjetas: consultando…",local="Índice local: consultando…",stored="Índice semántico: consultando…";bool gpuRead=false,closed=false;
        string tree="Árbol de procesos: sin muestra",treeMemory="Pendiente de muestreo";int? treePid=null;bool sampling=false;DateTime sampleTime=DateTime.MinValue;
        async void Sample()
        {
            if(sampling||closed||DateTime.UtcNow-sampleTime<TimeSpan.FromSeconds(5))return;sampling=true;var pid=semanticWorker?.ProcessId;
            try
            {
                if(!gpuRead){gpu=await Task.Run(ProcessDiagnostics.Gpus);gpuRead=true;}
                if(!await EnsureIndexReady())return;
                var names=await Task.Run(store.State);local=$"Índice local: {names.Names:N0} nombres · {names.ContentReady:N0} archivos comprobados para contenido · {names.Pending:N0} pendientes de extraer/comprobar";
                var persistent=DiagnosticVectors;
                if(persistent is null)stored="Perfil del motor pendiente de verificar. Usa Verificar motor para consultar su índice guardado sin generar embeddings. Este estado no significa que esté vacío.";
                else
                {
                    var state=await Task.Run(()=>persistent.State());
                    stored=$"Índice guardado del motor elegido: {state.Documents:N0} documentos almacenados · {state.Chunks:N0} fragmentos completos · {state.Pending:N0} fragmentos reanudables";
                    if(semanticVerifiedProfile is {} profile&&semanticStoreKey==CurrentEngineOptions.Key)
                    {
                        var documents=await Task.Run(store.Documents);var current=await Task.Run(()=>persistent.CurrentPaths(documents,profile));
                        stored+=$"\nSignificado vigente para el texto registrado: {Percentage(current.Count,documents.Count)} documentos · {documents.Count-current.Count:N0} pendientes de actualizar. El acceso se comprueba al buscar.";
                    }
                    else stored+="\nVigencia respecto al texto actual: pendiente de verificar el perfil.";
                }
                if(pid.HasValue)
                {
                    var sample=await Task.Run(()=>ProcessDiagnostics.OwnTree(pid.Value));tree=sample.Details;
                    treeMemory=sample.MemoryBytes.HasValue?$"{sample.MemoryBytes.Value/1048576.0:F0} MB ({(sample.Complete?"muestra puntual":"muestra parcial")}, {DateTime.Now:T})":"No disponible";
                }
                else{tree="Worker descargado: no hay proceso de modelo activo";treeMemory="Sin proceso activo";}
                treePid=pid;sampleTime=DateTime.UtcNow;
            }
            catch(Exception ex){stored="No se pudo leer el estado persistente: "+ex.Message;}
            finally{sampling=false;}
        }
        string Report()=>"Gestor de recursos: "+Scout.Core.ResourceGovernor.Process.Policy.Reason+" · lotes <= "+Scout.Core.ResourceGovernor.Process.Policy.BatchSize+" · admisión de fondo <= "+Scout.Core.ResourceGovernor.Process.Policy.BackgroundParallelism+" · presupuestos propios de lectura/escritura "+Scout.Core.ResourceGovernor.Process.Policy.ReadBytesPerSecond/1048576+"/"+Scout.Core.ResourceGovernor.Process.Policy.WriteBytesPerSecond/1048576+" MiB/s (no son cuotas del dispositivo)\n"+BackendAdmissionReport()+"\n"+CoordinatorReport()+"\n"+BuildIdentity.Report+"\n"+StartupReport()+"\n"+QueryRetrievalReport()+"\n"+SearchObservabilityReport()+"\n"+local+"\n"+stored+"\nEntradas en índice local: "+indexCount+"\nEstado de archivos: "+indexPhase+"\nÚltima búsqueda hasta asignar lista ("+searchTimingScope+"): primeros resultados "+SearchDuration(searchFirstMs)+" · primer archivo local "+SearchDuration(searchLocalFirstMs)+" · completa "+SearchDuration(searchCompleteMs)+"\n"+ShortcutReport()+"\nAplicaciones detectadas: "+apps.Count+"\nÚltima revisión de apps: "+lastAppScan.ToLocalTime().ToString("T")+"\nError de apps: "+appDiscoveryError+"\nUI: "+resultPublications+" publicaciones · "+resultChanges+" con cambios · "+previewCardBuilds+" fichas construidas · "+backdropApplications+" aplicaciones del fondo"+"\nCristal: "+backdropStatus+"\nIdentidad de Windows: "+shellIdentityStatus+"\n\n"+SemanticDetails(treePid==semanticWorker?.ProcessId?treeMemory:"Actualizando muestra…")+"\n\n"+gpu+"\n\n"+(treePid==semanticWorker?.ProcessId?tree:"Actualizando muestra de procesos…");
        Add("Copiar diagnóstico",()=>{try{Clipboard.SetText(Report());}catch(Exception ex){Notify(ex.Message);}});
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        void Refresh()
        {
            retryMaintenance.IsEnabled=backgroundMaintenance.Snapshot.Faulted>0&&!catalogConfigurationChanging&&!exiting;
            Sample();var report=Report();
            if(detail.Text!=report){var selection=detail.SelectionStart;var length=detail.SelectionLength;var scroll=detail.VerticalOffset;detail.Text=report;detail.Select(Math.Min(selection,detail.Text.Length),Math.Min(length,Math.Max(0,detail.Text.Length-selection)));detail.ScrollToVerticalOffset(scroll);}
            var activities=new System.Collections.Generic.List<string>();
            if(indexingBusy)activities.Add("Comprobando archivos y contenido");else if(applyingFileChanges)activities.Add("Aplicando cambios de archivos");
            if(queryBusy)activities.Add("Consulta semántica activa");
            if(semanticBusy)activities.Add(semanticPaused?"Indexación semántica pausada":"Indexación semántica activa");
            if(!semanticBusy&&automaticSemanticRequested&&!settings.SemanticAutomaticPaused&&!automaticSemanticFailed)activities.Add(automaticWork.NextAttempt is {} next&&next>DateTimeOffset.UtcNow?$"Reintento semántico programado: {next.ToLocalTime():HH:mm:ss}":"Siguiente lote semántico pendiente");
            if(checkingSemanticProfile)activities.Add("Verificando el motor y su índice guardado");
            summary.Text=activities.Count>0?string.Join(" · ",activities):semanticError.Length>0?"La última tarea terminó con un error; puedes reintentar":"Sin tareas activas · los índices guardados siguen disponibles";
            panel.FileState.Text=local.Replace("Índice local: ","")+"\n"+indexPhase+$" · {store.ScanExcluded:N0} entradas excluidas (archivos/carpetas)"+"\n"+pdfTextStatus;
            panel.SemanticState.Text=stored.Replace("Índice guardado: ","")+"\n"+((semanticBusy||semanticTotal>0)?SemanticPercentages()+"\n"+semanticStatus:checkingSemanticProfile?"Verificando perfil; sin generar embeddings":"Sin indexación semántica en curso")+"\n"+NativeMediaSummary()+"\n"+AutomaticSummary()+(nativeMediaWarning.Length>0?"\n"+nativeMediaWarning:"");
            panel.EngineState.Text="Motor: "+((semanticWorker?.Options.Native??CurrentEngineOptions.Native)?"llama.cpp Q8 · experimental":"PyTorch FP32")+"\n"+(semanticWorker?.DeviceDescription??"Sin proceso activo")+"\nModo: "+settings.SemanticMode+"\nRAM del árbol: "+(treePid==semanticWorker?.ProcessId?treeMemory:"Actualizando…");
            panel.Timing.Text=(indexingBusy?"Barrido de archivos: "+Scout.Core.Personalization.Duration(fileScanElapsed.Elapsed.TotalSeconds)+"\n":"")+(semanticBusy||semanticElapsed.ElapsedTicks>0?"Semántica"+(semanticBusy?"":" (última tarea)")+": "+Scout.Core.Personalization.Duration(semanticElapsed.Elapsed.TotalSeconds)+"\nRestante de texto: "+(semanticBusy&&!semanticPaused&&!mediaProcessing&&secondsPerFragment>0?Scout.Core.Personalization.Duration(Math.Max(0,fragmentTotal-fragmentDone)*secondsPerFragment):semanticBusy?"Calculando":"Sin tarea semántica activa")+"\nVelocidad semántica: "+(secondsPerFragment>0?(1/secondsPerFragment).ToString("F2")+" fragmentos/s":"Sin muestra"):"Semántica: sin tarea iniciada");
            panel.ActionHint.Text=!settings.SemanticEnabled?"La búsqueda por significado está desactivada en Preferencias.":indexingBusy?"Los lotes confirmados pueden indexarse mientras continúa la comprobación.":checkingSemanticProfile?"Verificando el perfil del modelo; no se están calculando embeddings.":"";
            panel.Issue.Text=semanticError.Length>0?semanticError:semanticWorker?.DeviceDescription.StartsWith("cpu",StringComparison.OrdinalIgnoreCase)==true?"Motor en CPU · dispositivo elegido: "+settings.SemanticDevice+". Máximo rendimiento no fuerza el uso de CUDA.":"";
            panel.Issue.Visibility=panel.Issue.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            progress.Visibility=semanticBusy||queryBusy||indexingBusy||applyingFileChanges||checkingSemanticProfile?Visibility.Visible:Visibility.Collapsed;progress.IsIndeterminate=queryBusy||checkingSemanticProfile||(semanticBusy&&semanticTotal==0)||(!semanticBusy&&!fileProgressPercent.HasValue);progress.Value=semanticBusy?(semanticTotal>0?Math.Clamp(100.0*semanticDone/semanticTotal,0,100):0):fileProgressPercent??0;
            pause.Visibility=stop.Visibility=semanticBusy?Visibility.Visible:Visibility.Collapsed;cancel.Visibility=queryBusy?Visibility.Visible:Visibility.Collapsed;retry.Visibility=verify.Visibility=settings.SemanticEnabled&&!semanticBusy&&!queryBusy?Visibility.Visible:Visibility.Collapsed;pause.IsEnabled=stop.IsEnabled=semanticBusy;pause.Content=semanticPaused?"Reanudar":"Pausar";cancel.IsEnabled=queryBusy;retry.IsEnabled=verify.IsEnabled=settings.SemanticEnabled&&!semanticBusy&&!queryBusy&&!checkingSemanticProfile;
        }
        timer.Tick+=(_,_)=>Refresh();Refresh();timer.Start();ShowInternalPage("Estado de Scout",panel,()=>{closed=true;timer.Stop();});
    }
}
