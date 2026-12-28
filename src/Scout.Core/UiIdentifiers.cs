namespace Scout.Core;

// Identifiers that travel as text. Their values are the historical Spanish words and are kept
// byte-for-byte: they are stored (settings.json, favorites, usage history), compared by code or
// exchanged between Scout.Core and Scout.App. Never translate or rename a value; the text shown
// to the user comes from Label/Display, through UiStrings. A value without a label is shown as is.

/// <summary>Sections of the preferences page (not persisted).</summary>
public enum PreferenceSection { General, Appearance, Semantic, Storage, Identity, Voice, Widgets, Shortcuts, Search, Updates, Status }

public static class PreferenceSections
{
    public static IReadOnlyList<PreferenceSection> All {get;}=[PreferenceSection.General,PreferenceSection.Status,PreferenceSection.Shortcuts,PreferenceSection.Appearance,PreferenceSection.Identity,PreferenceSection.Search,PreferenceSection.Voice,PreferenceSection.Widgets,PreferenceSection.Semantic,PreferenceSection.Storage,PreferenceSection.Updates];
    public static UiString Label(PreferenceSection section)=>section switch
    {
        PreferenceSection.General=>UiStrings.MenuGeneral,
        PreferenceSection.Status=>UiStrings.StatusPage,
        PreferenceSection.Shortcuts=>UiStrings.ShortcutPage,
        PreferenceSection.Search=>UiStrings.SearchPage,
        PreferenceSection.Updates=>UiStrings.UpdatesTitle,
        PreferenceSection.Appearance=>UiStrings.SettingsAppearance,
        PreferenceSection.Semantic=>UiStrings.SettingsSemantic,
        PreferenceSection.Voice=>UiStrings.VoicePage,
        PreferenceSection.Widgets=>UiStrings.WebPage,
        PreferenceSection.Storage=>UiStrings.Storage,
        PreferenceSection.Identity=>UiStrings.SettingsIdentity,
        _=>throw new ArgumentOutOfRangeException(nameof(section),section,null)
    };
}

/// <summary><see cref="Hit.Kind"/> values. Stored in favorites and usage history.</summary>
public static class HitKinds
{
    public const string File="Archivo",Folder="Carpeta",App="App",Command="Sistema",Web="Web",Semantic="Semántica",Calculator="Calculadora";
    public static UiString? Label(string kind)=>kind switch
    {
        File=>UiStrings.KindFile,Folder=>UiStrings.KindFolder,App=>UiStrings.KindApplication,Command=>UiStrings.KindCommand,Semantic=>UiStrings.ModeSemantic,Calculator=>UiStrings.KindCalculator,
        _=>null
    };
}

/// <summary><see cref="CommandSpec.Category"/> values. Stored as the project of command favorites.</summary>
public static class CommandCategories
{
    public const string Session="Sesión",Power="Energía",Windows="Ventanas",Audio="Audio",Media="Multimedia",Utilities="Utilidades",Settings="Ajustes",
        Tools="Herramientas",Folders="Carpetas",Scout="Scout",Screen="Pantalla";
    /// <summary>Prefix of the Windows Settings categories, followed by a <see cref="SettingsCatalog"/> category.</summary>
    public const string WindowsSettingsPrefix="Windows · ";
    public const string Accessibility="Accesibilidad",Updates="Actualizaciones",Applications="Aplicaciones",Accounts="Cuentas",Devices="Dispositivos",
        TimeLanguage="Idioma y hora",Gaming="Juegos",Personalization="Personalización",Privacy="Privacidad",Network="Red",Security="Seguridad",System="Sistema";
    public static UiString? Label(string category)=>category switch
    {
        Session=>UiStrings.CategorySession,Power=>UiStrings.CategoryPower,Windows=>UiStrings.CategoryWindows,
        Audio=>UiStrings.CategoryAudio,
        Media=>UiStrings.CategoryMedia,Utilities=>UiStrings.CategoryUtilities,Tools=>UiStrings.CategoryTools,Screen=>UiStrings.CategoryDisplay,
        Settings=>UiStrings.CategorySettings,Folders=>UiStrings.CategoryFolders,
        Accessibility=>UiStrings.CategoryAccessibility,Updates=>UiStrings.CategoryUpdates,Applications=>UiStrings.CategoryApplications,Accounts=>UiStrings.CategoryAccounts,
        Devices=>UiStrings.CategoryDevices,TimeLanguage=>UiStrings.CategoryTimeLanguage,Gaming=>UiStrings.CategoryGaming,Personalization=>UiStrings.CategoryPersonalization,
        Privacy=>UiStrings.CategoryPrivacy,Network=>UiStrings.CategoryNetwork,Security=>UiStrings.CategorySecurity,System=>UiStrings.CategorySystem,
        _=>null
    };
    public static string Display(string category,string? language)
    {
        if(category.StartsWith(WindowsSettingsPrefix,StringComparison.Ordinal))return WindowsSettingsPrefix+Display(category[WindowsSettingsPrefix.Length..],language);
        return Label(category) is {} label?ScoutLocalization.Text(label,language):category;
    }
}

