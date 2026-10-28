using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using Scout.Core;

// Explicit physical-Windows check. Writes only a new fixture under the supplied
// development directory. Never changes journals, services, settings or indexes.
static class NtfsServiceProbe
{
    internal static void Run(string reportPath,string fixtureParent)
    {
        if(!Path.IsPathFullyQualified(reportPath)||File.Exists(reportPath))throw new ArgumentException("A new absolute report path is required.");
        if(!Path.IsPathFullyQualified(fixtureParent)||!Directory.Exists(fixtureParent))throw new ArgumentException("An existing absolute fixture parent is required.");
        string fixture=Path.Combine(fixtureParent,"ntfs-service-probe-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        var report=new Dictionary<string,object?>{["success"]=false,["fixture"]=fixture,["scope"]="authenticated installed broker, one MFT page, own create/rename and cursor replay; no index or service changes"};
        var watch=Stopwatch.StartNew();
        try
        {
            using var identity=WindowsIdentity.GetCurrent();
            report["elevated"]=new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            using var source=NtfsBrokerClient.TryOpen([fixture],out string reason);
            report["provider"]=reason;
            if(source is null)throw new IOException("Installed NTFS broker unavailable: "+reason);
            var before=source.Query();
            report["journal_valid"]=before.First>=0&&before.Next>=before.First;
            var page=source.Enumerate(0,before.Next);
            report["mft_page_received"]=true;report["mft_scoped_records"]=page.Records.Count;
            string original="created.txt",renamed="renamed.txt";
            File.WriteAllText(Path.Combine(fixture,original),"Scout physical NTFS continuity fixture");
            File.Move(Path.Combine(fixture,original),Path.Combine(fixture,renamed));
            long high=source.Query().Next;
            uint Observe(INtfsChangeSource transport)
            {
                long cursor=before.Next;uint reasons=0;int pages=0;
                while(cursor<high&&pages++<128&&watch.Elapsed<TimeSpan.FromSeconds(40))
                {
                    var changes=transport.Read(cursor,before.Id);
                    foreach(var record in changes.Records)
                        if(record.Name==original||record.Name==renamed)reasons|=record.Reason;
                    if(changes.Next<=(ulong)cursor)break;
                    cursor=checked((long)changes.Next);
                }
                if(cursor<high)throw new IOException("Bounded probe did not reach its captured USN boundary.");
                return reasons;
            }
            uint observed=Observe(source);
            report["create_observed"]=(observed&0x100)!=0;
            report["rename_old_observed"]=(observed&0x1000)!=0;
            report["rename_new_observed"]=(observed&0x2000)!=0;
            using var reconnected=NtfsBrokerClient.TryOpen([fixture],out _);
            if(reconnected is null)throw new IOException("Broker reconnect failed.");
            var after=reconnected.Query();
            bool sameJournal=after.Id==before.Id&&after.First<=before.Next&&after.Next>=high;
            report["same_journal_after_reconnect"]=sameJournal;
            uint replayed=Observe(reconnected);
            report["cursor_replay_matches"]=replayed==observed;
            bool success=sameJournal&&replayed==observed&&(observed&0x3100)==0x3100;
            report["success"]=success;
            if(!success)Environment.ExitCode=1;
        }
        catch(Exception error)
        {report["error_type"]=error.GetType().Name;report["error"]=error.Message;Environment.ExitCode=1;}
        finally
        {
            report["elapsed_ms"]=watch.Elapsed.TotalMilliseconds;
            using var output=new FileStream(reportPath,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            JsonSerializer.Serialize(output,report,new JsonSerializerOptions{WriteIndented=true});
        }
    }
}
