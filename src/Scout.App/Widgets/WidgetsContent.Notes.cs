using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
namespace Scout;

/// <summary>The reminders that are still to come and what was written down. Without any of them there is no card.</summary>
public partial class WidgetsContent
{
    internal event Action<Reminder>? ReminderRemoved;
    /// <summary>To change it.</summary>
    internal event Action<Reminder>? ReminderChosen;
    internal event Action<string>? NoteRemoved;

    internal void ShowNotes(IReadOnlyList<Reminder> reminders,IReadOnlyList<string> notes,DateTime now)
    {
        NotesSection.Visibility=reminders.Count+notes.Count>0?Visibility.Visible:Visibility.Collapsed;
        NotesRows.Children.Clear();
        var culture=CultureInfo.GetCultureInfo(UiText.Language);
        foreach(var one in reminders)
        {
            string name=ReminderWords.Name(one,English),when=ReminderWords.When(one,now,culture);
            Add(name,when,"BellGlyph",null,(English?"Remove the reminder: ":"Quitar el recordatorio: ")+name,()=>ReminderRemoved?.Invoke(one),one.Does is null?()=>ReminderChosen?.Invoke(one):null);
        }
        foreach(string note in notes)
            Add(note,null,"CopyGlyph",()=>CopyAgain?.Invoke(note),(English?"Remove the note: ":"Quitar la nota: ")+note,()=>NoteRemoved?.Invoke(note));

        void Add(string text,string? detail,string picture,Func<Task<bool>?>? copy,string removes,Action gone,Action? change=null)
        {
            var glyph=new System.Windows.Shapes.Path{Data=(Geometry)Resources[picture],Width=16,Height=16,Stretch=Stretch.Uniform,Margin=new Thickness(12,0,0,0)};
            glyph.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Muted");
            DockPanel.SetDock(glyph,Dock.Right);
            var words=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Children={new TextBlock{Text=text,FontSize=14.5,TextWrapping=TextWrapping.Wrap,TextTrimming=TextTrimming.CharacterEllipsis,MaxHeight=60}}};
            if(detail is not null)words.Children.Add(new TextBlock{Text=detail,Style=(Style)Resources["CardText"],FontSize=12,Margin=new Thickness(0)});
            var button=new Button{Style=(Style)Resources["CopiedButton"],MinHeight=44,Content=new DockPanel{Children={glyph,words}},Margin=new Thickness(0)};
            if(change is not null){AutomationProperties.SetName(button,(English?"Change: ":"Cambiar: ")+text+". "+detail);button.Click+=(_,_)=>change();}
            else if(copy is null){AutomationProperties.SetName(button,text+". "+detail);button.Cursor=System.Windows.Input.Cursors.Arrow;}
            else
            {
                AutomationProperties.SetName(button,(English?"Copy the note: ":"Copiar la nota: ")+text);
                button.Click+=async(_,_)=>
                {
                    if(copy() is not {} copying||!await copying)return;
                    Glass.IconSwap.Turn(glyph,()=>glyph.Data=(Geometry)Resources["CheckGlyph"]);Glass.CheckTrace.Draw(glyph);
                    var back=new System.Windows.Threading.DispatcherTimer{Interval=CopiedFor};
                    back.Tick+=(_,_)=>{back.Stop();Glass.IconSwap.Turn(glyph,()=>glyph.Data=(Geometry)Resources["CopyGlyph"]);};
                    back.Start();
                };
            }
            NotesRows.Children.Add(Removable(button,glyph,removes,gone,first:NotesRows.Children.Count==0));
        }
    }
}
