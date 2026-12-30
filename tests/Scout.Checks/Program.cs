using Scout.Core;
using System.IO.Compression;
var temp=Path.Combine(Path.GetTempPath(),"ScoutChecks-"+Guid.NewGuid());
Directory.CreateDirectory(temp);
var root=Path.Combine(temp,"IGNIS"); Directory.CreateDirectory(root);
var other=Path.Combine(temp,"SIMA"); Directory.CreateDirectory(other);
var file=Path.Combine(root,"gateway.py");
File.WriteAllText(file,"def reconnect_shome():\n    # reconexión temperatura emergencia\n    return True\n");
Directory.CreateDirectory(Path.Combine(root,"node_modules"));
File.WriteAllText(Path.Combine(root,"node_modules","noise.txt"),"secret_noise");
File.WriteAllText(Path.Combine(root,".env"),"secret_noise");
File.WriteAllText(Path.Combine(other,"clima.md"),"temperatura de cultivo");
var checks=0;
void Assert(bool ok,string message) { if(!ok)throw new Exception(message); checks++; Console.WriteLine("PASS "+message); }
try
{
    var initialRows=new[]{new Hit("A","C:/a.txt","P","original","Archivo"),new Hit("B","C:/b.txt","P","original","Archivo")};
    var stableRows=new System.Collections.ObjectModel.ObservableCollection<Hit>(initialRows);
    var rowChanges=new List<System.Collections.Specialized.NotifyCollectionChangedAction>();stableRows.CollectionChanged+=(_,e)=>rowChanges.Add(e.Action);
    Assert(!ResultReconciler.Apply(stableRows,initialRows.Select(h=>h with{}).ToArray(),h=>h.Path,(a,b)=>a==b)&&rowChanges.Count==0&&ReferenceEquals(stableRows[0],initialRows[0]),"Unchanged results preserve objects and emit no collection changes");
    Assert(ResultReconciler.Apply(stableRows,new[]{initialRows[1],new Hit("C","C:/c.txt","P","","Archivo"),initialRows[0]},h=>h.Path,(a,b)=>a==b)&&ReferenceEquals(stableRows[0],initialRows[1])&&ReferenceEquals(stableRows[2],initialRows[0]),"Reordering and insertion retain existing result objects");
    var edited=initialRows[0] with{Preview="changed"};ResultReconciler.Apply(stableRows,new[]{edited},h=>h.Path,(a,b)=>a==b);
    Assert(stableRows.Count==1&&ReferenceEquals(stableRows[0],edited)&&!rowChanges.Contains(System.Collections.Specialized.NotifyCollectionChangedAction.Reset),"Changed evidence replaces only its row and removes obsolete results without Reset");
    ResultReconciler.Apply(stableRows,Array.Empty<Hit>(),h=>h.Path,(a,b)=>a==b);
    Assert(stableRows.Count==0&&!rowChanges.Contains(System.Collections.Specialized.NotifyCollectionChangedAction.Reset),"Empty results remove rows without a Reset");
    Assert(ScoutActions.All.All(c=>c.Category=="Scout"),"Scout actions remain distinct from Windows settings");
    foreach(var (query,id) in new[]{("configura","scout-preferences"),("quiero ver los ajustes","scout-preferences"),("como cambio la apariencia de scout","scout-appearance"),("cambiar color","scout-identity"),("donde puedo cambiar la tipografia","scout-appearance")})
        Assert(ScoutActions.Intent(query)==id&&ScoutActions.Score(ScoutActions.All.Single(c=>c.Id==id),query)>2000,"Natural Scout settings intent: "+query);
    foreach(var query in new[]{"configurar sonido","apariencia de windows","configurar autocad","color.txt","no cambiar color"})
        Assert(ScoutActions.Intent(query) is null,"Unrelated settings intent is not claimed: "+query);
    foreach(var (query,id) in new[]{("llevame a los ajustes de Scout","scout-preferences"),("donde se cambia la configuracion","scout-preferences"),("quiero poner el tema oscuro","scout-appearance"),("cambiar el tamaño de letra","scout-appearance"),("como puedo modificar la opacidad","scout-appearance"),("ver las animaciones de Scout","scout-appearance")})
        Assert(ScoutActions.Intent(query)==id,"Scoped conversational Scout preferences: "+query);
    foreach(var query in new[]{"cambiar tema de Edge","poner Windows en modo oscuro","no quiero cambiar la apariencia","como configurar sonido","quiero abrir configuracion.py","tamaño de pantalla","configurar red","cambiar color del texto en Word","donde estan mis archivos","fuente de alimentacion"})
        Assert(ScoutActions.Intent(query) is null,"Other subjects and negation preserve ordinary search: "+query);
    foreach(var (query,id) in new[]{("acerca de scout","scout-about"),("informacion sobre Scout","scout-about"),("que version de Scout tengo instalada","scout-about"),("about scout","scout-about"),("quiero cambiar el color de scout","scout-identity"),("icono de Scout","scout-identity"),("ajustes de semantica","scout-semantic-settings"),("configurar busqueda por significado","scout-semantic-settings")})
        Assert(ScoutActions.Intent(query)==id&&ScoutActions.Score(ScoutActions.All.Single(c=>c.Id==id),query)>2000,"Internal Scout option has natural searchable intent: "+query);
    foreach(var query in new[]{"acerca de Windows","version de Edge","no mostrar acerca de Scout","informacion sobre archivos","acerca de scout.md","configurar semantica de Chrome"})
        Assert(ScoutActions.Intent(query) is null,"About and semantic intents do not claim other subjects: "+query);
    foreach(var (query,id) in new[]{("cancelar tarea semantica","scout-semantic-cancel"),("liberar modelo de memoria","scout-release-model"),("identidad","scout-identity"),("acerca","scout-about"),("atajo de scout","scout-preferences"),("inicio automatico scout","scout-preferences"),("carpetas de scout","scout-folders"),("actualizar indice scout","scout-index"),("pausar indice scout","scout-pause"),("reanudar indice scout","scout-resume"),("centrar scout","scout-center"),("actualizar lista aplicaciones","scout-refresh-apps"),("salir de scout","scout-exit")})
        Assert(CommandCatalog.All.Any(c=>c.Id==id&&ScoutActions.Score(c,query)>int.MinValue),"Previously menu-only action is searchable: "+query);
    Assert(ScoutActions.Available("scout-semantic-cancel",true,false)&&!ScoutActions.Available("scout-semantic-cancel",false,false)&&!ScoutActions.Available("scout-release-model",true,false),"Cancellation and model release follow current task availability");
    Assert(!ScoutActions.Available("scout-pause",false,false,localPaused:true)&&ScoutActions.Available("scout-resume",false,false,localPaused:true)&&!ScoutActions.Available("scout-resume",false,false,localPaused:false),"Local pause and resume follow actual local indexing state");
    Assert(!ScoutActions.Available("scout-index",false,false,localBusy:true)&&!ScoutActions.Available("scout-resume",false,false,localBusy:true,localPaused:true),"Index commands wait until an existing pass finishes cancelling");
    Assert(!ScoutActions.Available("scout-release-model",false,false,queryBusy:true)&&!ScoutActions.Available("scout-release-model",false,false,hasModel:false),"Model release is unavailable during a query or when already unloaded");
    Assert(CommandCatalog.All.Select(c=>c.Id).Distinct().Count()==CommandCatalog.All.Count,"General and Scout action catalogs have no duplicate IDs");
    foreach(var id in new[]{"window-maximize","window-minimize","window-restore","window-snap-left","window-snap-right"})
        Assert(CommandCatalog.All.Any(c=>c.Id==id&&c.Category==CommandCategories.Windows&&!c.Confirm),"Daily window command registered without confirmation: "+id);
    Assert(ScoutActions.Score(CommandCatalog.All.Single(c=>c.Id=="window-snap-left"),"snap left")>int.MinValue&&ScoutActions.Score(CommandCatalog.All.Single(c=>c.Id=="window-snap-left"),"no acoplar izquierda")==int.MinValue,"Window snap command matches English alias and rejects negation");
    foreach(var (query,id) in new[]{("maximo","scout-mode-maximum"),("diagnostico","scout-status"),("favoritos","scout-favorites"),("apariencia","scout-appearance"),("pausar semantica","scout-semantic-pause")})
        Assert(ScoutActions.All.Any(c=>c.Id==id&&Ranking.Score(c.Title,query,0,c.Aliases)>int.MinValue),"Scout action discoverable: "+query);
    Assert(!ScoutActions.Available("scout-semantic-pause",false,false)&&ScoutActions.Available("scout-semantic-pause",true,false)&&!ScoutActions.Available("scout-semantic-pause",true,true),"Semantic pause is offered only for a running task");
    Assert(ScoutActions.Available("scout-semantic-resume",true,true)&&!ScoutActions.Available("scout-semantic-start",true,false),"Resume and start actions follow semantic task state");
    Assert(ScoutActions.Mode("scout-mode-maximum")=="Máximo rendimiento"&&ScoutActions.Mode("scout-status") is null,"Performance actions map only to valid processing modes");
    Assert(ApplicationSearch.Score("VisualizeQueue","que")==int.MinValue&&Ranking.Score("Bloquear equipo","que",0,"lock workstation")==int.MinValue,"Short query does not match interior syllables in apps or commands");
    Assert(ApplicationSearch.Score("VisualizeQueue","que significa scout")==int.MinValue&&Ranking.Score("Bloquear equipo","que significa scout",0,"lock workstation")==int.MinValue,"Natural question requires all query words instead of accidental syllables");
    Assert(Ranking.Score("abcde","ace")==int.MinValue,"Three-letter subsequences do not produce weak fuzzy suggestions");
    Assert(Ranking.Score("Copiar ruta","ru cop")>int.MinValue,"Multiword action prefixes remain supported at word boundaries");
    Assert(Queries.IsQuestion("¿Qué significa Scout?")&&Queries.IsQuestion("como funciona scout")&&!Queries.IsQuestion("Visual Studio Code"),"Question intent prioritizes web without changing ordinary app searches");
    Assert(Queries.ToContentFts("xed editor")=="\"xed\" AND \"editor\"*","Short body terms use complete tokens while longer words retain prefixes");
    var pathHit=new Hit("cp1252.py","C:/Python/Lib/encodings/cp1252.py","Python","","Archivo");
    var ownHit=new Hit("main.py","C:/Work/IGNIS/main.py","IGNIS","","Archivo");
    Assert(FileResultRules.OrderContent(new[]{pathHit,ownHit}).SequenceEqual(new[]{ownHit,pathHit}),"Content from libraries ranks below own source without excluding either");
    Assert(FileResultRules.ContentGroup(pathHit)!=FileResultRules.ContentGroup(ownHit)&&!FileResultRules.IsLibrary("C:/Work/IGNIS/lib/motor.py"),"Known runtime libraries have an explicit group without treating project lib folders as dependencies");
    Assert(FileResultRules.NameGroup(ownHit,"main")=="Archivos · nombre"&&FileResultRules.NameGroup(ownHit,"ignis")=="Archivos · ruta","Filename matches and parent-path matches are clearly separated");
    Assert(ApplicationSearch.Score("Visual Studio Code","vs code")>int.MinValue,"VS Code alias resolves without semantic inference");
    Assert(ApplicationSearch.Score("Microsoft Visual Studio Code","vs code")>int.MinValue,"Publisher-prefixed app title preserves VS Code aliases");
    Assert(ApplicationSearch.Score("Visual Studio Code","vscode")>int.MinValue&&ApplicationSearch.Score("Visual Studio Code - Insiders","vs co")>int.MinValue,"Compact and partially typed VS Code aliases resolve");
    Assert(ApplicationSearch.Score("Visual Studio 2022","vs code")==int.MinValue,"VS Code alias does not accidentally match the Visual Studio IDE");
    Assert(ApplicationSearch.Score("Visual Studio 2022","visual studio")>ApplicationSearch.Score("Visual Studio Code","visual studio"),"Visual Studio IDE ranks above the editor for its own name");
    Assert(ApplicationSearch.Score("Visual Studio Code","vsc")>int.MinValue,"App initials resolve locally");
    Assert(ApplicationSearch.Score("Google Chrome","chorme")>int.MinValue&&ApplicationSearch.Score("Google Chrome","chome")>int.MinValue,"App matching accepts one transposition or omitted character");
    Assert(ApplicationSearch.Score("Google Chrome","chxxme")==int.MinValue,"App typo matching rejects multiple arbitrary substitutions");
    Assert(ApplicationSearch.Score("Bloc de notas","notepad")>int.MinValue,"Localized app name has a familiar English alias");
    foreach(var query in new[]{"Edge","abre Edge","quiero abrir Edge","por favor abre Edge","open Edge"})
        Assert(ApplicationSearch.Score("Microsoft Edge",query)>1000,"Explicit launch request finds Edge: "+query);
    Assert(ApplicationSearch.Score("Visual Studio Code","quisiera abrir vs code")>1000&&ApplicationSearch.Score("Visual Studio 2022","quisiera abrir vs code")==int.MinValue,"Launch phrases preserve product alias boundaries");
    foreach(var query in new[]{"no abras Edge","como funciona Edge","quiero cerrar Edge","abrir archivo Edge.html"})
        Assert(ApplicationSearch.Score("Microsoft Edge",query)==int.MinValue,"Non-launch phrase does not become an app request: "+query);
    var edgeMatches=new[]{"Microsoft Edge Documentation","Microsoft Edge","Microsoft Edge Uninstall"}.OrderByDescending(title=>ApplicationSearch.Score(title,"edge",title=="Microsoft Edge"?0:20)).ToArray();
    Assert(edgeMatches[0]=="Microsoft Edge","Main Edge application outranks frequently used documentation and uninstall helpers");
    Assert(SettingsCatalog.IsCategoryQuery("WINDOWS SETTINGS"),"English Windows settings category intent");
    Assert(SettingsCatalog.IsCategoryQuery("  configuración de Windows  "),"Spanish settings category intent with accents");
    Assert(!SettingsCatalog.IsCategoryQuery("windows settings.md"),"Specific file query stays in file search");
    Assert(!SettingsCatalog.IsCategoryQuery("wifi settings"),"Specific setting remains a normal ranked query");
    Assert(SettingsCatalog.Commands.All(c=>Ranking.Score(c.Title,"windows settings",0,c.Aliases)>int.MinValue),"All settings pages discoverable by category alias");
    var migrated=System.Text.Json.JsonSerializer.Deserialize<ScoutSettings>("{\"UseBackdrop\":false,\"WindowHeight\":510}")!;
    Assert(migrated.CompactLauncher&&migrated.BackdropTint==60&&!migrated.UseBackdrop&&migrated.WindowHeight==510,"Older settings gain compact mode and tint without changing backdrop choice or saved size");
    Assert(migrated.SemanticBackend=="Pytorch"&&migrated.SemanticNativeDevice=="Auto"&&migrated.SemanticNativeRuntimePath==""&&migrated.SemanticNativeModelPath=="","Existing settings retain the FP32 backend without opting into native conversion");
    var engineSettingsDirectory=Path.Combine(temp,"engine-settings");
    var engineSettings=new ScoutSettings{SemanticBackend="LlamaCpp",SemanticNativeDevice="Integrada",SemanticNativeRuntimePath="C:/runtime/llama-server.exe",SemanticNativeModelPath="C:/models/model.gguf",SemanticDevice="CUDA",SemanticMode="Máximo rendimiento"};
    engineSettings.Save(engineSettingsDirectory);
    var restoredEngineSettings=ScoutSettings.Load(engineSettingsDirectory);
    Assert(restoredEngineSettings.SemanticBackend=="LlamaCpp"&&restoredEngineSettings.SemanticNativeDevice=="Integrada"&&restoredEngineSettings.SemanticNativeRuntimePath==engineSettings.SemanticNativeRuntimePath&&restoredEngineSettings.SemanticNativeModelPath==engineSettings.SemanticNativeModelPath&&restoredEngineSettings.SemanticDevice=="CUDA","Native settings round-trip without overwriting FP32 device preferences");
    File.WriteAllText(Path.Combine(engineSettingsDirectory,"settings.json"),"{\"SemanticBackend\":null,\"SemanticNativeDevice\":null,\"SemanticNativeRuntimePath\":null,\"SemanticNativeModelPath\":null}");
    restoredEngineSettings=ScoutSettings.Load(engineSettingsDirectory);
    Assert(restoredEngineSettings.SemanticBackend=="Pytorch"&&restoredEngineSettings.SemanticNativeDevice=="Auto"&&restoredEngineSettings.SemanticNativeRuntimePath==""&&restoredEngineSettings.SemanticNativeModelPath=="","Null backend fields recover safe defaults when loading settings");
    Assert(Personalization.Duration(90061).StartsWith("1 d 01 h 01 min"),"ETA preserves days rather than wrapping after 24 hours");
    Assert(Personalization.Duration(double.PositiveInfinity)=="Calculando","Invalid ETA is not displayed as a false duration");
    var usage=new[]{new UsageItem("Editor","app.exe","App","",8,DateTime.UtcNow),new UsageItem("PDF","file.pdf","Archivo","",3,DateTime.UtcNow),new UsageItem("Unseen","once.exe","App","",1,DateTime.UtcNow),new UsageItem("Restart","cmd:restart","App","",100,DateTime.UtcNow)};
    var mergedUsage=Personalization.MergeUsage(new[]{new UsageItem("Modern editor","APP.EXE","App","Work",3,DateTime.UtcNow)},new[]{new UsageItem("Old name","app.exe","App","",8,DateTime.UnixEpoch),new UsageItem("Old PDF","old.pdf","Archivo","",4,DateTime.UnixEpoch)});
    Assert(mergedUsage.Count==2&&mergedUsage.Single(item=>item.Target=="APP.EXE").Uses==8,"Legacy usage merges case-insensitively without counting the same openings twice");
    Assert(mergedUsage.Single(item=>item.Target=="APP.EXE").Title=="Modern editor"&&mergedUsage.Single(item=>item.Target=="APP.EXE").Project=="Work","Detailed history keeps its descriptive metadata during usage migration");
    Assert(Personalization.Suggest(mergedUsage,Array.Empty<string>(),new[]{"OLD.PDF"},DateTime.UtcNow).Count==1,"Imported frequent items respect dismissals");
    Assert(Personalization.Suggest(usage,Array.Empty<string>(),Array.Empty<string>(),DateTime.UtcNow).Count==2,"Automatic favorites require repeated usage and exclude system commands");
    Assert(Personalization.Suggest(usage,new[]{"APP.EXE"},new[]{"file.pdf"},DateTime.UtcNow).Count==0,"Pinned and hidden suggestions are excluded case-insensitively");
    Assert(Ranking.Score("Copiar ruta","ruta copiar",0,"Resultado")>int.MinValue,"Action search accepts words in reverse order");
    Assert(Ranking.Score("Gestión de favoritos","gestion favoritos")>int.MinValue,"Action search is accent-insensitive and token based");
    var fixture=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../fixtures/evidence.pdf"));
    var evidence=PdfEvidence.Locate(fixture,"IGNIS disconnects power when reactor temperature is too high.","Temperature",default);
    Assert(evidence.Page==2&&evidence.Boxes.Count>0,"PDF preview locates the result passage rather than an earlier query word");
    Assert(evidence.Boxes.All(b=>b.X>=0&&b.Y>=0&&b.X+b.Width<=evidence.Width&&b.Y+b.Height<=evidence.Height),"PDF evidence boxes remain within page coordinates");
    var absent=PdfEvidence.Locate(fixture,"not present at all in this PDF document","xyznonexistent",default);
    Assert(absent.Boxes.Count==0,"PDF never invents highlight boxes when no text is found");
    Assert(PdfEvidence.Locate(fixture,"","the and this",default).Boxes.Count==0,"PDF ignores common stop words when no actual passage is present");
    async Task IndexAllAsync(IndexStore target,IEnumerable<string> roots,IProgress<IndexProgress>? progress=null,CancellationToken token=default)
    {await target.IndexMetadataAsync(roots,progress,token);while(await target.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256,token)>0){}}
    var store=new IndexStore(Path.Combine(temp,"index.sqlite"));
    await IndexAllAsync(store,[root,other]);
    Assert(store.Count()==2,"Excludes dependencies and hidden secrets");
    Assert(store.SearchContent("reconexion").Single().Path==file,"Accent-insensitive content search");
    Assert(store.SearchContent("reconnect_sho").Single().Path==file,"Code prefix search");
    Assert(store.SearchContent("temperatura",other).Single().Project=="SIMA","Project filter");
    Assert(store.SearchContent("\" OR * NEAR( '). --").Count==0,"Punctuation safely converted to FTS tokens");
    var reopened=new IndexStore(Path.Combine(temp,"index.sqlite"));
    Assert(reopened.SearchContent("emergencia").Count==1,"Persistent index across reopen");
    var last=new IndexProgress(0,0,0,"");
    await IndexAllAsync(store,[root,other],new InlineProgress(p=>last=p));
    Assert(last.Updated==0,"Unchanged files are not extracted again");
    File.WriteAllText(file,"def changed():\n    return 'new_unique_content'\n");
    await IndexAllAsync(store,[root,other]);
    Assert(store.SearchContent("emergencia").Count==0 && store.SearchContent("new_unique_content").Count==1,"Updates remove stale FTS content");
    File.Move(file,Path.Combine(root,"renamed.py"));
    await IndexAllAsync(store,[root,other]);
    Assert(store.SearchContent("new_unique_content").Single().Title=="renamed.py" && store.Count()==2,"Rename reconciliation");
    File.Delete(Path.Combine(root,"renamed.py"));
    await IndexAllAsync(store,[root,other]);
    Assert(store.Count()==1,"Deleted files removed from index");
    using(var cancelled=new CancellationTokenSource())
    { cancelled.Cancel(); try { await IndexAllAsync(store,[root,other],null,cancelled.Token); throw new Exception("Cancellation ignored"); } catch(OperationCanceledException) { checks++; Console.WriteLine("PASS cancellation"); } }
    await IndexAllAsync(store,[root]);
    Assert(store.Count()==0 && File.Exists(Path.Combine(other,"clima.md")),"Removing root clears index without touching files");
    var document=Path.Combine(root,"notes.docx");
    using(var zip=ZipFile.Open(document,ZipArchiveMode.Create))
    { var entry=zip.CreateEntry("word/document.xml"); using var writer=new StreamWriter(entry.Open()); writer.Write("<w:document xmlns:w='urn:w'><w:p><w:r><w:t>Proyecto documental</w:t></w:r></w:p></w:document>"); }
    await IndexAllAsync(store,[root]);
    Assert(store.SearchContent("documental").Single().Title=="notes.docx","DOCX extraction");
    File.WriteAllText(Path.Combine(root,"broken.docx"),"not a zip");
    await IndexAllAsync(store,[root]);
    Assert(store.SearchNames("broken").Single().Title=="broken.docx","Unreadable document still searchable by filename");
    var offlineCount=store.Count();var offline=Path.Combine(temp,"offline"); Directory.Move(root,offline);
    await IndexAllAsync(store,[root]);
    Assert(store.Count()==offlineCount&&store.SearchContent("documental").Count==0,"Offline root retains records while cached content stays inaccessible");
    Directory.Move(offline,root);
    var pdfPath=Path.Combine(root,"reactor.pdf");
    var objects=new[] {
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        "<< /Length 62 >>\nstream\nBT /F1 12 Tf 50 700 Td (reactor_temperature_unique) Tj ET\nendstream" };
    var pdf=new System.Text.StringBuilder("%PDF-1.4\n"); var offsets=new List<int>();
    for(int i=0;i<objects.Length;i++) { offsets.Add(pdf.Length); pdf.Append($"{i+1} 0 obj\n{objects[i]}\nendobj\n"); }
    var xref=pdf.Length; pdf.Append($"xref\n0 {objects.Length+1}\n0000000000 65535 f \n");
    foreach(var offset in offsets)pdf.Append($"{offset:0000000000} 00000 n \n");
    pdf.Append($"trailer\n<< /Size {objects.Length+1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF");
    File.WriteAllText(pdfPath,pdf.ToString(),System.Text.Encoding.ASCII);
    await IndexAllAsync(store,[root]);
    Assert(store.SearchContent("reactor_temperature_unique").Single().Title=="reactor.pdf","PDF text extraction");
    var uri=new Uri(Queries.Google("PID & control # español"));
    Assert(uri.Host=="www.google.com" && !uri.Fragment.Any(),"Google query encoded safely");
    Assert(!Queries.IsWeb("file:///C:/windows") && !Queries.IsWeb("javascript:alert(1)") && Queries.IsWeb("https://google.com"),"Web scheme allowlist");
    Assert(Ranking.Score("MATLAB R2025b","matlab")>Ranking.Score("Activate MATLAB R2025b","matlab"),"Main application ranks above activation utility");
    Assert(Ranking.Score("MATLAB R2025b","matl")>Ranking.Score("Deactivate MATLAB R2025b","matl"),"Prefix ranks above deactivation utility");
    Assert(Ranking.Score("MATLAB","matlab")>Ranking.Score("MATLAB R2025b","matlab"),"Exact title ranks above prefix");
    Assert(Ranking.Score("Configuración","configuracion")>0,"Ranking ignores accents");
    Assert(Ranking.Score("MATLAB","not a matching query")==int.MinValue,"Unrelated applications excluded");
    Assert(Ranking.Score("MATLAB","",10)>Ranking.Score("MATLAB","",0),"Usage improves suggestions");
    Assert(Ranking.Score("Reiniciar equipo","restart",0,"restart reboot")>0,"English command aliases");
    Assert(CommandCatalog.All.Select(c=>c.Id).Distinct().Count()==CommandCatalog.All.Count,"Command IDs unique");
    Assert(CommandCatalog.All.Count>=40,"Expanded system command catalog");
    Assert(CommandCatalog.All.Where(c=>new[]{"close-active","close-all","close-others","restart","shutdown","signout"}.Contains(c.Id)).All(c=>c.Confirm),"Destructive or session actions require confirmation");
    var legacySettings=System.Text.Json.JsonSerializer.Deserialize<ScoutSettings>("{\"Roots\":[\"C:/IGNIS\"]}")!;
    Assert(legacySettings.Roots.Count==1 && legacySettings.RecentPaths.Count==0 && legacySettings.UseCounts.Count==0,"Version 0.1 settings compatible with new history fields");
    File.WriteAllBytes(Path.Combine(root,"app.ICO"),new byte[]{0,1,2});
    File.WriteAllText(Path.Combine(root,"mentions.txt"),"ico ico icon");
    await IndexAllAsync(store,[root]);
    Assert(store.SearchNames(".ico").Count==1 && store.SearchNames(".ICO").Single().Title=="app.ICO","Extension filter ignores content and letter case");
    Assert(store.SearchNames(".ico",other).Count==0,"Extension filter respects project root");
    Assert(Hotkeys.Valid(3,32) && Hotkeys.Valid(9,32),"Hotkey modifiers accept classic and Windows combinations");
    Assert(!Hotkeys.Valid(0,32) && !Hotkeys.Valid(8,91) && !Hotkeys.Valid(3,123),"Windows alone and reserved F12 rejected");
    Assert(Hotkeys.Describe(3,32)=="Ctrl + Alt + Espacio" && Hotkeys.Describe(9,32)=="Alt + Win + Espacio","Hotkey display uses correct modifier mapping");
    Assert(legacySettings.HotkeyModifiers==3 && legacySettings.HotkeyKey==32 && legacySettings.Typeface=="Google Sans","Existing settings migrate without losing default shortcut");
    Assert(SemanticMath.Chunks(new string('x',7000)).Select(c=>c.Length).SequenceEqual(new[]{1600,1600,1600,1600,1600,280}),"Semantic chunks overlap without losing tail");
    var semantic=new SemanticStore(Path.Combine(temp,"semantic.sqlite"));
    var doc=new IndexedDocument("/a.txt","a.txt",root,1,10);
    semantic.Put(doc,"profile-a",new[]{"heat","water"},new[]{new float[]{1,0},new float[]{0,1}},2);
    Assert(semantic.Current(doc,"profile-a") && !semantic.Current(doc with{Stamp=2},"profile-a"),"Semantic signature detects changes");
    Assert(!semantic.Current(doc,"profile-b") && semantic.Search(new float[]{1,0},"profile-b",2,null,default).Count==0,"Model profiles cannot mix");
    Assert(semantic.Search(new float[]{2,0},"profile-a",2,root,default).Single().Hit.Preview=="heat","Best matching chunk per file with normalization");
    Assert(semantic.Search(new float[]{1,0},"profile-a",2,other,default).Count==0,"Semantic root filter");
    bool invalid=false;try{semantic.Put(doc,"profile-a",new[]{"bad"},new[]{new float[]{float.NaN,0}},2);}catch(ArgumentException){invalid=true;}
    Assert(invalid && semantic.Search(new float[]{1,0},"profile-a",2,null,default).Single().Hit.Preview=="heat","Invalid vectors rejected before atomic update");
    Assert(semantic.Reusable(doc with{Stamp=2},"profile-a",2).Count==2,"Unchanged chunk inputs survive file signature changes");
    Assert(semantic.Reusable(doc with{Title="different"},"profile-a",2).Count==2&&semantic.InputTitle(doc with{Title="different"},"profile-a")==doc.Title,"Changed display title retains reuse only with the recorded original model-input title");
    Assert(semantic.Reusable(doc,"different-profile",2).Count==0&&semantic.Reusable(doc,"profile-a",3).Count==0,"Chunk reuse isolates embedding profile and dimensions");
    Assert(semantic.Reusable(doc,"profile-a",2)["heat"].SequenceEqual(new float[]{1,0}),"Reusable chunks preserve normalized vectors");
    semantic.Put(doc with{Stamp=2},"profile-a",new[]{"new"},new[]{new float[]{0,1}},2);
    Assert(semantic.Count()==1 && semantic.Search(new float[]{1,0},"profile-a",2,null,default).Single().Hit.Preview=="new","Replacing document removes obsolete chunks");
    var emptyIndex=new IndexStore(Path.Combine(temp,"empty-index.sqlite"));
    await semantic.ReconcileAsync(emptyIndex);
    Assert(semantic.Count()==0 && semantic.Search(new float[]{1,0},"profile-a",2,null,default).Count==0,"Deleting documents cascades to semantic chunks");
    var progressiveStore=new SemanticStore(Path.Combine(temp,"semantic-progressive.sqlite"));
    var progressiveDoc=new IndexedDocument(Path.Combine(temp,"long.txt"),"long.txt",temp,1,100000);
    var progressiveText=Enumerable.Range(0,40).Select(i=>"Fragment "+i).ToArray();
    var progressiveVectors=Enumerable.Range(0,40).Select(i=>new float[]{1,0}).ToArray();
    progressiveStore.SavePending(progressiveDoc,"progressive",0,progressiveVectors.Take(30).ToArray(),2,progressiveText.Take(30).ToArray(),progressiveDoc.Title);
    Assert(progressiveStore.State()==(0,0L,30L)&&progressiveStore.Search(new float[]{1,0},"progressive",2,null,default).Count==0,"First progressive pass is durable without claiming incomplete searchable coverage");
    var continuedStore=new SemanticStore(Path.Combine(temp,"semantic-progressive.sqlite"));
    Assert(continuedStore.PendingVerified(progressiveDoc,"progressive",2,progressiveText,progressiveDoc.Title).Keys.Order().SequenceEqual(Enumerable.Range(0,30)),"Long-document continuation restores the exact first thirty checkpoints after restart");
    continuedStore.SavePending(progressiveDoc,"progressive",30,progressiveVectors.Skip(30).ToArray(),2,progressiveText.Skip(30).ToArray(),progressiveDoc.Title);
    var restoredLong=continuedStore.PendingVerified(progressiveDoc,"progressive",2,progressiveText,progressiveDoc.Title);
    continuedStore.Put(progressiveDoc,"progressive",progressiveText,Enumerable.Range(0,40).Select(i=>restoredLong[i]).ToArray(),2);
    Assert(continuedStore.State()==(1,40L,0L)&&continuedStore.Current(progressiveDoc,"progressive"),"Progressive continuation atomically publishes all fragments and clears temporary checkpoints");
    Assert(legacySettings.IconPack=="Material Symbols" && !legacySettings.SemanticEnabled && legacySettings.IconOverrides.Count==0,"Existing settings preserve optional semantics disabled");
    var tap=new WinTap();Assert(!tap.Process(0x5B,true)&&tap.Process(0x5B,false),"Windows tap toggles on release");
    tap.Process(0x5B,true);tap.Process(0x45,true);tap.Process(0x45,false);Assert(!tap.Process(0x5B,false),"Win+E does not toggle Scout");
    tap.Process(0x11,true);tap.Process(0x5B,true);tap.Process(0x11,false);Assert(!tap.Process(0x5B,false),"Modifier pressed before Windows suppresses tap");
    tap.Process(0x5B,true);Assert(!tap.Process(0x5B,true)&&tap.Process(0x5B,false),"Windows repeat does not toggle repeatedly");
    tap.Process(0x5B,true);tap.MouseUsed();Assert(!tap.Process(0x5B,false),"Win+mouse does not toggle Scout");
    tap.Process(0x5B,true);tap.Process(0x5C,true);tap.Process(0x5B,false);Assert(!tap.Process(0x5C,false),"Both Windows keys are treated as a combination");
    Assert(!tap.Process(0x5B,false),"Stray Windows release ignored");
    tap.Process(0x5B,true);tap.Reset();tap.Process(0x5B,true);Assert(tap.Process(0x5B,false),"Windows state resets across session changes");
    var favorite=new Favorite("one","IGNIS","/ignis","Carpeta",Alias:"ignís");FavoriteRules.Validate(favorite,Array.Empty<Favorite>());
    bool aliasConflict=false;try{FavoriteRules.Validate(new("two","Other","/other","Carpeta",Alias:"IGNIS"),new[]{favorite});}catch(ArgumentException){aliasConflict=true;}Assert(aliasConflict,"Favorite aliases ignore case and accents");
    bool shortcutConflict=false;try{FavoriteRules.Validate(new("two","Other","/other","Carpeta",Modifiers:3,Key:65),new[]{favorite with{Modifiers=3,Key=65}});}catch(ArgumentException){shortcutConflict=true;}Assert(shortcutConflict,"Favorite shortcut conflicts rejected");
    Assert(FavoriteRules.Alias(" ignis   control ")=="ignis control","Favorite aliases normalize spacing");
    var restoredSettings=System.Text.Json.JsonSerializer.Deserialize<ScoutSettings>(System.Text.Json.JsonSerializer.Serialize(new ScoutSettings{Favorites=new(){favorite},WindowLeft=-500,WindowTop=50}))!;
    Assert(restoredSettings.Favorites.Single()==favorite&&restoredSettings.WindowLeft==-500,"Favorites and multi-monitor bounds survive settings roundtrip");
    Assert(System.Text.Json.JsonSerializer.Deserialize<ScoutSettings>("{}")!.UseAnimations,"Older preferences retain animation defaults");
    var staticSettings=System.Text.Json.JsonSerializer.Deserialize<ScoutSettings>(System.Text.Json.JsonSerializer.Serialize(new ScoutSettings{UseAnimations=false,BrandColor="Coral"}))!;
    Assert(!staticSettings.UseAnimations&&staticSettings.BrandColor=="Coral","Motion choice and mascot color persist independently");
    Assert(System.Text.Json.JsonSerializer.Deserialize<ScoutSettings>("{}")!.Entrance==EntranceModes.Capsule&&EntranceModes.Normalize("?")==EntranceModes.Capsule&&EntranceModes.All.All(mode=>EntranceModes.Normalize(mode)==mode&&EntranceModes.Label(mode) is not null),"The way Scout comes and goes starts as the capsule, and every way has a name");
    Assert(System.Text.Json.JsonSerializer.Deserialize<ScoutSettings>("{}")!.WidgetBounce==WidgetBounces.Soft&&WidgetBounces.Normalize("?")==WidgetBounces.Soft&&WidgetBounces.All.All(bounce=>WidgetBounces.Normalize(bounce)==bounce&&WidgetBounces.Label(bounce) is not null),"The widgets open softly unless the user asks for more bounce, and both ways have a name");
    var checkpointDoc=new IndexedDocument("/checkpoint","test",root,1,100);
    semantic.SavePending(checkpointDoc,"profile-a",0,new[]{new float[]{1,0},new float[]{0,1}},2);
    var reopenedSemantic=new SemanticStore(Path.Combine(temp,"semantic.sqlite"));Assert(reopenedSemantic.PendingCount([checkpointDoc],"profile-a",2)==2,"Partial embeddings survive process restart");
    Assert(reopenedSemantic.PendingCount([checkpointDoc with{Stamp=2}],"profile-a",2)==0&&reopenedSemantic.PendingCount([checkpointDoc],"profile-b",2)==0,"Partial embeddings isolated by content signature and model profile");
    await reopenedSemantic.ReconcileAsync(emptyIndex);Assert(reopenedSemantic.PendingCount([checkpointDoc],"profile-a",2)==0,"Removing roots removes pending embeddings");
    Assert(SettingsCatalog.All.Select(e=>e.Id).Distinct().Count()==SettingsCatalog.All.Length&&SettingsCatalog.All.Length>=40,"Expanded Windows settings catalog has unique entries");
    Assert(Ranking.Score("Efectos de transparencia y animaciones","trans",0,SettingsCatalog.All[0].Aliases)>0,"Transparency settings discoverable by prefix");
    var excludedFolder=Path.Combine(root,"local-cache");Directory.CreateDirectory(excludedFolder);File.WriteAllText(Path.Combine(excludedFolder,"hidden-by-choice.py"),"unique_excluded_marker");await IndexAllAsync(store,new[]{root});
    Assert(store.SearchContent("unique_excluded_marker").Count==1,"Explicit exclusion fixture indexed before exclusion");
    store.ExcludedFolders=new[]{excludedFolder};await IndexAllAsync(store,new[]{root});Assert(store.SearchContent("unique_excluded_marker").Count==0&&File.Exists(Path.Combine(excludedFolder,"hidden-by-choice.py")),"Excluded folder removed from index without deleting source files");
    store.ExcludedFolders=Array.Empty<string>();await IndexAllAsync(store,new[]{root});Assert(store.SearchContent("unique_excluded_marker").Count==1,"Removing exclusion restores discovery");
    Assert(Ranking.Score("Efectos de transparencia y animaciones","tras",0,SettingsCatalog.All[0].Aliases)>int.MinValue,"Settings tolerate the missing letter in tras for transparencia");
    var pdfQueue=new PdfRenderQueue();pdfQueue.Request();
    Assert(pdfQueue.TryBegin(out long renderRevision),"PDF viewport starts a native render pass");
    pdfQueue.Request();pdfQueue.Request();
    Assert(!pdfQueue.TryBegin(out _)&&!pdfQueue.IsCurrent(renderRevision),"PDF scrolling coalesces requests without overlapping native renders");
    Assert(pdfQueue.Complete(renderRevision)&&pdfQueue.TryBegin(out renderRevision),"PDF viewport changes received during rendering schedule a subsequent pass");
    Assert(pdfQueue.IsCurrent(renderRevision)&&!pdfQueue.Complete(renderRevision),"PDF render queue becomes idle when the latest viewport is rendered");
    Assert(PdfZoomMath.FromWheel(1,1)>1&&PdfZoomMath.FromWheel(1,1)<PdfZoomMath.FromWheel(1,120),"PDF precision wheel preserves fractional deltas");
    Assert(Math.Abs(PdfZoomMath.FromWheel(PdfZoomMath.FromWheel(1,120),-120)-1)<1e-10,"PDF zoom reverses without drift");
    Assert(PdfZoomMath.FromWheel(2.5,120)==2.5&&PdfZoomMath.FromWheel(.5,-120)==.5&&PdfZoomMath.Clamp(double.NaN)==1,"PDF zoom has finite bounded scale");
    double pdfAnchorFraction=PdfZoomMath.Fraction(200,-100,800);
    double pdfAnchoredOffset=PdfZoomMath.AnchoredOffset(500,-200,pdfAnchorFraction,1600,200);
    Assert(Math.Abs(((-200+500)+pdfAnchorFraction*1600-pdfAnchoredOffset)-200)<1e-10,"PDF zoom preserves the pointer's document location");
    long pdfSignedPoint=((long)unchecked((ushort)-400)<<16)|unchecked((ushort)-1200);
    Assert(PdfZoomMath.LowSignedWord(pdfSignedPoint)==-1200&&PdfZoomMath.HighSignedWord(pdfSignedPoint)==-400,"PDF native zoom handles negative monitor coordinates");
    var pageOffsets=PdfNavigation.Offsets(new[]{800d,1000d,600d});
    Assert(pageOffsets.SequenceEqual(new[]{0d,814d,1828d}),"PDF offsets account for variable page heights and gaps");
    Assert(PdfNavigation.PageAt(pageOffsets,813)==0&&PdfNavigation.PageAt(pageOffsets,814)==1&&PdfNavigation.PageAt(pageOffsets,2500)==2,"PDF page jump uses correct boundaries");
    Assert(PdfNavigation.PageAt(Array.Empty<double>(),-10)==0&&PdfNavigation.PageAt(pageOffsets,-10)==0,"PDF page calculation handles empty and negative positions");
    Assert(PdfNavigation.Bookmarks(fixture,default).Count==0,"PDF without outline returns an empty bookmark list");
    var outline=PdfNavigation.Bookmarks(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../fixtures/bookmarks.pdf")),default);
    Assert(outline.Count==2&&outline[0].Page==1&&outline[1].Page==2&&outline[1].Depth==1,"PDF bookmarks preserve hierarchy and destination pages");
    var positions=new ScoutSettings{PdfPositions=new(){[fixture]=new(1,2,.45,1.25,true)}};
    positions.Save(Path.Combine(temp,"preferences"));
    var roundtrip=ScoutSettings.Load(Path.Combine(temp,"preferences"));
    Assert(roundtrip.PdfPositions[fixture]==positions.PdfPositions[fixture],"PDF page fraction, zoom and sidebar survive restart");
    roundtrip.Roots.Add(root);roundtrip.Save(Path.Combine(temp,"preferences"));
    File.WriteAllText(Path.Combine(temp,"preferences","settings.json"),"{broken");
    var recovered=ScoutSettings.Load(Path.Combine(temp,"preferences"));
    Assert(recovered.PdfPositions.Count==1&&Directory.GetFiles(Path.Combine(temp,"preferences"),"*.invalid-*").Length==1,"Corrupt settings recover from backup and preserve invalid original");
    recovered.Save(Path.Combine(temp,"preferences"));File.WriteAllText(Path.Combine(temp,"preferences","settings.json"),"{broken again");
    Assert(ScoutSettings.Load(Path.Combine(temp,"preferences")).PdfPositions.Count==1,"Recovery leaves a valid backup for subsequent saves");
    File.WriteAllText(Path.Combine(temp,"preferences","settings.json"),"{\"BrandShape\":\"Radar\",\"BrandColor\":\"Violet\",\"Roots\":[\"/projects\"]}");
    var identity=ScoutSettings.Load(Path.Combine(temp,"preferences"));
    Assert(identity.BrandShape=="Scout"&&identity.IdentityVersion==2&&identity.BrandColor=="Violet"&&identity.Roots.Single()=="/projects","Identity migration applies new mascot while preserving color and roots");
    string look=Path.Combine(temp,"look"),lookFile=Path.Combine(look,"settings.json");Directory.CreateDirectory(look);
    static bool NewLook(ScoutSettings value)=>value.Typeface=="Google Sans"&&value.IconPack=="Material Symbols"&&value.UseBackdrop&&value.BackdropTint==60;
    const string oldLook="{\"IdentityVersion\":1,\"Typeface\":\"Inter\",\"IconPack\":\"Lucide\",\"UseBackdrop\":false,\"BackdropTint\":50,\"BrandColor\":\"Violet\",\"ThemeMode\":\"Oscuro\",\"CompactLauncher\":false}";
    File.WriteAllText(lookFile,oldLook);
    var updated=ScoutSettings.Load(look);
    Assert(NewLook(updated)&&updated.BrandColor=="Violet"&&updated.ThemeMode=="Oscuro"&&!updated.CompactLauncher,"Settings from 0.13.55 get the new look and keep every other preference");
    updated.Typeface="Inter";updated.IconPack="Lucide";updated.UseBackdrop=false;updated.Save(look);
    var chosen=ScoutSettings.Load(look);
    Assert(chosen.Typeface=="Inter"&&chosen.IconPack=="Lucide"&&!chosen.UseBackdrop,"The look changes only once: what is chosen after updating is kept");
    File.WriteAllText(lookFile,oldLook.Replace("}",",\"LiquidRefraction\":true}"));
    Assert(ScoutSettings.Load(look).Typeface=="Inter","Settings already written by 0.14.0 keep the look chosen there");
    string learning=Path.Combine(temp,"learning"),learningFile=Path.Combine(learning,"settings.json");Directory.CreateDirectory(learning);
    Assert(ScoutSettings.Load(Path.Combine(temp,"learning-new")).QueryLearningEnabled,"A new profile learns what is opened from the start");
    File.WriteAllText(learningFile,"{\"IdentityVersion\":2,\"LiquidRefraction\":true,\"QueryLearningEnabled\":false,\"ThemeMode\":\"Oscuro\"}");
    var learns=ScoutSettings.Load(learning);
    Assert(learns.QueryLearningEnabled&&learns.ThemeMode=="Oscuro","A profile from before gets learning on once, and keeps the rest");
    learns.QueryLearningEnabled=false;learns.Save(learning);
    Assert(!ScoutSettings.Load(learning).QueryLearningEnabled,"Learning turned off by the user stays off");
    File.WriteAllText(lookFile+".bak",oldLook);File.WriteAllText(lookFile,"{broken");ScoutSettings.Load(look);
    Assert(NewLook(ScoutSettings.Load(look)),"The new look also reaches settings recovered from their backup");
    var verifiedDoc=new IndexedDocument("/Verified.txt","Verified.txt",root,5,20);
    semantic.SavePending(verifiedDoc,"profile-09",0,new[]{new float[]{1,0}},2);
    Assert(semantic.State()==(0,0L,1L),"Diagnostic counts distinguish partial checkpoints from indexed documents");
    semantic.Put(verifiedDoc,"profile-09",new[]{"done"},new[]{new float[]{1,0}},2);
    Assert(semantic.State()==(1,1L,0L),"Atomic document commit removes completed checkpoints");
    Assert(semantic.CurrentPaths(new[]{verifiedDoc},"profile-09").Contains("/VERIFIED.TXT"),"Bulk signature validation is case-insensitive");
    Assert(semantic.CurrentPaths(new[]{verifiedDoc with{Stamp=6}},"profile-09").Count==0&&semantic.CurrentPaths(new[]{verifiedDoc},"other").Count==0,"Bulk validation rejects stale signatures and incompatible profiles");
    Assert(semantic.CurrentPaths(Array.Empty<IndexedDocument>(),"profile-09").Count==0,"Bulk validation excludes files removed from lexical index");

    // Universal extension search: any file format on disk (including compound, long, or special-char extensions)
    {
        var anyRoot = Path.Combine(temp, "any-formats");
        Directory.CreateDirectory(anyRoot);
        string[] sampleFiles = ["escena.blend", "arte.psd", "plano.dwg", "pieza.stl", "paquete.appinstaller", "motor.c++", "workspace.sublime-project", "backup.tar.gz", "tipos.d.ts"];
        foreach (string name in sampleFiles) File.WriteAllBytes(Path.Combine(anyRoot, name), [1, 2, 3, 4]);
        var anyStore = new IndexStore(Path.Combine(temp, "any-formats.sqlite"));
        await anyStore.IndexMetadataAsync([anyRoot], null, CancellationToken.None);
        Assert(anyStore.SearchNames(".blend").Any(h => h.Title == "escena.blend"), "Universal extension search finds .blend");
        Assert(anyStore.SearchNames(".psd").Any(h => h.Title == "arte.psd"), "Universal extension search finds .psd");
        Assert(anyStore.SearchNames(".dwg").Any(h => h.Title == "plano.dwg"), "Universal extension search finds .dwg");
        Assert(anyStore.SearchNames(".appinstaller").Any(h => h.Title == "paquete.appinstaller"), "Universal extension search finds >12-char extension .appinstaller");
        Assert(anyStore.SearchNames(".c++").Any(h => h.Title == "motor.c++"), "Universal extension search finds special-char extension .c++");
        Assert(anyStore.SearchNames(".sublime-project").Any(h => h.Title == "workspace.sublime-project"), "Universal extension search finds hyphenated extension .sublime-project");
        Assert(anyStore.SearchNames(".tar.gz").Any(h => h.Title == "backup.tar.gz"), "Universal extension search finds compound extension .tar.gz");
        Assert(anyStore.SearchNames(".d.ts").Any(h => h.Title == "tipos.d.ts"), "Universal extension search finds compound extension .d.ts");
        var compoundFilter = SearchQuery.Parse("ext:tar.gz");
        Assert(compoundFilter.HasFilters && compoundFilter.Matches(Path.Combine(anyRoot, "backup.tar.gz")) && !compoundFilter.Matches(Path.Combine(anyRoot, "other.gz")), "SearchQuery ext:tar.gz matches compound extension only");
        var typeCompound = SearchQuery.Parse("type:d.ts");
        Assert(typeCompound.HasFilters && typeCompound.Matches(Path.Combine(anyRoot, "tipos.d.ts")) && !typeCompound.Matches(Path.Combine(anyRoot, "app.ts")), "SearchQuery type:d.ts matches compound extension only");
    }
    Console.WriteLine($"{checks} checks passed.");
    if(args.Contains("--benchmark"))
    {
        var bulk=Path.Combine(temp,"bulk"); Directory.CreateDirectory(bulk);
        for(int i=0;i<2000;i++)File.WriteAllText(Path.Combine(bulk,$"project_{i}.py"),$"def monitor_{i}():\n    return 'sensor temperatura test_content_{i}'\n");
        var timer=System.Diagnostics.Stopwatch.StartNew(); await IndexAllAsync(store,[bulk]); timer.Stop();
        Console.WriteLine($"BENCHMARK 2000 small code files: first pass {timer.Elapsed.TotalSeconds:F3}s");
        timer.Restart(); await IndexAllAsync(store,[bulk]); timer.Stop();
        Console.WriteLine($"BENCHMARK unchanged metadata scan: {timer.Elapsed.TotalSeconds:F3}s");
        timer.Restart(); var hits=store.SearchContent("test_content_1234"); timer.Stop();
        Assert(hits.Count==1,"Benchmark query matches correct file");
        Console.WriteLine($"BENCHMARK query: {timer.Elapsed.TotalMilliseconds:F3}ms");
        var planned=Enumerable.Range(0,2000).Select(i=>new IndexedDocument($"/bulk/{i}",$"{i}",root,1,100)).ToArray();
        for(int i=0;i<planned.Length;i++)semantic.Put(planned[i],"bench",new[]{"text"},new[]{new float[]{1,0}},2);
        timer.Restart();var oldCurrent=planned.Count(d=>semantic.Current(d,"bench"));timer.Stop();var before=timer.Elapsed.TotalMilliseconds;
        timer.Restart();var bulkCurrent=semantic.CurrentPaths(planned,"bench");timer.Stop();
        Assert(oldCurrent==2000&&bulkCurrent.Count==2000,"Bulk planning returns the same current files as per-document validation");
        Console.WriteLine($"BENCHMARK semantic planning 2000 current docs: per-doc {before:F2}ms; bulk {timer.Elapsed.TotalMilliseconds:F2}ms");
    }
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(temp,true); }
sealed class InlineProgress(Action<IndexProgress> action) : IProgress<IndexProgress> { public void Report(IndexProgress p)=>action(p); }
