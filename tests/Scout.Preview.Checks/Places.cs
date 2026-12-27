using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scout;
using Scout.Core;

internal static partial class Program
{
    /// <summary>A folder shows what changed last in it; an application, its icon, its version and its place.</summary>
    static async Task Places(string root)
    {
        string library = Directory.CreateDirectory(Path.Combine(root, "library")).FullName, project = Directory.CreateDirectory(Path.Combine(library, "Proyecto agua")).FullName;
        string inner = Directory.CreateDirectory(Path.Combine(project, "Fotos")).FullName, empty = Directory.CreateDirectory(Path.Combine(project, "Vacía")).FullName;
        var now = DateTime.Now;
        string[] names = ["presupuesto.xlsx", "informe final.docx", "avance.pptx", "medidor.pdf", "notas.txt"];
        for (int i = 0; i < names.Length; i++)
        {
            string file = Path.Combine(project, names[i]);
            File.WriteAllBytes(file, new byte[(i + 1) * 40_000]);
            File.SetLastWriteTime(file, i == 0 ? now : now.AddDays(-3 * i));
        }
        string hidden = Path.Combine(project, "oculto.txt");
        File.WriteAllText(hidden, "x");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        Directory.SetLastWriteTime(inner, now.AddDays(-1));
        Directory.SetLastWriteTime(empty, now.AddDays(-400));

        var store = new IndexStore(Path.Combine(root, "lugares.db"));
        store.ConfigureAccess([library]);
        await store.IndexMetadataAsync([library], null, default);

        string opened = "";
        PreviewView.OpenPath = path => { opened = path; return Task.CompletedTask; };
        await See(store, project, HitKinds.Folder, "Carpeta", async view =>
        {
            var list = (ListBox)view.FindName("FolderItems");
            var rows = list.Items.OfType<PreviewView.PlaceEntry>().ToList();
            Check(string.Join("|", rows.Select(r => r.Name)) == "presupuesto.xlsx|Fotos|informe final.docx|avance.pptx|medidor.pdf|notas.txt|Vacía", "Folder: the last that changed goes first and what is hidden is left out, " + string.Join("|", rows.Select(r => r.Name)));
            Check(((TextBlock)view.FindName("Fact")).Text == "7 elementos" && rows[1] is { Folder: true, Detail: "" } && rows[0].Detail.Length > 0, "Folder: it says how many there are and how big the files are");
            list.SelectedIndex = 2;
            list.UpdateLayout();
            Send(list, Key.Enter);
            Check(opened == Path.Combine(project, "informe final.docx"), "Folder: Enter opens the chosen one, " + opened);
            bool whole = false;
            view.OpenRequested += () => whole = true;
            Visuals((DependencyObject)view.FindName("FolderPanel")).OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(whole, "Folder: Open is asked to the list of results");
            // Beside the list the path and the button are already in the list.
            view.Width = 312;
            view.Beside = true;
            await Settle();
            Check(!((UIElement)view.FindName("FolderTools")).IsVisible && ((TextBlock)view.FindName("Fact")).Text == "Carpeta · 7 elementos" && list.Items.OfType<PreviewView.PlaceEntry>().All(r => r.Detail.Length == 0), "Folder: beside the list it says what it is and what changed last, " + ((TextBlock)view.FindName("Fact")).Text);
            Save(view, "AlLadoCarpeta");
            view.Beside = false;
        });
        await See(store, empty, HitKinds.Folder, "Carpeta-vacia", view =>
        {
            Check(((TextBlock)view.FindName("FolderEmpty")).IsVisible && !((TextBlock)view.FindName("FolderRecentLabel")).IsVisible && ((TextBlock)view.FindName("Fact")).Text == "0 elementos", "Folder: an empty one says so");
            return Task.CompletedTask;
        });
        string house = Directory.CreateDirectory(Path.Combine(library, "Casa")).FullName, bill = Path.Combine(house, "Lista de pagos.txt");
        File.WriteAllText(bill, "Renta pagada.\nEl recibo de luz de diciembre ya se pagó.");
        foreach (string other in new[] { "Recibo de luz.txt", "Contrato.txt", "Seguro.txt" }) File.WriteAllText(Path.Combine(house, other), "Sin novedad.");
        File.WriteAllText(Path.Combine(library, "recibo de luz de otra casa.txt"), "recibo de luz");
        await store.IndexMetadataAsync([library], null, default);
        while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256, default) > 0) { }
        await See(store, house, HitKinds.Folder, "Carpeta-con-lo-que-coincide", view =>
        {
            var list = (ListBox)view.FindName("FolderItems");
            var rows = list.Items.OfType<PreviewView.PlaceEntry>().ToList();
            var matching = rows.Where(r => r.Group.StartsWith("Coincide")).ToList();
            Check(matching.Select(r => r.Name).SequenceEqual(["Lista de pagos.txt", "Recibo de luz.txt"]) && rows.Count == 4, "Folder: first what it has for what was searched, and only of this folder, " + string.Join("|", rows.Select(r => r.Group + ":" + r.Name)));
            Check(matching[0].Says.Contains("recibo de luz de diciembre") && !matching[0].Says.Contains('['), "Folder: with what it says, " + matching[0].Says);
            Check(Visuals(list).OfType<TextBlock>().Any(t => t.IsVisible && t.Text == "Coincide con «recibo de luz»") && Visuals(list).OfType<TextBlock>().Any(t => t.IsVisible && t.Text == "Lo más reciente"), "Folder: each part has its title");
            Hit? shown = null;
            view.EntryChosen += entry => shown = entry;
            opened = "";
            list.SelectedItem = matching[0];
            list.UpdateLayout();
            Send(list, Key.Enter);
            Check(shown?.Path == bill && shown.Preview.Length > 0 && opened == "", "Folder: the chosen one is seen in Scout, at what was found");
            return Task.CompletedTask;
        }, "recibo de luz");
        string outside = Directory.CreateDirectory(Path.Combine(root, "privada")).FullName;
        File.WriteAllText(Path.Combine(outside, "secreto.txt"), "x");
        await See(store, outside, HitKinds.Folder, "Carpeta-fuera", view =>
        {
            Check(((ListBox)view.FindName("FolderItems")).Items.Count == 0 && ((TextBlock)view.FindName("Fact")).Text == "" && ((TextBlock)view.FindName("FolderEmpty")).Text.StartsWith("Scout no busca"), "Folder: nothing is told of one that is not searched");
            return Task.CompletedTask;
        });

        string program = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        await See(store, program, HitKinds.App, "Aplicacion", view =>
        {
            Check(((Image)view.FindName("AppIcon")).Source is not null && ((TextBlock)view.FindName("AppVersion")).Text.StartsWith("Versión 1"), "Application: its icon and its version, " + ((TextBlock)view.FindName("AppVersion")).Text);
            Check(((TextBox)view.FindName("AppLocation")).Text == program && ((Button)view.FindName("AppShowLocation")).IsVisible, "Application: and where it is");
            return Task.CompletedTask;
        });
        Check(PreviewView.ReadApp(Path.Combine(Environment.SystemDirectory, "cmd.exe")).Version == "", "Application: a program that starts others does not lend its version");
        Check(PreviewView.ReadApp(@"shell:AppsFolder\No.Existe_0000000000000!App") is { Version: "", OnDisk: false }, "Application: one of Windows without a file still opens its card");
        Check(PreviewView.ShortVersion("10, 0, 2, 5") == "10.0.2.5" && PreviewView.ShortVersion("2.4.1+a1b2c3") == "2.4.1" && PreviewView.ShortVersion("0.0.0.0") == "" && PreviewView.ShortVersion(null) == "", "Application: only the number of the version is shown");
    }

    static async Task See(IndexStore store, string path, string kind, string name, Func<PreviewView, Task> look, string query = "")
    {
        using var view = new PreviewView();
        var window = Host(view);
        await view.Load(new Hit(Path.GetFileNameWithoutExtension(path), path, "", "", kind), store, query);
        await Settle();
        await Task.Delay(400);
        await Settle();
        try { await look(view); }
        finally { Save((FrameworkElement)view.Parent, name); }
        window.Close();
    }

    static void Send(UIElement target, Key key) => target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target)!, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
}
