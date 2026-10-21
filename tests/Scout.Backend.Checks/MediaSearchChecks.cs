using Microsoft.Data.Sqlite;
using Scout.Core;

internal static class MediaSearchChecks
{
    internal static void Run(string folder,Action<bool,string> check)
    {
        var maximum=new[]{float.MaxValue,float.MaxValue};
        var normalized=SemanticMath.Normalize(maximum,2);
        check(Math.Abs(SemanticMath.DotScalar(normalized,normalized)-1)<1e-6&&maximum[0]==float.MaxValue,"normalization preserves finite large vectors and does not mutate its input");
        bool nonFinite=false;try{SemanticMath.Normalize([float.NaN,0],2);}catch(ArgumentException){nonFinite=true;}
        check(nonFinite,"normalization rejects non-finite input");
        var originalChunks=SemanticMath.Chunks("abcdefgh",4,1);
        check(originalChunks.SequenceEqual(new[]{"abcd","defg","gh"}),"existing chunk positions remain unchanged during selective integration");

        float[] Vector(float x,float y){var value=new float[256];value[0]=x;value[1]=y;return value;}
        string database=Path.Combine(folder,"media-search.sqlite");var store=new MultimodalStore(database);
        string path=Path.Combine(folder,"mixed.pdf");string profile="media-fixture";
        var region=new MediaRegion(1,2,3,4,100,200);
        var document=new MediaDocumentState(path,"mixed",folder,1,100,profile,"complete","fixture",7);
        store.Publish(document,
        [new("visual","image_visual",null,null,null,Vector(.6f,.8f)),
         new("text","pdf_text",3,null,null,Vector(0,1),region),
         new("audio","audio_native",null,2,4,Vector(1,0))],()=>true);
        var text=store.Search(Vector(1,0),profile,folder,_=>true,default,textQuery:Vector(0,1)).Single();
        check(text.Hit.Media is {Channel:"pdf_text",Page:3,Region:var found}&&found==region&&Math.Abs(text.Score-1)<1e-6,"media search selects the right text query and preserves winner page/region evidence");
        var audio=store.Search(Vector(1,0),profile,folder,_=>true,default,audioOnly:true).Single();
        check(audio.Hit.Media is {Channel:"audio_native",StartSeconds:2,EndSeconds:4},"audio-only search preserves temporal evidence without image/text contamination");
        store.Publish(document with{Path=Path.Combine(folder,"other-root.jpg"),Root="other-root"},[new("other","image_visual",null,null,null,Vector(1,0))],()=>true);
        check(store.Search(Vector(1,0),profile,folder,_=>true,default).Count==1&&store.Search(Vector(1,0),"other-profile",null,_=>true,default).Count==0,"media roots and model profiles remain isolated");
        string allowed=Path.Combine(folder,"allowed.jpg");
        for(int index=0;index<105;index++)
            store.Publish(document with{Path=Path.Combine(folder,$"blocked-{index:D3}.jpg")},[new("blocked","image_visual",null,null,null,Vector(1,0))],()=>true);
        store.Publish(document with{Path=allowed},[new("allowed","image_visual",null,null,null,Vector(.8f,.6f))],()=>true);
        check(store.Search(Vector(1,0),profile,folder,d=>d.Path==allowed,default).Single().Hit.Path==allowed,"media authorization streams past more than 100 stronger inaccessible documents");
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();bool cancelledSearch=false;
        try{store.Search(Vector(1,0),profile,folder,_=>true,cancelled.Token);}catch(OperationCanceledException){cancelledSearch=true;}
        check(cancelledSearch,"multimedia scan observes query cancellation");
        using(var db=new SqliteConnection($"Data Source={database}"))
        {db.Open();using var command=db.CreateCommand();command.CommandText="UPDATE media_units SET vector=X'01' WHERE path=$p";command.Parameters.AddWithValue("$p",allowed);command.ExecuteNonQuery();}
        bool invalid=false;try{store.Search(Vector(1,0),profile,folder,_=>true,default);}catch(InvalidDataException){invalid=true;}
        check(invalid,"malformed stored vector length is rejected before buffer reuse");
    }
}
