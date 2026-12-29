using System;
using System.Runtime.InteropServices;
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
