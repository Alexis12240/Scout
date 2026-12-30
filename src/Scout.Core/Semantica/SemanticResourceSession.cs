using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
namespace Scout.Core;

public sealed class SemanticResourceSession : IAsyncDisposable
{
    readonly SemanticSessionClock clock;
    readonly Timer timer;
    readonly object timerGate = new();
    readonly Channel<SemanticSessionSnapshot> snapshots=Channel.CreateBounded<SemanticSessionSnapshot>(new BoundedChannelOptions(1){SingleReader=true,SingleWriter=false,FullMode=BoundedChannelFullMode.DropOldest,AllowSynchronousContinuations=false});
    readonly Task writer;
    Exception? persistenceFailure;
    string? error;
    int flushing;
    bool disposed;
    SemanticSessionMode currentMode = SemanticSessionMode.Active;
    public SemanticResourceBudget Budget {get;}
    public SemanticResourceSession(SemanticJobStore jobs)
        : this(save => jobs.StartSession(save: save), jobs.SaveSession)
    {
    }

    public SemanticResourceSession(DurableWorkGraph graph)
        : this(save => graph.StartSession(save: save), graph.SaveSession)
    {
    }

    SemanticResourceSession(Func<Action<SemanticSessionSnapshot>, SemanticSessionClock> startSession, Action<SemanticSessionSnapshot> saveSession)
    {
        Budget=SemanticResourceBudget.FromEnvironment();
        // Only immutable snapshots cross this mailbox. SQLite must never hold the
        // clock gate used by WPF pause, power notifications and diagnostics.
        clock=startSession(snapshot=>snapshots.Writer.TryWrite(snapshot));
        writer=Task.Run(async()=>
        {
            await foreach(var snapshot in snapshots.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try{saveSession(snapshot);Volatile.Write(ref persistenceFailure,null);Volatile.Write(ref error,null);}
                catch(Exception ex){Volatile.Write(ref persistenceFailure,ex);Volatile.Write(ref error,ex.Message);}
            }
        });
        timer=new Timer(_=>
        {
            if (Volatile.Read(ref disposed))
                return;
            if (Interlocked.Exchange(ref flushing, 1) != 0)
                return;
            try
            {
                // Avoid periodic SQLite writes while paused, suspended, waiting, or ended.
                lock (timerGate)
                {
                    if (disposed || currentMode != SemanticSessionMode.Active)
                        return;
                }
                clock.Flush();
            }
            catch(Exception ex){Volatile.Write(ref error,ex.Message);}
            finally{Volatile.Write(ref flushing,0);}
        },null,TimeSpan.FromSeconds(5),TimeSpan.FromSeconds(5));
    }
    public void Transition(SemanticSessionMode mode)
    {
        clock.Transition(mode);
        lock (timerGate)
        {
            // Each inference batch re-reports the current mode. Restarting the timer on
            // every report postponed the periodic flush forever, booking a busy pass as
            // unobserved; only a real change of mode starts or stops it.
            if (disposed || mode == currentMode)
                return;
            currentMode = mode;
            if (mode == SemanticSessionMode.Active)
                timer.Change(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
            else
                timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }
    public void ObserveBody(string body){SemanticResourceBudget.ValidateBody(body);clock.ObserveBytes(body:SemanticResourceBudget.TextBytes(body));}
    public void ObserveBatch(string[] inputs)
    {Budget.ValidateBatch(inputs,256,out var text,out var vectors);clock.ObserveBytes(batch:text,vectors:vectors);}
    public string Report()
    {
        var s=clock.Snapshot;
        return $"Sesión durable: calendario {s.CalendarMs/1000:F1} s · activo observado {s.ActiveMs/1000:F1} s · pausa {s.PausedMs/1000:F1} s · suspensión {s.SuspendedMs/1000:F1} s · espera de consulta/cola {s.QueueMs/1000:F1} s · sin observar {s.UnobservedMs/1000:F1} s · saltos de reloj {s.ClockAnomalies}\nPayloads máximos UTF-16: cuerpo {s.PeakBodyBytes:N0} bytes · lote {s.PeakBatchBytes:N0}/{Budget.BatchBytes:N0} bytes · vectores por lote {s.PeakVectorBytes:N0} bytes\nLímites: cuerpo {SemanticResourceBudget.MaxBodyBytes:N0} bytes · cuerpo + adelanto {SemanticResourceBudget.MaxReadAheadBytes:N0} bytes · {SemanticResourceBudget.MaxBatchInputs} inputs/lote · {SemanticResourceBudget.MaxCheckpointWriters} escritor; tokens exactos comprobados por backend nativo\nPersistencia de sesión: {(error is null?"cada 5 s y al cambiar estado":error)}";
    }
    public async ValueTask DisposeAsync()
    {
        lock (timerGate)
            disposed = true;
        await timer.DisposeAsync().ConfigureAwait(false);
        clock.Transition(SemanticSessionMode.Ended);snapshots.Writer.TryComplete();
        await writer.ConfigureAwait(false);
        if(Volatile.Read(ref persistenceFailure) is {} failure)throw new InvalidOperationException("No se pudo guardar el cierre de sesión.",failure);
    }
}
