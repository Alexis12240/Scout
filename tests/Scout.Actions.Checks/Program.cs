using Scout.Core;
int checks=0;
void Check(bool result,string name){if(!result)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
var activity=new LauncherActivity(false,false,false,false,false,false,"Economico");
var uses=new Dictionary<string,int>();
foreach(var (query,title) in new[]{("idioma",UiStrings.SettingsLanguage),("language",UiStrings.SettingsLanguage),("idiomas",UiStrings.SettingsLanguage),("tipografia",UiStrings.SettingsFont),("oscurecimiento",UiStrings.SettingsTint),("monitor de apertura",UiStrings.SettingsMonitor),("modelo nativo",UiStrings.SettingsModel)})
    Check(LauncherSelection.Commands(query,"Todo",false,activity,uses).FirstOrDefault()?.Id==ScoutPreferenceCatalog.All.Single(entry=>entry.Title==title).Id,"Scout's own setting is directly discoverable: "+query);
Check(LauncherSelection.Commands("idioma windows","Todo",false,activity,uses).All(command=>!command.Id.StartsWith("scout-pref-")),"an explicit Windows language request is not claimed by Scout preferences");
foreach(var (query,id) in new[]{
    ("lupa","magnifier"),("lup","magnifier"),("abrir lupa","magnifier"),("magnifier","magnifier"),("magnify.exe","magnifier"),
    ("teclado en pantalla","on-screen-keyboard"),("on screen keyboard","on-screen-keyboard"),("osk.exe","on-screen-keyboard"),
    ("narrador","narrator"),("narrator","narrator"),("mapa de caracteres","character-map"),("character map","character-map"),
    ("calculadora","windows-calculator"),("calculator","windows-calculator"),("bloc de notas","notepad"),("notepad","notepad"),
    ("liberador de espacio en disco","disk-cleanup"),("disk cleanup","disk-cleanup"),
    ("device manager","device-manager"),("administrador de dispositivos","device-manager"),("devmgmt","device-manager"),("devmgmt.msc","device-manager"),
    ("open device manager","device-manager"),("abrir administrador de dispositivos","device-manager"),("gestionnaire peripheriques","device-manager"),
    ("disk management","disk-management"),("administración de discos","disk-management"),("diskmgmt.msc","disk-management"),
    ("event viewer","event-viewer"),("visor de eventos","event-viewer"),("eventvwr.msc","event-viewer"),
    ("services","services"),("services.msc","services"),("servicios de windows","services"),
    ("computer management","computer-management"),("compmgmt.msc","computer-management"),
    ("system information","system-information"),("msinfo32","system-information"),
    ("resource monitor","resource-monitor"),("resmon","resource-monitor"),
    ("control panel","control-panel"),("panel de control","control-panel"),
    ("windows terminal","windows-terminal"),("wt.exe","windows-terminal"),
    ("task manager","taskmgr"),("administrador de tareas","taskmgr"),
    ("administrados de tareas","taskmgr"),("administrador de tare","taskmgr"),("task managr","taskmgr"),
    ("actualiza","scout-updates"),("buscar actualizaciones","scout-updates"),("check updates","scout-updates")})
{
    var matches=LauncherSelection.Commands(query,"Todo",SettingsCatalog.IsCategoryQuery(query),activity,uses);
    Check(matches.FirstOrDefault()?.Id==id,$"launcher resolves '{query}' to '{id}' without an application scan");
}
Check(CommandCatalog.All.Select(c=>c.Id).Distinct(StringComparer.Ordinal).Count()==CommandCatalog.All.Count,"Windows tools keep unique stable IDs across system Scout and settings catalogues");
foreach(string query in new[]{"configurar lupa","ajustes de lupa","magnifier settings"})
    Check(LauncherSelection.Commands(query,"Todo",false,activity,uses).FirstOrDefault()?.Id=="win:magnifier","explicit settings intent remains separate from launching Magnifier: "+query);
Check(LauncherSelection.Commands("lupa","Todo",false,activity,new Dictionary<string,int>{{"cmd:win:magnifier",999}}).First().Id=="magnifier","prior settings usage cannot outrank an exact tool request");
Check(LauncherSelection.Commands("device manager","Archivos",false,activity,uses).Count==0,"file-only mode does not become a system-tool invocation");
var filteredSettingsIds = new HashSet<string>(StringComparer.Ordinal) { "settings-sound", "settings-display", "settings-wifi", "settings-bluetooth", "settings-power", "settings-apps" };
Check(LauncherSelection.Commands("", SearchModes.System, false, activity, uses).All(c => !filteredSettingsIds.Contains(c.Id))
    && LauncherSelection.Commands("settings", SearchModes.All, false, activity, uses).All(c => !filteredSettingsIds.Contains(c.Id)),
    "permanently filtered legacy settings-* commands are excluded before scoring");
Check(LauncherSelection.Commands("", SearchModes.All, false, activity, uses).Select(c => c.Id)
    .SequenceEqual(["scout-status", "scout-favorites", "scout-preferences", "desktop", "play-pause"]),
    "empty All query returns the fixed default home commands directly");
foreach(string query in new[]{"device man","administrador de dis","magnifi","lupa"})
    Check(WindowsSystemCommands.IsToolQuery(query),"unfinished local utility name avoids model inference: "+query);
foreach(string query in new[]{"device manager documentation","configurar lupa","no abrir administrador de dispositivos","devuelve mis archivos"})
    Check(!WindowsSystemCommands.IsToolQuery(query),"prose/configuration does not become a utility prefix: "+query);
foreach(string query in new[]{"administrados de tareas documento","no administrador de tareas","task manager manual","administrador de gatos"})
    Check(WindowsSystemCommands.SuggestedIntent(query) is null,"typo tolerance retains complete subject and rejects prose: "+query);
Check(ScoutActions.Intent("actualizar windows") is null&&ScoutActions.Intent("actualizar lista apps") is null,"Scout update intent does not claim Windows Update or app catalogue refresh");
Check(LauncherSelection.Commands("no abrir administrador de dispositivos","Todo",false,activity,uses).All(c=>c.Id!="device-manager"),"negated tool phrase does not turn into an execution intent");
string system=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"scout-system-fixture")),local=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"scout-local-fixture"));
Check(WindowsSystemCommands.TryCreateLaunch("device-manager",system,local,out var device)
    &&device!.FileName==Path.Combine(system,"mmc.exe")&&device.Arguments.SequenceEqual(new[]{Path.Combine(system,"devmgmt.msc")}),"device manager resolves to fixed MMC binary plus one fixed absolute console argument");
