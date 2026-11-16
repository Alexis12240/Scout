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
    internal bool Smooth;
    internal PreferencesWindow(ScoutSettings settings)
    {
        Style=(Style)Application.Current.FindResource("ScoutWindow");Title="Scout · Apariencia y atajo";Width=500;Height=360;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Modifiers=settings.HotkeyModifiers;VirtualKey=settings.HotkeyKey;
        var panel=new StackPanel{Margin=new Thickness(20)};Content=panel;
        panel.Children.Add(new TextBlock{Text="Atajo global",FontSize=16,Margin=new Thickness(0,0,0,8)});
        var capture=new TextBox{Text=Hotkeys.Describe(Modifiers,VirtualKey),IsReadOnly=true};panel.Children.Add(capture);
        var warning=new TextBlock{Text="Haz clic y pulsa una combinación. Windows sola abre Inicio; usa modificadores y una tecla. Los atajos reservados pueden estar ocupados.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,16),Foreground=System.Windows.Media.Brushes.LightGray};panel.Children.Add(warning);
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
        var button=new Button{Content="Guardar"};button.Click+=(_,_)=>{Typeface=fonts.SelectedItem as string??"Inter";Smooth=smooth.IsChecked==true;DialogResult=true;};panel.Children.Add(button);
    }
}
