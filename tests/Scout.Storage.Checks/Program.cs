using Scout.Core;
var root = Path.Combine(Path.GetTempPath(), "Scout-storage-" + Guid.NewGuid());
try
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
    Console.WriteLine("PASS storage: categories, WAL, linked cache, overlapping roots, cancellation.");
}
finally { if(Directory.Exists(root))Directory.Delete(root,true); }
