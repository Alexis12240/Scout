using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Windows;
using System.Threading.Tasks;
using System.Windows.Interop;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    internal const string AppIdentity="Scout.Desktop";
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]internal static extern int SetCurrentProcessExplicitAppUserModelID(string id);
    [DllImport("shell32.dll")]static extern int SHGetPropertyStoreForWindow(IntPtr hwnd,ref Guid iid,[MarshalAs(UnmanagedType.Interface)]out IPropertyStore store);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]static extern int SHGetPropertyStoreFromParsingName(string path,IntPtr context,uint flags,ref Guid iid,[MarshalAs(UnmanagedType.Interface)]out IPropertyStore store);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]static extern void SHChangeNotify(uint change,uint flags,string? item1,IntPtr item2);
    [DllImport("user32.dll")]static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);
    [DllImport("ole32.dll")]static extern int PropVariantClear(ref PropertyValue value);
    [StructLayout(LayoutKind.Sequential)]struct PropertyKey{public Guid Format;public uint Id;public PropertyKey(uint id){Format=new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");Id=id;}}
    [StructLayout(LayoutKind.Explicit,Size=24)]struct PropertyValue{[FieldOffset(0)]public ushort Type;[FieldOffset(8)]public IntPtr Text;}
    [ComImport,Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]interface IPropertyStore
    {
        [PreserveSig]int GetCount(out uint count);
        [PreserveSig]int GetAt(uint index,out PropertyKey key);
        [PreserveSig]int GetValue(ref PropertyKey key,out PropertyValue value);
        [PreserveSig]int SetValue(ref PropertyKey key,ref PropertyValue value);
        [PreserveSig]int Commit();
    }
    static void SetProperty(IPropertyStore store,uint id,string text)
    {
        var key=new PropertyKey(id);var value=new PropertyValue{Type=31,Text=Marshal.StringToCoTaskMemUni(text)};
        try{Marshal.ThrowExceptionForHR(store.SetValue(ref key,ref value));}finally{PropVariantClear(ref value);}
    }
    System.Drawing.Icon? shellSmall,shellLarge;
    string shellIdentityStatus="Pendiente";
    void UpdateShellIdentity(string asset)
    {
        try
        {
            var directory=Path.Combine(ScoutSettings.DataDirectory,"brand");Directory.CreateDirectory(directory);
            var basename=asset[(asset.LastIndexOf('/')+1)..];
            using var resource=Application.GetResourceStream(new Uri(asset+".ico"))!.Stream;using var bytes=new MemoryStream();resource.CopyTo(bytes);var data=bytes.ToArray();
            var fingerprint=Convert.ToHexString(SHA256.HashData(data))[..12];var iconPath=Path.Combine(directory,basename+"-"+fingerprint+".ico");
            if(!File.Exists(iconPath))File.WriteAllBytes(iconPath,data);
            if(source is null)return;
            var small=new System.Drawing.Icon(iconPath,32,32);var large=new System.Drawing.Icon(iconPath,256,256);
            foreach(Window window in Application.Current.Windows)
            {
                var hwnd=new WindowInteropHelper(window).Handle;if(hwnd==IntPtr.Zero)continue;
                SendMessage(hwnd,0x0080,IntPtr.Zero,small.Handle);SendMessage(hwnd,0x0080,new IntPtr(1),large.Handle);
            }
            var oldSmall=shellSmall;var oldLarge=shellLarge;shellSmall=small;shellLarge=large;oldSmall?.Dispose();oldLarge?.Dispose();
            var iid=typeof(IPropertyStore).GUID;Marshal.ThrowExceptionForHR(SHGetPropertyStoreForWindow(source.Handle,ref iid,out var props));
            // Shell reads relaunch metadata when the explicit identity is assigned.
            try{SetProperty(props,2,"\""+Environment.ProcessPath+"\"");SetProperty(props,4,"Scout");SetProperty(props,3,iconPath+",0");SetProperty(props,5,AppIdentity);Marshal.ThrowExceptionForHR(props.Commit());}finally{Marshal.ReleaseComObject(props);}
            QueueShortcutRefresh(iconPath);

        }
        catch(Exception ex){shellIdentityStatus="No se actualizaron todas las superficies: "+ex.Message;}
    }
    string queuedIconPath="";
    void QueueShortcutRefresh(string iconPath)
    {
        // An alternate profile must not rewrite shortcuts of the installed profile.
        if(ScoutSettings.UsesCustomDataDirectory)return;
        if(queuedIconPath==iconPath)return;queuedIconPath=iconPath;
        _ = RefreshShortcutsAsync(iconPath);
    }
    async Task RefreshShortcutsAsync(string iconPath)
    {
        try{var status=await Task.Run(()=>RefreshShortcutLinks(iconPath));if(!exiting)shellIdentityStatus=status;}
        catch(Exception ex){if(!exiting)shellIdentityStatus="Accesos pendientes: "+ex.Message;}
    }
    string RefreshShortcutLinks(string iconPath)
    {
        var iid=typeof(IPropertyStore).GUID;
        int changed=0;
            var roots=new[]{Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),Environment.GetFolderPath(Environment.SpecialFolder.Programs),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),@"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar")};
            foreach(var root in roots.Where(Directory.Exists))
            foreach(var shortcut in Directory.EnumerateFiles(root,"*.lnk"))
            {
                var installed=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Scout","Scout.exe");
                // A Scout shortcut without a target is listed in Start but does not open; point it at the installed Scout.
                if(ShortcutRepair.Repair(shortcut,installed))changed++;
                string target=ShortcutMetadata.Read(shortcut).Target;
                if(!target.Equals(Environment.ProcessPath,StringComparison.OrdinalIgnoreCase)&&!target.Equals(installed,StringComparison.OrdinalIgnoreCase))continue;
                object? shell=null,link=null;
                try
                {
                    shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);link=((dynamic)shell!).CreateShortcut(shortcut);
                    if(!string.Equals((string)((dynamic)link).IconLocation,iconPath+",0",StringComparison.OrdinalIgnoreCase))
                    {
                        var backupDirectory=Path.Combine(ScoutSettings.DataDirectory,"brand","shortcut-backups");Directory.CreateDirectory(backupDirectory);
                        var key=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(shortcut)))[..16];
                        var backup=Path.Combine(backupDirectory,key+".lnk");if(!File.Exists(backup))File.Copy(shortcut,backup);
                        ((dynamic)link).IconLocation=iconPath+",0";((dynamic)link).Save();
                    }
                    if(SHGetPropertyStoreFromParsingName(shortcut,IntPtr.Zero,2,ref iid,out var linkProps)==0){try{SetProperty(linkProps,5,AppIdentity);linkProps.Commit();}finally{Marshal.ReleaseComObject(linkProps);}}
                    SHChangeNotify(0x2000,0x1005,shortcut,IntPtr.Zero);changed++;
                }
                finally{if(link is not null)Marshal.ReleaseComObject(link);if(shell is not null)Marshal.ReleaseComObject(shell);}
            }
            SHChangeNotify(0x08000000,0,null,IntPtr.Zero);return $"Ventana, bandeja y propiedades de tarea actualizadas; {changed} accesos revisados. Caché anclada: verificar en Windows.";
    }

}
