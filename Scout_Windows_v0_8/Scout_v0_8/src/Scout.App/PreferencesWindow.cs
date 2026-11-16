using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scout.Core;
namespace Scout;
internal sealed class PreferencesWindow : Window
{
    internal uint Modifiers,VirtualKey;
    internal string Typeface="Inter";
    internal bool Smooth,Semantic,Backdrop,UseWindowsKey,Startup,Compact,AutoFavorites;
    internal int Tint;
    internal string Device="Auto",Scope="Todo";
    internal string SemanticMode="Economico",MonitorMode="Cursor";
    internal string IconPack="Lucide",BrandShape="Radar",BrandColor="Cyan";
    internal PreferencesWindow(ScoutSettings settings)
    {
        Style=(Style)Application.Current.FindResource("ScoutWindow");Title="Scout · Apariencia y atajo";Width=510;Height=660;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Modifiers=settings.HotkeyModifiers;VirtualKey=settings.HotkeyKey;
        var panel=new StackPanel{Margin=new Thickness(20)};Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        panel.Children.Add(new TextBlock{Text="Atajo global",FontSize=16,Margin=new Thickness(0,0,0,8)});
        var capture=new TextBox{Text=Hotkeys.Describe(Modifiers,VirtualKey),IsReadOnly=true};panel.Children.Add(capture);
        var warning=new TextBlock{Text="Haz clic y pulsa una combinación. Esta versión usa combinaciones de teclas. Sustituir Inicio con Windows sola se configura con la opción inferior.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,16),Foreground=System.Windows.Media.Brushes.LightGray};panel.Children.Add(warning);
        capture.PreviewKeyDown+=(_,e)=>
        {
            e.Handled=true;var key=e.Key==Key.System ? e.SystemKey : e.Key;
            if(key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)return;
            
            // WPF and Win32 use different bit values for Alt, Control, Shift, Windows.
            uint native=0;if((Keyboard.Modifiers&ModifierKeys.Alt)!=0)native|=1;if((Keyboard.Modifiers&ModifierKeys.Control)!=0)native|=2;if((Keyboard.Modifiers&ModifierKeys.Shift)!=0)native|=4;if((Keyboard.Modifiers&ModifierKeys.Windows)!=0)native|=8;
            var vk=(uint)KeyInterop.VirtualKeyFromKey(key);
            if(!Hotkeys.Valid(native,vk)){warning.Text="Elige modificadores + letra, número, Espacio o F1–F11.";return;}
            Modifiers=native;VirtualKey=vk;capture.Text=Hotkeys.Describe(native,vk);
        };
        var fonts=new ComboBox{Margin=new Thickness(0,0,0,12)};foreach(var font in new[]{"Inter","Segoe UI","Arial"})fonts.Items.Add(font);fonts.SelectedItem=settings.Typeface;panel.Children.Add(fonts);
        var smooth=new CheckBox{Content="Desplazamiento suavizado",IsChecked=settings.SmoothScrolling,Foreground=System.Windows.Media.Brushes.White,Margin=new Thickness(0,0,0,16)};panel.Children.Add(smooth);
        ComboBox Choice(string label,string[] options,string selected)
        {
            panel.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,6,0,4)});
            var choice=new ComboBox{Margin=new Thickness(0,0,0,6)};foreach(var option in options)choice.Items.Add(option);choice.SelectedItem=selected;if(choice.SelectedIndex<0)choice.SelectedIndex=0;panel.Children.Add(choice);return choice;
        }
        var backdrop=new CheckBox{Content="Cristal experimental (Windows 11)",IsChecked=settings.UseBackdrop,Foreground=System.Windows.Media.Brushes.White,Margin=new Thickness(0,0,0,10)};panel.Children.Add(backdrop);
        panel.Children.Add(new TextBlock{Text="Oscurecimiento sobre el cristal (menor = más visible)",Margin=new Thickness(0,0,0,4)});
        var tint=new Slider{Minimum=30,Maximum=85,Value=Math.Clamp(settings.BackdropTint,30,85),TickFrequency=1,IsSnapToTickEnabled=true,Margin=new Thickness(0,0,0,10)};panel.Children.Add(tint);
        panel.Children.Add(new TextBlock{Text="Requiere Windows 11 22H2 o posterior y Efectos de transparencia activados en Windows. El sistema puede reducir el efecto según su estado.",TextWrapping=TextWrapping.Wrap,FontSize=11,Foreground=System.Windows.Media.Brushes.LightGray,Margin=new Thickness(0,0,0,12)});
        var compact=new CheckBox{Content="Abrir como barra compacta y desplegar al escribir",IsChecked=settings.CompactLauncher,Foreground=System.Windows.Media.Brushes.White,Margin=new Thickness(0,0,0,10)};panel.Children.Add(compact);
        var automatic=new CheckBox{Content="Favoritos automáticos según lo que abro desde Scout",IsChecked=settings.AutomaticFavorites,Foreground=System.Windows.Media.Brushes.White,Margin=new Thickness(0,0,0,10)};panel.Children.Add(automatic);
        var device=Choice("Dispositivo semántico (GPU requiere preparar CUDA NVIDIA)",new[]{"Auto","CPU","CUDA"},settings.SemanticDevice);
        var winKey=new CheckBox{Content="Usar Windows sola para abrir Scout (experimental)",IsChecked=settings.UseWindowsKey,Foreground=System.Windows.Media.Brushes.White,Margin=new Thickness(0,0,0,10)};panel.Children.Add(winKey);
        var startup=new CheckBox{Content="Iniciar Scout al entrar en Windows",IsChecked=settings.StartWithWindows,Foreground=System.Windows.Media.Brushes.White,Margin=new Thickness(0,0,0,10)};panel.Children.Add(startup);
        var monitor=Choice("Monitor de apertura",new[]{"Cursor","Principal","Anterior"},settings.MonitorMode);
        var scope=Choice("Archivos para semántica (Documentos omite código/datos)",new[]{"Todo","Documentos"},settings.SemanticScope);
        var power=Choice("Procesamiento semántico (al volver a cargar el modelo)",new[]{"Economico","Equilibrado"},settings.SemanticMode);
        var pack=Choice("Iconos de controles",new[]{"Lucide","Tabler"},settings.IconPack);
        var shape=Choice("Símbolo de Scout",new[]{"Duo","Orbita","Nodo","Radar","Destello"},settings.BrandShape);
        var color=Choice("Color",new[]{"ShellCyan","ShellViolet","Cyan","Violet","Amber","Coral"},settings.BrandColor);
        var preview=new System.Windows.Controls.Image{Width=52,Height=52,Margin=new Thickness(0,4,0,8),HorizontalAlignment=HorizontalAlignment.Left};panel.Children.Add(preview);
        void Preview(){preview.Source=new System.Windows.Media.Imaging.BitmapImage(new Uri($"pack://application:,,,/Assets/Brand/{shape.SelectedItem}-{color.SelectedItem}.png"));}
        shape.SelectionChanged+=(_,_)=>Preview();color.SelectionChanged+=(_,_)=>Preview();Preview();
        var semantic=new CheckBox{Content="Activar búsqueda semántica local (módulo opcional)",IsChecked=settings.SemanticEnabled,Foreground=System.Windows.Media.Brushes.White,Margin=new Thickness(0,8,0,8)};panel.Children.Add(semantic);
        panel.Children.Add(new TextBlock{Text="Instala INSTALAR_SEMANTICA.cmd y después elige ‘Indexar por significado’. La primera vez descarga el modelo; los archivos se procesan en tu PC.",TextWrapping=TextWrapping.Wrap,Foreground=System.Windows.Media.Brushes.LightGray,Margin=new Thickness(0,0,0,12)});
        var button=new Button{Content="Guardar"};button.Click+=(_,_)=>{Scope=scope.SelectedItem as string??"Todo";Device=device.SelectedItem as string??"Auto";AutoFavorites=automatic.IsChecked==true;Compact=compact.IsChecked==true;Tint=(int)tint.Value;UseWindowsKey=winKey.IsChecked==true;Startup=startup.IsChecked==true;MonitorMode=monitor.SelectedItem as string??"Cursor";SemanticMode=power.SelectedItem as string??"Economico";Backdrop=backdrop.IsChecked==true;IconPack=pack.SelectedItem as string??"Lucide";BrandShape=shape.SelectedItem as string??"Radar";BrandColor=color.SelectedItem as string??"Cyan";Semantic=semantic.IsChecked==true;Typeface=fonts.SelectedItem as string??"Inter";Smooth=smooth.IsChecked==true;DialogResult=true;};panel.Children.Add(button);
    }
}
