namespace Scout.Core;

public static class ScoutActions
{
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
