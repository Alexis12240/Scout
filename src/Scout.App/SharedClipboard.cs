using System;
using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
namespace Scout;

/// <summary>The clipboard belongs to every program at once: reading it waits for whoever copied last to hand it over, and
/// writing it waits for whoever has it open. Every use fails as busy after a while instead of holding the window.</summary>
internal static class SharedClipboard
{
    static readonly TimeSpan ReadPatience=TimeSpan.FromSeconds(1),WritePatience=TimeSpan.FromSeconds(4);
    // One at a time and in order, so the last thing the user copied is what stays.
    static readonly SemaphoreSlim turn=new(1,1);

    /// <summary>Numbers of the clipboard around a change of Scout.</summary>
    internal readonly record struct Written(uint Before,uint After);

    internal static Task<Written> SetText(string text)=>Write(()=>Clipboard.SetText(text));
    internal static Task<Written> SetFile(string path)=>Write(()=>Clipboard.SetFileDropList(new StringCollection{path}));
    /// <param name="image">Frozen, because another thread reads it.</param>
    internal static Task<Written> SetImage(BitmapSource image)=>Write(()=>Clipboard.SetImage(image));
    internal static Task<Written> Clear()=>Write(Clipboard.Clear);

    /// <summary>The text, only when there is nothing else that would be lost with it. Null when it is not text or it does not arrive in time.</summary>
    internal static async Task<string?> OnlyText()
    {
        try
        {
            return await Use(_=>Clipboard.ContainsText()&&!Clipboard.ContainsFileDropList()&&!Clipboard.ContainsImage()?Clipboard.GetText():null,ReadPatience);
        }
        catch(ExternalException){return null;}
    }

    static Task<Written> Write(Action change)=>Use(late=>
    {
        // Said to be busy already: writing now would replace something newer.
        if(late.IsCancellationRequested)throw Busy();
        uint before=ClipboardWatch.Moment;
        change();
        return new Written(before,ClipboardWatch.Moment);
    },WritePatience);

    static async Task<T> Use<T>(Func<CancellationToken,T> use,TimeSpan patience)
    {
        using var late=new CancellationTokenSource();
        var token=late.Token;
        await turn.WaitAsync();
        try
        {
            var work=OffWindow.Run(()=>use(token));
            try{return await work.WaitAsync(patience);}
            catch(TimeoutException)
            {
                late.Cancel();
                _=work.ContinueWith(static ended=>_=ended.Exception,CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted,TaskScheduler.Default);
                throw Busy();
            }
        }
        finally{turn.Release();}
    }

    static ExternalException Busy()=>new("The clipboard is busy.",unchecked((int)0x800401D0));
}
