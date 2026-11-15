namespace Scout.Core;
public sealed record ScoutPreferenceTarget(string Section,string Title)
{
    public string Id=>"scout-pref-"+System.Text.RegularExpressions.Regex.Replace(Ranking.Normalize(Title),@"[^a-z0-9]+","-").Trim('-');
    public CommandSpec Command=>new(Id,Title+" · Scout","Scout","\uE713","Abrir este ajuste de Scout.","scout "+Title+" "+ScoutLocalization.TranslateLabel(Title,"en-US")+" "+ExtraAliases);
    string ExtraAliases=>Title switch{"Idioma de la interfaz"=>"idioma idiomas language languages ingles english espanol español interfaz","Movimiento"=>"animacion animaciones mascota movimiento animations","Oscurecimiento"=>"opacidad tinte opacity tint","Inicio automático"=>"arranque startup iniciar","Leer texto de imágenes"=>"ocr reconocer imagenes","Transcribir audio"=>"transcripcion voz audio",_=>""};
}
public static class ScoutPreferenceCatalog
{
    public static IReadOnlyList<ScoutPreferenceTarget> All {get;} = new ScoutPreferenceTarget[]
    {
        new("Semántica","Ejecutable nativo"),
        new("Semántica","Modelo nativo"),
        new("Apariencia","Movimiento"),
        new("Apariencia","Oscurecimiento"),
        new("Apariencia","Tema"),
        new("Apariencia","Tipografía"),
        new("Apariencia","Transparencia"),
        new("General","Actualizaciones"),
        new("General","Atajo alternativo"),
        new("General","Barra compacta"),
        new("General","Buscar actualizaciones"),
        new("General","Desplazamiento suavizado"),
        new("General","Favoritos automáticos"),
        new("General","Iconos de controles"),
        new("General","Idioma de la interfaz"),
        new("General","Inicio automático"),
        new("General","Monitor de apertura"),
        new("General","Núcleo de indexación NTFS"),
        new("General","Preferencias de búsqueda locales"),
        new("General","Recordar mis elecciones de búsqueda"),
        new("General","Tecla Windows"),
        new("Identidad","Color de Scout"),
        new("Identidad","Mascota de Scout"),
        new("Semántica","Alcance del siguiente plan"),
        new("Semántica","Búsqueda por significado"),
        new("Semántica","Contenido multimedia"),
        new("Semántica","Dispositivo del motor nativo"),
        new("Semántica","Idioma del texto en imágenes"),
        new("Semántica","Leer texto de imágenes"),
        new("Semántica","Motor"),
        new("Semántica","OCR selectivo de páginas PDF"),
        new("Semántica","Procesamiento"),
        new("Semántica","Rutas efectivas del motor"),
        new("Semántica","Transcribir audio"),
    };
    public static ScoutPreferenceTarget? Find(string id)=>All.FirstOrDefault(entry=>entry.Id==id);
    public static int Score(CommandSpec command,string query,int uses)
    {
        var entry=Find(command.Id);if(entry is null)return int.MinValue;
        // Explicit Windows requests keep Windows' destination.
        if(Ranking.Normalize(query).Split(' ').Contains("windows")&&entry.Title!="Tecla Windows")return int.MinValue;
        string subject=ActionLanguageCatalog.Subject(query);if(subject.Length<3||subject=="scout")return int.MinValue;
        if(ScoutActions.Intent(query)=="scout-updates"&&entry.Title is "Actualizaciones" or "Buscar actualizaciones")return int.MinValue;
        int score=Ranking.Score(command.Title,subject,uses,command.Aliases);
        return score==int.MinValue?score:score+4000;
    }
}
