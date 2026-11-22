using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    static string PdfProcessor(MediaOptions options) => PdfMediaProcessor.Contract(options);

    Task<ContentExtraction> RunPdfPageOcr(IndexedDocument doc, int page, byte[] image, MediaOptions options, CancellationToken token) =>
        RunPdfPageOcr(doc, page, image, options, token, null);

    async Task<ContentExtraction> RunPdfPageOcr(IndexedDocument doc, int page, byte[] image, MediaOptions options, CancellationToken token, PersistentMediaWorkerClient? ocrWorker)
    {
        await WaitForIndexTurn(token);
        string work = Path.Combine(Path.GetTempPath(), "Scout-pdf-ocr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            string png = Path.Combine(work, "page.png");
            await File.WriteAllBytesAsync(png, image, token);
            var f = new FileInfo(png);
            var local = JsonSerializer.Deserialize<MediaOptions>(JsonSerializer.Serialize(options))!;
            local.OcrEnabled = true;
            string nonce = Guid.NewGuid().ToString("N");
            var requestPayload = new MediaOcrWorker.Request(1, nonce, png, f.Length, f.LastWriteTimeUtc.Ticks, local);
            SemanticUi(() =>
            {
                semanticStatus = UiText.Get(UiStrings.SelectiveOCRPage, doc.Title, page);
                UpdateStatus();
            });

            MediaOcrWorker.Response result;
            if (ocrWorker is not null)
            {
                byte[] requestBytes = JsonSerializer.SerializeToUtf8Bytes(requestPayload);
                if (requestBytes.Length > MediaOcrWorker.RequestLimit)
                {
                    throw new IOException("Solicitud OCR excesiva.");
                }

                result = await NativeMediaReader.RunUnderDecoderGateAsync(async () =>
                {
                    byte[] frame = await ocrWorker.RequestAsync(requestBytes, token).ConfigureAwait(false);
                    var (status, primary, _) = MediaWorkerFraming.DecodeReplyEnvelope(frame);
                    if (status != 0)
                    {
                        string diagnostic = primary.Length == 0 ? "" : Encoding.UTF8.GetString(primary).Trim();
                        throw new IOException("El worker OCR terminó con error " + status + (string.IsNullOrWhiteSpace(diagnostic) ? "" : " · " + diagnostic));
                    }

                    if (primary.Length is < 2 or > MediaOcrWorker.ResponseLimit)
                    {
                        throw new IOException("Respuesta OCR excesiva.");
                    }

                    return JsonSerializer.Deserialize<MediaOcrWorker.Response>(primary, new JsonSerializerOptions { MaxDepth = 32 })
                        ?? throw new InvalidDataException("Respuesta OCR ausente.");
                }, token).ConfigureAwait(false);
            }
            else
            {
                string request = Path.Combine(work, "request.json"), response = Path.Combine(work, "response.json");
                await File.WriteAllTextAsync(request, JsonSerializer.Serialize(requestPayload), token);
                await NativeMediaReader.Run(Environment.ProcessPath!, new[] { "--media-ocr-worker", request, response }, work, token);
                if (new FileInfo(response).Length > MediaOcrWorker.ResponseLimit)
                {
                    throw new IOException("Respuesta OCR excesiva.");
                }

                result = JsonSerializer.Deserialize<MediaOcrWorker.Response>(await File.ReadAllTextAsync(response, token))
                    ?? throw new InvalidDataException("Respuesta OCR ausente.");
            }

            if (result.Protocol != 1 || result.Nonce != nonce || result.Size != f.Length || result.Stamp != f.LastWriteTimeUtc.Ticks
                || !MediaOcrWorker.Valid(result.Extraction, local.Version(png)))
            {
                throw new IOException("OCR pendiente: " + result.Extraction.Reason);
            }

            return result.Extraction;
        }
        finally
        {
            try { Directory.Delete(work, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
