using System.Xml.Linq;
using Scout;
using Scout.Core;

int passed = 0;
void Check(bool ok, string name)
{
    if (!ok)
    {
        throw new Exception("FAIL: " + name);
    }
    passed++;
    Console.WriteLine("PASS " + name);
}

// 1. Ctrl+C file/folder copy decision matrix
Check(!DirectPathResolver.ShouldCopySelectedFile(queryHasFocus: true, querySelectionLength: 5, compact: false, HitKinds.File, @"C:\Docs\a.pdf"),
    "Ctrl+C preserves text copy when QueryBox has selected text");
Check(DirectPathResolver.ShouldCopySelectedFile(queryHasFocus: true, querySelectionLength: 0, compact: false, HitKinds.File, @"C:\Docs\a.pdf"),
    "Ctrl+C copies selected file when QueryBox has no text selection");
Check(DirectPathResolver.ShouldCopySelectedFile(queryHasFocus: true, querySelectionLength: 0, compact: false, HitKinds.Folder, @"C:\Docs"),
    "Ctrl+C copies selected folder when QueryBox has no text selection");
Check(DirectPathResolver.ShouldCopySelectedFile(queryHasFocus: false, querySelectionLength: 3, compact: false, HitKinds.File, @"C:\Docs\a.pdf"),
    "Ctrl+C copies selected file when Results list has keyboard focus");
Check(!DirectPathResolver.ShouldCopySelectedFile(queryHasFocus: false, querySelectionLength: 0, compact: true, HitKinds.File, @"C:\Docs\a.pdf"),
    "Ctrl+C does not copy hidden results in compact mode");
Check(!DirectPathResolver.ShouldCopySelectedFile(queryHasFocus: false, querySelectionLength: 0, compact: false, HitKinds.App, @"C:\Apps\app.lnk"),
    "Ctrl+C ignores non-file/folder results (App)");
Check(!DirectPathResolver.ShouldCopySelectedFile(queryHasFocus: false, querySelectionLength: 0, compact: false, HitKinds.Command, "cmd:lock"),
    "Ctrl+C ignores command results");
Check(!DirectPathResolver.ShouldCopySelectedFile(queryHasFocus: false, querySelectionLength: 0, compact: false, HitKinds.File, "relative\\file.txt"),
    "Ctrl+C ignores non-qualified paths");

// 2. DirectPathResolver parsing, env-var expansion, UNC safety & ContentAccessPolicy
string? FakeEnv(string name) => name.ToUpperInvariant() switch
{
    "LOCALAPPDATA" => @"C:\Users\usuario\AppData\Local",
    "USERPROFILE" => @"C:\Users\usuario",
    "TEMP" => @"C:\Users\usuario\AppData\Local\Temp",
    _ => null,
};

var drivePlain = DirectPathResolver.TryParse(@"C:\Users\usuario\Projects", FakeEnv);
Check(drivePlain is { IsUnc: false, FullPath: @"C:\Users\usuario\Projects", DisplayName: "Projects", ParentDisplay: @"C:\Users\usuario" },
    "DirectPath parses standard local drive path");

var driveQuoted = DirectPathResolver.TryParse("\"C:\\Program Files\\Scout\\\"", FakeEnv);
Check(driveQuoted is { IsUnc: false, FullPath: @"C:\Program Files\Scout", DisplayName: "Scout", ParentDisplay: @"C:\Program Files" },
    "DirectPath strips quotes and trailing slash");

