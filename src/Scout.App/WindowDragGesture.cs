using System;
using System.Windows;
using System.Windows.Input;
namespace Scout;

/// <summary>Header and mascot drags start only after the pointer really moves.
/// DragMove enters the Windows move/size modal loop even for a plain click; on
/// Windows 11 that loop lingers (snap layouts), so repeated clicks on the mascot
/// stacked those loops and froze the window. A click without movement now never
/// enters it.</summary>
public partial class MainWindow
{
    UIElement? dragSource;Point dragOrigin;
    void BeginPendingDrag(UIElement source,MouseButtonEventArgs e)
    {
        CancelPendingDrag();
        if(!source.CaptureMouse())return;
        dragSource=source;dragOrigin=e.GetPosition(this);
        source.MouseMove+=PendingDragMove;source.MouseLeftButtonUp+=PendingDragUp;source.LostMouseCapture+=PendingDragLost;
    }
    void PendingDragMove(object sender,MouseEventArgs e)
    {
        if(dragSource is null)return;
        if(e.LeftButton!=MouseButtonState.Pressed){CancelPendingDrag();return;}
        var delta=e.GetPosition(this)-dragOrigin;
        if(Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance&&Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance)return;
        CancelPendingDrag();
        MoveScoutWindow();
    }
    void PendingDragUp(object sender,MouseButtonEventArgs e)=>CancelPendingDrag();
    void PendingDragLost(object sender,MouseEventArgs e)=>CancelPendingDrag();
    void CancelPendingDrag()
    {
        if(dragSource is not {} source)return;
        dragSource=null;
        source.MouseMove-=PendingDragMove;source.MouseLeftButtonUp-=PendingDragUp;source.LostMouseCapture-=PendingDragLost;
        if(source.IsMouseCaptured)source.ReleaseMouseCapture();
    }
}
