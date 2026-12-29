using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Data.Sqlite;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    WeakReference<PreferencesWindow>? activePreferencesDialog;
    int enginePathResolveGeneration;

    const int FactsAfterMs=1500;
    /// <summary>A moment after Scout appears, once the bar has finished moving, what Settings needs from Windows is ready.</summary>
    void WatchFacts()=>IsVisibleChanged+=async(_,_)=>
    {
        if(!IsVisible)return;
        await Task.Delay(FactsAfterMs);
        if(!exiting&&IsVisible)WindowsFacts.Prepare();
    };
    void UpdatePreferencesEnginePaths(PreferencesWindow dialog)
    {
        activePreferencesDialog=new WeakReference<PreferencesWindow>(dialog);
        int generation=Interlocked.Increment(ref enginePathResolveGeneration);
        var options=new SemanticEngineOptions(dialog.Backend,dialog.Device,dialog.NativeDevice,dialog.NativeRuntimePath,dialog.NativeModelPath,dialog.SemanticMode);
        string nativeModelPath=dialog.NativeModelPath;
        _ = Task.Run(() =>
        {
            try
            {
                var paths=NativeSemanticEngineAdapter.ResolveRuntimePaths(options,AppContext.BaseDirectory);
                string? validationError=null;
                if(!string.IsNullOrWhiteSpace(nativeModelPath))
                {
                    if(!Path.IsPathFullyQualified(nativeModelPath))
                        validationError="Selecciona una ruta local absoluta al archivo GGUF.";
                    else if(File.Exists(nativeModelPath))
                    {
                        var store=new ModelStore(ScoutSettings.ModelsDirectory);
                        bool knownCatalog=ModelCatalog.FindByStorePath(ModelCatalog.Embedding,nativeModelPath,store) is not null
                            ||Path.GetFileName(nativeModelPath).Equals(ModelCatalog.BundledEmbedding.File,StringComparison.OrdinalIgnoreCase);
                        if(!knownCatalog)
                            _ = GgufInspector.Inspect(nativeModelPath);
                    }
                }
                return (paths.RuntimePath,paths.ModelPath,Error:validationError);
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return ("","",Error:(string?)error.Message);
            }
        }).ContinueWith(t =>
        {
            if(exiting||t.IsFaulted||generation!=Volatile.Read(ref enginePathResolveGeneration))return;
            var r=t.Result;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if(!exiting&&generation==Volatile.Read(ref enginePathResolveGeneration))
                {
                    dialog.SetResolvedEnginePaths(r.Item1,r.Item2,r.Error);
                }
            }));
        },TaskScheduler.Default);
    }

    // The protected helper answers to a single copy of Scout, the one in its owner.json.
    static bool IsKeyBridgeInstalledForCurrentApp()=>string.Equals(KeyBridgeClient(),Path.Combine(Path.GetFullPath(AppContext.BaseDirectory),"Scout.exe"),StringComparison.OrdinalIgnoreCase);
    static bool IsKeyBridgeInstalledForAnotherCopy()=>KeyBridgeClient() is not null&&!IsKeyBridgeInstalledForCurrentApp();
    static string? KeyBridgeClient()
    {
        try
        {
            if(ScoutSettings.UsesCustomDataDirectory||!File.Exists(Scout.Shell.ScoutKeyBridgeProtocol.Executable))return null;
            string owner=Path.Combine(Scout.Shell.ScoutKeyBridgeProtocol.DirectoryPath,"owner.json");
            if(!File.Exists(owner))return null;
            using var document=System.Text.Json.JsonDocument.Parse(File.ReadAllText(owner));
            return document.RootElement.TryGetProperty("Client",out var client)?client.GetString():null;
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    static bool CanPrepareKeyBridgeFromCurrentApp()=>
        !ScoutSettings.UsesCustomDataDirectory
        &&File.Exists(Path.Combine(AppContext.BaseDirectory,"keyboard","Scout.KeyBridge.exe"))
        &&File.Exists(Path.Combine(AppContext.BaseDirectory,"Scout.exe"));

    async Task<bool> ToggleKeyBridgeOptInAsync()
    {
        bool remove=IsKeyBridgeInstalledForCurrentApp()&&!KeyBridgeIsOld;
        string executable=remove
            ?Scout.Shell.ScoutKeyBridgeProtocol.Executable
            :Path.Combine(AppContext.BaseDirectory,"keyboard","Scout.KeyBridge.exe");
        if(!File.Exists(executable))return false;
        var start=new System.Diagnostics.ProcessStartInfo(executable)
        {
            UseShellExecute=true,
            Verb="runas",
            WorkingDirectory=Path.GetDirectoryName(executable)
        };
        if(remove)start.ArgumentList.Add("--remove");
        else
        {
            start.ArgumentList.Add("--install-client");
            start.ArgumentList.Add(Path.Combine(Path.GetFullPath(AppContext.BaseDirectory),"Scout.exe"));
        }
        System.Diagnostics.Process? process;
        try
        {
            process=await Task.Run(()=>System.Diagnostics.Process.Start(start));
        }
        catch(System.ComponentModel.Win32Exception error)
        {
            // 1223: the administrator prompt was declined, which is an answer and not a failure.
            if(error.NativeErrorCode!=1223)NotifyFailure(UiText.Get(UiStrings.SettingsKeyBridgeFailed));
            return false;
        }
        bool done=false;
        if(process is not null)using(process)
        {
            await process.WaitForExitAsync();
            done=process.ExitCode==0;
        }
        if(!hotkeyCapture&&!exiting)ApplyWindowsKey();
        if(!done){NotifyFailure(UiText.Get(UiStrings.SettingsKeyBridgeFailed));return false;}
        UpdateStatus();
        return true;
    }

    async Task<bool> ApplyWindowsSearchPlanAsync(WindowsSearchPlanKind kind)
    {
        var plan=kind==WindowsSearchPlanKind.Disable?WindowsSearchAdvisor.BuildDisablePlan():WindowsSearchAdvisor.BuildRestorePlan();
        string commandList=string.Join("\n",plan.Commands.Select(c=>c.CommandLine));
        var prompt=kind==WindowsSearchPlanKind.Disable
            ?new Question(UiText.Get(UiStrings.AskWindowsSearchOff),UiText.Get(UiStrings.AskWindowsSearchOffAfter),UiText.Get(UiStrings.AskWindowsSearchOffAction),Commands:commandList)
            :new Question(UiText.Get(UiStrings.AskWindowsSearchOn),UiText.Get(UiStrings.AskWindowsSearchOnAfter),UiText.Get(UiStrings.AskWindowsSearchOnAction),Commands:commandList);
        if(!ConfirmDialog.Ask(DialogOwner,prompt))return false;
        string joined=string.Join(" & ",plan.Commands.Select(c=>c.CommandLine));
        // This runs as administrator: Windows' own tools, by their full path, and never one of the
        // same name in the folder Scout was opened from.
        string system=Environment.GetFolderPath(Environment.SpecialFolder.System);
        var start=new System.Diagnostics.ProcessStartInfo(Path.Combine(system,"cmd.exe"))
        {
            WorkingDirectory=system,
            Arguments=$"/d /c {joined}",
            UseShellExecute=true,
            Verb="runas",
            WindowStyle=System.Diagnostics.ProcessWindowStyle.Hidden
        };
        try
        {
            using var process=await Task.Run(()=>System.Diagnostics.Process.Start(start));
            if(process is null)return false;
            await process.WaitForExitAsync();
            return process.ExitCode==0;
        }
        catch(System.ComponentModel.Win32Exception error) when(error.NativeErrorCode==1223)
        {
            return false;
        }
    }

    /// <summary>Persists a semantic GGUF model choice from ModelsSettings, keeps an open
    /// Preferences dialog synchronized, and retires an idle worker cleanly.</summary>
    internal bool ApplySemanticModelSelection(string modelPath)
    {
        string normalized=modelPath.Trim();
        bool changed=!string.Equals(settings.SemanticNativeModelPath,normalized,StringComparison.Ordinal);
        bool busy=semanticBusy||queryBusy||checkingSemanticProfile;
        if(changed)
        {
            settings.SemanticNativeModelPath=normalized;
            settings.Save();
            if(activePreferencesDialog is not null&&activePreferencesDialog.TryGetTarget(out var dialog))
            {
                dialog.RestoreEngineSettings(settings);
                UpdatePreferencesEnginePaths(dialog);
            }
            recentQueryVectors.Clear();
            ConfigureMediaExtraction();
            if(!busy)ReleaseWorker();
            automaticSemanticFailed=false;
            RequestAutomaticSemantics();
            UpdateStatus();
        }
        return busy;
    }

    /// <summary>Explicit user-confirmed reset of learned semantic vectors, semantic job state,
    /// and semantic work-graph nodes, followed by a fresh semantic pass when enabled.
    /// Never touches original files, the file/content catalog, settings, or downloaded models.</summary>
    internal async Task<string?> ReprocessSemanticIndexAsync()
    {
        if(semanticBusy||queryBusy||checkingSemanticProfile)
            return UiText.Get(UiStrings.ModelsReprocessBusy);
        if(!await EnsureIndexReady())
            return UiText.Get(UiStrings.StatusPreparing);

        automaticWork.Stop();
        ReleaseWorker();
        await semanticRelease;

        if(activeNativeMediaPass is not null)
        {
            await activeNativeMediaPass.DisposeAsync();
            activeNativeMediaPass=null;
        }

        var primary=semanticStore;
        semanticStore=null;semanticStorePath=null;semanticStoreKey=null;semanticVerifiedProfile=null;
        textPlanLiveCache.Invalidate();
        mediaPlanLiveCache.Invalidate();
        var legacies=legacySearchStores.Values.ToArray();
        legacySearchStores.Clear();
        recentQueryVectors.Clear();

        string dataDir=ScoutSettings.DataDirectory;
        string workGraphPath=store.WorkGraphPath;
        string indexDbPath=store.DatabasePath;

        try
        {
            await Task.Run(()=>
            {
                if(primary is not null){primary.ClearSearchCache();primary.ClearConnectionPool();}
                foreach(var legacy in legacies){legacy.ClearSearchCache();legacy.ClearConnectionPool();}

                DeleteSemanticDatabaseFiles(dataDir);
                ResetSemanticWorkGraph(workGraphPath);
                ClearTextPlanningState(indexDbPath);
            });
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            return UiText.Get(UiStrings.ModelsReprocessFailed,ex.Message);
        }

        semanticDone=semanticTotal=fragmentDone=fragmentTotal=semanticErrors=semanticAlreadySaved=fragmentRestored=semanticDeferred=0;
        secondsPerFragment=0;measuredBatches=0;
        mediaStoredFiles=-1;mediaPagesDone=mediaPagesTotal=mediaSecondsDone=mediaSecondsTotal=0;
        mediaProcessed=mediaPlanned=mediaEmpty=mediaCurrent=0;
        nativeMediaStoredSummary=UiStrings.MediaReadingSavedIndex;
        nativeMediaReport=UiStrings.NativeMediaNoPass;
        nativeMediaWarning="";nativeMediaWarningPath="";
        semanticError="";semanticStatus=UiText.Get(UiStrings.NoSemanticTask);
        automaticSemanticFailed=false;
        settings.SemanticAutomaticPaused=false;settings.Save();
        UpdateStatus();

        if(settings.SemanticEnabled)
        {
            await IndexSemantic();
        }
        else
        {
            Notify(UiText.Get(UiStrings.ModelsReprocessClearedDisabled));
        }
        return null;
    }

    static void ClearSqlitePool(string dbPath)
    {
        try
        {
            using var conn=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=dbPath}.ToString());
            SqliteConnection.ClearPool(conn);
        }
        catch(SqliteException){}
    }

    static void DeleteSemanticDatabaseFiles(string dataDirectory)
    {
        if(!Directory.Exists(dataDirectory))return;
        var targets=new List<string>
        {
            Path.Combine(dataDirectory,"semantic.sqlite"),
            Path.Combine(dataDirectory,"semantic-multimodal.sqlite"),
            Path.Combine(dataDirectory,"semantic-jobs.sqlite")
        };
        foreach(string file in Directory.EnumerateFiles(dataDirectory,"semantic-native-*.sqlite"))
            targets.Add(file);

        foreach(string dbPath in targets.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ClearSqlitePool(dbPath);
            foreach(string candidate in new[]{dbPath,dbPath+"-wal",dbPath+"-shm",dbPath+".coordinator"})
            {
                if(File.Exists(candidate))File.Delete(candidate);
            }
        }
        ClearConsolidatedMediaSemanticTables(ScoutStoragePaths.Media(dataDirectory));
    }

    static void ClearConsolidatedMediaSemanticTables(string mediaDbPath)
    {
        if(!File.Exists(mediaDbPath))return;
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=mediaDbPath,DefaultTimeout=10}.ToString());
        db.Open();
        using(var pragma=db.CreateCommand()){pragma.CommandText="PRAGMA busy_timeout=5000;";pragma.ExecuteNonQuery();}
        var tables=ReadTableNames(db);
        string[] mediaSemanticTables=["media_units","media_documents","media_cache","pdf_progress","media_timeline","pdf_ocr_pending","media_prune_cursor"];
        if(!mediaSemanticTables.Any(tables.Contains))return;
        using var tx=db.BeginTransaction();
        foreach(string table in mediaSemanticTables)
        {
            if(!tables.Contains(table))continue;
            using var cmd=db.CreateCommand();
            cmd.Transaction=tx;
            cmd.CommandText=$"DELETE FROM {table}";
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    static void ResetSemanticWorkGraph(string workGraphPath)
    {
        if(!File.Exists(workGraphPath))return;
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=workGraphPath,DefaultTimeout=10}.ToString());
        db.Open();
        using(var pragma=db.CreateCommand()){pragma.CommandText="PRAGMA busy_timeout=5000;";pragma.ExecuteNonQuery();}
        var tables=ReadTableNames(db);
        if(!tables.Contains("work_node"))return;

        var semanticSources=new List<string>();
        using(var select=db.CreateCommand())
        {
            select.CommandText="SELECT DISTINCT source FROM work_node WHERE stage IN ('embedding','media')";
            using var rows=select.ExecuteReader();
            while(rows.Read())semanticSources.Add(rows.GetString(0));
        }
        if(semanticSources.Count==0)return;

        bool hasEdge=tables.Contains("work_edge");
        bool hasOutbox=tables.Contains("work_outbox");
        bool hasSchedule=tables.Contains("work_schedule");
        bool hasDispatch=tables.Contains("work_dispatch_order");
        bool hasSource=tables.Contains("work_source");

        foreach(var batch in semanticSources.Chunk(256))
        {
            using var tx=db.BeginTransaction();
            var placeholders=string.Join(",",Enumerable.Range(0,batch.Length).Select(i=>"$s"+i));
            void ExecBatch(string sql)
            {
                using var cmd=db.CreateCommand();
                cmd.Transaction=tx;
                cmd.CommandText=sql;
                for(int i=0;i<batch.Length;i++)cmd.Parameters.AddWithValue("$s"+i,batch[i]);
                cmd.ExecuteNonQuery();
            }
            if(hasEdge)ExecBatch($"DELETE FROM work_edge WHERE node IN (SELECT id FROM work_node WHERE source IN ({placeholders}))");
            if(hasOutbox)ExecBatch($"DELETE FROM work_outbox WHERE node IN (SELECT id FROM work_node WHERE source IN ({placeholders}))");
            if(hasSchedule)ExecBatch($"DELETE FROM work_schedule WHERE node IN (SELECT id FROM work_node WHERE source IN ({placeholders}))");
            if(hasDispatch)ExecBatch($"DELETE FROM work_dispatch_order WHERE source IN ({placeholders})");
            ExecBatch($"DELETE FROM work_node WHERE source IN ({placeholders})");
            if(hasSource)ExecBatch($"DELETE FROM work_source WHERE source IN ({placeholders}) AND NOT EXISTS(SELECT 1 FROM work_node WHERE source=work_source.source)");
            tx.Commit();
        }
    }

    static void ClearTextPlanningState(string indexDbPath)
    {
        if(!File.Exists(indexDbPath))return;
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=indexDbPath,DefaultTimeout=10}.ToString());
        db.Open();
        using(var pragma=db.CreateCommand()){pragma.CommandText="PRAGMA busy_timeout=5000;";pragma.ExecuteNonQuery();}
        var tables=ReadTableNames(db);
        if(!tables.Contains("text_planning_state")&&!tables.Contains("text_planning_known"))return;
        using var tx=db.BeginTransaction();
        if(tables.Contains("text_planning_known"))
        {
            using var cmd=db.CreateCommand();cmd.Transaction=tx;cmd.CommandText="DELETE FROM text_planning_known";cmd.ExecuteNonQuery();
        }
        if(tables.Contains("text_planning_state"))
        {
            using var cmd=db.CreateCommand();cmd.Transaction=tx;cmd.CommandText="DELETE FROM text_planning_state";cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    static HashSet<string> ReadTableNames(SqliteConnection db)
    {
        var tables=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT name FROM sqlite_master WHERE type='table'";
        using var rows=cmd.ExecuteReader();
        while(rows.Read())tables.Add(rows.GetString(0));
        return tables;
    }

    void ApplyPreferences(PreferencesWindow dialog)
    {
        activePreferencesDialog=new WeakReference<PreferencesWindow>(dialog);
        bool keyApplied=false,startupApplied=false,persisted=false;
        bool previousStartup=settings.StartWithWindows;
        uint previousModifiers=settings.HotkeyModifiers,previousKey=settings.HotkeyKey;
        try
        {
            if(source is null){dialog.SetSaveStatus(false,UiText.Get(UiStrings.PreferencesWindowNotReady));return;}
            bool mediaRuntimeChanged=settings.SemanticNativeRuntimePath!=dialog.NativeRuntimePath||settings.SemanticNativeModelPath!=dialog.NativeModelPath;
            bool mediaChanged=System.Text.Json.JsonSerializer.Serialize(settings.Media)!=System.Text.Json.JsonSerializer.Serialize(dialog.Media);
            bool nativeChanged=settings.SemanticBackend!=dialog.Backend||settings.SemanticNativeDevice!=dialog.NativeDevice||mediaRuntimeChanged;
            bool scopeChanged=settings.SemanticScope!=dialog.Scope;
            // Active work owns immutable ContentReader / semantic snapshots.
            // Persist now; later work captures the new options at its boundary.
            bool busy=indexingBusy||applyingFileChanges||semanticBusy||queryBusy||checkingSemanticProfile;
            bool keyChanged=dialog.Modifiers!=settings.HotkeyModifiers||dialog.VirtualKey!=settings.HotkeyKey;
            bool windowsKeyChanged=settings.UseWindowsKey!=dialog.UseWindowsKey||settings.HoldWindowsToTalk!=dialog.HoldWindowsToTalk;
            bool startupChanged=settings.StartWithWindows!=dialog.Startup;
            bool engineChanged=SemanticModes.Normalize(settings.SemanticMode)!=SemanticModes.Normalize(dialog.SemanticMode)||settings.SemanticDevice!=dialog.Device||nativeChanged;
            bool appearanceChanged=settings.BrandColor!=dialog.BrandColor||settings.IconPack!=dialog.IconPack;
            bool paletteChanged=settings.ThemeMode!=dialog.SelectedTheme;
            bool languageChanged=ScoutLocalization.NormalizeLanguage(settings.UILanguage)!=dialog.UILanguage;
            bool updateChannelChanged=UpdateChannels.Normalize(settings.UpdateChannel)!=UpdateChannels.Normalize(dialog.UpdateChannel);
            bool glassChanged=settings.GlassRelief!=dialog.GlassRelief||settings.FrostFromDesktop!=dialog.FrostFromDesktop||settings.UseBackdrop!=dialog.Backdrop||settings.BackdropTint!=dialog.Tint||settings.LiquidRefraction!=dialog.LiquidRefraction||settings.LiquidGlassIntensity!=dialog.LiquidGlassIntensity;
            bool voiceChanged=settings.WakeWordEnabled!=dialog.WakeWordEnabled||settings.SpeechEnhancerEnabled!=dialog.SpeechEnhancerEnabled||settings.SpeechLanguage!=dialog.SpeechLanguage;
            bool fontChanged=settings.Typeface!=dialog.Typeface;
            bool animationsChanged=settings.UseAnimations!=dialog.Animations;
            bool disablingSemantics=settings.SemanticEnabled&&!dialog.Semantic;
            bool forgettingQueryLearning=settings.QueryLearningEnabled&&!dialog.QueryLearning;
            if(keyChanged)
            {
                if(!hotkeys.ChangePrimary(previousModifiers,previousKey,dialog.Modifiers,dialog.VirtualKey))
                {
                    dialog.RestoreHotkey(previousModifiers,previousKey);
                    dialog.SetSaveStatus(false,UiText.Get(UiStrings.PreferencesHotkeyBusy));return;
                }
                keyApplied=true;
            }
            if(startupChanged)
            {
                // The shared registry contract can reject a foreign entry. Keep
                // the live preferences unchanged until the durable write succeeds.
                settings.StartWithWindows=dialog.Startup;
                try{ApplyStartup();startupApplied=true;}
                finally{settings.StartWithWindows=previousStartup;}
            }
            dialog.SaveTo(settings);persisted=true;ResourceGovernor.Process.SetPerformanceMode(settings.SemanticMode);UpdatePreferencesEnginePaths(dialog);
            if(mediaChanged||mediaRuntimeChanged)
            {ConfigureMediaExtraction();Interlocked.Exchange(ref dirty,1);changedAt=DateTime.UtcNow;}
            if(forgettingQueryLearning)ForgetQueryPreferencesAsync().Observe("forget-query-preferences");
            if(windowsKeyChanged&&!hotkeyCapture)ApplyWindowsKey();
            if(engineChanged&&!semanticBusy&&!queryBusy&&!checkingSemanticProfile)ReleaseWorker();
            if(disablingSemantics){semanticCancellation?.Cancel();queryCancellation?.Cancel();if(!semanticBusy&&!queryBusy&&!checkingSemanticProfile)ReleaseWorker();}
            if(appearanceChanged)ApplyAppearance();
            else if(paletteChanged)ApplyTheme();
            if(updateChannelChanged)ReconfigureReleaseUpdatesAsync().Observe("update-channel-reconfigure");
            if(languageChanged){ApplyUiLanguage();dialog.RefreshLanguage();}
            if(glassChanged)ApplyWindowMaterials();
            if(voiceChanged)ConfigureWakeWordService();
            MicrophoneUsers.Watch(settings.LowerMusicForOthers&&!ManualInitialization);
            dialog.ShowBusyShortcuts(ApplyShortcuts());
            RefreshOwnWidgets();
            dialog.SetBackdropStatus(settings.UseBackdrop,backdropActive,backdropStatus.Show());
            if(fontChanged)ApplyTypeface();
            if(animationsChanged){Application.Current.Resources["UseAnimations"]=settings.UseAnimations;BrandMascot.RefreshMotion();}
            if(scroller is not null){scroller.Stop();scroller.Enabled=dialog.Smooth;}
            foreach(var scroll in pageScrollers){scroll.Stop();scroll.Enabled=dialog.Smooth;}
            automaticSemanticFailed=false;RequestAutomaticSemantics();UpdateLauncherLayout();UpdateStatus();
            if(busy&&(mediaChanged||mediaRuntimeChanged||engineChanged||scopeChanged))dialog.SetSavedForNextTasks();
            else dialog.SetSaveStatus(true);
        }
        catch(Exception ex)
        {
            if(persisted){dialog.SetApplyError(UiText.Get(UiStrings.PreferencesApplyPartial,ex.Message));return;}
            string rollbackError="";
            if(startupApplied)
            {
                try{ApplyStartup();}
                catch(Exception rollback){rollbackError=UiText.Get(UiStrings.PreferencesStartupRollbackFailed,rollback.Message);}
            }
            if(keyApplied)hotkeys.RestorePrimary(previousModifiers,previousKey);
            dialog.SetSaveStatus(false,UiText.Get(UiStrings.PreferencesSaveFailedWithDetail,ex.Message,rollbackError));
        }
    }
}
