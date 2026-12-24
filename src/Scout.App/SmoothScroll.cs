using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace Scout;
internal sealed class SmoothScroll : IDisposable
{
    readonly ScrollViewer viewer;
    double target,position;TimeSpan last;bool running;
    internal bool Enabled {get;set;}=true;
    internal SmoothScroll(ScrollViewer viewer){this.viewer=viewer;viewer.PreviewMouseWheel+=Wheel;viewer.PreviewMouseDown+=Pointer;viewer.PreviewKeyDown+=Key;}
    void Wheel(object sender,MouseWheelEventArgs e)
    {
        if(!Enabled || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)return;
        e.Handled=true;
        if(!running){position=target=viewer.VerticalOffset;last=TimeSpan.Zero;CompositionTarget.Rendering+=Frame;running=true;}
        if((target-position)*e.Delta>0)target=position;
        target=Math.Clamp(target-e.Delta/120.0*82,0,viewer.ScrollableHeight);
    }
    void Pointer(object sender,MouseButtonEventArgs e)=>Stop();
    void Key(object sender,KeyEventArgs e){if(e.Key is System.Windows.Input.Key.PageUp or System.Windows.Input.Key.PageDown or System.Windows.Input.Key.Home or System.Windows.Input.Key.End or System.Windows.Input.Key.Up or System.Windows.Input.Key.Down)Stop();}
    void Frame(object? sender,EventArgs e)
    {
        if(e is not RenderingEventArgs frame)return;
        var dt=last==TimeSpan.Zero ? 1.0/60 : Math.Clamp((frame.RenderingTime-last).TotalSeconds,0,0.05);last=frame.RenderingTime;
        target=Math.Clamp(target,0,viewer.ScrollableHeight);
        if(dt==0)return;
        var difference=target-position;
        if(Math.Abs(difference)<.4){viewer.ScrollToVerticalOffset(target);Stop();return;}
        position+=difference*(1-Math.Exp(-21*dt));
        viewer.ScrollToVerticalOffset(position);
    }
    internal void Stop(){if(running)CompositionTarget.Rendering-=Frame;running=false;}
    public void Dispose(){Stop();viewer.PreviewMouseWheel-=Wheel;viewer.PreviewMouseDown-=Pointer;viewer.PreviewKeyDown-=Key;}
    internal static T? Find<T>(DependencyObject parent) where T:DependencyObject
    {for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){var child=VisualTreeHelper.GetChild(parent,i);if(child is T value)return value;var nested=Find<T>(child);if(nested is not null)return nested;}return null;}
}
