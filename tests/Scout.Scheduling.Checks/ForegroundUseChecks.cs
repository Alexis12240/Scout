using System.Diagnostics;
using Scout.Core;

// Background work steps aside while somebody uses the window, and only then.
static class ForegroundUseChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        TimeSpan now = TimeSpan.Zero, longAgo = TimeSpan.FromMinutes(1);
        check(ForegroundUse.Decide(true, now, longAgo), "with the window in sight, a key or the mouse counts as using it");
        check(ForegroundUse.Decide(true, longAgo, now), "a movement of the window counts as using it");
        check(!ForegroundUse.Decide(true, longAgo, longAgo), "an open window that nobody touches stops nothing");
        check(!ForegroundUse.Decide(false, now, now), "with the window hidden the work goes on while the person types elsewhere");

        ForegroundUse.Visible = true;
        check(!ForegroundUse.Active || OperatingSystem.IsWindows(), "it can be asked before anything has moved");
        ForegroundUse.NoteMovement();
        check(ForegroundUse.Active, "a movement just now is seen from any thread");
        ForegroundUse.Visible = false;
        check(!ForegroundUse.Active, "hiding the window ends the use at once");

        ForegroundUse.Visible = true;
        ForegroundUse.NoteMovement();
        var ready = ForegroundUse.RestAsync(default);
        await Task.Delay(300);
        check(!ready.IsCompleted, "what is only got ready in case waits for the window to be at rest");
        ForegroundUse.Visible = false;
        check(!await ready.WaitAsync(TimeSpan.FromSeconds(5)), "and with the window hidden meanwhile it is not got ready");

        // Nobody touches anything and the window is not even there, but somebody is speaking.
        ForegroundUse.NoteVoice();
        check(!ForegroundUse.Active, "speaking is not touching the window: what is got ready for the voice does not wait for it");
        var spoken = Stopwatch.StartNew();
        var background = ForegroundUse.WaitAsync(default);
        await Task.Delay(300);
        ForegroundUse.NoteVoice();
        check(!background.IsCompleted, "the index waits while somebody speaks to Scout");
        await background.WaitAsync(TimeSpan.FromSeconds(10));
        check(spoken.ElapsedMilliseconds >= 2700, "and goes on a moment after the last word");

        bool active = true;
        var waiting = ForegroundUse.WaitAsync(() => Volatile.Read(ref active), TimeSpan.FromSeconds(30), default);
        await Task.Delay(300);
        check(!waiting.IsCompleted, "the work waits while the window is in use");
        Volatile.Write(ref active, false);
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));

        var watch = Stopwatch.StartNew();
        await ForegroundUse.WaitAsync(() => true, TimeSpan.FromMilliseconds(400), default);
        check(watch.ElapsedMilliseconds is >= 350 and < 5000, "a long use never stops the work for good");

        using var cancelled = new CancellationTokenSource();
        var left = ForegroundUse.WaitAsync(() => true, TimeSpan.FromSeconds(30), cancelled.Token);
        cancelled.Cancel();
        bool stopped = false;
        try { await left; } catch (OperationCanceledException) { stopped = true; }
        check(stopped, "a cancelled wait ends at once");
    }
}
