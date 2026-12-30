using System;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

/// <summary>
/// What was ordered by voice. The simple orders run by themselves and a notice says what was done, with
/// «Deshacer» where it can be taken back. The delicate ones are asked first with the usual question.
/// </summary>
public partial class MainWindow
{
    readonly VoiceIntentEngine writtenOrders=new(); // Only the exact rules: what is written is usually a search.

    const int DictationReadyDays=7,DictationReadyMs=1200;

    /// <summary>Who has dictated these days finds the engine ready: it loads a moment after Scout appears, once the bar has
    /// finished moving, and leaves the memory by itself when it is not used.</summary>
    void WatchDictation()=>IsVisibleChanged+=async(_,_)=>
    {
        if(!IsVisible||ManualInitialization||settings.DictatedOn is not {} last||DateTime.UtcNow-last>TimeSpan.FromDays(DictationReadyDays))return;
        try
        {
            await Task.Delay(DictationReadyMs);
            if(exiting||!IsVisible)return;
            EnsureDictationController();
            if(dictation is {} engine)await engine.WarmUpAsync(DictationChoices());
        }
        catch(Exception error){FailureLog.RecordTolerated(error,"dictation-ahead");}
    };

    volatile int dictationPause=VoiceOrders.SearchPause;

    /// <summary>With each new word: a whole order ends the dictation sooner than something that is being looked for.</summary>
    void WaitFor(string heard)
    {
        // «Abre…», «anota que…»: nothing can be done with it yet, so waiting makes no order slower.
        if(OrderText.Halfway(heard)){dictationPause=VoiceOrders.UnfinishedPause;return;}
        if(AskedPlan(DictationText.ForSearch(heard)) is {} plan){dictationPause=plan.Order==WidgetOrder.Follow?VoiceOrders.WholePause:VoiceOrders.OpenEndedPause;return;}
        // With the page at the end, a song is already whole.
        if(MusicOrder.Parse(DictationText.ForSearch(heard)) is {Page:not null}){dictationPause=VoiceOrders.WholePause;return;}
        if(WidgetOrders.Parse(DictationText.ForSearch(heard)) is {} usual&&WidgetOrders.IsCommand(usual.Order))
        {
            // «Adelanta treinta segundos» is whole; a name or a time may go on, and what empties or closes is given time to be taken back.
            if(usual.Order is WidgetOrder.Close or WidgetOrder.Switch&&AskedApplication(usual) is null||usual.Order==WidgetOrder.Arrange&&AskedArrangement(usual) is null){dictationPause=VoiceOrders.SearchPause;return;}
            // «Recuérdame en cinco minutos…»: what is still to come is the most important.
            if(usual.Order is WidgetOrder.Remind or WidgetOrder.RemindWhen&&ReminderText.Unfinished(DictationText.ForSearch(heard),DateTime.Now)){dictationPause=VoiceOrders.UnfinishedPause;return;}
            if(usual.Order is WidgetOrder.Note or WidgetOrder.Remind or WidgetOrder.RemindWhen){dictationPause=VoiceOrders.ReminderPause;return;}
            dictationPause=WidgetOrders.Delicate(usual)||usual.Value is "window-snap-left" or "window-snap-right"||usual.Order is WidgetOrder.Folder or WidgetOrder.Switch or WidgetOrder.Arrange or WidgetOrder.TurnOffLater or WidgetOrder.Answer?VoiceOrders.OpenEndedPause:VoiceOrders.WholePause;
            return;
        }
        var understood=writtenOrders.ResolveAsync(DictationText.ForSearch(heard)); // Only rules: it is already done.
        dictationPause=understood.IsCompletedSuccessfully?VoiceOrders.Pause(understood.Result,apps):VoiceOrders.SearchPause;
        // «Pon Chrome… a la derecha»: where is still to come.
        if(dictationPause<VoiceOrders.OpenEndedPause&&WidgetOrders.MayGoOn(heard))dictationPause=VoiceOrders.OpenEndedPause;
    }

    DictationOptions DictationChoices()=>new(
        Language:string.IsNullOrWhiteSpace(settings.SpeechLanguage)?"auto":settings.SpeechLanguage,
        DeviceId:string.IsNullOrWhiteSpace(settings.MicrophoneId)?null:settings.MicrophoneId,
        LiveLanguage:UiText.Language[..2]);

    void RememberDictated()
    {
        if(settings.DictatedOn?.Date==DateTime.UtcNow.Date)return;
        settings.DictatedOn=DateTime.UtcNow.Date;
        try{settings.Save();}catch(Exception error){FailureLog.RecordTolerated(error,"dictation-day");}
    }

