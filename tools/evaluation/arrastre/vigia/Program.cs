using System.Runtime.InteropServices;using System.Windows.Forms;
// Anota solo la hora de la ultima entrada fisica (raton, panel tactil o teclado). Nunca lee que tecla fue. Se cierra solo a los N minutos.
class V:NativeWindow
{
    [StructLayout(LayoutKind.Sequential)]struct D{public ushort Page,Usage;public uint Flags;public IntPtr W;}
    [StructLayout(LayoutKind.Sequential)]struct H{public uint Type,Size;public IntPtr Device,W;}
    [DllImport("user32.dll")]static extern bool RegisterRawInputDevices(D[] d,uint n,uint s);
    [DllImport("user32.dll")]static extern uint GetRawInputData(IntPtr h,uint c,out H d,ref uint s,uint hs);
    static string file;static long last;static int real,fake;
    V(){CreateHandle(new CreateParams());uint s=(uint)Marshal.SizeOf<D>();var ok=RegisterRawInputDevices([new(){Page=1,Usage=2,Flags=0x100,W=Handle},new(){Page=1,Usage=6,Flags=0x100,W=Handle}],2,s);Save(ok?"listo":"ERROR");}
    static void Save(string s){try{File.WriteAllText(file,$"{last} {real} {fake} {s}");}catch{}}
    protected override void WndProc(ref Message m)
    {
        // Solo la cabecera: que dispositivo fue. La entrada simulada no tiene dispositivo.
        if(m.Msg==0xFF){uint z=(uint)Marshal.SizeOf<H>();if(GetRawInputData(m.LParam,0x10000005,out var h,ref z,z)!=uint.MaxValue){if(h.Device!=IntPtr.Zero){last=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();real++;}else fake++;}}
        base.WndProc(ref m);
    }
    [STAThread]static void Main(string[] a){file=a[0];_=new V();var t=new System.Windows.Forms.Timer{Interval=200};var end=DateTime.UtcNow.AddMinutes(int.Parse(a[1]));t.Tick+=(_,_)=>{Save("listo");if(DateTime.UtcNow>end)Application.Exit();};t.Start();Application.Run();}
}
