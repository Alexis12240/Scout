using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Scout.Core;
namespace Scout;
internal sealed class PreferencesWindow : InternalPageWindow
{
    internal Action? CaptureStarted,CaptureEnded;
    internal uint Modifiers,VirtualKey;
    internal string Typeface="Inter",Device="Auto",Scope="Todo",SemanticMode="Economico",MonitorMode="Cursor",IconPack="Lucide",BrandShape="Scout",BrandColor="ShellCyan";
    internal bool Smooth,Semantic,Backdrop,UseWindowsKey,Startup,Compact,AutoFavorites;
    internal int Tint;
    internal PreferencesWindow(ScoutSettings settings,string initialSection="General")
    {
        Style=(Style)Application.Current.FindResource("ScoutWindow");Title="Scout · Ajustes";Width=720;Height=640;MinWidth=600;MinHeight=420;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Modifiers=settings.HotkeyModifiers;VirtualKey=settings.HotkeyKey;
        var root=new DockPanel{Margin=new Thickness(12)};Content=root;
        var footer=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,14,0,0)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var tabs=new TabControl{Background=Brushes.Transparent,BorderThickness=new Thickness(0),Foreground=Brushes.White};root.Children.Add(tabs);
        StackPanel Page(string title)
        {
            var page=new StackPanel{Margin=new Thickness(4,18,10,6)};
            tabs.Items.Add(new TabItem{Header=title,Content=new ScrollViewer{Content=page,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}});return page;
        }
        void Note(StackPanel page,string text)=>page.Children.Add(new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Foreground=new SolidColorBrush(Color.FromRgb(165,174,190)),Margin=new Thickness(0,0,0,14),FontSize=12});
        ComboBox Choice(StackPanel page,string label,string[] options,string selected)
        {
            page.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,0,0,6)});
            var choice=new ComboBox{Margin=new Thickness(0,0,0,16)};foreach(var option in options)choice.Items.Add(option);choice.SelectedItem=selected;if(choice.SelectedIndex<0)choice.SelectedIndex=0;page.Children.Add(choice);return choice;
        }
        CheckBox Check(StackPanel page,string label,bool value){var check=new CheckBox{Content=label,IsChecked=value};page.Children.Add(check);return check;}
        var general=Page("General");Note(general,"El atajo y las preferencias se conservan al actualizar. Los favoritos fijados se gestionan desde el menú de Scout.");
        general.Children.Add(new TextBlock{Text="Atajo global",Margin=new Thickness(0,0,0,6)});
        var capture=new TextBox{Text=Hotkeys.Describe(Modifiers,VirtualKey),IsReadOnly=true,Margin=new Thickness(0,0,0,8)};general.Children.Add(capture);
        var warning=new TextBlock{Text="Haz clic y pulsa modificadores + una tecla.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,16)};general.Children.Add(warning);
        capture.GotKeyboardFocus+=(_,_)=>CaptureStarted?.Invoke();capture.LostKeyboardFocus+=(_,_)=>CaptureEnded?.Invoke();
        capture.PreviewKeyDown+=(_,e)=>{
            e.Handled=true;var key=e.Key==Key.System?e.SystemKey:e.Key;
            if(key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)return;
            uint native=0;if((Keyboard.Modifiers&ModifierKeys.Alt)!=0)native|=1;if((Keyboard.Modifiers&ModifierKeys.Control)!=0)native|=2;if((Keyboard.Modifiers&ModifierKeys.Shift)!=0)native|=4;if((Keyboard.Modifiers&ModifierKeys.Windows)!=0)native|=8;
            uint vk=(uint)KeyInterop.VirtualKeyFromKey(key);if(!Hotkeys.Valid(native,vk)){warning.Text="Elige modificadores + letra, número, Espacio o F1–F11.";return;}
            Modifiers=native;VirtualKey=vk;capture.Text=Hotkeys.Describe(native,vk);
        };
        var winKey=Check(general,"Usar Windows sola para abrir Scout (experimental)",settings.UseWindowsKey);
        var startup=Check(general,"Iniciar Scout al entrar en Windows",settings.StartWithWindows);
        var compact=Check(general,"Abrir como barra compacta",settings.CompactLauncher);
        var automatic=Check(general,"Aprender favoritos automáticos de mis aperturas en Scout",settings.AutomaticFavorites);
        var monitor=Choice(general,"Monitor de apertura",new[]{"Cursor","Principal","Anterior"},settings.MonitorMode);
        var appearance=Page("Apariencia");
        var fonts=Choice(appearance,"Tipografía",new[]{"Inter","Segoe UI","Arial"},settings.Typeface);
        var smooth=Check(appearance,"Desplazamiento suavizado",settings.SmoothScrolling);
        var backdrop=Check(appearance,"Cristal en Windows 11",settings.UseBackdrop);
        Note(appearance,"El texto permanece opaco. El cristal necesita Windows 11 22H2 o posterior y Efectos de transparencia activados.");
        var tintLabel=new TextBlock{Margin=new Thickness(0,0,0,6)};appearance.Children.Add(tintLabel);
        var tint=new Slider{Minimum=30,Maximum=85,Value=Math.Clamp(settings.BackdropTint,30,85),TickFrequency=1,IsSnapToTickEnabled=true,Margin=new Thickness(0,0,0,16)};appearance.Children.Add(tint);
        void Label()=>tintLabel.Text=$"Oscurecimiento del cristal · {tint.Value:F0}%";tint.ValueChanged+=(_,_)=>Label();Label();
        var pack=Choice(appearance,"Iconos de controles",new[]{"Lucide","Tabler"},settings.IconPack);
        var semanticPage=Page("Semántica");
        var semantic=Check(semanticPage,"Activar búsqueda semántica local",settings.SemanticEnabled);
        Note(semanticPage,"Los archivos se procesan en tu PC. El asistente prepara CPU o NVIDIA CUDA como componentes opcionales. El dispositivo se aplica al volver a cargar el worker.");
        var device=Choice(semanticPage,"Dispositivo",new[]{"Auto","CPU","CUDA"},settings.SemanticDevice);
        var scope=Choice(semanticPage,"Archivos del siguiente plan",new[]{"Todo","Documentos"},settings.SemanticScope);
        Note(semanticPage,"Documentos omite código y datos del nuevo plan. Detén la tarea antes de cambiar el alcance; los fragmentos válidos ya guardados se reutilizan.");
        var power=Choice(semanticPage,"Procesamiento",new[]{"Economico","Equilibrado","Máximo rendimiento"},settings.SemanticMode);
        Note(semanticPage,"Máximo rendimiento compara lotes 4 y 8 en el primer grupo de ocho fragmentos de una sesión CUDA y conserva el más rápido. Puede tardar más durante esa prueba inicial. Reduce el lote ante falta de VRAM; no cambia el modelo ni la precisión. El cambio de modo se aplica al volver a cargar el motor.");
        Note(semanticPage,"NVIDIA adapta el lote de textos a la memoria disponible y reduce el lote si falta VRAM. El modelo se libera al terminar la indexación y tras inactividad en consultas. No se cambian modelo ni precisión del índice.");
        var identity=Page("Identidad");Note(identity,"Destello con ojos · dibujo vectorial transparente en el buscador e iconos Windows de varios tamaños.");
        var shape=Choice(identity,"Símbolo",new[]{"Scout","Duo","Orbita","Nodo","Radar","Destello"},settings.BrandShape);
        var color=Choice(identity,"Color",new[]{"ShellCyan","ShellViolet","Cyan","Violet","Amber","Coral"},settings.BrandColor);
        var preview=new Image{Width=96,Height=96,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,0,0,16)};identity.Children.Add(preview);
        void Preview(){preview.Source=shape.SelectedItem as string=="Scout"?BrandArt.Vector(color.SelectedItem as string??"ShellCyan"):new System.Windows.Media.Imaging.BitmapImage(new Uri($"pack://application:,,,/Assets/Brand/{shape.SelectedItem}-{color.SelectedItem}.png"));}
        shape.SelectionChanged+=(_,_)=>Preview();color.SelectionChanged+=(_,_)=>Preview();Preview();
        Note(identity,"El cambio se aplica a ventanas y bandeja, y actualiza los accesos de Scout. El acceso anclado también se revisa si apunta a esta instalación.");
        var cancel=new Button{Content="Cancelar",MinWidth=96};cancel.Click+=(_,_)=>Complete(false);footer.Children.Add(cancel);
        var save=new Button{Content="Guardar cambios",MinWidth=142,Background=new SolidColorBrush(Color.FromRgb(43,87,140)),IsDefault=true};footer.Children.Add(save);
        foreach(TabItem tab in tabs.Items)if((string?)tab.Header==initialSection)tabs.SelectedItem=tab;
        save.Click+=(_,_)=>{Scope=scope.SelectedItem as string??"Todo";Device=device.SelectedItem as string??"Auto";AutoFavorites=automatic.IsChecked==true;Compact=compact.IsChecked==true;Tint=(int)tint.Value;UseWindowsKey=winKey.IsChecked==true;Startup=startup.IsChecked==true;MonitorMode=monitor.SelectedItem as string??"Cursor";SemanticMode=power.SelectedItem as string??"Economico";Backdrop=backdrop.IsChecked==true;IconPack=pack.SelectedItem as string??"Lucide";BrandShape=shape.SelectedItem as string??"Scout";BrandColor=color.SelectedItem as string??"ShellCyan";Semantic=semantic.IsChecked==true;Typeface=fonts.SelectedItem as string??"Inter";Smooth=smooth.IsChecked==true;Complete(true);};
    }
}
