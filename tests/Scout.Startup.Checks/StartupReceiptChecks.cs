using System.IO;
using System.Text.Json;
using System.Windows.Threading;

internal static partial class Program
{
    static async Task RunStartupReceiptChecks(string root)
    {
        string directory=Path.Combine(root,"launch-receipts");
        var receipt=new Scout.StartupLaunchReceipt(directory,true);
        for(int i=0;i<20;i++)Check(await receipt.RecordAsync("phase-"+i),"startup receipt writes bounded local evidence: "+i);
        string path=Path.Combine(directory,Scout.StartupLaunchReceipt.FileName);
        var saved=JsonSerializer.Deserialize<Scout.StartupLaunchReceipt.Ledger>(await File.ReadAllTextAsync(path))!;
        Check(saved.Schema==1&&saved.Events.Length==16&&saved.Events[0].Stage=="phase-4"&&saved.Events[^1].Stage=="phase-19","receipt retains only the latest sixteen stages");
        Check(saved.Events.All(e=>e.Background&&e.ProcessId==Environment.ProcessId)&&saved.Events.Select(e=>e.Session).Distinct().Count()==1,"receipt distinguishes background launch and correlates one process session");
        using(var held=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {
            var write=receipt.RecordAsync("locked");bool input=false;
            await Dispatcher.CurrentDispatcher.InvokeAsync(()=>input=true,DispatcherPriority.Input);
            Check(input&&!await write&&receipt.LastFailureClass is not null,"receipt IO failure does not block input or claim successful recording");
        }
        Check(await receipt.RecordAsync("startup-failed","FixtureFailure")&&receipt.LastFailureClass is null,"receipt recovers after a file lock");
        saved=JsonSerializer.Deserialize<Scout.StartupLaunchReceipt.Ledger>(await File.ReadAllTextAsync(path))!;
        Check(saved.Events[^1].FailureClass=="FixtureFailure","receipt preserves a bounded failure classification");
    }
}
