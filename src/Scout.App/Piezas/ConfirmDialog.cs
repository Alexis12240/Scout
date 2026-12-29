using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Scout.Core;
namespace Scout;

/// <summary>What a dialog says: the question, what happens next and the name of the action.</summary>
/// <param name="Question">The title.</param>
/// <param name="After">One sentence under it. Longer explanations are cut into lines, the dialog never gets wider.</param>
/// <param name="Action">What the button does, by its name. «Confirmar» says nothing.</param>
/// <param name="Destroys">It deletes something: the button goes in red with its icon and Enter does not press it.</param>
/// <param name="Commands">Text to be read letter by letter, such as the commands Windows is going to run.</param>
/// <param name="Refuse">What the other button says when «Cancelar» does not answer the question. Empty, there is nothing to answer and
/// no other button.</param>
internal sealed record Question(string Title,string After,string Action,bool Destroys=false,string? Commands=null,string? Refuse=null);

internal static class ConfirmDialog
{
    const double Edge=20;
    static readonly HashSet<Window> activeOwners=[];
    internal static bool Ask(Window owner,Question question,Func<FrameworkElement>? field=null)
    {
        if(!activeOwners.Add(owner))return false;
        var origin=QuestionBirth.Origin();
        // What can be taken back does not stop everything else: only what cannot is said with the rest in the dark.
        var shades=question.Destroys?Shade.Over(owner):[];
        if(Glass.Motion.Level!=Glass.MotionLevel.None)foreach(var shade in shades)shade.BeginAnimation(UIElement.OpacityProperty,Glass.Motion.Fade(1,0));
        try
        {
            var dialog=Create(owner,question,field?.Invoke());
            if(origin is not null)QuestionBirth.From(origin,dialog,owner);
            return dialog.ShowDialog()==true;
        }
        finally{foreach(var shade in shades)shade.Remove();activeOwners.Remove(owner);}
    }
    // Separate construction allows layout and native-composition verification
    // without presenting a modal dialog or executing the requested action.
    /// <param name="field">Where the user writes the answer, under the question.</param>
    internal static MaterialWindow Create(Window owner,Question question,FrameworkElement? field=null)
    {
        var dialog=new MaterialWindow{OverGlass=true,Owner=owner,Title=question.Title,Width=420,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,Style=(Style)Application.Current.FindResource("ScoutWindow")};
        Glass.TextScale.Fit(dialog,dialog.Surface);dialog.Width+=2*MaterialWindow.Halo;
        dialog.UseTheme(Control.ForegroundProperty,"Ink");
        dialog.Surface.SetResourceReference(TextElement.ForegroundProperty,"Ink");
        var panel=new StackPanel{Margin=new Thickness(Edge),Background=Brushes.Transparent};dialog.Surface.Child=panel;
        // Without a title bar, the text is what you take the dialog by.
        panel.MouseLeftButtonDown+=(_,e)=>{if(e.ButtonState==MouseButtonState.Pressed){dialog.DragMove();e.Handled=true;}};
        var title=new TextBlock{Text=question.Title,TextWrapping=TextWrapping.Wrap,FontSize=17,FontWeight=FontWeights.SemiBold}.UseTheme(TextBlock.ForegroundProperty,"Ink");
        AutomationProperties.SetHeadingLevel(title,AutomationHeadingLevel.Level1);panel.Children.Add(title);
        if(question.After.Length>0)panel.Children.Add(new TextBlock{Text=question.After,TextWrapping=TextWrapping.Wrap,FontSize=14.5,LineHeight=20,Margin=new Thickness(0,8,0,0)}.UseTheme(TextBlock.ForegroundProperty,"Muted"));
        if(question.Commands is {Length:>0} commands)panel.Children.Add(new Border{CornerRadius=new CornerRadius(8),Padding=new Thickness(12,8,12,8),Margin=new Thickness(0,12,0,0),Child=new TextBlock{Text=commands,TextWrapping=TextWrapping.Wrap,FontSize=12,FontFamily=new FontFamily("Cascadia Mono, Consolas")}.UseTheme(TextBlock.ForegroundProperty,"Ink")}.UseTheme(Border.BackgroundProperty,"GlassControlFill"));
        if(field is not null)panel.Children.Add(field);
        var row=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,28,0,0)};panel.Children.Add(row);
        var cancel=new Button{Content=question.Refuse??UiText.Get(UiStrings.Cancel),IsCancel=true,MinWidth=90,Margin=new Thickness(0,0,8,0)};cancel.SetResourceReference(FrameworkElement.StyleProperty,"LargeButton");
        var accept=new Button{Content=question.Destroys?ButtonContent.WithTrash(question.Action):question.Action,MinWidth=90,Margin=new Thickness(0)};accept.SetResourceReference(FrameworkElement.StyleProperty,question.Destroys?"LargeDestroyButton":"LargePrimaryButton");
        AutomationProperties.SetName(accept,question.Action);
        // Space still presses it for whoever gets there with Tab.
        if(question.Destroys)accept.PreviewKeyDown+=(_,e)=>{if(e.Key is Key.Enter)e.Handled=true;};
        row.Children.Add(cancel);row.Children.Add(accept);accept.Click+=(_,_)=>dialog.DialogResult=true;
        bool only=question.Refuse is "";
        if(only)cancel.Visibility=Visibility.Collapsed;
        if(only||field is not null)accept.IsDefault=true;
        dialog.Loaded+=(_,_)=>(field??(only?accept:cancel)).Focus();return dialog;
    }

    /// <summary>Darkens what the dialog leaves waiting. In the main window only its pieces of glass, so no box shows between them.</summary>
    internal sealed class Shade:Adorner
    {
        static readonly Brush Smoke=Frozen();
        readonly AdornerLayer layer;
        Shade(UIElement piece,AdornerLayer layer):base(piece){this.layer=layer;IsHitTestVisible=false;}
        static Brush Frozen(){var brush=new SolidColorBrush(Color.FromArgb(115,0,0,0));brush.Freeze();return brush;}
        internal static IReadOnlyList<Shade> Over(Window owner)
        {
            UIElement?[] pieces=owner.FindName("ResultsSurface") is UIElement results?[owner.FindName("Surface") as UIElement,results]:[owner.Content as UIElement];
            var shades=new List<Shade>();
            foreach(var piece in pieces.OfType<UIElement>().Where(piece=>piece.IsVisible))
                if(AdornerLayer.GetAdornerLayer(piece) is {} layer){var shade=new Shade(piece,layer);layer.Add(shade);shades.Add(shade);}
            return shades;
        }
        internal void Remove()=>layer.Remove(this);
        protected override void OnRender(DrawingContext drawing)
        {
            double radius=AdornedElement is Border border?border.CornerRadius.TopLeft:0;
            drawing.DrawRoundedRectangle(Smoke,null,new Rect(AdornedElement.RenderSize),radius,radius);
        }
    }
}
