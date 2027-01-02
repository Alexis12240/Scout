using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout;
using Scout.Core;
using Scout.Glass;

internal static partial class Program
{
    /// <summary>In the real window: what was opened last, where the results of another kind are, Tab with the gray word, the photo that grows,
    /// and the question that is born from its button.</summary>
    static async Task RunSmallTouchChecks(MainWindow window,IndexStore store,string library)
    {
        var faults=new List<string>();
        void Check(bool right,string what){if(right)Program.Check(true,what);else{faults.Add(what);Console.WriteLine("FAIL "+what);}}
        async Task<bool> When(Func<bool> ready,int seconds=15){for(var end=DateTime.UtcNow.AddSeconds(seconds);DateTime.UtcNow<end;await Task.Delay(20))if(ready())return true;return ready();}
        void Press(Button button)=>button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        void Picture(string name)
        {
            window.UpdateLayout();
            var picture=new RenderTargetBitmap((int)window.ActualWidth*2,(int)window.ActualHeight*2,192,192,PixelFormats.Pbgra32);picture.Render(window);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(picture));
            using var file=File.Create(Path.Combine(AppContext.BaseDirectory,"touch-"+name+".png"));encoder.Save(file);
        }
        var settings=(ScoutSettings)Get(window,"settings")!;var query=(TextBox)Get(window,"QueryBox")!;var filters=(SearchFilters)Get(window,"filters")!;
        ResultItem[] Rows()=>[..((ResultPublisher<ResultItem>)Get(window,"results")!).Visible];
        async Task Search(string text)
        {
            query.Text=text;query.CaretIndex=text.Length;((DispatcherTimer)Get(window,"searchTimer")!).Stop();
            await ((Task)Call(window,"RefreshResults",false)!).WaitAsync(TimeSpan.FromSeconds(20));
        }
        object? motion=Application.Current.Resources["UseAnimations"];Application.Current.Resources["UseAnimations"]=true;
        settings.CompactLauncher=false;
        query.Clear();if(!window.IsVisible)Call(window,"ShowScout");
        await Started(window);await When(()=>window.IsActive);Call(window,"UpdateLauncherLayout");
        Check(Motion.Enabled,"touches: Windows lets things move in this session");
        try
        {
            // What was opened last.
            string kept=Path.Combine(library,"abierto.txt"),folder=Path.Combine(library,"carpeta abierta"),gone=Path.Combine(library,"ya no esta.txt"),program=@"C:\Programas\programa.exe";
            File.WriteAllText(kept,"abierto");Directory.CreateDirectory(folder);
            var now=DateTime.UtcNow;
            settings.UsageHistory=[new("abierto.txt",kept,HitKinds.File,"",2,now.AddMinutes(-3)),new("carpeta abierta",folder,HitKinds.Folder,"",1,now.AddMinutes(-9)),new("ya no esta.txt",gone,HitKinds.File,"",1,now.AddMinutes(-1)),new("programa",program,HitKinds.App,"",5,now)];
            settings.UseCounts[kept]=2;settings.UseCounts[program]=5;settings.ShowLastOpened=true;settings.Save();
            await Search("");
            string[] Opened()=>[..Rows().Where(row=>row.Group==ResultGroups.Opened).Select(row=>row.Hit.Path)];
            Check(Opened().SequenceEqual([kept,folder]),"opened: with nothing written, what was opened last goes first and what is gone is left out: "+string.Join(", ",Opened()));
            Check(Rows().FirstOrDefault()?.Group==ResultGroups.Opened,"opened: on top of the list");
            string when=UiText.Get(UiStrings.OpenedMinutes,3);
            Check(Rows()[0].Subtitle.EndsWith(when,StringComparison.Ordinal)&&!Rows()[0].Subtitle.Contains('\\'),"opened: it says its folder and how long ago: "+Rows()[0].Subtitle);
            await Task.Delay(300);Picture("opened");
            await (Task)Call(window,"ClearOpened")!;
            var saved=ScoutSettings.Load();
            Check(Opened().Length==0&&saved.UsageHistory.All(usage=>usage.Kind==HitKinds.App)&&saved.UsageHistory.Count==1&&!saved.UseCounts.ContainsKey(kept)&&saved.UseCounts.ContainsKey(program),"opened: clearing it forgets it on the disk too, and only that");
            Press((Button)Get(window,"ToastButton")!);
            Check(await When(()=>Opened().SequenceEqual([kept,folder]))&&ScoutSettings.Load().UseCounts.GetValueOrDefault(kept)==2,"opened: and it can be undone");
            settings.ShowLastOpened=false;await Search("");
            Check(Opened().Length==0,"opened: turned off in Settings it does not show");

            // Nothing of the chosen kind, but there is of another.
            var there=(Button)Get(window,"EmptyElsewhereButton")!;
            await Search("scoutprobe");filters.Selected=SearchModes.Photos;await Search("scoutprobe");
            bool offered=await When(()=>there.IsVisible);
            Check(offered,"elsewhere: with no photos, it says where there are results: "+((TextBlock)Get(window,"EmptyStateTitle")!).Text);
            // The same search is repeated by itself: what was already said does not blink.
            bool blinked=false;void Look(object? s,EventArgs e)=>blinked|=!there.IsVisible;
            CompositionTarget.Rendering+=Look;
            try{for(int i=0;i<3;i++){await ((Task)Call(window,"RefreshResults",false)!).WaitAsync(TimeSpan.FromSeconds(20));await Task.Delay(80);}}
            finally{CompositionTarget.Rendering-=Look;}
            Check(!blinked,"elsewhere: and it stays while the same is searched again");
            Picture("elsewhere");
            if(offered)
            {
                Press(there);
                Check(await When(()=>filters.Selected!=SearchModes.Photos&&Rows().Any(row=>row.Hit.Title.StartsWith("scoutprobe",StringComparison.OrdinalIgnoreCase)))&&!there.IsVisible,"elsewhere: its button goes there: "+filters.Selected);
            }
            await Search("nada que se llame asi zzqx");filters.Selected=SearchModes.Photos;await Search("nada que se llame asi zzqx");await Task.Delay(700);
            Check(!there.IsVisible,"elsewhere: with nothing anywhere it promises nothing");

            // Tab takes the gray word; with nothing in gray it still goes to the next kind.
            bool Tab()
            {
                var pressed=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(query)!,Environment.TickCount,Key.Tab){RoutedEvent=Keyboard.PreviewKeyDownEvent};
                query.RaiseEvent(pressed);return pressed.Handled;
            }
            filters.Selected=SearchModes.All;window.Activate();query.Focus();
            settings.UseCounts[Environment.ProcessPath!]=9;
            await Search("scoutpr");
            var gray=(QueryCompletion)Get(window,"completion")!;
            Check(await When(()=>gray.Offered.Length>0,5),"tab: the rest of the word is in gray");
            await Task.Delay(100);Picture("tab");
            string whole="scoutpr"+gray.Offered;
            Check(Tab()&&query.Text==whole&&whole.Length>7&&filters.Selected==SearchModes.All,$"tab: it writes the rest and stays in the same kind ({query.Text}, {filters.Selected})");
            await When(()=>gray.Offered=="",5);
            Check(Tab()&&filters.Selected!=SearchModes.All&&query.Text==whole,$"tab: with nothing in gray it goes to the next kind ({filters.Selected})");

