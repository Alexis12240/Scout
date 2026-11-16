using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scout.Core;
namespace Scout;
internal sealed class ResultItem
{
    public Hit Hit { get; }
    public string Title=>Hit.Title;
    public string Kind=>Hit.Kind=="App" ? "Aplicación" : Hit.Kind=="Sistema" ? "Comando" : Hit.Kind;
    public string Group { get; }
    public string Subtitle { get; }
    public string Glyph { get; }
    public string IconBackground { get; }
    public ImageSource? Icon { get; }
    public CommandSpec? Command { get; }
    public ResultItem(Hit hit,string group,CommandSpec? command=null)
    {
        Hit=hit;Group=group;Command=command;
        Subtitle=command?.Category ?? (hit.Kind=="Archivo" ? hit.Project+" · "+hit.Preview.Replace('\n',' ').Replace('\r',' ') : hit.Kind=="Web" ? "Google" : "");
        Glyph=command?.Glyph ?? (hit.Kind=="Archivo" ? "\uE8A5" : hit.Kind=="Web" ? "\uE774" : "\uE71D");
        IconBackground=hit.Kind=="App" ? "#323437" : hit.Kind=="Web" ? "#2A3B37" : "#34343A";
        if(hit.Kind=="App" || hit.Kind=="Archivo")Icon=FileIcons.Get(hit.Path);
    }
}
internal static class FileIcons
{
    static readonly Dictionary<string,ImageSource?> cache=new(StringComparer.OrdinalIgnoreCase);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct ShellInfo
    { public IntPtr Icon; public int Index; public uint Attributes; [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string DisplayName; [MarshalAs(UnmanagedType.ByValTStr,SizeConst=80)] public string TypeName; }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SHGetFileInfo(string path,uint attributes,out ShellInfo info,uint size,uint flags);
    internal static ImageSource? Get(string path)
    {
        var isApp=path.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase) || path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase);
        var key=isApp ? path : System.IO.Path.GetExtension(path);
        if(cache.TryGetValue(key,out var icon))return icon;
        icon=null;
        try
        {
            var result=SHGetFileInfo(path,0,out var info,(uint)Marshal.SizeOf<ShellInfo>(),0x100|0x1);
            if(result!=IntPtr.Zero && info.Icon!=IntPtr.Zero)
            { try { icon=Imaging.CreateBitmapSourceFromHIcon(info.Icon,Int32Rect.Empty,BitmapSizeOptions.FromWidthAndHeight(24,24));icon.Freeze(); } finally { Native.DestroyIcon(info.Icon); } }
        }
        catch { }
        if(cache.Count<1000)cache[key]=icon;return icon;
    }
}