/// <summary>Result list group names; they also order the groups (see ResultGroupComparer).</summary>
public static class ResultGroups
{
    public const string Calculator="Calculadora",Web="Internet",Scout="Scout",Favorites="Favoritos",Pinned="Fijados",AutomaticFavorites="Favoritos automáticos",
        Opened="Abierto hace poco",Frequent="Frecuentes",Applications="Aplicaciones",Suggestions="Sugerencias",Commands="Comandos",AudioVideo="Audio y video",TextMatches="Coincidencias de texto",
        Documents="Documentos",FileNames="Archivos · nombre",FilePaths="Archivos · ruta",ContentMatches="Coincidencias de contenido",Libraries="Contenido · bibliotecas",
        ProgramFiles="Archivos de programas",Photos="Fotos",ByMeaning="Por significado",BestMatch="Mejor coincidencia",AlsoIn="También en",SemanticPrompt="Pulsa Enter para consultar el modelo local";
    static UiString? Label(string group)=>group switch
    {
        Web=>UiStrings.ModeWeb,Favorites=>UiStrings.ModeFavorites,Pinned=>UiStrings.GroupPinned,AutomaticFavorites=>UiStrings.SettingsFavorites,
        Opened=>UiStrings.GroupOpened,Frequent=>UiStrings.GroupMostUsed,Applications=>UiStrings.GroupApplications,Suggestions=>UiStrings.GroupSuggestions,Commands=>UiStrings.GroupCommands,
        AudioVideo=>UiStrings.GroupAudio,TextMatches=>UiStrings.GroupText,Documents=>UiStrings.GroupDocuments,
        FileNames=>UiStrings.GroupFileNames,FilePaths=>UiStrings.GroupFilePaths,ContentMatches=>UiStrings.GroupContentMatches,Libraries=>UiStrings.GroupLibraries,ProgramFiles=>UiStrings.GroupProgramFiles,Photos=>UiStrings.ModePhotos,
        SemanticPrompt=>UiStrings.PressEnterQueryLocal,Calculator=>UiStrings.GroupCalculator,ByMeaning=>UiStrings.GroupByMeaning,BestMatch=>UiStrings.GroupBestMatch,AlsoIn=>UiStrings.GroupAlsoIn,
        _=>null
    };
    /// <summary>Group header text. Groups named after a command category show that category.</summary>
    public static string Display(string group,string? language)=>Label(group) is {} label?ScoutLocalization.Text(label,language):CommandCategories.Display(group,language);
}

/// <summary>Search mode tags of the launcher (not persisted).</summary>
public static class SearchModes
{
    public const string All="Todo",Favorites="Favoritos",Apps="Apps",Files="Archivos",System="Sistema",Web="Internet",Semantic="Semántica",
        Documents="Documentos",Photos="Fotos",Videos="Videos",Audio="Audio";

    /// <summary>The file type a mode narrows the search to, as <c>tipo:</c> does when typed. Null for the modes that are not one type.</summary>
    public static string? FileType(string mode)=>mode switch{Documents=>"document",Photos=>"image",Videos=>"video",Audio=>"audio",_=>null};
    /// <summary>Whether the mode shows files.</summary>
    public static bool ShowsFiles(string mode)=>mode is All or Files||FileType(mode) is not null;
}

