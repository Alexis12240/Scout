using System.Text.Json;

namespace Scout.Core;

/// <summary>Portable manifests resolve against their own directory, never the working directory.
/// Explicit absolute paths remain compatible with existing user profiles. Discovery does not
/// execute or certify artifacts; the native/media backends still verify their pinned hashes.</summary>
public static class RuntimeAssetPaths
{
    public const int MaximumManifestBytes = 32768;

    public static T ReadManifest<T>(string manifest)
    {
        using var input = File.OpenRead(manifest);
        using var bytes = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, MaximumManifestBytes + 1 - bytes.Length))) > 0)
        {
            bytes.Write(buffer, 0, read);
            if (bytes.Length > MaximumManifestBytes) throw new InvalidDataException("Manifiesto de dependencias demasiado grande.");
        }
        try { return JsonSerializer.Deserialize<T>(bytes.ToArray()) ?? throw new InvalidDataException("Manifiesto de dependencias vacío."); }
        catch (JsonException error) { throw new InvalidDataException("Manifiesto de dependencias inválido.", error); }
    }

    public static string Resolve(string manifest, string path, bool relativeOnly = false)
    {
        if (!Path.IsPathFullyQualified(manifest)) throw new ArgumentException("El manifiesto requiere una ruta absoluta.", nameof(manifest));
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("Falta la ruta de una dependencia.");
        if (!relativeOnly && Path.IsPathFullyQualified(path)) return Path.GetFullPath(path);
        // Treat both separators as structural, including when inspecting a Windows bundle on Linux.
        var parts = path.Replace('\\', '/').Split('/');
        if (parts.Any(part => part.Length == 0 || part is "." or ".." || part.Contains(':') || part.Any(c => c < ' ')))
            throw new InvalidDataException("Ruta relativa de dependencia inválida.");
        var directory = Path.GetDirectoryName(Path.GetFullPath(manifest))!;
        // Relative manifests cannot escape through a symlink/reparse point. Also inspect
        // the manifest directory's ancestors, since the bundle itself could be a link.
        for (DirectoryInfo? ancestor = new(directory); ancestor is not null; ancestor = ancestor.Parent)
            RejectLink(ancestor.FullName);
        string resolved = directory;
        foreach (var part in parts) { resolved = Path.Combine(resolved, part); RejectLink(resolved); }
        return resolved;
    }

    static void RejectLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Una dependencia relativa atraviesa un enlace.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    public static MediaArtifact Resolve(string manifest, MediaArtifact? artifact)
    {
        if (artifact is null) throw new InvalidDataException("Falta un artefacto en el manifiesto.");
        var resolved = new MediaArtifact
        {
            Path = Resolve(manifest, artifact.Path), Sha256 = artifact.Sha256,
            Build = artifact.Build, License = artifact.License
        };
        if (!resolved.IsConfigured) throw new InvalidDataException("Contrato de artefacto incompleto.");
        return resolved;
    }

    public static void ValidateDependencies(IReadOnlyDictionary<string, string>? dependencies)
    {
        if (dependencies is null) throw new InvalidDataException("Falta el inventario de dependencias.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, hash) in dependencies)
            if (string.IsNullOrWhiteSpace(name) || name.Contains('/') || name.Contains('\\') || name.Contains(':')
                || name is "." or ".." || name.Any(c => c < ' ') || !names.Add(name)
                || hash is not { Length: 64 } || !hash.All(Uri.IsHexDigit))
                throw new InvalidDataException("Nombre o hash de dependencia inválido.");
    }

    sealed record Bundle(int SchemaVersion, string RuntimePath, string ModelPath);

    public static bool TryFindInstalled(string appBase, out string runtime, out string model)
    {
        runtime = model = "";
        if (!Path.IsPathFullyQualified(appBase)) return false;
        string manifest = Path.Combine(appBase, "runtime", "scout-runtime.json");
        if (!File.Exists(manifest)) return false;
        var bundle = ReadManifest<Bundle>(manifest);
        if (bundle.SchemaVersion != 1) throw new InvalidDataException("Versión de paquete nativo no compatible.");
        string server = Resolve(manifest, bundle.RuntimePath, relativeOnly: true);
        string weights = Resolve(manifest, bundle.ModelPath, relativeOnly: true);
        string nativeDirectory = Path.GetDirectoryName(server)!;
        if (!File.Exists(server) || !File.Exists(weights) || !File.Exists(Path.Combine(nativeDirectory, "llama.dll"))
            || !File.Exists(Path.Combine(nativeDirectory, "..", "llama-b11671-bin-win-vulkan-x64.zip")))
            throw new InvalidDataException("Paquete nativo incompleto: prepara de nuevo las dependencias de esta instalación.");
        runtime = server; model = weights;
        return true;
    }
}