foreach(var id in new[]{"disk-management","event-viewer","services","computer-management"})
{
    Check(WindowsSystemCommands.TryCreateLaunch(id,system,local,out var console)&&console!.FileName==Path.Combine(system,"mmc.exe")
        &&console.Arguments.Count==1&&Path.GetDirectoryName(console.Arguments[0])==system&&Path.GetExtension(console.Arguments[0])==".msc",id+" stays inside the fixed MMC console allowlist");
}
Check(WindowsSystemCommands.TryCreateLaunch("taskmgr",system,local,out var task)&&task!.FileName==Path.Combine(system,"taskmgr.exe")&&task.Arguments.Count==0,"existing task manager uses system path instead of PATH or the working directory");
foreach(var (id,executable) in new[]{("magnifier","Magnify.exe"),("on-screen-keyboard","osk.exe"),("narrator","Narrator.exe"),("character-map","charmap.exe"),("windows-calculator","calc.exe"),("notepad","notepad.exe"),("disk-cleanup","cleanmgr.exe")})
    Check(WindowsSystemCommands.TryCreateLaunch(id,system,local,out var utility)&&utility!.FileName==Path.Combine(system,executable)&&utility.Arguments.Count==0,"utility resolves to fixed local executable with no query arguments: "+id);
Check(WindowsSystemCommands.TryCreateLaunch("windows-terminal",system,local,out var terminal)&&terminal!.FileName==Path.Combine(local,"Microsoft","WindowsApps","wt.exe")&&terminal.Arguments.Count==0,"Windows Terminal uses the fixed per-user execution alias without commands");
foreach(string untrusted in new[]{"devmgmt.msc;shutdown /s","device-manager --runas","mmc.exe","../device-manager","Device-Manager","cmd /c whoami","powershell -command anything"})
    Check(!WindowsSystemCommands.TryCreateLaunch(untrusted,system,local,out _),"unregistered executable or injected tool ID is rejected: "+untrusted);
