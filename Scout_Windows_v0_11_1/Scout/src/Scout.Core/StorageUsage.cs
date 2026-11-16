using System.Globalization;
namespace Scout.Core;

public sealed record StorageBucket(string Name, string Location, long Bytes, int Files, int Unreadable, bool Shared = false);
public sealed record StorageIndexFile(string Name, string Path, long Bytes, string Role);
public sealed record StorageSnapshot(IReadOnlyList<StorageBucket> Buckets, IReadOnlyList<StorageIndexFile>? IndexFiles = null)
{
    public long ExclusiveBytes => Buckets.Where(x => !x.Shared).Sum(x => x.Bytes);
    public long SharedBytes => Buckets.Where(x => x.Shared).Sum(x => x.Bytes);
    public bool Incomplete => Buckets.Any(x => x.Unreadable > 0);
}

/// <summary>Read-only logical file sizes. Never follows directory/file reparse points or deletes user data.</summary>
public static class StorageUsage
{
    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = Math.Max(0, bytes); int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return value.ToString(unit == 0 ? "0" : "0.0", CultureInfo.CurrentCulture) + " " + units[unit];
    }

    public static StorageSnapshot Measure(string application, string data, string? modelCache = null, CancellationToken cancellation = default)
    {
        var buckets = new List<MutableBucket>();
        var indexFiles = new List<StorageIndexFile>();
        MutableBucket Add(string name, string path, bool shared = false)
        {
            var bucket = new MutableBucket(name, path, shared); buckets.Add(bucket); return bucket;
        }
        var app = Add("Aplicación", application);
        var runtime = Add("Entorno semántico · Python y dependencias", Path.Combine(data, "semantic-runtime"));
        var indexes = Add("Índices · bases de datos y archivos WAL", data);
        var models = Add("Modelos locales", Path.Combine(data, "models"));
        var cache = Add("Cachés · iconos y miniaturas", data);
        var other = Add("Ajustes, registros y otros datos", data);
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        void Walk(string root, Func<string, MutableBucket> classify, MutableBucket fallback)
        {
            if (!Directory.Exists(root)) return;
            var stack = new Stack<string>(); stack.Push(root);
            while (stack.TryPop(out var directory))
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                    {
                        cancellation.ThrowIfCancellationRequested();
                        try
                        {
                            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            if ((entry.Attributes & FileAttributes.Directory) != 0) { stack.Push(entry.FullName); continue; }
                            if (!seen.Add(Path.GetFullPath(entry.FullName))) continue;
                            var bucket = classify(entry.FullName); bucket.Bytes += ((FileInfo)entry).Length; bucket.Files++;
                            if(ReferenceEquals(bucket,indexes))
                            {
                                var name=entry.Name.ToLowerInvariant();
                                var role=name.EndsWith("-wal")?"Registro WAL · cambios pendientes de consolidar":name.EndsWith("-shm")?"Coordinación SQLite":name.StartsWith("semantic")?"Contenido y vectores semánticos":name.StartsWith("index")?"Nombres y búsqueda de texto":"Base de datos";
                                indexFiles.Add(new(entry.Name,entry.FullName,((FileInfo)entry).Length,role));
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { fallback.Unreadable++; }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { fallback.Unreadable++; }
            }
        }
        MutableBucket Classify(string path)
        {
            var relative = Path.GetRelativePath(data, path).Replace('\\', '/');
            var first = relative.Split('/')[0].ToLowerInvariant();
            if (first == "semantic-runtime") return runtime;
            if (first is "models" or "model") return models;
            if (first is "icons" or "thumbnails" or "cache" or "webview2" or "webprofile" || first.EndsWith(".webview2")) return cache;
            var name = Path.GetFileName(path).ToLowerInvariant();
            if (name.Contains(".sqlite") || name.EndsWith(".db") || name.EndsWith(".db-wal") || name.EndsWith(".db-shm")) return indexes;
            return other;
        }
        // Data first prevents nested installations being attributed twice.
        Walk(data, Classify, other);
        Walk(application, _ => app, app);
        if (!string.IsNullOrWhiteSpace(modelCache))
        {
            var shared = Add("Caché del modelo en Hugging Face · compartida", modelCache, true);
            Walk(modelCache, _ => shared, shared);
        }
        return new StorageSnapshot(buckets.Select(x => new StorageBucket(x.Name, x.Path, x.Bytes, x.Files, x.Unreadable, x.Shared)).ToArray(), indexFiles.OrderByDescending(x=>x.Bytes).ToArray());
    }

    public static string ModelCacheDirectory()
    {
        var hub = Environment.GetEnvironmentVariable("HF_HUB_CACHE");
        if (string.IsNullOrWhiteSpace(hub))
        {
            var home = Environment.GetEnvironmentVariable("HF_HOME");
            hub = !string.IsNullOrWhiteSpace(home) ? Path.Combine(home, "hub") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "huggingface", "hub");
        }
        return Path.Combine(hub, "models--google--embeddinggemma-2");
    }

    sealed class MutableBucket(string name, string path, bool shared)
    {
        public string Name = name, Path = path;
        public bool Shared = shared;
        public long Bytes;
        public int Files, Unreadable;
    }
}
