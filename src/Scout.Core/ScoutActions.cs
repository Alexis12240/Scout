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
        new("scout-updates","Buscar actualizaciones de Scout",CommandCategories.Scout,"\uE895","Comprobar nuevas versiones en el canal público firmado.","actualizar actualiza actualizaciones comprobar buscar version update updates check scout"),
        new("scout-about","Acerca de Scout",CommandCategories.Scout,"\uE946","Información y versión de la aplicación.","acerca sobre informacion info version creditos about scout"),
        new("scout-status","Estado y diagnóstico de Scout",CommandCategories.Scout,"\uE946","Progreso, dispositivo, memoria y detalles técnicos.","estado diagnostico progreso scout"),
        new("scout-preferences","Preferencias de Scout",CommandCategories.Scout,"\uE713","Atajo, apariencia y búsqueda local.","opciones ajustes configuracion scout preferencias atajo teclado inicio automatico arranque monitor barra compacta desplazamiento controles lucide tabler"),
        new("scout-appearance","Apariencia de Scout",CommandCategories.Scout,"\uE790","Cristal, tipografía y movimiento.","apariencia transparencia cristal scout tema movimiento animaciones"),
        new("scout-identity","Identidad de Scout",CommandCategories.Scout,"\uE790","Color e identidad visual de la mascota.","identidad mascota color colores acento icono scout"),
        new("scout-semantic-settings","Ajustes de semántica de Scout",CommandCategories.Scout,"\uE713","Dispositivo, alcance y procesamiento local.","configuracion semantica ajustes busqueda significado scout"),
        new("scout-favorites","Gestionar favoritos",CommandCategories.Scout,"\uE734","Fijados y frecuentes.","favoritos frecuentes fijados scout"),
        new("scout-ntfs","Núcleo de indexación NTFS",CommandCategories.Scout,"\uE72E","Consulta el estado de MFT/USN y completa la preparación de Scout cuando haga falta.","ntfs usn mft nucleo estado preparacion instalar indexacion rapida auxiliar permisos acceso volumen"),
        new("scout-storage","Almacenamiento de Scout",CommandCategories.Scout,"\uE7F1","Aplicación, índices y modelos.","almacenamiento espacio disco scout"),
        new("scout-center","Centrar ventana de Scout",CommandCategories.Scout,"\uE8A7","Centrar Scout en el área disponible de la pantalla actual.","centrar centro ventana posicion scout"),
        new("scout-resume","Reanudar indexación local",CommandCategories.Scout,"\uE768","Continuar el índice de archivos y sus actualizaciones automáticas.","reanudar continuar indice indexacion local archivos scout"),
        new("scout-refresh-apps","Actualizar lista de apps",CommandCategories.Scout,"\uE72C","Revisar las aplicaciones y sus accesos disponibles.","actualizar refrescar lista apps aplicaciones catalogo scout"),
        new("scout-semantic-start","Indexar por significado",CommandCategories.Scout,"\uE8D4","Iniciar o continuar los fragmentos pendientes.","semantica significado indexar iniciar reanudar scout"),
        new("scout-semantic-pause","Pausar semántica",CommandCategories.Scout,"\uE769","Conserva el progreso guardado.","pausar semantica embeddings scout"),
        new("scout-semantic-resume","Reanudar semántica",CommandCategories.Scout,"\uE768","Continuar la tarea pausada.","reanudar semantica embeddings scout"),
        new("scout-semantic-cancel","Cancelar tarea semántica",CommandCategories.Scout,"\uE71A","Detener el procesamiento conservando los fragmentos guardados.","cancelar detener tarea semantica embeddings scout"),
        new("scout-release-model","Liberar modelo de memoria",CommandCategories.Scout,"\uE945","Descargar el motor cuando no hay tareas ni consultas activas.","liberar descargar modelo memoria ram motor scout"),
        new("scout-mode-maximum","Activar Máximo rendimiento",CommandCategories.Scout,"\uE945","Calibrar lotes al cargar el motor CUDA.","maximo rendimiento rapido scout"),
        new("scout-mode-balanced","Activar modo Equilibrado",CommandCategories.Scout,"\uE945","Procesamiento continuo con lotes limitados.","equilibrado rendimiento scout"),
        new("scout-mode-economy","Activar modo Económico",CommandCategories.Scout,"\uE945","Un fragmento por solicitud y pausas breves.","economico ahorro rendimiento scout")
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
