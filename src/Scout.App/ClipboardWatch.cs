using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Interop;
using System.Windows.Threading;
namespace Scout;

/// <summary>Hears what other programs copy. It has a thread of its own, because a program that is slow to hand over its text
/// would hold back the launcher.</summary>
internal sealed class ClipboardWatch : IDisposable
{
    const int Changed=0x031D,UnicodeText=13,Tries=5,RetryMilliseconds=20;
    const uint MostBytes=1<<20;
    /// <summary>Many programs copy in two steps, and between them they only lend the text. Reading then would keep the
    /// clipboard open while they wait for it, and their copy would fail.</summary>
    static readonly TimeSpan Settled=TimeSpan.FromMilliseconds(200);
    static readonly IntPtr MessageOnly=new(-3);
    // Password managers mark what they copy with these, so nobody keeps it.
    static readonly uint Excluded=RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"),
        Ignored=RegisterClipboardFormat("Clipboard Viewer Ignore"),
        InHistory=RegisterClipboardFormat("CanIncludeInClipboardHistory");

    readonly Action<string,uint> heard;
    readonly object gate=new();
    Dispatcher? dispatcher;
    HwndSource? window;
    DispatcherTimer? settling;
    bool stopped;

    /// <param name="heard">Called on the thread of the watch with the text and the number of the change.</param>
    internal ClipboardWatch(Action<string,uint> heard)
    {
        this.heard=heard;
        var thread=new Thread(Run){IsBackground=true,Name="Scout clipboard"};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>Goes up with every change of the clipboard, whoever makes it.</summary>
    internal static uint Moment=>GetClipboardSequenceNumber();

    void Run()
    {
        lock(gate)
        {
            if(stopped)return;
            dispatcher=Dispatcher.CurrentDispatcher;dispatcher.KeepScoutOpen("clipboard-watch");
            window=new(new HwndSourceParameters("Scout clipboard"){ParentWindow=MessageOnly,WindowStyle=0,Width=0,Height=0});
            settling=new(DispatcherPriority.Normal){Interval=Settled};
            settling.Tick+=(_,_)=>{settling.Stop();Hear();};
            window.AddHook(Hook);
            AddClipboardFormatListener(window.Handle);
        }
        Dispatcher.Run();
    }

    public void Dispose()
    {
        lock(gate)
        {
            if(stopped)return;
            stopped=true;
            dispatcher?.BeginInvoke(()=>
            {
                settling!.Stop();
                RemoveClipboardFormatListener(window!.Handle);
                window.Dispose();
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
            });
        }
    }

    IntPtr Hook(IntPtr handle,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if(message!=Changed)return IntPtr.Zero;
        handled=true;
        settling!.Stop();settling.Start();
        return IntPtr.Zero;
    }

    void Hear(){if(Read(window!.Handle) is var (text,moment)&&text is not null)heard(text,moment);}

    static (string? Text,uint Moment) Read(IntPtr handle)
    {
        if(!Wanted())return default;
        for(int tried=1;!OpenClipboard(handle);tried++)
        {
            if(tried==Tries)return default;
            Thread.Sleep(RetryMilliseconds);
        }
        try{return Wanted()&&!KeptOut()?(Text(),Moment):default;}
        finally{CloseClipboard();}
    }

    static bool Wanted()=>IsClipboardFormatAvailable(UnicodeText)&&!IsClipboardFormatAvailable(Excluded)&&!IsClipboardFormatAvailable(Ignored);

    /// <summary>A mark that cannot be read counts as a no.</summary>
    static bool KeptOut()
    {
        if(!IsClipboardFormatAvailable(InHistory))return false;
        var mark=GetClipboardData(InHistory);
        if(mark==IntPtr.Zero||GlobalSize(mark)<sizeof(int))return true;
        var data=GlobalLock(mark);
        if(data==IntPtr.Zero)return true;
        try{return Marshal.ReadInt32(data)==0;}
        finally{GlobalUnlock(mark);}
    }

    static string? Text()
    {
        var block=GetClipboardData(UnicodeText);
        if(block==IntPtr.Zero)return null;
        ulong size=GlobalSize(block);
        if(size is 0 or >MostBytes)return null;
        var data=GlobalLock(block);
        if(data==IntPtr.Zero)return null;
        try
        {
            string text=Marshal.PtrToStringUni(data,(int)(size/sizeof(char)));
            int end=text.IndexOf('\0');
            return end<0?text:text[..end];
        }
        finally{GlobalUnlock(block);}
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern bool AddClipboardFormatListener(IntPtr window);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern bool RemoveClipboardFormatListener(IntPtr window);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern uint GetClipboardSequenceNumber();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern uint RegisterClipboardFormat(string name);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern bool IsClipboardFormatAvailable(uint format);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern bool OpenClipboard(IntPtr owner);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern bool CloseClipboard();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern IntPtr GetClipboardData(uint format);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("kernel32.dll")]static extern nuint GlobalSize(IntPtr block);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("kernel32.dll")]static extern IntPtr GlobalLock(IntPtr block);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("kernel32.dll")]static extern bool GlobalUnlock(IntPtr block);
}
