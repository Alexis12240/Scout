using System.Runtime.InteropServices;

namespace Scout.Core;

/// <summary>
/// Whether somebody is using Scout right now: its window is in sight and the keyboard, the mouse or one of its own
/// movements was active a moment ago. Background work that shares the processor or the graphics card with the window
/// waits meanwhile. Safe from any thread.
/// </summary>
public static class ForegroundUse
{
    /// <summary>How long it still counts as in use after the last key, movement or frame.</summary>
    public static readonly TimeSpan Linger = TimeSpan.FromSeconds(2.5);

    /// <summary>The longest that one unit of work waits, so a long session does not leave the index without progress.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(20);

    /// <summary>On battery the graphics card gives much less, and what is not urgent can wait for the wall.</summary>
    public static readonly TimeSpan LongestWaitOnBattery = TimeSpan.FromMinutes(3);

    static readonly TimeSpan Look = TimeSpan.FromMilliseconds(100);

    static volatile bool visible;
    static long hiddenAt = Environment.TickCount64;
    static long heardAt = -(long)TimeSpan.FromDays(1).TotalMilliseconds;
    static long movedAt = -(long)TimeSpan.FromDays(1).TotalMilliseconds; // Long before the machine was turned on.

    /// <summary>The window is on screen. Hidden, nothing it does can be interrupted.</summary>
    public static bool Visible
    {
        get => visible;
        set { visible = value; if (!value) Volatile.Write(ref hiddenAt, Environment.TickCount64); }
    }

    /// <summary>When it was last hidden, in the milliseconds of <see cref="Environment.TickCount64"/>.</summary>
    public static long HiddenAt => Volatile.Read(ref hiddenAt);

    /// <summary>Scout itself is moving something, also when nobody touches anything.</summary>
    public static void NoteMovement() => Volatile.Write(ref movedAt, Environment.TickCount64);

    /// <summary>Somebody is talking to Scout. They touch nothing, and the window may not even be in sight.</summary>
    public static void NoteVoice() => Volatile.Write(ref heardAt, Environment.TickCount64);

    /// <summary>Background work steps aside for the voice too: recognizing it shares the processor and the disk with the index.</summary>
    internal static bool Attending => Active || TimeSpan.FromMilliseconds(Environment.TickCount64 - Volatile.Read(ref heardAt)) < Linger;

    public static bool Active => Decide(visible, SinceInput, TimeSpan.FromMilliseconds(Environment.TickCount64 - Volatile.Read(ref movedAt)));

    /// <summary>The rule, apart from the machine it runs on.</summary>
    public static bool Decide(bool visible, TimeSpan sinceInput, TimeSpan sinceMovement)
        => visible && (sinceInput < Linger || sinceMovement < Linger);

    /// <summary>Time since the last key or mouse event in Windows.</summary>
    public static TimeSpan SinceInput
    {
        get
        {
            if (!OperatingSystem.IsWindows())
                return TimeSpan.MaxValue;
            var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
            return GetLastInputInfo(ref input)
                ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - input.Tick))
                : TimeSpan.MaxValue;
        }
    }

    /// <summary>Waits until Scout is left alone, or for the longest time that the power allows.</summary>
    public static Task WaitAsync(CancellationToken token) => !Attending ? WaitAsync(static () => false, default, token)
        : WaitAsync(static () => Attending, ResourceGovernor.OnBattery ? LongestWaitOnBattery : LongestWait, token);

    internal static async Task WaitAsync(Func<bool> active, TimeSpan longest, CancellationToken token)
    {
        long started = Environment.TickCount64;
        while (active() && Environment.TickCount64 - started < longest.TotalMilliseconds)
            await Task.Delay(Look, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }

    /// <summary>For what is only got ready in case it is needed: waits until the window is at rest, however long that takes.
    /// False when it was hidden first, and then there is nothing to get ready for.</summary>
    public static async Task<bool> RestAsync(CancellationToken token)
    {
        while (Active)
            await Task.Delay(Look, token).ConfigureAwait(false);
        return visible;
    }

    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size, Tick; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);
}
