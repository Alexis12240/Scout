using System;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

/// <summary>The commands that already existed, the folders, the shortcuts and the song, asked for as a person says it.</summary>
public partial class MainWindow
{
    static CommandSpec? UsualCommand(string? id)=>CommandCatalog.All.FirstOrDefault(command=>command.Id==id);

    /// <summary>«Bailando · Enrique Iglesias», or null when nothing plays.</summary>
    string? NowSounding()=>mediaWidgetService?.CurrentSnapshot is {IsAvailable:true} track?string.Join(" · ",new[]{track.Title,track.Artist}.Where(part=>part.Length>0)):null;

    /// <summary>What the row says, and whether it can be done now; null when this Windows does not have it.</summary>
    (string Title,string Detail,string Icon,bool Sure)? DescribeCommand(WidgetOrders.Asked asked,NowPlayingSnapshot? track)
    {
        if(WidgetOrders.IsAssistant(asked.Order))return DescribeAssistant(asked);
        if(asked.Order>=WidgetOrder.Latest)return DescribeFiles(asked);
        if(asked.Order>=WidgetOrder.Close)return DescribeMachine(asked);
        bool english=EnglishLevels;
        switch(asked.Order)
        {
            case WidgetOrder.Command:
                if(UsualCommand(asked.Value) is not {} command)return null;
                return (CommandLocalization.Title(command,UiText.Language),CommandLocalization.Detail(command,UiText.Language),UiIcons.PreferredKey(UiIcons.KeyForCommand(command)),true);
            case WidgetOrder.Folder:
                if(!Enum.TryParse<Environment.SpecialFolder>(asked.Value,out var folder)||Environment.GetFolderPath(folder) is not {Length:>0} path)return null;
                string name=folder switch
                {
                    Environment.SpecialFolder.MyPictures=>english?"Open Pictures":"Abrir Imágenes",
                    Environment.SpecialFolder.MyMusic=>english?"Open Music":"Abrir Música",
                    _=>english?"Open Videos":"Abrir Videos"
                };
                return (name,path,"FolderMaterialIcon",true);
            case WidgetOrder.Shortcuts:
                return (english?"Keyboard shortcuts":"Atajos de teclado",english?"See and change them in Settings":"Verlos y cambiarlos en Ajustes","KeyboardMaterialIcon",true);
            case WidgetOrder.Song:
                bool there=NowSounding() is not null;
                return (there?track!.Title:english?"What is playing":"Qué canción suena",there?track!.Artist:UiText.Get(UiStrings.VoiceNothingPlaying),"MusicNoteIcon",there);
            default:
                int seconds=Jump(asked);
                string length=TimerWords.Length(TimeSpan.FromSeconds(Math.Abs(seconds)),english);
                bool plays=NowSounding() is not null;
                return ((seconds<0?english?"Go back ":"Regresar ":english?"Skip ahead ":"Adelantar ")+length,NowSounding()??UiText.Get(UiStrings.VoiceNothingPlaying),seconds<0?"SkipPreviousMaterialIcon":"SkipNextMaterialIcon",plays);
        }
    }

    static int Jump(WidgetOrders.Asked asked)=>int.TryParse(asked.Value,System.Globalization.NumberStyles.AllowLeadingSign,System.Globalization.CultureInfo.InvariantCulture,out int seconds)?seconds:0;

    async Task RunCommandOrder(WidgetOrders.Asked asked)
    {
        if(exiting)return;
        using var measured=PerformanceLog.Time("order",asked.Order.ToString());
        try
        {
            switch(asked.Order)
            {
                case WidgetOrder.Command when UsualCommand(asked.Value) is {} command:await RunUsualCommand(command,WidgetOrders.Delicate(asked));return;
                case WidgetOrder.Folder when Enum.TryParse<Environment.SpecialFolder>(asked.Value,out var folder):
                    await OffWindow.Run(()=>Launcher.Open(Environment.GetFolderPath(folder)));
                    QueryBox.Clear();Hide();
                    return;
                case WidgetOrder.Shortcuts:
                    QueryBox.Clear();
                    if(!IsVisible)ShowScout();
                    OpenPreferences(PreferenceSection.Shortcuts);
                    return;
                case WidgetOrder.Song:
                    await MediaReady();
                    QueryBox.Clear();
                    Notify(NowSounding()??UiText.Get(UiStrings.VoiceNothingPlaying));
                    return;
                case WidgetOrder.Seek:await JumpInSong(Jump(asked));return;
                case >=WidgetOrder.Remind:await RunAssistantOrder(asked);return;
                case >=WidgetOrder.Latest:await RunFileOrder(asked);return;
                default:await RunMachineOrder(asked);return;
            }
        }
        catch(Exception error){FailureLog.RecordTolerated(error,"command-order");NotifyFailure(PlainError.Text(error,UiText.Language));}
    }

    async Task RunUsualCommand(CommandSpec command,bool delicate)
    {
        // Its screens, and the question before what empties or closes, need the bar.
        if((delicate||command.Confirm||command.Category==CommandCategories.Scout)&&!IsVisible)ShowScout();
        if(command.Category==CommandCategories.Scout)
        {
            QueryBox.Clear();
            if(command.Id is "scout-index" or "scout-resume")NotifyDone(EnglishLevels?"Updating the index":"Actualizando el índice");
            await ExecuteScoutCommand(command.Id);
            if(command.Id=="scout-pause")NotifyDone(EnglishLevels?"Index paused":"Índice en pausa");
            return;
        }
        if(await SystemActions.Execute(command,this,previous) is not {} message)return; // The question was answered with no.
        QueryBox.Clear();
        if(message.Length>0)NotifyDone(message);else Hide(); // What it did is on the screen, behind Scout.
    }

    async Task JumpInSong(int seconds)
    {
        await MediaReady();
        QueryBox.Clear();
        if(NowSounding() is null){Notify(UiText.Get(UiStrings.VoiceNothingPlaying));return;}
        // Radio has no line to move along, and the island says it when the application refuses.
        if(!NowPlayingStrip.LetsSeek){NotifyFailure(UiText.Get(UiStrings.NowPlayingSeekRefused));return;}
        if(!await NowPlayingStrip.SeekBy(TimeSpan.FromSeconds(seconds)))return;
        string length=TimerWords.Length(TimeSpan.FromSeconds(Math.Abs(seconds)),EnglishLevels);
        NotifyDone(seconds<0?EnglishLevels?length+" back":length+" atrás":EnglishLevels?length+" ahead":length+" adelante",()=>JumpInSong(-seconds).Observe("seek-undo"));
    }

    /// <summary>A sum that was said. In the bar its result is already the first row; the capsule says it.</summary>
    bool TrySaidSum(string utterance)
    {
        if(exiting||QuickCalculator.Evaluate(utterance.Trim(' ','.','¿','?')) is not {Status:QuickCalculationStatus.Success} sum)return false;
        if(Talking)Notify(sum.Expression+" = "+sum.Format(System.Globalization.CultureInfo.CurrentCulture));
        return true;
    }
}
