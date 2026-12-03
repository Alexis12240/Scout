using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Scout;

/// <summary>
/// Owns the priority between interactive searches and background refreshes of
/// the visible results: how many foreground searches are running, when the user
/// last typed, and the coalesced "refresh pending/running" pair that lets
/// catalogue, journal and maintenance notifications request one refresh without
/// stacking them or interrupting typing.
/// UI thread only: it has no locks, and <see cref="RefreshAsync"/> resumes on the
/// caller's synchronization context like the window code it replaces.
/// </summary>
internal sealed class ResultRefreshScheduler
{
    static readonly TimeSpan RecentInput=TimeSpan.FromMilliseconds(600);
    int foregroundSearches;
    long lastInput;
    bool pending,running;

    internal int ForegroundSearches=>Volatile.Read(ref foregroundSearches);
    internal bool Pending=>pending;
    internal bool Running=>running;

    /// <summary>Records a keystroke or filter change at a <see cref="Stopwatch"/> timestamp.</summary>
    internal void NoteInput(long timestamp)
    {
        Volatile.Write(ref lastInput,timestamp);
    }

    /// <summary>Whether the user is searching now: a foreground search, a pending debounce or recent input.</summary>
    internal bool RecentlyActive(bool searchScheduled)
    {
        long input=Volatile.Read(ref lastInput);
        return ForegroundSearches>0||searchScheduled||input>0&&Stopwatch.GetElapsedTime(input)<RecentInput;
    }

    internal void BeginForeground()
    {
        Interlocked.Increment(ref foregroundSearches);
    }

    /// <summary>Ends a foreground search; true when it was the last one and a background refresh waited for it.</summary>
    internal bool EndForeground()
    {
        return Interlocked.Decrement(ref foregroundSearches)==0&&pending;
    }

    /// <summary>
    /// Requests a background refresh. When the view cannot show refreshed results
    /// (<paramref name="eligible"/> false) the request is dropped. Otherwise it is
    /// recorded and, unless a refresh is already running or
    /// <paramref name="canRefresh"/> says the user is busy, refreshes until no
    /// request is left. Each round first tries the incremental refresh of the
    /// current documents and falls back to a full background search.
    /// Cancellation ends quietly; other failures go to <paramref name="failed"/>.
    /// </summary>
    internal async Task RefreshAsync(bool eligible,Func<bool> canRefresh,Func<Func<Task<bool>>?> incremental,Func<Task> full,Action<Exception> failed)
    {
        if(!eligible)
        {
            pending=false;
            return;
        }
        pending=true;
        if(running||!canRefresh())
        {
            return;
        }
        running=true;
        try
        {
            while(pending&&canRefresh())
            {
                pending=false;
                if(incremental() is not {} refresh||!await refresh())
                {
                    await full();
                }
            }
        }
        catch(OperationCanceledException)
        {
        }
        catch(Exception error)
        {
            failed(error);
        }
        finally
        {
            running=false;
        }
    }
}
