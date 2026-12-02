using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Scout;

// Entries retain only a bounded set of recent icon tasks. The caller owns the
// shell-worker concurrency limit; a missing icon must remain retryable.
internal sealed class AsyncIconCache<T> where T:class
{
    readonly object gate=new();
    readonly int capacity;
    readonly LinkedList<string> recent=new();
    readonly Dictionary<string,Entry> entries=new(StringComparer.OrdinalIgnoreCase);
    sealed class Entry(LinkedListNode<string> node)
    {
        public readonly LinkedListNode<string> Node=node;
        public readonly TaskCompletionSource<T?> Completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    internal AsyncIconCache(int capacity)
    {if(capacity<1)throw new ArgumentOutOfRangeException(nameof(capacity));this.capacity=capacity;}
    internal void Clear(){lock(gate){entries.Clear();recent.Clear();}}
    internal void Invalidate(string key){lock(gate)if(entries.Remove(key,out var entry))recent.Remove(entry.Node);}
    internal int Count {get{lock(gate)return entries.Count;}}
    internal bool TryGetCached(string key,out T? value)
    {
        lock(gate)
        {
            if(entries.TryGetValue(key,out var found)
                &&found.Completion.Task.IsCompletedSuccessfully
                &&found.Completion.Task.Result is{} cached)
            {
                recent.Remove(found.Node);
                recent.AddLast(found.Node);
                value=cached;
                return true;
            }
        }
        value=null;
        return false;
    }
    internal Task<T?> GetAsync(string key,Func<Task<T?>> load)
    {
        Entry entry;
        lock(gate)
        {
            if(entries.TryGetValue(key,out var found))
            {recent.Remove(found.Node);recent.AddLast(found.Node);return found.Completion.Task;}
            entry=new(recent.AddLast(key));entries.Add(key,entry);
            while(entries.Count>capacity)
            {string oldest=recent.First!.Value;recent.RemoveFirst();entries.Remove(oldest);}
        }
        _=Task.Run(async()=>
        {
            try
            {
                var value=await load().ConfigureAwait(false);
                if(value is null)Remove();
                entry.Completion.TrySetResult(value);
            }
            catch(Exception error)
            {
                Remove();entry.Completion.TrySetException(error);
                _=entry.Completion.Task.Exception;
            }
        });
        return entry.Completion.Task;
        void Remove()
        {
            lock(gate)if(entries.TryGetValue(key,out var current)&&ReferenceEquals(current,entry))
            {entries.Remove(key);recent.Remove(entry.Node);}
        }
    }
}
