using System;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

/// <summary>The window of an application that is named: «maximiza Chrome», «minimiza Word», «pon Excel a la izquierda».</summary>
public partial class MainWindow
{
    static readonly TimeSpan OpensWithin=TimeSpan.FromSeconds(12),OpenLook=TimeSpan.FromMilliseconds(400);

    /// <summary>What is neither open nor installed is a search. A page of Scout that is not out is opened, in its own place whatever side was said.</summary>
    WidgetOrders.Asked? AskedArrangement(WidgetOrders.Asked asked)
    {
        var (how,named)=WidgetOrders.Arranged(asked);
        if(named.Length==0)return null;
        if(OpenPage(named) is not null)return how is "left" or "right" or "other"?OpenPage(named) is {} shown?new(WidgetOrder.Page,shown.Page):null:asked;
        var found=FindApplication(named);
        if(found.Windows.Count>0||found.Installed is not null)return asked;
        return how!="minimize"&&WidgetOrders.Parse(named) is {Order:WidgetOrder.Page,Whole:true,Page:{} page} open&&PageOn(page)?open:null;
    }

    (string Title,string Detail,string Icon,bool Sure)? DescribeArrangement(WidgetOrders.Asked asked)
    {
        bool english=EnglishLevels;
        var (how,named)=WidgetOrders.Arranged(asked);
        if(OpenPage(named) is {} page)return (Does(page.Page.Title),english?"Its small window":"Su ventanita",Icon(),true);
        var found=FindApplication(named);
        if(found.Windows.Count==0)
            return ((english?"Open ":"Abrir ")+found.Name,(english?"It is not open yet":"Todavía no está abierta")+how switch
            {
                "maximize"=>english?". It opens maximized":". Se abre maximizada",
                "left"=>english?". It opens on the left":". Se abre a la izquierda",
                "right"=>english?". It opens on the right":". Se abre a la derecha",
                "other"=>english?". It opens on the other screen":". Se abre en la otra pantalla",
                _=>""
            },"AppsMaterialIcon",true);
        if(how=="other"&&System.Windows.Forms.Screen.AllScreens.Length<2)return (Does(found.Name),english?"Only one screen is connected":"Solo hay una pantalla conectada",Icon(),false);
        return (Does(found.Name),how=="minimize"&&found.Windows.Count>1?english?$"{found.Windows.Count} windows":$"{found.Windows.Count} ventanas":found.Windows[0].Title,Icon(),true);

        string Does(string name)=>how switch
        {
            "maximize"=>(english?"Maximize ":"Maximizar ")+name,
            "minimize"=>(english?"Minimize ":"Minimizar ")+name,
            "restore"=>(english?"Restore ":"Restaurar ")+name,
            "left"=>english?$"Put {name} on the left":$"Poner {name} a la izquierda",
            "right"=>english?$"Put {name} on the right":$"Poner {name} a la derecha",
            _=>english?$"Move {name} to the other screen":$"Pasar {name} a la otra pantalla"
        };
        string Icon()=>how switch{"maximize"=>"MaximizeIcon","minimize"=>"MinusIcon","restore"=>"RestoreIcon",_=>"MonitorMaterialIcon"};
    }

    async Task Arrange(WidgetOrders.Asked asked)
    {
        bool english=EnglishLevels,said=saidAloud;
        var (how,named)=WidgetOrders.Arranged(asked);
        if(OpenPage(named) is {} page)
        {
            QueryBox.Clear();
            if(how=="minimize"){page.Leave();return;}
            Hide();page.Activate();page.Enlarge(how=="maximize");
            return;
        }
        var found=FindApplication(named);
        if(how=="other"&&System.Windows.Forms.Screen.AllScreens.Length<2){Notify(english?"Only one screen is connected":"Solo hay una pantalla conectada");return;}
        if(found.Windows.Count==0)
        {
            if(found.Installed is not {} app||said&&how is "minimize" or "restore"){Notify(english?$"{found.Name} is not open":$"{found.Name} no está abierta");return;}
            TalkOpens(app.Title);
            await ExecuteItem(new ResultItem(app,ResultGroups.Applications));
            if(how is "minimize" or "restore")return;
            for(var end=DateTime.UtcNow+OpensWithin;found.Windows.Count==0;found=FindApplication(named))
            {
                if(exiting||DateTime.UtcNow>end)return;
                await Task.Delay(OpenLook);
            }
            // It puts itself where it was the last time first.
            await Task.Delay(OpenLook);
            await Task.Run(()=>Place(found.Windows[0],how));
            return;
        }
        // The one in front, except to bring one back: that is the one that is not as usual.
        var windows=how=="minimize"?found.Windows:[how=="restore"?found.Windows.FirstOrDefault(one=>Native.Minimized(one.Handle),found.Windows[0]):found.Windows[0]];
        if(await Task.Run(()=>windows.Count(one=>Place(one,how)))==0){NotifyFailure(UiText.Get(UiStrings.CouldNotExecuteAction));return;}
        QueryBox.Clear();Hide();
    }

    static bool Place(WindowTarget window,string how)=>how switch
    {
        "maximize"=>Native.MaximizeWindow(window),
        "minimize"=>Native.MinimizeWindow(window),
        "restore"=>Native.RestoreWindow(window),
        "left"=>Native.SnapWindow(window,true),
        "right"=>Native.SnapWindow(window,false),
        _=>Native.MoveToOtherScreen(window)
    };
}
