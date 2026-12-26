using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    async Task ShowPendingFiles()
    {
        if(!await EnsureIndexReady())return;
        var page=new PendingFilesPage(path=>{try{Launcher.Reveal(path);}catch(Exception error){FailureLog.RecordTolerated(error,"pending-reveal");NotifyFailure(UiText.Get(UiStrings.ResultGone));}});
        ShowInternalPage(UiText.Get(UiStrings.PendingFiles),page);
        // It is opened from Status, so going back returns there.
        internalPageBack=()=>{ShowDiagnostics();return true;};
        try{page.Show(await Task.Run(()=>PendingFilesPage.Read(LastIssues(),store.PendingExtractionDetails(PendingFilesDisplayLimit),store.WorkGraph.PendingIssues(store.Documents().Concat(store.MediaDocuments())))));}
        catch(Exception error){FailureLog.RecordTolerated(error,"pending-files");page.Fail(error.GetType().Name+": "+error.Message);}
    }
    IReadOnlyList<string> LastIssues()
    {
        var lines=new List<string>();if(!File.Exists(store.IssueReportPath))return lines;
        using var reader=new StreamReader(new FileStream(store.IssueReportPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete));
        while(reader.ReadLine() is string line)lines.Add(line);
        return lines;
    }
}
