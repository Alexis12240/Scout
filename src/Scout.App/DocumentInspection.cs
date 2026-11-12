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
            Line(UiText.TranslateLabel("Estado de indexación"),true);
            if(inspection.Name is {} name)Line(name);
            Line(inspection.State switch
            {
                DocumentInspectionState.NotIndexed=>UiText.TranslateLabel("El archivo no figura en el catálogo actual."),
                DocumentInspectionState.Restricted=>UiText.TranslateLabel("No hay acceso autorizado a este archivo. No se muestran sus datos guardados."),
                DocumentInspectionState.Missing=>UiText.TranslateLabel("El archivo no está disponible en esa ubicación. No se muestran datos históricos."),
                DocumentInspectionState.Offline=>UiText.TranslateLabel("La ubicación está desconectada o el archivo no está descargado. No se ha intentado descargarlo."),
                DocumentInspectionState.UnsupportedPath=>UiText.TranslateLabel("No se puede inspeccionar esta ruta como archivo."),
                _=>inspection.TextState switch
                {
                    DocumentTextState.Complete=>UiText.TranslateLabel("Texto completo según el contrato de extracción vigente."),
                    DocumentTextState.Partial=>UiText.TranslateLabel("Texto disponible con cobertura parcial."),
                    DocumentTextState.Empty=>UiText.TranslateLabel("La extracción actual no encontró texto."),
                    DocumentTextState.Unsupported=>UiText.TranslateLabel("Este formato no tiene extracción de texto disponible."),
                    DocumentTextState.Skipped=>UiText.TranslateLabel("La extracción fue omitida por sus límites o política."),
                    DocumentTextState.Stale=>UiText.TranslateLabel("El texto guardado necesita revisión: cambió el archivo o el contrato de extracción."),
                    DocumentTextState.Unverified=>UiText.TranslateLabel("Hay datos guardados cuya vigencia no está acreditada para esta revisión."),
                    _=>UiText.TranslateLabel("Nombre disponible; extracción de texto pendiente.")
                }
            });
            if(inspection.State==DocumentInspectionState.Available)
            {
                string? detail=inspection.Reason switch
                {
                    "char_limit"=>UiText.TranslateLabel("Se alcanzó el límite de caracteres del canal de texto."),
                    "page_limit"=>UiText.TranslateLabel("Solo se procesó el número de páginas permitido por este contrato."),
                    "file_limit"=>UiText.TranslateLabel("El archivo supera el tamaño permitido para esta extracción."),
                    "office_entry_limit"=>UiText.TranslateLabel("El contenido interno de Office supera el límite de expansión permitido."),
                    "office_entry_missing"=>UiText.TranslateLabel("No se encontró la entrada de texto esperada dentro del documento Office."),
                    "binary"=>UiText.TranslateLabel("El contenido se identificó como binario, no como texto legible."),
                    "coverage_unrecorded"=>UiText.TranslateLabel("El texto heredado no incluye un registro de cobertura verificable."),
                    "extraction_epoch_unverified"=>UiText.TranslateLabel("El registro guardado no acredita esta revisión del archivo."),
                    "extractor_version_changed"=>UiText.TranslateLabel("La versión del extractor disponible es distinta de la usada para el texto guardado."),
                    "pending_extraction"=>UiText.TranslateLabel("El nombre ya está en el catálogo; el contenido aún espera su turno."),
                    _=>null
                };
                if(detail is not null)Line(detail);
                Line(UiText.Format($"Tamaño: {inspection.Bytes:N0} bytes · texto guardado: {inspection.TextCharacters:N0} caracteres"));
                Line(UiText.Format($"Revisión: {inspection.RevisionEpoch} · versión de extracción: {inspection.BodyVersion}\nPerfil de extracción: {inspection.ExtractorProfile??UiText.TranslateLabel("sin registrar")}\nProveedor de identidad: {inspection.IdentityProvider??UiText.TranslateLabel("sin registrar")}"));
                Line(UiText.TranslateLabel("Esta vista comprueba el catálogo y el canal de texto. La semántica, OCR, audio y video no se dan por completados a partir de este estado."));
            }
            var back=new Button{Content=UiText.TranslateLabel("Volver a Scout"),HorizontalAlignment=HorizontalAlignment.Right,MinWidth=110};back.Click+=(_,_)=>BackInternalPage();panel.Children.Add(back);
            ShowInternalPage(UiText.TranslateLabel("Estado de indexación"),new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        }
        catch(OperationCanceledException)when(ntfsAccessLifetime.IsCancellationRequested||exiting){}
        catch(Exception error){if(!exiting)Notify(UiText.TranslateLabel("No se pudo comprobar el estado del archivo · ")+error.GetType().Name);}
    });
}
