using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Scout.Core;
namespace Scout;

internal sealed class StorageView : UserControl
{
    readonly StackPanel rows=new(){Margin=new Thickness(0,16,0,0)},legend=new(){Margin=new Thickness(0,8,0,16)};
    readonly TextBlock summary=new(){FontSize=22,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
    readonly TextBlock note=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,16),FontSize=12};
    readonly TextBlock diskSummary=new(){Margin=new Thickness(0,8,0,10),TextWrapping=TextWrapping.Wrap};
    readonly ComboBox volumes=new(){MinWidth=150,HorizontalAlignment=HorizontalAlignment.Left};
    readonly Grid segments=new(){Height=16};
    readonly Button refresh=new(){HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,0,0,18)};
    readonly Func<CancellationToken,StorageSnapshot> measure;
    StorageSnapshot? snapshot;
    CancellationTokenSource? scan;

    internal StorageView(Func<CancellationToken,StorageSnapshot>? measure=null)
    {
        this.measure=measure??Measure;
        var panel=new StackPanel{Margin=new Thickness(20)};
        panel.Children.Add(summary);panel.Children.Add(note);panel.Children.Add(refresh);
        panel.Children.Add(volumes);panel.Children.Add(diskSummary);panel.Children.Add(segments);panel.Children.Add(legend);panel.Children.Add(rows);
        Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        refresh.Click+=async(_,_)=>await Refresh();
        volumes.SelectionChanged+=(_,_)=>RenderVolume();
        Loaded+=async(_,_)=>{UiText.Changed-=LanguageChanged;UiText.Changed+=LanguageChanged;if(snapshot is not null)Render();else if(scan is null)await Refresh();};
        Unloaded+=(_,_)=>{UiText.Changed-=LanguageChanged;scan?.Cancel();};
        IsVisibleChanged+=async(_,_)=>{if(!IsVisible)scan?.Cancel();else if(snapshot is not null)Render();else if(IsLoaded&&scan is null)await Refresh();};
        UiText.BindLabel(refresh,ContentControl.ContentProperty,"Actualizar medición");
        AutomationProperties.SetName(volumes,UiText.Get("Storage.Drive"));
    }

    void LanguageChanged()
    {
        if(snapshot is not null)Render();
        else{refresh.Content=UiText.Get("Storage.Refresh");summary.Text=UiText.Get("Storage.Measuring");note.Text=UiText.Get("Storage.ReadOnly");}
    }

    static StorageSnapshot Measure(CancellationToken token)
    {
        // Reading settings here is deliberately not ScoutSettings.Load: that API
        // can repair a malformed profile. Storage inspection never writes it.
        var files=new List<string>();
        string settings=Path.Combine(ScoutSettings.DataDirectory,"settings.json");
        try
        {
            if(File.Exists(settings)&&new FileInfo(settings).Length<=4*1024*1024)
            {
                using var document=JsonDocument.Parse(File.ReadAllText(settings));
                foreach(string key in new[]{"SemanticNativeModelPath","SemanticNativeRuntimePath"})
                    if(document.RootElement.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.String&&value.GetString() is {} path&&Path.IsPathFullyQualified(path))files.Add(path);
                string? model=files.FirstOrDefault(p=>p.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase));
                if(model is not null)files.Add(Path.Combine(Path.GetDirectoryName(model)!,"mmproj-embeddinggemma-2-Q8_0.gguf"));
            }
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException){}
        return StorageUsage.Measure(AppContext.BaseDirectory,ScoutSettings.DataDirectory,StorageUsage.ModelCacheDirectory(),token,
            externalFiles:files,nativeService:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Scout NTFS"));
    }

    async Task Refresh()
    {
        scan?.Cancel();var current=scan=new CancellationTokenSource();
        refresh.IsEnabled=false;summary.Text=UiText.Get("Storage.Measuring");note.Text=UiText.Get("Storage.ReadOnly");
        try
        {
            var result=await Task.Run(()=>measure(current.Token),current.Token);
            if(current.IsCancellationRequested||!ReferenceEquals(scan,current))return;
            snapshot=result;Render();
        }
        catch(OperationCanceledException){}
        catch(Exception){if(ReferenceEquals(scan,current)){summary.Text=UiText.Get("Storage.Error");note.Text=UiText.Get("Storage.Unknown");}}
        finally
        {
            bool resume=ReferenceEquals(scan,current)&&current.IsCancellationRequested&&IsLoaded&&IsVisible&&snapshot is null;
            if(ReferenceEquals(scan,current)){refresh.IsEnabled=true;scan=null;}
            current.Dispose();if(resume)_=Refresh();
        }
    }

    void Render()
    {
        if(snapshot is not {} result)return;
        summary.Text=UiText.Get("Storage.Total",StorageUsage.FormatBytes(result.ExclusiveBytes));
        note.Text=UiText.Get("Storage.Shared",StorageUsage.FormatBytes(result.SharedBytes))+" "+
            UiText.Get("Storage.Note")+(result.Incomplete?" "+UiText.Get("Storage.Partial"):"");
        refresh.Content=UiText.Get("Storage.Refresh");AutomationProperties.SetName(volumes,UiText.Get("Storage.Drive"));
        string? selected=volumes.SelectedItem as string;
        volumes.ItemsSource=result.Volumes.Select(v=>v.Root).ToArray();
        volumes.SelectedItem=selected is not null&&result.Volumes.Any(v=>v.Root==selected)?selected:result.Volumes.FirstOrDefault()?.Root;
        volumes.Visibility=result.Volumes.Count>1?Visibility.Visible:Visibility.Collapsed;RenderVolume();
        rows.Children.Clear();
        rows.Children.Add(Label(UiText.Get("Storage.Breakdown"),16,true));
        foreach(var bucket in result.Buckets)
        {
            var block=new StackPanel{Margin=new Thickness(0,14,0,4)};
            string amount=result.LimitReached&&bucket.Bytes==0?UiText.Get("Storage.Unknown"):StorageUsage.FormatBytes(bucket.Bytes);
            block.Children.Add(Label(UiText.Get("Storage.Bucket."+bucket.Key)+" · "+amount,14,true));
            block.Children.Add(Label(bucket.Location,11));
            string state=bucket.Missing?UiText.Get("Storage.Missing"):UiText.Get("Storage.Files",bucket.Files);
            if(bucket.Unreadable>0||bucket.SkippedLinks>0)state+=" · "+UiText.Get("Storage.Issues",bucket.Unreadable,bucket.SkippedLinks);
            block.Children.Add(Label(state,11));
            if(bucket.Key=="Indexes"&&result.IndexFiles is {Count:>0} files)
            {
                var detail=new StackPanel();
                foreach(var file in files.Take(12))
                {
                    detail.Children.Add(Label(file.Name+" · "+StorageUsage.FormatBytes(file.Bytes),12,true));
                    detail.Children.Add(Label(UiText.Get("Storage.Role."+file.Role),11));
                }
                block.Children.Add(new Expander{Header=UiText.Get("Storage.Details"),Content=detail,Margin=new Thickness(0,8,0,0)});
            }
            rows.Children.Add(block);
        }
    }
    void RenderVolume()
    {
        segments.Children.Clear();segments.ColumnDefinitions.Clear();legend.Children.Clear();
        var volume=snapshot?.Volumes.FirstOrDefault(v=>v.Root==(volumes.SelectedItem as string))??snapshot?.Volumes.FirstOrDefault();
        if(volume?.TotalBytes is not {} total||volume.FreeBytes is not {} free||volume.UsedBytes is not {} used)
        {diskSummary.Text=UiText.Get("Storage.Drive")+" · "+UiText.Get("Storage.Unknown");return;}
        diskSummary.Text=volume.Root+" · "+UiText.Get("Storage.DriveSummary",StorageUsage.FormatBytes(used),StorageUsage.FormatBytes(total),StorageUsage.FormatBytes(free));
        var parts=new[]{(Key:"Storage.DiskScout",Bytes:volume.AttributedBytes,Brush:"Accent"),(Key:"Storage.Other",Bytes:volume.OtherBytes??0,Brush:"Muted"),(Key:"Storage.Free",Bytes:free,Brush:"BorderBrush")};
        for(int i=0;i<parts.Length;i++)
        {
            var part=parts[i];string description=UiText.Get(part.Key)+" · "+StorageUsage.FormatBytes(part.Bytes);
            segments.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(total>0?(double)part.Bytes/total:0,GridUnitType.Star)});
            var bar=new Border{ToolTip=description};bar.SetResourceReference(Border.BackgroundProperty,part.Brush);Grid.SetColumn(bar,i);segments.Children.Add(bar);
            var row=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,3,0,0)};
            var marker=new Border{Width=10,Height=10,Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center};marker.SetResourceReference(Border.BackgroundProperty,part.Brush);
            row.Children.Add(marker);row.Children.Add(Label(description,12));legend.Children.Add(row);
        }
        AutomationProperties.SetName(segments,string.Join("; ",parts.Select(p=>UiText.Get(p.Key)+" "+StorageUsage.FormatBytes(p.Bytes))));
    }
    static TextBlock Label(string text,double size,bool strong=false)=>new(){Text=text,FontSize=size,FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,0)};
}
