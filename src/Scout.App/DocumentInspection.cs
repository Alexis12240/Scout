using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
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
            var panel=new StackPanel{Margin=new Thickness(18)};
            void Line(string text,bool heading=false)=>panel.Children.Add(new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,FontSize=heading?20:14,Margin=new Thickness(0,0,0,12)});
            Line(UiText.Get(UiStrings.MenuIndexState),true);
            if(inspection.Name is {} name)Line(name);
            Line(inspection.State switch
            {
                DocumentInspectionState.NotIndexed=>UiText.Get(UiStrings.Remaining22),
                DocumentInspectionState.Restricted=>UiText.Get(UiStrings.Remaining23),
                DocumentInspectionState.Missing=>UiText.Get(UiStrings.Remaining24),
                DocumentInspectionState.Offline=>UiText.Get(UiStrings.Remaining25),
                DocumentInspectionState.UnsupportedPath=>UiText.Get(UiStrings.Remaining26),
                _=>inspection.TextState switch
                {
                    DocumentTextState.Complete=>UiText.Get(UiStrings.Remaining27),
                    DocumentTextState.Partial=>UiText.Get(UiStrings.Remaining28),
                    DocumentTextState.Empty=>UiText.Get(UiStrings.Remaining29),
                    DocumentTextState.Unsupported=>UiText.Get(UiStrings.Remaining30),
                    DocumentTextState.Skipped=>UiText.Get(UiStrings.Remaining31),
                    DocumentTextState.Stale=>UiText.Get(UiStrings.Remaining32),
                    DocumentTextState.Unverified=>UiText.Get(UiStrings.Remaining33),
                    _=>UiText.Get(UiStrings.Remaining34)
                }
            });
            if(inspection.State==DocumentInspectionState.Available)
            {
                string? detail=inspection.Reason switch
                {
                    "char_limit"=>UiText.Get(UiStrings.Remaining35),
                    "page_limit"=>UiText.Get(UiStrings.Remaining36),
                    "file_limit"=>UiText.Get(UiStrings.Remaining37),
                    "office_entry_limit"=>UiText.Get(UiStrings.Remaining38),
                    "office_entry_missing"=>UiText.Get(UiStrings.Remaining39),
                    "binary"=>UiText.Get(UiStrings.Remaining40),
                    "coverage_unrecorded"=>UiText.Get(UiStrings.Remaining41),
                    "extraction_epoch_unverified"=>UiText.Get(UiStrings.Remaining42),
                    "extractor_version_changed"=>UiText.Get(UiStrings.Remaining43),
                    "pending_extraction"=>UiText.Get(UiStrings.Remaining44),
                    _=>null
                };
                if(detail is not null)Line(detail);
                Line(UiText.Get(UiStrings.Remaining45,inspection.Bytes,inspection.TextCharacters));
                Line(UiText.Get(UiStrings.Remaining71,inspection.RevisionEpoch,inspection.BodyVersion,inspection.ExtractorProfile??UiText.Get(UiStrings.Remaining46),inspection.IdentityProvider??UiText.Get(UiStrings.Remaining46)));
                Line(UiText.Get(UiStrings.Remaining47));
            }
            var back=new Button{Content=UiText.Get(UiStrings.Remaining10),HorizontalAlignment=HorizontalAlignment.Right,MinWidth=110};back.Click+=(_,_)=>BackInternalPage();panel.Children.Add(back);
            ShowInternalPage(UiText.Get(UiStrings.MenuIndexState),new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        }
        catch(OperationCanceledException)when(ntfsAccessLifetime.IsCancellationRequested||exiting){}
        catch(Exception error){if(!exiting)Notify(UiText.Get(UiStrings.Remaining48)+error.GetType().Name);}
    });
}