    /// <summary>The same order, written: Enter does what saying it would do. False when it is a search, when another row
    /// was chosen or when something is called exactly that; an application is opened from its row, as always.</summary>
    internal async Task<bool> TryWrittenOrder()
    {
        string text=QueryBox.Text.Trim();
        if(mode!=SearchModes.All||!text.Contains(' ')||Results.SelectedIndex>0)return false;
        if(Results.SelectedItem is ResultItem row&&string.Equals(row.Title,text,StringComparison.CurrentCultureIgnoreCase))return false;
        // A song that was asked for comes before any other order, as when it is said. A row left by the previous words does not count.
        if(Results.SelectedItem is ResultItem{Command.Id:MusicOrder.Command}&&AskedSong(text) is not null)return false;
        // Neither does an order of the widgets that is already the first row.
        if(Results.SelectedItem is ResultItem{Command:{} chosen}&&WidgetOrders.Of(chosen.Id) is not null&&WidgetOrders.Parse(text) is not null)return false;
        var order=await writtenOrders.ResolveAsync(text);
        if(order.Level!=VoiceIntentLevel.Rule||order.Action==VoiceActionKind.OpenApp||VoiceOrders.Outcome(order) is not (VoiceOutcome.Run or VoiceOutcome.Ask))return false;
        if(!string.Equals(QueryBox.Text.Trim(),text,StringComparison.Ordinal))return false;
        await RunVoiceOrder(order);
        return true;
    }

    internal async Task RunVoiceOrder(VoiceIntentResult order)
    {
        if(exiting)return;
        using var measured=PerformanceLog.Time("order",order.Action.ToString(),VoiceOrders.Outcome(order).ToString());
        try
        {
            // Those of the volume and the brightness are followed by «más», not repeated.
            if(VoiceOrders.Outcome(order)==VoiceOutcome.Run&&order.Action is not (VoiceActionKind.SetVolume or VoiceActionKind.SetBrightness))lastOrder=(DateTime.UtcNow,()=>RunVoiceOrder(order));
            switch(VoiceOrders.Outcome(order))
            {
                case VoiceOutcome.Leave:TalkToBar();return;
                case VoiceOutcome.Decline:
                    Notify(UiText.Get(order.Action==VoiceActionKind.DeleteFile?UiStrings.VoiceNoDelete:UiStrings.VoiceNoSend));return;
                case VoiceOutcome.Ask:
                    if(!IsVisible)ShowScout();
                    if(order.Action==VoiceActionKind.ExitScout){AskToExit();return;}
                    break;
            }
            switch(order.Action)
            {
                case VoiceActionKind.OpenApp:
                    if(VoiceOrders.Application(order.Target,apps.OrderByDescending(app=>settings.UseCounts.TryGetValue(app.Path,out int times)?times:0).ToList()) is {} app)
                    {
                        TalkOpens(app.Title);
                        await ExecuteItem(new ResultItem(app,ResultGroups.Applications));
                    }
                    else{TalkToBar();Notify(UiText.Get(UiStrings.VoiceNoApplication,order.Target!));} // The words stay as a search.
                    return;
                case VoiceActionKind.SetVolume:case VoiceActionKind.SetBrightness:await VoiceLevel(order);return;
                case VoiceActionKind.ToggleMute:await VoiceMute(order.Value!="off");return;
                case VoiceActionKind.MediaPlayPause:case VoiceActionKind.MediaNext:case VoiceActionKind.MediaPrevious:await VoicePlayback(order);return;
                case VoiceActionKind.ToggleWifi:case VoiceActionKind.ToggleBluetooth:case VoiceActionKind.ToggleHotspot:case VoiceActionKind.ToggleTheme:await VoiceSwitch(order);return;
            }
            if(CommandCatalog.All.FirstOrDefault(one=>one.Id==(order.CommandId??VoiceIntentPolicy.DefaultCommandId(order.Action,order.Value))) is not {} command)return;
            if(await SystemActions.Execute(command,this,previous,order.LegacyIntent) is not {} message)return; // The question was answered with no.
            QueryBox.Clear();
            if(message.Length>0)NotifyDone(message);
            else if(order.Action==VoiceActionKind.ClearClipboard)NotifyDone(UiText.Get(UiStrings.VoiceClipboardCleared));
            else Hide(); // What it did is on the screen, behind Scout.
        }
        catch(Exception error){FailureLog.RecordTolerated(error,"voice-order");NotifyFailure(PlainError.Text(error,UiText.Language));}
    }

    void VoiceDone(string message,Func<Task>? undo=null)
    {
        QueryBox.Clear();
        NotifyDone(message,undo is null?null:()=>undo().Observe("voice-undo"));
    }

