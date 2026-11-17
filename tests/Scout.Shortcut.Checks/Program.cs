using System.Runtime.InteropServices;
using Scout;

// A targetless shortcut that carries Scout's AppUserModelID (the state found in
// Programs\Scout.lnk) is pointed at Scout; every other shortcut is left as it is.
int checks=0;
void Check(bool ok,string message){if(!ok)throw new Exception(message);checks++;Console.WriteLine("PASS "+message);}
string root=Path.Combine(Path.GetTempPath(),"Scout-shortcut-checks-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
try
{
    string scout=Path.Combine(root,"Programs","Scout","Scout.exe"),other=Path.Combine(root,"Other.exe"),icon=Path.Combine(root,"Scout.ico");
    Directory.CreateDirectory(Path.GetDirectoryName(scout)!);File.WriteAllText(scout,"");File.WriteAllText(other,"");File.WriteAllBytes(icon,new byte[]{0,0,1,0});
    string broken=Make("broken.lnk",null,ShortcutRepair.AppIdentity);
    Check(Shortcut.Target(broken)==""&&ShortcutRepair.ReadAppId(broken)==ShortcutRepair.AppIdentity,"fixture reproduces a Scout shortcut with an AppUserModelID and no target");
    Check(ShortcutRepair.Repair(broken,scout),"a targetless Scout shortcut is repaired");
    Check(Shortcut.Target(broken).Equals(scout,StringComparison.OrdinalIgnoreCase)&&Shortcut.WorkingDirectory(broken).Equals(Path.GetDirectoryName(scout),StringComparison.OrdinalIgnoreCase),"the repaired shortcut opens the installed Scout from its folder");
    Check(ShortcutRepair.ReadAppId(broken)==ShortcutRepair.AppIdentity&&Shortcut.Icon(broken).StartsWith(icon,StringComparison.OrdinalIgnoreCase),"repair keeps the shortcut's AppUserModelID and icon");
    Check(ShortcutMetadata.Read(broken).Target.Equals(scout,StringComparison.OrdinalIgnoreCase),"shortcut metadata reads the repaired target");
    Check(!ShortcutRepair.Repair(broken,scout),"a repaired shortcut is not rewritten again");
    string foreign=Make("foreign.lnk",null,"Contoso.App");
    Check(!ShortcutRepair.Repair(foreign,scout)&&Shortcut.Target(foreign)=="","a targetless shortcut of another application is left untouched");
    string plain=Make("plain.lnk",null,null);
    Check(!ShortcutRepair.Repair(plain,scout)&&Shortcut.Target(plain)=="","a targetless shortcut without an AppUserModelID is left untouched");
    string pointed=Make("pointed.lnk",other,ShortcutRepair.AppIdentity);
    Check(!ShortcutRepair.Repair(pointed,scout)&&Shortcut.Target(pointed).Equals(other,StringComparison.OrdinalIgnoreCase),"a Scout-identified shortcut with its own target keeps it");
    string missing=Make("missing.lnk",null,ShortcutRepair.AppIdentity);
    Check(!ShortcutRepair.Repair(missing,Path.Combine(root,"absent","Scout.exe"))&&Shortcut.Target(missing)=="","nothing is repaired when Scout is not installed");
    string Make(string name,string? target,string? appId)
    {
        string path=Path.Combine(root,name);
        Shortcut.Write(path,target??other,icon);
        if(appId is not null)Shortcut.SetAppId(path,appId);
        if(target is null)Shortcut.ClearTarget(path);
        return path;
    }
}
finally{Directory.Delete(root,true);}
Console.WriteLine($"{checks} shortcut checks passed.");

static class Shortcut
{
    static T With<T>(string path,Func<dynamic,T> use)
    {
        object shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;object link=((dynamic)shell).CreateShortcut(path);
        try{return use(link);}finally{Marshal.ReleaseComObject(link);Marshal.ReleaseComObject(shell);}
    }
    public static string Target(string path)=>With(path,link=>(string)link.TargetPath);
    public static string WorkingDirectory(string path)=>With(path,link=>(string)link.WorkingDirectory);
    public static string Icon(string path)=>With(path,link=>(string)link.IconLocation);
    public static void Write(string path,string target,string icon)=>With(path,link=>{link.TargetPath=target;link.IconLocation=icon+",0";link.Save();return 0;});
    public static void ClearTarget(string path)=>With(path,link=>{link.TargetPath="";link.Save();return 0;});
    [ComImport,Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]interface IPropertyStore
    {
        [PreserveSig]int GetCount(out uint count);
        [PreserveSig]int GetAt(uint index,out PropertyKey key);
        [PreserveSig]int GetValue(ref PropertyKey key,out PropertyValue value);
        [PreserveSig]int SetValue(ref PropertyKey key,ref PropertyValue value);
        [PreserveSig]int Commit();
    }
    [StructLayout(LayoutKind.Sequential)]struct PropertyKey{public Guid Format;public uint Id;}
    [StructLayout(LayoutKind.Explicit,Size=24)]struct PropertyValue{[FieldOffset(0)]public ushort Type;[FieldOffset(8)]public IntPtr Text;}
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]static extern int SHGetPropertyStoreFromParsingName(string path,IntPtr context,uint flags,ref Guid iid,[MarshalAs(UnmanagedType.Interface)]out IPropertyStore store);
    public static void SetAppId(string path,string appId)
    {
        var iid=typeof(IPropertyStore).GUID;Marshal.ThrowExceptionForHR(SHGetPropertyStoreFromParsingName(path,IntPtr.Zero,2,ref iid,out var store));
        try
        {
            var key=new PropertyKey{Format=new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),Id=5};var value=new PropertyValue{Type=31,Text=Marshal.StringToCoTaskMemUni(appId)};
            try{Marshal.ThrowExceptionForHR(store.SetValue(ref key,ref value));Marshal.ThrowExceptionForHR(store.Commit());}finally{Marshal.FreeCoTaskMem(value.Text);}
        }
        finally{Marshal.ReleaseComObject(store);}
    }
}
