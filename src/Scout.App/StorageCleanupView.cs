using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Scout.Core;

namespace Scout;
internal sealed class StorageCleanupView:UserControl
{
    internal sealed class Row(StorageCleanupCandidate file,Action changed):INotifyPropertyChanged
    {
        public StorageCleanupCandidate File{get;}=file;
        public string Title=>Path.GetFileName(File.Path)+" · "+StorageUsage.FormatBytes(File.Bytes);
        public string Detail=>File.Path+"\n"+new DateTime(File.Stamp,DateTimeKind.Utc).ToLocalTime().ToString("g");
        bool selected;public bool Selected{get=>selected;set{selected=value;PropertyChanged?.Invoke(this,new(nameof(Selected)));changed();}}
        public event PropertyChangedEventHandler? PropertyChanged;
    }
    readonly StorageCleanupPolicy policy;readonly Func<CancellationToken,StorageCleanupReview> read;
    readonly Func<int,long,bool> confirm;readonly Func<StorageCleanupCandidate,StorageCleanupPolicy,bool>? recycle;readonly Action? changed;
    readonly List<Row> rows=[];readonly CancellationTokenSource lifetime=new();
    readonly ListBox list=new(){MaxHeight=340,BorderThickness=new Thickness(0),Background=Brushes.Transparent,HorizontalContentAlignment=HorizontalAlignment.Stretch};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,12)};
    readonly Button send=new(){Margin=new Thickness(0,0,8,0)},back=new();
    bool working,loaded;
    internal event Action? Back;
    internal StorageCleanupView(StorageCleanupPolicy policy,Func<CancellationToken,StorageCleanupReview> read,Action? changed=null,Func<int,long,bool>? confirm=null,Func<StorageCleanupCandidate,StorageCleanupPolicy,bool>? recycle=null)
    {
        SetResourceReference(ForegroundProperty,"Ink");SetResourceReference(FontFamilyProperty,"UiFont");
        this.policy=policy;this.read=read;this.changed=changed;this.recycle=recycle;
        // Scout's own confirmation, like every other one; it opens with Cancel focused, as the system box defaulted to No.
        this.confirm=confirm??((count,bytes)=>ConfirmDialog.Ask(Window.GetWindow(this),new Question(count==1?UiText.Get(UiStrings.AskRecycleOne):UiText.Get(UiStrings.AskRecycle,count),UiText.Get(UiStrings.AskRecycleAfter,StorageUsage.FormatBytes(bytes)),UiText.Get(UiStrings.AskRecycleAction),Destroys:true)));
        var panel=new StackPanel{Margin=new Thickness(20)};
        panel.Children.Add(new TextBlock{Text=UiText.Get(UiStrings.CleanupTitle),FontSize=20,FontWeight=FontWeights.SemiBold});
        panel.Children.Add(new TextBlock{Text=UiText.Get(UiStrings.CleanupExplanation),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,0)});panel.Children.Add(status);panel.Children.Add(list);
        var buttons=new WrapPanel{Margin=new Thickness(0,16,0,0)};buttons.Children.Add(send);buttons.Children.Add(back);panel.Children.Add(buttons);
        var bin=new Button{Content=UiText.Get(UiStrings.CleanupOpenBin),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,12,0,0)};
        bin.Click+=(_,_)=>{try{StorageRecycle.OpenBin();}catch(Exception){status.Text=UiText.Get(UiStrings.CleanupOpenFailed);}};
        panel.Children.Add(bin);Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var check=new FrameworkElementFactory(typeof(CheckBox));check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,new Binding(nameof(Row.Selected)){Mode=BindingMode.TwoWay});check.SetValue(FrameworkElement.MarginProperty,new Thickness(0,6,0,6));
        var entry=new FrameworkElementFactory(typeof(StackPanel));
        foreach(string property in new[]{nameof(Row.Title),nameof(Row.Detail)}){var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding(property));text.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);if(property==nameof(Row.Detail)){text.SetValue(TextBlock.FontSizeProperty,11d);text.SetResourceReference(TextBlock.ForegroundProperty,"Muted");}entry.AppendChild(text);}
        check.AppendChild(entry);list.ItemTemplate=new DataTemplate{VisualTree=check};list.ItemsSource=rows;
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);VirtualizingPanel.SetIsVirtualizing(list,true);VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
        send.Click+=async(_,_)=>await Commit();back.SetResourceReference(StyleProperty,"QuietButton");back.Content=UiText.Get(UiStrings.CleanupBack);back.Click+=(_,_)=>Back?.Invoke();UpdateSelection();
        Loaded+=async(_,_)=>{if(!loaded){loaded=true;await LoadReview();}};Unloaded+=(_,_)=>lifetime.Cancel();
    }
    internal async Task LoadReview()
    {
        status.Text=UiText.Get(UiStrings.CleanupReading);
        try
        {
            var review=await Task.Run(()=>read(lifetime.Token),lifetime.Token);if(lifetime.IsCancellationRequested)return;
            rows.Clear();rows.AddRange(review.Files.Select(file=>new Row(file,UpdateSelection)));list.Items.Refresh();
            status.Text=UiText.Get(UiStrings.CleanupReview,rows.Count,review.Skipped)+(review.Limited?" "+UiText.Get(UiStrings.CleanupLimited):"");UpdateSelection();
        }
        catch(OperationCanceledException){}
        catch(Exception){status.Text=UiText.Get(UiStrings.CleanupReadFailed);}
    }
    void UpdateSelection()
    {
        int count=rows.Count(row=>row.Selected);send.Content=ButtonContent.WithTrash(count==1?UiText.Get(UiStrings.CleanupSendOne):UiText.Get(UiStrings.CleanupSendMany,count));send.IsEnabled=!working&&count is >0 and <=100;
    }
    internal async Task Commit()
    {
        if(working||lifetime.IsCancellationRequested)return;var selected=rows.Where(row=>row.Selected).Select(row=>row.File).ToArray();
        if(selected.Length is 0 or >100||!confirm(selected.Length,selected.Sum(file=>file.Bytes)))return;
        working=true;list.IsEnabled=back.IsEnabled=false;UpdateSelection();status.Text=UiText.Get(UiStrings.CleanupWorking);
        var owner=Window.GetWindow(this);IntPtr handle=owner is null?IntPtr.Zero:new System.Windows.Interop.WindowInteropHelper(owner).Handle;
        var move=recycle??((StorageCleanupCandidate file,StorageCleanupPolicy rules)=>StorageRecycle.Move(file,rules,handle));
        var moved=new List<string>();
        try
        {
            await RunSta(()=>
            {
                foreach(var candidate in selected)
                {
                    if(lifetime.IsCancellationRequested)break;
                    if(policy.Unchanged(candidate)&&move(candidate,policy))moved.Add(candidate.Path);
                }
            });
            if(moved.Count>0)changed?.Invoke();
            rows.RemoveAll(row=>moved.Contains(row.File.Path));foreach(var row in rows)row.Selected=false;list.Items.Refresh();
            status.Text=UiText.Get(UiStrings.CleanupResult,moved.Count,selected.Length-moved.Count);
        }
        catch(Exception){status.Text=UiText.Get(UiStrings.CleanupFailed);if(moved.Count>0)changed?.Invoke();}
        finally{working=false;list.IsEnabled=back.IsEnabled=true;UpdateSelection();}
    }
    static Task RunSta(Action action)
    {
        var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{try{action();completion.SetResult();}catch(Exception error){completion.SetException(error);}}){IsBackground=true,Name="Scout storage review"};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();return completion.Task;
    }
}
