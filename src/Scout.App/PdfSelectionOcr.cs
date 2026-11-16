using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using Scout.Core;

namespace Scout;
public partial class PreviewView
{
    bool pdfOcrBusy;
    void UpdatePdfOcrAction()
    {
        PdfOcrButton.Visibility=pdfItems.Count>pageIndex&&pageIndex>=0&&pdfItems[pageIndex].TextPage is {} page&&page.Glyphs.Count==0?Visibility.Visible:Visibility.Collapsed;
        PdfOcrButton.IsEnabled=!pdfOcrBusy;
    }
    async void Pdf_Ocr(object sender,RoutedEventArgs args)
    {
        if(pdfOcrBusy||pageIndex<0||pageIndex>=pdfItems.Count)return;
        if(pdfOcrSelections.Count>=64){Note.Text=UiText.Get(UiStrings.PdfOcrLimit);return;}
        int index=pageIndex,generation=pdfGeneration;var item=pdfItems[index];pdfOcrBusy=true;UpdatePdfOcrAction();Note.Text=UiText.Get(UiStrings.PdfOcrRunning);
        string work=Path.Combine(Path.GetTempPath(),"Scout-selection-ocr-"+Guid.NewGuid().ToString("N")),imagePath=Path.Combine(work,"page.png");
        try
        {
            var bitmap=await PdfBitmap(index,(uint)Math.Clamp(2400/Math.Max(1,item.Aspect),600,1600));
            if(!bitmap.IsFrozen)bitmap.Freeze();
            var options=JsonSerializer.Deserialize<MediaOptions>(JsonSerializer.Serialize(preferences?.Media??new MediaOptions()))!;options.OcrEnabled=true;options.TimeoutSeconds=Math.Min(30,options.TimeoutSeconds);
            var result=await Task.Run(()=>
            {
                cancellation.Token.ThrowIfCancellationRequested();Directory.CreateDirectory(work);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var file=File.Create(imagePath))encoder.Save(file);
                return new MediaOcrWorker(options).ReadDetailed(imagePath,cancellation.Token);
            },cancellation.Token);
            if(cancellation.IsCancellationRequested||generation!=pdfGeneration)return;
            var glyphs=new List<PdfTextGlyph>();
            if(result?.Media is {} media)foreach(var word in media)
            {
                if(word.Region is not {} r||word.StartUtf16<0||word.StartUtf16+word.LengthUtf16>result.Text.Length||r.BitmapWidth<=0||r.BitmapHeight<=0)continue;
                string text=result.Text.Substring(word.StartUtf16,word.LengthUtf16);double x=r.X*bitmap.PixelWidth/r.BitmapWidth,y=r.Y*bitmap.PixelHeight/r.BitmapHeight,w=r.Width*bitmap.PixelWidth/r.BitmapWidth,h=r.Height*bitmap.PixelHeight/r.BitmapHeight;
                glyphs.Add(new(text,x,y,w,h,x,y+h,w,0));
            }
            if(glyphs.Count==0){Note.Text=UiText.Get(UiStrings.PdfOcrEmpty);return;}
            var page=new PdfSelectablePage(item.Number,bitmap.PixelWidth,bitmap.PixelHeight,glyphs);pdfOcrSelections[item.Number]=page;item.TextPage=page;UpdatePdfSelection();Note.Text=UiText.Get(UiStrings.PdfOcrReady);
        }
        catch(OperationCanceledException){}
        catch(Exception error){if(!cancellation.IsCancellationRequested)Note.Text=UiText.Get(UiStrings.PdfTextUnavailable)+" "+error.Message;}
        finally
        {
            // Only the single image created here is retired; never remove PDF,
            // model, index or an independently created temporary path.
            try{if(File.Exists(imagePath))File.Delete(imagePath);if(Directory.Exists(work))Directory.Delete(work);}catch(IOException){}catch(UnauthorizedAccessException){}
            pdfOcrBusy=false;if(!cancellation.IsCancellationRequested)UpdatePdfOcrAction();
        }
    }
}
