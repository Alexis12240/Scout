using Microsoft.Data.Sqlite;
using Scout.Core;
using System.Security.Cryptography;
using System.Text;

// Opt-in native contract. The portable runner does not execute this fixture.
// Requires an NTFS temporary directory with per-file USN data available.
static class NativeWindowsChecks
{
    public static async Task Run(string temporary,Action<bool,string> check)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("--native-windows requiere Windows y NTFS/USN reales.");
        string root=Path.Combine(temporary,"native");Directory.CreateDirectory(root);
        string path=Path.Combine(root,"large.txt"),database=Path.Combine(root,"index.sqlite");
        using(var output=File.Create(path))
        {
            var block=new byte[1024*1024];new Random(77).NextBytes(block);
            for(int i=0;i<33;i++)output.Write(block);
        }
        var first=new IndexStore(database);
        await using(var catalog=new CatalogCoordinator(first))
        {
            await catalog.ConfigureAccessAsync([root],[]);
            await catalog.UpdatePathsAsync([path],[root]);
        }
        var doc=first.CatalogMetadataForPaths([path]).Single();
        check((await first.EnsureContentAsync(doc,"local-user",default)).ContentId is null,"native first quantum exposes no incomplete content identity");
        string checkpoints=Path.Combine(root,"content-hashes.sqlite");
        using(var db=new SqliteConnection("Data Source="+checkpoints))
        {
            db.Open();using var c=db.CreateCommand();c.CommandText="SELECT offset FROM file_hash_checkpoint WHERE scope='local-user'";
            check(c.ExecuteScalar() is long offset&&offset==16*1024*1024,"native revision creates a real bounded checkpoint; requires NTFS/USN");
        }
        var resumed=new IndexStore(database);
        await using var owner=new CatalogCoordinator(resumed);
        await owner.ConfigureAccessAsync([root],[]);
        for(int i=0;i<4&&resumed.VerifiedContent(doc,"local-user") is null;i++)await owner.ContinueContentHashAsync([root]);
        string hash;using(var input=File.OpenRead(path))hash=Convert.ToHexString(SHA256.HashData(input));
        using var canonical=new MemoryStream();using(var writer=new BinaryWriter(canonical,Encoding.UTF8,true))
        {writer.Write("scout.content.v1");writer.Write("local-user");writer.Write("SHA-256");writer.Write(hash);writer.Write(new FileInfo(path).Length);}
        string expected=Convert.ToHexString(SHA256.HashData(canonical.ToArray()));
        check(resumed.VerifiedContent(doc,"local-user")==expected,"native resumed hash publishes the legacy canonical content ID");
        check(new ResumableFileHashStore(checkpoints).NextPending() is null,"native catalog commit acknowledges its durable hash publication");
        var stamp=File.GetLastWriteTimeUtc(path);
        using(var changed=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {int before=changed.ReadByte();changed.Position=0;changed.WriteByte((byte)(before^0xFF));}
        File.SetLastWriteTimeUtc(path,stamp);
        check((await resumed.VerifyContentAsync(path,"local-user",long.MaxValue)).ContentId is null,"native same-size restored-mtime edit cannot reuse the old completed digest");
        for(int i=0;i<4&&new ResumableFileHashStore(checkpoints).NextPending() is not null;i++)await owner.ContinueContentHashAsync([root]);
        var changedDoc=resumed.CatalogMetadataForPaths([path]).Single();
        check(changedDoc.RevisionEpoch>doc.RevisionEpoch&&resumed.VerifiedContent(changedDoc,"local-user") is {} updated&&updated!=expected,
            "native audit advances catalog revision for deceptive same-metadata content");

        // The digest of a large file takes a while: its owner can still move or delete it, and never writes inside it meanwhile.
        string held=Path.Combine(root,"held.bin"),moved=Path.Combine(root,"held-moved.bin");File.WriteAllBytes(held,new byte[4096]);
        using(var source=WindowsHashSource.Open(held))
        {
            string? before=source?.Revision();string refused="";
            try{File.Open(held,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite|FileShare.Delete).Dispose();}catch(IOException){refused="write";}
            check(before is not null&&refused=="write","native digest still refuses writers while bytes are read");
            File.Move(held,moved);
            check(File.Exists(moved)&&!File.Exists(held)&&source!.Revision()!=before,"native digest lets the file be moved and no longer certifies its old revision");
            File.Delete(moved);
            check(!File.Exists(moved),"native digest lets the file be deleted");
        }
    }
}