bool rejected=false;try{WindowsSystemCommands.TryCreateLaunch("device-manager","relative-system",local,out _);}catch(ArgumentException){rejected=true;}
Check(rejected,"platform adapter cannot resolve registered tools through a relative system directory");
Check(WindowsSystemCommands.Commands.All(c=>!c.Confirm),"opening a management console adds no automatic modification or elevation action");
Check(WindowsSystemCommands.Commands.All(c=>!string.IsNullOrWhiteSpace(ActionLanguageCatalog.Aliases(c.Id))),"new Windows tools participate in the editable multilingual alias catalogue");
Check(LauncherSelection.Commands("powershell","Todo",false,activity,uses).Any(c=>c.Id=="terminal"),"existing PowerShell command remains discoverable alongside Windows Terminal");
foreach(var (query,id) in new[]{("device manager","device-manager"),("abrir administrador de dispositivos","device-manager"),("devmgmt.msc","device-manager"),("disk management","disk-management"),("show event viewer","event-viewer"),("system information","system-information"),("Windows Terminal","windows-terminal"),("powershell","terminal"),("taskmgr.exe","taskmgr")})
    Check(WindowsSystemCommands.ExactIntent(query)==id,"explicit Windows tool intent can skip model work: "+query);
foreach(string query in new[]{"device manager manual PDF","problemas con servicios","no abrir administrador de dispositivos","not device manager","my windows terminal project notes","services","windows"})
    Check(WindowsSystemCommands.ExactIntent(query) is null,"ordinary or negated query retains name FTS and semantic search: "+query);
var ntfs=CommandCatalog.All.Single(c=>c.Id=="scout-ntfs");
Check(ntfs.Title=="Lectura rápida del disco"&&new[]{"instalar ntfs","mft","usn","indexacion rapida"}.All(q=>ScoutActions.Score(ntfs,q)>int.MinValue),"integrated NTFS status command keeps old discovery aliases without presenting an optional auxiliary");
foreach(var (query,id) in new[]{("abrir descargas","downloads"),("open downloads","downloads"),("mostrar documentos por favor","documents"),("abrir explorador de archivos","explorer")})
    Check(LauncherSelection.Commands(query,"Todo",false,activity,uses).FirstOrDefault()?.Id==id,$"non-win command accepts opening verb fallback: '{query}' -> '{id}'");
Check(LauncherSelection.Commands("no abrir descargas","Todo",false,activity,uses).All(c=>c.Id!="downloads"),"negated opening verb never invokes non-win command");
Check(ActionLanguageCatalog.Score(CommandCatalog.All.Single(c=>c.Id=="downloads"),"configurar descargas",0)==int.MinValue,"non-win command never strips configuration terms");
foreach(var (query,id) in new[]{("ahorro de bateria","win:energysaver"),("ahorro de energía","win:energysaver"),("energy saver","win:energysaver"),("modo avion","win:airplane"),("airplane mode","win:airplane"),("subtitulos en vivo","win:captions"),("live captions","win:captions")})
    Check(LauncherSelection.Commands(query,SearchModes.All,false,new LauncherActivity(false,false,false,false,false,false,""),new Dictionary<string,int>()).FirstOrDefault()?.Id==id,$"Windows 11 quick setting \"{query}\" finds {id} first");
foreach(var (query,id) in new[]{("apagar wifi",QuickToggles.Wifi),("activar bluetooth",QuickToggles.Bluetooth),("zona con cobertura inalambrica",QuickToggles.Hotspot),("mobile hotspot",QuickToggles.Hotspot),("modo oscuro",QuickToggles.Theme),("modo claro",QuickToggles.Theme),("extender pantalla",QuickToggles.ProjectExtend),("duplicar pantalla",QuickToggles.ProjectDuplicate),("transmitir",QuickToggles.Cast)})
    Check(LauncherSelection.Commands(query,SearchModes.All,false,new LauncherActivity(false,false,false,false,false,false,""),new Dictionary<string,int>()).FirstOrDefault()?.Id==id,$"quick switch \"{query}\" finds {id} first");
