namespace Scout.Core;

public sealed partial class IndexStore
{
    // The configured scope is read by every access check: search admission, the
    // sweep, the scout_access SQL function and gap recovery. Building a new
    // ContentAccessPolicy (and normalizing every exclusion) per row was pure
    // overhead, so an immutable snapshot is cached and rebuilt whenever either
    // input is replaced. Every assignment replaces the reference (ConfigureAccess,
    // the sweeps and the ExcludedFolders setter), so reference equality is an
    // exact invalidation signal. The filesystem part of each check (ancestor
    // attributes, the opened handle, its final path and identity) is unchanged
    // and still runs on every call: caching it would change access decisions.
    sealed class AccessScope
    {
        public required string[]? Roots { get; init; }
        public required IReadOnlyList<string> Exclusions { get; init; }
        public required string[] ExclusionFullPaths { get; init; }
        public required ContentAccessPolicy Policy { get; init; }
    }

    // Roots and exclusions are published together as one immutable pair, so a
    // concurrent check never combines new roots with the previous exclusions (or
    // the reverse) while ConfigureAccess replaces both.
    sealed record AccessInputs(string[]? Roots, IReadOnlyList<string> Exclusions);
    volatile AccessInputs accessInputs = new(null, Array.Empty<string>());
    volatile AccessScope? accessScope;

    string[]? accessRoots
    {
        get => accessInputs.Roots;
        set => PublishAccess(current => current with { Roots = value });
    }

    public IReadOnlyList<string> ExcludedFolders
    {
        get => accessInputs.Exclusions;
        set => PublishAccess(current => current with { Exclusions = value });
    }

    readonly object accessPublication = new();
    // Serialized so two writers replacing different halves never lose one.
    void PublishAccess(Func<AccessInputs, AccessInputs> update)
    {
        lock (accessPublication)
        {
            accessInputs = update(accessInputs);
            accessScope = null;
        }
    }

    // Returns null when the inputs cannot be frozen: no configured roots (the
    // row's root is the scope), relative paths (they resolve against the
    // working directory at the moment of each check) or invalid paths (the
    // uncached path must throw at exactly the same call sites as before).
    AccessScope? CurrentAccessScope()
    {
        var inputs = accessInputs;
        var roots = inputs.Roots;
        var exclusions = inputs.Exclusions;
        var scope = accessScope;
        if (scope is not null && ReferenceEquals(scope.Roots, roots) && ReferenceEquals(scope.Exclusions, exclusions))
            return scope;
        if (roots is null || !roots.All(IsFrozenPath) || !exclusions.All(IsFrozenPath))
            return null;
        try
        {
            scope = new AccessScope
            {
                Roots = roots,
                Exclusions = exclusions,
                ExclusionFullPaths = exclusions.Select(System.IO.Path.GetFullPath).ToArray(),
                Policy = new ContentAccessPolicy(roots, exclusions)
            };
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
        accessScope = scope;
        return scope;
    }

    static bool IsFrozenPath(string path)
        => !string.IsNullOrEmpty(path) && System.IO.Path.IsPathFullyQualified(path);

    ContentAccessPolicy AccessPolicy(string root)
    {
        var inputs = accessInputs;
        return CurrentAccessScope()?.Policy ?? new ContentAccessPolicy(inputs.Roots ?? [root], inputs.Exclusions);
    }

    // Lazy on the uncached path so a match short-circuits before later entries
    // are normalized, as the original per-call expression did.
    IEnumerable<string> ExcludedFullPaths()
    {
        var exclusions = accessInputs.Exclusions;
        return CurrentAccessScope()?.ExclusionFullPaths ?? exclusions.Select(System.IO.Path.GetFullPath);
    }
}
