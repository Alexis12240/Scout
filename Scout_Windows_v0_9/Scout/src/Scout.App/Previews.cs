using System.Threading.Tasks;
using System.Windows;
namespace Scout;
public partial class MainWindow
{
    PreviewView? preview;
    async Task ShowPreview()
    {
        if(preview is not null){ClosePreview();return;}
        if(Results.SelectedItem is not ResultItem item||item.Hit.Kind is not ("Archivo" or "App")){Notify("Selecciona un archivo para previsualizar.");return;}
        if(item.Hit.Kind=="App"){Notify("Las aplicaciones no tienen vista previa de contenido.");return;}
        ClosePreview();preview=new PreviewView(settings);UpdateLauncherLayout();preview.CloseRequested+=ClosePreview;PreviewHost.Children.Add(preview);PreviewHost.Visibility=Visibility.Visible;LauncherPanel.Visibility=Visibility.Collapsed;await preview.Load(item.Hit,store,QueryBox.Text);
    }
    void ClosePreview(){preview?.Dispose();preview=null;PreviewHost.Children.Clear();PreviewHost.Visibility=Visibility.Collapsed;if(!webVisible)LauncherPanel.Visibility=Visibility.Visible;UpdateLauncherLayout();QueryBox.Focus();}
}
