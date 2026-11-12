using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class Program
{
 [DllImport("user32.dll",EntryPoint="GetWindowLongW")]static extern int GetStyle(IntPtr hwnd,int index);
 [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
 [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out int value,int size);
 [STAThread]static void Main()
 {
  var app=new Application();
  var style=new Style(typeof(Window));style.Setters.Add(new Setter(Window.BackgroundProperty,Brushes.Black));
  app.Resources["ScoutWindow"]=style;app.Resources["BorderBrush"]=Brushes.Gray;app.Resources["SelectionBrush"]=Brushes.DarkSlateBlue;
  app.Resources["BrandWindowIcon"]=new DrawingImage();
  var owner=new Window();new WindowInteropHelper(owner).EnsureHandle();
  foreach(string mode in new[]{"Oscuro","Claro"})
  {
   Scout.ThemePalette.Apply(app.Resources,mode,"ShellCyan",new(false,false));
   byte expectedAlpha=mode=="Oscuro"?(byte)204:(byte)224;
   var dialog=Scout.ConfirmDialog.Create(owner,"¿Salir de Scout?");
   Check(dialog,"confirmación "+mode,expectedAlpha);
   var popup=new Scout.TrayPopup{Width=250,Height=400};
   Check(popup,"bandeja "+mode,expectedAlpha);
   int closes=0;popup.Closing+=(_,_)=>{closes++;popup.Dismiss();};popup.Dismiss();popup.Dismiss();
   if(closes!=1)throw new Exception("Cierre reentrante en bandeja.");
   dialog.Close();
  }
  owner.Close();app.Shutdown();
 }
 static void Check(Scout.MaterialWindow window,string name,byte expectedAlpha)
 {
  var hwnd=new WindowInteropHelper(window).EnsureHandle();
  // Reproduce the previous DialogTheme policy before applying the shared material.
  int opaqueCaption=0x262120;DwmSetWindowAttribute(hwnd,35,ref opaqueCaption,4);
  window.SetMaterial(true,30);
  if((GetStyle(hwnd,-16)&0x00C00000)!=0)throw new Exception(name+": caption nativo presente.");
  DwmGetWindowAttribute(hwnd,35,out var caption,4);
  if(caption==opaqueCaption)throw new Exception(name+": color de caption opaco no restablecido, 0x"+caption.ToString("X8"));
  if(window.Background is not SolidColorBrush background||background.Color.A!=0)throw new Exception(name+": fondo WPF opaco sobre DWM.");
  if(window.Surface.Background is not SolidColorBrush tint||tint.Color.A!=expectedAlpha)throw new Exception(name+": tinte de superficie incorrecto.");
  window.Surface.Width=420;window.Surface.Height=180;window.Surface.Measure(new Size(420,180));window.Surface.Arrange(new Rect(0,0,420,180));window.Surface.UpdateLayout();
  var bitmap=new RenderTargetBitmap(420,180,96,96,PixelFormats.Pbgra32);bitmap.Render(window.Surface);
  var pixels=new byte[420*180*4];bitmap.CopyPixels(pixels,420*4,0);
  // Interior points away from labels/borders: no WPF overlay in the first 22 px.
  if(pixels[(10*420+10)*4+3]!=expectedAlpha||pixels[(50*420+10)*4+3]!=expectedAlpha)throw new Exception(name+": franja WPF sobre el material.");
  window.SetMaterial(false,30);
  if(((SolidColorBrush)window.Surface.Background).Color.A!=255)throw new Exception(name+": no respeta fondo sólido.");
  window.SetMaterial(true,30);
  Console.WriteLine("PASS "+name+": sin caption ni franja WPF, tinte uniforme, preferencia sólida/cristal y recuperación.");
 }
}
