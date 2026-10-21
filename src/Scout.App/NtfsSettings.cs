using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    void ShowNtfsSettings()
    {
        settings.NtfsSetupExplained = true; settings.Save();
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "Encuentra archivos y sus cambios con menos recorridos", FontSize = 19, TextWrapping = TextWrapping.Wrap });
        var explanation = new TextBlock { Text = "Scout puede usar el registro de cambios de Windows en unidades NTFS. El auxiliar abre la unidad en modo de lectura y Scout sigue funcionando con permisos normales. Si no lo activas, la búsqueda continúa en modo compatible.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 14) };
        panel.Children.Add(explanation);
        var state = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) }; panel.Children.Add(state);
        panel.Children.Add(new TextBlock { Text = "Windows pide autorización una vez para instalar el auxiliar. Después Scout se conecta automáticamente, incluso al reiniciar. El auxiliar sólo consulta metadatos de las carpetas a las que tienes acceso.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 18) });
        var activate = new Button { Content = "Instalar indexación rápida", HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 200 }; activate.SetResourceReference(StyleProperty, "PrimaryButton"); panel.Children.Add(activate);
        void Refresh()
        {
            var roots = settings.Roots.Select(Path.GetPathRoot).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Where(root => { try { return new DriveInfo(root).DriveFormat == "NTFS"; } catch (IOException) { return false; } }).ToArray();
            bool available = NtfsBrokerClient.ServiceProcess(NtfsBrokerProtocol.Name(System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value))!=0;
            state.Text = roots.Length == 0 ? "Sin unidades NTFS locales seleccionadas. Añade tus carpetas desde Opciones." : available ? "Auxiliar permanente activo · " + string.Join(", ", roots) : "Modo compatible activo · " + string.Join(", ", roots);
            activate.IsEnabled = roots.Length > 0 && !available && !authorizingNtfs; activate.Content = available ? "Indexación rápida instalada" : "Instalar indexación rápida";
        }
        activate.Click += async (_, _) => { activate.IsEnabled = false; state.Text = "Esperando autorización de Windows…"; await AuthorizeNtfs(); Refresh(); };
        var done = new Button { Content = "Continuar", HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 110, Margin = new Thickness(0, 20, 0, 0) }; done.Click += (_, _) => BackInternalPage(); panel.Children.Add(done);
        Refresh(); ShowInternalPage("Indexación rápida", new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
    }
}
