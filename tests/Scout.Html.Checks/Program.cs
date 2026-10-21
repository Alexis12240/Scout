using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Scout;
internal static class Program
{
 [STAThread]static int Main()
 {
  var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
  var view=new HtmlPreview();
  var window=new Window{Title="Scout HTML verification",Width=800,Height=560,Left=-20000,Top=-20000,ShowInTaskbar=false,Content=view};
  window.Loaded+=async(_,_)=>
  {
   int result=0;
   try{await Check(view);}
   catch(Exception ex){Console.Error.WriteLine(ex);result=1;}
   finally{view.Dispose();window.Close();app.Shutdown(result);}
  };
  window.Show();return app.Run();
 }
 static async Task Check(HtmlPreview view)
 {
  var root=Path.Combine(AppContext.BaseDirectory,"html-fixture");Directory.CreateDirectory(Path.Combine(root,"assets"));Directory.CreateDirectory(Path.Combine(root,"whatsnew"));
  File.WriteAllText(Path.Combine(root,"index.html"),"<!doctype html><h1>Documentation root</h1>");
  var path=Path.Combine(root,"whatsnew","página # 100%.html");
  File.WriteAllText(path,"<!doctype html><meta charset=utf-8><link rel=stylesheet href='../assets/style.css'><h1 id=title>HTML dentro de Scout</h1><p id=script>pendiente</p><canvas id=chart width=240 height=100></canvas><img id=logo src='../assets/logo.svg'><p><a id=local href=../second.htm>Siguiente documento</a></p><script src='../assets/app.js'></script>");
  File.WriteAllText(Path.Combine(root,"assets","style.css"),"body{background:#f4f6fb;color:#1c2450;font:20px sans-serif;padding:32px}h1{color:rgb(20,80,160)}");
  File.WriteAllText(Path.Combine(root,"assets","app.js"),"document.getElementById('script').textContent='script-ready';let c=document.getElementById('chart').getContext('2d');c.fillStyle='#3080d0';c.fillRect(0,0,200,80);");
  File.WriteAllText(Path.Combine(root,"assets","logo.svg"),"<svg xmlns='http://www.w3.org/2000/svg' width='32' height='32'><rect width='32' height='32' fill='purple'/></svg>");
  File.WriteAllText(Path.Combine(root,"second.htm"),"<!doctype html><h1 id=second>Segundo documento</h1>");
  var document=LocalHtmlDocument.Open(path);
  if(document.Folder!=root||!document.Address.AbsolutePath.StartsWith("/whatsnew/")||document.LocalPath(new Uri(document.Address,"../second.htm").AbsoluteUri)!=Path.Combine(root,"second.htm"))throw new Exception("Nested documentation root was not resolved.");
  if(document.LocalPath("https://"+document.Host+"/%2e%2e%2foutside.html") is not null||document.LocalPath("https://another.invalid/second.htm") is not null)throw new Exception("Local source lookup escaped the mapped documentation root.");
  var standalone=Path.Combine(root,"whatsnew","standalone.html");File.WriteAllText(standalone,"<h1>Standalone</h1><a href='../second.htm'>Link only</a>");
  if(LocalHtmlDocument.Open(standalone).Folder!=Path.GetDirectoryName(standalone))throw new Exception("An HTML link without resource evidence expanded the site root.");
  var deep=Path.Combine(root,"one","two","three","four");Directory.CreateDirectory(deep);var deepPage=Path.Combine(deep,"deep.html");File.WriteAllText(deepPage,"<link rel='stylesheet' href='../../../../assets/style.css'>");
  if(LocalHtmlDocument.Open(deepPage).Folder!=deep)throw new Exception("Resource root discovery exceeded its three-parent bound.");
  if(!document.Address.AbsoluteUri.Contains("%23")||!document.Address.AbsoluteUri.Contains("%25")||!LocalHtmlDocument.Supports("UPPER.HTM")||LocalHtmlDocument.Supports("app.exe"))throw new Exception("Local HTML path/type handling failed.");
  await view.LoadAsync(path,Path.Combine(root,"profile")).WaitAsync(TimeSpan.FromSeconds(40));
  var core=view.Browser.CoreWebView2;
  async Task Until(string expression)
  {
   var deadline=DateTime.UtcNow.AddSeconds(15);
   while(DateTime.UtcNow<deadline){if(await core.ExecuteScriptAsync(expression)=="true")return;await Task.Delay(100);}
   throw new Exception("Timed out waiting for rendered HTML: "+expression);
  }
  await Until("document.getElementById('script')?.textContent === 'script-ready'");
  await Until("getComputedStyle(document.getElementById('title')).color === 'rgb(20, 80, 160)'");
  await Until("document.getElementById('chart').getContext('2d').getImageData(10,10,1,1).data[3] === 255");
  await Until("document.getElementById('logo').complete && document.getElementById('logo').naturalWidth === 32");
  Console.WriteLine("PASS real WebView2 render: nested Unicode/spaces/#/% filename, parent CSS/JS/image, canvas pixels; bounded site root and source traversal checks.");
  using(var png=File.Create(Path.Combine(root,"rendered-html.png")))await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,png);
  await core.ExecuteScriptAsync("document.getElementById('local').click()");await Until("!!document.getElementById('second')");
  if(!view.Browser.CanGoBack)throw new Exception("Local navigation history missing.");
  view.Browser.GoBack();await Until("!!document.getElementById('title')");
  Console.WriteLine("PASS relative HTML link and back navigation within the viewer.");
  if(core.Settings.AreHostObjectsAllowed||core.Settings.IsWebMessageEnabled||LocalHtmlDocument.IsWebAddress("file:///C:/Windows/win.ini")||LocalHtmlDocument.IsWebAddress("ms-settings:"))throw new Exception("Preview exposed native integration or an external application scheme.");
  Console.WriteLine("PASS preview separation: no host objects/messages or file/application scheme navigation.");
  view.Pause();if(!core.IsMuted)throw new Exception("Hidden preview is not muted.");view.Resume();if(core.IsMuted)throw new Exception("Preview mute state did not restore.");
  Console.WriteLine("PASS preview pause/resume preserves mute state.");
  using(var abandoned=new HtmlPreview()){var pending=abandoned.LoadAsync(path,Path.Combine(root,"profile"));abandoned.Dispose();await pending.WaitAsync(TimeSpan.FromSeconds(5));}
  Console.WriteLine("PASS closing a preview during environment initialization.");
  var python= @"C:\Work\tools\Python312\Doc\html\whatsnew\3.12.html";
  if(File.Exists(python))
  {
   var expected=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(python)!,".."));
   if(LocalHtmlDocument.Open(python).Folder!=expected)throw new Exception("Real Python documentation root mismatch.");
   using var actual=new HtmlPreview();var actualWindow=new Window{Width=900,Height=600,Left=-20000,Top=-20000,ShowInTaskbar=false,Content=actual};actualWindow.Show();
   try
   {
    await actual.LoadAsync(python,Path.Combine(root,"profile")).WaitAsync(TimeSpan.FromSeconds(40));
    var deadline=DateTime.UtcNow.AddSeconds(20);bool rendered=false;
    while(DateTime.UtcNow<deadline)
    {
     if(await actual.Browser.CoreWebView2.ExecuteScriptAsync("document.readyState === 'complete' && [...document.styleSheets].some(s => s.href?.includes('pydoctheme.css') && s.cssRules.length > 0) && !!document.querySelector('.sphinxsidebar') && [...document.images].some(i => i.complete && i.naturalWidth > 0)")=="true"){rendered=true;break;}
     await Task.Delay(100);
    }
    if(!rendered)throw new Exception("Real Python documentation did not render stylesheet/sidebar/image resources.");
    using var capture=File.Create(Path.Combine(root,"rendered-python-documentation.png"));await actual.Browser.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,capture);
    Console.WriteLine("PASS real Python 3.12 documentation: parent _static stylesheet CSSOM, sidebar and image loaded; original read-only.");
   }
   finally{actualWindow.Close();}
  }
  Console.WriteLine("Rendered artifact: "+Path.Combine(root,"rendered-html.png"));
 }
}
