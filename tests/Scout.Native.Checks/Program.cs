using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using Scout.Core;

int count=0;
void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS "+label);count++;}
var root=Path.Combine(Environment.CurrentDirectory,".evaluation","native-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var file=Path.Combine(root,"identidad-ñ-測試.txt");File.WriteAllText(file,"SCOUT fixture identity");
if(args.Contains("--expect-managed"))
{
    Check(FileIdentityBackend.Name=="Managed Win32 fallback","missing Rust library selects managed fallback");
    using var handle=File.OpenHandle(file);
    Check(FileIdentity.Read(handle)==FileIdentity.ReadManaged(handle)&&FileIdentity.Read(handle) is not null,"managed fallback reads same authorized handle");
    Check(FileIdentityBackend.RustReads==0,"missing library never claims Rust execution");
    Console.WriteLine($"{count} checks passed; fallback fixture={root}");return;
}
Check(FileIdentityBackend.Name=="Rust Win32 identity ABI 1","Rust library and ABI loaded");
var initial=FileIdentity.Read(file);
Check(initial is not null,"Rust path observation succeeds with Unicode filename");
using(var handle=File.OpenHandle(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
{
    Check(FileIdentity.Read(handle)==FileIdentity.ReadManaged(handle),"Rust and legacy Win32 agree on every field of same handle");
    var read=FileIdentity.Read(handle)!;
    Check(read.Bytes==new FileInfo(file).Length&&read.Stamp==File.GetLastWriteTimeUtc(file).Ticks,"byte length and timestamp agree with filesystem");
    var renamed=Path.Combine(root,"moved.txt");File.Move(file,renamed);file=renamed;
    Check(FileIdentity.Read(handle)==FileIdentity.Read(file),"open handle and renamed path retain the same identity");
    Check(FileIdentity.Read(file)==initial,"rename retains physical identity and metadata");
}
using(var invalid=new SafeFileHandle(new IntPtr(-1),false))Check(FileIdentity.Read(invalid) is null,"invalid handle returns no identity");
var closed=File.OpenHandle(file);closed.Dispose();Check(FileIdentity.Read(closed) is null,"closed handle is rejected before native call");
Check(FileIdentity.Read(Path.Combine(root,"missing.txt")) is null,"missing path returns no identity");
Parallel.For(0,64,_=>{if(FileIdentity.Read(file)!=initial)throw new Exception("parallel identity mismatch");});
Check(FileIdentityBackend.RustReads>=69,"actual Rust dispatch observed under concurrent reads");
var copy=Path.Combine(root,"copy.txt");File.Copy(file,copy);
Check(FileIdentity.Read(copy)!.NativeId!=initial!.NativeId,"byte-identical copy retains distinct native identity");
var replacement=Path.Combine(root,"replacement.txt");File.WriteAllText(replacement,"SCOUT fixture identity");
File.SetLastWriteTimeUtc(replacement,File.GetLastWriteTimeUtc(file));File.Move(replacement,file,true);
Check(FileIdentity.Read(file)!.NativeId!=initial.NativeId,"same-size same-date replacement changes identity");
Native.Output output=default;
Check(Native.Read(IntPtr.Zero,out output,48)==1&&output==default,"ABI rejects null handle and clears output");
Check(Native.Read(new IntPtr(-1),out output,48)==1,"ABI rejects invalid handle");
Check(Native.Read(IntPtr.Zero,out output,1)==1,"ABI rejects wrong output size");
Console.WriteLine($"{count} checks passed; backend={FileIdentityBackend.Name}; Rust reads={FileIdentityBackend.RustReads}; fixture={root}");
static class Native
{
    [StructLayout(LayoutKind.Sequential)]public record struct Output(ulong Volume,ulong Low,ulong High,ulong Created,ulong Written,ulong Bytes);
    [DllImport("scout_identity.dll",EntryPoint="scout_identity_read",CallingConvention=CallingConvention.Cdecl)]
    public static extern int Read(IntPtr handle,out Output output,uint size);
}
