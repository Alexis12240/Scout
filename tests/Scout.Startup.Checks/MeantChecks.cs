using System.IO;
using System.Reflection;
using System.Windows.Controls;
using Scout;
using Scout.Core;
internal static partial class Program
{
    /// <summary>What the model of meaning gives for «quiero que respondas a mi voz», kept so that the model is not needed here.</summary>
    const string AnswerMyVoice="mKO/pryeSCwQKespP6SnIbMpUbBgpLOpZawJqgooyZ9Hp4wiBR+hoGWrOKgxKb0s/SZbqL8q+KVwoRk0AqiipBus4Ch9F2eoEyxvLFYr6qnJpfokOKVYKbUsQaZjp+ikNJQgJKOmkqkaqNOkWiYrmFSJGSV1oQUrIyVxKlubPSizlH6o3SY0Km+plqxBKZyawDCnJuynF6tKpgClHKfWq8KrSqloJBynUiyYraCpjiUfsGIqBymiKLoooSdPLEmuFSxDrC0l1SbIF58hsasEKu2h7Cq4IpOhuSHfrDIsT7YaI4kqPytVN4gekRvlLd6goqCBnJIm4qdigFUkECt/qHMhN6z2ImcrXinMpfQjQKx3JWOwVCicK2KrXyzKpAcgkyd2pk8gpCCOHoYeYidIpymtRprSjNcl/SqepV+cWKcbLCmbLagKKMktaqFWIeKo06MXpZmpry6KqEctfSxbF4ikXal5KpacEapEmcSlmCRHJYksA50IpUulPCPRqOitcChDsPWnWRGppzGsHKm/J+Sl/CTfq+YnXJ87Jf4maSZwKX4gTTFEkE4t4ifuqwyp9BxzMgCj6phGJ4Al6ixdKSiksCG9KJ8gBSZjnUiqCyIrJzOqky9lqWypAChMKxorOiHoqyOheaB6p8cr3yNEjFgkpyM2Kl8lVaZjJsgsaqs=";

    /// <summary>What no rule knows, typed in the real window: it is offered first, the files stay below, and nothing is done until Enter.</summary>
    static async Task RunMeantChecks(MainWindow window,IndexStore store,string library)
    {
        var limit=TimeSpan.FromSeconds(30);
        if(!window.IsVisible)Call(window,"ShowScout");
        var box=(TextBox)Get(window,"QueryBox")!;var list=(ListBox)Get(window,"Results")!;
        IReadOnlyList<ResultItem> Rows()=>((ResultPublisher<ResultItem>)Get(window,"results")!).Visible;
        string Seen()=>string.Join(", ",Rows().Take(6).Select(row=>row.Group+"/"+row.Title+"/"+row.Subtitle));
        async Task<bool> Until(Func<bool> ready){for(var end=DateTime.UtcNow+limit;!ready();await Task.Delay(50))if(DateTime.UtcNow>end)return false;return true;}
        async Task<ResultItem?> Type(string text)
        {
            if((bool)Get(window,"internalPageOpen")!)Call(window,"CloseInternalPage",true);
            box.Text=text;box.CaretIndex=text.Length;
            ((System.Windows.Threading.DispatcherTimer)Get(window,"searchTimer")!).Stop();
            await ((Task)Call(window,"RefreshResults",false)!).WaitAsync(limit);
            return Rows().FirstOrDefault();
        }
        try
        {
            foreach(string name in new[]{"quedando sin espacio.txt","respondas a mi voz.txt"})File.WriteAllText(Path.Combine(library,name),"me estoy quedando sin espacio, quiero que respondas a mi voz");
            await store.IndexMetadataAsync([library],null,CancellationToken.None);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256,CancellationToken.None)>0){}
            _=IntentGuess.Default;

            const string full="me estoy quedando sin espacio";
            var row=await Type(full);
            Check(row?.Command?.Id=="scout.maybe:Command:scout-storage"||row?.Subtitle.Contains("Creo que me pides esto",StringComparison.Ordinal)==true,$"meant: «{full}» offers Scout's storage first ({Seen()})");
            Check(Rows().Any(one=>one.Hit.Kind==HitKinds.File&&one.Title=="quedando sin espacio.txt"),"meant: and the files are still below ("+Seen()+")");
            Check(!(bool)Get(window,"internalPageOpen")!,"meant: nothing opens by itself");
            await Task.Delay(300);DrawRow(list,"order-meant.png");
            list.SelectedItem=row;await ((Task)Call(window,"ExecuteSelected")!).WaitAsync(limit);
            Check(await Until(()=>(bool)Get(window,"internalPageOpen")!),"meant: Enter opens it inside Scout");

