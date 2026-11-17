using System;
using System.IO;
using System.Runtime.InteropServices;
namespace Scout;
// A Scout shortcut can survive with Scout's name, icon and AppUserModelID but no target:
// Programs\Scout.lnk was found in that state (no IDList, no LinkInfo), matching the window's
// relaunch properties rather than anything Scout or its installer writes. Start then lists
// Scout under its AppUserModelID, but opening it does nothing. Only such links are repaired:
// a link with any target, or without Scout's AppUserModelID, is never touched.
internal static class ShortcutRepair
{
    internal const string AppIdentity="Scout.Desktop";
    [ComImport,Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]interface IPropertyStore
    {
        [PreserveSig]int GetCount(out uint count);
        [PreserveSig]int GetAt(uint index,out PropertyKey key);
        [PreserveSig]int GetValue(ref PropertyKey key,out PropertyValue value);
    }
    [StructLayout(LayoutKind.Sequential)]struct PropertyKey{public Guid Format;public uint Id;}
    [StructLayout(LayoutKind.Explicit,Size=24)]struct PropertyValue{[FieldOffset(0)]public ushort Type;[FieldOffset(8)]public IntPtr Text;}
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]static extern int SHGetPropertyStoreFromParsingName(string path,IntPtr context,uint flags,ref Guid iid,[MarshalAs(UnmanagedType.Interface)]out IPropertyStore store);
    [DllImport("ole32.dll")]static extern int PropVariantClear(ref PropertyValue value);

    /// <summary>System.AppUserModel.ID stored in the shortcut, or null.</summary>
    internal static string? ReadAppId(string shortcut)
    {
        var iid=typeof(IPropertyStore).GUID;
        if(SHGetPropertyStoreFromParsingName(shortcut,IntPtr.Zero,0,ref iid,out var store)!=0)return null;
        try
        {
            var key=new PropertyKey{Format=new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),Id=5};
            if(store.GetValue(ref key,out var value)!=0)return null;
            try{return value.Type==31&&value.Text!=IntPtr.Zero?Marshal.PtrToStringUni(value.Text):null;}
            finally{PropVariantClear(ref value);}
        }
        finally{Marshal.ReleaseComObject(store);}
    }

    /// <summary>Points a targetless Scout shortcut at <paramref name="executable"/>. Returns true when it was repaired.</summary>
    internal static bool Repair(string shortcut,string executable)
    {
        if(!File.Exists(executable)||!File.Exists(shortcut))return false;
        object? shell=null,link=null;
        try
        {
            shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);link=((dynamic)shell!).CreateShortcut(shortcut);dynamic value=link!;
            if(((string)value.TargetPath).Length>0||!string.Equals(ReadAppId(shortcut),AppIdentity,StringComparison.Ordinal))return false;
            value.TargetPath=executable;value.WorkingDirectory=Path.GetDirectoryName(executable)!;value.Save();
            ShortcutMetadata.Invalidate(shortcut);return true;
        }
        finally{if(link is not null)Marshal.ReleaseComObject(link);if(shell is not null)Marshal.ReleaseComObject(shell);}
    }
}
