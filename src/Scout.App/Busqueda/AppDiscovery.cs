using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    readonly List<FileSystemWatcher> appWatchers = [];
    readonly DispatcherTimer appTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    bool appsDirty = true;
    bool refreshingApps;
    bool appIconsPrewarmed;
    readonly HashSet<string> changedApps = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> appSignatures = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Threading.SemaphoreSlim metadataGate = new(1);
    DateTime appChanged = DateTime.MinValue;
    DateTime lastAppScan = DateTime.MinValue;
    string appDiscoveryError = "";

    sealed record CachedAppEntry(string Title, string Path, string Detail, string Preview, string Kind);

    static string AppCatalogCachePath() => Path.Combine(ScoutSettings.DataDirectory, "apps-cache-v1.json");

    internal bool TryLoadCachedApps()
    {
        if (apps.Count > 0) return true;
        try
        {
            string path = AppCatalogCachePath();
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return false;
            var entries = System.Text.Json.JsonSerializer.Deserialize<List<CachedAppEntry>>(File.ReadAllText(path));
            if (entries is null || entries.Count == 0) return false;
            var loaded = new List<Hit>(entries.Count);
            foreach (var e in entries)
            {
                if (!string.IsNullOrWhiteSpace(e.Title) && !string.IsNullOrWhiteSpace(e.Path))
                    loaded.Add(new Hit(e.Title, e.Path, e.Detail ?? "Apps", e.Preview ?? AppPreviews.StartMenu, e.Kind ?? HitKinds.App));
            }
            if (loaded.Count == 0) return false;
            apps = loaded;
            return true;
        }
        catch
        {
            return false;
        }
    }

    static void SaveAppCatalogCache(IReadOnlyList<Hit> catalogue)
    {
        if (catalogue.Count == 0) return;
        try
        {
            string dir = ScoutSettings.DataDirectory;
            Directory.CreateDirectory(dir);
            string path = AppCatalogCachePath();
            string tmp = path + ".tmp";
            var entries = catalogue.Select(h => new CachedAppEntry(h.Title, h.Path, h.Project, h.Preview, h.Kind)).ToList();
            File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(entries));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            // Non-critical startup cache; live discovery remains authoritative.
        }
    }

    void WatchApps()
    {
        ResourceGovernor.Process.SetPerformanceMode(settings.SemanticMode);
        foreach (string root in Launcher.AppRoots())
        {
            try
            {
                var watcher = new FileSystemWatcher(root, "*.lnk")
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                };
                void Dirty(string? path) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (path is not null)
                    {
                        changedApps.Add(path);
                    }
                    else
                    {
                        foreach (var app in apps)
                        {
                            changedApps.Add(app.Path);
                        }
                    }
                    appsDirty = true;
                    appChanged = DateTime.UtcNow;
                }));
                watcher.Created += (_, e) => Dirty(e.FullPath);
                watcher.Deleted += (_, e) => Dirty(e.FullPath);
                watcher.Renamed += (_, e) =>
                {
                    Dirty(e.OldFullPath);
                    Dirty(e.FullPath);
                };
                watcher.Changed += (_, e) => Dirty(e.FullPath);
                watcher.Error += (_, _) => Dirty(null);
                watcher.EnableRaisingEvents = true;
                appWatchers.Add(watcher);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
        appTimer.Tick += async (_, _) =>
        {
            if (systemResume.ShouldDeferBackgroundWork && apps.Count > 0)
            {
                return;
            }
            // A periodic catalogue pass can wait until input and the island transition settle.
            if (IslandsInMotion || searchTimer.IsEnabled || queryBusy || actionPanelOpen || internalPageOpen) return;
            if (!refreshingApps && ((appsDirty && DateTime.UtcNow - appChanged > TimeSpan.FromSeconds(2)) || (appsToReview && !ForegroundUse.Active && DateTime.UtcNow - lastAppScan > TimeSpan.FromMinutes(1))))
            {
                await RefreshApps();
            }
        };
        appTimer.Start();
    }

    bool appsToReview = true;
    /// <summary>Opening Scout asks for the applications to be looked at again, once nobody is typing and nothing moves:
    /// reading hundreds of shortcuts while the bar comes out takes frames from it. A new one in the Start menu does not wait.</summary>
    void ReviewAppsLater()
    {
        appsToReview = true;
        if (apps.Count == 0) RefreshApps().Observe("apps-open");
    }

    async Task RefreshApps(bool force = false)
    {
        if (refreshingApps || exiting)
        {
            return;
        }
        if (!force && apps.Count > 0 && systemResume.ShouldDeferBackgroundWork)
        {
            return;
        }
        if (!force && !appsDirty && DateTime.UtcNow - lastAppScan < TimeSpan.FromMinutes(1))
        {
            return;
        }
        refreshingApps = true;
        appsDirty = appsToReview = false;
        try
        {
            var dirtyApps = changedApps.ToHashSet(StringComparer.OrdinalIgnoreCase);
            changedApps.Clear();
            foreach (string dirtyPath in dirtyApps)
            {
                ShortcutMetadata.Invalidate(dirtyPath);
                FileIcons.Invalidate(dirtyPath);
            }
            var previousSignatures = new Dictionary<string, string>(appSignatures, StringComparer.OrdinalIgnoreCase);
            var snapshot = await Task.Run(() =>
            {
                var catalogue = Launcher.Apps();
                var signatures = catalogue
                    .Select(a => a.Path)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(path => path, AppSignature, StringComparer.OrdinalIgnoreCase);
                return (Catalogue: catalogue, Signatures: signatures);
            });
            if (exiting)
            {
                return;
            }
            var found = snapshot.Catalogue;
            bool changed = !apps.Select(a => (a.Title, a.Path)).SequenceEqual(found.Select(a => (a.Title, a.Path)));
            apps = found;
            lastAppScan = DateTime.UtcNow;
            appDiscoveryError = "";
            if (changed || !File.Exists(AppCatalogCachePath()))
            {
                _ = Task.Run(() => SaveAppCatalogCache(found));
            }
            var refresh = found
                .Where(a => force || dirtyApps.Contains(a.Path) || !previousSignatures.TryGetValue(a.Path, out var signature) || signature != snapshot.Signatures[a.Path])
                .ToList();
            foreach (var app in refresh)
            {
                ShortcutMetadata.Invalidate(app.Path);
                FileIcons.Invalidate(app.Path);
            }
            foreach (string removed in previousSignatures.Keys.Except(snapshot.Signatures.Keys, StringComparer.OrdinalIgnoreCase))
            {
                ShortcutMetadata.Invalidate(removed);
                FileIcons.Invalidate(removed);
            }
            appSignatures.Clear();
            foreach (var pair in snapshot.Signatures)
            {
                appSignatures[pair.Key] = pair.Value;
            }
            if (refresh.Count > 0)
            {
                _ = WarmAppMetadata(refresh);
            }
            if (!appIconsPrewarmed && found.Count > 0)
            {
                appIconsPrewarmed = true;
                _ = PrewarmAppIconsAsync(found.Select(a => a.Path).ToArray());
            }
            if (changed)
            {
                if (!webVisible && preview is null && !semanticResultsVisible && !queryBusy && resultRefresh.ForegroundSearches == 0 && !searchTimer.IsEnabled && (mode is SearchModes.All or SearchModes.Apps or SearchModes.Favorites))
                {
                    await RefreshResults(background: true);
                }
                // Resolve COM metadata away from typing/rendering; the UI reads cached targets only.
                await RefreshRunning();
            }
        }
        catch (Exception ex)
        {
            appDiscoveryError = ex.Message;
            lastAppScan = DateTime.UtcNow;
        }
        finally
        {
            refreshingApps = false;
        }
    }

    /// <summary>Computes a signature covering the shortcut file, resolved target, icon file, and icon index.</summary>
    internal static string AppSignature(string path)
    {
        var metadata = ShortcutMetadata.Cached(path);
        return LauncherSelection.ComputeAppSignature(path, metadata?.Target, metadata?.Icon, metadata?.Index ?? 0);
    }

    async Task WarmAppMetadata(List<Hit> found)
    {
        await metadataGate.WaitAsync();
        if (exiting)
        {
            metadataGate.Release();
            return;
        }
        try
        {
            var signatures = await Task.Run(() =>
            {
                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var app in found)
                {
                    if (exiting)
                    {
                        break;
                    }
                    ShortcutMetadata.Read(app.Path);
                    values[app.Path] = AppSignature(app.Path);
                }
                return values;
            });
            if (!exiting)
            {
                foreach (var pair in signatures)
                {
                    if (appSignatures.ContainsKey(pair.Key) && !changedApps.Contains(pair.Key))
                    {
                        appSignatures[pair.Key] = pair.Value;
                    }
                }
                var refreshedPaths = found.Select(a => a.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var row in results.Visible.Where(r => r.Hit.Kind == HitKinds.App && refreshedPaths.Contains(r.Hit.Path)))
                {
                    row.RefreshIcon();
                }
                await RefreshRunning();
            }
        }
        catch (Exception ex)
        {
            appDiscoveryError = "Metadatos: " + ex.Message;
        }
        finally
        {
            metadataGate.Release();
        }
    }

    async Task PrewarmAppIconsAsync(string[] paths)
    {
        const int maxPrewarm = 384;
        try
        {
            await Task.Run(async () =>
            {
                using var gate = new System.Threading.SemaphoreSlim(2);
                var tasks = new List<Task>(Math.Min(paths.Length, maxPrewarm));
                foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase).Take(maxPrewarm))
                {
                    if (exiting)
                    {
                        break;
                    }
                    if (FileIcons.TryGetCached(path) is not null)
                    {
                        continue;
                    }
                    await gate.WaitAsync().ConfigureAwait(false);
                    if (exiting)
                    {
                        gate.Release();
                        break;
                    }
                    tasks.Add(Task.Run(async () =>
                    {
                        try
                        {
                            if (!exiting)
                            {
                                await FileIcons.GetAsync(path).ConfigureAwait(false);
                            }
                        }
                        catch
                        {
                        }
                        finally
                        {
                            gate.Release();
                        }
                    }));
                }
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    void StopAppDiscovery()
    {
        appTimer.Stop();
        foreach (var watcher in appWatchers)
        {
            watcher.Dispose();
        }
        appWatchers.Clear();
    }
}
