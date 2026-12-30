using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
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
   var retainedInk=app.Resources["Ink"];
   Scout.ThemePalette.Apply(app.Resources,mode,"ShellCyan",new(false,false));
   if(!ReferenceEquals(retainedInk,app.Resources["Ink"]))throw new Exception(mode+": reaplicar tema idéntico reemplazó el brush congelado.");
   foreach(var key in new[]{"GlassControlFill","GlassControlRim"})
   {
    if(app.Resources[key] is not Freezable glassBrush||!glassBrush.IsFrozen)
     throw new Exception($"{mode}: '{key}' debe estar congelado (IsFrozen == true) para evitar sobrecarga de composición.");
   }
   // Una tarjeta es la misma en toda la aplicación: blanco al 7 % sobre el cristal, que es oscuro también en el tema claro.
   if(Scout.ThemePalette.OnGlass("GlassControlFill") is not SolidColorBrush{Color:{A:18,R:255,G:255,B:255}})throw new Exception(mode+": las tarjetas deben ser de blanco al 7 %.");
   // Nothing blurs what is behind these windows, so nothing of it can come through.
   byte expectedAlpha=255;
   var dialog=Scout.ConfirmDialog.Create(owner,new("¿Salir de Scout?","","Salir"));
   Check(dialog,"confirmación "+mode,expectedAlpha);
   var popup=new Scout.TrayPopup{Width=250,Height=400};
   Check(popup,"bandeja "+mode,expectedAlpha);
   Transition(popup,app.Resources);
   int closes=0;popup.Closing+=(_,_)=>{closes++;popup.Dismiss();};popup.Dismiss();popup.Dismiss();
   if(closes!=1)throw new Exception("Cierre reentrante en bandeja.");
   dialog.Close();
  }
  owner.Close();
  CheckGlassShaderAndSnapshotGuards();
  CheckSixPaletteGlassContrast(app.Resources);
  CheckAdaptiveGlass(app.Resources);
  CheckBlackGlass(app.Resources);
  CheckBackdropCopy();
  CheckTintedButton();
  CheckGlassFrame();
  CheckOneDrop();
  CheckOneShadow();
  CheckShadowRing();
  CheckEffectsRun();
  app.Shutdown();
 }
 // The still bar and the same bar inside the joined glass are described to the shader with the same numbers.
 static void CheckGlassFrame()
 {
  const int radii=Scout.Glass.GlassFrame.Radii,shape=Scout.Glass.GlassFrame.Shape,lens=Scout.Glass.GlassFrame.Lens,rims=Scout.Glass.GlassFrame.Rims;
  var material=new Scout.Glass.GlassMaterial(null,3.4,0.8,0.18,0.45,0.35,new Scout.Glass.GlassTouch(new Point(100,20),Scout.Glass.GlassTouch.Pressed),Scout.Glass.GlassPresence.Unfocused);
  var bar=new Scout.Glass.IslandGlass(Scout.Glass.IslandPose.Rest(new Rect(0,0,760,74),37),material);
  var absent=new Scout.Glass.IslandGlass(Scout.Glass.IslandPose.None,default);
  foreach(double power in new[]{0.15,0.72,1.0})foreach(double scale in new[]{1.0,1.5,2.0})
  {
   var optics=new Scout.Glass.GlassOptics(power,1);
   var still=Scout.Glass.GlassFrame.Still(bar,optics,scale);
   var joined=new Scout.Glass.GlassFrame(bar,absent,absent,optics).Joined(new Size(780,94),scale,new Vector(10,10));
   if(still[radii].X!=joined[radii].X||still[radii].W!=joined[radii].W||still[shape].Z!=joined[shape].Z||still[shape].W!=joined[shape].W
    ||still[lens].X!=joined[lens].X||still[lens].W!=joined[lens].W||still[rims].X!=joined[rims].X||still[rims].Z!=joined[rims].Z||still[rims].Z!=0.6||still[Scout.Glass.GlassFrame.Ends].X!=joined[Scout.Glass.GlassFrame.Ends].X)
    throw new Exception($"La barra quieta y la barra en la fusión no se describen igual (fuerza {power}, escala {scale}).");
   if(joined[Scout.Glass.GlassFrame.BarBox]!=new System.Windows.Media.Media3D.Point4D(390,47,380,37)||joined[Scout.Glass.GlassFrame.PanelBox].X>-1000)
    throw new Exception("Una isla no está donde se dibuja, o una que falta sí aparece.");
   if(still[Scout.Glass.GlassFrame.Touch].X!=100||joined[Scout.Glass.GlassFrame.Touch].X!=110||joined[Scout.Glass.GlassFrame.Touch].Y!=30||still[Scout.Glass.GlassFrame.Touched].X!=joined[Scout.Glass.GlassFrame.Touched].X)
    throw new Exception("La luz del toque no cae en el mismo punto con la isla quieta y en la fusión.");
  }
  var first=Scout.Glass.GlassPresence.Arriving(Scout.Glass.GlassPresence.Arrived(0));
  if(first!=new Scout.Glass.GlassPresence(0.25,0.30,0.40)||Scout.Glass.GlassPresence.Arriving(Scout.Glass.GlassPresence.Arrived(0.130))!=Scout.Glass.GlassPresence.Full||Scout.Glass.GlassPresence.Focused(1)!=Scout.Glass.GlassPresence.Full||Scout.Glass.GlassPresence.Focused(0)!=Scout.Glass.GlassPresence.Unfocused)
   throw new Exception("El cristal no se enciende en 130 ms desde un cuarto de lente, o no vuelve entero con el foco.");
  var light=new Scout.Glass.TouchLight();
  light.Aim(new Point(50,10),Scout.Glass.GlassTouch.Pressed);
  for(int i=0;i<9;i++)light.Advance(0.01);
  if(light.Power!=Scout.Glass.GlassTouch.Pressed||light.At!=new Point(50,10)||!light.Settled)throw new Exception("La luz del toque no llega a los 86 ms, o no nace bajo el puntero.");
  light.Aim(new Point(150,10),0);light.Advance(0.15);
  if(light.Power is <=0.07 or >=0.09||light.At.X is <=50 or >=150)throw new Exception("La luz del toque no se va en 300 ms o no sigue al puntero.");
  var size=new Size(760,74);
  if(Scout.Glass.GlassTouch.On(size,new Point(10,10),0.16).Power!=0.16||Math.Abs(Scout.Glass.GlassTouch.On(size,new Point(10,90),0.16).Power-0.056)>1e-9||Scout.Glass.GlassTouch.On(size,new Point(10,400),0.16).Power!=0)
   throw new Exception("La isla vecina recibe la luz al 35 %, y nada si está lejos.");
  Console.WriteLine("PASS: la isla quieta y la misma isla en la fusión comparten la descripción del cuadro");
 }
 // While two islands are one drop, the tint of the upper one is measured on all of it. At rest nothing of that is left.
 static void CheckOneDrop()
 {
  var bar=Scout.Glass.IslandPose.Rest(new Rect(0,0,760,74),37);var none=Scout.Glass.IslandPose.None;var rest=new Rect(0,86,760,420);var strip=new Rect(175,86,410,64);
  var alone=((1.0,0.0),(1.0,0.0));
  if(Scout.Glass.GlassFrame.Drops(bar,none,none)!=alone||Scout.Glass.GlassFrame.Drops(bar,none,Scout.Glass.IslandPose.Rest(rest,23))!=alone
   ||Scout.Glass.GlassFrame.Drops(bar,Scout.Glass.IslandPose.Rest(strip,32),Scout.Glass.IslandPose.Rest(new Rect(0,162,760,340),23))!=alone)
   throw new Exception("Las islas quietas no llevan cada una su tinte.");
  foreach(double closing in new[]{0.0,1.0})
  {
   var before=Scout.Glass.GlassFrame.Drops(bar,none,none).Bar;double least=1;
   for(int i=1;i<=400;i++)
   {
    double t=i/400.0;
    var now=Scout.Glass.GlassFrame.Drops(bar,none,Scout.Glass.LiquidIslandMotion.Panel(t,rest,760,closing)).Bar;
    if(now.Share is <=0 or >1||Math.Abs(now.Share-before.Share)>0.06||i>1&&before.Share<0.99&&Math.Abs(now.Reach-before.Reach)>14)throw new Exception($"El tinte de la barra salta en {t:F3}: {before} a {now}.");
    before=now;least=Math.Min(least,now.Share);
   }
   if(Math.Abs(least-74.0/506)>0.01||before!=(1.0,0.0))throw new Exception($"Unida al panel, la barra debe ser {74.0/506:F2} de la gota y no {least:F2}.");
  }
  var three=Scout.Glass.GlassFrame.Drops(bar,Scout.Glass.LiquidIslandMotion.Player(0.4,strip),none);
  if(three.Bar.Share is <0.4 or >0.6||three.Player!=(1.0,0.0))throw new Exception("La música que sale de la barra forma con ella una sola gota.");
  Console.WriteLine("PASS: el tinte se mide sobre la gota completa mientras las islas están unidas");
 }
 // The shadow only paints its ring. It has to be the same picture as painting all of it and leaving out what the glass covers.
 static void CheckShadowRing()
 {
  const int width=360,height=240;
  byte[] Pixels(Visual visual){var picture=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);picture.Render(visual);var pixels=new byte[width*height*4];picture.CopyPixels(pixels,width*4,0);return pixels;}
  foreach(var (size,radius,below,above) in new[]{(new Size(300,180),23.0,0.0,0.0),(new Size(300,180),23.0,300.0,0.0),(new Size(301.5,74),37.0,300.0,180.0),(new Size(120,64),32.0,0.0,120.0),(new Size(210.4,90.7),12.0,90.0,0.0)})
  {
   var stage=new Canvas{Width=width,Height=height,Background=Brushes.White};
   var shadow=new Scout.Glass.ContactShadow{Width=size.Width,Height=size.Height,Radius=radius,Strength=1,Below=below,Above=above};
   Canvas.SetLeft(shadow,24);Canvas.SetTop(shadow,24);stage.Children.Add(shadow);
   stage.Measure(new Size(width,height));stage.Arrange(new Rect(0,0,width,height));stage.UpdateLayout();
   var whole=new DrawingVisual();
   using(var dc=whole.RenderOpen())
   {
    dc.DrawRectangle(Brushes.White,null,new Rect(0,0,width,height));
    var piece=new Rect(new Point(24,24),size);double middle=piece.X+piece.Width/2,under=Math.Min(below,piece.Width),over=Math.Min(above,piece.Width);
    var mask=new GeometryGroup{FillRule=FillRule.EvenOdd};
    mask.Children.Add(new RectangleGeometry(new Rect(piece.X-8,piece.Y-6,piece.Width+16,piece.Height+16)));mask.Children.Add(new RectangleGeometry(piece,radius,radius));
    if(under>0)mask.Children.Add(new RectangleGeometry(new Rect(middle-under/2,piece.Bottom+8,under,2)));
    if(over>0)mask.Children.Add(new RectangleGeometry(new Rect(middle-over/2,piece.Y-6,over,2)));
    dc.PushClip(mask);
    for(int i=7;i>=0;i--)dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)Math.Round(2+(7-i)*.85),0,0,0)),null,new Rect(piece.X-i,piece.Y+2-i,piece.Width+i*2,piece.Height+i*2),radius+i,radius+i);
    dc.Pop();
   }
   byte[] ring=Pixels(stage),all=Pixels(whole);int worst=0,at=0;
   for(int i=0;i<ring.Length;i++)if(Math.Abs(ring[i]-all[i])>worst){worst=Math.Abs(ring[i]-all[i]);at=i/4;}
   if(worst>3)throw new Exception($"La sombra de {size} cambió: {worst} niveles en {at%width},{at/width}.");
   if(ring.Min()>240)throw new Exception("La sombra no se dibujó.");
  }
  Console.WriteLine("PASS: la sombra pinta solo su orilla y se ve igual");
 }
 // Two still islands, 12 apart: the shadow between them is that of one drop, never the sum of both.
 static void CheckOneShadow()
 {
  byte[] Draw(bool upper,bool lower,bool share)
  {
   const int width=240,height=170;var stage=new Canvas{Width=width,Height=height,Background=Brushes.White};
   void Put(double top,bool above)
   {
    var one=new Scout.Glass.ContactShadow{Width=200,Height=60,Radius=23,Strength=1};
    if(share){one.Above=above?200:0;one.Below=above?0:200;}
    Canvas.SetLeft(one,20);Canvas.SetTop(one,top);stage.Children.Add(one);
   }
   if(upper)Put(15,false);if(lower)Put(87,true);
   stage.Measure(new Size(width,height));stage.Arrange(new Rect(0,0,width,height));stage.UpdateLayout();
   var picture=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);picture.Render(stage);
   var pixels=new byte[width*height*4];picture.CopyPixels(pixels,width*4,0);
   return Enumerable.Range(75,12).Select(y=>pixels[(y*width+width/2)*4]).ToArray();
  }
  var first=Draw(true,false,false);var second=Draw(false,true,false);var one=Draw(true,true,true);
  for(int i=0;i<12;i++)if(Math.Abs(one[i]-Math.Min(first[i],second[i]))>1)throw new Exception($"Sombra entre las islas, a {i} px: {one[i]} en lugar de {Math.Min(first[i],second[i])}.");
  if(one.Min()>250)throw new Exception("Entre las islas ya no hay sombra.");
  Console.WriteLine("PASS: entre dos islas hay una sola sombra");
 }
 // Every step that WPF takes to put an effect on screen, short of drawing it: the cloud has no graphics card.
 static void CheckEffectsRun()
 {
  var appRoot=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../src/Scout.App"));
  PixelShader Load(string file)
  {
   var shader=new PixelShader();
   using(var stream=File.OpenRead(Path.Combine(appRoot,"Glass",file)))shader.SetStreamSource(stream);
   shader.Freeze();return shader;
  }
  var optics=new Scout.Glass.GlassOptics(1,1);
  Scout.Glass.IslandGlass Island(Brush? tint,double top)=>new(Scout.Glass.IslandPose.Rest(new Rect(0,top,760,74),37),new Scout.Glass.GlassMaterial(tint,3.4,0.8,0.18,0.45,0.35,default,Scout.Glass.GlassPresence.Full));
  var gradient=new LinearGradientBrush(Colors.Black,Colors.Transparent,90);gradient.Freeze();
  var still=new Scout.Glass.LiquidGlassEffect(Load("LiquidGlass.ps"));
  var joined=new Scout.Glass.LiquidFusionEffect(Load("LiquidFusion.ps"));
  foreach(var tint in new Brush?[]{Brushes.Black,gradient,null})
  {
   still.Show(Island(tint,0),optics,1.5);
   if(still.Ramp is not ImageBrush{ImageSource.Width:3})throw new Exception("La isla quieta no lleva una columna de tinte.");
   joined.Show(new Scout.Glass.GlassFrame(Island(tint,0),new(Scout.Glass.IslandPose.None,default),Island(tint,86),optics),new Size(780,200),1.5,new Vector(10,10));
   if(joined.Ramp is not ImageBrush{ImageSource.Width:9})throw new Exception("La fusión no lleva tres columnas de tinte.");
  }
  var icon=new System.Windows.Shapes.Path{Width=20,Height=20,Data=Geometry.Parse("M4 3h5v14h-5z"),Fill=Brushes.White};
  icon.Measure(new Size(20,20));icon.Arrange(new Rect(0,0,20,20));
  Scout.Glass.IconBend.Start(icon,Load("IconBend.ps"),[(0,1),(100,0)],[(0,1.3),(100,1)]);
  if(icon.Effect is not Scout.Glass.IconBend)throw new Exception("El icono no recibió el doblez.");
  Console.WriteLine("PASS: los tres efectos del cristal se crean y reciben sus valores");
 }
 // The main button follows the light behind it, and its text stays readable at both ends with the six accents.
 static void CheckTintedButton()
 {
  if(Math.Abs(Scout.Glass.TintedLight.Amount(0)+.08)>1e-9||Math.Abs(Scout.Glass.TintedLight.Amount(1)-.12)>1e-9||Math.Abs(Scout.Glass.TintedLight.Amount(.5))>1e-9)
   throw new Exception("Botón teñido: la luz del fondo no va de 8 % de negro a 12 % de blanco.");
  const int width=20,height=6;var pixels=new int[width*height];
  for(int i=0;i<pixels.Length;i++)pixels[i]=i%width<width/2?0:0xFFFFFF;
  var pin=GCHandle.Alloc(pixels,GCHandleType.Pinned);
  try
  {
   var light=new double[5];var at=pin.AddrOfPinnedObject();
   if(!Scout.Glass.TintedLight.Read(at,width*4,width,height,0,0,width,height,light)||light[0]>.001||Math.Abs(light[2]-.5)>.001||light[4]<.999)throw new Exception("Botón teñido: columnas mal leídas.");
   if(Scout.Glass.TintedLight.Read(at,width*4,width,height,1,0,width+1,height,light))throw new Exception("Botón teñido: leyó fuera de la copia.");
  }
  finally{pin.Free();}
  double worst=99;
  foreach(string brand in Scout.ThemePalette.BrandPalettes)
  {
   var (fill,ink)=Scout.AccentTheme.OnGlass(((SolidColorBrush)Scout.BrandArt.Paint(brand)).Color);
   if(Scout.AccentTheme.Contrast(fill,Color.FromRgb(84,84,84))<3)throw new Exception(brand+": el botón principal no se separa del panel.");
   foreach(double amount in new[]{-.08,0,.12})
   {
    byte tone=(byte)(amount<0?0:255);double a=Math.Abs(amount);byte Mix(byte c)=>(byte)Math.Round(c+(tone-c)*a);
    double contrast=Scout.AccentTheme.Contrast(Color.FromRgb(Mix(fill.R),Mix(fill.G),Mix(fill.B)),ink);worst=Math.Min(worst,contrast);
    if(contrast<4.5)throw new Exception($"{brand}: la letra del botón principal baja a {contrast:F2}.");
   }
  }
  if(Scout.AccentTheme.Contrast(Color.FromRgb(0xC0,0x34,0x2B),Colors.White)<4.5)throw new Exception("La letra blanca no se lee sobre el rojo.");
  Console.WriteLine($"PASS Botón teñido: sigue la luz del fondo y su letra no baja de {worst:F2} a 1 con ningún acento.");
 }
 static void CheckAdaptiveGlass(ResourceDictionary resources)
 {
  Color Over(Color top,double below){double a=top.A/255.0;byte Mix(byte c)=>(byte)Math.Round(c*a+below*(1-a));return Color.FromRgb(Mix(top.R),Mix(top.G),Mix(top.B));}
  var tints=new[]
  {
   (Dark:true,Stops:new[]{Color.FromArgb(0xFE,7,7,7),Color.FromArgb(0x76,0x1D,0x1D,0x1D),Color.FromArgb(40,0x1D,0x1D,0x1D)}),
   (Dark:false,Stops:new[]{Color.FromArgb(0xF6,0xFA,0xFA,0xFA),Color.FromArgb(0xD2,0xE6,0xE6,0xE6),Color.FromArgb(40,0xE6,0xE6,0xE6)})
  };
  foreach(var (dark,stops) in tints)
  {
   Scout.ThemePalette.Apply(resources,dark?"Oscuro":"Claro","ShellCyan",new(!dark,false));
   var text=((SolidColorBrush)resources["Muted"]).Color;
   var source=new LinearGradientBrush();foreach(var stop in stops)source.GradientStops.Add(new GradientStop(stop,0.5));
   for(int backdrop=0;backdrop<=255;backdrop+=5)
   {
    var adapted=Scout.Glass.GlassContrast.Adapt(source,dark,text,backdrop);
    if(!adapted.IsFrozen)throw new Exception("El tinte adaptable debe estar congelado.");
    foreach(var stop in adapted.GradientStops)
    {
     double contrast=Scout.AccentTheme.Contrast(text,Over(stop.Color,backdrop));
     if(contrast<4.4)throw new Exception($"Texto secundario ilegible: tema {(dark?"oscuro":"claro")}, fondo {backdrop}, contraste {contrast:0.00}.");
    }
    for(int i=0;i<stops.Length;i++)if(adapted.GradientStops[i].Color.A<stops[i].A)throw new Exception("El tinte no puede bajar del elegido.");
   }
   var bar=new LinearGradientBrush();bar.GradientStops.Add(new GradientStop(stops[2],0.2));bar.GradientStops.Add(new GradientStop(stops[2],0.9));
   var kept=Scout.Glass.GlassContrast.Adapt(bar,dark,text,dark?255:0,0.68);
   if(kept.GradientStops[0].Color.A<=stops[2].A||kept.GradientStops[1].Color.A!=stops[2].A)throw new Exception("La barra se cierra detrás del texto y conserva el cristal claro debajo.");
  }
  var pixels=new int[240*60];
  IntPtr memory=Marshal.AllocHGlobal(pixels.Length*4);
  try
  {
   Array.Fill(pixels,0x808080);Marshal.Copy(pixels,0,memory,pixels.Length);
   var flat=Scout.Glass.BackdropSample.Read(memory,240*4,240,60,0,0,240,60)??throw new Exception("Sin muestra del fondo liso.");
   if(flat.Busy!=0||flat.Darkest!=flat.Brightest||Math.Abs(flat.Darkest-128)>1)throw new Exception($"Fondo liso mal leído: {flat}.");
   for(int i=0;i<pixels.Length;i++)pixels[i]=(i%240/10)%2==0?0xFFFFFF:0;Marshal.Copy(pixels,0,memory,pixels.Length);
   var busy=Scout.Glass.BackdropSample.Read(memory,240*4,240,60,0,0,240,60)??throw new Exception("Sin muestra del fondo con detalle.");
   if(busy.Busy<0.9||busy.Darkest>5||busy.Brightest<250)throw new Exception($"Fondo con detalle mal leído: {busy}.");
   // Una ventana blanca detrás de la cuarta franja, que además entra un poco en la quinta: solo se cierra ahí.
   for(int i=0;i<pixels.Length;i++)pixels[i]=i/240 is >=30 and <41?0xFFFFFF:0;Marshal.Copy(pixels,0,memory,pixels.Length);
   var strips=Scout.Glass.BackdropSample.Read(memory,240*4,240,60,0,0,240,60)?.Strips??throw new Exception("Sin lectura por franjas.");
   if(strips.Length!=6||strips.Where((s,i)=>s.Brightest>250!=(i==3)).Any())throw new Exception($"Franjas mal leídas: {string.Join(", ",strips)}.");
   CheckCards();
   CheckStrips(strips.Select(s=>s.Brightest).ToArray(),y=>y is >=0.5 and <41/60.0?255:0);
   if(Scout.Glass.BackdropSample.Read(memory,240*4,240,60,-5000,0,-4000,60) is not null)throw new Exception("Fuera de la escena no debe haber muestra.");
  }
  finally{Marshal.FreeHGlobal(memory);}
  Console.WriteLine("PASS: cristal adaptable, contraste sobre todo fondo y lectura de la escena");
 }
 // En una pieza alta cada franja protege solo lo suyo, y el texto se lee en toda la altura.
 static void CheckStrips(double[] behind,Func<double,double> desktop)
 {
  var text=Color.FromRgb(0xB4,0xB7,0xC2);
  double limit=Scout.Glass.GlassContrast.BackgroundLimit(text,true);
  // Con el tinte más claro que se puede elegir, que es donde la protección tiene que trabajar.
  var source=Scout.Glass.BlackGlass.Widgets(30);
  var adapted=Scout.Glass.GlassContrast.Adapt(source,true,text,behind);
  if(!adapted.IsFrozen)throw new Exception("El tinte por franjas debe estar congelado.");
  for(int i=0;i<=600;i++)
  {
   double y=i/600.0,shown=desktop(y)*(1-Scout.Glass.GlassRamp.Sample(adapted,y).A/255.0);
   if(shown>limit+0.5)throw new Exception($"El texto no se lee a la altura {y:0.00}: {shown:0} de {limit:0}.");
   if(Scout.Glass.GlassRamp.Sample(adapted,y).A<Scout.Glass.GlassRamp.Sample(source,y).A-1)throw new Exception("Una franja no puede quedar más abierta que el tinte elegido.");
  }
  if(Scout.Glass.GlassRamp.Sample(adapted,1).A!=Scout.Glass.GlassRamp.Sample(source,1).A||Scout.Glass.GlassRamp.Sample(adapted,0.4).A>Scout.Glass.GlassRamp.Sample(source,0.4).A+1)
   throw new Exception("Una ventana blanca en una franja no debe cerrar las demás.");
  if(Scout.Glass.GlassRamp.Sample(adapted,0.6).A<=Scout.Glass.GlassRamp.Sample(source,0.6).A)throw new Exception("La franja con blanco detrás debe cerrarse.");
 }
 // En Ajustes el texto va sobre tarjetas: con blanco puro detrás, la tarjeta ya puesta sigue dejando leer el texto chico.
 static void CheckCards()
 {
  var text=Color.FromRgb(0xB4,0xB7,0xC2);
  var adapted=Scout.Glass.GlassContrast.Adapt(Scout.Glass.BlackGlass.Panel(30),true,text,new double[]{255,255,255,255,255,255},cards:true);
  for(int i=0;i<=100;i++)
  {
   double under=255*(1-Scout.Glass.GlassRamp.Sample(adapted,i/100.0).A/255.0),card=under+(255-under)*18/255;
   byte level=(byte)Math.Round(card);
   double contrast=Scout.AccentTheme.Contrast(text,Color.FromRgb(level,level,level));
   if(contrast<4.45)throw new Exception($"El texto de una tarjeta no se lee sobre blanco: {contrast:0.00}.");
  }
 }
 static void CheckBackdropCopy()
 {
  var copy=new Scout.Glass.BackdropCopy();
  const int stride=64,rows=48,flat=0x1FC87B;
  var pixels=new int[stride*rows];Array.Fill(pixels,flat);
  foreach(var (w,h) in new[]{(64,48),(33,7),(1,1)})
  {
   copy.Update(pixels,stride,0,0,w,h,3);
   if(copy.Width!=(w+1)/2||copy.Height!=(h+1)/2)throw new Exception($"Copia de {w}x{h} con medidas {copy.Width}x{copy.Height}.");
   if(copy.Pixels.Any(pixel=>(pixel&0xFFFFFF)!=flat))throw new Exception("Un color parejo debe salir igual de la copia.");
  }
  // What lies outside the area, as past the edge of the desktop, must not leak in.
  for(int i=0;i<pixels.Length;i++)if(i%stride<16)pixels[i]=0;
  copy.Update(pixels,stride,16,0,48,rows,3);
  if(copy.Pixels.Any(pixel=>(pixel&0xFFFFFF)!=flat))throw new Exception("La copia mezcla píxeles de fuera de su zona.");
  // The finest pattern a screen can show comes out smooth: this is the grain that text left on the panel.
  for(int i=0;i<pixels.Length;i++)pixels[i]=(i%stride/2)%2==0?0xFFFFFF:0;
  copy.Update(pixels,stride,0,0,stride,rows,3);
  for(int x=9;x<copy.Width-8;x++)
   if(Math.Abs((copy.Pixels[10*copy.Width+x]&255)-(copy.Pixels[10*copy.Width+x-1]&255))>3)throw new Exception("La copia deja grano sobre un dibujo fino.");
  if(Scout.Glass.BackdropCopy.Rest(3,3)!=0||Math.Abs(Scout.Glass.BackdropCopy.Rest(5,3)-4)>1e-9)throw new Exception("El desenfoque que falta está mal calculado.");
  Console.WriteLine("PASS: copia reducida pareja, sin mezclar lo de fuera y sin grano");
 }
 static void CheckBlackGlass(ResourceDictionary resources)
 {
  Scout.ThemePalette.Apply(resources,"Oscuro","ShellCyan",new(false,false));
  var ink=((SolidColorBrush)resources["Ink"]).Color;var muted=((SolidColorBrush)resources["Muted"]).Color;
  double Alpha(LinearGradientBrush brush,double at)
  {
   var stops=brush.GradientStops;
   for(int i=1;i<stops.Count;i++)if(at<=stops[i].Offset)
    return stops[i].Offset==stops[i-1].Offset?stops[i].Color.A:stops[i-1].Color.A+(stops[i].Color.A-stops[i-1].Color.A)*(at-stops[i-1].Offset)/(stops[i].Offset-stops[i-1].Offset);
   return stops[^1].Color.A;
  }
  double OnWhite(Color text,double alpha){byte level=(byte)Math.Ceiling(255-alpha);return Scout.AccentTheme.Contrast(text,Color.FromRgb(level,level,level));}
  var pieces=new(string Name,Func<int,LinearGradientBrush> Make,double TextBottom)[]
  {
   ("barra",Scout.Glass.BlackGlass.Bar,Scout.Glass.BlackGlass.BarTextBottom),("panel",Scout.Glass.BlackGlass.Panel,1),
   ("widgets",Scout.Glass.BlackGlass.Widgets,0),("ventana",tint=>Scout.Glass.BlackGlass.Window(tint,620),0)
  };
  foreach(var (name,make,textBottom) in pieces)foreach(int tint in new[]{30,60,85})
  {
   var brush=make(tint);
   if(!brush.IsFrozen)throw new Exception($"{name}: el tinte debe estar congelado.");
   if(brush.GradientStops.Any(stop=>stop.Color.R+stop.Color.G+stop.Color.B!=0))throw new Exception($"{name}: el tinte debe ser negro puro.");
   if(brush.GradientStops[0].Color.A!=Scout.Glass.BlackGlass.ScaleAlpha(240,tint))throw new Exception($"{name}: todas las piezas empiezan igual de negras arriba.");
   for(int i=1;i<brush.GradientStops.Count;i++)
    if(brush.GradientStops[i].Color.A>brush.GradientStops[i-1].Color.A||brush.GradientStops[i].Offset<brush.GradientStops[i-1].Offset)throw new Exception($"{name}: el tinte solo puede abrirse hacia abajo.");
   if(tint==60)for(double at=0;at<=textBottom;at+=0.01)
    if(OnWhite(muted,Alpha(brush,at))<4.5||at<=0.30&&OnWhite(ink,Alpha(brush,at))<7)throw new Exception($"{name}: texto ilegible sobre blanco al {at:P0}.");
  }
  foreach(double height in new[]{120.0,480.0,900.0})
  {
   var window=Scout.Glass.BlackGlass.Window(60,height);
   if(height>=200&&Math.Abs(window.GradientStops[1].Offset*height-40)>0.01)throw new Exception("El negro de arriba de una ventana mide 40 px, sin importar su altura.");
  }
  Console.WriteLine("PASS: negro en degradado, igual arriba en todas las piezas y legible sobre blanco");
 }
 static void CheckGlassShaderAndSnapshotGuards()
 {
  var appRoot=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../src/Scout.App"));

  // M-02: the two programs of the glass are the current text, compiled, embedded, and load into WPF.
  var compiler=Marshal.GetDelegateForFunctionPointer<Scout.Glass.GlassShader.Compiler>(NativeLibrary.GetExport(
   NativeLibrary.Load(Path.Combine(Path.GetDirectoryName(typeof(Application).Assembly.Location)!,"D3DCompiler_47_cor3.dll")),"D3DCompile"));
  var csproj=File.ReadAllText(Path.Combine(appRoot,"Scout.App.csproj"));
  foreach(var program in new[]{Scout.Glass.GlassShader.Rest,Scout.Glass.GlassShader.Joined,Scout.Glass.IconBend.Program,Scout.Glass.ScrollSoftness.Program})
  {
   var file=program.Resource["Scout.Glass.".Length..];
   var bytes=File.ReadAllBytes(Path.Combine(appRoot,"Glass",file));
   if(!bytes.AsSpan().SequenceEqual(program.Compile(compiler)))throw new Exception($"{file} no corresponde a su texto: vuelve a compilarlo.");
   var shader=new PixelShader();
   using(var stream=new MemoryStream(bytes,writable:false))shader.SetStreamSource(stream);
   shader.Freeze();
   if(!csproj.Contains($"LogicalName=\"{program.Resource}\"",StringComparison.Ordinal))throw new Exception($"Scout.App.csproj no incrusta {file}.");
  }

  // M-03 & M-06: LiquidBackdropCapture defaults to WDA_EXCLUDEFROMCAPTURE (real-time live refraction)
  // and exposes Pre-Show Snapshot + Snipping pause lifecycle without redundant GPU Array.Copy.
  var captureSource=File.ReadAllText(Path.Combine(appRoot,"Glass","LiquidBackdropCapture.cs"));
  if(!captureSource.Contains("DefaultUseExcludeFromCapture = true",StringComparison.Ordinal))
   throw new Exception("LiquidBackdropCapture debe activar refracción en tiempo real por defecto (DefaultUseExcludeFromCapture = true).");
  foreach(var member in new[]{"CapturePreShowSnapshot()","ToggleSnipping()"})
  {
   if(!captureSource.Contains(member,StringComparison.Ordinal))
    throw new Exception($"LiquidBackdropCapture no expone {member}.");
  }
  if(captureSource.Contains("Array.Copy(src, dst, src.Length)",StringComparison.Ordinal))
   throw new Exception("LiquidBackdropCapture aún contiene la copia redundante Array.Copy(src, dst, src.Length) en modo GPU.");
  if(captureSource.Contains("dc.GetHdc()",StringComparison.Ordinal))
   throw new Exception("LiquidBackdropCapture aún usa GDI+ dc.GetHdc() sobre scan0 en lugar de NativeDibBuffer.");
  foreach(var token in new[]{"CreateDIBSection","0x40000000","NativeDibBuffer","SelfTestNativeCapture"})
  {
   if(!captureSource.Contains(token,StringComparison.Ordinal))
    throw new Exception($"LiquidBackdropCapture debe usar {token} para captura Win32 determinista.");
  }

  // Live native Win32 DIB capture self-test via Scout.dll.
  string? scoutDll=new[]{
   Path.Combine(appRoot,"bin","Release","net10.0-windows10.0.19041.0","Scout.dll"),
   Path.Combine(appRoot,"bin","Debug","net10.0-windows10.0.19041.0","Scout.dll")
  }.FirstOrDefault(File.Exists);
  if(scoutDll is null)
   throw new Exception("No se encontró Scout.dll compilado (Release/Debug) para ejecutar SelfTestNativeCapture.");
  var scoutAsm=Assembly.LoadFrom(scoutDll);
  var captureType=scoutAsm.GetType("Scout.Glass.LiquidBackdropCapture",throwOnError:true)!;
  var selfTest=captureType.GetMethod("SelfTestNativeCapture",BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public)
   ??throw new Exception("LiquidBackdropCapture no expone SelfTestNativeCapture(out int).");
  object?[] args=new object?[]{0};
  bool captured=(bool)(selfTest.Invoke(null,args)??false);
  int nonZeroPixels=args[0] is int n?n:0;
  if(!captured)
   throw new Exception("LiquidBackdropCapture.SelfTestNativeCapture falló: StretchBlt/CreateDIBSection no devolvió éxito.");

  // The cloud has no graphics card and never turns the glass on, so the effects of the real app are created here on purpose.
  foreach(var (type,resource) in new[]{("LiquidGlassEffect","LiquidGlass.ps"),("LiquidFusionEffect","LiquidFusion.ps")})
  {
   var shader=new PixelShader();
   using(var stream=scoutAsm.GetManifestResourceStream("Scout.Glass."+resource)!)shader.SetStreamSource(stream);
   shader.Freeze();
   var effectType=scoutAsm.GetType("Scout.Glass."+type,throwOnError:true)!;
   var effect=Activator.CreateInstance(effectType,shader)!;
   if(effectType.GetProperty("Ramp")!.GetValue(effect) is not ImageBrush{ImageSource.Width:>0})throw new Exception($"{type} nace sin el dibujo de su tinte.");
  }

  Console.WriteLine($"PASS M-01/M-02/M-03/M-06 guards: GlassControlFill/Rim congelados, los dos programas del cristal corresponden a su texto, refracción en tiempo real (DefaultUseExcludeFromCapture = true) + PreShowSnapshot + NativeDibBuffer SelfTestNativeCapture OK (nonZeroPixels={nonZeroPixels}/1024).");
 }
 static void CheckSixPaletteGlassContrast(ResourceDictionary resources)
 {
  // M-05: All 6 brand palettes meet WCAG >= 4.5:1 contrast over both Dark (#000000) and Light (#FFFFFF) glass surfaces.
  foreach(string mode in new[]{"Oscuro","Claro"})
  {
   bool isDark=mode=="Oscuro";
   Color glassBackdrop=Scout.ThemePalette.ExtremeGlassSurface(isDark);
   foreach(string palette in Scout.ThemePalette.BrandPalettes)
   {
    Scout.ThemePalette.Apply(resources,mode,palette,new(false,false));
    var accent=((SolidColorBrush)resources["Accent"]).Color;
    var accentInk=((SolidColorBrush)resources["AccentInk"]).Color;
    var surface=((SolidColorBrush)resources["SurfaceBrush"]).Color;
    var ink=((SolidColorBrush)resources["Ink"]).Color;
    var muted=((SolidColorBrush)resources["Muted"]).Color;
    double accentGlassRatio=Scout.AccentTheme.Contrast(accent,glassBackdrop);
    if(accentGlassRatio<Scout.ThemePalette.MinWcagContrast)
     throw new Exception($"M-05 fallo contraste {mode}/{palette}: Accent vs glass {accentGlassRatio:F2}:1 < 4.5:1.");
    double accentSurfaceRatio=Scout.AccentTheme.Contrast(accent,surface);
    if(accentSurfaceRatio<Scout.ThemePalette.MinWcagContrast)
     throw new Exception($"M-05 fallo contraste {mode}/{palette}: Accent vs SurfaceBrush {accentSurfaceRatio:F2}:1 < 4.5:1.");
    double accentInkRatio=Scout.AccentTheme.Contrast(accent,accentInk);
    if(accentInkRatio<Scout.ThemePalette.MinWcagContrast)
     throw new Exception($"M-05 fallo contraste {mode}/{palette}: Accent vs AccentInk {accentInkRatio:F2}:1 < 4.5:1.");
    if(!Scout.ThemePalette.MeetsGlassContrast(ink,isDark)||!Scout.ThemePalette.MeetsGlassContrast(muted,isDark))
     throw new Exception($"M-05 fallo contraste {mode}/{palette}: Ink/Muted por debajo de 4.5:1 sobre cristal.");
   }
  }
  Console.WriteLine($"PASS M-05 6-palette glass contrast: {Scout.ThemePalette.BrandPalettes.Length} paletas ({string.Join(", ",Scout.ThemePalette.BrandPalettes)}) cumplen WCAG >= 4.5:1 sobre cristal Oscuro (#000000) y Claro (#FFFFFF).");
 }
 static void Transition(Scout.MaterialWindow window,ResourceDictionary resources)
 {
  var hwnd=new WindowInteropHelper(window).Handle;
  foreach(string mode in new[]{"Claro","Oscuro","Claro"})foreach(int opacity in new[]{30,50,85})
  {
   Scout.ThemePalette.Apply(resources,mode,"ShellCyan",new(false,false));window.SetMaterial(true,opacity);
   DwmGetWindowAttribute(hwnd,38,out var backdrop,4);
   var color=((SolidColorBrush)window.Surface.Background).Color;
   if(backdrop==3)throw new Exception("Windows pone su material detrás de una pieza que dibuja su propia curva.");
   // Nothing blurs what is behind, so it stays readable whatever the transparency setting says.
   bool follows=color.A==255&&color.R==(mode=="Oscuro"?24:250);
   if(!follows)throw new Exception("El material no sigue el tema actual al cambiar sin cerrar ventana.");
   if(Rim(window).Visibility!=(mode=="Oscuro"?Visibility.Visible:Visibility.Collapsed))throw new Exception("La orilla de luz es solo de lo oscuro.");
   window.Surface.Width=420;window.Surface.Height=180;window.Surface.Measure(new Size(420,180));window.Surface.Arrange(new Rect(0,0,420,180));window.Surface.UpdateLayout();
   var bitmap=new RenderTargetBitmap(420,180,96,96,PixelFormats.Pbgra32);bitmap.Render(window.Surface);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var output=System.IO.File.Create(System.IO.Path.Combine(AppContext.BaseDirectory,$"material-transition-{mode}-{opacity}.png"));encoder.Save(output);
   Console.WriteLine($"PASS transición misma ventana {mode} tinte{opacity}% · DWM={backdrop} alpha={color.A}");
  }
  Scout.ThemePalette.Apply(resources,"Claro","ShellCyan",new(true,true));window.SetMaterial(true,30);
  DwmGetWindowAttribute(hwnd,38,out var fallback,4);
  if(((SolidColorBrush)window.Surface.Background).Color.A!=255||fallback==3||window.Surface.BorderThickness.Left!=2||Rim(window).Visibility==Visibility.Visible)throw new Exception("Alto contraste no aplica fondo sólido real.");
  foreach(var key in new[]{"GlassControlFill","GlassControlRim"})
  {
   if(resources[key] is not SolidColorBrush hcBrush||hcBrush.Color.A!=255)
    throw new Exception($"Alto contraste: '{key}' debe caer a SolidColorBrush opaco (A == 255).");
  }
  Console.WriteLine("PASS alto contraste: material solicitado cae a fondo sólido real");
 }
 static Scout.Glass.GlassRim Rim(Scout.MaterialWindow window)=>((System.Windows.Controls.Grid)window.Content).Children.OfType<Scout.Glass.GlassRim>().Single();
 static void Check(Scout.MaterialWindow window,string name,byte expectedAlpha)
 {
  var hwnd=new WindowInteropHelper(window).EnsureHandle();
  window.SetMaterial(true,30);
  if((GetStyle(hwnd,-16)&0x00C00000)!=0)throw new Exception(name+": caption nativo presente.");
  if(!Scout.Glass.PerPixelAlpha.Owns(window))throw new Exception(name+": la ventana no dibuja su propia curva.");
  if(window.Background is not SolidColorBrush background||background.Color.A!=0)throw new Exception(name+": fondo opaco fuera de la curva.");
  window.Surface.Width=420;window.Surface.Height=180;window.Surface.Measure(new Size(420,180));window.Surface.Arrange(new Rect(0,0,420,180));window.Surface.UpdateLayout();
  var bitmap=new RenderTargetBitmap(420,180,96,96,PixelFormats.Pbgra32);bitmap.Render(window.Surface);
  var pixels=new byte[420*180*4];bitmap.CopyPixels(pixels,420*4,0);
  // Interior points away from labels/borders: no WPF overlay in the first 22 px.
  int Seen(int y)=>pixels[(y*420+30)*4+3];
  if(pixels[3]!=0||pixels[(179*420+419)*4+3]!=0)throw new Exception(name+": la esquina no es curva.");
  // The menu of the tray is the grey of the other menus; a dialog is black that opens.
  if(Scout.ThemePalette.IsDark&&window is Scout.TrayPopup&&window.Surface.Background is not SolidColorBrush{Color:{R:24}})throw new Exception(name+": no es el gris de los menús.");
  // A question opens over the bar, which is dark with Windows in light too.
  if(window is not Scout.TrayPopup)
  {
   if(window.Surface.Background is not LinearGradientBrush black||black.GradientStops.Any(stop=>stop.Color.A!=255))throw new Exception(name+": falta el negro en degradado.");
   // It opens in grey and not in transparency.
   int Light(int y)=>pixels[(y*420+30)*4+2];
   if(Seen(10)!=255||Seen(150)!=255||Light(10)>1||Light(150)<=Light(50)||Light(150)>30)throw new Exception($"{name}: el negro no se abre hacia abajo ({Light(10)}, {Light(50)}, {Light(150)}), o se transparenta.");
  }
  else if(window.Surface.Background is not SolidColorBrush tint||tint.Color.A!=expectedAlpha||Seen(10)!=expectedAlpha||Seen(50)!=expectedAlpha)throw new Exception(name+": franja WPF sobre el material.");
  if(window is not Scout.TrayPopup&&(!ReferenceEquals(window.TryFindResource("Ink"),Scout.ThemePalette.Glass["Ink"])||Rim(window).Visibility!=Visibility.Visible))throw new Exception(name+": lo que va sobre la barra no lleva sus colores.");
  window.SetMaterial(false,30);
  if(((SolidColorBrush)window.Surface.Background).Color.A!=255)throw new Exception(name+": no respeta fondo sólido.");
  window.SetMaterial(true,30);
  Console.WriteLine("PASS "+name+": sin caption ni franja WPF, esquina curva, material correcto, preferencia sólida/cristal y recuperación.");
 }
}
