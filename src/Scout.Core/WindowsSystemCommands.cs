namespace Scout.Core;

public sealed record WindowsCommandLaunch(string FileName,IReadOnlyList<string> Arguments,bool UseShellExecute=true);

/// <summary>Allowlisted Windows tool destinations. Search text never becomes a
/// command line, executable name, shell script, elevation verb or MMC argument.</summary>
public static class WindowsSystemCommands
{
    sealed record Tool(CommandSpec Command,string Executable,string? Console=null,bool UserAlias=false);
    static readonly Tool[] tools=
    [
        new(new("device-manager","Administrador de dispositivos","Herramientas","\uE772","Consulta dispositivos, controladores y su estado en Windows.","device manager device mgr devmgmt devmgmt.msc dispositivos controladores drivers hardware abrir open show"),"mmc.exe","devmgmt.msc"),
        new(new("disk-management","Administración de discos","Herramientas","\uEDA2","Abre las unidades y particiones. Windows controla los permisos para modificarlas.","disk management disk manager diskmgmt diskmgmt.msc particiones partition partitions discos abrir open show"),"mmc.exe","diskmgmt.msc"),
        new(new("event-viewer","Visor de eventos","Herramientas","\uE9D9","Consulta los registros y eventos de Windows.","event viewer event logs eventvwr eventvwr.msc registros eventos logs abrir open show"),"mmc.exe","eventvwr.msc"),
        new(new("services","Servicios de Windows","Herramientas","\uE713","Consulta los servicios. Windows solicita los permisos necesarios al realizar cambios.","services services.msc servicios windows abrir open show"),"mmc.exe","services.msc"),
        new(new("computer-management","Administración de equipos","Herramientas","\uE770","Abre las herramientas de administración del equipo.","computer management compmgmt compmgmt.msc administracion equipos equipo abrir open show"),"mmc.exe","compmgmt.msc"),
        new(new("system-information","Información del sistema","Herramientas","\uE946","Consulta el hardware, los componentes y la configuración del sistema.","system information msinfo32 msinfo32.exe informacion sistema hardware especificaciones abrir open show"),"msinfo32.exe"),
        new(new("resource-monitor","Monitor de recursos","Herramientas","\uE9D9","Consulta el uso de CPU, memoria, disco y red.","resource monitor resmon resmon.exe monitor recursos rendimiento abrir open show"),"resmon.exe"),
        new(new("control-panel","Panel de control","Herramientas","\uE713","Abre el Panel de control clásico de Windows.","control panel control.exe panel control clasico abrir open show"),"control.exe"),
        new(new("windows-terminal","Windows Terminal","Herramientas","\uE756","Abre Windows Terminal; si no está disponible, abre PowerShell.","windows terminal wt wt.exe terminal windows abrir open show"),"wt.exe",UserAlias:true)
    ];
    public static IReadOnlyList<CommandSpec> Commands {get;}=Array.AsReadOnly(tools.Select(t=>t.Command).ToArray());
    static readonly (string Id,string[] Queries)[] exactQueries=
    [
        ("device-manager",["device manager","device mgr","administrador de dispositivos","devmgmt","devmgmt.msc"]),
        ("disk-management",["disk management","disk manager","administración de discos","diskmgmt","diskmgmt.msc"]),
        ("event-viewer",["event viewer","visor de eventos","eventvwr","eventvwr.msc"]),
        ("services",["windows services","servicios de Windows","services.msc"]),
        ("computer-management",["computer management","administración de equipos","compmgmt","compmgmt.msc"]),
        ("system-information",["system information","información del sistema","msinfo32","msinfo32.exe"]),
        ("resource-monitor",["resource monitor","monitor de recursos","resmon","resmon.exe"]),
        ("control-panel",["control panel","panel de control","control.exe"]),
        ("windows-terminal",["windows terminal","terminal Windows","wt","wt.exe"]),
        ("taskmgr",["task manager","administrador de tareas","taskmgr","taskmgr.exe"]),
        ("terminal",["powershell","powershell 7","pwsh","pwsh.exe"])
    ];
    /// <summary>Only explicit tool phrases suppress unnecessary inference. This
    /// is an intent hint, never permission to execute or hide file/FTS matches.</summary>
    public static string? ExactIntent(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        string subject=Ranking.Normalize(ActionLanguageCatalog.Subject(query)).Trim();
        if(subject.Length==0)return null;
        foreach(var entry in exactQueries)
            if(entry.Queries.Any(alias=>Ranking.Normalize(ActionLanguageCatalog.Subject(alias)).Trim()==subject))return entry.Id;
        return null;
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
