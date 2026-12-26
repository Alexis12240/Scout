using System;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    Task ShowDocumentInspection(string path)=>backendActivities.RunAsync(async()=>
    {
        if(exiting||!await EnsureIndexReady()||catalogConfigurationChanging)return;
        long revision=searchRevision;
        try
        {
            var inspection=await Task.Run(()=>store.InspectDocument(path,ntfsAccessLifetime.Token));
            if(exiting||catalogConfigurationChanging||searchRevision!=revision)return;
            if(inspection.State==DocumentInspectionState.Available&&!store.CanAccessPath(path))
                inspection=new(DocumentInspectionState.Restricted,DocumentTextState.NotChecked,"access_changed");
            // The page says it in one sentence; what the engine recorded goes with the technical details.
            var technical=new System.Text.StringBuilder();void Line(string text)=>technical.AppendLine(text);
            Line(inspection.State switch
            {
                DocumentInspectionState.NotIndexed=>UiText.Get(UiStrings.FileNotCurrentCatalog),
                DocumentInspectionState.Restricted=>UiText.Get(UiStrings.AccessFileNotAuthorized),
                DocumentInspectionState.Missing=>UiText.Get(UiStrings.FileUnavailableAtLocation),
                DocumentInspectionState.Offline=>UiText.Get(UiStrings.LocationOfflineFileNot),
                DocumentInspectionState.UnsupportedPath=>UiText.Get(UiStrings.PathCannotInspectedAs),
                _=>inspection.TextState switch
                {
                    DocumentTextState.Complete=>UiText.Get(UiStrings.CompleteTextAccordingCurrent),
                    DocumentTextState.Partial=>UiText.Get(UiStrings.TextAvailablePartialCoverage),
                    DocumentTextState.Empty=>UiText.Get(UiStrings.CurrentExtractionFoundNo),
                    DocumentTextState.Unsupported=>UiText.Get(UiStrings.TextExtractionUnavailableFormat),
                    DocumentTextState.Skipped=>UiText.Get(UiStrings.ExtractionWasSkippedDue),
                    DocumentTextState.Stale=>UiText.Get(UiStrings.SavedTextNeedsReview),
                    DocumentTextState.Unverified=>UiText.Get(UiStrings.SavedDataHasNot),
                    _=>UiText.Get(UiStrings.NameAvailableTextExtraction)
                }
            });
            if(inspection.State==DocumentInspectionState.Available)
            {
                string? detail=inspection.Reason switch
                {
                    "char_limit"=>UiText.Get(UiStrings.TextChannelCharacterLimit),
                    "page_limit"=>UiText.Get(UiStrings.OnlyNumberPagesAllowed),
                    "file_limit"=>UiText.Get(UiStrings.FileExceedsSizeAllowed),
                    "office_entry_limit"=>UiText.Get(UiStrings.InternalOfficeContentExceeds),
                    "office_entry_missing"=>UiText.Get(UiStrings.ExpectedTextEntryWas),
                    "binary"=>UiText.Get(UiStrings.ContentWasIdentifiedAs),
                    "coverage_unrecorded"=>UiText.Get(UiStrings.LegacyTextHasNo),
                    "extraction_epoch_unverified"=>UiText.Get(UiStrings.SavedRecordDoesNot),
                    "extractor_version_changed"=>UiText.Get(UiStrings.AvailableExtractorVersionDiffers),
                    "pending_extraction"=>UiText.Get(UiStrings.NameAlreadyCatalogContent),
                    _=>null
                };
                if(detail is not null)Line(detail);
                Line(UiText.Get(UiStrings.SizeBytesSavedText,inspection.Bytes,inspection.TextCharacters));
                Line(UiText.Get(UiStrings.RevisionExtractionVersionExtraction,inspection.RevisionEpoch,inspection.BodyVersion,inspection.ExtractorProfile??UiText.Get(UiStrings.NotRecorded),inspection.IdentityProvider??UiText.Get(UiStrings.NotRecorded)));
                Line(UiText.Get(UiStrings.ViewChecksCatalogText));
            }
            ShowInternalPage(UiText.Get(UiStrings.MenuIndexState),DocumentStatusPage.Build(inspection,technical.ToString().Trim()));
        }
        catch(OperationCanceledException)when(ntfsAccessLifetime.IsCancellationRequested||exiting){}
        catch(Exception error){if(!exiting){FailureLog.RecordTolerated(error,"document-status");Notify(UiText.Get(UiStrings.FileStatusFailed));}}
    });
}
