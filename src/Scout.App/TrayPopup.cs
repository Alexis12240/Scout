using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Media;
namespace Scout;
// DWM supplies the material under one client-drawn surface. Native captions
// must never paint over the first row of that surface.
internal class MaterialWindow : Window
{
    internal Border Surface { get; }=new Border{BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(8)};
    bool requested;
    bool configured,refreshQueued,materialEnabled;
    int tint=70;
    internal MaterialWindow()
    {
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;ShowInTaskbar=false;
        Background=Brushes.Transparent;Content=Surface;
        Surface.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        Surface.SizeChanged+=(_,e)=>{if(configured&&e.HeightChanged)PaintSurface();};
    }
    internal void SetMaterial(bool useGlass,int glassTint)
    {
        requested=useGlass;tint=glassTint;configured=true;
        materialEnabled=WindowMaterial.Apply(this,requested,tint,out _);
        Background=Brushes.Transparent;
        PaintSurface();
    }
    void PaintSurface()=>Surface.Background=WindowMaterial.Tint(materialEnabled,tint,Surface.ActualHeight);
    void RefreshMaterial()
    {
        if(!configured||refreshQueued)return;
        refreshQueued=true;
        Dispatcher.BeginInvoke(new Action(()=>{refreshQueued=false;if(IsVisible)SetMaterial(requested,tint);}),System.Windows.Threading.DispatcherPriority.Render);
    }
    protected override void OnActivated(EventArgs e){base.OnActivated(e);RefreshMaterial();}
    [DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll",EntryPoint="DefWindowProcW")]static extern IntPtr DefWindowProc(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var source=HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        source.CompositionTarget.BackgroundColor=Colors.Transparent;
        source.AddHook((IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)=>
        {
            // Full client area: do not leave a native opaque caption above acrylic.
            if(message==0x83){handled=true;return IntPtr.Zero;}
            if(message==0x86){handled=true;return DefWindowProc(hwnd,message,requested?new IntPtr(1):wParam,new IntPtr(-1));}
            if(message==0x1A||message==0x31A||message==0x320)RefreshMaterial();
            return IntPtr.Zero;
        });
        SetWindowPos(source.Handle,IntPtr.Zero,0,0,0,0,0x0037);
    }
}
internal sealed class TrayPopup : MaterialWindow
{
    bool closing;
    internal void Dismiss(){if(!closing)Close();}
    protected override void OnClosing(CancelEventArgs e)
    {
        closing=true;
        base.OnClosing(e);
        if(e.Cancel)closing=false;
    }
}
