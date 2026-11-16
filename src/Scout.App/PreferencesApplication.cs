using System;
using System.Threading;
using System.Windows;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    void UpdatePreferencesEnginePaths(PreferencesWindow dialog)
    {
        try
        {
            var options=new SemanticEngineOptions(dialog.Backend,dialog.Device,dialog.NativeDevice,dialog.NativeRuntimePath,dialog.NativeModelPath,dialog.SemanticMode);
            var paths=NativeSemanticEngineAdapter.ResolveRuntimePaths(options,AppContext.BaseDirectory);
            dialog.SetResolvedEnginePaths(paths.RuntimePath,paths.ModelPath);
        }
        catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
        {dialog.SetResolvedEnginePaths("","","Motor pendiente: "+error.Message+"\nNombres y texto guardado siguen disponibles.");}
    }
    void ApplyPreferences(PreferencesWindow dialog)
    {
        bool keyApplied=false,startupApplied=false,persisted=false;
        bool previousStartup=settings.StartWithWindows;
        uint previousModifiers=settings.HotkeyModifiers,previousKey=settings.HotkeyKey;
        try
        {
            if(source is null){dialog.SetSaveStatus(false,"La ventana todavía no está preparada para aplicar cambios.");return;}
            bool mediaRuntimeChanged=settings.SemanticNativeRuntimePath!=dialog.NativeRuntimePath||settings.SemanticNativeModelPath!=dialog.NativeModelPath;
            bool mediaChanged=System.Text.Json.JsonSerializer.Serialize(settings.Media)!=System.Text.Json.JsonSerializer.Serialize(dialog.Media);
            bool nativeChanged=settings.SemanticBackend!=dialog.Backend||settings.SemanticNativeDevice!=dialog.NativeDevice||mediaRuntimeChanged;
            bool scopeChanged=settings.SemanticScope!=dialog.Scope;
            // Active work owns immutable ContentReader / semantic snapshots.
            // Persist now; later work captures the new options at its boundary.
            bool busy=indexingBusy||applyingFileChanges||semanticBusy||queryBusy||checkingSemanticProfile;
            bool keyChanged=dialog.Modifiers!=settings.HotkeyModifiers||dialog.VirtualKey!=settings.HotkeyKey;
            bool windowsKeyChanged=settings.UseWindowsKey!=dialog.UseWindowsKey;
            bool startupChanged=settings.StartWithWindows!=dialog.Startup;
            bool engineChanged=settings.SemanticMode!=dialog.SemanticMode||settings.SemanticDevice!=dialog.Device||nativeChanged;
            bool appearanceChanged=settings.BrandColor!=dialog.BrandColor||settings.IconPack!=dialog.IconPack||settings.ThemeMode!=dialog.SelectedTheme;
            bool languageChanged=ScoutLocalization.NormalizeLanguage(settings.UILanguage)!=dialog.UILanguage;
            bool glassChanged=settings.UseBackdrop!=dialog.Backdrop||settings.BackdropTint!=dialog.Tint;
            bool fontChanged=settings.Typeface!=dialog.Typeface;
            bool animationsChanged=settings.UseAnimations!=dialog.Animations;
            bool disablingSemantics=settings.SemanticEnabled&&!dialog.Semantic;
            bool forgettingQueryLearning=settings.QueryLearningEnabled&&!dialog.QueryLearning;
            if(keyChanged)
            {
                Native.UnregisterHotKey(source.Handle,1);
                if(!Native.RegisterHotKey(source.Handle,1,0x4000|dialog.Modifiers,dialog.VirtualKey))
                {
                    if(!hotkeyCapture)hotkeyAvailable=Native.RegisterHotKey(source.Handle,1,0x4000|previousModifiers,previousKey);
                    dialog.RestoreHotkey(previousModifiers,previousKey);
                    dialog.SetSaveStatus(false,"La combinación está ocupada. Se conserva el atajo anterior.");return;
                }
                keyApplied=true;hotkeyAvailable=true;
                if(hotkeyCapture){Native.UnregisterHotKey(source.Handle,1);hotkeyAvailable=false;}
            }
            if(startupChanged)
            {
                // The shared registry contract can reject a foreign entry. Keep
                // the live preferences unchanged until the durable write succeeds.
                settings.StartWithWindows=dialog.Startup;
                try{ApplyStartup();startupApplied=true;}
                finally{settings.StartWithWindows=previousStartup;}
            }
            dialog.SaveTo(settings);persisted=true;UpdatePreferencesEnginePaths(dialog);
            if(mediaChanged||mediaRuntimeChanged)
            {ConfigureMediaExtraction();Interlocked.Exchange(ref dirty,1);changedAt=DateTime.UtcNow;}
            if(forgettingQueryLearning)ForgetQueryPreferencesAsync().Observe("forget-query-preferences");
            if(windowsKeyChanged&&!hotkeyCapture)ApplyWindowsKey();
            if(engineChanged&&!semanticBusy&&!queryBusy&&!checkingSemanticProfile)ReleaseWorker();
            if(disablingSemantics){semanticCancellation?.Cancel();queryCancellation?.Cancel();if(!semanticBusy&&!queryBusy&&!checkingSemanticProfile)ReleaseWorker();}
            if(appearanceChanged)ApplyAppearance();
            if(languageChanged){ApplyUiLanguage();dialog.RefreshLanguage();}
            if(glassChanged)ApplyWindowMaterials();
            dialog.SetBackdropStatus(settings.UseBackdrop,backdropActive,backdropStatus);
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
            if(persisted){dialog.SetApplyError("Los ajustes se guardaron, pero no pudieron aplicarse por completo. Reinicia Scout. "+ex.Message);return;}
            string rollbackError="";
            if(startupApplied)
            {
                try{ApplyStartup();}
                catch(Exception rollback){rollbackError=" No se pudo restaurar el inicio de Windows: "+rollback.Message;}
            }
            if(keyApplied&&source is not null)
            {
                Native.UnregisterHotKey(source.Handle,1);
                hotkeyAvailable=!hotkeyCapture&&Native.RegisterHotKey(source.Handle,1,0x4000|previousModifiers,previousKey);
            }
            dialog.SetSaveStatus(false,"No se guardaron los cambios: "+ex.Message+rollbackError);
        }
    }
}
