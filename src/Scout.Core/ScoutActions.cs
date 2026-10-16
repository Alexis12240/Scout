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
        var fillers=new HashSet<string>("quiero quisiera necesito ver abrir abre mostrar muestra cambiar cambia cambio modificar modifica editar personalizar personaliza poner pon usar como donde puedo puede podemos se hace hago acceder entrar llevar llevame ir me la las el los de del al a un una mis mi su sus para por favor scout".Split(' '));
        var meaningful=words.Where(w=>!fillers.Contains(w)).ToArray();
        if(meaningful.Length==0)return null;
        bool Match(string word,string[] roots)=>word.Length>=4&&roots.Any(root=>word.StartsWith(root,StringComparison.Ordinal));
        string[] appearance={"aparien","aspect","interfaz","transpar","cristal","color","tema","tipograf","fuent","diseno","fondo"};
        string[] preferences={"config","ajust","opcio","preferenc"};
        var appearanceValues=new HashSet<string>(new[]{"oscuro","oscura","claro","clara","letra","letras","tamano","opacidad","animacion","animaciones"});
        if(meaningful.All(w=>Match(w,appearance)||Match(w,preferences)||appearanceValues.Contains(w))&&meaningful.Any(w=>Match(w,appearance)||appearanceValues.Contains(w)))return "scout-appearance";
        if(meaningful.All(w=>Match(w,preferences)))return "scout-preferences";
        return null;
    }
    public static int Score(CommandSpec command,string query,int uses=0)=>command.Id==Intent(query)?3000+Math.Min(uses,20)*8:Ranking.Score(command.Title,query,uses,command.Aliases);
    public static IReadOnlyList<CommandSpec> All {get;} = new CommandSpec[]
    {
        new("scout-status","Estado y diagnóstico de Scout","Scout","\uE946","Progreso, dispositivo, memoria y detalles técnicos.","estado diagnostico progreso scout"),
        new("scout-preferences","Preferencias de Scout","Scout","\uE713","Atajo, apariencia y búsqueda local.","opciones ajustes configuracion scout preferencias"),
        new("scout-appearance","Apariencia de Scout","Scout","\uE790","Cristal, tipografía e iconos.","apariencia transparencia cristal scout tema"),
        new("scout-favorites","Gestionar favoritos","Scout","\uE734","Fijados y frecuentes.","favoritos frecuentes fijados scout"),
        new("scout-storage","Almacenamiento de Scout","Scout","\uE7F1","Aplicación, índices y modelos.","almacenamiento espacio disco scout"),
        new("scout-semantic-start","Indexar por significado","Scout","\uE8D4","Iniciar o continuar los fragmentos pendientes.","semantica significado indexar iniciar reanudar scout"),
        new("scout-semantic-pause","Pausar semántica","Scout","\uE769","Conserva el progreso guardado.","pausar semantica embeddings scout"),
        new("scout-semantic-resume","Reanudar semántica","Scout","\uE768","Continuar la tarea pausada.","reanudar semantica embeddings scout"),
        new("scout-mode-maximum","Activar Máximo rendimiento","Scout","\uE945","Calibrar lotes al cargar el motor CUDA.","maximo rendimiento rapido scout"),
        new("scout-mode-balanced","Activar modo Equilibrado","Scout","\uE945","Procesamiento continuo con lotes limitados.","equilibrado rendimiento scout"),
        new("scout-mode-economy","Activar modo Económico","Scout","\uE945","Un fragmento por solicitud y pausas breves.","economico ahorro rendimiento scout")
    };
    public static string? Mode(string id)=>id switch{"scout-mode-maximum"=>"Máximo rendimiento","scout-mode-balanced"=>"Equilibrado","scout-mode-economy"=>"Economico",_=>null};
    public static bool Available(string id,bool busy,bool paused)=>id switch
    {
        "scout-semantic-start"=>!busy,
        "scout-semantic-pause"=>busy&&!paused,
        "scout-semantic-resume"=>busy&&paused,
        _=>true
    };
}
