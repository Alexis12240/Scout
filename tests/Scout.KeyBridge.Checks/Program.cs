using System.Diagnostics;
using System.Security.Principal;
using System.Windows.Interop;
using System.Xml.Linq;
using Scout.KeyBridge;
using Scout.Shell;
internal static class Program
{
/// <summary>The version the repository declares for the whole product, so this check does not age with it.</summary>
static string DeclaredVersion()
{
 for(var folder=new System.IO.DirectoryInfo(AppContext.BaseDirectory);folder is not null;folder=folder.Parent)
 {
  string declared=System.IO.Path.Combine(folder.FullName,"Directory.Build.props");
  if(System.IO.File.Exists(declared))return XDocument.Load(declared).Descendants("ScoutProductVersion").Single().Value;
 }
 throw new System.IO.FileNotFoundException("Directory.Build.props");
}
[STAThread]static void Main()
{
int checks=0;
void Check(bool pass,string name){if(!pass)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
string fixtureRoot=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"ScoutBridgePathFixture");
foreach(string invalid in new[]{"../escape.exe",@"C:\outside.exe","nested/../../escape.exe","file:stream","nested//file.exe"})
{
 bool rejected=false;try{Installer.PackagePath(fixtureRoot,invalid);}catch(System.IO.InvalidDataException){rejected=true;}Check(rejected,"bridge update rejects non-contained package path: "+invalid);
}
Check(Installer.PackagePath(fixtureRoot,"nested/file.dll").StartsWith(fixtureRoot+System.IO.Path.DirectorySeparatorChar),"bridge update accepts a contained relative runtime file");
Check(ScoutKeyBridgeProtocol.Operation(ScoutKeyBridgeProtocol.Packet(ScoutKeyBridgeProtocol.Tap,0xFFFFFF))==ScoutKeyBridgeProtocol.Tap&&ScoutKeyBridgeProtocol.Value(ScoutKeyBridgeProtocol.Packet(ScoutKeyBridgeProtocol.Tap,0xFFFFFF))==0xFFFFFF,"tap timestamp survives packet encoding across the signed 32-bit boundary");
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
 using var cache=new ScoutKeyBridgeProtocol.PeerIdentityCache();
 Check(cache.Matches(own.Handle,Environment.ProcessPath!)&&cache.Matches(own.Handle,Environment.ProcessPath!),"peer identity cache validates and reuses retained process handle across repeated polls");
 Check(!cache.Matches(own.Handle,ScoutKeyBridgeProtocol.Executable)&&!cache.Matches(IntPtr.Zero,Environment.ProcessPath!),"peer identity cache rejects mismatched executable and resets cleanly");
 Check(ScoutKeyBridgeProtocol.IsResponsive(own.Handle)&&!ScoutKeyBridgeProtocol.IsResponsive(IntPtr.Zero),"SMTO_ABORTIFHUNG responsiveness probe accepts responsive receiver and rejects invalid handle");
 Check(ScoutKeyBridgeProtocol.IsMessageOnlyTarget(own.Handle,"Scout.KeyBridge.Checks")&&!ScoutKeyBridgeProtocol.IsMessageOnlyTarget(own.Handle,"Other.Target"),"message-only target check binds HWND_MESSAGE parent and exact window title");
}
{
 string selfName=Process.GetCurrentProcess().ProcessName;
 string selfPath=Environment.ProcessPath!;
 string otherPath=System.IO.Path.Combine(System.IO.Path.GetDirectoryName(selfPath)!,"OtherInstance","Scout.exe");
 Check(ScoutKeyBridgeProtocol.IsProcessRunningAt(selfName,selfPath)&&!ScoutKeyBridgeProtocol.IsProcessRunningAt(selfName,otherPath),
  "IsProcessRunningAt matches exact executable path instead of blocking all same-named processes");
}
Check(Scout.KeyBridge.Program.ShouldReleaseHungClient(Scout.KeyBridge.Program.BusyLimit,0,0),"hung UI is released even before pending taps accumulate");
Check(!Scout.KeyBridge.Program.ShouldReleaseHungClient(TimeSpan.FromSeconds(1),1,0),"a short pause of Scout does not give the Windows key back to Start");
Check(Scout.KeyBridge.Program.ShouldReleaseHungClient(TimeSpan.Zero,Scout.KeyBridge.Program.UnacknowledgedTapThreshold,0),"unacknowledged tap threshold releases capture even if window pump answers");
Check(!Scout.KeyBridge.Program.ShouldReleaseHungClient(TimeSpan.Zero,Scout.KeyBridge.Program.UnacknowledgedTapThreshold-1,0),"responsive UI below unacknowledged tap threshold retains capture");
Check(Installer.ProductVersion()==DeclaredVersion(),"installer reads product version from assembly metadata instead of stale constant");
using(var top=new HwndSource(new HwndSourceParameters("Scout.Activation.TopLevel"){WindowStyle=unchecked((int)0x80000000)}))
using(var receiver=new HwndSource(new HwndSourceParameters("Scout.Activation.MessageOnly"){ParentWindow=new IntPtr(-3),WindowStyle=0}))
{
 Check(ActivationTarget.Valid(top.Handle,(uint)Environment.ProcessId),"activation accepts a live top-level window of the validated client process");
 Check(!ActivationTarget.Valid(top.Handle,(uint)Environment.ProcessId+1)&&!ActivationTarget.Valid(IntPtr.Zero,(uint)Environment.ProcessId),"activation rejects foreign process and missing targets");
 Check(!ActivationTarget.Valid(receiver.Handle,(uint)Environment.ProcessId),"activation rejects a message-only receiver as a foreground target");
}
var wpf=new System.Windows.Window{WindowStyle=System.Windows.WindowStyle.None,ShowInTaskbar=false};
try{Check(ActivationTarget.Valid(new System.Windows.Interop.WindowInteropHelper(wpf).EnsureHandle(),(uint)Environment.ProcessId),"direct activation accepts the real WPF window style used by Scout");}finally{wpf.Close();}
foreach(int op in new[]{ScoutKeyBridgeProtocol.TapShow,ScoutKeyBridgeProtocol.TapHide,ScoutKeyBridgeProtocol.ActivationResult})
 Check(ScoutKeyBridgeProtocol.Operation(ScoutKeyBridgeProtocol.Packet(op,0xFFFFFF))==op&&ScoutKeyBridgeProtocol.Value(ScoutKeyBridgeProtocol.Packet(op,0xFFFFFF))==0xFFFFFF,"explicit activation packet preserves directive and timestamp "+op);
using(var channelWindow=new HwndSource(new HwndSourceParameters("Scout.RegisteredChannel.Fixture"){ParentWindow=new IntPtr(-3),WindowStyle=0}))
{
 int delivered=0,emitted=0;uint accepted=2;
 using(var channel=new ScoutRegisteredShortcut(channelWindow.Handle,13495,_=>delivered++,key=>{emitted++;return accepted;}))
 {
  IntPtr keyMessage=new((long)channel.Key<<16);
  Check(channel.Receive(0x312,new IntPtr(13495),keyMessage)&&delivered==0,"unrelated private-key messages without a physical tap ticket cannot activate Scout");
  channel.Dispatch();Check(channel.Pending==1&&emitted==1,"confirmed physical tap queues exactly one bounded registered-key dispatch");
  Check(!channel.Receive(0x312,new IntPtr(13496),keyMessage)&&channel.Pending==1,"wrong hotkey id cannot consume a pending physical tap");
  Check(channel.Receive(0x312,new IntPtr(13495),keyMessage)&&delivered==1&&channel.Pending==0,"OS hotkey receiver delivers and consumes one physical tap ticket");
  using(var second=new ScoutRegisteredShortcut(channelWindow.Handle,13496,_=>{},_=>2))Check(second.Key!=channel.Key,"occupied registered key is preserved and another unused channel is selected");
  accepted=0;bool failed=false;try{channel.Dispatch();}catch(InvalidOperationException){failed=true;}
  Check(failed&&channel.Pending==0,"failed native input is reported and is not retained as an actionable tap");
  accepted=2;channel.Dispatch();channel.Receive(0x312,new IntPtr(13495),keyMessage);Check(delivered==2&&channel.Pending==0,"next valid tap recovers after a failed dispatch without replaying it");
  for(int i=0;i<32;i++)channel.Dispatch();bool bounded=false;try{channel.Dispatch();}catch(InvalidOperationException){bounded=true;}
  Check(bounded&&channel.Pending==32,"private activation queue is bounded while receiver is unavailable");
  channel.Dispose();int oldEmitted=emitted;channel.Dispatch();Check(emitted==oldEmitted&&channel.Pending==0,"shutdown cancels pending private activation and emits no further key");
 }
}
using var identity=WindowsIdentity.GetCurrent();
if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
{
 bool denied=false;try{Scout.KeyBridge.Program.RequireAdministrator();}catch(UnauthorizedAccessException){denied=true;}
 Check(denied,"non-elevated process cannot install or run privileged helper");
}
string clients=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"ScoutBridgeClients-"+Guid.NewGuid().ToString("N"));
try
{
 string Copy(string name,string? marker)
 {
  string folder=System.IO.Path.Combine(clients,name),exe=System.IO.Path.Combine(folder,"Scout.exe");System.IO.Directory.CreateDirectory(folder);
  System.IO.File.WriteAllText(exe,"");if(marker is not null)System.IO.File.WriteAllText(System.IO.Path.Combine(folder,marker),"{}");return exe;
 }
 Check(Installer.RecognizedClient(Copy("installed",".scout-installation.json"))&&Installer.RecognizedClient(Copy("preview","scout-preview.json")),"helper serves an installed Scout and a downloaded preview");
 Check(!Installer.RecognizedClient(Copy("loose",null))&&!Installer.RecognizedClient(System.IO.Path.Combine(clients,"missing","Scout.exe")),"helper refuses an unmarked folder and a missing Scout");
}
finally{System.IO.Directory.Delete(clients,true);}
var otherCopy=new Scout.KeyBridge.Program.Configuration(ScoutKeyBridgeProtocol.Sid,@"C:\Another\Scout.exe");
Check(Installer.OwnedBy(otherCopy,ScoutKeyBridgeProtocol.Sid),"helper can move between copies of Scout of the same user");
Check(!Installer.OwnedBy(otherCopy with{Sid="S-1-5-21-0-0-0-1001"},ScoutKeyBridgeProtocol.Sid)&&!Installer.OwnedBy(null,ScoutKeyBridgeProtocol.Sid),"helper of another user is never taken over");
BackupRetentionChecks.Run(Check);
Console.WriteLine($"{checks} bridge contracts passed; no task registration, installation or generated input.");

}
}
