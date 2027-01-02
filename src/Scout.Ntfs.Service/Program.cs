using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Scout.Core;

namespace Scout.Ntfs.Service;

internal static class Program
{
    internal static string Owner="";
    static int Main(string[] args)
    {
        try
        {
            if(args is ["--install",var owner])return Installer.Install(new SecurityIdentifier(owner).Value);
            if(args is ["--remove",var removeOwner])return Installer.Remove(new SecurityIdentifier(removeOwner).Value);
            Owner=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"owner.sid")).Trim();
            _=new SecurityIdentifier(Owner);
            return ServiceHost.Run(NtfsBrokerProtocol.Name(Owner),Serve);
        }
        catch(Exception error){Console.Error.WriteLine(error.GetType().Name+": "+error.Message);return 1;}
    }
    static NamedPipeServerStream CreatePipe()
    {
        var security=new PipeSecurity();security.SetAccessRuleProtection(true,false);
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),PipeAccessRights.FullControl,AccessControlType.Allow));
        security.AddAccessRule(new(new SecurityIdentifier(Owner),PipeAccessRights.ReadWrite|PipeAccessRights.Synchronize,AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(NtfsBrokerProtocol.Name(Owner),PipeDirection.InOut,3,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,65536,65536,security);
    }
    /// <summary>Scout only needs it to list a disk; it starts it again when it does.</summary>
    static readonly TimeSpan Unused=TimeSpan.FromMinutes(2);
    static Task Serve(CancellationToken lifetime)
        =>new BrokerServer(CreatePipe,Owner,OpenVolume,unused:Unused).RunAsync(lifetime);
    static INtfsChangeSource? OpenVolume(string drive)
        =>NtfsVolume.TryOpen(drive,out string reason)??throw new VolumeUnavailableException(reason);
}
