using System;
using System.Text.Json;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    MediaOcrWorker? mediaContentReader;
    static string[] ReadOcrLanguages()
    {
        try{return MediaContentReader.InstalledOcrLanguages;}
        catch{return Array.Empty<string>();}
    }
    void ConfigureMediaExtraction()
    {
        // A frozen options snapshot prevents settings changes mid-extraction.
        var options = JsonSerializer.Deserialize<MediaOptions>(JsonSerializer.Serialize(settings.Media)) ?? new();
        options.TimelineManagedAsr=CurrentEngineOptions.Native&&options.NativeMultimodalEnabled;
        mediaContentReader = new MediaOcrWorker(options);
        ContentReader.MediaReader = mediaContentReader.ReadDetailed;
        ContentReader.MediaVersion = mediaContentReader.Version;
    }
    string MediaCapabilitiesReport()
    {
        var options = settings.Media;
        string languages;
        try{languages=string.Join(", ", MediaContentReader.InstalledOcrLanguages);}
        catch{languages="no disponibles en esta sesión";}
        return "Canales multimedia locales: OCR " + (options.OcrEnabled ? "habilitado" : "desactivado") +
            " · ASR " + (options.AsrEnabled ? "habilitado; requiere artefactos verificados" : "desactivado") +
            "\nOCR selectivo por página PDF: "+(options.PdfSelectiveOcrEnabled?"habilitado; usa idiomas instalados":"desactivado")+
            "\nIdiomas OCR instalados: " + languages +
            "\nMultimedia EmbeddingGemma 2: "+(options.NativeMultimodalEnabled?"habilitada para motor nativo; requiere proyector verificado":"desactivada")+"\n"+nativeMediaReport+"\n"+NativeMediaPerformanceReport();
    }
}
