using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

/// <summary>What Settings has to ask Windows before it can be drawn. Windows can take tenths of a second to answer, more with
/// a wireless microphone, so it is asked away from the window and ahead of time; the page is drawn with the last answer.</summary>
internal static class WindowsFacts
{
    internal sealed record Known(IReadOnlyList<CaptureDeviceInfo> Microphones, string[] OcrLanguages, WindowsSearchStatus Search);

    static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1);
    static readonly object gate = new();
    static volatile Known? known;
    static Task<Known>? reading;
    static long readAt;

    /// <summary>How each thing is asked for. Another one only in the tests.</summary>
    internal static Func<Known> Ask = () => new(AudioCaptureService.EnumerateMicrophones(), Languages(), new WindowsSearchAdvisor().Inspect());

    /// <summary>The last answer. Only somebody who comes before the first one waits.</summary>
    internal static Known Last => known ?? Read().GetAwaiter().GetResult();

    /// <summary>Asks again, or joins who is already asking.</summary>
    internal static Task<Known> Read()
    {
        lock (gate)
        {
            return reading ??= Task.Run(() =>
            {
                try
                {
                    var answer = Ask();
                    known = answer;
                    Volatile.Write(ref readAt, Environment.TickCount64);
                    return answer;
                }
                finally
                {
                    lock (gate)
                    {
                        reading = null;
                    }
                }
            });
        }
    }

    /// <summary>Has the answer ready for when Settings is opened.</summary>
    internal static void Prepare()
    {
        if (known is null || Environment.TickCount64 - Volatile.Read(ref readAt) > Fresh.TotalMilliseconds)
        {
            Read().Observe("windows-facts");
        }
    }

    static string[] Languages()
    {
        try { return MediaContentReader.InstalledOcrLanguages; }
        catch { return []; }
    }
}
