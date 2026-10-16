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
  var root=Path.Combine(AppContext.BaseDirectory,"html-fixture");Directory.CreateDirectory(Path.Combine(root,"assets"));
  var path=Path.Combine(root,"página # 100%.html");
  File.WriteAllText(path,"<!doctype html><meta charset=utf-8><link rel=stylesheet href=assets/style.css><h1 id=title>HTML dentro de Scout</h1><p id=script>pendiente</p><canvas id=chart width=240 height=100></canvas><p><a id=local href=second.htm>Siguiente documento</a></p><script src=assets/app.js></script>");
  File.WriteAllText(Path.Combine(root,"assets","style.css"),"body{background:#f4f6fb;color:#1c2450;font:20px sans-serif;padding:32px}h1{color:rgb(20,80,160)}");
  File.WriteAllText(Path.Combine(root,"assets","app.js"),"document.getElementById('script').textContent='script-ready';let c=document.getElementById('chart').getContext('2d');c.fillStyle='#3080d0';c.fillRect(0,0,200,80);");
  File.WriteAllText(Path.Combine(root,"second.htm"),"<!doctype html><h1 id=second>Segundo documento</h1>");
  var document=LocalHtmlDocument.Open(path);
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
  Console.WriteLine("PASS real WebView2 render: Unicode/spaces/#/% filename, relative CSS and JS, canvas pixels.");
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
  Console.WriteLine("Rendered artifact: "+Path.Combine(root,"rendered-html.png"));
 }
}
