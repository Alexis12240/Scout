namespace Scout.Core;

public sealed record WindowsCommandLaunch(string FileName,IReadOnlyList<string> Arguments,bool UseShellExecute=true);

/// <summary>Allowlisted Windows tool destinations. Search text never becomes a
/// command line, executable name, shell script, elevation verb or MMC argument.</summary>
public static class WindowsSystemCommands
{
    sealed record Tool(CommandSpec Command,string Executable,string? Console=null,bool UserAlias=false);
    static readonly Tool[] tools=
    [
        new(new("magnifier","Lupa",CommandCategories.Tools,"\uE71E","Abre la Lupa de Windows para ampliar la pantalla.","lupa magnifier magnify magnify.exe ampliar zoom abrir open"),"Magnify.exe"),
        new(new("on-screen-keyboard","Teclado en pantalla",CommandCategories.Tools,"\uE765","Abre el teclado en pantalla de Windows.","teclado pantalla virtual on screen keyboard onscreen keyboard osk osk.exe abrir open"),"osk.exe"),
        new(new("narrator","Narrador",CommandCategories.Tools,"\uE8D4","Abre el lector de pantalla Narrador de Windows.","narrador narrator narrator.exe lector pantalla screen reader abrir open"),"Narrator.exe"),
        new(new("character-map","Mapa de caracteres",CommandCategories.Tools,"\uE8D2","Abre el mapa de caracteres de Windows para consultar y copiar símbolos.","mapa caracteres character map charmap charmap.exe simbolos symbols abrir open"),"charmap.exe"),
        new(new("windows-calculator","Calculadora de Windows",CommandCategories.Tools,"\uE8EF","Abre la aplicación Calculadora de Windows.","calculadora calculator calc calc.exe abrir open"),"calc.exe"),
        new(new("notepad","Bloc de notas",CommandCategories.Tools,"\uE70B","Abre el Bloc de notas de Windows.","bloc notas bloc de notas notepad notepad.exe abrir open"),"notepad.exe"),
        new(new("disk-cleanup","Liberador de espacio en disco",CommandCategories.Tools,"\uE7F1","Abre la herramienta de Windows; tú eliges qué revisar o eliminar.","liberador espacio disco limpieza disk cleanup cleanmgr cleanmgr.exe abrir open"),"cleanmgr.exe"),
        new(new("device-manager","Administrador de dispositivos",CommandCategories.Tools,"\uE772","Consulta dispositivos, controladores y su estado en Windows.","device manager device mgr devmgmt devmgmt.msc dispositivos controladores drivers hardware abrir open show"),"mmc.exe","devmgmt.msc"),
        new(new("disk-management","Administración de discos",CommandCategories.Tools,"\uEDA2","Abre las unidades y particiones. Windows controla los permisos para modificarlas.","disk management disk manager diskmgmt diskmgmt.msc particiones partition partitions discos abrir open show"),"mmc.exe","diskmgmt.msc"),
        new(new("event-viewer","Visor de eventos",CommandCategories.Tools,"\uE9D9","Consulta los registros y eventos de Windows.","event viewer event logs eventvwr eventvwr.msc registros eventos logs abrir open show"),"mmc.exe","eventvwr.msc"),
        new(new("services","Servicios de Windows",CommandCategories.Tools,"\uE713","Consulta los servicios. Windows solicita los permisos necesarios al realizar cambios.","services services.msc servicios windows abrir open show"),"mmc.exe","services.msc"),
        new(new("computer-management","Administración de equipos",CommandCategories.Tools,"\uE770","Abre las herramientas de administración del equipo.","computer management compmgmt compmgmt.msc administracion equipos equipo abrir open show"),"mmc.exe","compmgmt.msc"),
        new(new("system-information","Información del sistema",CommandCategories.Tools,"\uE946","Consulta el hardware, los componentes y la configuración del sistema.","system information msinfo32 msinfo32.exe informacion sistema hardware especificaciones abrir open show"),"msinfo32.exe"),
        new(new("resource-monitor","Monitor de recursos",CommandCategories.Tools,"\uE9D9","Consulta el uso de CPU, memoria, disco y red.","resource monitor resmon resmon.exe monitor recursos rendimiento abrir open show"),"resmon.exe"),
        new(new("control-panel","Panel de control",CommandCategories.Tools,"\uE713","Abre el Panel de control clásico de Windows.","control panel control.exe panel control clasico abrir open show"),"control.exe"),
        new(new("windows-terminal","Windows Terminal",CommandCategories.Tools,"\uE756","Abre Windows Terminal; si no está disponible, abre PowerShell.","windows terminal wt wt.exe terminal windows abrir open show"),"wt.exe",UserAlias:true)
    ];
    public static IReadOnlyList<CommandSpec> Commands {get;}=Array.AsReadOnly(tools.Select(t=>t.Command).ToArray());
    static readonly (string Id,string[] Queries)[] exactQueries=
    [
        ("magnifier",["lupa","magnifier","magnify","magnify.exe"]),
        ("on-screen-keyboard",["teclado en pantalla","teclado virtual","on screen keyboard","on-screen keyboard","osk","osk.exe"]),
        ("narrator",["narrador","narrator","narrator.exe","lector de pantalla","screen reader"]),
        ("character-map",["mapa de caracteres","character map","charmap","charmap.exe"]),
        ("windows-calculator",["calculadora","calculadora de Windows","calculator","calc","calc.exe"]),
        ("notepad",["bloc de notas","notepad","notepad.exe"]),
        ("disk-cleanup",["liberador de espacio en disco","disk cleanup","cleanmgr","cleanmgr.exe"]),
        ("device-manager",["device manager","device mgr","administrador de dispositivos","devmgmt","devmgmt.msc"]),
        ("disk-management",["disk management","disk manager","administración de discos","diskmgmt","diskmgmt.msc"]),
        ("event-viewer",["event viewer","visor de eventos","eventvwr","eventvwr.msc"]),
        ("services",["windows services","servicios de Windows","services.msc"]),
        ("computer-management",["computer management","administración de equipos","compmgmt","compmgmt.msc"]),
        ("system-information",["system information","información del sistema","msinfo32","msinfo32.exe"]),
        ("resource-monitor",["resource monitor","monitor de recursos","resmon","resmon.exe"]),
        ("control-panel",["control panel","panel de control","control.exe"]),
        ("windows-terminal",["windows terminal","terminal Windows","wt","wt.exe"]),
        ("screenshot",["captura de pantalla","recorte de pantalla","capturar pantalla","screenshot","snipping tool","screen capture"]),
        ("taskmgr",["task manager","administrador de tareas","taskmgr","taskmgr.exe"]),
        ("terminal",["powershell","powershell 7","pwsh","pwsh.exe"])
    ];
    /// <summary>Only explicit tool phrases suppress unnecessary inference. This
    /// is an intent hint, never permission to execute or hide file/FTS matches.</summary>
    public static string? ExactIntent(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        // Explicit configuration queries must keep their Settings destination.
        if(IsSettingsIntent(query))return null;
        string subject=Ranking.Normalize(ActionLanguageCatalog.Subject(query)).Trim();
        if(subject.Length==0)return null;
        foreach(var entry in exactQueries)
            if(entry.Queries.Any(alias=>Ranking.Normalize(ActionLanguageCatalog.Subject(alias)).Trim()==subject))return entry.Id;
        return null;
    }
    public static bool IsSettingsIntent(string query)=>System.Text.RegularExpressions.Regex.IsMatch(
        Ranking.Normalize(query),@"\b(configurar|configuracion|configuraciones|ajuste|ajustes|settings|setting|configure|configuration|preferences|preferencias)\b");
    // Typo tolerance belongs to the small tool vocabulary, not file ranking or
    // arbitrary shell input. Every subject token must match; extra words and
    // explicit Settings requests retain their ordinary search behavior.
    public static string? SuggestedIntent(string query)
    {
        if(query.Length>120||IsSettingsIntent(query))return null;
        if(ExactIntent(query) is {} exact)return exact;
        var words=ActionLanguageCatalog.Subject(query).Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(words.Length is 0 or >6)return null;
        foreach(var entry in exactQueries)
        foreach(var alias in entry.Queries)
        {
            var target=ActionLanguageCatalog.Subject(alias).Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(target.Length!=words.Length)continue;
            int errors=0;bool valid=true;
            for(int i=0;i<words.Length;i++)
            {
                if(target[i].StartsWith(words[i],StringComparison.Ordinal)&&words[i].Length>=3)continue;
                if(target[i]==words[i])continue;
                int limit=words[i].Length>=9?2:words[i].Length>=5?1:0;
                if(limit==0||Math.Abs(target[i].Length-words[i].Length)>limit){valid=false;break;}
                int distance=EditDistance(words[i],target[i]);errors+=distance;
                if(distance>limit||errors>2){valid=false;break;}
            }
            if(valid)return entry.Id;
        }
        return null;
    }
    static int EditDistance(string a,string b)
    {
        var previous=Enumerable.Range(0,b.Length+1).ToArray();var next=new int[b.Length+1];
        for(int i=1;i<=a.Length;i++){next[0]=i;for(int j=1;j<=b.Length;j++)next[j]=Math.Min(Math.Min(next[j-1]+1,previous[j]+1),previous[j-1]+(a[i-1]==b[j-1]?0:1));(previous,next)=(next,previous);}
        return previous[b.Length];
    }
    // While typing a known utility, avoid loading a model for an unfinished name.
    // This is a search hint only; execution still requires selecting a command.
    public static bool IsToolQuery(string query)
    {
        if(IsSettingsIntent(query))return false;
        string subject=Ranking.Normalize(ActionLanguageCatalog.Subject(query)).Trim();
        return subject.Length>=3&&(SuggestedIntent(query) is not null||exactQueries.Any(entry=>entry.Queries.Any(alias=>Ranking.Normalize(ActionLanguageCatalog.Subject(alias)).Trim().StartsWith(subject,StringComparison.Ordinal))));
    }
    public static bool TryCreateLaunch(string id,string systemDirectory,string localAppData,out WindowsCommandLaunch? launch)
    {
        launch=null;
        var tool=tools.SingleOrDefault(t=>t.Command.Id==id);
        // Existing task manager keeps its ID and catalogue entry, but gains a
        // fixed system-directory destination instead of a PATH search.
        if(tool is null&&id=="taskmgr")
        {ValidateDirectory(systemDirectory);launch=new(Path.Combine(systemDirectory,"taskmgr.exe"),Array.Empty<string>());return true;}
        if(tool is null)return false;
        ValidateDirectory(systemDirectory);
        if(tool.UserAlias)ValidateDirectory(localAppData);
        string executable=tool.UserAlias?Path.Combine(localAppData,"Microsoft","WindowsApps",tool.Executable):Path.Combine(systemDirectory,tool.Executable);
        var arguments=tool.Console is null?Array.Empty<string>():new[]{Path.Combine(systemDirectory,tool.Console)};
        launch=new(executable,Array.AsReadOnly(arguments));return true;
    }
    static void ValidateDirectory(string path)
    {
        if(string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path))throw new ArgumentException("Se requiere un directorio absoluto del sistema.",nameof(path));
    }
}
