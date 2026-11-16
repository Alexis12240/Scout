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
        catch(Exception ex){semanticError=UiText.TranslateLabel("No se pudo verificar el motor: ")+ex.Message;}
        finally{engineScope.Dispose();checkingSemanticProfile=false;if(!semanticBusy&&!queryBusy)ReleaseWorker();}
    }
    static string SearchDuration(double? milliseconds)=>milliseconds.HasValue?milliseconds.Value.ToString("F1")+" ms":UiText.TranslateLabel("pendiente / no medida");
    static string BackendAdmissionReport()
    {
        var state=Scout.Core.BackendOrchestrator.Process.Snapshot;
        var budget=Scout.Core.ResourceGovernor.Process.WorkBudget;
        var lines=new System.Text.StringBuilder();
        lines.Append(UiText.Format($"Coordinación: {state.Active} unidades activas · {state.Waiting} esperando · {state.Failed} fallos · {state.Cancelled} cancelaciones · {state.Rejected} admisiones rechazadas"));
        lines.Append(UiText.Format($"\nPayload adicional reservado: {state.Reservations.MemoryBytes/1048576.0:F2}/{budget.MemoryBytes/1048576.0:F2} MiB · fondo {state.BackgroundActive}/{budget.MaxConcurrent}. No incluye memoria residente del modelo ni mide la cola física del disco."));
        foreach(var domain in state.Domains)
            lines.Append(UiText.Format($"\n{domain.Kind}: {domain.Active} activas · {domain.Waiting} esperando · {domain.Completed} terminadas · {domain.Failed} fallos · última espera {domain.LastQueueMilliseconds:F1} ms · ejecución {domain.LastRunMilliseconds:F1} ms")+
                (domain.LastFailureClass is null?"":UiText.TranslateLabel(" · último fallo: ")+domain.LastFailureClass));
        return lines.ToString();
    }
    string CoordinatorReport()
    {
        var lines=new System.Text.StringBuilder();
        if(pdfTextCoordinator is not null)
        {
            var pdf=pdfTextCoordinator.Snapshot;
            lines.Append(UiText.Format($"Texto PDF: {pdf.Active} activo · {pdf.Waiting} en cola · {pdf.Failed} fallos · {pdf.Cancelled} cancelaciones · {pdf.Rejected} rechazos\n"));
        }
        lines.Append(NtfsRuntimeSummary()+UiText.TranslateLabel(" · raíces verificadas ")+ntfsRuntime.Snapshot.VerifiedRoots+"/"+ntfsRuntime.Snapshot.NativeRoots+"\n");
        var health=coordinatorHealth.Capture(backgroundMaintenance.Snapshot);
        lines.Append(UiText.Format($"Salud conjunta: {health.Faulted} componentes con fallo pendiente; las actividades por componente pueden pertenecer a una misma operación física.\n"));
        foreach(var component in health.Coordinators.Components)
            lines.Append(UiText.Format($"{component.Component}: {component.State} · {component.Active} activas · {component.Succeeded} éxitos · {component.Failed} fallos históricos · {component.Recovered} recuperaciones · {component.Deferred} aplazadas")+
                (component.CurrentFailureClass is null?"":UiText.TranslateLabel(" · fallo pendiente: ")+component.CurrentFailureClass)+"\n");
        var maintenance=health.Maintenance;
        lines.Append(UiText.Format($"Supervisión de mantenimiento: {maintenance.Active} operaciones · {maintenance.Faulted} componentes pendientes de recuperación\n"));
        if(maintenance.CancellationFailureClass is {} closeFailure)lines.Append(UiText.TranslateLabel("Cancelación del mantenimiento: ")+closeFailure+"\n");
        foreach(var domain in maintenance.Domains)
        {
            var p=domain.Poll;
            lines.Append(UiText.Format($"{domain.Kind}: {domain.State} · bloqueo {domain.BlockReason} · {p.Started} ejecutados · {p.Advanced} con avance · {p.Failed} fallos · {p.Cancelled} cancelaciones · próxima revisión: {(p.NextAttempt==DateTimeOffset.MinValue?UiText.TranslateLabel("disponible"):p.NextAttempt.ToLocalTime().ToString("HH:mm:ss"))}")+
                (p.LastFailureClass is null?"":UiText.TranslateLabel(" · fallo pendiente: ")+p.LastFailureClass)+"\n");
        }
        lines.Append(UiText.TranslateLabel("Preferencias locales de consulta: ")+(settings.QueryLearningEnabled?UiText.TranslateLabel("activadas"):UiText.TranslateLabel("desactivadas"))+(queryAffinityError.Length==0?"":" · "+queryAffinityError)+"\n");
        var refresh=semanticRefreshPoll.Snapshot;
        lines.Append(UiText.Format($"Actualización de resultados semánticos: {refresh.Advanced} publicadas · {refresh.Failed} fallos · {(refresh.Active?UiText.TranslateLabel("leyendo índices"):UiText.TranslateLabel("en espera"))}")+(refresh.LastFailureClass is null?"":UiText.TranslateLabel(" · fallo pendiente: ")+refresh.LastFailureClass)+"\n");
        if(mediaRelocationMaintenance?.Snapshot is {} mediaRepair)
            lines.Append(UiText.Format($"Reubicación multimedia en segundo plano: {mediaRepair.Examined} ubicaciones revisadas · {mediaRepair.Relocated} almacenes reubicados · {mediaRepair.HashBytes/1048576.0:F1} MiB verificados · {mediaRepair.Deferred} continuaciones · {mediaRepair.Sweeps} revisiones terminadas\n"));
        if(semanticStore?.LastReconciliation is {} reconciliation)
            lines.Append(UiText.Format($"Reconciliación textual (última): {reconciliation.Examined} candidatas · {reconciliation.Pages} lotes · máximo {reconciliation.MaxPageSize}/128 · {reconciliation.Milliseconds:F1} ms · {(reconciliation.Cached?UiText.TranslateLabel("sin cambios"):reconciliation.Incremental?"incremental":UiText.TranslateLabel("revisión completa"))} · {reconciliation.DeferredPages} lotes aplazados\n"));
        if(semanticStore?.LastRelocation is {} relocation)
            lines.Append(UiText.Format($"Reubicación textual (última): {relocation.ExaminedCandidates} candidatas · {relocation.Pages} lotes · {relocation.MovedDocuments} reubicadas · {relocation.Milliseconds:F1} ms\n"));
        if(indexReady){var recovery=store.IntegrityRecovery;lines.Append(UiText.Format($"Integridad tras pérdida de eventos: {(recovery.Active?UiText.TranslateLabel("revisando"):UiText.TranslateLabel("última revisión"))} · {recovery.Checked} observadas · {recovery.Preserved} conservadas · {recovery.Invalidated} invalidadas en esa revisión · {recovery.Pages} lotes\n"));}
        if(indexReady&&Scout.Core.CrossDomainDispatcher.SnapshotFor(store.WorkGraphPath) is {} dispatch)
            lines.Append(UiText.Format($"Despacho entre dominios: {dispatch.Active} turnos activos · {dispatch.Waiting} esperando · {dispatch.MetadataActive} de metadatos · {dispatch.Granted} concedidos · {dispatch.Cancelled} cancelaciones · {dispatch.Rejected} rechazos\n"));
        if(modelSessions is not null)
        {
            var state=modelSessions.Snapshot;
            lines.Append(UiText.Format($"Vida del modelo: {(state.Loaded?1:0)} sesión cargada · {state.Waiting} esperando · {state.Created} creadas · {state.Retired} retiradas · {state.Failed} fallos · retiro en curso: {(state.Retiring?UiText.TranslateLabel("sí"):"no")}"));
        }
        if(catalogCoordinator is not null)
        {
            var state=catalogCoordinator.Snapshot;
            lines.Append(UiText.Format($"Catálogo · generación {state.Generation}: {state.Active} activas · {state.Queued} en cola · {state.Failed} fallos · {state.Cancelled} cancelaciones · {state.Rejected} rechazos"));
        }
        if(maintenanceCoordinator is not null)
        {
            var state=maintenanceCoordinator.Snapshot;
            lines.Append(UiText.Format($"\nReconciliación: {(state.Active?1:0)} activa · {state.Queued} en cola · {state.ConfirmedRoots} confirmaciones de raíz · {state.Failed} fallos · {state.Cancelled} cancelaciones"));
        }
        if(semanticWorker is not null)
        {
            var state=semanticWorker.Coordination;
            lines.Append(UiText.Format($"\nInferencia: {state.Active} activa · {state.Waiting} esperando · {state.BufferedBytes/1048576.0:F2} MiB de payload en admisión · {state.Failed} fallos · {state.Cancelled} cancelaciones · {state.Rejected} rechazos"));
        }
        return lines.ToString();
    }
    string ShortcutReport()
    {
        var fallback=Scout.Core.Hotkeys.Describe(settings.HotkeyModifiers,settings.HotkeyKey,UiText.Language);
        var state=hotkeyAvailable?UiText.TranslateLabel("activo"):UiText.TranslateLabel("no disponible");
        if(keyBridgeActive)return UiText.Get("Shortcut.Bridge",fallback,state)+"\n"+KeyBridgeHealthReport;
        return windowsKey?.IsRunning==true?UiText.Format($"Principal: Windows (hilo dedicado activo; recepción no certificada)\nAlternativo: {fallback} ({state})\n{windowsKey.Report}"):UiText.Format($"Principal: {fallback} ({state})\nWindows sola: desactivada / no disponible");
    }
    void ShowDiagnostics()
    {
        var panel=new StatusView();
        var summary=panel.Phase;var progress=panel.Progress;var buttons=panel.Actions;var detail=panel.Technical;
        Button Add(string label,Action run){var button=new Button{Content=UiText.TranslateLabel(label)};button.Click+=(_,_)=>run();buttons.Children.Add(button);return button;}
        var pause=Add(UiText.TranslateLabel("Pausar"),()=>{if(semanticBusy)ToggleSemanticPause();});var stop=Add(UiText.TranslateLabel("Detener tarea"),StopSemanticIndexing);var cancel=Add(UiText.TranslateLabel("Cancelar consulta"),()=>{InvalidateSearch();queryCancellation?.Cancel();});
        var retry=Add(UiText.TranslateLabel("Indexar / reanudar"),async()=>await IndexSemantic());
        var verify=Add(UiText.TranslateLabel("Verificar motor"),async()=>await VerifySemanticProfile());
        var retryMaintenance=Add(UiText.TranslateLabel("Reintentar mantenimiento"),RetryBackgroundMaintenance);
        Add(UiText.TranslateLabel("Archivos pendientes"),async()=>
        {
            if(!await EnsureIndexReady())return;
            var view=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Text=UiText.TranslateLabel("Consultando archivos y motivos…")};
            ShowInternalPage(UiText.TranslateLabel("Archivos pendientes y motivos"),view);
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
                return UiText.TranslateLabel("COMPROBACIÓN ACTUAL / ÚLTIMA\n")+(files.Length>0?files:UiText.TranslateLabel("Sin errores registrados en esta comprobación."))+UiText.TranslateLabel("\n\nMULTIMEDIA Y TEXTO APLAZADOS\n")+(jobs.Length>0?jobs:UiText.TranslateLabel("Sin errores aplazados registrados."))+UiText.TranslateLabel("\n\nExcluidas de la comprobación: ")+store.ScanExcluded+UiText.TranslateLabel(" entradas (archivos o carpetas; no cuenta su contenido). Las exclusiones no son errores.");
            });
            view.Text=report;
            }
            catch(Exception ex){view.Text=UiText.TranslateLabel("No se pudo consultar la lista: ")+ex.Message;}
        });
        string gpu=UiText.TranslateLabel("Tarjetas: consultando…"),local=UiText.TranslateLabel("Índice local: consultando…"),stored=UiText.TranslateLabel("Índice semántico: consultando…");bool gpuRead=false,closed=false;
        string tree=UiText.TranslateLabel("Árbol de procesos: sin muestra"),treeMemory=UiText.TranslateLabel("Pendiente de muestreo");int? treePid=null;bool sampling=false;DateTime sampleTime=DateTime.MinValue;
        async Task ReadGpu()
        {
            try{var value=await Task.Run(ProcessDiagnostics.Gpus);if(!closed)gpu=value;}
            catch(Exception ex){if(!closed)gpu=UiText.TranslateLabel("No disponible")+" · "+ex.GetType().Name;}
        }
        async void Sample()
        {
            if(sampling||closed||DateTime.UtcNow-sampleTime<TimeSpan.FromSeconds(5))return;sampling=true;var pid=semanticWorker?.ProcessId;
            try
            {
                if(!gpuRead){gpuRead=true;_=ReadGpu();}
                if(!await EnsureIndexReady())return;
                retainedRepairCount=await Task.Run(store.RetainedRepairCount);
                var names=await Task.Run(store.State);local=UiText.Format($"Índice local: {names.Names:N0} nombres · {names.ContentReady:N0} archivos comprobados para contenido · {names.Pending:N0} pendientes de extraer/comprobar");
                var persistent=DiagnosticVectors;
                if(persistent is null)stored=UiText.TranslateLabel("Perfil del motor pendiente de verificar. Usa Verificar motor para consultar su índice guardado sin generar embeddings. Este estado no significa que esté vacío.");
                else
                {
                    var state=await Task.Run(()=>persistent.State());
                    stored=UiText.Format($"Índice guardado del motor elegido: {state.Documents:N0} documentos almacenados · {state.Chunks:N0} fragmentos completos · {state.Pending:N0} fragmentos reanudables");
                    if(semanticVerifiedProfile is {} profile&&semanticStoreKey==CurrentEngineOptions.Key)
                    {
                        var documents=await Task.Run(store.Documents);var current=await Task.Run(()=>persistent.CurrentPaths(documents,profile));
                        stored+=UiText.Format($"\nSignificado vigente para el texto registrado: {Percentage(current.Count,documents.Count)} documentos · {documents.Count-current.Count:N0} pendientes de actualizar. El acceso se comprueba al buscar.");
                    }
                    else stored+=UiText.TranslateLabel("\nVigencia respecto al texto actual: pendiente de verificar el perfil.");
                }
                if(pid.HasValue)
                {
                    var sample=await Task.Run(()=>ProcessDiagnostics.OwnTree(pid.Value));tree=sample.Details;
                    treeMemory=sample.MemoryBytes.HasValue?$"{sample.MemoryBytes.Value/1048576.0:F0} MB ({(sample.Complete?UiText.TranslateLabel("muestra puntual"):UiText.TranslateLabel("muestra parcial"))}, {DateTime.Now:T})":UiText.TranslateLabel("No disponible");
                }
                else{tree=UiText.TranslateLabel("Worker descargado: no hay proceso de modelo activo");treeMemory=UiText.TranslateLabel("Sin proceso activo");}
                treePid=pid;sampleTime=DateTime.UtcNow;
            }
            catch(Exception ex){stored=UiText.TranslateLabel("No se pudo leer el estado persistente: ")+ex.Message;}
            finally{sampling=false;}
        }
        string Report()=>UiText.Get("Diagnostics.OriginalNotice")+"\n"+UiText.TranslateLabel("Gestor de recursos: ")+Scout.Core.ResourceGovernor.Process.Policy.Reason+UiText.TranslateLabel(" · lotes <= ")+Scout.Core.ResourceGovernor.Process.Policy.BatchSize+UiText.TranslateLabel(" · admisión de fondo <= ")+Scout.Core.ResourceGovernor.Process.Policy.BackgroundParallelism+UiText.TranslateLabel(" · presupuestos propios de lectura/escritura ")+Scout.Core.ResourceGovernor.Process.Policy.ReadBytesPerSecond/1048576+"/"+Scout.Core.ResourceGovernor.Process.Policy.WriteBytesPerSecond/1048576+UiText.TranslateLabel(" MiB/s (no son cuotas del dispositivo)\n")+BackendAdmissionReport()+"\n"+CoordinatorReport()+"\n"+BuildIdentity.Report+"\n"+RenderRecovery.Status+"\n"+StartupReport()+"\n"+QueryRetrievalReport()+"\n"+SearchObservabilityReport()+"\n"+local+"\n"+stored+UiText.TranslateLabel("\nEntradas en índice local: ")+indexCount+UiText.TranslateLabel("\nEstado de archivos: ")+indexPhase+UiText.TranslateLabel("\nÚltima búsqueda hasta asignar lista (")+UiText.TranslateLabel(searchTimingScope)+UiText.TranslateLabel("): primeros resultados ")+SearchDuration(searchFirstMs)+UiText.TranslateLabel(" · primer archivo local ")+SearchDuration(searchLocalFirstMs)+UiText.TranslateLabel(" · completa ")+SearchDuration(searchCompleteMs)+"\n"+ShortcutReport()+UiText.TranslateLabel("\nAplicaciones detectadas: ")+apps.Count+UiText.TranslateLabel("\nÚltima revisión de apps: ")+lastAppScan.ToLocalTime().ToString("T")+UiText.TranslateLabel("\nError de apps: ")+appDiscoveryError+"\nUI: "+resultPublications+UiText.TranslateLabel(" publicaciones · ")+resultChanges+UiText.TranslateLabel(" con cambios · ")+previewCardBuilds+UiText.TranslateLabel(" fichas construidas · ")+backdropApplications+UiText.TranslateLabel(" aplicaciones del fondo")+UiText.TranslateLabel("\nCristal: ")+backdropStatus+UiText.TranslateLabel("\nIdentidad de Windows: ")+shellIdentityStatus+"\n\n"+SemanticDetails(treePid==semanticWorker?.ProcessId?treeMemory:UiText.TranslateLabel("Actualizando muestra…"))+"\n\n"+gpu+"\n\n"+(treePid==semanticWorker?.ProcessId?tree:UiText.TranslateLabel("Actualizando muestra de procesos…"));
        Add(UiText.TranslateLabel("Copiar diagnóstico"),()=>{try{Clipboard.SetText(Report());}catch(Exception ex){Notify(ex.Message);}});
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        void Refresh()
        {
            retryMaintenance.IsEnabled=backgroundMaintenance.Snapshot.Faulted>0&&!catalogConfigurationChanging&&!exiting;
            Sample();if(panel.TechnicalDetails.IsExpanded){var report=Report();
            if(detail.Text!=report){var selection=detail.SelectionStart;var length=detail.SelectionLength;var scroll=detail.VerticalOffset;detail.Text=report;detail.Select(Math.Min(selection,detail.Text.Length),Math.Min(length,Math.Max(0,detail.Text.Length-selection)));detail.ScrollToVerticalOffset(scroll);}}
            var activities=new System.Collections.Generic.List<string>();
            if(indexingBusy)activities.Add(UiText.TranslateLabel("Comprobando archivos y contenido"));else if(applyingFileChanges)activities.Add(UiText.TranslateLabel("Aplicando cambios de archivos"));
            if(queryBusy)activities.Add(UiText.TranslateLabel("Consulta semántica activa"));
            if(semanticBusy)activities.Add(semanticPaused?UiText.TranslateLabel("Indexación semántica pausada"):UiText.TranslateLabel("Indexación semántica activa"));
            if(!semanticBusy&&automaticSemanticRequested&&!settings.SemanticAutomaticPaused&&!automaticSemanticFailed)activities.Add(automaticWork.NextAttempt is {} next&&next>DateTimeOffset.UtcNow?UiText.Format($"Reintento semántico programado: {next.ToLocalTime():HH:mm:ss}"):UiText.TranslateLabel("Siguiente lote semántico pendiente"));
            if(checkingSemanticProfile)activities.Add(UiText.TranslateLabel("Verificando el motor y su índice guardado"));
            summary.Text=activities.Count>0?string.Join(" · ",activities):semanticError.Length>0?UiText.TranslateLabel("La última tarea terminó con un error; puedes reintentar"):UiText.TranslateLabel("Sin tareas activas · los índices guardados siguen disponibles");
            panel.FileState.Text=local.Replace("Índice local: ","")+"\n"+UiText.TranslateLabel(indexPhase)+UiText.Format($" · {store.ScanExcluded:N0} entradas excluidas (archivos/carpetas)")+"\n"+UiText.TranslateLabel(pdfTextStatus);
            panel.SemanticState.Text=stored.Replace("Índice guardado: ","")+"\n"+((semanticBusy||semanticTotal>0)?SemanticPercentages()+"\n"+semanticStatus:checkingSemanticProfile?UiText.TranslateLabel("Verificando perfil; sin generar embeddings"):UiText.TranslateLabel("Sin indexación semántica en curso"))+"\n"+AutomaticSummary();
            panel.MultimediaState.Text=NativeMediaSummary()+(nativeMediaWarning.Length>0?"\n"+nativeMediaWarning:"");
            panel.Availability.Text=UiText.Get(indexReady?"Status.Available":"Status.Preparing");
            panel.EngineState.Text=UiText.TranslateLabel("Motor: ")+((semanticWorker?.Options.Native??CurrentEngineOptions.Native)?"llama.cpp Q8 · experimental":"PyTorch FP32")+"\n"+(semanticWorker?.DeviceDescription??UiText.TranslateLabel("Sin proceso activo"))+UiText.TranslateLabel("\nModo: ")+UiText.TranslateLabel(settings.SemanticMode)+UiText.TranslateLabel("\nRAM del árbol: ")+(treePid==semanticWorker?.ProcessId?treeMemory:UiText.TranslateLabel("Actualizando…"));
            panel.Timing.Text=(indexingBusy?UiText.TranslateLabel("Barrido de archivos: ")+Scout.Core.Personalization.Duration(fileScanElapsed.Elapsed.TotalSeconds)+"\n":"")+(semanticBusy||semanticElapsed.ElapsedTicks>0?UiText.TranslateLabel("Semántica")+(semanticBusy?"":UiText.TranslateLabel(" (última tarea)"))+": "+Scout.Core.Personalization.Duration(semanticElapsed.Elapsed.TotalSeconds)+UiText.TranslateLabel("\nRestante de texto: ")+(semanticBusy&&!semanticPaused&&!mediaProcessing&&secondsPerFragment>0?Scout.Core.Personalization.Duration(Math.Max(0,fragmentTotal-fragmentDone)*secondsPerFragment):semanticBusy?UiText.TranslateLabel("Calculando"):UiText.TranslateLabel("Sin tarea semántica activa"))+UiText.TranslateLabel("\nVelocidad semántica: ")+(secondsPerFragment>0?(1/secondsPerFragment).ToString("F2")+UiText.TranslateLabel(" fragmentos/s"):UiText.TranslateLabel("Sin muestra")):UiText.TranslateLabel("Semántica: sin tarea iniciada"));
            panel.ActionHint.Text=!settings.SemanticEnabled?UiText.TranslateLabel("La búsqueda por significado está desactivada en Preferencias."):indexingBusy?UiText.TranslateLabel("Los lotes confirmados pueden indexarse mientras continúa la comprobación."):checkingSemanticProfile?UiText.TranslateLabel("Verificando el perfil del modelo; no se están calculando embeddings."):"";
            panel.Issue.Text=semanticError.Length>0?semanticError:semanticWorker?.DeviceDescription.StartsWith("cpu",StringComparison.OrdinalIgnoreCase)==true?UiText.TranslateLabel("Motor en CPU · dispositivo elegido: ")+settings.SemanticDevice+UiText.TranslateLabel(". Máximo rendimiento no fuerza el uso de CUDA."):"";
            panel.Issue.Visibility=panel.Issue.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            progress.Visibility=semanticBusy||queryBusy||indexingBusy||applyingFileChanges||checkingSemanticProfile?Visibility.Visible:Visibility.Collapsed;progress.IsIndeterminate=queryBusy||checkingSemanticProfile||(semanticBusy&&semanticTotal==0)||(!semanticBusy&&!fileProgressPercent.HasValue);progress.Value=semanticBusy?(semanticTotal>0?Math.Clamp(100.0*semanticDone/semanticTotal,0,100):0):fileProgressPercent??0;
            pause.Visibility=stop.Visibility=semanticBusy?Visibility.Visible:Visibility.Collapsed;cancel.Visibility=queryBusy?Visibility.Visible:Visibility.Collapsed;retry.Visibility=verify.Visibility=settings.SemanticEnabled&&!semanticBusy&&!queryBusy?Visibility.Visible:Visibility.Collapsed;pause.IsEnabled=stop.IsEnabled=semanticBusy;pause.Content=semanticPaused?UiText.TranslateLabel("Reanudar"):UiText.TranslateLabel("Pausar");cancel.IsEnabled=queryBusy;retry.IsEnabled=verify.IsEnabled=settings.SemanticEnabled&&!semanticBusy&&!queryBusy&&!checkingSemanticProfile;
        }
        timer.Tick+=(_,_)=>Refresh();Refresh();timer.Start();ShowInternalPage(UiText.TranslateLabel("Estado de Scout"),panel,()=>{closed=true;timer.Stop();});
    }
}
