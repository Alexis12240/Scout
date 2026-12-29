namespace Scout.Core;
/// <param name="Id">Stable command id, stored in favorites ("cmd:"+Id) and usage history. It was
/// derived from the Spanish title once; it is now fixed and must not follow title changes.</param>
public sealed record ScoutPreferenceTarget(string Id,PreferenceSection Section,UiString Title,string ExtraAliases="")
{
    public CommandSpec Command=>new(Id,ScoutLocalization.Text(Title,"es-MX")+" · Scout",CommandCategories.Scout,"\uE713",UiStrings.CommandPreferenceDetail.Spanish,"scout "+ScoutLocalization.Text(Title,"es-MX")+" "+ScoutLocalization.Text(Title,"en-US")+" "+ExtraAliases){DetailText=UiStrings.CommandPreferenceDetail};
}
public static class ScoutPreferenceCatalog
{
    public static IReadOnlyList<ScoutPreferenceTarget> All {get;} = new ScoutPreferenceTarget[]
    {
        new("scout-pref-ejecutable-nativo",PreferenceSection.Semantic,UiStrings.SettingsRuntime),
        new("scout-pref-modelo-nativo",PreferenceSection.Semantic,UiStrings.SettingsModel),
        new("scout-pref-movimiento",PreferenceSection.Appearance,UiStrings.SettingsMotion,"animacion animaciones mascota movimiento animations"),
        new("scout-pref-entrada",PreferenceSection.Appearance,UiStrings.SettingsEntrance,"abrir cerrar capsula entrada salida desvanecer open close capsule fade"),
        new("scout-pref-donde-escucha",PreferenceSection.Voice,UiStrings.SettingsTalkPlace,"voz hablar escucha hey scout capsula asoma orilla voice talk listen capsule edge"),
        new("scout-pref-bajar-musica",PreferenceSection.Voice,UiStrings.SettingsLowerMusic,"musica volumen microfono llamada chrome bajar music volume microphone call lower"),
        new("scout-pref-modos",PreferenceSection.Voice,UiStrings.SettingsModes,"modo rutina ordenes comandos estudio dormir routine orders mode"),
        new("scout-pref-rebote",PreferenceSection.Widgets,UiStrings.SettingsWidgetBounce,"rebote rebota animacion resorte bounce spring"),
        new("scout-pref-oscurecimiento",PreferenceSection.Appearance,UiStrings.SettingsTint,"oscurecimiento opacidad tinte opacity tint"),
        new("scout-pref-tema",PreferenceSection.Appearance,UiStrings.SettingsTheme),
        new("scout-pref-tipografia",PreferenceSection.Appearance,UiStrings.SettingsFont),
        new("scout-pref-transparencia",PreferenceSection.Appearance,UiStrings.SettingsTransparency),
        new("scout-pref-actualizaciones",PreferenceSection.Updates,UiStrings.UpdatesTitle),
        new("scout-pref-atajo-alternativo",PreferenceSection.Shortcuts,UiStrings.SettingsShortcut),
        new("scout-pref-barra-compacta",PreferenceSection.Appearance,UiStrings.SettingsCompact),
        new("scout-pref-buscar-actualizaciones",PreferenceSection.Updates,UiStrings.UpdatesCheck),
        new("scout-pref-desplazamiento-suavizado",PreferenceSection.Appearance,UiStrings.SettingsScroll),
        new("scout-pref-favoritos-automaticos",PreferenceSection.Search,UiStrings.SettingsFavorites),
        new("scout-pref-iconos-de-controles",PreferenceSection.Appearance,UiStrings.SettingsIcons),
        new("scout-pref-idioma-de-la-interfaz",PreferenceSection.General,UiStrings.SettingsLanguage,"idioma idiomas language languages ingles english espanol español interfaz"),
        new("scout-pref-inicio-automatico",PreferenceSection.General,UiStrings.SettingsStartup,"arranque startup iniciar"),
        new("scout-pref-monitor-de-apertura",PreferenceSection.General,UiStrings.SettingsMonitor),
        new("scout-pref-nucleo-de-indexacion-ntfs",PreferenceSection.Search,UiStrings.SettingsNtfs),
        new("scout-pref-preferencias-de-busqueda-locales",PreferenceSection.Search,UiStrings.SettingsLocalSearch),
        new("scout-pref-recordar-mis-elecciones-de-busqueda",PreferenceSection.Search,UiStrings.SettingsLearning),
        new("scout-pref-tecla-windows",PreferenceSection.Shortcuts,UiStrings.SettingsWindowsKey),
        new("scout-pref-color-de-scout",PreferenceSection.Identity,UiStrings.SettingsColor),
        new("scout-pref-mascota-de-scout",PreferenceSection.Identity,UiStrings.SettingsMascot),
        new("scout-pref-alcance-del-siguiente-plan",PreferenceSection.Semantic,UiStrings.SettingsScope),
        new("scout-pref-busqueda-por-significado",PreferenceSection.Semantic,UiStrings.SettingsMeaning),
        new("scout-pref-contenido-multimedia",PreferenceSection.Semantic,UiStrings.SettingsMedia),
        new("scout-pref-dispositivo-del-motor-nativo",PreferenceSection.Semantic,UiStrings.SettingsNativeDevice),
        new("scout-pref-idioma-del-texto-en-imagenes",PreferenceSection.Semantic,UiStrings.SettingsImageLanguage),
        new("scout-pref-leer-texto-de-imagenes",PreferenceSection.Semantic,UiStrings.SettingsOcr,"ocr reconocer imagenes"),
        new("scout-pref-motor",PreferenceSection.Semantic,UiStrings.SettingsEngine),
        new("scout-pref-ocr-selectivo-de-paginas-pdf",PreferenceSection.Semantic,UiStrings.SettingsPdfOcr),
        new("scout-pref-procesamiento",PreferenceSection.Semantic,UiStrings.SettingsProcessing),
        new("scout-pref-rutas-efectivas-del-motor",PreferenceSection.Semantic,UiStrings.SettingsPaths),
        new("scout-pref-transcribir-audio",PreferenceSection.Semantic,UiStrings.SettingsAudio,"transcripcion voz audio"),
        new("scout-pref-lo-ultimo-que-abriste",PreferenceSection.Search,UiStrings.SettingsOpened,"recientes ultimos archivos abiertos historial recent files history"),
    };
    public static ScoutPreferenceTarget? Find(string id)=>All.FirstOrDefault(entry=>entry.Id==id);
    public static int Score(CommandSpec command,string query,int uses)
    {
        var entry=Find(command.Id);if(entry is null)return int.MinValue;
        // Explicit Windows requests keep Windows' destination.
        if(Ranking.Normalize(query).Split(' ').Contains("windows")&&entry.Title!=UiStrings.SettingsWindowsKey)return int.MinValue;
        string subject=ActionLanguageCatalog.Subject(query);if(subject.Length<3||subject=="scout")return int.MinValue;
        if(ScoutActions.Intent(query)=="scout-updates"&&(entry.Title==UiStrings.UpdatesTitle||entry.Title==UiStrings.UpdatesCheck))return int.MinValue;
        int score=Ranking.Score(command.Title,subject,uses,command.Aliases);
        return score==int.MinValue?score:score+500;
    }
}
