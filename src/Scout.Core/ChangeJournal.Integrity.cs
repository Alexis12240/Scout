using Microsoft.Data.Sqlite;
namespace Scout.Core;
public sealed partial class ChangeJournal
{
    static bool ContentUncertain(string reason)=>reason is not ("incremental-update-unverified" or "usn-namespace-change");
    static void MarkIntegrityGap(SqliteConnection db,SqliteTransaction tx,string root,string reason,bool revisionDomainChanged=false)
    {
        if(!ContentUncertain(reason))return;
        using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="INSERT INTO change_integrity_gaps(root,generation,revision_domain_changed) VALUES($r,(SELECT generation FROM change_clock),$domain) ON CONFLICT(root) DO UPDATE SET generation=excluded.generation,revision_domain_changed=max(change_integrity_gaps.revision_domain_changed,excluded.revision_domain_changed)";c.Parameters.AddWithValue("$r",root);c.Parameters.AddWithValue("$domain",revisionDomainChanged?1:0);c.ExecuteNonQuery();
    }
}
