using System;
using System.Collections.Generic;
using System.Threading;
namespace Scout;

internal enum SemanticEngineOperation { Index, Query, Verification }

/// <summary>Immutable engine configuration for each active workflow. Queries share
/// an active index/verification session; edits to preferences apply to later work,
/// never to a batch already bound to a verified profile.</summary>
internal sealed class SemanticEngineContext
{
    readonly object gate=new();
    readonly Dictionary<SemanticEngineOperation,Scope> active=new();
    internal SemanticEngineOptions Resolve(SemanticEngineOptions configured)
    {
        lock(gate)return ResolveCore(configured);
    }
    SemanticEngineOptions ResolveCore(SemanticEngineOptions configured)
    {
        foreach(var kind in new[]{SemanticEngineOperation.Index,SemanticEngineOperation.Query,SemanticEngineOperation.Verification})
            if(active.TryGetValue(kind,out var scope))return scope.Options;
        return configured;
    }
    internal Scope Begin(SemanticEngineOperation kind,SemanticEngineOptions configured)
    {
        lock(gate)
        {
            if(active.ContainsKey(kind)||kind!=SemanticEngineOperation.Query&&active.Count>0)
                throw new InvalidOperationException("Ya hay una operación incompatible usando el motor.");
            var scope=new Scope(this,kind,ResolveCore(configured));active.Add(kind,scope);return scope;
        }
    }
    void End(SemanticEngineOperation kind,Scope scope)
    {
        lock(gate)if(active.TryGetValue(kind,out var actual)&&ReferenceEquals(actual,scope))active.Remove(kind);
    }
    internal sealed class Scope:IDisposable
    {
        SemanticEngineContext? owner;readonly SemanticEngineOperation kind;
        internal SemanticEngineOptions Options {get;}
        internal Scope(SemanticEngineContext owner,SemanticEngineOperation kind,SemanticEngineOptions options){this.owner=owner;this.kind=kind;Options=options;}
        public void Dispose()=>Interlocked.Exchange(ref owner,null)?.End(kind,this);
    }
}