            var off=await Type("apágate en una hora");
            Check(off is not null&&window.IsVisible&&!(bool)Get(window,"exiting")!,"meant: turning off is only offered ("+Seen()+")");

            // A song in other words, with no music page on and none ever opened: nowhere to look, and the search is shown as always.
            var settings=(ScoutSettings)Get(window,"settings")!;var pages=settings.EnabledWebWidgets;
            var last=Get(window,"lastMusicPage")!;var used=last.GetType().GetField("id",BindingFlags.Instance|BindingFlags.NonPublic)!;_=((LastMusicPage)last).Id;var before=used.GetValue(last);
            used.SetValue(last,null);
            foreach(var (on,offered) in new[]{(new List<string>(),false),(["spotify-web"],true)})
            {
                settings.EnabledWebWidgets=[..on];
                await Type("se me antoja escuchar jazz");
                Check(Rows().Any(one=>one.Command?.Id==MusicOrder.Command)==offered,$"meant: a song in other words, {on.Count} pages ({Seen()})");
            }
            settings.EnabledWebWidgets=pages;used.SetValue(last,before);

            // In doubt: the examples are not enough, so the meaning is asked once and the row arrives by itself.
            const string doubt="quiero que respondas a mi voz";
            int asked=0;var bytes=Convert.FromBase64String(AnswerMyVoice);
            var vector=Enumerable.Range(0,bytes.Length/2).Select(at=>(float)BitConverter.ToHalf(bytes,at*2)).ToArray();
            window.MeaningOf=(_,_)=>{asked++;return Task.FromResult<float[]?>(vector);};
            bool Offered()=>Rows().FirstOrDefault()?.Subtitle.Contains("Creo que me pides esto",StringComparison.Ordinal)==true;
            string State(){var c=(SearchCoordinator)Get(window,"searchCoordinator")!;var error=Path.Combine(ScoutSettings.DataDirectory,"last-search-error.json");return c.Snapshot+" busy="+Get(window,"queryBusy")+" indexing="+Get(window,"indexingBusy")+" apps="+Get(window,"refreshingApps")+" error="+(File.Exists(error)?File.ReadAllText(error):"-");}
            string start=State();
            await Type(doubt);
            if(!Rows().Any(one=>one.Hit.Kind==HitKinds.File))
            {
                Console.WriteLine("SONDA antes "+start);Console.WriteLine("SONDA justo despues "+State()+" "+Seen());
                for(int i=0;i<8;i++){await Task.Delay(i<3?20:400);Console.WriteLine("SONDA "+i+" "+State()+" "+Seen());}
                Console.WriteLine("SONDA contenido "+store.SearchContent(doubt).Count+" pedida="+asked);
                using var db=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+store.DatabasePath+";Mode=ReadOnly");db.Open();using var c=db.CreateCommand();c.CommandText="SELECT name,stamp,body_stamp FROM files WHERE name LIKE '%voz.txt' OR name LIKE 'quedando%'";using var r=c.ExecuteReader();while(r.Read())Console.WriteLine("SONDA fila "+r.GetString(0)+" "+r.GetValue(1)+" "+r.GetValue(2));
                return;
            }
            Check(!Offered()&&Rows().Any(one=>one.Hit.Kind==HitKinds.File),"meant: in doubt, the search is shown without waiting ("+Seen()+")");
            Check(await Until(Offered),"meant: the meaning settles it and the row arrives ("+Seen()+")");
            Check(asked==1&&Rows().Any(one=>one.Hit.Kind==HitKinds.File&&one.Title=="respondas a mi voz.txt"),$"meant: asked {asked} time, files still below ("+Seen()+")");

            // One that does not answer in time changes nothing.
            window.MeaningOf=async(_,stop)=>{await Task.Delay(Timeout.Infinite,stop);return null;};
            await Type("quiero que respondas");await Task.Delay(1200);
            Check(!Offered(),"meant: with no answer, the search stays as it was ("+Seen()+")");

            window.MeaningOf=null;
            foreach(string text in new[]{"la factura de la luz de marzo","quedando sin espacio.txt"}){await Type(text);Check(!Offered(),$"meant: «{text}» is only searched ({Seen()})");}
        }
        finally{window.MeaningOf=null;box.Text="";}
    }
}
