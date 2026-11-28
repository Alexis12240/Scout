#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Scout.Core;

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
        {failures.Add(SetupNotice.FromException(error,UiStrings.SetupStartupPending));}
        if(shortcut is not null)
            try{await shortcut();}
            catch(Exception error)when(error is not OperationCanceledException)
            {failures.Add(SetupNotice.FromException(error,UiStrings.SetupShortcutPending));}
        if(failures.Count>0)throw new SetupIntegrationException(SetupNotice.Combine(failures));
    }
}
