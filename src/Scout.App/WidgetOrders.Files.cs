using System;
using System.Text.RegularExpressions;
namespace Scout;

/// <summary>The files asked for by when they arrived and not by their name: «abre lo último que descargué», «mis capturas»; and a new folder.</summary>
internal static partial class WidgetOrders
{
    const string Opening=@"(?:abre(?:me)?|abrir|muestra(?:me)?|mostrar|ensena(?:me)?|ver|open|show(?: me)?)",Downloaded=@"(?:descargue|baje|he descargado|he bajado|descargaste)";
    static readonly Regex LastDownload=new($@"^(?:{Opening} )?(?:lo ultimo que (?:me )?{Downloaded}|(?:la |mi )?ultima descarga|(?:el )?ultimo archivo (?:que {Downloaded}|descargado)|(?:my |the )?last download)$",Plain),
        LastKind=new($@"^{Opening} (?:el |la |mi |the |my )?(?:ultim[oa]|last|latest) (?<kind>pdf|foto|imagen|video|captura(?: de pantalla)?|pantallazo|screenshot|photo|picture|documento de word|word|excel|hoja de calculo|presentacion|powerpoint|audio|documento|document)(?<down> que {Downloaded}| descargad[oa])?$",Plain),
        AllCaptures=new($@"^(?:{Opening} )?(?:mis |my )(?:capturas(?: de pantalla)?|pantallazos|screenshots)$|^{Opening} (?:las |the )(?:capturas(?: de pantalla)?|pantallazos|screenshots)$",Plain),
        // On what was written, with its capitals and accents: the name is kept as it is.
        Folder=new(@"^[\s¿¡]*(?:(?:oye |hey )?scout,? )?(?:(?:por favor|puedes|podr[ií]as|quiero|can you),? )*(?:cr[eé]a(?:r|me)?|hacer|haz(?:me)?|create|make) (?:una |a )?(?:nueva |new )?(?:carpeta|folder)(?: nueva)?(?: (?:llamada|que se llame|con el nombre(?: de)?|called|named) (?<name>.+?))?(?: (?:en|in|on) (?:el |la |mis |los |las |the |my )?(?:carpeta (?:de )?)?(?<place>escritorio|documentos|descargas|desktop|documents|downloads))?(?:,? (?:por favor|porfa|please))?[\s.?!]*$",Plain|RegexOptions.IgnoreCase);

    static Asked? ParseFiles(string said,string written)
    {
        if(LastDownload.IsMatch(said))return new(WidgetOrder.Latest,Value:"downloads");
        if(AllCaptures.IsMatch(said))return new(WidgetOrder.Captures);
        if(LastKind.Match(said) is {Success:true} last)
        {
            string kind=last.Groups["kind"].Value switch
            {
                "pdf"=>"pdf","foto" or "imagen" or "photo" or "picture"=>"image","video"=>"video","audio"=>"audio",
                "documento de word" or "word"=>"word","excel" or "hoja de calculo"=>"excel","presentacion" or "powerpoint"=>"powerpoint",
                "documento" or "document"=>"document",_=>"captures"
            };
            return new(WidgetOrder.Latest,Value:last.Groups["down"].Success&&kind!="captures"?"downloads:"+kind:kind);
        }
        if(Folder.Match(written) is not {Success:true} made)return null;
        string place=made.Groups["place"].Value.ToLowerInvariant() switch{"escritorio" or "desktop"=>"desktop","descargas" or "downloads"=>"downloads",_=>"documents"};
        return new(WidgetOrder.NewFolder,Value:place+"|"+made.Groups["name"].Value.Trim());
    }
}
