using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Scout;
using Scout.Core;

internal static partial class Program
{
    [DllImport("kernel32.dll",SetLastError=true)]static extern IntPtr VirtualAlloc(IntPtr address,UIntPtr size,uint allocation,uint protection);
    static void BudgetChild(string handshake)
    {
        var deadline=DateTime.UtcNow.AddSeconds(20);while(!File.Exists(handshake)&&DateTime.UtcNow<deadline)Thread.Sleep(10);
        if(!File.Exists(handshake))throw new TimeoutException("No budget admission signal");
        int allocated=0;const int block=32*1024*1024;
        while(allocated<512*1024*1024)
        {if(VirtualAlloc(IntPtr.Zero,(UIntPtr)block,0x3000,4)==IntPtr.Zero)break;allocated+=block;}
        Console.WriteLine("BUDGET "+JsonSerializer.Serialize(new{allocated,denied=allocated<512*1024*1024,private_bytes=Process.GetCurrentProcess().PrivateMemorySize64}));
    }
    static async Task BudgetChecks()
    {
        var output=Path.Combine(Environment.CurrentDirectory,".evaluation","native-budget-current");Directory.CreateDirectory(output);
        string handshake=Path.Combine(output,"go-"+Guid.NewGuid().ToString("N"));
        var result=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var info=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        info.ArgumentList.Add("--budget-child");info.ArgumentList.Add(handshake);
        const long limit=128L*1024*1024;
        await using(var child=new LlamaEmbeddingBackend.OwnedLlamaProcess(info,line=>{if(line.StartsWith("BUDGET "))result.TrySetResult(line[7..]);},limit,20))
        {
            Check(child.EnforcedCpuRate==2000,"Windows confirms hard CPU job rate of 20 percent");
            File.WriteAllText(handshake,"admitted");
            var raw=await result.Task.WaitAsync(TimeSpan.FromSeconds(30));using var doc=JsonDocument.Parse(raw);var root=doc.RootElement;
            Check(root.GetProperty("denied").GetBoolean()&&root.GetProperty("allocated").GetInt64()>0,"Windows rejects additional committed allocation at job memory budget");
            Check(root.GetProperty("private_bytes").GetInt64()<=limit,"child private committed memory remains under configured job budget");
            File.WriteAllText(Path.Combine(output,"result.json"),raw);
        }
        var secondSignal=Path.Combine(output,"go-"+Guid.NewGuid().ToString("N"));
        var secondInfo=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        secondInfo.ArgumentList.Add("--budget-child");secondInfo.ArgumentList.Add(secondSignal);
        await using(var second=new LlamaEmbeddingBackend.OwnedLlamaProcess(secondInfo,memoryBytes:limit,cpuPercent:50))
            Check(second.EnforcedCpuRate==5000,"Windows confirms hard CPU job rate of 50 percent for higher performance modes");
        var budget=new SemanticProcessBudget(100,200);
        Check(budget.Violation(101,null,null)?.Contains("RAM")==true,"host private-memory excess prevents admission");
        Check(budget.Violation(50,150,51)?.Contains("GPU")==true,"dedicated plus shared GPU memory is budgeted");
        Check(budget.Violation(50,null,null,budget.ModelWorkingSetBytes+1)?.Contains("working set")==true,"mapped model working set is supervised separately from private commit");
        Check(budget.Violation(50,null,null) is null,"unavailable GPU counters are not invented as zero measurements");
        Check(budget.Violation(100,150,50) is null,"exact memory boundaries are admitted");
        string? prior=Environment.GetEnvironmentVariable("SCOUT_NATIVE_JOB_BYTES");
        try
        {
            Environment.SetEnvironmentVariable("SCOUT_NATIVE_JOB_BYTES","invalid");bool rejected=false;
            try{LlamaEmbeddingBackend.NativeMemoryBudget();}catch(InvalidDataException){rejected=true;}
            Check(rejected,"invalid native budget fails explicitly");
        }
        finally{Environment.SetEnvironmentVariable("SCOUT_NATIVE_JOB_BYTES",prior);}
        Console.WriteLine($"{checks} budget checks passed; actual Windows child process, no GPU or personal data");
    }
}
