// Mide desde fuera lo que tarda Scout en abrirse, con un perfil aparte.
// Uso: apertura <pasadas> <etiqueta=ruta de Scout.exe[|VARIABLE=valor]>...
// Cada pasada arranca Scout oculto, como al iniciar sesión, y mide: la primera apertura, la primera
// letra, la segunda apertura y la que sigue a vaciar su memoria de trabajo.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

int passes = int.Parse(args[0]);
bool real = args.Contains("--espera-real");
var variants = args.Skip(1).Where(a => a.Contains('=')).Select(a =>
{
    var parts = a.Split('|');
    int cut = parts[0].IndexOf('=');
    return (Label: parts[0][..cut], Exe: Path.GetFullPath(parts[0][(cut + 1)..]), Env: parts.Skip(1).ToArray());
}).ToArray();
var all = new Dictionary<(string Variant, string Step), List<double[]>>();

for (int pass = 0; pass < passes; pass++)
    foreach (var v in pass % 2 == 0 ? variants : variants.Reverse())
        Run(v.Label, v.Exe, v.Env);

Console.WriteLine();
Console.WriteLine($"{"variante",-14}{"paso",-22}{"n",3}{"visible",10}{"bloqueo",10}{"suma>16",10}{"MB",8}   (medianas, ms)");
foreach (var g in all)
    Console.WriteLine($"{g.Key.Variant,-14}{g.Key.Step,-22}{g.Value.Count,3}{Med(g.Value, 0),10:F0}{Med(g.Value, 1),10:F0}{Med(g.Value, 2),10:F0}{Med(g.Value, 3),8:F0}");
return 0;

static double Med(List<double[]> rows, int i) { var s = rows.Select(r => r[i]).Order().ToArray(); return s[s.Length / 2]; }

void Run(string label, string exe, string[] env)
{
    string profile = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "scout-apertura-" + Guid.NewGuid().ToString("N")[..8]));
    Directory.CreateDirectory(profile);
    File.WriteAllText(Path.Combine(profile, "settings.json"), """{"UseWindowsKey":false,"OnboardingCompleted":true,"LastSeenVersion":"0.14.0","SemanticEnabled":false,"Roots":[]}""");
    string name = @"Local\Scout.Desktop.v01." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile.ToUpperInvariant())));
    var start = new ProcessStartInfo(exe) { UseShellExecute = false };
    foreach (string a in new[] { "--data-directory", profile, "--background" }) start.ArgumentList.Add(a);
    foreach (string e in env) { var kv = e.Split('=', 2); start.Environment[kv[0]] = kv[1]; }
    using var scout = Process.Start(start)!;
    try
    {
        var launched = Stopwatch.StartNew();
        IntPtr window = IntPtr.Zero;
        while (window == IntPtr.Zero && launched.ElapsedMilliseconds < 30000) { Thread.Sleep(20); window = Main(scout.Id); }
        if (window == IntPtr.Zero) throw new("sin ventana");
        Add(label, "arranque oculto", [launched.ElapsedMilliseconds, 0, 0, Memory(scout)]);
        // En reposo: ya leyó las aplicaciones y preparó lo que prepare oculto.
        Thread.Sleep(real ? 85000 : 9000);
        using var activate = EventWaitHandle.OpenExisting(name + ".Activate");
        if (!real) Trim(scout);
        Add(label, real ? "1a tras 85 s" : "1a, memoria vaciada", Watch(scout, window, () => activate.Set(), 2500));
        Add(label, "primera letra", Watch(scout, window, () => Key('C'), 2500));
        Key((char)0x08);
        Thread.Sleep(700);
        Hide(window);
        Add(label, "2a", Watch(scout, window, () => activate.Set(), 1500));
        Hide(window);
        Trim(scout);
        Add(label, "3a, memoria vaciada", Watch(scout, window, () => activate.Set(), 1500));
        Hide(window);
        Add(label, "4a", Watch(scout, window, () => activate.Set(), 1500));
    }
    catch (Exception error) { Console.WriteLine($"{label}: {error.Message}"); }
    finally
    {
        using (var exit = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, ArgumentList = { "--data-directory", profile, "--exit" } })!) exit.WaitForExit(20000);
        if (!scout.WaitForExit(20000)) scout.Kill(true);
        try { Directory.Delete(profile, true); } catch { }
    }
}

void Add(string label, string step, double[] row)
{
    if (!all.TryGetValue((label, step), out var rows)) all[(label, step)] = rows = [];
    rows.Add(row);
    Console.WriteLine($"{label,-14}{step,-22}{row[0],8:F0}{row[1],8:F0}{row[2],8:F0}{row[3],8:F0}");
}

// Un mensaje vacío solo vuelve cuando la interfaz termina lo que tiene entre manos: lo que tarda es el tirón.
static double[] Watch(Process scout, IntPtr window, Action act, int milliseconds)
{
    var clock = Stopwatch.StartNew();
    double visible = -1, longest = 0, sum = 0;
    act();
    while (clock.ElapsedMilliseconds < milliseconds)
    {
        double before = clock.Elapsed.TotalMilliseconds;
        SendMessageTimeoutW(window, 0, 0, 0, 0, 10000, out _);
        double took = clock.Elapsed.TotalMilliseconds - before;
        if (visible < 0 && IsWindowVisible(window)) visible = clock.Elapsed.TotalMilliseconds;
        longest = Math.Max(longest, took);
        if (took > 16) sum += took;
        Thread.Sleep(1);
    }
    return [visible, longest, sum, Memory(scout)];
}

static void Hide(IntPtr window) { PostMessageW(window, 0x10, 0, 0); Thread.Sleep(1800); }
static double Memory(Process p) { p.Refresh(); return p.WorkingSet64 / 1048576.0; }
static void Trim(Process p) { SetProcessWorkingSetSize(p.Handle, -1, -1); Thread.Sleep(1500); }

static IntPtr Main(int pid)
{
    IntPtr found = IntPtr.Zero;
    EnumWindows((h, _) =>
    {
        GetWindowThreadProcessId(h, out int owner);
        if (owner != pid) return true;
        var title = new StringBuilder(64); GetWindowTextW(h, title, 64);
        var kind = new StringBuilder(128); GetClassNameW(h, kind, 128);
        if (title.ToString() != "Scout" || !kind.ToString().StartsWith("HwndWrapper")) return true;
        found = h; return false;
    }, 0);
    return found;
}

static unsafe void Key(char key)
{
    var inputs = stackalloc INPUT[2];
    inputs[0] = new INPUT { type = 1, vk = key };
    inputs[1] = new INPUT { type = 1, vk = key, flags = 2 };
    SendInput(2, inputs, sizeof(INPUT));
}

[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint SendMessageTimeoutW(nint h, uint m, nint w, nint l, uint flags, uint timeout, out nint result);
[DllImport("user32.dll")] static extern bool PostMessageW(nint h, uint m, nint w, nint l);
[DllImport("user32.dll")] static extern bool IsWindowVisible(nint h);
[DllImport("user32.dll")] static extern bool EnumWindows(Each each, nint l);
[DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h, out int pid);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(nint h, StringBuilder text, int max);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(nint h, StringBuilder text, int max);
[DllImport("user32.dll")] static extern unsafe uint SendInput(uint n, INPUT* inputs, int size);
[DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(nint p, nint min, nint max);
delegate bool Each(nint h, nint l);
[StructLayout(LayoutKind.Explicit, Size = 40)] struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public ushort vk; [FieldOffset(12)] public uint flags; }
