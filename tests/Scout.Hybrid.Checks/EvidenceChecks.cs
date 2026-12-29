using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>What a result shows is what was found, and the page it leads to is the page where it is.</summary>
static class EvidenceChecks
{
    internal static async Task Run(Action<bool,string> check)
    {
        Words(check);
        Places(check);
        Nearest(check);
        await Stored(check);
    }

    static void Words(Action<bool,string> check)
    {
        var terms=WordEvidence.Terms("el recibo de la luz");
        check(terms.SequenceEqual(new[]{"recibo","luz"})&&WordEvidence.Terms("de la").Length==2,"articles and prepositions do not choose the place, unless nothing else was asked for");
        check(WordEvidence.Score("de la casa a la escuela",terms)==0&&WordEvidence.Score("RECIBO de la LÚZ",terms)==WordEvidence.Perfect(terms),"a passage counts for the words that say something, with any accent");
        string[] mole=["mole"];
        check(WordEvidence.Score("el mole",mole)>WordEvidence.Score("moler chiles",mole)&&WordEvidence.Score("moler chiles",mole)>WordEvidence.Score("una molestia",mole)&&WordEvidence.Score("la luzca",["luz"])==0,"the word itself goes before its endings, and these before a word that only begins the same");
        string far=string.Concat(Enumerable.Repeat("relleno de la página ",60))+"aquí está el recibo de luz de marzo "+string.Concat(Enumerable.Repeat("más texto ",60));
        string excerpt=WordEvidence.Excerpt(far,terms);
        check(excerpt.Contains("[recibo] de [luz] de marzo")&&excerpt.Length<330,"the passage shown is the one that has the words, marked: "+excerpt);
    }

    static Hit H(string path,string text="",MediaEvidence? media=null)=>new(path[(path.LastIndexOf('/')+1)..],path,"C:/x",text,HitKinds.File){Media=media};

    static void Places(Action<bool,string> check)
    {
        var text=H("C:/x/estado.pdf","el [recibo] de [luz] de marzo",new("pdf_text",0,0,12));
        var picture=H("C:/x/estado.pdf","Imagen de la página 3",new("pdf_visual",0,0,3));
        var both=HybridSearch.Fuse("recibo de luz",[text],[],[new SemanticHit(picture,.8f)]).Single();
        check(both.Hit.Preview==text.Preview&&both.Hit.Media?.Page==12,"the text found on page 12 leads to page 12, not to the page that looks alike: "+both.Hit.Media?.Page);
        var noPage=HybridSearch.Fuse("recibo de luz",[text with{Media=null}],[],[new SemanticHit(picture,.8f)]).Single();
        check(noPage.Hit.Preview==text.Preview&&noPage.Hit.Media is null,"a text without a page does not borrow the page of something else");
        var better=H("C:/x/estado.pdf","recibo de luz pagado",new("pdf_text",0,0,7));
        var meant=HybridSearch.Fuse("recibo de luz",[H("C:/x/estado.pdf","solo el [recibo]")],[],[new SemanticHit(better,.8f)]).Single();
        check(meant.Hit.Preview==better.Preview&&meant.Hit.Media?.Page==7,"when what was understood is shown, its page goes with it");
        var chunk=H("C:/x/estado.pdf","recibo de luz pagado");
        var paged=HybridSearch.Fuse("recibo de luz",[text with{Preview="solo el [recibo]"}],[],[new SemanticHit(chunk,.8f)]).Single();
        check(paged.Hit.Preview=="solo el [recibo]"&&paged.Hit.Media?.Page==12,"a passage of nobody knows which page is not shown with the page of another");

        var body=H("C:/x/estado.pdf","texto de todo el [documento]")with{PhraseMatch=true,StampUtcTicks=5};
        var merged=ContentCandidateFusion.Merge([body],[text]).Single();
        check(merged.Preview==text.Preview&&merged.Media?.Page==12&&merged.PhraseMatch&&merged.StampUtcTicks==5,"joining the document and its page keeps the text of that page");
    }

