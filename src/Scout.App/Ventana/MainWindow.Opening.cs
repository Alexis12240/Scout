using System;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace Scout;

/// <summary>Opening things outside Scout. Windows can take seconds to answer, for a folder of a network, a program that is
/// slow to start or a permission that waits for the user, and the window has to answer meanwhile.</summary>
public partial class MainWindow
{
    readonly HashSet<string> opening=new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Opens something and then leaves. False when it did not open, or when it is already on its way.</summary>
    /// <param name="chosen">What was chosen, to remember it before Scout goes.</param>
    async Task<bool> OpenAndLeave(string path,Func<bool> open,ResultItem? chosen=null,Action? leave=null)
    {
        // Pressing again because it is slow must not open it twice.
        if(!opening.Add(path))return false;
        long asked=shortcutActivationRevision;
        string query=QueryBox.Text;
        try
        {
            if(!await OffWindow.Run(open))return false;
            if(chosen is not null)Remember(chosen);
            // It took so long that the user is already on something else here.
            if(asked==shortcutActivationRevision&&query==QueryBox.Text)(leave??Hide)();
            return true;
        }
        finally{opening.Remove(path);}
    }
}
