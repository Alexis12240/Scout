using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using Scout.Core;

// Opt-in bounded transport probe. Does not create/delete journals, mutate a
// volume, index files, retain filenames, or elevate the Scout application.
static class NtfsProbe
{
    public static void Run(string reportPath)
    {
        if(!Path.IsPathFullyQualified(reportPath)||File.Exists(reportPath))throw new ArgumentException("A new absolute report path is required.");
        var report=new Dictionary<string,object?>{["success"]=false,["scope"]="one bounded MFT page and one USN read; no filenames, volume writes or index changes"};
        var watch=Stopwatch.StartNew();
        try
        {
            using var identity=WindowsIdentity.GetCurrent();
            report["elevated"]=new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            using var volume=NtfsVolume.TryOpen(Environment.CurrentDirectory,out var reason);report["provider"]=reason;
            if(volume is null)return;
            var state=volume.Query();report["journal_valid"]=state.First>=0&&state.Next>=state.First;
            var page=volume.Enumerate(0,state.Next);report["mft_records"]=page.Records.Count;report["mft_next"]=page.Next;
            var tail=volume.Read(state.Next,state.Id);report["usn_records"]=tail.Records.Count;report["usn_next"]=tail.Next;
            report["success"]=true;
        }
        catch(Exception error){report["error_type"]=error.GetType().Name;report["hresult"]=error.HResult;Environment.ExitCode=1;}
        finally
        {
            report["elapsed_ms"]=watch.Elapsed.TotalMilliseconds;
            using var output=new FileStream(reportPath,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            JsonSerializer.Serialize(output,report,new JsonSerializerOptions{WriteIndented=true});
        }
    }
}