Check(LauncherSelection.Commands("wifi",SearchModes.All,false,new LauncherActivity(false,false,false,false,false,false,""),new Dictionary<string,int>()).Take(3).Any(c=>c.Id==QuickToggles.Wifi),"plain \"wifi\" offers the switch among its first results");
Check(QuickToggles.ProjectionArgument(QuickToggles.ProjectPc)=="/internal"&&QuickToggles.ProjectionArgument(QuickToggles.ProjectDuplicate)=="/clone"&&QuickToggles.ProjectionArgument(QuickToggles.ProjectExtend)=="/extend"&&QuickToggles.ProjectionArgument(QuickToggles.ProjectSecond)=="/external"&&QuickToggles.ProjectionArgument(QuickToggles.Wifi) is null,"each projection command maps to its DisplaySwitch mode");
Check(QuickToggles.Commands.All(c=>QuickToggles.ReportsInRow(c.Id)||c.Id==QuickToggles.Cast)&&QuickToggles.ShowsState(QuickToggles.EnergySaver)&&!QuickToggles.ReportsInRow(QuickToggles.EnergySaver),"switches report in their own row; energy saver only shows its state because Windows offers no public switch");
foreach (var (query, id) in new[]
{
    ("gestor de tareas", "taskmgr"),
    ("task mgr", "taskmgr"),
    ("herramienta de recortes", "screenshot"),
    ("pantallazo", "screenshot"),
    ("gestor de dispositivos", "device-manager"),
    ("gestor de discos", "disk-management"),
    ("visor de sucesos", "event-viewer"),
    ("info del sistema", "system-information"),
    ("system info", "system-information"),
    ("consola windows", "windows-terminal"),
    ("block de notas", "notepad"),
    ("limpiar disco", "disk-cleanup"),
    ("ejecutar calculadora", "windows-calculator"),
    ("lanzar bloc de notas", "notepad"),
    ("launch notepad", "notepad"),
    ("run taskmgr", "taskmgr")
})
{
    var matches = LauncherSelection.Commands(query, "Todo", SettingsCatalog.IsCategoryQuery(query), activity, uses);
    Check(matches.FirstOrDefault()?.Id == id, $"expanded synonym '{query}' resolves to '{id}'");
}
foreach (string ambiguous in new[] { "services", "windows", "configurar lupa", "settings", "acerca de scout" })
{
    Check(WindowsSystemCommands.ExactIntent(ambiguous) is null, "existing settings or general query does not collide with Windows tool intent: " + ambiguous);
}
var windowCommandIds = new[] { "window-maximize", "window-minimize", "window-restore", "window-snap-left", "window-snap-right" };
foreach (var id in windowCommandIds)
{
    var command = CommandCatalog.All.Single(c => c.Id == id);
    Check(command.Category == CommandCategories.Windows && !command.Confirm, $"window command '{id}' is in Windows category without confirmation");
    Check(ScoutActions.Available(id, false, false), $"window command '{id}' is available");
}
foreach (var (query, id) in new[]
{
    ("maximizar", "window-maximize"), ("maximizar ventana", "window-maximize"), ("maximize", "window-maximize"), ("maximize window", "window-maximize"),
    ("minimizar", "window-minimize"), ("minimizar ventana", "window-minimize"), ("minimize", "window-minimize"), ("minimize window", "window-minimize"),
    ("restaurar", "window-restore"), ("restaurar ventana", "window-restore"), ("restore", "window-restore"), ("restore window", "window-restore"),
    ("acoplar izquierda", "window-snap-left"), ("mitad izquierda", "window-snap-left"), ("snap left", "window-snap-left"), ("snap previous window left", "window-snap-left"),
    ("acoplar derecha", "window-snap-right"), ("mitad derecha", "window-snap-right"), ("snap right", "window-snap-right"), ("snap previous window right", "window-snap-right")
})
{
    var matches = LauncherSelection.Commands(query, "Todo", false, activity, uses);
    Check(matches.FirstOrDefault()?.Id == id, $"window command query '{query}' resolves to '{id}'");
}
foreach (string negated in new[] { "no maximizar", "no minimizar", "no restaurar", "no acoplar izquierda", "no acoplar derecha", "not maximize", "not snap left", "not snap right" })
{
    var matches = LauncherSelection.Commands(negated, "Todo", false, activity, uses);
    Check(matches.All(c => !c.Id.StartsWith("window-", StringComparison.Ordinal)), "negated window phrase does not resolve to a window command: " + negated);
}
var evenWork = new WindowWorkRect(0, 0, 1920, 1032);
Check(WindowLayoutMath.ComputeHalfSnap(evenWork, true) == new WindowSnapPlacement(0, 0, 960, 1032), "snap left splits even primary work area cleanly");
Check(WindowLayoutMath.ComputeHalfSnap(evenWork, false) == new WindowSnapPlacement(960, 0, 960, 1032), "snap right splits even primary work area cleanly");
var oddWork = new WindowWorkRect(0, 0, 1365, 768);
var oddLeft = WindowLayoutMath.ComputeHalfSnap(oddWork, true);
var oddRight = WindowLayoutMath.ComputeHalfSnap(oddWork, false);
Check(oddLeft.X == 0 && oddLeft.Y == 0 && oddLeft.Height == 768 && oddRight.Y == 0 && oddRight.Height == 768
    && oddLeft.X + oddLeft.Width == oddRight.X && oddRight.X + oddRight.Width == oddWork.Right
    && oddLeft.Width + oddRight.Width == oddWork.Width && Math.Abs(oddLeft.Width - oddRight.Width) <= 1,
    "snap handles odd work area widths without gaps or overlap");
