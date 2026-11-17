#nullable enable
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Threading.Tasks;

namespace Scout.Setup;

/// <summary>Scout's own Start menu entry. The installer used to create only the
/// desktop shortcut; Windows then synthesized a Start entry from Scout's relaunch
/// identity, and after the 11-nov reinstall that entry had no target, so clicking
/// Scout in Start did nothing. Writing a proper shortcut (target, icon and the same
/// AppUserModelID the app sets, "Scout.Desktop") gives Windows the real entry.
/// A Start shortcut is the standard install surface, so it does not depend on the
/// desktop-shortcut choice.</summary>
internal static class StartMenuShortcut
{
    internal const string AppUserModelId="Scout.Desktop";
    internal static string DefaultDirectory=>Environment.GetFolderPath(Environment.SpecialFolder.Programs);

    internal static Task CreateAsync(string destination,bool ntfsAttempted,string? directory=null)
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{try{Create(destination,ntfsAttempted,directory??DefaultDirectory);done.SetResult();}catch(Exception error){done.SetException(error);}})
        {IsBackground=true,Name="Scout Start menu shortcut"};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();return done.Task;
    }

    static void Create(string destination,bool ntfsAttempted,string directory)
    {
        string executable=Path.Combine(destination,"Scout.exe"),path=Path.Combine(directory,"Scout.lnk");
        Directory.CreateDirectory(directory);
        if(File.Exists(path))
        {
            string target=ReadTarget(path);
            // Keep an entry the user pointed elsewhere; replace ours or a targetless one.
            if(target.Length>0&&!string.Equals(Path.GetFullPath(target),Path.GetFullPath(executable),StringComparison.OrdinalIgnoreCase))return;
        }
        string temporary=Path.Combine(directory,".scout-start-"+Guid.NewGuid().ToString("N")+".lnk");
        try
        {
            var link=(IShellLinkW)(object)new ShellLink();
            try
            {
                link.SetPath(executable);link.SetArguments(ntfsAttempted?"--ntfs-preparation-attempted":"");
                link.SetWorkingDirectory(destination);link.SetDescription("Scout — búsqueda local");link.SetIconLocation(executable,0);
                var store=(IPropertyStore)link;var key=AppUserModelIdKey;var value=PropVariant.FromString(AppUserModelId);
                try{store.SetValue(ref key,ref value);store.Commit();}finally{value.Clear();}
                ((IPersistFile)link).Save(temporary,true);
            }
            finally{Marshal.FinalReleaseComObject(link);}
            File.Move(temporary,path,true);
        }
        finally{if(File.Exists(temporary))File.Delete(temporary);}
    }

    /// <summary>The shortcut target, or empty when it has none.</summary>
    internal static string ReadTarget(string path)
    {
        var link=(IShellLinkW)(object)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(path,0);
            var buffer=new char[1024];link.GetPath(buffer,buffer.Length,IntPtr.Zero,0);
            return new string(buffer).TrimEnd('\0');
        }
        finally{Marshal.FinalReleaseComObject(link);}
    }

    /// <summary>The shortcut's AppUserModelID, or empty when it has none.</summary>
    internal static string ReadAppUserModelId(string path)
    {
        var link=(IShellLinkW)(object)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(path,0);
            var key=AppUserModelIdKey;((IPropertyStore)link).GetValue(ref key,out var value);
            try{return value.Text;}finally{value.Clear();}
        }
        finally{Marshal.FinalReleaseComObject(link);}
    }

    static PropertyKey AppUserModelIdKey=>new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),5);

    [ComImport,Guid("00021401-0000-0000-C000-000000000046")] sealed class ShellLink{}
    [ComImport,InterfaceType(ComInterfaceType.InterfaceIsIUnknown),Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW
    {
        void GetPath([Out,MarshalAs(UnmanagedType.LPArray)] char[] file,int cch,IntPtr findData,uint flags);
        void GetIDList(out IntPtr idl);void SetIDList(IntPtr idl);
        void GetDescription([Out,MarshalAs(UnmanagedType.LPArray)] char[] name,int cch);void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out,MarshalAs(UnmanagedType.LPArray)] char[] dir,int cch);void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out,MarshalAs(UnmanagedType.LPArray)] char[] args,int cch);void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);void SetHotkey(short hotkey);
        void GetShowCmd(out int show);void SetShowCmd(int show);
        void GetIconLocation([Out,MarshalAs(UnmanagedType.LPArray)] char[] path,int cch,out int index);void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path,int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path,uint reserved);
        void Resolve(IntPtr hwnd,uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
    [StructLayout(LayoutKind.Sequential,Pack=4)] readonly struct PropertyKey(Guid format,uint id){public readonly Guid Format=format;public readonly uint Id=id;}
    [ComImport,InterfaceType(ComInterfaceType.InterfaceIsIUnknown),Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    interface IPropertyStore
    {
        void GetCount(out uint count);void GetAt(uint index,out PropertyKey key);
        void GetValue(ref PropertyKey key,out PropVariant value);void SetValue(ref PropertyKey key,ref PropVariant value);void Commit();
    }
    [StructLayout(LayoutKind.Explicit)] struct PropVariant
    {
        // PROPVARIANT is 24 bytes on x64; the tail is reserved for larger variants.
        [FieldOffset(0)] ushort type;[FieldOffset(8)] IntPtr pointer;[FieldOffset(16)] IntPtr reserved;
        internal static PropVariant FromString(string value)=>new(){type=31/*VT_LPWSTR*/,pointer=Marshal.StringToCoTaskMemUni(value)};
        internal readonly string Text=>type==31&&pointer!=IntPtr.Zero?Marshal.PtrToStringUni(pointer)??"":"";
        internal void Clear(){if(pointer!=IntPtr.Zero)Marshal.FreeCoTaskMem(pointer);pointer=IntPtr.Zero;type=0;}
    }
}
