using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Text;
namespace Scout;
internal static class ProcessDiagnostics
{
    internal static string OwnTree(int parent)
    {
        var rows=new StringBuilder();long memory=0;var queue=new Queue<int>();var seen=new HashSet<int>();queue.Enqueue(parent);
        while(queue.TryDequeue(out int id)&&seen.Count<12)
        {
            if(!seen.Add(id))continue;
            try{using var process=Process.GetProcessById(id);memory+=process.WorkingSet64;rows.AppendLine($"PID {id} · {process.ProcessName} · {process.WorkingSet64/1048576.0:F0} MB");}catch{continue;}
            try
            {
                using var query=new ManagementObjectSearcher($"SELECT ProcessId,ExecutablePath,CommandLine FROM Win32_Process WHERE ParentProcessId={id}");query.Options.Timeout=TimeSpan.FromSeconds(3);
                using var results=query.Get();foreach(ManagementObject child in results)using(child){int childId=Convert.ToInt32(child["ProcessId"]);rows.AppendLine($"  Hijo: {childId} · {child["ExecutablePath"]}\n  {child["CommandLine"]}");queue.Enqueue(childId);}
            }
            catch(Exception ex){rows.AppendLine("No se pudieron consultar todos los hijos: "+ex.Message);}
        }
        rows.AppendLine($"RAM sumada de este árbol de procesos: {memory/1048576.0:F0} MB (muestra puntual)");return rows.ToString();
    }
}
