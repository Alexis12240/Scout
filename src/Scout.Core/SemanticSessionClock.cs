namespace Scout.Core;

public enum SemanticSessionMode { Active,Paused,Suspended,Waiting,Ended }
public sealed record SemanticSessionSnapshot(string Id,long StartedMs,long LastWallMs,string State,
    double CalendarMs,double ActiveMs,double PausedMs,double SuspendedMs,double QueueMs,double UnobservedMs,int ClockAnomalies,
    long PeakBodyBytes=0,long PeakBatchBytes=0,long PeakVectorBytes=0,int SchemaVersion=1);

/// <summary>Exclusive session intervals. Stages may overlap and are deliberately not added here.</summary>
public sealed class SemanticSessionClock
{
    readonly object gate=new();
    readonly TimeProvider time;
    readonly Action<SemanticSessionSnapshot> save;
    SemanticSessionSnapshot snapshot;
    SemanticSessionMode mode;
    long timestamp;
    public SemanticSessionClock(Action<SemanticSessionSnapshot> save,TimeProvider? time=null)
    {
        this.save=save;this.time=time??TimeProvider.System;
        var wall=this.time.GetUtcNow().ToUnixTimeMilliseconds();timestamp=this.time.GetTimestamp();
        snapshot=new(Guid.NewGuid().ToString("N"),wall,wall,"Active",0,0,0,0,0,0,0);
        save(snapshot);
    }
    void Advance()
    {
        if(mode==SemanticSessionMode.Ended)return;
        var now=time.GetUtcNow().ToUnixTimeMilliseconds();var stamp=time.GetTimestamp();
        double monotonic=Math.Max(0,time.GetElapsedTime(timestamp,stamp).TotalMilliseconds);
        double wall=Math.Max(0,now-snapshot.LastWallMs);
        bool anomaly=now<snapshot.LastWallMs||(mode!=SemanticSessionMode.Suspended&&Math.Abs(wall-monotonic)>2000);
        double elapsed=mode==SemanticSessionMode.Suspended?wall:monotonic;
        // Missing power notifications / long gaps are unknown, never invented awake work.
        bool unknown=mode!=SemanticSessionMode.Suspended&&elapsed>30000;
        snapshot=snapshot with{LastWallMs=now,CalendarMs=Math.Max(snapshot.CalendarMs,Math.Max(0,now-snapshot.StartedMs)),
            ActiveMs=snapshot.ActiveMs+(!unknown&&mode==SemanticSessionMode.Active?elapsed:0),
            PausedMs=snapshot.PausedMs+(!unknown&&mode==SemanticSessionMode.Paused?elapsed:0),
            SuspendedMs=snapshot.SuspendedMs+(mode==SemanticSessionMode.Suspended?elapsed:0),
            QueueMs=snapshot.QueueMs+(!unknown&&mode==SemanticSessionMode.Waiting?elapsed:0),
            UnobservedMs=snapshot.UnobservedMs+(unknown?elapsed:0),ClockAnomalies=snapshot.ClockAnomalies+(anomaly?1:0)};
        timestamp=stamp;
    }
    public void Transition(SemanticSessionMode next)
    {lock(gate){if(mode==SemanticSessionMode.Ended||mode==next)return;Advance();mode=next;snapshot=snapshot with{State=next.ToString()};save(snapshot);}}
    public void ObserveBytes(long body=0,long batch=0,long vectors=0)
    {lock(gate){snapshot=snapshot with{PeakBodyBytes=Math.Max(snapshot.PeakBodyBytes,body),PeakBatchBytes=Math.Max(snapshot.PeakBatchBytes,batch),PeakVectorBytes=Math.Max(snapshot.PeakVectorBytes,vectors)};}}
    public SemanticSessionSnapshot Flush()
    {lock(gate){Advance();save(snapshot);return snapshot;}}
    public SemanticSessionSnapshot Snapshot {get{lock(gate)return snapshot;}}
    public static SemanticSessionSnapshot Interrupted(SemanticSessionSnapshot saved,long now)
    {
        var gap=Math.Max(0,now-saved.LastWallMs);
        return saved with{State="Interrupted",LastWallMs=now,CalendarMs=Math.Max(saved.CalendarMs,Math.Max(0,now-saved.StartedMs)),
            UnobservedMs=saved.UnobservedMs+gap,ClockAnomalies=saved.ClockAnomalies+(now<saved.LastWallMs?1:0)};
    }
}