    async Task VoiceLevel(VoiceIntentResult order)
    {
        bool light=order.Action==VoiceActionKind.SetBrightness;
        var now=hardwareSliderService is {} reader?await reader.RefreshAsync(light):HardwareLevelsSnapshot.Unavailable;
        int before=light?now.BrightnessPercent:now.VolumePercent;
        if(!(light?now.BrightnessAvailable:now.VolumeAvailable)||hardwareSliderService is not {} service||VoiceOrders.Level(order,before) is not int level)
        {NotifyFailure(UiText.Get(light?UiStrings.VoiceNoBrightness:UiStrings.VoiceNoVolume));return;}
        // Asking for a volume is asking to hear it, as with the slider.
        Task<bool> Write(int value,bool muted)=>light?service.TrySetBrightnessPercentAsync(value):service.TrySetVolumeAndMuteAsync(value,muted);
        if(!await Write(level,level==0&&now.IsMuted)){NotifyFailure(UiText.Get(light?UiStrings.VoiceNoBrightness:UiStrings.VoiceNoVolume),()=>VoiceLevel(order).Observe("voice-level"));return;}
        lastLevel=(DateTime.UtcNow,light,level<before,level<before);
        VoiceDone(UiText.Get(light?UiStrings.VoiceBrightness:UiStrings.VoiceVolume,level),async()=>
        {
            if(!await Write(before,now.IsMuted))NotifyFailure(UiText.Get(UiStrings.UndoFailed));
        });
    }

    async Task VoiceMute(bool silent)
    {
        var now=hardwareSliderService is {} reader?await reader.RefreshAsync(false):HardwareLevelsSnapshot.Unavailable;
        if(!now.VolumeAvailable||hardwareSliderService is not {} service||!await service.TrySetMutedAsync(silent)){NotifyFailure(UiText.Get(UiStrings.VoiceNoVolume));return;}
        VoiceDone(UiText.Get(silent?UiStrings.VoiceMuted:UiStrings.VoiceSounding),now.IsMuted==silent?null:async()=>
        {
            if(!await service.TrySetMutedAsync(!silent))NotifyFailure(UiText.Get(UiStrings.UndoFailed));
        });
    }

    async Task VoicePlayback(VoiceIntentResult order)
    {
        if(order.Action==VoiceActionKind.MediaPlayPause)
        {
            var answer=await SetPlayback(order.Value switch{"pause"=>false,"play"=>true,_=>null});
            if(answer is PlaybackAnswer.Playing or PlaybackAnswer.Paused){VoiceDone(UiText.Get(answer==PlaybackAnswer.Paused?UiStrings.VoicePaused:UiStrings.VoicePlaying));return;}
            QueryBox.Clear();
            if(answer==PlaybackAnswer.Refused)PlaybackRefused();else Notify(UiText.Get(UiStrings.VoiceNothingPlaying));
            return;
        }
        await MediaReady();
        bool next=order.Action==VoiceActionKind.MediaNext;
        if(mediaWidgetService is not {} player||!await (next?player.TryNextAsync():player.TryPreviousAsync())){QueryBox.Clear();Notify(UiText.Get(UiStrings.VoiceNothingPlaying));return;}
        VoiceDone(UiText.Get(next?UiStrings.VoiceNext:UiStrings.VoicePrevious));
    }

    async Task VoiceSwitch(VoiceIntentResult order)
    {
        string id=VoiceIntentPolicy.DefaultCommandId(order.Action)!,on=UiText.Get(UiStrings.QuickToggleOn),off=UiText.Get(UiStrings.QuickToggleOff);
        string? before=await QuickSettings.StateAsync(id);
        Task<string> Set(string value)=>QuickSettings.ToggleAsync(id,value switch{"on"=>DesiredToggleState.On,"off"=>DesiredToggleState.Off,_=>DesiredToggleState.Toggle},value is "dark" or "light"?value:null);
        string after=await Set(order.Value!);
        bool theme=order.Action==VoiceActionKind.ToggleTheme;
        if(!theme&&after!=on&&after!=off){NotifyFailure(after);return;}
        string back=order.Value switch{"on"=>"off","off"=>"on","dark"=>"light",_=>"dark"};
        string name=order.Action switch{VoiceActionKind.ToggleWifi=>"Wi-Fi",VoiceActionKind.ToggleBluetooth=>"Bluetooth",_=>UiText.Get(UiStrings.VoiceHotspot)};
        VoiceDone(theme?after:name+" "+after.ToLower(System.Globalization.CultureInfo.GetCultureInfo(UiText.Language)),before is null||before==after?null:async()=>
        {
            if(await Set(back)!=before)NotifyFailure(UiText.Get(UiStrings.UndoFailed));
        });
    }
}
