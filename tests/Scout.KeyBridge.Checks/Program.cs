using System.Diagnostics;
using System.Security.Principal;
using System.Windows.Interop;
using System.Xml.Linq;
using Scout.KeyBridge;
using Scout.Shell;
internal static class Program
{
[STAThread]static void Main()
{
int checks=0;
void Check(bool pass,string name){if(!pass)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
var xml=Installer.TaskXml();var root=XDocument.Parse(xml).Root!;XNamespace ns=root.Name.Namespace;
Check(Installer.Owned(xml),"task ownership binds source, current SID, protected executable and fixed run command");
dynamic scheduler=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true)!)!;scheduler.Connect();
dynamic? existing=typeof(Installer).GetMethod("Existing",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!.Invoke(null,new object[]{(object)scheduler.GetFolder(@"\")});
Check(existing is null||Installer.Owned((string)existing.Xml),"real scheduler lookup handles an absent task without treating it as setup failure");
Check(!root.Element(ns+"Triggers")!.Elements().Any(),"helper has no independent logon or boot trigger");
Check(root.Descendants(ns+"RunLevel").Single().Value=="HighestAvailable"&&root.Descendants(ns+"LogonType").Single().Value=="InteractiveToken","only helper uses elevated interactive user token, never session-zero service");
Check(!Installer.Owned(xml.Replace("Scout.KeyBridge.Launch.exe","Other.exe"))&&!Installer.Owned(xml.Replace("Scout.KeyboardBridge/v1","Other.Product")),"foreign marker and arbitrary arguments rejected");
Check(Installer.ProtectedTask(Installer.TaskSecurity),"administrator-owned task grants standard owner read/execute only");
Check(!Installer.ProtectedTask(Installer.TaskSecurity.Replace("GRGX","GA")),"task cannot grant its standard-user SID modification rights");
Check(!Installer.ProtectedTask(Installer.TaskSecurity.Replace("O:BA","O:"+ScoutKeyBridgeProtocol.Sid)),"standard-user ownership rejected even with a restrictive DACL");
Check(ScoutKeyBridgeProtocol.Executable.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)+System.IO.Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"executable belongs to protected Program Files scope");
Check(ScoutKeyBridgeProtocol.Message>=0xC000,"IPC uses its dedicated registered message");
using(var own=new HwndSource(new HwndSourceParameters("Scout.KeyBridge.Checks"){ParentWindow=new IntPtr(-3),WindowStyle=0}))
{
 Check(ScoutKeyBridgeProtocol.Peer(own.Handle,Environment.ProcessPath!),"peer validation accepts an actual same-session process at its exact path");
 Check(!ScoutKeyBridgeProtocol.Peer(own.Handle,ScoutKeyBridgeProtocol.Executable)&&!ScoutKeyBridgeProtocol.Peer(IntPtr.Zero,Environment.ProcessPath!),"ordinary test process and invalid window cannot impersonate protected helper");
}
using var identity=WindowsIdentity.GetCurrent();
if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
{
 bool denied=false;try{Scout.KeyBridge.Program.RequireAdministrator();}catch(UnauthorizedAccessException){denied=true;}
 Check(denied,"non-elevated process cannot install or run privileged helper");
}
Console.WriteLine($"{checks} bridge contracts passed; no task registration, installation or generated input.");

}
}
