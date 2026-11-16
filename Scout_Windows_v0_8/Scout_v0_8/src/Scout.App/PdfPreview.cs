using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;
using Scout.Core;
namespace Scout;
public partial class PreviewView
{
    PdfDocument? pdf;
    PdfEvidencePage? evidence;
    uint pageIndex;
    bool rendering;
    async Task LoadPdf(Hit hit,string query)
    {
        Text.Visibility=Visibility.Collapsed;PdfPanel.Visibility=Visibility.Visible;
        Note.Text="Cargando PDF local…";
        var file=await StorageFile.GetFileFromPathAsync(hit.Path);
        pdf=await PdfDocument.LoadFromFileAsync(file);
        if(cancellation.IsCancellationRequested){pdf=null;return;}
        try{evidence=await Task.Run(()=>PdfEvidence.Locate(hit.Path,hit.Preview,query,cancellation.Token),cancellation.Token);}
        catch(OperationCanceledException){return;}
        catch(Exception){evidence=null;}
        if(cancellation.IsCancellationRequested)return;
        pageIndex=(uint)Math.Clamp((evidence?.Page??1)-1,0,(int)pdf.PageCount-1);
        await RenderPdf();
    }
    async Task RenderPdf()
    {
        if(pdf is null||rendering||cancellation.IsCancellationRequested)return;
        rendering=true;PdfPrevious.IsEnabled=PdfNext.IsEnabled=false;
        try
        {
            using var page=pdf.GetPage(pageIndex);
            using var stream=new InMemoryRandomAccessStream();
            uint width=(uint)Math.Clamp(PdfScroll.ActualWidth>100?PdfScroll.ActualWidth-30:900,300,1600);
            await page.RenderToStreamAsync(stream,new PdfPageRenderOptions{DestinationWidth=width});
            if(cancellation.IsCancellationRequested)return;
            var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=stream.AsStreamForRead();image.EndInit();image.Freeze();
            PdfImage.Source=image;PdfCanvas.Children.Clear();PdfCanvas.Width=image.PixelWidth;PdfCanvas.Height=image.PixelHeight;PdfSheet.Width=image.PixelWidth;PdfSheet.Height=image.PixelHeight;
            if(evidence is not null&&evidence.Page==pageIndex+1)
            {
                foreach(var box in evidence.Boxes)
                {
                    double x=box.X/evidence.Width*image.PixelWidth,y=box.Y/evidence.Height*image.PixelHeight;
                    var rectangle=new Rectangle{Width=Math.Max(1,box.Width/evidence.Width*image.PixelWidth),Height=Math.Max(2,box.Height/evidence.Height*image.PixelHeight),Fill=new SolidColorBrush(Color.FromArgb(90,255,185,40)),IsHitTestVisible=false};
                    Canvas.SetLeft(rectangle,x);Canvas.SetTop(rectangle,y);PdfCanvas.Children.Add(rectangle);
                }
            }
            PdfPageLabel.Text=$"{pageIndex+1} / {pdf.PageCount}";
            Note.Text=evidence is not null&&evidence.Page==pageIndex+1?evidence.Label:"PDF local · Anterior / siguiente para navegar";
            PdfScroll.ScrollToTop();
        }
        catch(Exception ex){if(!cancellation.IsCancellationRequested)Note.Text="No se pudo renderizar la página: "+ex.Message;}
        finally{rendering=false;PdfPrevious.IsEnabled=pdf is not null&&pageIndex>0;PdfNext.IsEnabled=pdf is not null&&pageIndex+1<pdf.PageCount;}
    }
    async void Pdf_Previous(object sender,RoutedEventArgs e){if(!rendering&&pageIndex>0){pageIndex--;await RenderPdf();}}
    async void Pdf_Next(object sender,RoutedEventArgs e){if(!rendering&&pdf is not null&&pageIndex+1<pdf.PageCount){pageIndex++;await RenderPdf();}}
    async void Pdf_Match(object sender,RoutedEventArgs e){if(!rendering&&evidence is not null){pageIndex=(uint)evidence.Page-1;await RenderPdf();}}
}
