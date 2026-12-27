using System;
using System.Collections.Generic;
using Scout.Core;
namespace Scout;

/// <summary>Plain-language summary of the status page: one ring, one headline and
/// one or two short lines per area. Technical counters stay in the expander.</summary>
public partial class MainWindow
{
    static double Ratio(double done,double total)=>total>0?Math.Clamp(done/total,0,1):-1;
    void RefreshStatusTiles(StatusView panel,long fileNames,long fileReady,long filePending,int? semanticCurrent,int? semanticDocuments,string? memory,long fileRetained=0,long fileBlocked=0)
    {
        // Files: content checked for every cataloged name. Actionable pending excludes
        // intentionally retained repairs and inaccessible/blocked files so the ring
        // settles cleanly at 100% once actionable extraction drains.
        panel.FileTitle.Text=UiText.Get(UiStrings.StatusTileFilesTitle);
        long fileCompleted=fileNames>0?Math.Clamp(fileNames-filePending,0,fileNames):0;
        panel.FileRing.Fraction=fileNames>0?Ratio(fileCompleted,fileNames):-1;
        panel.FileRing.IsDimmed=paused;panel.FileRing.IsPaused=paused&&filePending>0;
        // The headline names what the ring measures (contents read). A sweep for
        // changes is separate work with its own percentage on the detail line.
        panel.FileHeadline.Text=UiText.Get(
            fileNames<0?UiStrings.StatusTileChecking:
            paused&&filePending>0?UiStrings.StatusTilePaused:
            filePending>0?UiStrings.StatusTileReadingContents:
            indexingBusy?UiStrings.StatusTileReviewingChanges:
            applyingFileChanges?UiStrings.StatusTileApplyingChanges:UiStrings.StatusTileUpToDate);
        panel.FileRing.IsActive=!paused&&(filePending>0||indexingBusy||applyingFileChanges);
        var fileLines=new List<string>();
        if(fileNames>=0)fileLines.Add(UiText.Get(UiStrings.StatusTileFilesRead,fileReady,fileNames));
        if(fileRetained>0||fileBlocked>0)
        {
            var notes=new List<string>(2);
            if(fileRetained>0)notes.Add(UiText.Get(UiStrings.StatusTileRetainedCount,fileRetained));
            if(fileBlocked>0)notes.Add(UiText.Get(UiStrings.StatusTileInaccessibleCount,fileBlocked));
            fileLines.Add(string.Join(" · ",notes));
        }
        if(indexingBusy&&fileProgressPercent is double scan)fileLines.Add(UiText.Get(UiStrings.StatusTileChangeCheck,scan));
        panel.FileDetail.Text=string.Join("\n",fileLines);

        // Meaning: documents whose saved vectors match the current text.
        panel.SemanticTitle.Text=UiText.Get(UiStrings.StatusTileMeaningTitle);
        var semanticLines=new List<string>();
        bool documentsOnly=settings.SemanticScope==SemanticScopes.Documents;
        int? scopedCurrent=documentsOnly&&scopeSemanticTotal is int?scopeSemanticCurrent:semanticCurrent;
        int? scopedDocuments=documentsOnly&&scopeSemanticTotal is int?scopeSemanticTotal:semanticDocuments;
        if(!settings.SemanticEnabled)
        {
            panel.SemanticRing.Fraction=-1;panel.SemanticRing.IsDimmed=true;
            panel.SemanticHeadline.Text=UiText.Get(UiStrings.StatusTileTurnedOff);
            semanticLines.Add(UiText.Get(UiStrings.StatusTileTurnOnInPreferences));
        }
        else if(scopedDocuments is not int documents)
        {
            panel.SemanticRing.Fraction=-1;panel.SemanticRing.IsDimmed=false;
            panel.SemanticHeadline.Text=UiText.Get(checkingSemanticProfile?UiStrings.StatusTileVerifyingEngine:semanticBusy?UiStrings.StatusTileProcessing:UiStrings.StatusTileNotChecked);
            if(!checkingSemanticProfile&&!semanticBusy)semanticLines.Add(UiText.Get(UiStrings.StatusTileUseVerifyEngine));
        }
        else
        {
            int current=Math.Min(scopedCurrent??0,documents);
            // A full ring while files are still unread would look finished; grey it.
            panel.SemanticRing.Fraction=documents>0?Ratio(current,documents):-1;
            panel.SemanticRing.IsDimmed=semanticPaused||(!semanticBusy&&current>=documents&&filePending>0);
            panel.SemanticHeadline.Text=UiText.Get(
                semanticBusy?(semanticPaused?UiStrings.StatusTilePaused:UiStrings.StatusTileProcessing):
                current<documents?UiStrings.StatusTilePending:
                filePending>0?UiStrings.StatusTileWaitingForText:UiStrings.StatusTileUpToDate);
            semanticLines.Add(UiText.Get(UiStrings.StatusTileDocuments,current,documents));
            semanticLines.Add(documentsOnly
                ?(scopeExcludedCount is int excluded&&excluded>0?UiText.Get(UiStrings.StatusTileScopeDocuments,excluded):UiText.Get(UiStrings.StatusTileScopeDocumentsAll))
                :UiText.Get(UiStrings.StatusTileScopeAll));
        }
        // The model can only index text that has been read; say so instead of
        // showing a full ring that looks finished.
        if(settings.SemanticEnabled&&filePending>0)semanticLines.Add(UiText.Get(UiStrings.StatusTileFilesToRead,filePending));
        panel.SemanticRing.IsPaused=settings.SemanticEnabled&&semanticBusy&&semanticPaused;
        panel.SemanticRing.IsActive=settings.SemanticEnabled&&semanticBusy&&!semanticPaused;
        panel.SemanticDetail.Text=string.Join("\n",semanticLines);

        // Media: PDF pages and audio/video timeline coverage.
        panel.MediaTitle.Text=UiText.Get(UiStrings.StatusTileMediaTitle);
        var mediaLines=new List<string>();
        if(!CurrentEngineOptions.Native||!settings.Media.NativeMultimodalEnabled)
        {
            panel.MediaRing.Fraction=-1;panel.MediaRing.IsDimmed=true;
            panel.MediaHeadline.Text=UiText.Get(UiStrings.StatusTileTurnedOff);
        }
        else
        {
            double pages=Ratio(mediaPagesDone,mediaPagesTotal),timeline=Ratio(mediaSecondsDone,mediaSecondsTotal);
            double fraction=documentsOnly?pages:(pages>=0&&timeline>=0?(pages+timeline)/2:Math.Max(pages,timeline));
            panel.MediaRing.Fraction=fraction;panel.MediaRing.IsDimmed=semanticPaused;
            panel.MediaHeadline.Text=UiText.Get(
                mediaProcessing?UiStrings.StatusTileProcessing:
                mediaStoredFiles<0?UiStrings.StatusTileChecking:
                fraction<0?UiStrings.StatusTileNoDataYet:
                fraction<1?UiStrings.StatusTilePending:UiStrings.StatusTileUpToDate);
            if(mediaStoredFiles>=0)mediaLines.Add(UiText.Get(UiStrings.StatusTileFilesSaved,mediaStoredFiles));
            if(pages>=0)mediaLines.Add(UiText.Get(UiStrings.StatusTilePdfPages,StatusRing.Percent(pages)));
            if(!documentsOnly&&timeline>=0)mediaLines.Add(UiText.Get(UiStrings.StatusTileAudioVideo,StatusRing.Percent(timeline)));
            if(documentsOnly)mediaLines.Add(UiText.Get(UiStrings.StatusTileMediaScopeDocuments));
        }
        panel.MediaRing.IsPaused=mediaProcessing&&semanticPaused;
        panel.MediaRing.IsActive=mediaProcessing&&!semanticPaused;
        panel.MediaDetail.Text=string.Join("\n",mediaLines);

        // Each card carries what can be done with it now.
        static void Offer(System.Windows.Controls.Button button,UiString? label,bool enabled=true)
        {
            button.Visibility=label is null?System.Windows.Visibility.Collapsed:System.Windows.Visibility.Visible;button.IsEnabled=enabled;
            if(label is not null&&!Equals(button.Content,UiText.Get(label)))button.Content=UiText.Get(label);
        }
        Offer(panel.FileAction,UiStrings.StatusUpdateFiles,!indexingBusy&&!applyingFileChanges);
        Offer(panel.SemanticAction,!settings.SemanticEnabled?null:semanticBusy?(semanticPaused?UiStrings.Resume:UiStrings.Pause):
            scopedDocuments is null?UiStrings.VerifyEngine:UiStrings.StatusAnalyze,!queryBusy&&!checkingSemanticProfile);
        // Media goes in the same task as the documents, so pausing one pauses the other.
        Offer(panel.MediaAction,mediaProcessing&&semanticBusy?(semanticPaused?UiStrings.Resume:UiStrings.Pause):null);

        var download=updateDownload;bool updating=download is not null&&download.Step!=UpdateStep.Offered;
        panel.UpdateCard.Visibility=updating?System.Windows.Visibility.Visible:System.Windows.Visibility.Collapsed;
        if(updating)
        {
            var (title,note)=UpdaterWindow.Describe(download!);
            panel.UpdateHeadline.Text=title;panel.UpdateDetail.Text=note;panel.UpdateAction.Content=UiText.Get(UiStrings.UpdateSee);
            panel.UpdateRing.Fraction=download!.Step==UpdateStep.Verifying?-1:download.Step==UpdateStep.Ready?1:download.Share;
            panel.UpdateRing.IsActive=download.Step is UpdateStep.Downloading or UpdateStep.Verifying;panel.UpdateRing.IsDimmed=download.Step==UpdateStep.Failed;
        }

        string device=semanticWorker?.DeviceDescription is {Length:>0} description?description:UiText.Get(UiStrings.NoActiveProcess);
        panel.EngineLine.Text=UiText.Get(UiStrings.StatusTileEngine,device,UiText.Display(SemanticModes.Normalize(settings.SemanticMode),SemanticModes.Label))+
            (memory is null?"":UiText.Get(UiStrings.StatusTileMemory,memory.Split(" (")[0]));
    }
}