var negativeWork = new WindowWorkRect(-1920, -120, 0, 960);
Check(WindowLayoutMath.ComputeHalfSnap(negativeWork, true) == new WindowSnapPlacement(-1920, -120, 960, 1080), "snap left handles negative multi-monitor coordinates");
Check(LauncherSelection.Commands("tema", "Todo", false, activity, uses).FirstOrDefault()?.Id == QuickToggles.Theme, "QuickToggles outranks ScoutPreferenceCatalog when both match");
Check(Ranking.Score("Google Chrome", "chorme") > int.MinValue && Ranking.Score("Notepad", "ontepad") > int.MinValue && Ranking.Score("Notepad", "motepad") > int.MinValue, "Ranking.FuzzyPrefix tolerates adjacent transpositions and first-character typos");
foreach (var (app, asked) in new[] { ("PowerPoint", "power point"), ("PowerPoint", "ppt"), ("Adobe Photoshop 2026", "photo shop"), ("Adobe Photoshop 2026", "fotoshop"), ("Google Chrome", "navegador"), ("Microsoft Edge", "navegador"), ("Firefox", "navegador"), ("Explorador de archivos", "file explorer"), ("File Explorer", "explorador de archivos") })
    Check(ApplicationSearch.Score(app, asked) > int.MinValue, $"«{asked}» finds {app}");
Check(ApplicationSearch.Score("PowerPoint", "power bi") == int.MinValue && ApplicationSearch.Score("Power BI Desktop", "power point") == int.MinValue && ApplicationSearch.Score("Spotify", "navegador") == int.MinValue, "a name split in two finds only its program");
Check(ApplicationSearch.Score("Google Chrome", "google chorme") > int.MinValue && ApplicationSearch.Score("Visual Studio Code", "visula stuido") > int.MinValue && ApplicationSearch.Score("Microsoft Edge", "microsft edge") > int.MinValue, "multi-word ApplicationSearch tolerates word typos cleanly");
Check(WindowLayoutMath.ComputeHalfSnap(negativeWork, false) == new WindowSnapPlacement(-960, -120, 960, 1080), "snap right handles negative multi-monitor coordinates");
var oddNegativeWork = new WindowWorkRect(-1921, -50, 0, 1030);
var negOddLeft = WindowLayoutMath.ComputeHalfSnap(oddNegativeWork, true);
var negOddRight = WindowLayoutMath.ComputeHalfSnap(oddNegativeWork, false);
Check(negOddLeft.X == -1921 && negOddLeft.X + negOddLeft.Width == negOddRight.X && negOddRight.X + negOddRight.Width == 0
    && negOddLeft.Y == -50 && negOddLeft.Height == 1080 && negOddRight.Height == 1080,
    "snap handles odd widths on negative secondary monitors");
