using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Scout.Core;
namespace Scout;

/// <summary>What was downloaded last, the captures and a new folder, asked for.</summary>
public partial class MainWindow
{
    static readonly Guid DownloadsId=new("374DE290-123F-4565-9164-39C4925E467B"),CapturesId=new("B7BEDE81-DF94-4682-A7D8-57A52620B86F");
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("shell32.dll",CharSet=CharSet.Unicode,PreserveSig=true)]
    static extern int SHGetKnownFolderPath(in Guid id,uint flags,IntPtr token,out IntPtr path);

    /// <summary>Where Windows has it now, which the user may have moved.</summary>
    static string? KnownFolder(Guid id)
    {
        int answer=SHGetKnownFolderPath(id,0,IntPtr.Zero,out IntPtr path);
        try{return answer==0?Marshal.PtrToStringUni(path):null;}
        finally{Marshal.FreeCoTaskMem(path);}
    }

    static string? PlaceFolder(string place)=>place switch
    {
        "desktop"=>Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        "downloads"=>KnownFolder(DownloadsId),
        _=>Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
    } is {Length:>0} found?found:null;

    string PlaceName(string place)=>place switch{"desktop"=>EnglishLevels?"the desktop":"el escritorio","downloads"=>EnglishLevels?"Downloads":"Descargas",_=>EnglishLevels?"Documents":"Documentos"};

    (string Title,string Detail,string Icon,bool Sure)? DescribeFiles(WidgetOrders.Asked asked)
    {
        bool english=EnglishLevels;
        if(asked.Order==WidgetOrder.Captures)return (english?"Your screenshots":"Tus capturas",english?"Among your photos":"En tus fotos","ImageMaterialIcon",true);
        if(asked.Order==WidgetOrder.NewFolder)
        {
            string[] parts=asked.Value!.Split('|',2);
            return ((english?"New folder":"Carpeta nueva")+(parts[1].Length>0?english?$" “{parts[1]}”":$" «{parts[1]}»":""),(english?"In ":"En ")+PlaceName(parts[0]),"FolderMaterialIcon",true);
        }
        string title=asked.Value switch
        {
            "downloads"=>english?"Your last download":"Lo último que descargaste",
            "captures"=>english?"Your last screenshot":"Tu última captura",
            var value=>value!.StartsWith("downloads:",StringComparison.Ordinal)
                ?english?"Your last download of that kind":"Lo último de ese tipo que descargaste"
                :value switch{"pdf"=>english?"Your last PDF":"Tu último PDF","image"=>english?"Your last photo":"Tu última foto","video"=>english?"Your last video":"Tu último video",_=>english?"Your last file of that kind":"Tu último archivo de ese tipo"}
        };
        return (title,english?"Looking…":"Buscando…",asked.Value is "captures" or "image"?"ImageMaterialIcon":asked.Value=="downloads"?"DownloadMaterialIcon":"FileMaterialIcon",true);
    }

    /// <summary>Off the window: a folder may be in the cloud.</summary>
    Task<FileInfo?> FindLatest(string what)=>Task.Run(()=>
    {
        if(what=="downloads")return NewestFile.In(KnownFolder(DownloadsId));
        if(what.StartsWith("downloads:",StringComparison.Ordinal))return NewestFile.In(KnownFolder(DownloadsId),what["downloads:".Length..]);
        if(what=="captures")return NewestFile.In(KnownFolder(CapturesId));
        if(!indexReady)return null;
        // Among everything Scout knows, the one that was written last.
        var filter=SearchQuery.Parse("type:"+what);
        filter=filter with{Filters=[..filter.Filters,new SearchFilter("recent","opened")]};
        return store.SearchNames("",filter:filter,limit:1).FirstOrDefault() is {} hit&&File.Exists(hit.Path)?new FileInfo(hit.Path):null;
    });

    string NothingLatest=>EnglishLevels?"There is none":"No hay ninguno";

    async Task TellLatest(ResultItem row,string what)
    {
        try{row.SetFeedback(await FindLatest(what) is {} file?file.Name+" · "+OpenedAgo(what is "captures"||what.StartsWith("downloads",StringComparison.Ordinal)?file.CreationTimeUtc:file.LastWriteTimeUtc,DateTime.UtcNow):NothingLatest);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){row.SetFeedback(NothingLatest);}
    }

    async Task RunFileOrder(WidgetOrders.Asked asked)
    {
        switch(asked.Order)
        {
            case WidgetOrder.Latest:await OpenLatest(asked.Value!);return;
            case WidgetOrder.Captures:
                if(!IsVisible)ShowScout();
                // Windows names them in its own language, and the photos are found by their name.
                string name=await Task.Run(()=>NewestFile.In(KnownFolder(CapturesId))?.Name)??"";
                ChooseFilter(SearchModes.Photos);
                QueryBox.Text=name.StartsWith("Screenshot",StringComparison.OrdinalIgnoreCase)||name.Length==0&&EnglishLevels?"screenshot":"captura";
                QueryBox.CaretIndex=QueryBox.Text.Length;
                return;
            case WidgetOrder.NewFolder:
                string[] parts=asked.Value!.Split('|',2);
                await MakeFolder(parts[0],parts[1]);
                return;
        }
    }

    async Task OpenLatest(string what)
    {
        if(await FindLatest(what) is not {} file){Notify(NothingLatest);return;}
        if(NewestFile.Runs(file.FullName))
        {
            await OffWindow.Run(()=>Launcher.Reveal(file.FullName));
            QueryBox.Clear();
            Notify(EnglishLevels?$"{file.Name} is a program: here it is in its folder":$"{file.Name} es un programa: aquí está en su carpeta");
            return;
        }
        bool known=IsPreviewableFile(file.FullName)&&await EnsureIndexReady()&&await Task.Run(()=>store.CanAccessPath(file.FullName));
        if(known)
        {
            if(!IsVisible)ShowScout();
            await ExecuteItem(new ResultItem(new(file.Name,file.FullName,file.Directory?.Name??"","",HitKinds.File),ResultGroups.Documents));
            return;
        }
        // It may have arrived a moment ago, and Scout has not read that folder yet.
        await OffWindow.Run(()=>Launcher.Open(file.FullName));
        QueryBox.Clear();Hide();
    }

    async Task MakeFolder(string place,string name)
    {
        bool english=EnglishLevels;
        if(PlaceFolder(place) is not {} parent){NotifyFailure(UiText.Get(UiStrings.CouldNotExecuteAction));return;}
        if(!IsVisible)ShowScout(); // The question needs a window behind it.
        TextBox? field=null;
        var question=new Question(english?"New folder":"Carpeta nueva",(english?"In ":"En ")+PlaceName(place),english?"Create":"Crear");
        if(!ConfirmDialog.Ask(this,question,()=>
        {
            field=new TextBox{Text=name,Margin=new Thickness(0,16,0,0),MaxLength=120};
            AutomationProperties.SetName(field,english?"Name of the folder":"Nombre de la carpeta");
            return field;
        }))return;
        name=field?.Text.Trim().TrimEnd('.')??"";
        if(name.Length==0||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0){NotifyFailure(english?"That name cannot be used for a folder":"Ese nombre no sirve para una carpeta",()=>MakeFolder(place,name).Observe("new-folder"));return;}
        string path=Path.Combine(parent,name);
        if(await Task.Run(()=>Path.Exists(path))){NotifyFailure(english?$"There already is one called “{name}”":$"Ya hay una que se llama «{name}»",()=>MakeFolder(place,name).Observe("new-folder"));return;}
        await Task.Run(()=>Directory.CreateDirectory(path));
        QueryBox.Clear();
        NotifyDone(english?$"“{name}” created in {PlaceName(place)}":$"«{name}» creada en {PlaceName(place)}",()=>
        {
            // Only while it is still empty: Windows refuses otherwise.
            try{Directory.Delete(path);}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){NotifyFailure(UiText.Get(UiStrings.UndoFailed));}
        });
    }
}
