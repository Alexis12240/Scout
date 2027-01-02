using System.Collections.Concurrent;

namespace Scout.Core;

public sealed partial class DurableWorkGraph
{
    /// <summary>In-process record of committed graph writes, shared by every graph instance
    /// of one database. A key is a source or a node id (always "source/stage"). Readers
    /// that cache an ordered view (the dispatch window) re-read only what changed; when
    /// the record overflowed or a bulk write touched unknown sources they rebuild.
    /// Recorded after commit, so a reader that observes a key also observes its write.</summary>
    internal sealed class ChangeLog
    {
        const int Capacity = 4096;
        readonly object gate = new();
        readonly Queue<(long Version, string Key)> recent = new();
        long version, floor;

        public long Version { get { lock (gate) return version; } }

        public void Touch(string key)
        {
            lock (gate)
            {
                version++;
                recent.Enqueue((version, key));
                if (recent.Count > Capacity) floor = recent.Dequeue().Version;
            }
        }

        public void TouchAll()
        {
            lock (gate) { version++; floor = version; recent.Clear(); }
        }

        /// <summary>Keys written after <paramref name="seen"/>; false when that history
        /// is no longer complete and the reader must rebuild from the database.</summary>
        public bool TryChangesSince(long seen, ICollection<string> keys, out long current)
        {
            lock (gate)
            {
                current = version;
                if (seen < floor) return false;
                foreach (var (written, key) in recent)
                    if (written > seen) keys.Add(key);
                return true;
            }
        }
    }

    static readonly ConcurrentDictionary<string, ChangeLog> changeLogs =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    ChangeLog? changes;
    internal ChangeLog Changes => changes ??= changeLogs.GetOrAdd(DatabasePath, _ => new());
}
