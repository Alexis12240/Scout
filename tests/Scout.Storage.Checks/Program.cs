using Scout.Core;
// Preserve this tiny, isolated fixture for inspection; measurement itself never
// removes files, including reparse entries whose cleanup may be restricted.
var root = Path.GetFullPath(Path.Combine(".evaluation", "Scout-storage-" + Guid.NewGuid()));
{
    var app = Path.Combine(root,"app"); var data = Path.Combine(root,"data"); var model = Path.Combine(root,"model");
    void Put(string path, int size) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path,new byte[size]); }
    Put(Path.Combine(app,"Scout.exe"),11); Put(Path.Combine(data,"index.sqlite"),13);
    Put(Path.Combine(data,"semantic.sqlite-wal"),17); Put(Path.Combine(data,"semantic-runtime","torch.dll"),19);
    Put(Path.Combine(data,"icons","x.png"),23); Put(Path.Combine(data,"settings.json"),29);
    Put(Path.Combine(model,"blobs","weights"),31);
    try { Directory.CreateDirectory(Path.Combine(model,"snapshots")); File.CreateSymbolicLink(Path.Combine(model,"snapshots","weights"),Path.Combine(model,"blobs","weights")); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { }
    var measured = StorageUsage.Measure(app,data,model);
    if (measured.ExclusiveBytes != 112 || measured.SharedBytes != 31) throw new Exception("Storage double-counted/misclassified entries.");
    if (measured.Buckets.Single(b=>b.Name.StartsWith("Índices")).Bytes != 30) throw new Exception("WAL missing.");
    if(measured.IndexFiles?.Count!=2 || measured.IndexFiles.Single(f=>f.Name.EndsWith("-wal")).Bytes!=17)throw new Exception("Index/WAL detail missing.");
    var overlap = StorageUsage.Measure(root,data,model);
    if (overlap.ExclusiveBytes + overlap.SharedBytes != 143) throw new Exception("Overlapping roots counted twice.");
    using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
    try { StorageUsage.Measure(app,data,model,cancelled.Token); throw new Exception("Cancellation ignored."); } catch (OperationCanceledException) { }
    Put(Path.Combine(app,"runtime","weights.gguf"),101);Put(Path.Combine(app,"runtime","llama","llama.dll"),103);
    Put(Path.Combine(app,"runtime","speech-models","asr.bin"),107);Put(Path.Combine(data,"HtmlPreviewProfile","Cache","item"),109);
    var native=Path.Combine(root,"native");Put(Path.Combine(native,"ScoutNtfs.exe"),113);
    var external=Path.Combine(root,"external","custom.gguf");Put(external,127);
    bool hardlink=false;
    if(OperatingSystem.IsWindows())
    {
        hardlink=Native.CreateHardLink(Path.Combine(app,"alias.exe"),Path.Combine(app,"Scout.exe"),IntPtr.Zero);
        if(!hardlink)throw new Exception("Hard-link fixture failed: "+System.Runtime.InteropServices.Marshal.GetLastWin32Error());
    }
    var classified=StorageUsage.Measure(app,data,model,externalFiles:[external,Path.Combine(app,"Scout.exe")],nativeService:native);
    if(classified.ExclusiveBytes!=645||classified.SharedBytes!=158)throw new Exception("Runtime/model/external roots or hard links counted incorrectly.");
    if(classified.Buckets.Single(b=>b.Key=="Models").Bytes!=208||classified.Buckets.Single(b=>b.Key=="Runtime").Bytes!=122||classified.Buckets.Single(b=>b.Key=="Cache").Bytes!=132)throw new Exception("Installed runtime/model/cache classification incorrect.");
    if(classified.Volumes.Sum(v=>v.ScoutBytes)!=803||classified.Volumes.Any(v=>v.TotalBytes is {} total&&v.FreeBytes+v.UsedBytes!=total))throw new Exception("Volume attribution/drive arithmetic invalid.");
    var bounded=StorageUsage.Measure(app,data,model,limits:new(MaxEntries:2));
    if(!bounded.LimitReached||!bounded.Incomplete||bounded.ExclusiveBytes>=classified.ExclusiveBytes)throw new Exception("Entry bound failed or partial measurement hidden.");
    var detailBound=StorageUsage.Measure(app,data,model,limits:new(MaxIndexDetails:1));
    if(detailBound.IndexFiles?.Count!=1||detailBound.IndexFiles[0].Bytes!=17)throw new Exception("Largest index detail bound failed.");
    var missing=StorageUsage.Measure(Path.Combine(root,"missing-app"),Path.Combine(root,"missing-data"));
    if(!missing.Buckets.Single(b=>b.Key=="Application").Missing||!missing.Buckets.Single(b=>b.Key=="Profile").Missing)throw new Exception("Missing locations reported as measured instead of absent.");
    if(new StorageVolume("fixture",1000,200,100).OtherBytes!=700||new StorageVolume("fixture",1000,200,900).OtherBytes!=0||new StorageVolume("fixture",null,null,100).OtherBytes is not null)throw new Exception("Unknown disk values or logical-size clamp incorrect.");
    string link=Path.Combine(root,"linked-root");bool linked=false;
    try{Directory.CreateSymbolicLink(link,app);linked=true;}catch(Exception e) when(e is IOException or UnauthorizedAccessException or PlatformNotSupportedException){}
    if(!linked&&OperatingSystem.IsWindows())
    {
        // Junction creation needs no symlink privilege. Both endpoints are
        // generated fixture paths, never a user-provided command or data path.
        using var process=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
        {Arguments="/d /c mklink /J \""+link+"\" \""+app+"\"",UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true})!;
        process.WaitForExit();linked=process.ExitCode==0;
        if(!linked)throw new Exception("Junction fixture creation failed.");
    }
    if(linked)
    {
        var skipped=StorageUsage.Measure(link,Path.Combine(root,"missing-data"));
        if(skipped.ExclusiveBytes!=0||skipped.Buckets.Single(b=>b.Key=="Application").SkippedLinks!=1||!skipped.Incomplete)throw new Exception("Measurement followed a root reparse point.");
        var nested=StorageUsage.Measure(Path.Combine(link,"runtime"),Path.Combine(root,"missing-data"));
        if(nested.ExclusiveBytes!=0||!nested.Incomplete)throw new Exception("Measurement followed a linked ancestor of its root.");
    }
    Console.WriteLine("PASS storage: categories, WAL, bounded details, runtime/model split, drive attribution, unknown values, overlap, hardlinks="+hardlink+", rootlinks="+linked+", bounds and cancellation.");

    // Duplicate detection, canonical keeper selection, NTFS hard-link unification, and clutter scan
    // Use a neutral temp root (no dot-prefixed or Scout-prefixed segments, which StorageCleanupPolicy protects).
    var dupRoot = Path.Combine(Path.GetTempPath(), "dup-fixture-" + Guid.NewGuid().ToString("N"));
    try
    {
    var docsDir = Path.Combine(dupRoot, "Documents");
    var dlDir = Path.Combine(dupRoot, "Downloads");
    var emptyDir = Path.Combine(dupRoot, "EmptyFolder");
    var cacheDir = Path.Combine(dupRoot, "old-proj", "node_modules");
    Directory.CreateDirectory(docsDir);
    Directory.CreateDirectory(dlDir);
    Directory.CreateDirectory(emptyDir);
    Directory.CreateDirectory(cacheDir);

    byte[] payloadA = Enumerable.Range(0, 80_000).Select(i => (byte)((i * 31 + 7) & 0xFF)).ToArray();
    byte[] payloadB = (byte[])payloadA.Clone();
    payloadB[40_000] ^= 0xFF; // same size & same head+tail 16 KiB, differs in middle!

    string keeperPath = Path.Combine(docsDir, "report.pdf");
    string copyPath = Path.Combine(dlDir, "report (1).pdf");
    string midDiffPath = Path.Combine(docsDir, "report-edited.pdf");
    string protectedPath = Path.Combine(docsDir, "weights.gguf");
    File.WriteAllBytes(keeperPath, payloadA);
    File.WriteAllBytes(copyPath, payloadA);
    File.WriteAllBytes(midDiffPath, payloadB);
    File.WriteAllBytes(protectedPath, payloadA); // protected extension must never be offered

    var policy = new StorageCleanupPolicy([dupRoot], [data]);
    var dupReport = StorageDuplicateAnalyzer.Scan([dupRoot], policy, minFileBytes: 64 * 1024);
    if (dupReport.Groups.Count != 1) throw new Exception($"Expected 1 exact duplicate group, got {dupReport.Groups.Count}");
    var grp = dupReport.Groups[0];
    if (!grp.Keeper.Path.Equals(keeperPath, StringComparison.OrdinalIgnoreCase))
        throw new Exception($"Canonical keeper should prefer Documents/report.pdf over Downloads/report (1).pdf, got {grp.Keeper.Path}");
    if (grp.RedundantCopies.Count != 1 || !grp.RedundantCopies[0].Path.Equals(copyPath, StringComparison.OrdinalIgnoreCase))
        throw new Exception("Redundant copy list mismatch (middle-diff or protected .gguf leaked).");
    if (grp.ReclaimableBytes != payloadA.Length) throw new Exception("ReclaimableBytes mismatch.");

    if (OperatingSystem.IsWindows())
    {
        var unified = StorageDuplicateAnalyzer.UnifyWithHardLink(grp.Keeper, grp.RedundantCopies[0], policy);
        if (unified.Outcome != StorageUnifyOutcome.Unified || unified.ReclaimedBytes != payloadA.Length)
            throw new Exception($"Hard-link unification failed: {unified}");
        if (!File.ReadAllBytes(copyPath).SequenceEqual(payloadA))
            throw new Exception("Unified path content corrupted.");
        var rescan = StorageDuplicateAnalyzer.Scan([dupRoot], policy, minFileBytes: 64 * 1024);
        if (rescan.Groups.Count != 0 || rescan.HardLinksSkipped < 1)
            throw new Exception($"Already-unified hard link should not be reported as duplicate (groups={rescan.Groups.Count}, skipped={rescan.HardLinksSkipped}).");
    }

    // Clutter scan: stale log, stale installer in Downloads, empty directory, stale node_modules
    var nowUtc = DateTime.UtcNow;
    string staleLog = Path.Combine(docsDir, "crash.log");
    string staleZip = Path.Combine(dlDir, "installer-old.zip");
    string staleCacheFile = Path.Combine(cacheDir, "pkg.txt");
    File.WriteAllBytes(staleLog, new byte[2 * 1024 * 1024]);
    File.WriteAllBytes(staleZip, new byte[2 * 1024 * 1024]);
    File.WriteAllBytes(staleCacheFile, new byte[128 * 1024]);
    File.SetLastWriteTimeUtc(staleLog, nowUtc.AddDays(-15));
    File.SetLastWriteTimeUtc(staleZip, nowUtc.AddDays(-45));
    Directory.SetLastWriteTimeUtc(cacheDir, nowUtc.AddDays(-45));

    // Extracted archive next to its unpacked folder (including copy suffix "(2)")
    string extractedDir = Path.Combine(dlDir, "MOTOR");
    Directory.CreateDirectory(extractedDir);
    File.WriteAllBytes(Path.Combine(extractedDir, "data.bin"), new byte[2 * 1024 * 1024]);
    string extractedZip = Path.Combine(dlDir, "MOTOR (2).zip");
    File.WriteAllBytes(extractedZip, new byte[2 * 1024 * 1024]);

    // Project-aware build output (bin next to .csproj -> detected; standalone user 'artifacts' without repo -> NOT flagged)
    string projDir = Path.Combine(dupRoot, "my-app");
    string projBin = Path.Combine(projDir, "bin");
    Directory.CreateDirectory(projBin);
    File.WriteAllText(Path.Combine(projDir, "App.csproj"), "<Project/>");
    File.WriteAllBytes(Path.Combine(projBin, "App.dll"), new byte[128 * 1024]);
    Directory.SetLastWriteTimeUtc(projBin, nowUtc.AddDays(-45));

    string userArtifacts = Path.Combine(docsDir, "artifacts");
    Directory.CreateDirectory(userArtifacts);
    File.WriteAllBytes(Path.Combine(userArtifacts, "photo.jpg"), new byte[128 * 1024]);
    Directory.SetLastWriteTimeUtc(userArtifacts, nowUtc.AddDays(-45));

    var clutter = StorageClutterAnalyzer.Scan([dupRoot], nowUtc);
    if (!clutter.Items.Any(i => i.Kind == StorageClutterKind.StaleLogOrDump && i.Path.Equals(staleLog, StringComparison.OrdinalIgnoreCase)))
        throw new Exception("Stale log not detected.");
    if (!clutter.Items.Any(i => i.Kind == StorageClutterKind.StaleArchiveOrInstaller && i.Path.Equals(staleZip, StringComparison.OrdinalIgnoreCase)))
        throw new Exception("Stale Downloads archive not detected.");
    if (!clutter.Items.Any(i => i.Kind == StorageClutterKind.ExtractedArchive && i.Path.Equals(extractedZip, StringComparison.OrdinalIgnoreCase)))
        throw new Exception("Extracted sibling archive with copy suffix not detected.");
    if (!clutter.Items.Any(i => i.Kind == StorageClutterKind.EmptyDirectory && i.Path.Equals(emptyDir, StringComparison.OrdinalIgnoreCase)))
        throw new Exception("Empty directory not detected.");
    if (!clutter.Items.Any(i => i.Kind == StorageClutterKind.StaleBuildCache && i.Path.Equals(cacheDir, StringComparison.OrdinalIgnoreCase)))
        throw new Exception("Stale build cache directory not detected.");
    if (!clutter.Items.Any(i => i.Kind == StorageClutterKind.StaleBuildCache && i.Path.Equals(projBin, StringComparison.OrdinalIgnoreCase)))
        throw new Exception("Project-aware bin build output not detected.");
    if (clutter.Items.Any(i => i.Path.Equals(userArtifacts, StringComparison.OrdinalIgnoreCase)))
        throw new Exception("Standalone user artifacts folder without project marker must not be flagged.");
    if (!StorageClutterAnalyzer.IsCloudOnlyPlaceholder(FileAttributes.Offline)
        || !StorageClutterAnalyzer.IsCloudOnlyPlaceholder((FileAttributes)0x00400000)
        || StorageClutterAnalyzer.IsCloudOnlyPlaceholder(FileAttributes.Normal))
        throw new Exception("Cloud-only placeholder guard mismatch.");
    Console.WriteLine($"PASS storage duplicates & clutter: exact 3-stage hash, middle-byte guard, protected .gguf exclusion, NTFS hard-link unification, extracted archives, project-aware build outputs, cloud-placeholder guard, and {clutter.Items.Count} clutter items.");
    }
    finally
    {
        try { if (Directory.Exists(dupRoot)) Directory.Delete(dupRoot, recursive: true); } catch { }
    }
}

static class Native
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll",EntryPoint="CreateHardLinkW",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    [return:System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    internal static extern bool CreateHardLink(string link,string existing,IntPtr security);
}
