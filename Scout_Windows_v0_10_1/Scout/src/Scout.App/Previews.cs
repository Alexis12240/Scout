using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
namespace Scout;
public partial class MainWindow
{
    PreviewView? preview;
    string? previewPath;
    bool previewOpen;
    string? previewSignature;
    readonly DispatcherTimer previewSelectionTimer=new(){Interval=TimeSpan.FromMilliseconds(120)};
    bool previewTimerReady;
    string PreviewSignature(ResultItem item)=>item.Hit.Kind=="Archivo"?item.Hit.Path+"\n"+QueryBox.Text+"\n"+item.Hit.Preview:item.Hit.Path;
    async Task ShowPreview()
    {
        if(previewOpen){ClosePreview();return;}
        if(Results.SelectedItem is not ResultItem item||item.Hit.Kind is not ("Archivo" or "App" or "Carpeta")){Notify("Selecciona una aplicación o un archivo para ver sus detalles.");return;}
        previewOpen=true;await LoadSelectionPreview(item);
    }
    void RefreshSelectionPreview()
    {
        if(!previewOpen)return;
        if(!previewTimerReady)
        {
            previewTimerReady=true;
            previewSelectionTimer.Tick+=async(_,_)=>
            {
                previewSelectionTimer.Stop();if(!previewOpen||exiting)return;
                if(Results.SelectedItem is ResultItem item&&item.Hit.Kind is "Archivo" or "App" or "Carpeta")await LoadSelectionPreview(item);
                else
                {
                    preview?.Dispose();preview=null;previewPath=previewSignature=null;PreviewHost.Children.Clear();
                    PreviewHost.Children.Add(new TextBlock{Text="Selecciona una aplicación o un archivo para ver su vista previa.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(24),Foreground=(Brush)FindResource("Muted")});
                }
            };
        }
        previewSelectionTimer.Stop();previewSelectionTimer.Start();
    }
    void OpenPreviewPanel()
    {
        PreviewColumn.Width=new GridLength(1.2,GridUnitType.Star);PreviewHost.Visibility=Visibility.Visible;
        showSuggestions=true;UpdateLauncherLayout();LauncherPanel.Visibility=Visibility.Visible;ScoutMotion.Reveal(PreviewHost);
    }
    async Task LoadSelectionPreview(ResultItem item)
    {
        var signature=PreviewSignature(item);if(previewSignature==signature)return;
        previewSignature=signature;
        preview?.Dispose();preview=null;previewPath=item.Hit.Path;PreviewHost.Children.Clear();OpenPreviewPanel();
        if(item.Hit.Kind=="Archivo")
        {
            var view=new PreviewView(settings);preview=view;view.CloseRequested+=ClosePreview;PreviewHost.Children.Add(view);await view.Load(item.Hit,store,QueryBox.Text);return;
        }
        ShowResultDetails(item);
    }
    void ShowResultDetails(ResultItem item)
    {
        preview?.Dispose();preview=null;previewPath=item.Hit.Path;previewSignature=PreviewSignature(item);previewOpen=true;PreviewHost.Children.Clear();OpenPreviewPanel();
        var panel=new StackPanel{Margin=new Thickness(20)};
        var close=new Button{Content="Cerrar vista previa",HorizontalAlignment=HorizontalAlignment.Right};close.Click+=(_,_)=>ClosePreview();panel.Children.Add(close);
        var icon=new Image{Width=56,Height=56,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,18,0,16)};icon.SetBinding(Image.SourceProperty,new Binding(nameof(ResultItem.Icon)){Source=item});panel.Children.Add(icon);
        panel.Children.Add(new TextBlock{Text=item.Title,FontSize=20,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
        void Detail(string label,string value){if(string.IsNullOrWhiteSpace(value))return;panel.Children.Add(new TextBlock{Text=label,Foreground=(Brush)FindResource("Muted"),FontSize=11,Margin=new Thickness(0,14,0,5)});panel.Children.Add(new TextBox{Text=value,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Background=Brushes.Transparent,Padding=new Thickness(0),BorderThickness=new Thickness(0)});}
        Detail("Tipo",item.Hit.Kind);Detail("Ubicación",item.Hit.Path);
        if(item.Hit.Kind=="App")
        {
            try{var metadata=ShortcutMetadata.Read(item.Hit.Path);if(!string.Equals(metadata.Target,item.Hit.Path,StringComparison.OrdinalIgnoreCase))Detail("Destino",metadata.Target);}catch{ }
        }
        Detail("Información",item.Hit.Preview);
        var open=new Button{Content="Abrir",HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,20,0,0)};open.Click+=async(_,_)=>await ExecuteItem(item);panel.Children.Add(open);
        PreviewHost.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
    }
    void ShowScoutInformation()
    {
        var panel=new StackPanel{Margin=new Thickness(24)};
        var close=new Button{Content="Cerrar",HorizontalAlignment=HorizontalAlignment.Right};close.Click+=(_,_)=>ClosePreview();panel.Children.Add(close);
        panel.Children.Add(new Image{Source=BrandArt.Vector(settings.BrandColor),Width=64,Height=64,Margin=new Thickness(0,24,0,20)});
        panel.Children.Add(new TextBlock{Text="Scout",FontSize=24,HorizontalAlignment=HorizontalAlignment.Center});
        panel.Children.Add(new TextBlock{Text="Lanzador local para Windows\nPowerShell 7 preferido · EmbeddingGemma 2 opcional.\nVersión de desarrollo sin firma de editor.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,20,0,0)});
        preview?.Dispose();preview=null;previewOpen=true;previewPath=previewSignature=null;PreviewHost.Children.Clear();PreviewHost.Children.Add(panel);OpenPreviewPanel();
    }
    void ClosePreview(){previewSelectionTimer.Stop();previewSignature=null;previewOpen=false;preview?.Dispose();preview=null;previewPath=null;PreviewHost.Children.Clear();PreviewHost.Visibility=Visibility.Collapsed;PreviewColumn.Width=new GridLength(0);if(!webVisible)LauncherPanel.Visibility=Visibility.Visible;UpdateLauncherLayout();QueryBox.Focus();}
}
