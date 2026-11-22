using Microsoft.Data.Sqlite;
using Scout.Core;
int checks=0;
void Check(bool success,string label){if(!success)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
string folder=Path.Combine(Path.GetTempPath(),"scout-document-inspection-"+Guid.NewGuid().ToString("N")),root=Path.Combine(folder,"files");Directory.CreateDirectory(root);
string catalog=Path.Combine(folder,"index.sqlite"),normal=Path.Combine(root,"normal.txt");File.WriteAllText(normal,"content metadata inspection fixture");
void Sql(string sql,params(string,object)[] values)
{using var db=new SqliteConnection("Data Source="+catalog);db.Open();using var command=db.CreateCommand();command.CommandText=sql;foreach(var(key,value)in values)command.Parameters.AddWithValue(key,value);command.ExecuteNonQuery();}
long Scalar(string sql)
{using var db=new SqliteConnection("Data Source="+catalog);db.Open();using var command=db.CreateCommand();command.CommandText=sql;return Convert.ToInt64(command.ExecuteScalar());}
bool Redacted(DocumentInspection value)=>value.Path is null&&value.Name is null&&value.Root is null&&value.StampUtcTicks is null&&value.Bytes is null&&value.IdentityProvider is null&&value.ExtractorProfile is null&&value.RevisionEpoch is null&&value.TextCharacters is null&&!value.CurrentExtraction;
try
{
    var index=new IndexStore(catalog);index.ConfigureAccess([root]);await index.IndexMetadataAsync([root],null,default);while(await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
    var complete=index.InspectDocument(normal);
    Check(complete is{State:DocumentInspectionState.Available,TextState:DocumentTextState.Complete,CurrentExtraction:true}&&complete.Name=="normal.txt"&&complete.TextCharacters>0,"ordinary committed extraction is reported complete for its current text contract");
    Check(complete.SemanticState==DocumentSemanticInspectionState.NotInspected&&complete.IdentityProvider is not null,"text coverage never masquerades as semantic media readiness or an inferred NTFS ingestion source");
    string pending=Path.Combine(root,"pending.txt");File.WriteAllText(pending,"new source not extracted");await index.UpdateVerifiedPathsAsync([pending],[root]);
    Check(index.InspectDocument(pending) is{State:DocumentInspectionState.Available,TextState:DocumentTextState.Pending,CurrentExtraction:false},"metadata-only discovered file remains pending instead of indexed-complete");
    Sql("UPDATE catalog_extraction SET coverage='Partial',reason='char_limit' WHERE path=$p",("$p",normal));
    Check(index.InspectDocument(normal) is{TextState:DocumentTextState.Partial,Reason:"char_limit",CurrentExtraction:true},"current partial extraction retains its explicit coverage and reason");
    Sql("UPDATE catalog_extraction SET coverage='Unsupported',reason='format_unsupported' WHERE path=$p",("$p",normal));
    Check(index.InspectDocument(normal) is{TextState:DocumentTextState.Unsupported,CurrentExtraction:true},"unsupported bounded text extraction is distinguished from pending work");
    Sql("UPDATE catalog_extraction SET coverage='Skipped',reason='file_limit' WHERE path=$p",("$p",normal));
    Check(index.InspectDocument(normal) is{TextState:DocumentTextState.Skipped,Reason:"file_limit"},"policy-skipped extraction is visible without retrying its parser");
    Sql("UPDATE catalog_extraction SET coverage='Empty',reason='no_text' WHERE path=$p",("$p",normal));
    Check(index.InspectDocument(normal).TextState==DocumentTextState.Empty,"empty extraction is a distinct state rather than a complete semantic result");
    Sql("UPDATE catalog_extraction SET coverage='Complete',reason='',stamp=stamp+1 WHERE path=$p",("$p",normal));
    Check(index.InspectDocument(normal) is{TextState:DocumentTextState.Stale,CurrentExtraction:false,Reason:"extraction_revision_mismatch"},"stale extraction stamp cannot be labelled complete");
    Sql("UPDATE catalog_extraction SET stamp=stamp-1,bytes=bytes+1 WHERE path=$p",("$p",normal));
    Check(index.InspectDocument(normal).TextState==DocumentTextState.Stale,"stale extraction size cannot be labelled complete");
    Sql("UPDATE catalog_extraction SET bytes=bytes-1,body_version=body_version+1 WHERE path=$p",("$p",normal));
    Check(index.InspectDocument(normal).TextState==DocumentTextState.Stale,"extraction body version must match the published body version");
    Sql("UPDATE catalog_extraction SET body_version=body_version-1 WHERE path=$p;UPDATE files SET content_epoch=content_epoch+1 WHERE path=$p",("$p",normal));
    Check(index.InspectDocument(normal) is{TextState:DocumentTextState.Unverified,CurrentExtraction:false,Reason:"extraction_epoch_unverified"},"equal size date and body version cannot bridge a changed source epoch");
    Sql("UPDATE files SET content_epoch=content_epoch-1,body_version=42 WHERE path=$p;UPDATE catalog_extraction SET body_version=42 WHERE path=$p",("$p",normal));
    Check(index.InspectDocument(normal) is{TextState:DocumentTextState.Stale,Reason:"extractor_version_changed"},"a matching obsolete stored version is still stale relative to the active extraction contract");
    Sql("UPDATE files SET body_version=0 WHERE path=$p;UPDATE catalog_extraction SET body_version=0 WHERE path=$p;UPDATE catalog_location SET availability='missing' WHERE path=$p",("$p",normal));
    Check(index.InspectDocument(normal) is{TextState:DocumentTextState.Stale,Reason:"catalog_location_unavailable"},"historical missing catalogue location cannot claim current text coverage even if the physical file reappeared");
    Sql("UPDATE catalog_location SET availability='available' WHERE path=$p;DELETE FROM catalog_source_revision WHERE path=$p",("$p",normal));
    Check(index.InspectDocument(normal).TextState==DocumentTextState.Unverified,"legacy extraction without an epoch receipt remains explicitly unverified");
    Sql("DELETE FROM catalog_extraction WHERE path=$p",("$p",normal));
    Check(index.InspectDocument(normal) is{TextState:DocumentTextState.Unverified,Reason:"coverage_unrecorded"},"legacy body text without coverage provenance is not falsely declared complete");
    index.ConfigureAccess([root],[normal]);var excluded=index.InspectDocument(normal);
    Check(excluded is{State:DocumentInspectionState.Restricted,Reason:"excluded"}&&Redacted(excluded),"new exclusion redacts all stored metadata before inspection can expose it");
    index.ConfigureAccess([root],[]);
    string unindexed=Path.Combine(root,"unindexed.txt");File.WriteAllText(unindexed,"not in catalogue");
    Check(index.InspectDocument(unindexed).State==DocumentInspectionState.NotIndexed,"accessible original absent from the catalogue is reported without indexing it");
    string outside=Path.Combine(folder,"outside.txt");File.WriteAllText(outside,"outside selected scope");
    Check(index.InspectDocument(outside) is{State:DocumentInspectionState.Restricted,Reason:"outside_roots"}&&Redacted(index.InspectDocument(outside)),"outside-scope originals do not leak metadata or trigger discovery");
    File.Delete(normal);var missing=index.InspectDocument(normal);
    Check(missing.State==DocumentInspectionState.Missing&&Redacted(missing),"missing original does not reveal its retained historic name profile or extraction details");
    string moved=root+"-offline";Directory.Move(root,moved);var offline=index.InspectDocument(pending);Directory.Move(moved,root);
    Check(offline.State==DocumentInspectionState.Offline&&Redacted(offline),"unavailable selected root is reported offline without exposing stale stored metadata");
    using(var locked=new FileStream(pending,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
    {
        var denied=index.InspectDocument(pending);
        Check(denied.State==DocumentInspectionState.Restricted&&Redacted(denied),"ordinary source read denial redacts data even though a catalogue row exists");
    }
    string link=Path.Combine(root,"linked.txt");
    try
    {
        File.CreateSymbolicLink(link,outside);
        Check(index.InspectDocument(link) is{State:DocumentInspectionState.Restricted,Reason:"reparse_point"},"reparse escape is rejected before any original body or stored metadata is consulted");
    }
    catch(Exception error)when(error is UnauthorizedAccessException or PlatformNotSupportedException){Console.WriteLine("SKIP symbolic-link creation unavailable");}
    File.WriteAllText(index.PdfTextPath,"invalid sidecar that must never be opened");
    File.WriteAllText(Path.Combine(folder,"semantic-multimodal.sqlite"),"also not a database");
    long generation=Scalar("SELECT revision FROM catalog_metadata_generation"),tables=Scalar("SELECT count(*) FROM sqlite_master WHERE type='table'");
    var files=Directory.GetFiles(folder).Order().ToArray();var stamp=File.GetLastWriteTimeUtc(pending);long bytes=new FileInfo(pending).Length;
    ContentReader.ConfigureMedia((_,_)=>throw new Exception("inspection must not extract"),_=>1);
    var inspected=index.InspectDocument(pending);
    Check(inspected.TextState==DocumentTextState.Pending&&generation==Scalar("SELECT revision FROM catalog_metadata_generation")&&tables==Scalar("SELECT count(*) FROM sqlite_master WHERE type='table'"),"inspection does not parse sources migrate schema or change catalogue generations");
    Check(files.SequenceEqual(Directory.GetFiles(folder).Order())&&stamp==File.GetLastWriteTimeUtc(pending)&&bytes==new FileInfo(pending).Length,"inspection creates no derived stores and preserves source metadata");
    using var cancellation=new CancellationTokenSource();cancellation.Cancel();bool stopped=false;try{index.InspectDocument(pending,cancellation.Token);}catch(OperationCanceledException){stopped=true;}
    Check(stopped,"cancelled inspection performs no database or original inspection");
}
finally{ContentReader.ConfigureMedia(null,null);SqliteConnection.ClearAllPools();Directory.Delete(folder,true);}
Console.WriteLine($"{checks} document inspection checks passed; temporary catalogue only, no live Windows ACL acceptance.");
