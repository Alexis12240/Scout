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
        catch(Exception ex){semanticError=UiText.Get(UiStrings.CouldNotVerifyEngine)+ex.Message;_=FailureLog.Record(ex,"engine-verification");}
        finally{engineScope.Dispose();checkingSemanticProfile=false;if(!semanticBusy&&!queryBusy)ReleaseWorker();}
    }
    const int PendingFilesDisplayLimit = 256;
    static readonly TimeSpan DiagnosticSampleInterval = TimeSpan.FromSeconds(5);
    static readonly TimeSpan DiagnosticActiveSampleInterval = TimeSpan.FromSeconds(15);
    static readonly TimeSpan DiagnosticRefreshInterval = TimeSpan.FromSeconds(1);

    // Handled failures (passes, units, engine verification) and unhandled ones, newest
    // first, so a stopped pass leaves its cause in the copied diagnostics.
    static string RecentFailuresReport()
    {
        var recent=FailureLog.Recent(FailureLog.DefaultDiagnosticRecentCount);
        var events=DiagnosticEventLog.Recent(DiagnosticEventLog.DefaultRecentCount);
        string failuresText=UiText.Get(UiStrings.RecentFailures)+(recent.Count==0?UiText.Get(UiStrings.NoRecentFailures):string.Concat(System.Linq.Enumerable.Select(recent,entry=>"\n  "+FailureLog.Summarize(entry))));
        if(events.Count==0)return failuresText;
        return failuresText+UiText.Get(UiStrings.DiagnosticsEventsHeading)+string.Concat(System.Linq.Enumerable.Select(events,entry=>"\n  "+DiagnosticEventLog.Summarize(entry)));
    }
    static string FormatRetainedBlockedSuffix(long retained,long blocked)
    {
        if(retained<=0&&blocked<=0)return "";
        var parts=new System.Collections.Generic.List<string>(2);
        if(retained>0)parts.Add(UiText.Get(UiStrings.StatusTileRetainedCount,retained));
        if(blocked>0)parts.Add(UiText.Get(UiStrings.StatusTileBlockedCount,blocked));
        return " · "+string.Join(" · ",parts);
    }
    static string SearchDuration(double? milliseconds)=>milliseconds.HasValue?milliseconds.Value.ToString("F1")+" ms":UiText.Get(UiStrings.PendingNotMeasured);
    static string BackendAdmissionReport()
    {
        var state=Scout.Core.BackendOrchestrator.Process.Snapshot;
        var budget=Scout.Core.ResourceGovernor.Process.WorkBudget;
        var lines=new System.Text.StringBuilder();
        lines.Append(UiText.Get(UiStrings.CoordinationActiveUnitsWaiting,state.Active,state.Waiting,state.Failed,state.Cancelled,state.Rejected));
        lines.Append(UiText.Get(UiStrings.AdditionalPayloadReservedMiB,state.Reservations.MemoryBytes/1048576.0,budget.MemoryBytes/1048576.0,state.BackgroundActive,budget.MaxConcurrent));
        foreach(var domain in state.Domains)
            lines.Append(UiText.Get(UiStrings.ActiveWaitingCompletedFailures,domain.Kind,domain.Active,domain.Waiting,domain.Completed,domain.Failed,domain.LastQueueMilliseconds,domain.LastRunMilliseconds)+
                (domain.LastFailureClass is null?"":UiText.Get(UiStrings.LastFailure)+domain.LastFailureClass));
        return lines.ToString();
    }
    string CoordinatorReport()
    {
        var lines=new System.Text.StringBuilder();
        if(pdfTextCoordinator is not null)
        {
            var pdf=pdfTextCoordinator.Snapshot;
            lines.Append(UiText.Get(UiStrings.PDFTextActiveQueued,pdf.Active,pdf.Waiting,pdf.Failed,pdf.Cancelled,pdf.Rejected));
        }
        lines.Append(NtfsRuntimeSummary()+UiText.Get(UiStrings.VerifiedRoots)+ntfsRuntime.Snapshot.VerifiedRoots+"/"+ntfsRuntime.Snapshot.NativeRoots+"\n");
        var health=coordinatorHealth.Capture(backgroundMaintenance.Snapshot);
        lines.Append(UiText.Get(UiStrings.CombinedHealthComponentsPending,health.Faulted));
        foreach(var component in health.Coordinators.Components)
            lines.Append(UiText.Get(UiStrings.ActiveSuccessesHistoricalFailures,component.Component,component.State,component.Active,component.Succeeded,component.Failed,component.Recovered,component.Deferred)+
                (component.CurrentFailureClass is null?"":UiText.Get(UiStrings.PendingFailure)+component.CurrentFailureClass)+"\n");
        var maintenance=health.Maintenance;
        lines.Append(UiText.Get(UiStrings.MaintenanceSupervisionOperationsComponents,maintenance.Active,maintenance.Faulted));
        if(maintenance.CancellationFailureClass is {} closeFailure)lines.Append(UiText.Get(UiStrings.MaintenanceCancellation)+closeFailure+"\n");
        foreach(var domain in maintenance.Domains)
        {
            var p=domain.Poll;
            lines.Append(UiText.Get(UiStrings.BlockedRunProgressedFailures,domain.Kind,domain.State,domain.BlockReason,p.Started,p.Advanced,p.Failed,p.Cancelled,(p.NextAttempt==DateTimeOffset.MinValue?UiText.Get(UiStrings.Available):p.NextAttempt.ToLocalTime().ToString("HH:mm:ss")))+
                (p.LastFailureClass is null?"":UiText.Get(UiStrings.PendingFailure)+p.LastFailureClass)+"\n");
        }
        lines.Append(StorageCompactionReport());
        lines.Append(UiText.Get(UiStrings.LocalQueryPreferences)+(settings.QueryLearningEnabled?UiText.Get(UiStrings.Enabled):UiText.Get(UiStrings.Disabled))+(queryAffinityError.Length==0?"":" · "+queryAffinityError)+"\n");
        var refresh=semanticRefreshPoll.Snapshot;
        lines.Append(UiText.Get(UiStrings.SemanticResultRefreshPublished,refresh.Advanced,refresh.Failed,(refresh.Active?UiText.Get(UiStrings.ReadingIndexes):UiText.Get(UiStrings.Waiting)))+(refresh.LastFailureClass is null?"":UiText.Get(UiStrings.PendingFailure)+refresh.LastFailureClass)+"\n");
        if(mediaRelocationMaintenance?.Snapshot is {} mediaRepair)
            lines.Append(UiText.Get(UiStrings.BackgroundMediaRelocationLocations,mediaRepair.Examined,mediaRepair.Relocated,mediaRepair.HashBytes/1048576.0,mediaRepair.Deferred,mediaRepair.Sweeps));
        if(semanticStore?.LastReconciliation is {} reconciliation)
            lines.Append(UiText.Get(UiStrings.TextReconciliationLastCandidates,reconciliation.Examined,reconciliation.Pages,reconciliation.MaxPageSize,reconciliation.Milliseconds,(reconciliation.Cached?UiText.Get(UiStrings.Unchanged):reconciliation.Incremental?"incremental":UiText.Get(UiStrings.FullReview)),reconciliation.DeferredPages));
        if(semanticStore?.LastRelocation is {} relocation)
            lines.Append(UiText.Get(UiStrings.TextRelocationLastCandidates,relocation.ExaminedCandidates,relocation.Pages,relocation.MovedDocuments,relocation.Milliseconds));
        if(indexReady){var recovery=store.IntegrityRecovery;lines.Append(UiText.Get(UiStrings.IntegrityAfterEventLoss,(recovery.Active?UiText.Get(UiStrings.Checking):UiText.Get(UiStrings.LastCheck)),recovery.Checked,recovery.Preserved,recovery.Invalidated,recovery.Pages));}
        if(indexReady&&Scout.Core.CrossDomainDispatcher.SnapshotFor(store.WorkGraphPath) is {} dispatch)
            lines.Append(UiText.Get(UiStrings.CrossDomainDispatchActive,dispatch.Active,dispatch.Waiting,dispatch.MetadataActive,dispatch.Granted,dispatch.Cancelled,dispatch.Rejected));
        if(indexReady&&Scout.Core.WorkThroughputMetrics.GraphQueriesFor(store.WorkGraphPath) is {} graphQueries)
            lines.Append(UiText.Get(UiStrings.WorkGraphQueryTimes,graphQueries.Queries,graphQueries.AverageMilliseconds,graphQueries.RecentMilliseconds,graphQueries.MaxMilliseconds));
        if(indexReady&&Scout.Core.WorkThroughputMetrics.ExtractionFor(store.DatabasePath) is {} reading)
            lines.Append(UiText.Get(UiStrings.ContentReadThroughput,reading.FilesPerMinute,reading.Files));
        if(modelSessions is not null)
        {
            var state=modelSessions.Snapshot;
            lines.Append(UiText.Get(UiStrings.ModelLifetimeLoadedSession,(state.Loaded?1:0),state.Waiting,state.Created,state.Retired,state.Failed,(state.Retiring?UiText.Get(UiStrings.Yes):"no")));
        }
        if(catalogCoordinator is not null)
        {
            var state=catalogCoordinator.Snapshot;
            lines.Append(UiText.Get(UiStrings.CatalogGenerationActiveQueued,state.Generation,state.Active,state.Queued,state.Failed,state.Cancelled,state.Rejected));
        }
        if(maintenanceCoordinator is not null)
        {
            var state=maintenanceCoordinator.Snapshot;
            lines.Append(UiText.Get(UiStrings.ReconciliationActiveQueuedRoot,(state.Active?1:0),state.Queued,state.ConfirmedRoots,state.Failed,state.Cancelled));
        }
        if(semanticWorker is not null)
        {
            var state=semanticWorker.Coordination;
            lines.Append(UiText.Get(UiStrings.InferenceActiveWaitingMiB,state.Active,state.Waiting,state.BufferedBytes/1048576.0,state.Failed,state.Cancelled,state.Rejected));
        }
        return lines.ToString();
    }
    string ShortcutReport()
    {
        var fallback=Scout.Core.Hotkeys.Describe(settings.HotkeyModifiers,settings.HotkeyKey,UiText.Language);
        var state=hotkeys.PrimaryAvailable?UiText.Get(UiStrings.Active):UiText.Get(UiStrings.UnavailableLowercase);
        if(keyBridgeActive)return UiText.Get(UiStrings.ShortcutBridge,fallback,state)+"\n"+KeyBridgeHealthReport;
        return windowsKey?.IsRunning==true?UiText.Get(UiStrings.PrimaryWindowsDedicatedThread,fallback,state,windowsKey.Report):UiText.Get(UiStrings.PrimaryWindowsKeyAlone,fallback,state);
    }
    void ShowDiagnostics()=>OpenPreferences(PreferenceSection.Status);
    /// <summary>The state of Scout, as a section of Settings. It only samples while it is in sight.</summary>
    StatusView CreateStatus()
    {
        var panel=new StatusView();
        var summary=panel.Phase;var progress=panel.Progress;var buttons=panel.Actions;var detail=panel.Technical;
        Button Add(UiString label,Action run,Panel? where=null){var button=new Button{Content=UiText.Get(label),Margin=new Thickness(0,0,8,8)};button.Click+=(_,_)=>run();(where??panel.TechnicalActions).Children.Add(button);return button;}
        // What each area can do is in its card; here goes what stops a task, and the rest with the technical details.
        panel.FileAction.Click+=async(_,_)=>{paused=false;await IndexNow();};
        panel.SemanticAction.Click+=async(_,_)=>{if(semanticBusy)ToggleSemanticPause();else if(Equals(panel.SemanticAction.Content,UiText.Get(UiStrings.VerifyEngine)))await VerifySemanticProfile();else await IndexSemantic();};
        panel.MediaAction.Click+=(_,_)=>{if(semanticBusy)ToggleSemanticPause();};
        panel.UpdateAction.Click+=(_,_)=>ShowUpdater();
        var stop=Add(UiStrings.StopTask,StopSemanticIndexing,buttons);var cancel=Add(UiStrings.CancelQuery,()=>{InvalidateSearch();queryCancellation?.Cancel();},buttons);
        var verify=Add(UiStrings.VerifyEngine,async()=>await VerifySemanticProfile());
        var retryMaintenance=Add(UiStrings.RetryMaintenance,RetryBackgroundMaintenance);
        Add(UiStrings.PendingFiles,async()=>
        {
            if(!await EnsureIndexReady())return;
            var view=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Text=UiText.Get(UiStrings.ReadingFilesReasons)};
            ShowInternalPage(UiText.Get(UiStrings.PendingFilesReasons),view);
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
                string extractionPending="";
                var pendingItems=store.PendingExtractionDetails(PendingFilesDisplayLimit);
                if(pendingItems.Count>0)
                {
                    var pendingLines=new System.Text.StringBuilder();
                    foreach(var item in pendingItems)
                    {
                        pendingLines.AppendLine(item.Path);
                        pendingLines.AppendLine($"[{item.Classification}] {item.Reason} (stamp={item.Stamp}, body_stamp={item.BodyStamp}, v={item.BodyVersion}->{item.ExpectedVersion}, epoch={item.ContentEpoch}, availability={item.Availability})");
                        pendingLines.AppendLine();
                    }
                    extractionPending=pendingLines.ToString();
                }
                string combinedCurrent=(files+extractionPending);
                string jobs=indexReady?store.WorkGraph.PendingIssues(System.Linq.Enumerable.Concat(store.Documents(),store.MediaDocuments())):"";
                return UiText.Get(UiStrings.CurrentLastCheckHeading)+(combinedCurrent.Length>0?combinedCurrent:UiText.Get(UiStrings.NoErrorsRecordedCheck))+UiText.Get(UiStrings.DeferredMediaTextHeading)+(jobs.Length>0?jobs:UiText.Get(UiStrings.NoDeferredErrorsRecorded))+UiText.Get(UiStrings.ExcludedFromChecking)+store.ScanExcluded+UiText.Get(UiStrings.EntriesFilesFoldersContents);
            });
            view.Text=report;
            }
            catch(Exception ex){view.Text=UiText.Get(UiStrings.CouldNotReadList)+ex.Message;}
        });
        string gpu=UiText.Get(UiStrings.GraphicsCardsReading),local=UiText.Get(UiStrings.LocalIndexReading),stored=UiText.Get(UiStrings.SemanticIndexReading);bool gpuRead=false,closed=false;
        long fileNames=-1,fileReady=0,filePending=0,fileRetained=0,fileBlocked=0;int? semanticCurrent=null,semanticDocuments=null;
        string tree=UiText.Get(UiStrings.ProcessTreeNoSample),treeMemory=UiText.Get(UiStrings.PendingSample);int? treePid=null;bool sampling=false;DateTime sampleTime=DateTime.MinValue;HealthFacts? health=null;
        async Task ReadGpu()
        {
            try{var value=await Task.Run(ProcessDiagnostics.Gpus);if(!closed)gpu=value;}
            catch(Exception ex){if(!closed)gpu=UiText.Get(UiStrings.StorageUnknown)+" · "+ex.GetType().Name;}
        }
        async void Sample()
        {
            var interval=(indexingBusy||semanticBusy)&&sampleTime!=DateTime.MinValue?DiagnosticActiveSampleInterval:DiagnosticSampleInterval;
            if(sampling||closed||DateTime.UtcNow-sampleTime<interval)return;sampling=true;var pid=semanticWorker?.ProcessId;
            bool ready=false;
            try
            {
                if(!gpuRead){gpuRead=true;_=ReadGpu();}
                if(!await EnsureIndexReady())return;
                ready=true;
                var details=await Task.Run(store.StateDetails);
                fileNames=details.Names;fileReady=details.ContentReady;filePending=details.Pending;fileRetained=details.Retained;fileBlocked=details.Blocked;
                retainedRepairCount=details.Retained;
                local=UiText.Get(UiStrings.LocalIndexNamesFiles,details.Names,details.ContentReady,details.Pending)+FormatRetainedBlockedSuffix(details.Retained,details.Blocked);
                var persistent=DiagnosticVectors;
                if(persistent is null)stored=UiText.Get(UiStrings.EngineProfilePendingVerification);
                else
                {
                    var state=await Task.Run(()=>persistent.State());
                    stored=UiText.Get(UiStrings.SelectedEngineSavedIndex,state.Documents,state.Chunks,state.Pending);
                    if(semanticVerifiedProfile is {} profile&&semanticStoreKey==CurrentEngineOptions.Key)
                    {
                        var documents=await Task.Run(store.Documents);var current=await Task.Run(()=>persistent.CurrentPaths(documents,profile));
                        semanticCurrent=current.Count;semanticDocuments=documents.Count;
                        stored+=UiText.Get(UiStrings.MeaningCurrentRecordedText,Percentage(current.Count,documents.Count),documents.Count-current.Count);
                    }
                    else{stored+=UiText.Get(UiStrings.CurrencyAgainstCurrentText);semanticCurrent=semanticDocuments=null;}
                }
                if(pid.HasValue)
                {
                    var sample=await Task.Run(()=>ProcessDiagnostics.OwnTree(pid.Value));tree=sample.Details;
                    treeMemory=sample.MemoryBytes.HasValue?$"{sample.MemoryBytes.Value/1048576.0:F0} MB ({(sample.Complete?UiText.Get(UiStrings.PointTimeSample):UiText.Get(UiStrings.PartialSample))}, {DateTime.Now:T})":UiText.Get(UiStrings.StorageUnknown);
                }
                else{tree=UiText.Get(UiStrings.WorkerUnloadedNoActive);treeMemory=UiText.Get(UiStrings.NoActiveProcess);}
                treePid=pid;
                health=await GatherHealthAsync(Math.Max(0,fileNames),filePending);
            }
            catch(Exception ex){stored=UiText.Get(UiStrings.CouldNotReadPersisted)+ex.Message;}
            finally{if(ready)sampleTime=DateTime.UtcNow;sampling=false;}
        }
        string Report()=>UiText.Get(UiStrings.DiagnosticsOriginalNotice)+"\n"+UiText.Get(UiStrings.ResourceManager)+Scout.Core.ResourceGovernor.Process.Policy.Reason+UiText.Get(UiStrings.Batches)+Scout.Core.ResourceGovernor.Process.Policy.BatchSize+UiText.Get(UiStrings.InferencePolicyLine,Scout.Core.ResourceGovernor.Process.InferencePolicy.Reason,Scout.Core.SemanticResourceBudget.TextBatchSize(Scout.Core.ResourceGovernor.Process.InferencePolicy),Scout.Core.GpuContention.Process.ExternalLoad?.ToString("F0") is string gpuLoad?gpuLoad+" %":"—")+UiText.Get(UiStrings.BackgroundAdmission)+Scout.Core.ResourceGovernor.Process.Policy.BackgroundParallelism+UiText.Get(UiStrings.OwnReadWriteBudgets)+Scout.Core.ResourceGovernor.Process.Policy.ReadBytesPerSecond/1048576+"/"+Scout.Core.ResourceGovernor.Process.Policy.WriteBytesPerSecond/1048576+UiText.Get(UiStrings.MiBPerSecondNotQuotas)+BackendAdmissionReport()+"\n"+CoordinatorReport()+"\n"+BuildIdentity.Report+"\n"+RecentFailuresReport()+"\n"+RenderRecovery.Status+"\n"+StartupReport()+"\n"+QueryRetrievalReport()+"\n"+SearchObservabilityReport()+"\n"+local+"\n"+stored+UiText.Get(UiStrings.LocalIndexEntries)+indexCount+UiText.Get(UiStrings.FileStatus)+indexPhase+UiText.Get(UiStrings.LastSearchUntilList)+UiText.Get(searchTiming.Scope)+UiText.Get(UiStrings.FirstResults)+SearchDuration(searchTiming.FirstMs)+UiText.Get(UiStrings.FirstLocalFile)+SearchDuration(searchTiming.LocalFirstMs)+UiText.Get(UiStrings.Complete)+SearchDuration(searchTiming.CompleteMs)+"\n"+ShortcutReport()+UiText.Get(UiStrings.DetectedApplications)+apps.Count+UiText.Get(UiStrings.LastApplicationScan)+lastAppScan.ToLocalTime().ToString("T")+UiText.Get(UiStrings.ApplicationError)+appDiscoveryError+"\nUI: "+results.Publications+UiText.Get(UiStrings.Publications)+results.Changes+UiText.Get(UiStrings.Changed)+previewCardBuilds+UiText.Get(UiStrings.CardsBuilt)+backdropApplications+UiText.Get(UiStrings.BackdropApplications)+UiText.Get(UiStrings.Glass)+backdropStatus+UiText.Get(UiStrings.WindowsIdentity)+shellIdentityStatus+"\n\n"+SemanticDetails(treePid==semanticWorker?.ProcessId?treeMemory:UiText.Get(UiStrings.UpdatingSample))+"\n\n"+gpu+"\n\n"+(treePid==semanticWorker?.ProcessId?tree:UiText.Get(UiStrings.UpdatingProcessSample));
        var copy=Add(UiStrings.StatusCopyReport,()=>{try{Clipboard.SetText(Report());}catch(Exception ex){Notify(ex.Message);}},buttons);copy.SetResourceReference(StyleProperty,"QuietButton");
        foreach(var button in new[]{stop,cancel,copy})button.Margin=new Thickness(8,0,0,0);
        var timer=new DispatcherTimer{Interval=DiagnosticRefreshInterval};
        // Download progress updates the card directly; a finished download asks for one fresh sample.
        void HealthChanged()
        {
            if(closed||health?.SpeechRecommended is not {} model)return;
            if(modelDownloads.TryGetValue(model.Id,out var download))health=health with{SpeechDownloadDone=download.Done};
            else{health=health with{SpeechDownloadDone=null};sampleTime=DateTime.MinValue;}
            RenderHealth(panel,health,HealthChanged);
        }
        void Refresh()
        {
            retryMaintenance.IsEnabled=backgroundMaintenance.Snapshot.Faulted>0&&!catalogConfigurationChanging&&!exiting;
            Sample();if(health is not null)RenderHealth(panel,health,HealthChanged);else if(string.IsNullOrEmpty(panel.HealthHeadline.Text))panel.HealthHeadline.Text=UiText.Get(UiStrings.StatusPreparing);if(panel.TechnicalDetails.IsExpanded){var report=Report();
            if(detail.Text!=report){var selection=detail.SelectionStart;var length=detail.SelectionLength;var scroll=detail.VerticalOffset;detail.Text=report;detail.Select(Math.Min(selection,detail.Text.Length),Math.Min(length,Math.Max(0,detail.Text.Length-selection)));detail.ScrollToVerticalOffset(scroll);}}
            var activities=new System.Collections.Generic.List<string>();
            if(indexingBusy)activities.Add(UiText.Get(UiStrings.CheckingFilesContent));else if(applyingFileChanges)activities.Add(UiText.Get(UiStrings.ApplyingFileChanges));
            if(queryBusy)activities.Add(UiText.Get(UiStrings.SemanticQueryActive));
            if(semanticBusy)activities.Add(semanticPaused?UiText.Get(UiStrings.SemanticIndexingPaused):UiText.Get(UiStrings.SemanticIndexingActive));
            if(!semanticBusy&&automaticSemanticRequested&&!settings.SemanticAutomaticPaused&&!automaticSemanticFailed)activities.Add(automaticWork.NextAttempt is {} next&&next>DateTimeOffset.UtcNow?UiText.Get(UiStrings.SemanticRetryScheduled,next.ToLocalTime()):UiText.Get(UiStrings.NextSemanticBatchPending));
            if(checkingSemanticProfile)activities.Add(UiText.Get(UiStrings.VerifyingEngineSavedIndex));
            summary.Text=activities.Count>0?string.Join(" · ",activities):semanticError.Length>0?UiText.Get(UiStrings.LastTaskEndedError):UiText.Get(UiStrings.NoActiveTasksSaved);
            panel.FileState.Text=local.Replace(UiText.Get(UiStrings.StatusLocalIndexPrefix),"")+"\n"+indexPhase.Show()+UiText.Get(UiStrings.ExcludedEntriesFilesFolders,store.ScanExcluded)+"\n"+pdfTextStatus.Show();
            panel.SemanticState.Text=stored+"\n"+((semanticBusy||semanticTotal>0)?SemanticPercentages()+"\n"+semanticStatus:checkingSemanticProfile?UiText.Get(UiStrings.VerifyingProfileNotGenerating):UiText.Get(UiStrings.NoSemanticIndexingProgress))+"\n"+AutomaticSummary();
            panel.MultimediaState.Text=NativeMediaSummary()+(nativeMediaWarning.Show() is {Length:>0} warning?"\n"+warning:"");
            // "Search stays available" only matters while something is updating; idle, the tiles say it all.
            panel.Availability.Text=UiText.Get(indexReady?UiStrings.StatusAvailable:UiStrings.StatusPreparing);panel.Availability.Visibility=!indexReady||activities.Count>0?Visibility.Visible:Visibility.Collapsed;
            RefreshStatusTiles(panel,fileNames,fileReady,filePending,semanticCurrent,semanticDocuments,treePid==semanticWorker?.ProcessId?treeMemory:null,fileRetained,fileBlocked);
            panel.EngineState.Text=UiText.Get(UiStrings.Engine)+((semanticWorker?.Options.Native??CurrentEngineOptions.Native)?"llama.cpp Q8 · experimental":"PyTorch FP32")+"\n"+(semanticWorker?.DeviceDescription??UiText.Get(UiStrings.NoActiveProcess))+UiText.Get(UiStrings.ModeLine)+UiText.Display(settings.SemanticMode,SemanticModes.Label)+UiText.Get(UiStrings.ProcessTreeRAMLine)+(treePid==semanticWorker?.ProcessId?treeMemory:UiText.Get(UiStrings.Updating));
            panel.Timing.Text=(indexingBusy?UiText.Get(UiStrings.FileScan)+Scout.Core.Personalization.Duration(fileScanElapsed.Elapsed.TotalSeconds,UiText.Language)+"\n":"")+(semanticBusy||semanticElapsed.ElapsedTicks>0?UiText.Get(UiStrings.SemanticSearch)+(semanticBusy?"":UiText.Get(UiStrings.LastTask))+": "+Scout.Core.Personalization.Duration(semanticElapsed.Elapsed.TotalSeconds,UiText.Language)+UiText.Get(UiStrings.TextRemainingLine)+(semanticBusy&&!semanticPaused&&!mediaProcessing&&secondsPerFragment>0?Scout.Core.Personalization.Duration(Math.Max(0,fragmentTotal-fragmentDone)*secondsPerFragment,UiText.Language):semanticBusy?UiText.Get(UiStrings.Calculating):UiText.Get(UiStrings.NoActiveSemanticTask))+UiText.Get(UiStrings.SemanticSpeedLine)+(secondsPerFragment>0?(1/secondsPerFragment).ToString("F2")+UiText.Get(UiStrings.FragmentsPerSecond):UiText.Get(UiStrings.NoSample)):UiText.Get(UiStrings.SemanticSearchNoTask));
            // Running work is already listed in the activity summary; the hint only names what the user can change.
            panel.ActionHint.Text=!settings.SemanticEnabled?UiText.Get(UiStrings.SearchMeaningDisabledPreferences):"";panel.ActionHint.Visibility=panel.ActionHint.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            panel.Issue.Text=semanticError.Length>0?semanticError:semanticWorker?.DeviceDescription.StartsWith("cpu",StringComparison.OrdinalIgnoreCase)==true?UiText.Get(UiStrings.EngineCPUChosenDevice)+settings.SemanticDevice+UiText.Get(UiStrings.MaximumPerformanceDoesNot):"";
            panel.Issue.Visibility=panel.Issue.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            // The rings show each area's progress; the page-wide bar repeated them.
            progress.Visibility=Visibility.Collapsed;
            stop.Visibility=semanticBusy?Visibility.Visible:Visibility.Collapsed;cancel.Visibility=queryBusy?Visibility.Visible:Visibility.Collapsed;verify.Visibility=settings.SemanticEnabled&&!semanticBusy&&!queryBusy?Visibility.Visible:Visibility.Collapsed;stop.IsEnabled=semanticBusy;cancel.IsEnabled=queryBusy;verify.IsEnabled=settings.SemanticEnabled&&!semanticBusy&&!queryBusy&&!checkingSemanticProfile;
        }
        timer.Tick+=(_,_)=>Refresh();
        panel.Loaded+=(_,_)=>{closed=false;Refresh();timer.Start();};
        panel.Unloaded+=(_,_)=>{closed=true;timer.Stop();};
        return panel;
    }
}
