namespace Scout.Core;

/// <summary>Read-only, single-flight metadata checking. Host owns the timer and UI;
/// no download, installer invocation, profile mutation or model admission occurs here.</summary>
public sealed class ScoutUpdateChecker : IAsyncDisposable
{
    readonly object gate=new();
    readonly IScoutUpdateFeed? feed;
    readonly ScoutUpdateSource? source;
    readonly ScoutUpdateVersion installed;
    readonly ScoutUpdateChannel channel;
    readonly TimeProvider clock;
    readonly CancellationTokenSource lifetime=new();
    readonly TimeSpan checkInterval,retryInterval,timeout;
    Task<ScoutUpdateSnapshot>? active;
    ScoutUpdateSnapshot snapshot;
    string? lastNotifiedOffer;
    bool closed;
    public ScoutUpdateChecker(string installedVersion,ScoutUpdateChannel channel,ScoutUpdateSource? source,IScoutUpdateFeed? feed,
        TimeProvider? clock=null,TimeSpan? checkInterval=null,TimeSpan? retryInterval=null,TimeSpan? timeout=null)
    {
        installed=ScoutUpdateVersion.Parse(installedVersion);this.channel=channel;this.source=source;this.feed=feed;
        this.clock=clock??TimeProvider.System;this.checkInterval=checkInterval??TimeSpan.FromDays(1);
        this.retryInterval=retryInterval??TimeSpan.FromMinutes(30);this.timeout=timeout??TimeSpan.FromSeconds(10);
        if(!Enum.IsDefined(channel)||this.checkInterval<TimeSpan.FromMinutes(1)||this.retryInterval<TimeSpan.FromSeconds(1)||this.timeout<=TimeSpan.Zero||this.timeout>TimeSpan.FromMinutes(1))throw new ArgumentOutOfRangeException(nameof(checkInterval));
        snapshot=new(source is null||feed is null?ScoutUpdateState.SourceNotConfigured:ScoutUpdateState.Idle,null,null,null);
    }
    public ScoutUpdateSnapshot Snapshot{get{lock(gate)return snapshot;}}
    public Task<ScoutUpdateSnapshot> CheckAsync(bool manual,ScoutUpdateCheckMode mode,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();if(!Enum.IsDefined(mode))throw new ArgumentOutOfRangeException(nameof(mode));
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(closed,this);
            if(source is null||feed is null)return Task.FromResult(snapshot);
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
            var release=await feed!.LatestAsync(channel,stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();var now=clock.GetUtcNow();
            if(release is not null)
            {
                release=release.Validated(source!);
                if(release.PublishedAt>now.AddDays(1))throw new InvalidDataException("Update publication is in the future.");
                var version=ScoutUpdateVersion.Parse(release.Version);
                if(version.CompareTo(installed)<=0||channel==ScoutUpdateChannel.Stable&&version.IsPrerelease)release=null;
                else if(installed.CompareTo(ScoutUpdateVersion.Parse(release.MinimumInstalledVersion))<0)throw new InvalidDataException("Installed release is below the supported update floor.");
            }
            result=new(release is null?ScoutUpdateState.UpToDate:ScoutUpdateState.Available,now,now+checkInterval,release);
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
