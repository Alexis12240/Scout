using System;
using System.IO;

/// <summary>
/// Where checks create throwaway fixtures. A fixture must not sit in a folder another
/// program watches: such tools open new files, which changes their NTFS USN (so Scout's
/// revision-pinned hashing correctly restarts) or keeps them open. The repository is often
/// such a folder, so fixtures go to %LOCALAPPDATA%\ScoutChecks, outside it and apart from
/// Scout's own data folder. SCOUT_CHECKS_SCRATCH overrides the location.
/// </summary>
static class CheckScratch
{
    internal static string Root=>Environment.GetEnvironmentVariable("SCOUT_CHECKS_SCRATCH") is { Length: >0 } configured
        ? Path.GetFullPath(configured)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ScoutChecks");

    /// <summary>A new, unique fixture folder path; the caller creates and deletes it.</summary>
    internal static string New(string prefix)=>Path.Combine(Root,prefix+Guid.NewGuid().ToString("N"));
}
