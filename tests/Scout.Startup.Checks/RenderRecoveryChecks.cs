using System.IO;
using System.Reflection;
using System.Windows.Interop;
using System.Windows.Media;
internal static partial class Program
{
    static void RunRenderRecoveryChecks(string root)
    {
        var type=typeof(Scout.App).Assembly.GetType("Scout.RenderRecovery")!;
        object? Static(string name,params object[] args)=>type.GetMethod(name,BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,args);
        foreach(string module in new[]{"atidxx64.dll","nvwgf2umx.dll","igd10iumd64.dll"})Check((bool)Static("GraphicsFault",module)!,"render recovery recognizes recorded graphics driver fault "+module);
        Check(!(bool)Static("GraphicsFault","kernel32.dll")!,"ordinary application crashes do not trigger graphics compatibility");
        var evidence=type.GetNestedType("Evidence",BindingFlags.NonPublic)!;
        string path=Path.Combine(Environment.SystemDirectory,"d3d9.dll");var file=new FileInfo(path);
        object Value(string module,string driver,long length,long ticks)=>Activator.CreateInstance(evidence,new object[]{module,driver,length,ticks,123L})!;
        Check((bool)Static("SameDriver",Value("d3d9.dll",path,file.Length,file.LastWriteTimeUtc.Ticks))!,"recovery cache matches the installed graphics binary identity");
        Check(!(bool)Static("SameDriver",Value("d3d9.dll",path,file.Length+1,file.LastWriteTimeUtc.Ticks))!,"a replaced graphics driver invalidates compatibility cache");
        Check(!(bool)Static("SameDriver",Value("atidxx64.dll",path,file.Length,file.LastWriteTimeUtc.Ticks))!,"recovery rejects a mismatched module and driver file");
        Check(!(bool)Static("SameDriver",Value("d3d9.dll",Path.Combine(root,"d3d9.dll"),1,1))!,"recovery rejects an arbitrary profile file as a system driver");
        string cache=Path.Combine(Scout.Core.ScoutSettings.DataDirectory,"render-recovery.json");
        File.WriteAllText(cache,System.Text.Json.JsonSerializer.Serialize(Value("d3d9.dll",path,file.Length,file.LastWriteTimeUtc.Ticks)));
        Static("ApplyCached");
        Check(RenderOptions.ProcessRenderMode==RenderMode.SoftwareOnly,"valid isolated recovery cache switches WPF rendering in this process only");
        Check((string)type.GetProperty("Status",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)! is string status&&status.Contains("Semantic GPU unchanged"),"diagnostic distinguishes UI compatibility from semantic GPU selection");
    }
}
