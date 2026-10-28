using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    CatalogCoordinator? catalogCoordinator;
    bool catalogConfigurationChanging;
    // Accessed on the WPF dispatcher; domain operations run in the coordinator.
    CatalogCoordinator Catalog => catalogCoordinator ??= new CatalogCoordinator(store,pdfText:PdfText);

    Task ApplyCatalogPreferencesAsync(IEnumerable<string> roots, IEnumerable<string> exclusions)
    {
        // The editor may close/dispose immediately after this callback returns.
        var selected = roots.ToList(); var excluded = exclusions.ToList();
        return backendActivities.RunAsync(() => ApplyCatalogPreferencesCore(selected, excluded));
    }

    async Task ApplyCatalogPreferencesCore(List<string> selected, List<string> excluded)
    {
        if (exiting || catalogConfigurationChanging) return;
        // Work may have started while the folder editor was open.
        if (indexingBusy || semanticBusy || queryBusy || authorizingNtfs || preparingNtfs)
        { Notify("Pausa la indexación y espera a que termine antes de aplicar las carpetas."); return; }
        catalogConfigurationChanging = true;
        var previousRoots = settings.Roots.ToList();
        var previousExclusions = settings.ExcludedFolders.ToList();
        bool previousPaused = paused, committed = false;
        try
        {
            // The explicit catalog generation rejects stale timer requests while
            // settings still describe the previous roots during physical drain.
            await backgroundMaintenance.SuspendAndDrainAsync();
            await Catalog.ConfigureAccessAsync(selected, excluded);
            if (exiting) return;
            settings.Roots = selected; settings.ExcludedFolders = excluded;
            settings.Save(); committed = true; paused = false;
            ntfsRuntime.ResetAfterDrain();
            UpdateRoots(); ResetWatchers();
            WakeBackgroundMaintenance();
            try { await ApplyExplicitRetention(); }
            catch (Exception error)
            {
                if (!exiting) Notify("Las carpetas se guardaron; queda pendiente limpiar derivados: " + error.Message);
            }
        }
        catch (Exception error)
        {
            if (!committed)
            {
                settings.Roots = previousRoots; settings.ExcludedFolders = previousExclusions;
                paused = previousPaused;
                if (!exiting)
                {
                    try
                    {
                        await Catalog.ConfigureAccessAsync(previousRoots, previousExclusions);
                        // Save is atomic, but restore the previous persisted policy
                        // explicitly if the failed implementation wrote before throwing.
                        settings.Save();
                    }
                    catch (Exception rollback)
                    {
                        paused = true;
                        Notify("No se pudo restaurar la configuración de carpetas; indexación pausada: " + rollback.Message);
                        return;
                    }
                }
            }
            if (!exiting) Notify(committed
                ? "Las carpetas se guardaron; falta actualizar su presentación: " + error.Message
                : "No se guardaron los cambios de carpetas: " + error.Message);
        }
        finally { backgroundMaintenance.Resume();catalogConfigurationChanging = false; }
        if (committed && !exiting)
        {
            await PrepareNtfsRuntimeAtStartup();
            backgroundMaintenance.Wake(BackgroundMaintenanceKind.NtfsRuntime);
            try { await IndexNow(); }
            catch (Exception error) { if (!exiting) Notify("Las carpetas se guardaron; no se pudo iniciar su comprobación: " + error.Message); }
        }
    }
}