    static void Nearest(Action<bool,string> check)
    {
        SemanticHit S(Hit hit,int i)=>new(hit,.7f-i*.001f){Standout=4-i*.05};
        var near=Enumerable.Range(0,60).Select(i=>S(H($"C:/x/nota{(char)('a'+i/26)}{(char)('a'+i%26)}.txt","otra cosa"),i)).ToArray();
        var asked=H("C:/x/carta.txt","las [vacaciones] de [agosto]");
        var found=HybridSearch.Fuse("vacaciones agosto",[asked],[],near);
        check(found.Count==13&&found.Any(h=>h.Hit.Path==asked.Path),"sixty documents without a single one of the words do not fill the list: "+found.Count);
        var photos=near.Select((h,i)=>S(h.Hit with{Path=$"C:/x/foto{i}.jpg",Title=$"foto{i}.jpg",Media=new("image_visual",0,0)},i)).ToArray();
        check(HybridSearch.Fuse("vacaciones agosto",[],[],photos).Count==60,"photos have no words, so none is left out for that");
        var similar=H("C:/x/dolor.txt","una [molestia] en la espalda");var recipe=H("C:/x/receta.txt","chiles, chocolate y ajonjolí");
        check(HybridSearch.Fuse("mole",[similar],[],[new SemanticHit(recipe,.7f){Standout=2.6},new SemanticHit(similar,.5f){Standout=1.0}]).First().Hit.Path==recipe.Path,"a word that only begins the same does not go before what it means");
    }

    static async Task Stored(Action<bool,string> check)
    {
        var folder=Path.Combine(Path.GetTempPath(),"ScoutEvidence-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        try
        {
            string pdf=Path.Combine(folder,"estado.pdf"),scan=Path.Combine(folder,"escaneado.pdf"),mole=Path.Combine(folder,"receta.txt");
            File.WriteAllBytes(pdf,new byte[16]);File.WriteAllBytes(scan,new byte[24]);File.WriteAllText(mole,"mole con arroz "+string.Concat(Enumerable.Repeat("y muchas palabras más ",200)));
            var pains=Enumerable.Range(0,12).Select(i=>Path.Combine(folder,$"dolor {(char)('a'+i)}.txt")).ToArray();foreach(var file in pains)File.WriteAllText(file,"molestia molestia molestia");
            var store=new IndexStore(Path.Combine(folder,"index.sqlite"));store.ConfigureAccess([folder]);
            await store.UpdatePathsAsync([pdf,scan,mole,..pains],[folder]);
            using(var db=new SqliteConnection("Data Source="+Path.Combine(folder,"index.sqlite")))
            {
                db.Open();using var fill=db.CreateCommand();fill.CommandText="UPDATE files SET body=$b,body_stamp=stamp WHERE path=$p";fill.Parameters.AddWithValue("$b","");fill.Parameters.AddWithValue("$p","");
                foreach(var file in pains.Append(mole)){fill.Parameters["$b"].Value=File.ReadAllText(file);fill.Parameters["$p"].Value=file;fill.ExecuteNonQuery();}
            }
            var pages=new PdfPageTextStore(store.PdfTextPath);
            var doc=store.CatalogMetadataForPaths([pdf]).Single();var image=store.CatalogMetadataForPaths([scan]).Single();
            pages.Commit(doc,0,new(4,[new(1,"índice de la obra y de los planos"),new(2,"luzca bien el recibimiento de la obra"),new(3,"el recibo de luz de marzo quedó pagado"),new(4,"")]),()=>true);
            pages.Commit(image,0,new(1,[new(1,"",true)]),()=>true);
            const string first="desde el principio de la hoja",second="factura de gasolina";
            pages.SaveOcr(image,1,new(first+"\n"+second,[new("pdf_ocr",0,first.Length,1,Region:new(.1,.1,.5,.1,100,100)),new("pdf_ocr",first.Length+1,second.Length,1,Region:new(.1,.6,.5,.1,100,100))],"checks"){Coverage=ExtractionCoverage.Complete},()=>true);

            var bill=store.SearchContent("recibo de luz").Single(h=>h.Path==pdf);
            check(bill.Media?.Page==3&&bill.Preview.Contains("[recibo de luz]"),$"the text of a PDF comes with the page where it is: {bill.Media?.Page} {bill.Preview}");
            var scanned=store.SearchContent("la factura de gasolina").Single(h=>h.Path==scan);
            check(scanned.Media is {Page:1,Region.Y:>.5}&&scanned.Preview.Contains("[factura]"),"the text read from an image leads to its line, not to the first one with a «de»: "+scanned.Media?.Region?.Y);
            var recipes=store.SearchContent("mole",limit:5);
            check(recipes.Count==5&&recipes[0].Path==mole,"the complete word goes before twelve files that only begin the same: "+recipes.FirstOrDefault()?.Title);
        }
        finally{SqliteConnection.ClearAllPools();Directory.Delete(folder,true);}
    }
}
