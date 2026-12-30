using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Text;
namespace Scout;
internal static class ProcessDiagnostics
{
    internal record TreeSample(string Details,long? MemoryBytes,bool Complete);
    internal static string Gpus()
    {
        try
        {
            using var query=new ManagementObjectSearcher("SELECT Name,DriverVersion FROM Win32_VideoController");query.Options.Timeout=TimeSpan.FromSeconds(3);
            using var results=query.Get();var names=new List<string>();
            foreach(ManagementObject card in results)using(card)names.Add($"{card["Name"]} · controlador {card["DriverVersion"]}");
            return "Tarjetas detectadas por Windows: "+string.Join("; ",names);
        }
        catch(Exception ex){return "No se pudo consultar la tarjeta: "+ex.Message;}
    }
    internal static TreeSample OwnTree(int parent)
    {
        var rows=new StringBuilder();long memory=0;bool any=false,complete=true;var queue=new Queue<int>();var seen=new HashSet<int>();queue.Enqueue(parent);
        while(queue.TryDequeue(out int id)&&seen.Count<12)
        {
            if(!seen.Add(id))continue;
            try{using var process=Process.GetProcessById(id);var bytes=process.WorkingSet64;memory+=bytes;any=true;rows.AppendLine($"PID {id} · {process.ProcessName} · {bytes/1048576.0:F0} MB");}catch{complete=false;continue;}
            try
            {
                using var query=new ManagementObjectSearcher($"SELECT ProcessId,ExecutablePath,CommandLine FROM Win32_Process WHERE ParentProcessId={id}");query.Options.Timeout=TimeSpan.FromSeconds(3);
                using var results=query.Get();foreach(ManagementObject child in results)using(child){int childId=Convert.ToInt32(child["ProcessId"]);rows.AppendLine($"  Hijo: {childId} · {child["ExecutablePath"]}\n  {child["CommandLine"]}");queue.Enqueue(childId);}
            }
            catch(Exception ex){complete=false;rows.AppendLine("No se pudieron consultar todos los hijos: "+ex.Message);}
        }
        if(queue.Count>0){complete=false;rows.AppendLine(Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.ProcessTreeLimitedPartial,Scout.Core.ScoutLocalization.CurrentLanguage));}
        return new(rows.ToString(),any?memory:null,complete);
    }
}
