#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scout.Setup;

internal static class SetupIntegrationOperations
{
    // Each independent integration gets its own result. A preserved custom Run
    // entry must not suppress a requested shortcut, and no failure is hidden.
    internal static async Task RunAsync(Func<Task> startup,Func<Task>? shortcut)
    {
        var failures=new List<SetupNotice>();
        try{await startup();}
        catch(Exception error)when(error is not OperationCanceledException)
        {failures.Add(SetupNotice.FromException(error,"Inicio automático pendiente: ","Startup pending: "));}
        if(shortcut is not null)
            try{await shortcut();}
            catch(Exception error)when(error is not OperationCanceledException)
            {failures.Add(SetupNotice.FromException(error,"Acceso directo pendiente: ","Shortcut pending: "));}
        if(failures.Count>0)throw new SetupIntegrationException(
            string.Join("\n",failures.Select(f=>f.Spanish)),string.Join("\n",failures.Select(f=>f.English)));
    }
}
