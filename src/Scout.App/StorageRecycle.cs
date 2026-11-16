using System;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Scout.Core;

namespace Scout;
/// <summary>Windows Recycle Bin only. No recursive delete, elevation or
/// permanent-delete fallback. A per-item sink vetoes changed/unrecyclable files.</summary>
internal static class StorageRecycle
{
    [StructLayout(LayoutKind.Sequential)]struct BinInfo{public uint Size;public long Bytes,Items;}
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,EntryPoint="SHQueryRecycleBinW")]static extern int QueryBin(string root,ref BinInfo info);
    internal static (long Bytes,int Items)? Usage(string root)
    {
        var info=new BinInfo{Size=(uint)Marshal.SizeOf<BinInfo>()};
        return QueryBin(root,ref info)==0&&info.Bytes>=0&&info.Items>=0?(info.Bytes,(int)Math.Min(info.Items,int.MaxValue)):null;
    }
    internal static void OpenBin()
    {
        var info=Launcher.OpenInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"));
        info.ArgumentList.Add("shell:RecycleBinFolder");
        Launcher.Start(info)?.Dispose();
    }
    internal static bool Move(StorageCleanupCandidate candidate,StorageCleanupPolicy policy,IntPtr owner=default)
    {
        if(!policy.Unchanged(candidate))return false;
        IFileOperation? operation=null;IShellItem? item=null;
        try
        {
            var iid=typeof(IShellItem).GUID;Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(candidate.Path,IntPtr.Zero,ref iid,out item));
            operation=(IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"),true)!)!;
            if(owner!=IntPtr.Zero)operation.SetOwnerWindow(owner);
            operation.SetOperationFlags(0x20000000|0x00080000|0x00100000|0x0400|0x1000|0x2000|0x0010|0x4000|0x0004);
            var sink=new RecycleSink(candidate,policy);operation.DeleteItem(item,sink);operation.PerformOperations();operation.GetAnyOperationsAborted(out bool aborted);
            GC.KeepAlive(sink);return !aborted&&sink.Recycled&&!File.Exists(candidate.Path);
        }
        catch(Exception error) when(error is COMException or IOException or UnauthorizedAccessException){return false;}
        finally{if(item is not null)Marshal.ReleaseComObject(item);if(operation is not null)Marshal.ReleaseComObject(operation);}
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,PreserveSig=true)]static extern int SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,[MarshalAs(UnmanagedType.Interface)]out IShellItem item);
    static string ShellPath(IShellItem item){item.GetDisplayName(0x80058000,out var value);try{return Marshal.PtrToStringUni(value)??"";}finally{Marshal.FreeCoTaskMem(value);}}

    [ComVisible(true),ClassInterface(ClassInterfaceType.None)]sealed class RecycleSink(StorageCleanupCandidate candidate,StorageCleanupPolicy policy):IFileOperationProgressSink
    {
        internal bool Recycled;
        public int PreDeleteItem(uint flags,IShellItem item)
        {
            try
            {
                if((flags&0x80)==0||!string.Equals(ShellPath(item),candidate.Path,StringComparison.OrdinalIgnoreCase)||!policy.Unchanged(candidate))return unchecked((int)0x80004004);
                // In-use files are skipped rather than forcing sharing/closing apps.
                using var exclusive=new FileStream(candidate.Path,FileMode.Open,FileAccess.Read,FileShare.None);
                return 0;
            }
            catch{return unchecked((int)0x80004004);}
        }
        public int PostDeleteItem(uint flags,IShellItem item,int result,IShellItem? recycled){Recycled=result>=0&&recycled is not null;return 0;}
        public int StartOperations()=>0;public int FinishOperations(int result)=>0;
        public int PreRenameItem(uint flags,IShellItem item,string name)=>unchecked((int)0x80004004);
        public int PostRenameItem(uint flags,IShellItem item,string name,int result,IShellItem? created)=>0;
        public int PreMoveItem(uint flags,IShellItem item,IShellItem destination,string name)=>unchecked((int)0x80004004);
        public int PostMoveItem(uint flags,IShellItem item,IShellItem destination,string name,int result,IShellItem? created)=>0;
        public int PreCopyItem(uint flags,IShellItem item,IShellItem destination,string name)=>unchecked((int)0x80004004);
        public int PostCopyItem(uint flags,IShellItem item,IShellItem destination,string name,int result,IShellItem? created)=>0;
        public int PreNewItem(uint flags,IShellItem destination,string name)=>unchecked((int)0x80004004);
        public int PostNewItem(uint flags,IShellItem destination,string name,string template,uint attributes,int result,IShellItem? created)=>0;
        public int UpdateProgress(uint total,uint done)=>0;public int ResetTimer()=>0;public int PauseTimer()=>0;public int ResumeTimer()=>0;
    }
    [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]internal interface IShellItem
    {
        void BindToHandler(IntPtr context,ref Guid handler,ref Guid iid,out IntPtr result);void GetParent(out IShellItem parent);
        void GetDisplayName(uint kind,out IntPtr name);void GetAttributes(uint mask,out uint attributes);void Compare(IShellItem other,uint hint,out int order);
    }
    [ComImport,Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]interface IFileOperation
    {
        void Advise(IFileOperationProgressSink sink,out uint cookie);void Unadvise(uint cookie);void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)]string message);void SetProgressDialog(IntPtr dialog);void SetProperties(IntPtr properties);void SetOwnerWindow(IntPtr owner);
        void ApplyPropertiesToItem(IShellItem item);void ApplyPropertiesToItems([MarshalAs(UnmanagedType.IUnknown)]object items);
        void RenameItem(IShellItem item,[MarshalAs(UnmanagedType.LPWStr)]string name,IFileOperationProgressSink sink);void RenameItems([MarshalAs(UnmanagedType.IUnknown)]object items,[MarshalAs(UnmanagedType.LPWStr)]string name);
        void MoveItem(IShellItem item,IShellItem destination,[MarshalAs(UnmanagedType.LPWStr)]string? name,IFileOperationProgressSink sink);void MoveItems([MarshalAs(UnmanagedType.IUnknown)]object items,IShellItem destination);
        void CopyItem(IShellItem item,IShellItem destination,[MarshalAs(UnmanagedType.LPWStr)]string? name,IFileOperationProgressSink sink);void CopyItems([MarshalAs(UnmanagedType.IUnknown)]object items,IShellItem destination);
        void DeleteItem(IShellItem item,IFileOperationProgressSink sink);void DeleteItems([MarshalAs(UnmanagedType.IUnknown)]object items);
        void NewItem(IShellItem destination,uint attributes,[MarshalAs(UnmanagedType.LPWStr)]string name,[MarshalAs(UnmanagedType.LPWStr)]string template,IFileOperationProgressSink sink);
        void PerformOperations();void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)]out bool aborted);
    }
    [ComVisible(true),Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]internal interface IFileOperationProgressSink
    {
        [PreserveSig]int StartOperations();[PreserveSig]int FinishOperations(int result);
        [PreserveSig]int PreRenameItem(uint flags,IShellItem item,[MarshalAs(UnmanagedType.LPWStr)]string name);[PreserveSig]int PostRenameItem(uint flags,IShellItem item,[MarshalAs(UnmanagedType.LPWStr)]string name,int result,IShellItem? created);
        [PreserveSig]int PreMoveItem(uint flags,IShellItem item,IShellItem destination,[MarshalAs(UnmanagedType.LPWStr)]string name);[PreserveSig]int PostMoveItem(uint flags,IShellItem item,IShellItem destination,[MarshalAs(UnmanagedType.LPWStr)]string name,int result,IShellItem? created);
        [PreserveSig]int PreCopyItem(uint flags,IShellItem item,IShellItem destination,[MarshalAs(UnmanagedType.LPWStr)]string name);[PreserveSig]int PostCopyItem(uint flags,IShellItem item,IShellItem destination,[MarshalAs(UnmanagedType.LPWStr)]string name,int result,IShellItem? created);
        [PreserveSig]int PreDeleteItem(uint flags,IShellItem item);[PreserveSig]int PostDeleteItem(uint flags,IShellItem item,int result,IShellItem? recycled);
        [PreserveSig]int PreNewItem(uint flags,IShellItem destination,[MarshalAs(UnmanagedType.LPWStr)]string name);[PreserveSig]int PostNewItem(uint flags,IShellItem destination,[MarshalAs(UnmanagedType.LPWStr)]string name,[MarshalAs(UnmanagedType.LPWStr)]string template,uint attributes,int result,IShellItem? created);
        [PreserveSig]int UpdateProgress(uint total,uint done);[PreserveSig]int ResetTimer();[PreserveSig]int PauseTimer();[PreserveSig]int ResumeTimer();
    }
}
