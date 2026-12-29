namespace Scout.Core;

/// <summary>Read-only, single-flight metadata checking. Host owns the timer and UI;
/// no download, installer invocation, profile mutation or model admission occurs here.</summary>
public sealed class ScoutUpdateChecker : IAsyncDisposable
{
    readonly object gate=new();
    readonly ScoutUpdateTarget[] targets;
    readonly ScoutUpdateVersion installed;
    readonly TimeProvider clock;
    readonly CancellationTokenSource lifetime=new();
    readonly TimeSpan checkInterval,retryInterval,timeout;
    Task<ScoutUpdateSnapshot>? active;
    ScoutUpdateSnapshot snapshot;
    string? lastNotifiedOffer;
    bool closed;
    public ScoutUpdateChecker(string installedVersion,ScoutUpdateChannel channel,ScoutUpdateSource? source,IScoutUpdateFeed? feed,
        TimeProvider? clock=null,TimeSpan? checkInterval=null,TimeSpan? retryInterval=null,TimeSpan? timeout=null)
        : this(installedVersion, BuildSingleTarget(channel, source, feed), clock, checkInterval, retryInterval, timeout)
    { }

    public ScoutUpdateChecker(string installedVersion,IReadOnlyList<ScoutUpdateTarget> targets,
        TimeProvider? clock=null,TimeSpan? checkInterval=null,TimeSpan? retryInterval=null,TimeSpan? timeout=null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        installed=ScoutUpdateVersion.Parse(installedVersion);
        this.targets=targets.Where(static t=>t is not null&&t.Source is not null&&t.Feed is not null).ToArray();
        foreach(var target in this.targets)
        {
            if(!Enum.IsDefined(target.Channel))throw new ArgumentOutOfRangeException(nameof(targets));
        }
        this.clock=clock??TimeProvider.System;this.checkInterval=checkInterval??TimeSpan.FromDays(1);
        this.retryInterval=retryInterval??TimeSpan.FromMinutes(30);this.timeout=timeout??TimeSpan.FromSeconds(10);
        if(this.checkInterval<TimeSpan.FromMinutes(1)||this.retryInterval<TimeSpan.FromSeconds(1)||this.timeout<=TimeSpan.Zero||this.timeout>TimeSpan.FromMinutes(1))throw new ArgumentOutOfRangeException(nameof(checkInterval));
        snapshot=new(this.targets.Length==0?ScoutUpdateState.SourceNotConfigured:ScoutUpdateState.Idle,null,null,null);
    }

    static IReadOnlyList<ScoutUpdateTarget> BuildSingleTarget(ScoutUpdateChannel channel,ScoutUpdateSource? source,IScoutUpdateFeed? feed)
    {
        if(!Enum.IsDefined(channel))throw new ArgumentOutOfRangeException(nameof(channel));
        return source is null||feed is null?[]:[new(channel,source,feed)];
    }

    public ScoutUpdateSnapshot Snapshot{get{lock(gate)return snapshot;}}
    public Task<ScoutUpdateSnapshot> CheckAsync(bool manual,ScoutUpdateCheckMode mode,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();if(!Enum.IsDefined(mode))throw new ArgumentOutOfRangeException(nameof(mode));
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(closed,this);
            if(targets.Length==0)return Task.FromResult(snapshot);
            if(active is not null)return active.WaitAsync(token);
            if(!manual&&(mode==ScoutUpdateCheckMode.Manual||snapshot.NextAutomaticCheckAt is {} due&&due>clock.GetUtcNow()))return Task.FromResult(snapshot);
            snapshot=snapshot with{State=ScoutUpdateState.Checking,FailureClass=null};
            // Task.Run also isolates an adapter's synchronous prefix from WPF.
            active=Task.Run(CheckCoreAsync);
            return active.WaitAsync(token);
        }
    }
    async Task<ScoutUpdateSnapshot> CheckCoreAsync()
    {
        ScoutUpdateSnapshot result;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(timeout);
        try
        {
            var checks=await Task.WhenAll(targets.Select(async target=>
            {
                try
                {
                    var release=await target.Feed.LatestAsync(target.Channel,stop.Token).ConfigureAwait(false);
                    stop.Token.ThrowIfCancellationRequested();
                    var checkedAt=clock.GetUtcNow();
                    if(release is not null)
                    {
                        release=release.Validated(target.Source);
                        if(release.PublishedAt>checkedAt.AddDays(1))throw new InvalidDataException("Update publication is in the future.");
                        var version=ScoutUpdateVersion.Parse(release.Version);
                        if(version.CompareTo(installed)<=0||target.Channel==ScoutUpdateChannel.Stable&&version.IsPrerelease)release=null;
                        else if(installed.CompareTo(ScoutUpdateVersion.Parse(release.MinimumInstalledVersion))<0)throw new InvalidDataException("Installed release is below the supported update floor.");
                    }
                    return (Target:target,Release:release,Version:release is null?null:ScoutUpdateVersion.Parse(release.Version),Error:(Exception?)null);
                }
                catch(OperationCanceledException)when(lifetime.IsCancellationRequested){throw;}
                catch(Exception error){return (Target:target,Release:(ScoutUpdateRelease?)null,Version:(ScoutUpdateVersion?)null,Error:(Exception?)error);}
            })).ConfigureAwait(false);
            var now=clock.GetUtcNow();
            var best=checks.Where(static c=>c.Release is not null&&c.Version is not null)
                .OrderByDescending(static c=>c.Version)
                .ThenBy(static c=>c.Target.Channel==ScoutUpdateChannel.Stable?0:1)
                .FirstOrDefault();
            var failure=checks.Select(static c=>c.Error).FirstOrDefault(static e=>e is not null);
            if(best.Release is not null)
            {
                result=new(ScoutUpdateState.Available,now,now+checkInterval,best.Release,Source:best.Target.Source);
            }
            else if(failure is not null)
            {
                result=new(ScoutUpdateState.Failed,now,now+retryInterval,null,failure is OperationCanceledException?"Timeout":failure.GetType().Name);
            }
            else
            {
                result=new(ScoutUpdateState.UpToDate,now,now+checkInterval,null);
            }
        }
        catch(OperationCanceledException)when(lifetime.IsCancellationRequested)
        {result=new(ScoutUpdateState.Idle,snapshot.LastCheckedAt,snapshot.NextAutomaticCheckAt,null);}
        catch(Exception error)
        {var now=clock.GetUtcNow();result=new(ScoutUpdateState.Failed,now,now+retryInterval,null,error is OperationCanceledException?"Timeout":error.GetType().Name);}
        lock(gate){snapshot=result;active=null;return snapshot;}
    }
    /// <summary>Host may persist the returned OfferId to avoid repeating a dismissed notice across launches.</summary>
    public ScoutUpdateRelease? TakeNotification()
    {
        lock(gate)
        {
            if(snapshot.State!=ScoutUpdateState.Available||snapshot.Release is not {} release||release.OfferId==lastNotifiedOffer)return null;
            lastNotifiedOffer=release.OfferId;return release;
        }
    }
    public async ValueTask DisposeAsync()
    {
        Task<ScoutUpdateSnapshot>? pending;
        lock(gate){if(closed)return;closed=true;pending=active;}
        lifetime.Cancel();if(pending is not null)await pending.ConfigureAwait(false);lifetime.Dispose();
    }
}