            await Requests();
            await Photo();
            await Question();
        }
        finally{Application.Current.Resources["UseAnimations"]=motion;}
        if(faults.Count>0)throw new Exception(string.Join(Environment.NewLine,faults));

        // «Busca cocodrilo en mis fotos»: the words say where to look, and the selector shows it.
        async Task Requests()
        {
            string picture=Path.Combine(library,"cocodrilo zz.png"),other=Path.Combine(library,"iguana zz.png"),text=Path.Combine(library,"cocodrilo zz.txt");
            foreach(string file in new[]{picture,other})
            {
                var drawn=new PngBitmapEncoder();drawn.Frames.Add(BitmapFrame.Create(new WriteableBitmap(8,8,96,96,PixelFormats.Pbgra32,null)));
                using var stream=File.Create(file);drawn.Save(stream);
            }
            File.WriteAllText(text,"cocodrilo");File.SetLastWriteTimeUtc(picture,DateTime.UtcNow.AddDays(-3));
            await store.IndexMetadataAsync([library],null,default);
            // The files just written also reach Scout by their own notice, and that search takes the place of the one awaited here: the last one counts.
            filters.Selected=SearchModes.All;await Search("");
            string[] Files()=>[..Rows().Select(row=>row.Hit.Path).Where(File.Exists)];
            string Seen()=>filters.Selected+": "+string.Join(", ",Rows().Select(row=>row.Group+"/"+row.Hit.Title));
            await Search("busca cocodrilo zz en mis fotos");
            Check(await When(()=>filters.Selected==SearchModes.Photos&&Files().SequenceEqual([picture])),"request: only that, and only among the photos ("+Seen()+")");
            await Search("puedes abrir mis fotos");
            Check(await When(()=>filters.Selected==SearchModes.Photos&&Files() is var all&&Array.IndexOf(all,other)>=0&&Array.IndexOf(all,other)<Array.IndexOf(all,picture)),"request: their photos, the last ones first ("+Seen()+")");
            await Search("cocodrilo zz");
            Check(await When(()=>filters.Selected==SearchModes.All&&Files().Contains(text)&&Files().Contains(picture)),"request: without saying where, everything again ("+Seen()+")");
            await Search("busca cocodrilo zz en mis fotos");filters.Selected=SearchModes.Documents;await Search("busca cocodrilo zz en mis fotos ");
            Check(await When(()=>filters.Selected==SearchModes.Documents&&Files().SequenceEqual([text])),"request: what is chosen by hand stays ("+Seen()+")");
            await Search("");filters.Selected=SearchModes.All;
            Check(window.TryWidgetOrder("Busca cocodrilo zz en mis fotos.")&&filters.Selected==SearchModes.Photos,"request: said, it does the same ("+query.Text+", "+filters.Selected+")");
            filters.Selected=SearchModes.All;await Search("");
            await Search("qué significa machine learning");
            Check(Rows() is [{IsBest:true} first,..]&&first.Hit.Title.Contains("Google",StringComparison.Ordinal)&&filters.Selected==SearchModes.All,"request: a question of general knowledge, the internet first ("+Seen()+")");
            await Search("");
            foreach(string file in new[]{picture,other,text})File.Delete(file);
            await store.IndexMetadataAsync([library],null,default);
        }

        async Task Photo()
        {
            filters.Selected=SearchModes.All;
            for(int i=0;i<3;i++)
            {
                var drawing=new DrawingVisual();
                using(var canvas=drawing.RenderOpen()){canvas.DrawRectangle(new LinearGradientBrush(Colors.SteelBlue,Colors.Orange,90),null,new Rect(0,0,800,600));canvas.DrawEllipse(Brushes.White,null,new Point(200+i*180,220),70,70);}
                var bitmap=new RenderTargetBitmap(800,600,96,96,PixelFormats.Pbgra32);bitmap.Render(drawing);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(library,$"fotoprueba{i}.png"));encoder.Save(file);
            }
            await store.IndexMetadataAsync([library],null,CancellationToken.None);
            await Search("fotoprueba");filters.Selected=SearchModes.Photos;await Search("fotoprueba");
            var list=(ListBox)Get(window,"Results")!;
            IEnumerable<PhotoTile> Tiles(DependencyObject root)
            {
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is PhotoTile tile)yield return tile;else foreach(var inside in Tiles(child))yield return inside;}
            }
            PhotoTile[] Shown()=>[..Tiles(list).Where(tile=>tile.IsVisible&&tile.ShowsPicture)];
            if(!await When(()=>Shown().Length>=3)){Check(false,"photo: the small photos show");return;}
            var row=(ResultItem)Shown()[0].DataContext;
            var flown=new List<Rect>();
            void Watch(object? s,EventArgs e){if(Get(window,"photoFlight") is PhotoFlight {Flying:true} flight&&(flown.Count==0||flown[^1]!=flight.At))flown.Add(flight.At);}
            CompositionTarget.Rendering+=Watch;
            try
            {
                list.SelectedItem=row;
                Call(window,"ShowPreview");
                bool left=await When(()=>flown.Count>0,8);
                Check(left,"photo: the small one leaves its place");
                await When(()=>flown.Count>4,2);Picture("photo-half");
                Check(await When(()=>Get(window,"photoFlight") is PhotoFlight {Flying:false},8),"photo: it arrives");
                var view=(PreviewView?)Get(window,"preview");
                Check(view is {IsVisible:true}&&view.PictureSurface.Opacity==1&&view.WholePicture is not null,"photo: and the real one is there");
                Check(flown.Count>2&&flown[^1].Width>flown[0].Width*1.3&&flown.Zip(flown.Skip(1)).All(pair=>pair.Second.Width>=pair.First.Width-2),$"photo: it only grows on the way ({flown.FirstOrDefault()} to {flown.LastOrDefault()}, {flown.Count} frames)");
                await Task.Delay(200);Picture("photo-whole");
                double grown=flown.Count>0?flown[^1].Width:0;flown.Clear();
                Call(window,"BackFromPreview");
                bool back=await When(()=>flown.Count>0,8);
                Check(back&&await When(()=>Get(window,"photoFlight") is PhotoFlight {Flying:false},8),"photo: closed, it goes back");
                Check(flown.Count>2&&flown[^1].Width<grown*.8,$"photo: down to its size among the results ({flown.FirstOrDefault()} to {flown.LastOrDefault()})");
                await Task.Delay(200);
                Check(Tiles(list).Where(tile=>tile.IsVisible).All(tile=>tile.Frame.Opacity==1)&&!(bool)Get(window,"previewOpen")!,"photo: and no hole is left among them");
            }
            finally{CompositionTarget.Rendering-=Watch;}
        }

        async Task Question()
        {
            filters.Selected=SearchModes.All;await Search("scoutprobe");
            var origin=(Button)Get(window,"SettingsButton")!;
            foreach(bool destroys in new[]{false,true})
            {
                QuestionBirth.Note(origin);
                Rect dialogAt=default,button=default;int darkened=0;double start=0;
                var looks=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(30)};var began=DateTime.UtcNow;int turn=0;
                looks.Tick+=(_,_)=>
                {
                    var dialog=Application.Current.Windows.OfType<MaterialWindow>().FirstOrDefault(one=>one.Owner==window&&one.IsLoaded);
                    if(dialog is null)return;
                    if(turn++==0)start=((dialog.Content as FrameworkElement)?.RenderTransform as TransformGroup)?.Value.M11??1;
                    if((DateTime.UtcNow-began).TotalMilliseconds<900)return;
                    looks.Stop();
                    double scale=VisualTreeHelper.GetDpi(window).DpiScaleX;
                    dialogAt=new(dialog.Left+MaterialWindow.Halo,dialog.Top+MaterialWindow.Halo,dialog.ActualWidth-2*MaterialWindow.Halo,dialog.ActualHeight-2*MaterialWindow.Halo);
                    var from=origin.PointToScreen(new Point());button=new(from.X/scale,from.Y/scale,origin.ActualWidth,origin.ActualHeight);
                    foreach(var piece in new[]{(UIElement)Get(window,"Surface")!,(UIElement)Get(window,"ResultsSurface")!})
                        darkened+=AdornerLayer.GetAdornerLayer(piece)?.GetAdorners(piece)?.OfType<ConfirmDialog.Shade>().Count()??0;
                    Buttons(dialog).Last(one=>one.IsVisible).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                };
                looks.Start();
                bool answer=ConfirmDialog.Ask(window,new("¿Quitar esto?","Se puede volver a poner.","Quitar",Destroys:destroys));
                looks.Stop();
                Check(answer,"question: the answer is kept while it goes back to its button");
                Check(dialogAt.IntersectsWith(button),$"question: it is over the button that asked for it ({dialogAt}, button {button})");
                Check(start<1,$"question: it starts smaller than it ends ({start:F2})");
                Check(destroys?darkened>0:darkened==0,$"question: what is behind goes dark only when it cannot be taken back ({destroys}, {darkened})");
                Check(!Application.Current.Windows.OfType<MaterialWindow>().Any(one=>one.Owner==window&&one.IsVisible),"question: and it is gone");
                await Task.Delay(200);
            }
            static IEnumerable<Button> Buttons(DependencyObject root)
            {
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is Button one)yield return one;foreach(var inside in Buttons(child))yield return inside;}
            }
        }
    }
}