bool invalidRejected = false;
try { WindowLayoutMath.ComputeHalfSnap(new WindowWorkRect(100, 0, 100, 500), true); }
catch (ArgumentOutOfRangeException) { invalidRejected = true; }
Check(invalidRejected, "snap rejects non-positive work area width");
// Result actions: Enter first, then what is done with the result, then copy, details, personalization.
IReadOnlyList<ResultAction> Plan(ResultActionSubject subject)=>ResultActionPlan.For(subject).Select(entry=>entry.Action).ToList();
var filePlan=ResultActionPlan.For(new(HitKinds.File));
Check(filePlan[0].Action==ResultAction.Open&&filePlan[0].Gesture=="Enter","a file's first action is the Enter action, not pinning");
Check(Plan(new(HitKinds.File)).SequenceEqual([ResultAction.Open,ResultAction.Preview,ResultAction.Reveal,ResultAction.OpenWith,ResultAction.OpenTerminal,
    ResultAction.CopyPath,ResultAction.CopyFile,ResultAction.CopyName,ResultAction.Information,ResultAction.Properties,ResultAction.IndexState,ResultAction.Pin]),
    "a file offers open, preview, location, open with, terminal, copies and details before pinning");
Check(filePlan.Select(entry=>entry.Group).Distinct().SequenceEqual([UiStrings.MenuResult,UiStrings.MenuCopy,UiStrings.MenuDetails,UiStrings.MenuPersonalize]),
    "each action group is contiguous and personalization comes last");
Check(Plan(new(HitKinds.Folder)).Contains(ResultAction.SearchInside)&&!Plan(new(HitKinds.Folder)).Contains(ResultAction.CopyFile)&&!Plan(new(HitKinds.Folder)).Contains(ResultAction.IndexState),
    "a folder can be searched inside and is not offered file-only actions");
Check(Plan(new(HitKinds.App,CanElevate:true))[1]==ResultAction.RunAsAdmin&&!Plan(new(HitKinds.App)).Contains(ResultAction.RunAsAdmin),
    "run as administrator follows open only for an app Windows can elevate");
Check(Plan(new(HitKinds.Web)).SequenceEqual([ResultAction.Open,ResultAction.OpenInBrowser,ResultAction.CopyLink,ResultAction.Pin]),"a web result opens inside or outside Scout and copies its link");
Check(Plan(new(HitKinds.Command)).SequenceEqual([ResultAction.Open,ResultAction.Pin]),"a command keeps only open and pin");
Check(Plan(new(HitKinds.File,Favorite:true,Frequent:true)).TakeLast(3).SequenceEqual([ResultAction.Pin,ResultAction.RemoveFavorite,ResultAction.HideSuggestion]),
    "favorite and suggestion management stay at the end");