/// <summary><see cref="ScoutSettings.SemanticMode"/> values.</summary>
public static class SemanticModes
{
    public const string Economy="Economico",Balanced="Equilibrado",Maximum="Máximo rendimiento";
    public static string Normalize(string? mode)
    {
        string trimmed=mode?.Trim()??"";
        if(trimmed.Length==0)return Balanced;
        if(trimmed.Equals(Economy,StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Ligero",StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Light",StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Economy",StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Económico",StringComparison.OrdinalIgnoreCase))
            return Economy;
        if(trimmed.Equals(Balanced,StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Automático",StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Automatico",StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Automatic",StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Balanced",StringComparison.OrdinalIgnoreCase))
            return Balanced;
        if(trimmed.Equals(Maximum,StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Maximo rendimiento",StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Maximum performance",StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Maximum",StringComparison.OrdinalIgnoreCase))
            return Maximum;
        return Balanced;
    }
    public static UiString? Label(string? mode)
    {
        string trimmed=mode?.Trim()??"";
        if(trimmed.Length==0)return null;
        if(trimmed.Equals(Economy,StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Ligero",StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Light",StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Economy",StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Económico",StringComparison.OrdinalIgnoreCase))
            return UiStrings.SettingsEconomy;
        if(trimmed.Equals(Balanced,StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Automático",StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Automatico",StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Automatic",StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Balanced",StringComparison.OrdinalIgnoreCase))
            return UiStrings.SettingsBalanced;
        if(trimmed.Equals(Maximum,StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Maximo rendimiento",StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Maximum performance",StringComparison.OrdinalIgnoreCase)
            ||trimmed.Equals("Maximum",StringComparison.OrdinalIgnoreCase))
            return UiStrings.SettingsPerformance;
        return null;
    }
}

/// <summary><see cref="ScoutSettings.SemanticScope"/> values.</summary>
public static class SemanticScopes
{
    public const string All="Todo",Documents="Documentos";
    public static UiString? Label(string scope)=>scope switch{All=>UiStrings.SettingsAll,Documents=>UiStrings.SettingsDocuments,_=>null};
}

/// <summary><see cref="ScoutSettings.SemanticNativeDevice"/> values (also compared case-insensitively by the device policy).</summary>
public static class NativeDevices
{
    public const string Auto="Auto",AutoIntegrated="Auto con integrada",Gpu="GPU",Nvidia="NVIDIA",Integrated="Integrada",Cpu="CPU";
    public static UiString? Label(string device)=>device switch{AutoIntegrated=>UiStrings.SettingsIntegratedAuto,Integrated=>UiStrings.SettingsIntegrated,_=>null};
}

/// <summary><see cref="ScoutSettings.ThemeMode"/> values.</summary>
public static class ThemeModes
{
    public const string System="Sistema",Light="Claro",Dark="Oscuro";
    public static UiString? Label(string mode)=>mode switch{System=>UiStrings.SettingsSystem,Light=>UiStrings.SettingsLight,Dark=>UiStrings.SettingsDark,_=>null};
}

/// <summary><see cref="ScoutSettings.MonitorMode"/> values.</summary>
public static class MonitorModes
{
    public const string Cursor="Cursor",Primary="Principal",Previous="Anterior";
    public static UiString? Label(string mode)=>mode switch{Primary=>UiStrings.SettingsMainMonitor,Previous=>UiStrings.SettingsPreviousMonitor,_=>null};
}

/// <summary><see cref="ScoutSettings.Entrance"/> values.</summary>
public static class EntranceModes
{
    public const string Capsule="Capsule",Gather="Gather",Fade="Fade",None="None";
    public static readonly string[] All=[Capsule,Gather,Fade,None];
    public static string Normalize(string? mode)=>mode is not null&&Array.IndexOf(All,mode)>=0?mode:Capsule;
    public static UiString? Label(string mode)=>mode switch{Capsule=>UiStrings.EntranceCapsule,Gather=>UiStrings.EntranceGather,Fade=>UiStrings.EntranceFade,None=>UiStrings.EntranceNone,_=>null};
}

/// <summary><see cref="ScoutSettings.TalkPlace"/> values: where Scout listens when its bar is not on screen.</summary>
public static class TalkPlaces
{
    public const string Capsule="Capsule",Edge="Edge";
    public static readonly string[] All=[Capsule,Edge];
    public static string Normalize(string? place)=>place==Edge?Edge:Capsule;
    public static UiString? Label(string place)=>place switch{Capsule=>UiStrings.TalkPlaceCapsule,Edge=>UiStrings.TalkPlaceEdge,_=>null};
}

/// <summary><see cref="ScoutSettings.WidgetBounce"/> values.</summary>
public static class WidgetBounces
{
    public const string Soft="Soft",Lively="Lively";
    public static readonly string[] All=[Soft,Lively];
    public static string Normalize(string? bounce)=>bounce==Lively?Lively:Soft;
    public static UiString? Label(string bounce)=>bounce switch{Soft=>UiStrings.WidgetBounceSoft,Lively=>UiStrings.WidgetBounceLively,_=>null};
}

/// <summary><see cref="ScoutSettings.TimerTone"/> values: five of Scout's, a file of the user's, or nothing.</summary>
public static class TimerTones
{
    public const string Wood="wood",Marimba="marimba",Kalimba="kalimba",Harp="harp",Keys="keys",Own="own",Silence="silence";
    public static readonly string[] All=[Wood,Marimba,Kalimba,Harp,Keys,Own,Silence];
    public static string Normalize(string? tone)=>tone is not null&&Array.IndexOf(All,tone)>=0?tone:Wood;
    /// <summary>It comes with Scout.</summary>
    public static bool Included(string tone)=>tone is Wood or Marimba or Kalimba or Harp or Keys;
    public static UiString? Label(string tone)=>tone switch{Wood=>UiStrings.ToneWood,Marimba=>UiStrings.ToneMarimba,Kalimba=>UiStrings.ToneKalimba,Harp=>UiStrings.ToneHarp,Keys=>UiStrings.ToneKeys,Own=>UiStrings.ToneOwn,Silence=>UiStrings.ToneSilence,_=>null};
}

/// <summary><see cref="ScoutSettings.UpdateCheckMode"/> values.</summary>
public static class UpdateModes
{
    public const string Notify="Notify",Manual="Manual";
    public static UiString? Label(string mode)=>mode==Notify?UiStrings.UpdatesNotify:null;
}

/// <summary><see cref="ScoutSettings.UpdateChannel"/> values.</summary>
public static class UpdateChannels
{
    public const string All="All",Stable="Stable";
    public static string Normalize(string? value)=>string.Equals(value,Stable,StringComparison.OrdinalIgnoreCase)?Stable:All;
    public static UiString? Label(string channel)=>channel==Stable?UiStrings.UpdatesChannelStable:UiStrings.UpdatesChannelAll;
}

/// <summary>Phases reported in <see cref="IndexProgress.Current"/>. Content extraction reports
/// <see cref="UpdatingContent"/> or <see cref="UpdatingBatchContent"/> followed by its counters.</summary>
public static class IndexPhases
{
    public const string CheckingChanges="Comprobando cambios",MftNamesAvailable="Nombres MFT disponibles",NamesAvailable="Nombres disponibles",Done="Listo",UpdatingContent="Actualizando contenido",UpdatingBatchContent="Actualizando contenido del lote";
    public static string Display(string current,string? language)
    {
        if(current.StartsWith(UpdatingBatchContent,StringComparison.Ordinal))return ScoutLocalization.Text(UiStrings.PhaseUpdatingBatchContent,language)+current[UpdatingBatchContent.Length..];
        if(current.StartsWith(UpdatingContent,StringComparison.Ordinal))return ScoutLocalization.Text(UiStrings.PhaseUpdatingContent,language)+current[UpdatingContent.Length..];
        return current switch
        {
            CheckingChanges=>ScoutLocalization.Text(UiStrings.PhaseCheckingChanges,language),
            MftNamesAvailable=>ScoutLocalization.Text(UiStrings.PhaseMftNamesAvailable,language),
            NamesAvailable=>ScoutLocalization.Text(UiStrings.NamesAvailable,language),
            Done=>ScoutLocalization.Text(UiStrings.AboutDone,language),
            _=>current
        };
    }
}

/// <summary>Media evidence channels (<see cref="MediaEvidence.Channel"/>) and their display label.</summary>
public static class MediaChannels
{
    /// <summary>A media position as a player shows it: 0:42, 12:05 or 1:02:09.</summary>
    public static string Clock(double seconds)
    {
        var time=TimeSpan.FromSeconds(Math.Max(0,Math.Floor(seconds)));
        return time.TotalHours>=1?$"{(int)time.TotalHours}:{time.Minutes:D2}:{time.Seconds:D2}":$"{time.Minutes}:{time.Seconds:D2}";
    }
    public static string Label(string channel,int? page,double? start,double? end,string? language)
    {
        var name=channel switch{"image_visual"=>UiStrings.MediaVisualContent,"pdf_visual"=>UiStrings.MediaVisualPage,"pdf_text"=>UiStrings.MediaPdfText,"pdf_ocr"=>UiStrings.MediaPageOcrText,"audio_native" or "transcript_text"=>UiStrings.MediaAudio,"video_frame"=>UiStrings.MediaVideoFrame,_=>UiStrings.MediaGeneric};
        // Numbers keep the process culture, as the stored preview text always did.
        string position=page is int number?ScoutLocalization.Get(UiStrings.MediaAtPage,language,number.ToString()):
            start is double from?channel=="video_frame"?ScoutLocalization.Get(UiStrings.MediaAtInstant,language,from.ToString("F1")):ScoutLocalization.Get(UiStrings.MediaSpan,language,from.ToString("F1"),end?.ToString("F1")):"";
        return ScoutLocalization.Text(name,language)+position;
    }

    public static bool IsPdfCoveragePreview(string? preview,string? channel=null)
    {
        if(string.Equals(channel,"pdf_visual",StringComparison.Ordinal))return true;
        if(string.IsNullOrWhiteSpace(preview))return false;
        return StartsWithPageLabel(preview,UiStrings.MediaPdfText)
            ||StartsWithPageLabel(preview,UiStrings.MediaPageOcrText)
            ||StartsWithPageLabel(preview,UiStrings.MediaVisualPage);
    }

    static bool StartsWithPageLabel(string preview,UiString label)
    {
        foreach(string lang in new[]{"es-MX","en-US"})
        {
            string prefix=ScoutLocalization.Text(label,lang)+ScoutLocalization.Get(UiStrings.MediaAtPage,lang,"");
            if(preview.StartsWith(prefix,StringComparison.Ordinal))return true;
        }
        return false;
    }
}
