using Microsoft.Data.Sqlite;
using Scout.Core;

// Synthetic persistence contracts; these do not certify Windows content identity.
var root=Path.Combine(Path.GetTempPath(),"Scout-proof-checks-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
int checks=0;
void Check(bool value,string message){if(!value)throw new Exception(message);checks++;Console.WriteLine("PASS "+message);}
void Sql(string database,string sql,IndexedDocument doc)
{
    using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Pooling=false}.ToString());db.Open();
    using var c=db.CreateCommand();c.CommandText=sql;
    c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$s",doc.Stamp);c.Parameters.AddWithValue("$b",doc.Bytes);c.Parameters.AddWithValue("$e",doc.RevisionEpoch);
    c.ExecuteNonQuery();
}
long ProofCount(string database)
{
    using var db=new SqliteConnection("Data Source="+database);db.Open();using var c=db.CreateCommand();c.CommandText="SELECT count(*) FROM derived_source_proof";return (long)c.ExecuteScalar()!;
}
const string Seed="INSERT OR REPLACE INTO derived_source_proof(path,stamp,bytes,epoch,hash) VALUES($p,$s,$b,$e,'0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF')";
try
{
    var doc=new IndexedDocument(Path.Combine(root,"unavailable.pdf"),"fixture",root,42,123,RevisionEpoch:7);
    string pdfDb=Path.Combine(root,"pdf.sqlite"),mediaDb=Path.Combine(root,"media.sqlite");
    var pages=new PdfPageTextStore(pdfDb);var media=new MultimodalStore(mediaDb);
    using(var cancelled=new CancellationTokenSource())
    {
        cancelled.Cancel();bool rejected=false;
        try{pages.PrepareSourceProof(doc,cancelled.Token);}catch(OperationCanceledException){rejected=true;}
        Check(rejected,"proof preparation observes cancellation before lookup or original I/O");
    }
    Sql(pdfDb,Seed,doc);
    var proof=pages.PrepareSourceProof(doc,CancellationToken.None);
    Check(proof is not null,"persisted revision proof is reusable without opening unavailable original");
    Sql(pdfDb,"DELETE FROM derived_source_proof",doc);
    Check(ProofCount(pdfDb)==0,"preparation itself leaves no new publication record");
    int calls=0;bool failed=false;
    try{pages.Commit(doc,0,new(2,[new(1,"first")]),()=>++calls==1,proof);}catch(IOException){failed=true;}
    Check(failed&&ProofCount(pdfDb)==0&&pages.Progress(doc).Completed==0,"stale source rolls back proof, text and checkpoint together");
    failed=false;
    try{pages.Commit(doc with{RevisionEpoch=8},0,new(2,[new(1,"wrong")]),()=>true,proof);}catch(InvalidOperationException){failed=true;}
    Check(failed&&ProofCount(pdfDb)==0,"prepared proof cannot cross replacement epoch");
    failed=false;
    try{pages.Commit(doc with{Path=doc.Path+"-other"},0,new(2,[new(1,"wrong")]),()=>true,proof);}catch(InvalidOperationException){failed=true;}
    Check(failed&&ProofCount(pdfDb)==0,"prepared proof cannot be assigned to another path");
    pages.Commit(doc,0,new(2,[new(1,"first")]),()=>true,proof);
    Check(ProofCount(pdfDb)==1&&pages.Progress(doc).Completed==1,"prepared proof and PDF checkpoint commit atomically without reading original");
    failed=false;
    try{pages.Commit(doc,0,new(2,[new(1,"replay")]),()=>true,proof);}catch(InvalidOperationException){failed=true;}
    Check(failed&&pages.Progress(doc).Completed==1,"replay does not advance already confirmed pages");
    var state=new MediaDocumentState(doc.Path,doc.Title,doc.Root,doc.Stamp,doc.Bytes,"fixture","partial","test",doc.RevisionEpoch);
    var vector=new float[256];vector[0]=1;
    calls=0;failed=false;
    try{media.PublishPdfPage(state,1,2,[new("visual","pdf_visual",1,null,null,vector)],()=>++calls==1,proof:proof);}catch(IOException){failed=true;}
    Check(failed&&ProofCount(mediaDb)==0&&media.PdfProgress(doc,"fixture").Completed==0,"visual PDF rollback also removes staged proof");
    media.PublishPdfPage(state,1,2,[new("visual","pdf_visual",1,null,null,vector)],()=>true,proof:proof);
    Check(ProofCount(mediaDb)==1&&media.PdfProgress(doc,"fixture").Completed==1,"visual publication consumes prepared proof with no hash inside save");
    var timeline=doc with{Path=Path.Combine(root,"unavailable.wav")};
    Sql(mediaDb,Seed,timeline);var temporalProof=media.PrepareSourceProof(timeline,CancellationToken.None);Sql(mediaDb,"DELETE FROM derived_source_proof WHERE path=$p",timeline);
    var timed=state with{Path=timeline.Path};
    media.PublishTimeline(timed,0,10,20,[new("sound","audio_native",null,0,10,vector)],()=>true,proof:temporalProof);
    Check(media.TimelineProgress(timeline,"fixture").Completed==10&&ProofCount(mediaDb)==2,"timeline checkpoint consumes prepared proof atomically");
    var image=doc with{Path=Path.Combine(root,"unavailable.png")};
    Sql(mediaDb,Seed,image);var imageProof=media.PrepareSourceProof(image,CancellationToken.None);Sql(mediaDb,"DELETE FROM derived_source_proof WHERE path=$p",image);
    var imageState=state with{Path=image.Path,Coverage="complete"};calls=0;failed=false;
    try{media.Publish(imageState,[new("picture","image_visual",null,null,null,vector)],()=>++calls==1,imageProof);}catch(IOException){failed=true;}
    Check(failed&&ProofCount(mediaDb)==2&&!media.IsCurrent(image,"fixture"),"image publication rollback removes its staged source proof and image links");
    failed=false;try{media.Publish(imageState with{RevisionEpoch=8},[new("picture","image_visual",null,null,null,vector)],()=>true,imageProof);}catch(InvalidOperationException){failed=true;}
    Check(failed&&ProofCount(mediaDb)==2,"prepared image proof cannot cross a source replacement epoch");
    media.Publish(imageState,[new("picture","image_visual",null,null,null,vector)],()=>true,imageProof);
    Check(ProofCount(mediaDb)==3&&media.IsCurrent(image,"fixture"),"image proof and output publish in one transaction without hashing under the job fence");
    var noProof=doc with{Path=Path.Combine(root,"no-proof.pdf")};
    pages.Commit(noProof,0,new(1,[new(1,"synthetic caller validity")]),()=>true);
    Check(pages.Progress(noProof).Completed==1&&ProofCount(pdfDb)==1,"publication without proof does not invent move-reuse evidence");
    MoveChecks.Run(root,Check);
    Console.WriteLine($"{checks} proof boundary checks passed; native hashing not executed.");
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
