using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
namespace Scout;

/// <summary>At sign-in Scout starts hidden, and Windows shows nothing of a window until it is asked to. Everything the first
/// opening needs (the window's controls, the glass, the capture, the first rows) used to be built when the key was pressed.
/// Here the window is shown once while DWM keeps it cloaked, so it is built and drawn without a single pixel on screen, and
/// it is hidden again. A key pressed in the middle ends the preparation and opens Scout as usual.</summary>
public partial class MainWindow
{
    bool preparingHidden;
    Point preparedFrom;

    /// <summary>What is got ready for later waits until the bar has come out: in an idle turn it still fell in the middle of its
    /// movement, when Scout is opened by hand, and stopped it.</summary>
    void OnceStill(Action act)
    {
        if(exiting)return;
        if(!IslandsInMotion&&!arriving){_ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{if(IslandsInMotion||arriving)OnceStill(act);else act();}));return;}
        var wait=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(80)};
        wait.Tick+=(_,_)=>{wait.Stop();OnceStill(act);};
        wait.Start();
    }

    /// <summary>The first page of settings reads all its controls and styles, and stopped the window three times longer than the
    /// next ones. One is built and laid out where nobody sees it, once, when Scout is left alone; nothing of it is kept.</summary>
    async Task WarmPages()
    {
        do await Task.Delay(2500);while(Scout.Core.ForegroundUse.Active&&!exiting);
        PreferencesWindow? page=null;
        try
        {
            await Dispatcher.InvokeAsync(()=>
            {
                if(!exiting&&!internalPageOpen&&activePreferences is null)page=new PreferencesWindow(settings,Scout.Core.PreferenceSection.General,ReadOcrLanguages());
            },DispatcherPriority.ApplicationIdle);
            await Dispatcher.InvokeAsync(()=>
            {
                if(exiting||internalPageOpen||page?.Content is not UIElement content)return;
                page.Content=null;
                var room=new Size(720,PageHeight);
                content.Measure(room);content.Arrange(new Rect(room));
            },DispatcherPriority.ApplicationIdle);
        }
        finally{page?.Close();}
    }

    void PrepareWhileHidden()
    {
        if(!startedHidden||startupVisibilityRequested||preparingHidden||internalPageOpen||exiting||IsLoaded||source is null)return;
        // Without the cloak the window would flash on screen.
        if(!WindowMaterial.Cloak(source.Handle,true))return;
        preparingHidden=true;
        try
        {
            PrepareInitialLayout();
            preparedFrom=new Point(Left,Top);
            ApplyBackdrop();
            Show();
            NextPreparation(PrepareResultsWhileHidden);
        }
        catch(Exception error)
        {
            FailureLog.RecordTolerated(error,"hidden-preparation");
            FinishHiddenPreparation();
        }
    }
    /// <summary>In idle turns, so a key pressed meanwhile is answered in between.</summary>
    void NextPreparation(Action step)=>_ = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,new Action(()=>
    {
        if(!preparingHidden||exiting)return;
        try{step();}
        catch(Exception error)
        {
            FailureLog.RecordTolerated(error,"hidden-preparation");
            FinishHiddenPreparation();
        }
    }));
    /// <summary>The bar alone does not lay out the results: open them once, or the first letter pays for it.</summary>
    void PrepareResultsWhileHidden()
    {
        if(compact&&Results.Items.Count>0&&string.IsNullOrEmpty(QueryBox.Text))
        {
            showSuggestions=true;
            ApplyLauncherLayout(allowMotion:false);
        }
        NextPreparation(FinishHiddenPreparation);
    }
    void FinishHiddenPreparation()
    {
        if(!preparingHidden)return;
        preparingHidden=false;
        Hide();
        showSuggestions=false;
        ApplyLauncherLayout(allowMotion:false);
        Left=preparedFrom.X;Top=preparedFrom.Y;
        if(source is not null)WindowMaterial.Cloak(source.Handle,false);
    }
}
