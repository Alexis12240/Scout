namespace Scout.Core;

public sealed record CatalogPathReceipt(string Path,bool Confirmed,bool Changed=false);
public sealed partial class IndexStore
{
    public async Task<IReadOnlyList<CatalogPathReceipt>> UpdateVerifiedPathsAsync(IReadOnlyList<string> paths,IReadOnlyList<string> roots,CancellationToken token=default,IReadOnlySet<string>? contentChanges=null)
    {
        if(paths.Count>512)throw new ArgumentOutOfRangeException(nameof(paths));
        var captured=paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();var selected=roots.Select(Path.GetFullPath).OrderByDescending(r=>r.Length).ToArray();
        if(captured.Length==0)return Array.Empty<CatalogPathReceipt>();
        var changedContent=contentChanges?.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var old=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
        var existed=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
        await UpdateMetadataPathsAsync(captured,selected,false,token,path=>{old[path]=IsObservedPathCurrent(path)||IsObservedFolderCurrent(path);existed[path]=CatalogPathExists(path)||FolderCatalogPathExists(path);}).ConfigureAwait(false);
        return await Task.Run<IReadOnlyList<CatalogPathReceipt>>(async()=>
        {
            var results=new List<CatalogPathReceipt>();var invalidated=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var graph=new DurableWorkGraph(WorkGraphPath);string source="metadata-receipts/"+Guid.NewGuid().ToString("N");
            foreach(var page in captured.Chunk(128))
            {
                using var turn=await DomainWorkTurn.EnterAsync(graph,WorkDispatchRoute.Metadata,source,"catalog.receipts",token,BackendWorkKind.Catalog).ConfigureAwait(false);
                if(changedContent is not null)foreach(var path in page.Where(changedContent.Contains))
                {
                    token.ThrowIfCancellationRequested();if(!old.GetValueOrDefault(path)||!CanAccessPath(path)||!IsObservedPathCurrent(path))continue;
                    writer.Wait(token);try{using var db=Open();using var c=db.CreateCommand();c.CommandText="UPDATE files SET content_epoch=content_epoch+1,body='',body_stamp=-1,body_version=0 WHERE path=$p AND body_stamp=stamp";c.Parameters.AddWithValue("$p",path);if(c.ExecuteNonQuery()>0)invalidated.Add(path);}finally{writer.Release();}
                }
                foreach(var path in page)
                {
                    token.ThrowIfCancellationRequested();var root=selected.FirstOrDefault(r=>Inside(path,r));bool confirmed=false;
                    try
                    {
                        if(root is not null)
                        {
                            if(Excluded(path,root))confirmed=true;
                            else if(File.Exists(path)&&(File.GetAttributes(path)&(FileAttributes.Hidden|FileAttributes.ReparsePoint))==0&&CanAccessPath(path)&&IsObservedPathCurrent(path))
                            {
                                var info=new FileInfo(path);using var db=Open();using var c=db.CreateCommand();
                                c.CommandText="SELECT 1 FROM files WHERE path=$p AND root=$r AND stamp=$s AND bytes=$b";
                                c.Parameters.AddWithValue("$p",path);c.Parameters.AddWithValue("$r",root);c.Parameters.AddWithValue("$s",info.LastWriteTimeUtc.Ticks);c.Parameters.AddWithValue("$b",info.Length);confirmed=c.ExecuteScalar() is not null;
                            }
                            else if(!Directory.Exists(path)&&Directory.Exists(root)&&ConfirmedMissing(path))
                            {
                                using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT (SELECT count(*) FROM files WHERE path=$p OR substr(path,1,length($prefix))=$prefix COLLATE NOCASE)+(SELECT count(*) FROM catalog_folders WHERE path=$p OR substr(path,1,length($prefix))=$prefix COLLATE NOCASE)";
                                c.Parameters.AddWithValue("$p",path);c.Parameters.AddWithValue("$prefix",path+Path.DirectorySeparatorChar);confirmed=Convert.ToInt64(c.ExecuteScalar())==0;
                            }
                        }
                    }
                    catch(Exception e)when(e is IOException or UnauthorizedAccessException){confirmed=false;}
                    bool folderPublished=!old.GetValueOrDefault(path)&&IsObservedFolderCurrent(path);
                    // A directory name is publishable immediately, but its event
                    // remains unconfirmed until descendants are reconciled.
                    results.Add(new(path,confirmed,root is not null&&!Excluded(path,root)&&(folderPublished||confirmed&&(invalidated.Contains(path)||!old[path]&&(File.Exists(path)||existed[path])))));
                }
            }
            return results;
        },token).ConfigureAwait(false);
    }
    public async Task<bool> ContinueExtractionAsync(CancellationToken token=default)
    {
        var reader=ContentReader.Capture();
        using var db=Open();RegisterAccess(db);using var c=db.CreateCommand();
        db.CreateFunction<string,string,string,int,int>("scout_expected_version",(path,profile,coverage,hasText)=>
            Path.GetExtension(path).Equals(".pdf",StringComparison.OrdinalIgnoreCase)&&hasText!=0&&coverage!="Empty"&&
            (string.IsNullOrEmpty(profile)||profile.StartsWith("pdf-geometric",StringComparison.Ordinal))?1:reader.Version(path));
        c.CommandText="CREATE TABLE IF NOT EXISTS incremental_extraction_cursor(id INTEGER PRIMARY KEY CHECK(id=1),path TEXT NOT NULL)";c.ExecuteNonQuery();
        c.CommandText="SELECT path FROM incremental_extraction_cursor WHERE id=1";string after=c.ExecuteScalar() as string??"";
        string? path=null;bool repair=false;
        for(int attempt=0;attempt<2&&path is null;attempt++)
        {
            c.CommandText="""
                SELECT f.path,f.body_stamp=f.stamp AND f.body_has_text=1
                FROM files f LEFT JOIN catalog_extraction e ON e.path=f.path
                WHERE (f.body_stamp!=f.stamp OR f.body_version!=scout_expected_version(f.path,coalesce(e.profile,''),coalesce(e.coverage,''),f.body_has_text))
                  AND NOT EXISTS(SELECT 1 FROM catalog_repair_attempt a WHERE a.path=f.path AND a.stamp=f.stamp AND a.bytes=f.bytes AND a.epoch=f.content_epoch AND a.version=scout_expected_version(f.path,coalesce(e.profile,''),coalesce(e.coverage,''),f.body_has_text))
                  AND f.path COLLATE NOCASE>$after COLLATE NOCASE AND scout_access(f.path,f.root)=1
                ORDER BY f.path COLLATE NOCASE LIMIT 1
                """;
            c.Parameters.Clear();c.Parameters.AddWithValue("$after",after);
            using(var cancelled=token.Register(c.Cancel))using(var row=c.ExecuteReader())if(row.Read()){path=row.GetString(0);repair=row.GetBoolean(1);}
            if(path is null)after="";
        }
        token.ThrowIfCancellationRequested();c.Parameters.Clear();c.CommandText="INSERT INTO incremental_extraction_cursor VALUES(1,$p) ON CONFLICT(id) DO UPDATE SET path=excluded.path";c.Parameters.AddWithValue("$p",path??"");c.ExecuteNonQuery();
        if(path is null)return false;
        await using var extractor=new ExtractionCoordinator(this,reader);
        var revision=CaptureExtractionRevision(path,reader.Version(path),repair);if(revision is null)return false;
        var result=await extractor.ExtractAsync(revision,token).ConfigureAwait(false);
        return result.State is ExtractionCommitState.Published or ExtractionCommitState.AlreadyCurrent;
    }
}