foreach(var kind in new[]{HitKinds.File,HitKinds.Folder,HitKinds.App,HitKinds.Web,HitKinds.Command})
{
    var gestures=ResultActionPlan.For(new(kind,CanElevate:true)).Select(entry=>entry.Gesture).Where(gesture=>gesture.Length>0).ToList();
    Check(gestures.Distinct(StringComparer.OrdinalIgnoreCase).Count()==gestures.Count,"no two actions of a "+kind+" result share a shortcut");
}
Check(ResultLocation.Short(HitKinds.File,@"C:\Users\ana\Documents\Libros\Robótica\Fundamentos.pdf")==@"C:\…\Libros\Robótica","a deep file shows its drive and last two folders");
Check(ResultLocation.Short(HitKinds.File,@"C:\Datos\informe.docx")==@"C:\Datos","a shallow file shows its whole folder");
Check(ResultLocation.Short(HitKinds.Folder,@"D:\Proyectos\Scout\")==@"D:\Proyectos","a folder shows where it lives, not itself");
Check(ResultLocation.Short(HitKinds.Folder,@"C:\")==""&&ResultLocation.Short(HitKinds.Command,"cmd:lock")=="","a drive root or a command has no location line");
Check(ResultLocation.Short(HitKinds.Web,"https://www.google.com/search?q=estk")=="www.google.com","a web result shows its host");

Hit[] competingDocs=[
    new("hiber.txt","C:/Docs/hiber.txt","Docs","",HitKinds.File),
    new("hibernacion.pdf","C:/Docs/hibernacion.pdf","Docs","",HitKinds.File),
    new("reiniciar.log","C:/Docs/reiniciar.log","Docs","",HitKinds.File),
    new("apagar_notas.txt","C:/Docs/apagar_notas.txt","Docs","",HitKinds.File),
    new("bloquear_guia.docx","C:/Docs/bloquear_guia.docx","Docs","",HitKinds.File),
    new("suspender.md","C:/Docs/suspender.md","Docs","",HitKinds.File),
    new("spotif_notes.pdf","C:/Docs/spotif_notes.pdf","Docs","",HitKinds.File)
];
foreach(var (prefix,expectedCmd) in new[]{("hiber","cmd:hibernate"),("reini","cmd:restart"),("apag","cmd:shutdown"),("bloq","cmd:lock"),("susp","cmd:sleep"),("shutd","cmd:shutdown"),("reboo","cmd:restart")})
{
    var winner=LauncherSelection.BestMatch(prefix,[],[],CommandCatalog.All,competingDocs);
    Check(winner is{Source:BestMatchSource.Command}&&winner.Hit.Path==expectedCmd,$"system command prefix '{prefix}' outranks competing files -> {expectedCmd}");
}
Hit[] installedApps=[new("Spotify","app:spotify","Apps","",HitKinds.App),new("Visual Studio Code","app:vscode","Apps","",HitKinds.App)];
var appWinner=LauncherSelection.BestMatch("spotif",[],installedApps,CommandCatalog.All,competingDocs);
Check(appWinner is{Source:BestMatchSource.Application}&&appWinner.Hit.Path=="app:spotify","clear installed app prefix 'spotif' outranks non-exact document match");

foreach(var (modeQuery,modeId) in new[]{("ligero","scout-mode-economy"),("economico","scout-mode-economy"),("automatico","scout-mode-balanced"),("equilibrado","scout-mode-balanced"),("maximo","scout-mode-maximum")})
{
    Check(LauncherSelection.Commands(modeQuery,SearchModes.All,false,activity,uses).Any(c=>c.Id==modeId),$"performance mode query '{modeQuery}' discovers '{modeId}'");
}
Check(SemanticModes.Normalize("Ligero")==SemanticModes.Economy&&SemanticModes.Normalize("Automático")==SemanticModes.Balanced&&SemanticModes.Normalize("Máximo rendimiento")==SemanticModes.Maximum&&SemanticModes.Normalize("Economico")==SemanticModes.Economy&&SemanticModes.Normalize("Equilibrado")==SemanticModes.Balanced,"SemanticModes.Normalize supports both legacy IDs and new display names");
Check(SemanticModes.Label("Ligero")==UiStrings.SettingsEconomy&&SemanticModes.Label("Automático")==UiStrings.SettingsBalanced&&SemanticModes.Label(SemanticModes.Maximum)==UiStrings.SettingsPerformance,"SemanticModes.Label resolves new and legacy values");

var (ecoWork,ecoInf)=ResourceGovernor.Decide(false,false,false,false,TimeSpan.FromSeconds(40),0.10,SemanticModes.Economy);
Check(ecoWork.BackgroundParallelism==1&&ecoWork.BatchSize<=4&&ecoWork.ReadBytesPerSecond<=ResourceGovernor.EconomyReadBytesPerSecond&&ecoWork.WriteBytesPerSecond<=ResourceGovernor.EconomyWriteBytesPerSecond&&ecoInf.BatchSize<=4,"Ligero mode enforces <= 32/8 MiB/s I/O, batch <= 4, parallelism = 1");
Check(ResourceGovernor.IdleWorkerRetirementFor(SemanticModes.Economy)==TimeSpan.FromSeconds(90)&&ResourceGovernor.IdleWorkerRetirementFor(SemanticModes.Balanced)==TimeSpan.FromMinutes(5),"Ligero mode uses 90 s idle worker retirement");
var (maxMidWork,_)=ResourceGovernor.Decide(false,false,false,false,TimeSpan.FromSeconds(12),0.10,SemanticModes.Maximum);
Check(maxMidWork.ReadBytesPerSecond==ResourceGovernor.SustainedIdleReadBytesPerSecond&&maxMidWork.BatchSize==ResourceGovernor.SustainedIdleBatchSize,"Maximum mode reaches full throughput after 10 s idle ramp");
var gov=new ResourceGovernor();gov.SetPerformanceMode("Ligero");
Check(gov.PerformanceMode==SemanticModes.Economy&&gov.IdleWorkerRetirement==TimeSpan.FromSeconds(90),"ResourceGovernor.SetPerformanceMode updates mode and retirement cleanly");

Console.WriteLine($"{checks} Windows action contracts passed; no Windows tool was executed.");
