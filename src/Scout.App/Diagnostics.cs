using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Threading.Tasks;
using Scout.Core;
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
        catch(Exception ex){semanticError=UiText.Get(UiStrings.Surface94)+ex.Message;}
        finally{engineScope.Dispose();checkingSemanticProfile=false;if(!semanticBusy&&!queryBusy)ReleaseWorker();}
    }
    static string SearchDuration(double? milliseconds)=>milliseconds.HasValue?milliseconds.Value.ToString("F1")+" ms":UiText.Get(UiStrings.Surface95);
    static string BackendAdmissionReport()
    {
        var state=Scout.Core.BackendOrchestrator.Process.Snapshot;
        var budget=Scout.Core.ResourceGovernor.Process.WorkBudget;
        var lines=new System.Text.StringBuilder();
        lines.Append(UiText.Get(UiStrings.DiagnosticsTemplate0,state.Active,state.Waiting,state.Failed,state.Cancelled,state.Rejected));
        lines.Append(UiText.Get(UiStrings.DiagnosticsTemplate1,state.Reservations.MemoryBytes/1048576.0,budget.MemoryBytes/1048576.0,state.BackgroundActive,budget.MaxConcurrent));
        foreach(var domain in state.Domains)
            lines.Append(UiText.Get(UiStrings.DiagnosticsTemplate2,domain.Kind,domain.Active,domain.Waiting,domain.Completed,domain.Failed,domain.LastQueueMilliseconds,domain.LastRunMilliseconds)+
                (domain.LastFailureClass is null?"":UiText.Get(UiStrings.Remaining52)+domain.LastFailureClass));
        return lines.ToString();
    }
    string CoordinatorReport()
    {
        var lines=new System.Text.StringBuilder();
        if(pdfTextCoordinator is not null)
        {
            var pdf=pdfTextCoordinator.Snapshot;
            lines.Append(UiText.Get(UiStrings.DiagnosticsTemplate3,pdf.Active,pdf.Waiting,pdf.Failed,pdf.Cancelled,pdf.Rejected));
        }
        lines.Append(NtfsRuntimeSummary()+UiText.Get(UiStrings.Remaining54)+ntfsRuntime.Snapshot.VerifiedRoots+"/"+ntfsRuntime.Snapshot.NativeRoots+"\n");
        var health=coordinatorHealth.Capture(backgroundMaintenance.Snapshot);
        lines.Append(UiText.Get(UiStrings.DiagnosticsTemplate4,health.Faulted));
        foreach(var component in health.Coordinators.Components)
            lines.Append(UiText.Get(UiStrings.DiagnosticsTemplate5,component.Component,component.State,component.Active,component.Succeeded,component.Failed,component.Recovered,component.Deferred)+
                (component.CurrentFailureClass is null?"":UiText.Get(UiStrings.Remaining53)+component.CurrentFailureClass)+"\n");
        var maintenance=health.Maintenance;
        lines.Append(UiText.Get(UiStrings.DiagnosticsTemplate6,maintenance.Active,maintenance.Faulted));
        if(maintenance.CancellationFailureClass is {} closeFailure)lines.Append(UiText.Get(UiStrings.Remaining55)+closeFailure+"\n");
        foreach(var domain in maintenance.Domains)
        {
            var p=domain.Poll;
            lines.Append(UiText.Get(UiStrings.DiagnosticsTemplate7,domain.Kind,domain.State,domain.BlockReason,p.Started,p.Advanced,p.Failed,p.Cancelled,(p.NextAttempt==DateTimeOffset.MinValue?UiText.Get(UiStrings.DiagnosticsLabel18):p.NextAttempt.ToLocalTime().ToString("HH:mm:ss")))+
                (p.LastFailureClass is null?"":UiText.Get(UiStrings.Remaining53)+p.LastFailureClass)+"\n");
        }
        lines.Append(UiText.Get(UiStrings.Remaining56)+(settings.QueryLearningEnabled?UiText.Get(UiStrings.Remaining50):UiText.Get(UiStrings.Remaining51))+(queryAffinityError.Length==0?"":" · "+queryAffinityError)+"\n");
        var refresh=semanticRefreshPoll.Snapshot;
        lines.Append(UiText.Get(UiStrings.DiagnosticsTemplate8,refresh.Advanced,refresh.Failed,(refresh.Active?UiText.Get(UiStrings.DiagnosticsLabel19):UiText.Get(UiStrings.DiagnosticsLabel20)))+(refresh.LastFailureClass is null?"":UiText.Get(UiStrings.Remaining53)+refresh.LastFailureClass)+"\n");
        if(mediaRelocationMaintenance?.Snapshot is {} mediaRepair)
            lines.Append(UiText.Get(UiStrings.DiagnosticsTemplate9,mediaRepair.Examined,mediaRepair.Relocated,mediaRepair.HashBytes/1048576.0,mediaRepair.Deferred,mediaRepair.Sweeps));
        if(semanticStore?.LastReconciliation is {} reconciliation)
            lines.Append(UiText.Get(UiStrings.DiagnosticsTemplate10,reconciliation.Examined,reconciliation.Pages,reconciliation.MaxPageSize,reconciliation.Milliseconds,(reconciliation.Cached?UiText.Get(UiStrings.DiagnosticsLabel21):reconciliation.Incremental?"incremental":UiText.Get(UiStrings.DiagnosticsLabel22)),reconciliation.DeferredPages));
        if(semanticStore?.LastRelocation is {} relocation)
            lines.Append(UiText.Get(UiStrings.DiagnosticsTemplate11,relocation.ExaminedCandidates,relocation.Pages,relocation.MovedDocuments,relocation.Milliseconds));
        if(indexReady){var recovery=store.IntegrityRecovery;lines.Append(UiText.Get(UiStrings.DiagnosticsTemplate12,(recovery.Active?UiText.Get(UiStrings.DiagnosticsLabel23):UiText.Get(UiStrings.DiagnosticsLabel24)),recovery.Checked,recovery.Preserved,recovery.Invalidated,recovery.Pages));}
        if(indexReady&&Scout.Core.CrossDomainDispatcher.SnapshotFor(store.WorkGraphPath) is {} dispatch)
            lines.Append(UiText.Get(UiStrings.DiagnosticsTemplate13,dispatch.Active,dispatch.Waiting,dispatch.MetadataActive,dispatch.Granted,dispatch.Cancelled,dispatch.Rejected));
        if(modelSessions is not null)
        {
            var state=modelSessions.Snapshot;
            lines.Append(UiText.Get(UiStrings.DiagnosticsTemplate14,(state.Loaded?1:0),state.Waiting,state.Created,state.Retired,state.Failed,(state.Retiring?UiText.Get(UiStrings.DiagnosticsLabel25):"no")));
        }
        if(catalogCoordinator is not null)
        {
            var state=catalogCoordinator.Snapshot;
            lines.Append(UiText.Get(UiStrings.DiagnosticsTemplate15,state.Generation,state.Active,state.Queued,state.Failed,state.Cancelled,state.Rejected));
        }
        if(maintenanceCoordinator is not null)
        {
            var state=maintenanceCoordinator.Snapshot;
            lines.Append(UiText.Get(UiStrings.DiagnosticsTemplate16,(state.Active?1:0),state.Queued,state.ConfirmedRoots,state.Failed,state.Cancelled));
        }
        if(semanticWorker is not null)
        {
            var state=semanticWorker.Coordination;
            lines.Append(UiText.Get(UiStrings.DiagnosticsTemplate17,state.Active,state.Waiting,state.BufferedBytes/1048576.0,state.Failed,state.Cancelled,state.Rejected));
        }
        return lines.ToString();
    }
    string ShortcutReport()
    {
        var fallback=Scout.Core.Hotkeys.Describe(settings.HotkeyModifiers,settings.HotkeyKey,UiText.Language);
        var state=hotkeyAvailable?UiText.Get(UiStrings.Remaining49):UiText.Get(UiStrings.Surface2);
        if(keyBridgeActive)return UiText.Get("Shortcut.Bridge",fallback,state)+"\n"+KeyBridgeHealthReport;
        return windowsKey?.IsRunning==true?UiText.Get(UiStrings.Remaining67,fallback,state,windowsKey.Report):UiText.Get(UiStrings.Remaining68,fallback,state);
    }
    void ShowDiagnostics()
    {
        var panel=new StatusView();
        var summary=panel.Phase;var progress=panel.Progress;var buttons=panel.Actions;var detail=panel.Technical;
        Button Add(string label,Action run){var button=new Button{Content=UiText.TranslateLabel(label)};button.Click+=(_,_)=>run();buttons.Children.Add(button);return button;}
        var pause=Add(UiText.Get(UiStrings.Surface83),()=>{if(semanticBusy)ToggleSemanticPause();});var stop=Add(UiText.Get(UiStrings.Surface85),StopSemanticIndexing);var cancel=Add(UiText.Get(UiStrings.Surface86),()=>{InvalidateSearch();queryCancellation?.Cancel();});
        var retry=Add(UiText.Get(UiStrings.Surface87),async()=>await IndexSemantic());
        var verify=Add(UiText.Get(UiStrings.Surface88),async()=>await VerifySemanticProfile());
        var retryMaintenance=Add(UiText.Get(UiStrings.Surface89),RetryBackgroundMaintenance);
        Add(UiText.Get(UiStrings.Surface90),async()=>
        {
            if(!await EnsureIndexReady())return;
            var view=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Text=UiText.Get(UiStrings.Surface91)};
            ShowInternalPage(UiText.Get(UiStrings.Surface92),view);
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
                return UiText.Get(UiStrings.Remaining72)+(files.Length>0?files:UiText.Get(UiStrings.Surface96))+UiText.Get(UiStrings.Remaining73)+(jobs.Length>0?jobs:UiText.Get(UiStrings.Surface97))+UiText.Get(UiStrings.Remaining74)+store.ScanExcluded+UiText.Get(UiStrings.Remaining75);
            });
            view.Text=report;
            }
            catch(Exception ex){view.Text=UiText.Get(UiStrings.Surface98)+ex.Message;}
        });
        string gpu=UiText.Get(UiStrings.Surface99),local=UiText.Get(UiStrings.Surface100),stored=UiText.Get(UiStrings.Surface101);bool gpuRead=false,closed=false;
        string tree=UiText.Get(UiStrings.Surface102),treeMemory=UiText.Get(UiStrings.Surface103);int? treePid=null;bool sampling=false;DateTime sampleTime=DateTime.MinValue;
        async Task ReadGpu()
        {
            try{var value=await Task.Run(ProcessDiagnostics.Gpus);if(!closed)gpu=value;}
            catch(Exception ex){if(!closed)gpu=UiText.Get(UiStrings.StorageUnknown)+" · "+ex.GetType().Name;}
        }
        async void Sample()
        {
            if(sampling||closed||DateTime.UtcNow-sampleTime<TimeSpan.FromSeconds(5))return;sampling=true;var pid=semanticWorker?.ProcessId;
            try
            {
                if(!gpuRead){gpuRead=true;_=ReadGpu();}
                if(!await EnsureIndexReady())return;
                retainedRepairCount=await Task.Run(store.RetainedRepairCount);
                var names=await Task.Run(store.State);local=UiText.Get(UiStrings.Surface104,names.Names,names.ContentReady,names.Pending);
                var persistent=DiagnosticVectors;
                if(persistent is null)stored=UiText.Get(UiStrings.Surface105);
                else
                {
                    var state=await Task.Run(()=>persistent.State());
                    stored=UiText.Get(UiStrings.Surface106,state.Documents,state.Chunks,state.Pending);
                    if(semanticVerifiedProfile is {} profile&&semanticStoreKey==CurrentEngineOptions.Key)
                    {
                        var documents=await Task.Run(store.Documents);var current=await Task.Run(()=>persistent.CurrentPaths(documents,profile));
                        stored+=UiText.Get(UiStrings.Extra59,Percentage(current.Count,documents.Count),documents.Count-current.Count);
                    }
                    else stored+=UiText.Get(UiStrings.Extra60);
                }
                if(pid.HasValue)
                {
                    var sample=await Task.Run(()=>ProcessDiagnostics.OwnTree(pid.Value));tree=sample.Details;
                    treeMemory=sample.MemoryBytes.HasValue?$"{sample.MemoryBytes.Value/1048576.0:F0} MB ({(sample.Complete?UiText.Get(UiStrings.Surface107):UiText.Get(UiStrings.Surface108))}, {DateTime.Now:T})":UiText.Get(UiStrings.StorageUnknown);
                }
                else{tree=UiText.Get(UiStrings.Surface110);treeMemory=UiText.Get(UiStrings.Surface111);}
                treePid=pid;sampleTime=DateTime.UtcNow;
            }
            catch(Exception ex){stored=UiText.Get(UiStrings.Surface112)+ex.Message;}
            finally{sampling=false;}
        }
        string Report()=>UiText.Get("Diagnostics.OriginalNotice")+"\n"+UiText.Get(UiStrings.Remaining57)+Scout.Core.ResourceGovernor.Process.Policy.Reason+UiText.Get(UiStrings.Remaining58)+Scout.Core.ResourceGovernor.Process.Policy.BatchSize+UiText.Get(UiStrings.Remaining59)+Scout.Core.ResourceGovernor.Process.Policy.BackgroundParallelism+UiText.Get(UiStrings.Remaining60)+Scout.Core.ResourceGovernor.Process.Policy.ReadBytesPerSecond/1048576+"/"+Scout.Core.ResourceGovernor.Process.Policy.WriteBytesPerSecond/1048576+UiText.Get(UiStrings.Remaining76)+BackendAdmissionReport()+"\n"+CoordinatorReport()+"\n"+BuildIdentity.Report+"\n"+RenderRecovery.Status+"\n"+StartupReport()+"\n"+QueryRetrievalReport()+"\n"+SearchObservabilityReport()+"\n"+local+"\n"+stored+UiText.Get(UiStrings.Remaining77)+indexCount+UiText.Get(UiStrings.Remaining78)+indexPhase+UiText.Get(UiStrings.Remaining79)+UiText.TranslateLabel(searchTimingScope)+UiText.Get(UiStrings.Remaining80)+SearchDuration(searchFirstMs)+UiText.Get(UiStrings.Remaining81)+SearchDuration(searchLocalFirstMs)+UiText.Get(UiStrings.Remaining82)+SearchDuration(searchCompleteMs)+"\n"+ShortcutReport()+UiText.Get(UiStrings.Remaining83)+apps.Count+UiText.Get(UiStrings.Remaining84)+lastAppScan.ToLocalTime().ToString("T")+UiText.Get(UiStrings.Remaining85)+appDiscoveryError+"\nUI: "+resultPublications+UiText.Get(UiStrings.Remaining61)+resultChanges+UiText.Get(UiStrings.Remaining62)+previewCardBuilds+UiText.Get(UiStrings.Remaining63)+backdropApplications+UiText.Get(UiStrings.Remaining64)+UiText.Get(UiStrings.Remaining86)+backdropStatus+UiText.Get(UiStrings.Remaining87)+shellIdentityStatus+"\n\n"+SemanticDetails(treePid==semanticWorker?.ProcessId?treeMemory:UiText.Get(UiStrings.Remaining65))+"\n\n"+gpu+"\n\n"+(treePid==semanticWorker?.ProcessId?tree:UiText.Get(UiStrings.Remaining66));
        Add(UiText.Get(UiStrings.Surface93),()=>{try{Clipboard.SetText(Report());}catch(Exception ex){Notify(ex.Message);}});
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        void Refresh()
        {
            retryMaintenance.IsEnabled=backgroundMaintenance.Snapshot.Faulted>0&&!catalogConfigurationChanging&&!exiting;
            Sample();if(panel.TechnicalDetails.IsExpanded){var report=Report();
            if(detail.Text!=report){var selection=detail.SelectionStart;var length=detail.SelectionLength;var scroll=detail.VerticalOffset;detail.Text=report;detail.Select(Math.Min(selection,detail.Text.Length),Math.Min(length,Math.Max(0,detail.Text.Length-selection)));detail.ScrollToVerticalOffset(scroll);}}
            var activities=new System.Collections.Generic.List<string>();
            if(indexingBusy)activities.Add(UiText.Get(UiStrings.Extra1));else if(applyingFileChanges)activities.Add(UiText.Get(UiStrings.Surface136));
            if(queryBusy)activities.Add(UiText.Get(UiStrings.Extra2));
            if(semanticBusy)activities.Add(semanticPaused?UiText.Get(UiStrings.Extra3):UiText.Get(UiStrings.Extra4));
            if(!semanticBusy&&automaticSemanticRequested&&!settings.SemanticAutomaticPaused&&!automaticSemanticFailed)activities.Add(automaticWork.NextAttempt is {} next&&next>DateTimeOffset.UtcNow?UiText.Get(UiStrings.Extra9,next.ToLocalTime()):UiText.Get(UiStrings.Extra5));
            if(checkingSemanticProfile)activities.Add(UiText.Get(UiStrings.Extra6));
            summary.Text=activities.Count>0?string.Join(" · ",activities):semanticError.Length>0?UiText.Get(UiStrings.Extra7):UiText.Get(UiStrings.Extra8);
            panel.FileState.Text=local.Replace("Índice local: ","")+"\n"+UiText.TranslateLabel(indexPhase)+UiText.Get(UiStrings.Surface134,store.ScanExcluded)+"\n"+UiText.TranslateLabel(pdfTextStatus);
            panel.SemanticState.Text=stored.Replace("Índice guardado: ","")+"\n"+((semanticBusy||semanticTotal>0)?SemanticPercentages()+"\n"+semanticStatus:checkingSemanticProfile?UiText.Get(UiStrings.Surface114):UiText.Get(UiStrings.Surface115))+"\n"+AutomaticSummary();
            panel.MultimediaState.Text=NativeMediaSummary()+(nativeMediaWarning.Length>0?"\n"+nativeMediaWarning:"");
            panel.Availability.Text=UiText.Get(indexReady?"Status.Available":"Status.Preparing");
            panel.EngineState.Text=UiText.Get(UiStrings.Surface116)+((semanticWorker?.Options.Native??CurrentEngineOptions.Native)?"llama.cpp Q8 · experimental":"PyTorch FP32")+"\n"+(semanticWorker?.DeviceDescription??UiText.Get(UiStrings.Surface111))+UiText.Get(UiStrings.Extra61)+UiText.TranslateLabel(settings.SemanticMode)+UiText.Get(UiStrings.Extra62)+(treePid==semanticWorker?.ProcessId?treeMemory:UiText.Get(UiStrings.Surface113));
            panel.Timing.Text=(indexingBusy?UiText.Get(UiStrings.Surface119)+Scout.Core.Personalization.Duration(fileScanElapsed.Elapsed.TotalSeconds)+"\n":"")+(semanticBusy||semanticElapsed.ElapsedTicks>0?UiText.Get(UiStrings.ModeSemantic)+(semanticBusy?"":UiText.Get(UiStrings.Surface121))+": "+Scout.Core.Personalization.Duration(semanticElapsed.Elapsed.TotalSeconds)+UiText.Get(UiStrings.Extra63)+(semanticBusy&&!semanticPaused&&!mediaProcessing&&secondsPerFragment>0?Scout.Core.Personalization.Duration(Math.Max(0,fragmentTotal-fragmentDone)*secondsPerFragment):semanticBusy?UiText.Get(UiStrings.Surface123):UiText.Get(UiStrings.Surface124))+UiText.Get(UiStrings.Extra64)+(secondsPerFragment>0?(1/secondsPerFragment).ToString("F2")+UiText.Get(UiStrings.Surface126):UiText.Get(UiStrings.Surface127)):UiText.Get(UiStrings.Surface128));
            panel.ActionHint.Text=!settings.SemanticEnabled?UiText.Get(UiStrings.Surface129):indexingBusy?UiText.Get(UiStrings.Surface130):checkingSemanticProfile?UiText.Get(UiStrings.Surface131):"";
            panel.Issue.Text=semanticError.Length>0?semanticError:semanticWorker?.DeviceDescription.StartsWith("cpu",StringComparison.OrdinalIgnoreCase)==true?UiText.Get(UiStrings.Surface132)+settings.SemanticDevice+UiText.Get(UiStrings.Surface133):"";
            panel.Issue.Visibility=panel.Issue.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            progress.Visibility=semanticBusy||queryBusy||indexingBusy||applyingFileChanges||checkingSemanticProfile?Visibility.Visible:Visibility.Collapsed;progress.IsIndeterminate=queryBusy||checkingSemanticProfile||(semanticBusy&&semanticTotal==0)||(!semanticBusy&&!fileProgressPercent.HasValue);progress.Value=semanticBusy?(semanticTotal>0?Math.Clamp(100.0*semanticDone/semanticTotal,0,100):0):fileProgressPercent??0;
            pause.Visibility=stop.Visibility=semanticBusy?Visibility.Visible:Visibility.Collapsed;cancel.Visibility=queryBusy?Visibility.Visible:Visibility.Collapsed;retry.Visibility=verify.Visibility=settings.SemanticEnabled&&!semanticBusy&&!queryBusy?Visibility.Visible:Visibility.Collapsed;pause.IsEnabled=stop.IsEnabled=semanticBusy;pause.Content=semanticPaused?UiText.Get(UiStrings.Surface84):UiText.Get(UiStrings.Surface83);cancel.IsEnabled=queryBusy;retry.IsEnabled=verify.IsEnabled=settings.SemanticEnabled&&!semanticBusy&&!queryBusy&&!checkingSemanticProfile;
        }
        timer.Tick+=(_,_)=>Refresh();Refresh();timer.Start();ShowInternalPage(UiText.Get(UiStrings.Surface82),panel,()=>{closed=true;timer.Stop();});
    }
}
