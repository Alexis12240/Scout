namespace Scout.Core;

public static class ScoutActions
{
    // A small, deterministic intent vocabulary. Unknown subjects keep normal
    // matching, so "configurar sonido" is not claimed as Scout preferences.
    public static string? Intent(string query)
    {
        var words=System.Text.RegularExpressions.Regex.Matches(Ranking.Normalize(query),@"[\p{L}\p{N}]+").Select(m=>m.Value).ToArray();
        // Keep unknown subjects and negation: they must not become a request to
        // configure Scout simply because a familiar word appears in the sentence.
        var fillers=new HashSet<string>("quiero quisiera necesito ver abrir abre mostrar muestra cambiar cambia cambio modificar modifica editar personalizar personaliza poner pon usar como donde cual que es tengo instalado instalada puedo puede podemos se hace hago acceder entrar llevar llevame ir me la las el los de del al a un una mis mi su sus para por favor scout".Split(' '));
        var meaningful=words.Where(w=>!fillers.Contains(w)).ToArray();
        if(meaningful.Length==0)return null;
        bool Match(string word,string[] roots)=>word.Length>=4&&roots.Any(root=>word.StartsWith(root,StringComparison.Ordinal));
        string[] appearance={"aparien","aspect","interfaz","transpar","cristal","color","tema","tipograf","fuent","diseno","fondo"};
        string[] preferences={"config","ajust","opcio","preferenc"};
        if(meaningful.All(w=>w.Length>=5&&("actualizaciones".StartsWith(w,StringComparison.Ordinal)||"actualizar".StartsWith(w,StringComparison.Ordinal))||w is "buscar" or "comprobar" or "updates" or "update" or "check")&&meaningful.Any(w=>w.StartsWith("actualiz",StringComparison.Ordinal)||w is "updates" or "update"))return "scout-updates";
        string[] about={"acerca","sobre","informacion","info","version","credito","about"};
        if(meaningful.All(w=>about.Any(a=>w==a||a.StartsWith(w,StringComparison.Ordinal)&&w.Length>=4)))return "scout-about";
        string[] identity={"identidad","mascota","icono","iconos","color","colores","acento"};
        if(meaningful.All(w=>identity.Contains(w)||Match(w,preferences))&&meaningful.Any(identity.Contains))return "scout-identity";
        string[] semantic={"semantica","semantico","significado","busqueda"};
        if(meaningful.All(w=>semantic.Contains(w)||Match(w,preferences))&&meaningful.Any(w=>w is "semantica" or "semantico" or "significado"))return "scout-semantic-settings";
        var appearanceValues=new HashSet<string>(new[]{"oscuro","oscura","claro","clara","letra","letras","tamano","opacidad","animacion","animaciones"});
        if(meaningful.All(w=>Match(w,appearance)||Match(w,preferences)||appearanceValues.Contains(w))&&meaningful.Any(w=>Match(w,appearance)||appearanceValues.Contains(w)))return "scout-appearance";
        if(meaningful.All(w=>Match(w,preferences)))return "scout-preferences";
        return null;
    }
    public static int Score(CommandSpec command,string query,int uses=0)=>command.Id==Intent(query)?3000+Math.Min(uses,20)*8:command.Id.StartsWith("scout-pref-",StringComparison.Ordinal)?ScoutPreferenceCatalog.Score(command,query,uses):ActionLanguageCatalog.Score(command,query,uses);
    public static IReadOnlyList<CommandSpec> All {get;} = new CommandSpec[]
    {
        new("scout-updates",UiStrings.CommandScoutUpdatesTitle,CommandCategories.Scout,"\uE895",UiStrings.CommandScoutUpdatesDetail,"actualizar actualiza actualizaciones comprobar buscar version update updates check scout"),
        new("scout-about",UiStrings.CommandScoutAboutTitle,CommandCategories.Scout,"\uE946",UiStrings.CommandScoutAboutDetail,"acerca sobre informacion info version creditos about scout"),
        new("scout-status",UiStrings.CommandScoutStatusTitle,CommandCategories.Scout,"\uE946",UiStrings.CommandScoutStatusDetail,"estado diagnostico progreso scout"),
        new("scout-preferences",UiStrings.CommandScoutPreferencesTitle,CommandCategories.Scout,"\uE713",UiStrings.CommandScoutPreferencesDetail,"opciones ajustes configuracion scout preferencias atajo teclado inicio automatico arranque monitor barra compacta desplazamiento controles lucide tabler"),
        new("scout-appearance",UiStrings.CommandScoutAppearanceTitle,CommandCategories.Scout,"\uE790",UiStrings.CommandScoutAppearanceDetail,"apariencia transparencia cristal scout tema movimiento animaciones"),
        new("scout-identity",UiStrings.CommandScoutIdentityTitle,CommandCategories.Scout,"\uE790",UiStrings.CommandScoutIdentityDetail,"identidad mascota color colores acento icono scout"),
        new("scout-semantic-settings",UiStrings.CommandScoutSemanticSettingsTitle,CommandCategories.Scout,"\uE713",UiStrings.CommandScoutSemanticSettingsDetail,"configuracion semantica ajustes busqueda significado scout"),
        new("scout-favorites",UiStrings.CommandScoutFavoritesTitle,CommandCategories.Scout,"\uE734",UiStrings.CommandScoutFavoritesDetail,"favoritos frecuentes fijados scout"),
        new("scout-ntfs",UiStrings.CommandScoutNtfsTitle,CommandCategories.Scout,"\uE72E",UiStrings.CommandScoutNtfsDetail,"ntfs usn mft nucleo estado preparacion instalar indexacion rapida auxiliar permisos acceso volumen"),
        new("scout-storage",UiStrings.CommandScoutStorageTitle,CommandCategories.Scout,"\uE7F1",UiStrings.CommandScoutStorageDetail,"almacenamiento espacio disco scout"),
        new("scout-center",UiStrings.CommandScoutCenterTitle,CommandCategories.Scout,"\uE8A7",UiStrings.CommandScoutCenterDetail,"centrar centro ventana posicion scout"),
        new("scout-resume",UiStrings.CommandScoutResumeTitle,CommandCategories.Scout,"\uE768",UiStrings.CommandScoutResumeDetail,"reanudar continuar indice indexacion local archivos scout"),
        new("scout-refresh-apps",UiStrings.CommandScoutRefreshAppsTitle,CommandCategories.Scout,"\uE72C",UiStrings.CommandScoutRefreshAppsDetail,"actualizar refrescar lista apps aplicaciones catalogo scout"),
        new("scout-semantic-start",UiStrings.CommandScoutSemanticStartTitle,CommandCategories.Scout,"\uE8D4",UiStrings.CommandScoutSemanticStartDetail,"semantica significado indexar iniciar reanudar scout"),
        new("scout-semantic-pause",UiStrings.CommandScoutSemanticPauseTitle,CommandCategories.Scout,"\uE769",UiStrings.CommandScoutSemanticPauseDetail,"pausar semantica embeddings scout"),
        new("scout-semantic-resume",UiStrings.CommandScoutSemanticResumeTitle,CommandCategories.Scout,"\uE768",UiStrings.CommandScoutSemanticResumeDetail,"reanudar semantica embeddings scout"),
        new("scout-semantic-cancel",UiStrings.CommandScoutSemanticCancelTitle,CommandCategories.Scout,"\uE71A",UiStrings.CommandScoutSemanticCancelDetail,"cancelar detener tarea semantica embeddings scout"),
        new("scout-release-model",UiStrings.CommandScoutReleaseModelTitle,CommandCategories.Scout,"\uE945",UiStrings.CommandScoutReleaseModelDetail,"liberar descargar modelo memoria ram motor scout"),
        new("scout-mode-maximum",UiStrings.CommandScoutModeMaximumTitle,CommandCategories.Scout,"\uE945",UiStrings.CommandScoutModeMaximumDetail,"maximo rendimiento rapido scout"),
        new("scout-mode-balanced",UiStrings.CommandScoutModeBalancedTitle,CommandCategories.Scout,"\uE945",UiStrings.CommandScoutModeBalancedDetail,"equilibrado rendimiento scout"),
        new("scout-mode-economy",UiStrings.CommandScoutModeEconomyTitle,CommandCategories.Scout,"\uE945",UiStrings.CommandScoutModeEconomyDetail,"economico ahorro rendimiento scout")
    };
    public static string? Mode(string id)=>id switch{"scout-mode-maximum"=>SemanticModes.Maximum,"scout-mode-balanced"=>SemanticModes.Balanced,"scout-mode-economy"=>SemanticModes.Economy,_=>null};
    public static bool Available(string id,bool busy,bool paused,bool localBusy=false,bool localPaused=false,bool queryBusy=false,bool hasModel=true)=>id switch
    {
        "scout-semantic-start"=>!busy,
        "scout-semantic-pause"=>busy&&!paused,
        "scout-semantic-resume"=>busy&&paused,
        "scout-semantic-cancel"=>busy,
        "scout-release-model"=>!busy&&!queryBusy&&hasModel,
        "scout-index"=>!localBusy,
        "scout-pause"=>!localPaused,
        "scout-resume"=>localPaused&&!localBusy,
        _=>true
    };
}