var driveRoot = DirectPathResolver.TryParse("D:", FakeEnv);
Check(driveRoot is { IsUnc: false, FullPath: @"D:\", DisplayName: @"D:\", ParentDisplay: "" },
    "DirectPath normalizes bare drive letter to root");

var envPath = DirectPathResolver.TryParse(@"%LOCALAPPDATA%\Scout", FakeEnv);
Check(envPath is { IsUnc: false, FullPath: @"C:\Users\usuario\AppData\Local\Scout", DisplayName: "Scout" },
    "DirectPath expands %LOCALAPPDATA% environment variable");

var homePath = DirectPathResolver.TryParse(@"~\Documents", FakeEnv);
Check(homePath is { IsUnc: false, FullPath: @"C:\Users\usuario\Documents", DisplayName: "Documents" },
    "DirectPath expands home ~ shorthand");

var slashPath = DirectPathResolver.TryParse("C:/Users/usuario/notes.txt", FakeEnv);
Check(slashPath is { IsUnc: false, FullPath: @"C:\Users\usuario\notes.txt", DisplayName: "notes.txt" },
    "DirectPath normalizes forward slashes in drive paths");

var uncPath = DirectPathResolver.TryParse(@"\\fileserver\shared\reports\q4.pdf", FakeEnv);
Check(uncPath is { IsUnc: true, FullPath: @"\\fileserver\shared\reports\q4.pdf", DisplayName: "q4.pdf" },
    "DirectPath parses valid UNC path");

Check(DirectPathResolver.ResolveLocal(@"\\fileserver\shared\reports", null, FakeEnv) is null,
    "ResolveLocal skips UNC probing so UI thread never stalls on network I/O");

Check(DirectPathResolver.TryParse(@"%UNKNOWN_VAR_XYZ%\Scout", FakeEnv) is null,
    "DirectPath rejects unresolved environment variables");
Check(DirectPathResolver.TryParse(@"\\serveronly", FakeEnv) is null,
    "DirectPath rejects incomplete UNC paths without share");
Check(DirectPathResolver.TryParse(@"\\?\C:\Windows", FakeEnv) is null,
    "DirectPath rejects raw Win32 device namespace paths");
Check(DirectPathResolver.TryParse("https://example.com/path", FakeEnv) is null,
    "DirectPath rejects web URLs");
Check(DirectPathResolver.TryParse(@"C:\Users\*.txt", FakeEnv) is null,
    "DirectPath rejects wildcard characters");
Check(DirectPathResolver.TryParse("type:pdf quarterly report", FakeEnv) is null,
    "DirectPath ignores normal search queries with filter colons");

// Real filesystem + ContentAccessPolicy verification
string tempRoot = Path.Combine(Path.GetTempPath(), "scout-qol-checks-" + Guid.NewGuid().ToString("N"));
string allowedDir = Path.Combine(tempRoot, "Allowed");
string excludedDir = Path.Combine(tempRoot, "Excluded");
string sampleFile = Path.Combine(allowedDir, "readme.txt");
string excludedFile = Path.Combine(excludedDir, "secret.txt");
Directory.CreateDirectory(allowedDir);
Directory.CreateDirectory(excludedDir);
File.WriteAllText(sampleFile, "hello scout");
File.WriteAllText(excludedFile, "hidden");
try
{
    var dirRes = DirectPathResolver.ResolveLocal($"\"{allowedDir}\"", [excludedDir]);
    Check(dirRes is { Allowed: true, IsDirectory: true, DisplayName: "Allowed" }
        && string.Equals(dirRes.FullPath, allowedDir, StringComparison.OrdinalIgnoreCase),
        "DirectPath resolves existing folder with ContentAccessPolicy approval");

    var fileRes = DirectPathResolver.ResolveLocal(sampleFile, [excludedDir]);
    Check(fileRes is { Allowed: true, IsDirectory: false, DisplayName: "readme.txt" }
        && string.Equals(fileRes.FullPath, sampleFile, StringComparison.OrdinalIgnoreCase),
        "DirectPath resolves existing file with ContentAccessPolicy approval");

    var excludedDirRes = DirectPathResolver.ResolveLocal(excludedDir, [excludedDir]);
    Check(excludedDirRes is { Allowed: false, Reason: "excluded" },
        "DirectPath enforces ContentAccessPolicy exclusions on folders");

    var excludedFileRes = DirectPathResolver.ResolveLocal(excludedFile, [excludedDir]);
    Check(excludedFileRes is { Allowed: false, Reason: "excluded" },
        "DirectPath enforces ContentAccessPolicy exclusions on files");

    var missingRes = DirectPathResolver.ResolveLocal(Path.Combine(allowedDir, "does-not-exist.txt"), [excludedDir]);
    Check(missingRes is null,
        "DirectPath returns null for non-existent paths");

    Check(DirectPathResolver.CanAccess(sampleFile, isDirectory: false, [excludedDir]),
        "DirectPath CanAccess allows non-excluded existing file");
    Check(!DirectPathResolver.CanAccess(excludedFile, isDirectory: false, [excludedDir]),
        "DirectPath CanAccess blocks excluded file");
}
finally
{
    Directory.Delete(tempRoot, recursive: true);
}

// 3. Customizable non-Windows global hotkeys & reserved system combo validation
Check(Hotkeys.NonWindowsPresets.Count >= 5, "Hotkeys exposes non-Windows preset catalog");
foreach (var preset in Hotkeys.NonWindowsPresets)
{
    Check(Hotkeys.Valid(preset.Modifiers, preset.Key) && Hotkeys.IsNonWindows(preset.Modifiers),
        $"Hotkey preset '{preset.Label}' is valid and non-Windows");
}

Check(Hotkeys.Valid(Hotkeys.Alt, Hotkeys.Space), "Alt+Space is accepted");
Check(Hotkeys.Valid(Hotkeys.Control, Hotkeys.Space), "Ctrl+Space is accepted");
Check(Hotkeys.Valid(Hotkeys.Control | Hotkeys.Alt, (uint)'S'), "Ctrl+Alt+S is accepted");
Check(Hotkeys.Valid(Hotkeys.Control | Hotkeys.Shift, Hotkeys.Space), "Ctrl+Shift+Space is accepted");

Check(!Hotkeys.Valid(Hotkeys.Alt, Hotkeys.F4) && Hotkeys.IsReservedSystemCombo(Hotkeys.Alt, Hotkeys.F4),
    "Alt+F4 is rejected as reserved system combo");
Check(!Hotkeys.Valid(Hotkeys.Windows, (uint)'L') && Hotkeys.IsReservedSystemCombo(Hotkeys.Windows, (uint)'L'),
    "Win+L is rejected as reserved system combo");
Check(!Hotkeys.Valid(Hotkeys.Shift, (uint)'A') && !Hotkeys.Valid(Hotkeys.Shift, Hotkeys.Space),
    "Shift-only typing combos (Shift+A, Shift+Space) are rejected");
Check(!Hotkeys.Valid(Hotkeys.Control, (uint)'C') && !Hotkeys.Valid(Hotkeys.Control, (uint)'V')
    && !Hotkeys.Valid(Hotkeys.Control, (uint)'X') && !Hotkeys.Valid(Hotkeys.Control, (uint)'Z'),
    "Ctrl-only clipboard/undo combos (Ctrl+C/V/X/Z) are rejected");
Check(!Hotkeys.Valid(Hotkeys.Control, 60), "Undefined VK codes between 9 and A are rejected");

var registrar = new FakeHotkeyRegistrar();
var registrations = new HotkeyRegistrations();
registrations.Attach(registrar);
Check(!registrations.RegisterPrimary(Hotkeys.Alt, Hotkeys.F4) && !registrations.PrimaryAvailable,
    "HotkeyRegistrations.RegisterPrimary refuses reserved Alt+F4");
Check(registrations.RegisterPrimary(Hotkeys.Alt, Hotkeys.Space) && registrations.PrimaryAvailable,
    "HotkeyRegistrations.RegisterPrimary registers Alt+Space");
Check(!registrations.ChangePrimary(Hotkeys.Alt, Hotkeys.Space, Hotkeys.Windows, (uint)'L')
    && registrar.Registered[HotkeyRegistrations.PrimaryId] == (0x4000u | Hotkeys.Alt, Hotkeys.Space),
    "HotkeyRegistrations.ChangePrimary rejects Win+L and keeps Alt+Space active");
Check(registrations.ChangePrimary(Hotkeys.Alt, Hotkeys.Space, Hotkeys.Control | Hotkeys.Alt, (uint)'S')
    && registrar.Registered[HotkeyRegistrations.PrimaryId] == (0x4000u | (Hotkeys.Control | Hotkeys.Alt), (uint)'S'),
    "HotkeyRegistrations.ChangePrimary switches cleanly to Ctrl+Alt+S");

// 4. ActionPanel.xaml layout & clipping structural invariants
string actionPanelXaml = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Scout.App/Piezas/ActionPanel.xaml"));
var doc = XDocument.Load(actionPanelXaml);
XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
var rootEl = doc.Root!;
Check(rootEl.Attribute("UseLayoutRounding")?.Value == "True" && rootEl.Attribute("SnapsToDevicePixels")?.Value == "True",
    "ActionPanel enables layout rounding and pixel snapping");
Check(rootEl.Attribute("KeyboardNavigation.TabNavigation")?.Value == "Cycle"
    && rootEl.Attribute("KeyboardNavigation.DirectionalNavigation")?.Value == "Contained",
    "ActionPanel contains and cycles keyboard navigation");
var surfaceEl = doc.Descendants(w + "Border").Single(e => e.Attribute(x + "Name")?.Value == "PanelSurface");
Check(surfaceEl.Attribute("ClipToBounds")?.Value == "True",
    "ActionPanel surface clips overflowing content to rounded bounds");
var rowDefs = surfaceEl.Descendants(w + "Grid").Single(grid => grid.Elements(w + "ListBox").Any(list => list.Attribute(x + "Name")?.Value == "Choices")).Element(w + "Grid.RowDefinitions")!.Elements(w + "RowDefinition").ToList();
Check(rowDefs.Count == 4 && rowDefs[2].Attribute("Height")?.Value == "*",
    "ActionPanel list row uses star sizing so Footer is never clipped");
var choicesEl = doc.Descendants(w + "ListBox").Single(e => e.Attribute(x + "Name")?.Value == "Choices");
Check(choicesEl.Attribute("ScrollViewer.VerticalScrollBarVisibility")?.Value == "Auto"
    && choicesEl.Attribute("ScrollViewer.CanContentScroll")?.Value == "False"
    && choicesEl.Attribute("VirtualizingPanel.ScrollUnit")?.Value == "Pixel",
    "ActionPanel list configures automatic vertical scroll and pixel scrolling");

Console.WriteLine($"{passed} launcher QoL checks passed.");

sealed class FakeHotkeyRegistrar : IHotkeyRegistrar
{
    internal readonly Dictionary<int, (uint Modifiers, uint Key)> Registered = new();
    public bool Register(int id, uint modifiers, uint key)
    {
        if (Registered.ContainsKey(id)) return false;
        Registered[id] = (modifiers, key);
        return true;
    }
    public void Unregister(int id) => Registered.Remove(id);
}
