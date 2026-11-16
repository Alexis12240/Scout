using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Scout.Core;
namespace Scout;
internal sealed class WebWindow : Window
{
    readonly WebView2 browser=new();
    readonly TextBox address=new() { MinWidth=300, Margin=new Thickness(4) };
    readonly TextBlock status=new() { Text="Google · El acceso a cuentas puede estar restringido por el sitio.", Margin=new Thickness(12), TextWrapping=TextWrapping.Wrap };
    Task? initialization;
    internal WebWindow()
    {
        Title="Scout · Internet"; Width=1100; Height=760; MinWidth=620; MinHeight=400;
        var panel=new DockPanel(); Content=panel;
        var toolbar=new DockPanel { Margin=new Thickness(8) }; DockPanel.SetDock(toolbar,Dock.Top); panel.Children.Add(toolbar);
        void Button(string text,Action action) { var b=new Button { Content=text }; b.Click+=(_,_)=>action(); DockPanel.SetDock(b,Dock.Left); toolbar.Children.Add(b); }
        Button("←",()=> { if(browser.CanGoBack) browser.GoBack(); }); Button("→",()=> { if(browser.CanGoForward)browser.GoForward(); });
        Button("↻",()=> { if(browser.CoreWebView2 is not null)browser.Reload(); });
        Button("Google",async ()=>await Navigate("https://www.google.com/"));
        toolbar.Children.Add(address);
        address.KeyDown+=async (_,e)=> { if(e.Key==Key.Enter){ e.Handled=true; var value=address.Text.Trim(); await Navigate(Queries.IsWeb(value) ? value : Queries.Google(value)); } };
        DockPanel.SetDock(status,Dock.Bottom); panel.Children.Add(status); panel.Children.Add(browser);
        Closed+=(_,_)=>browser.Dispose();
    }
    async Task Initialize()
    {
        var environment=await CoreWebView2Environment.CreateAsync(null,Path.Combine(ScoutSettings.DataDirectory,"WebProfile"));
        await browser.EnsureCoreWebView2Async(environment);
        browser.CoreWebView2.Settings.AreHostObjectsAllowed=false;
        browser.CoreWebView2.Settings.IsWebMessageEnabled=false;
        browser.CoreWebView2.SourceChanged+=(_,_)=>address.Text=browser.Source?.ToString()??"";
        browser.CoreWebView2.NavigationStarting+=(_,e)=> { if(!Queries.IsWeb(e.Uri) && e.Uri!="about:blank") { e.Cancel=true; status.Text="Enlace externo bloqueado: solo se abren páginas HTTP/HTTPS en este visor."; } };
        browser.CoreWebView2.NewWindowRequested+=(_,e)=> { e.Handled=true; if(Queries.IsWeb(e.Uri))browser.CoreWebView2.Navigate(e.Uri); };
        browser.CoreWebView2.NavigationCompleted+=(_,e)=> status.Text=e.IsSuccess ? "Perfil local persistente · Google puede limitar el inicio de sesión. No se sincroniza el perfil de Chrome." : "No se pudo cargar la página: "+e.WebErrorStatus;
    }
    internal async Task Navigate(string url)
    {
        if(!Queries.IsWeb(url))return;
        try { initialization ??= Initialize(); await initialization; browser.CoreWebView2.Navigate(url); }
        catch(Exception ex) { initialization=null; status.Text="No se pudo iniciar el visor. Comprueba WebView2 Runtime. "+ex.Message; }
    }
}
