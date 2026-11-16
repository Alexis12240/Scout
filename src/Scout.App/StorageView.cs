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
using System.Windows.Documents;
using System.Windows.Media;
using Scout.Core;
namespace Scout;

internal sealed class StorageView : UserControl
{
    readonly StackPanel rows=new(){Margin=new Thickness(0,16,0,0)};
    readonly System.Windows.Controls.Primitives.UniformGrid legend=new(){Columns=3,Margin=new Thickness(0,8,0,10)};
    readonly TextBlock summary=new(){FontSize=19,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,20,0,0)};
    readonly StorageMap map=new(){Height=132,Margin=new Thickness(0,12,0,12)};
    readonly TextBlock categoryHint=new(){MinHeight=34,MaxHeight=36,FontSize=12,TextWrapping=TextWrapping.Wrap,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,7,0,0)};
    readonly StackPanel categoryDetails=new();
    readonly StackPanel programs=new();
    readonly TextBlock note=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,16),FontSize=12};
    readonly TextBlock diskSummary=new(){Margin=new Thickness(0,8,0,10),TextWrapping=TextWrapping.Wrap};
    readonly ComboBox volumes=new(){MinWidth=150,HorizontalAlignment=HorizontalAlignment.Left};
    readonly Grid segments=new(){Height=16};
    readonly Button refresh=new(){HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,0,0,18)};
    readonly Button expandedScan=new(){HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(10,0,0,18)};
    readonly Button cleanup=new(){HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,0,8,18)};
    readonly Border card;
    bool reviewingCleanup;
    bool expandedAnalysis;
    static (string Profile,StorageSnapshot Snapshot,DateTime Measured)? sessionCache;
    readonly bool productionMeasurement;
    DateTime? measuredAt;
    readonly Func<CancellationToken,StorageSnapshot> measure;
    StorageSnapshot? snapshot;
    CancellationTokenSource? scan;

    internal StorageView(Func<CancellationToken,StorageSnapshot>? measure=null)
    {
        SetResourceReference(ForegroundProperty,"Ink");SetResourceReference(FontFamilyProperty,"UiFont");
        productionMeasurement=measure is null;
        if(productionMeasurement&&sessionCache is null&&StorageSnapshotCache.Read() is {} persisted)sessionCache=(persisted.Profile,persisted.Snapshot,persisted.Measured);
        if(productionMeasurement&&sessionCache is {} cached&&cached.Profile==ScoutSettings.DataDirectory){snapshot=cached.Snapshot;measuredAt=cached.Measured;}
        this.measure=measure??(token=>Measure(token,count=>Dispatcher.BeginInvoke(new Action(()=>{if(!token.IsCancellationRequested)note.Text=UiText.Get("Storage.Analyzing",count);})),expandedAnalysis,partial=>Dispatcher.BeginInvoke(new Action(()=>
        {
            if(token.IsCancellationRequested||scan is null||scan.Token!=token||measuredAt is not null)return;
            snapshot=partial;if(partial.General is null)Render();else RenderVolume(true);
            note.Text=partial.General is {} general?UiText.Get("Storage.Analyzing",general.Files):UiText.Get("Storage.MeasuringCategories");
        }))));
        var panel=new StackPanel{Margin=new Thickness(20)};
        var header=new Grid();header.ColumnDefinitions.Add(new());header.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        header.Children.Add(diskSummary);Grid.SetColumn(refresh,1);header.Children.Add(refresh);
        refresh.VerticalAlignment=VerticalAlignment.Top;refresh.Margin=new Thickness(12,5,0,0);refresh.Padding=new Thickness(8,4,8,4);
        var overview=new StackPanel();overview.Children.Add(volumes);overview.Children.Add(header);overview.Children.Add(categoryHint);overview.Children.Add(map);overview.Children.Add(legend);overview.Children.Add(categoryDetails);
        card=new Border{Padding=new Thickness(0),Background=Brushes.Transparent,Child=overview};
        var scanActions=new WrapPanel();scanActions.Children.Add(cleanup);scanActions.Children.Add(expandedScan);
        panel.Children.Add(card);panel.Children.Add(note);panel.Children.Add(scanActions);panel.Children.Add(programs);panel.Children.Add(summary);panel.Children.Add(rows);
        diskSummary.FontSize=13;segments.Visibility=Visibility.Collapsed;
        map.Highlighted+=ShowHighlight;
        categoryHint.SetBinding(ToolTipProperty,new System.Windows.Data.Binding(nameof(TextBlock.Text)){Source=categoryHint});
        map.Selected+=key=>{ShowCategory(key);ShowHighlight(key);};
        SizeChanged+=(_,_)=>legend.Columns=ActualWidth<560?2:3;
        Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        refresh.Click+=async(_,_)=>await Refresh();
        cleanup.Content=UiText.Get("Cleanup.ReviewTemp");cleanup.Click+=(_,_)=>OpenCleanup();
        expandedScan.Click+=async(_,_)=>{expandedAnalysis=true;try{await Refresh();}finally{expandedAnalysis=false;}};
        volumes.SelectionChanged+=(_,_)=>RenderVolume();
        Loaded+=async(_,_)=>{UiText.Changed-=LanguageChanged;UiText.Changed+=LanguageChanged;ThemePalette.Changed-=RefreshTheme;ThemePalette.Changed+=RefreshTheme;if(snapshot is not null)Render();if(NeedsMeasurement&&scan is null)await Refresh();};
        Unloaded+=(_,_)=>{UiText.Changed-=LanguageChanged;ThemePalette.Changed-=RefreshTheme;scan?.Cancel();};
        IsVisibleChanged+=async(_,_)=>{if(!IsVisible)scan?.Cancel();else{if(snapshot is not null)Render();if(IsLoaded&&NeedsMeasurement&&scan is null)await Refresh();}};
        UiText.BindLabel(refresh,ContentControl.ContentProperty,"Actualizar medición");
        expandedScan.Content=UiText.Get("Storage.ExpandedScan");expandedScan.ToolTip=UiText.Get("Storage.ExpandedScanHint");
        AutomationProperties.SetName(volumes,UiText.Get("Storage.Drive"));
        if(snapshot is not null)Render();else{diskSummary.Text=UiText.Get("Storage.Measuring");volumes.Visibility=Visibility.Collapsed;}
    }
    bool NeedsMeasurement=>!reviewingCleanup&&(snapshot is null||productionMeasurement&&(measuredAt is null||DateTime.Now-measuredAt.Value>TimeSpan.FromMinutes(30)));
    void RefreshTheme(){if(snapshot is not null)Render();}

    void LanguageChanged()
    {
        cleanup.Content=UiText.Get("Cleanup.ReviewTemp");
        expandedScan.Content=UiText.Get("Storage.ExpandedScan");expandedScan.ToolTip=UiText.Get("Storage.ExpandedScanHint");
        if(snapshot is not null)Render();
        else{refresh.Content=UiText.Get("Storage.Refresh");summary.Text=UiText.Get("Storage.Measuring");note.Text=UiText.Get("Storage.ReadOnly");}
    }

    static StorageSnapshot Measure(CancellationToken token,Action<int>? progress=null,bool expanded=false,Action<StorageSnapshot>? partial=null)
    {
        using var backgroundPriority=new StorageScanPriority();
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
        // Classify the drive first: users see actual categories immediately,
        // even when measuring Scout's runtime/profile takes longer.
        var overview=ReadDriveOverview(token);partial?.Invoke(overview);
        var general=DiskStorageUsage.Measure(DiskStorageUsage.DefaultRoots(),new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)},new[]{AppContext.BaseDirectory,ScoutSettings.DataDirectory},token,maxEntries:expanded?2_000_000:200_000,timeLimit:TimeSpan.FromSeconds(expanded?120:25),progress:progress,partial:analysis=>partial?.Invoke(overview with{General=analysis}));
        partial?.Invoke(overview with{General=general});
        var own=StorageUsage.Measure(AppContext.BaseDirectory,ScoutSettings.DataDirectory,StorageUsage.ModelCacheDirectory(),token,
            externalFiles:files,nativeService:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Scout NTFS"));
        var categories=general.Categories.ToList();
        foreach(var volume in own.Volumes){token.ThrowIfCancellationRequested();if(StorageRecycle.Usage(volume.Root) is {} bin)categories.Add(new("Trash",bin.Bytes,bin.Items,volume.Root));}
        general=general with{Categories=categories};
        return own with{General=general};
    }

    async Task Refresh()
    {
        scan?.Cancel();var current=scan=new CancellationTokenSource();
        measuredAt=null;
        refresh.IsEnabled=false;expandedScan.IsEnabled=false;summary.Text=UiText.Get("Storage.Measuring");note.Text=UiText.Get("Storage.ReadOnly");
        try
        {
            if(productionMeasurement&&snapshot is null)
            {
                // Drive totals need no directory traversal. Do not leave an
                // empty card visible until both metadata scans finish.
                var overview=await Task.Run(()=>ReadDriveOverview(current.Token),current.Token);
                if(current.IsCancellationRequested)return;
                snapshot=overview;SetVolumes(overview);RenderVolume();
            }
            var result=await Task.Factory.StartNew(()=>measure(current.Token),current.Token,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            if(current.IsCancellationRequested||!ReferenceEquals(scan,current))return;
            snapshot=result;measuredAt=DateTime.Now;
            if(productionMeasurement)
            {
                sessionCache=(ScoutSettings.DataDirectory,result,measuredAt.Value);
                var timestamp=measuredAt.Value;await Task.Run(()=>StorageSnapshotCache.Write(result,timestamp));
                if(current.IsCancellationRequested||!ReferenceEquals(scan,current))return;
            }
            Render();
        }
        catch(OperationCanceledException){}
        catch(Exception){if(ReferenceEquals(scan,current)){summary.Text=UiText.Get("Storage.Error");note.Text=UiText.Get("Storage.Unknown");}}
        finally
        {
            bool resume=ReferenceEquals(scan,current)&&current.IsCancellationRequested&&IsLoaded&&IsVisible&&NeedsMeasurement;
            if(ReferenceEquals(scan,current)){refresh.IsEnabled=true;expandedScan.IsEnabled=true;scan=null;}
            current.Dispose();if(resume)_=Refresh();
        }
    }

    static StorageSnapshot ReadDriveOverview(CancellationToken token)
    {
        var result=new List<StorageVolume>();
        foreach(string root in new[]{Path.GetPathRoot(AppContext.BaseDirectory),Path.GetPathRoot(ScoutSettings.DataDirectory)}.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            try{var drive=new DriveInfo(root);if(drive.IsReady)result.Add(new(root,drive.TotalSize,drive.TotalFreeSpace,0));}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException){}
        }
        return new([]){Volumes=result};
    }

    void SetVolumes(StorageSnapshot result)
    {
        string? selected=volumes.SelectedItem as string;
        volumes.ItemsSource=result.Volumes.Select(v=>v.Root).ToArray();
        volumes.SelectedItem=selected is not null&&result.Volumes.Any(v=>v.Root==selected)?selected:result.Volumes.FirstOrDefault()?.Root;
        volumes.Visibility=result.Volumes.Count>1?Visibility.Visible:Visibility.Collapsed;
    }

    void Render()
    {
        if(snapshot is not {} result)return;
        SetResourceReference(ForegroundProperty,"Ink");SetResourceReference(FontFamilyProperty,"UiFont");
        card.Background=Brushes.Transparent;
        foreach(var button in new[]{refresh,expandedScan,cleanup})button.SetResourceReference(ForegroundProperty,"Ink");
        cleanup.Content=UiText.Get("Cleanup.ReviewTemp");
        expandedScan.Content=UiText.Get("Storage.ExpandedScan");expandedScan.ToolTip=UiText.Get("Storage.ExpandedScanHint");
        summary.Text=result.Buckets.Count==0?UiText.Get("Storage.Measuring"):UiText.Get("Storage.Total",StorageUsage.FormatBytes(result.ExclusiveBytes));
        note.Text=UiText.Get("Storage.Shared",StorageUsage.FormatBytes(result.SharedBytes))+" "+
            UiText.Get("Storage.Note")+(result.Incomplete?" "+UiText.Get("Storage.Partial"):"");
        if(result.General is {} analysis)note.Text=UiText.Get("Storage.AnalysisScope",analysis.Files,analysis.Unreadable,analysis.SkippedLinks)+(analysis.Limited?" "+UiText.Get("Storage.AnalysisLimited"):"");
        if(result.General is {MeasuresAllocation:true} physical)note.Text=UiText.Get("Storage.LocalScope",physical.Files,physical.OnlineOnlySkipped,physical.AllocationUnavailable)+(physical.Limited?" "+UiText.Get("Storage.AnalysisLimited"):"");
        if(measuredAt is {} timestamp)note.Text+=" "+UiText.Get("Storage.MeasuredAt",timestamp.ToString("g"));
        summary.ToolTip=UiText.Get("Storage.Shared",StorageUsage.FormatBytes(result.SharedBytes))+" "+UiText.Get("Storage.Note");
        refresh.Content=UiText.Get("Storage.Refresh");AutomationProperties.SetName(volumes,UiText.Get("Storage.Drive"));
        SetVolumes(result);RenderVolume();
        rows.Children.Clear();
        if(result.Buckets.Count>0)rows.Children.Add(Label(UiText.Get("Storage.Breakdown"),16,true));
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
    void RenderVolume(bool progressive=false)
    {
        segments.Children.Clear();segments.ColumnDefinitions.Clear();if(!progressive)legend.Children.Clear();
        var volume=snapshot?.Volumes.FirstOrDefault(v=>v.Root==(volumes.SelectedItem as string))??snapshot?.Volumes.FirstOrDefault();
        if(volume?.TotalBytes is not {} total||volume.FreeBytes is not {} free||volume.UsedBytes is not {} used)
        {diskSummary.Text=UiText.Get("Storage.Drive")+" · "+UiText.Get("Storage.Unknown");map.SetParts([]);return;}
        diskSummary.Inlines.Clear();diskSummary.Inlines.Add(new Run(StorageUsage.FormatBytes(used)){FontSize=23,FontWeight=FontWeights.SemiBold});
        diskSummary.Inlines.Add(new Run(" "+UiText.Get("Storage.OfTotal",StorageUsage.FormatBytes(total))));
        diskSummary.ToolTip=volume.Root;
        // Keep measured logical bytes distinct from physical drive occupancy.
        // The map is bounded to actual used space; labels retain measured values.
        var categories=snapshot?.General?.Categories.Where(c=>string.Equals(c.Root,volume.Root,StringComparison.OrdinalIgnoreCase)).ToArray();
        var parts=new List<StorageMapPart>();
        if(categories is {Length:>0})
        {
            long measured=categories.Sum(c=>c.Bytes);double factor=measured>used&&measured>0?(double)used/measured:1;
            string[] order={"Programs","Development","Images","Video","Documents","Audio","Data","Archives","Caches","Trash","Scout","OtherFiles"};
            foreach(var category in categories.OrderBy(c=>Array.IndexOf(order,c.Key) is var index&&index>=0?index:int.MaxValue)){long display=(long)(category.Bytes*factor);parts.Add(new(category.Key,UiText.Get("Storage.Category."+category.Key)+" · "+StorageUsage.FormatBytes(category.Bytes),display));}
            long remainder=Math.Max(0,used-parts.Sum(p=>p.Bytes));parts.Add(new("Other",UiText.Get("Storage.Other")+" · "+StorageUsage.FormatBytes(remainder),remainder));
        }
        else
        {
            if(snapshot?.Buckets.Count>0)parts.Add(new("Scout",UiText.Get("Storage.DiskScout")+" · "+StorageUsage.FormatBytes(volume.AttributedBytes),volume.AttributedBytes));
            parts.Add(new("Other",UiText.Get("Storage.Other")+" · "+StorageUsage.FormatBytes(volume.OtherBytes??0),volume.OtherBytes??0));
        }
        parts.Add(new("Free",UiText.Get("Storage.Free")+" · "+StorageUsage.FormatBytes(free),free));map.SetParts(parts);
        for(int i=0;i<parts.Count;i++)
        {
            var part=parts[i];segments.ColumnDefinitions.Add(new(){Width=new GridLength(total>0?(double)part.Bytes/total:0,GridUnitType.Star)});
            if(progressive&&legend.Children.OfType<Button>().FirstOrDefault(b=>Equals(b.Tag,part.Key)) is {} existing)
            {
                var content=(Grid)existing.Content;((TextBlock)content.Children[2]).Text=StorageUsage.FormatBytes(categories?.FirstOrDefault(c=>c.Key==part.Key)?.Bytes??part.Bytes);
                existing.ToolTip=part.Label;AutomationProperties.SetName(existing,part.Label);continue;
            }
            var row=new Grid();row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});row.ColumnDefinitions.Add(new());row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            row.Children.Add(new TextBlock{Text=CategoryGlyph(part.Key),FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=13,Foreground=StorageMap.Paint(part.Key),Margin=new Thickness(0,0,7,0),VerticalAlignment=VerticalAlignment.Center});
            var caption=new TextBlock{Text=CategoryName(part.Key),FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(caption,1);row.Children.Add(caption);
            long bytes=categories?.FirstOrDefault(c=>c.Key==part.Key)?.Bytes??part.Bytes;
            var amount=new TextBlock{Text=StorageUsage.FormatBytes(bytes),FontSize=11,Margin=new Thickness(6,0,0,0),VerticalAlignment=VerticalAlignment.Center};amount.SetResourceReference(TextBlock.ForegroundProperty,"Muted");Grid.SetColumn(amount,2);row.Children.Add(amount);
            var button=new Button{Tag=part.Key,Content=row,Template=CategoryButtonTemplate(),HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(4,6,4,6),Margin=new Thickness(0,0,6,0),ToolTip=part.Label,Background=Brushes.Transparent};
            AutomationProperties.SetName(button,part.Label);
            button.Click+=(_,_)=>map.Select(part.Key);button.MouseEnter+=(_,_)=>map.Highlight(part.Key);button.MouseLeave+=(_,_)=>map.Highlight(null);
            button.GotKeyboardFocus+=(_,_)=>map.Highlight(part.Key);button.LostKeyboardFocus+=(_,_)=>map.Highlight(null);legend.Children.Insert(Math.Min(i,legend.Children.Count),button);
        }
        AutomationProperties.SetName(segments,string.Join("; ",parts.Select(p=>p.Label)));AutomationProperties.SetName(map,string.Join("; ",parts.Select(p=>p.Label)));
        ShowCategory(map.SelectedKey);ShowHighlight(map.ActiveKey);if(!progressive)RenderPrograms();
    }
    static string CategoryName(string key)=>UiText.Get("Storage.Legend."+key);
    static ControlTemplate CategoryButtonTemplate()
    {
        var chrome=new FrameworkElementFactory(typeof(Border),"LegendChrome");chrome.SetValue(Border.CornerRadiusProperty,new CornerRadius(5));chrome.SetValue(Border.PaddingProperty,new Thickness(4,6,4,6));chrome.SetValue(Border.BackgroundProperty,Brushes.Transparent);
        var content=new FrameworkElementFactory(typeof(ContentPresenter));content.SetValue(ContentPresenter.ContentSourceProperty,"Content");content.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Stretch);chrome.AppendChild(content);
        var template=new ControlTemplate(typeof(Button)){VisualTree=chrome};
        foreach(var property in new[]{IsMouseOverProperty,IsKeyboardFocusWithinProperty}){var trigger=new Trigger{Property=property,Value=true};trigger.Setters.Add(new Setter(Border.BackgroundProperty,new DynamicResourceExtension("HoverBrush"),"LegendChrome"));template.Triggers.Add(trigger);}
        return template;
    }
    static string CategoryGlyph(string key)=>key switch{"Programs"=>"\uE71D","Development"=>"\uE943","Images"=>"\uEB9F","Video"=>"\uE714","Documents"=>"\uE8A5","Audio"=>"\uE8D6","Data"=>"\uE968","Archives"=>"\uE8B7","Caches"=>"\uE74C","Trash"=>"\uE74D","Scout"=>"\uE946","Free"=>"\uE8B7",_=>"\uE713"};
    void ShowHighlight(string? key)
    {
        var volume=snapshot?.Volumes.FirstOrDefault(v=>v.Root==(volumes.SelectedItem as string))??snapshot?.Volumes.FirstOrDefault();
        if(volume is null){categoryHint.Text=UiText.Get("Storage.Measuring");return;}
        if(key is null){categoryHint.Text=volume.Root+" · "+(volume.FreeBytes is {} free?UiText.Get("Storage.Available",StorageUsage.FormatBytes(free)):UiText.Get("Storage.Unknown"));return;}
        if(key=="Free"){categoryHint.Text=UiText.Get("Storage.Available",StorageUsage.FormatBytes(volume.FreeBytes??0));return;}
        if(key=="Other"){categoryHint.Text=UiText.Get("Storage.UnattributedHint");return;}
        var category=snapshot?.General?.Categories.FirstOrDefault(c=>c.Key==key&&string.Equals(c.Root,volume.Root,StringComparison.OrdinalIgnoreCase));
        if(category is null){categoryHint.Text=CategoryName(key);return;}
        if(key=="Trash"){categoryHint.Text=UiText.Get("Storage.TrashHint",StorageUsage.FormatBytes(category.Bytes),category.Files);return;}
        categoryHint.Text=CategoryName(key)+" · "+StorageUsage.FormatBytes(category.Bytes)+" · "+UiText.Get("Storage.ShortFiles",category.Files);
        var largest=snapshot?.General?.LargestFiles.Where(f=>f.Category==key&&string.Equals(Path.GetPathRoot(f.Path),volume.Root,StringComparison.OrdinalIgnoreCase)).OrderByDescending(f=>f.Bytes).FirstOrDefault();
        if(largest is not null)categoryHint.Text+=" · "+UiText.Get("Storage.Largest",Path.GetFileName(largest.Path),StorageUsage.FormatBytes(largest.Bytes));
    }
    void ShowCategory(string? key)
    {
        categoryDetails.Children.Clear();
        if(snapshot?.General is not {} analysis)return;
        if(key is null)return;
        string? selectedRoot=volumes.SelectedItem as string;
        var selected=analysis.Categories.Where(c=>c.Key==key&&(selectedRoot is null||string.Equals(c.Root,selectedRoot,StringComparison.OrdinalIgnoreCase))).ToArray();
        if(selected.Length==0)return;
        if(key=="Trash")
        {
            categoryDetails.Children.Add(Label(UiText.Get("Storage.TrashHint",StorageUsage.FormatBytes(selected.Sum(c=>c.Bytes)),selected.Sum(c=>c.Files)),12));
            var bin=new Button{Content=UiText.Get("Cleanup.OpenBin"),HorizontalAlignment=HorizontalAlignment.Left};bin.Click+=(_,_)=>{try{StorageRecycle.OpenBin();}catch(Exception){categoryHint.Text=UiText.Get("Cleanup.OpenFailed");}};categoryDetails.Children.Add(bin);return;
        }
        categoryDetails.Children.Add(Label(UiText.Get("Storage.Category."+key)+" · "+StorageUsage.FormatBytes(selected.Sum(c=>c.Bytes)),14,true));
        categoryDetails.Children.Add(Label(UiText.Get("Storage.MeasuredFiles",selected.Sum(c=>c.Files)),11));
        foreach(var file in analysis.LargestFiles.Where(f=>f.Category==key&&(selectedRoot is null||string.Equals(Path.GetPathRoot(f.Path),selectedRoot,StringComparison.OrdinalIgnoreCase))).Take(6))
        {
            var item=Label(System.IO.Path.GetFileName(file.Path)+" · "+StorageUsage.FormatBytes(file.Bytes),11);item.ToolTip=file.Path;categoryDetails.Children.Add(item);
        }
        var candidates=analysis.LargestFiles.Where(f=>f.Category==key&&(selectedRoot is null||string.Equals(Path.GetPathRoot(f.Path),selectedRoot,StringComparison.OrdinalIgnoreCase))).Select(f=>f.Path).ToArray();
        if(candidates.Length>0)
        {
            var review=new Button{Content=UiText.Get("Cleanup.ReviewFiles"),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,8,0,4)};
            review.Click+=(_,_)=>OpenCleanup(candidates);categoryDetails.Children.Add(review);
        }
    }
    void OpenCleanup(string[]? candidates=null)
    {
        reviewingCleanup=true;scan?.Cancel();object previous=Content;
        string profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),temp=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp");
        var roots=new[]{Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),Path.Combine(profile,"Downloads"),temp};
        var protectedRoots=new[]{AppContext.BaseDirectory,ScoutSettings.DataDirectory,Environment.GetFolderPath(Environment.SpecialFolder.Windows),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),Path.Combine(profile,".codex"),Path.Combine(profile,".ssh")};
        var policy=new StorageCleanupPolicy(roots,protectedRoots);
        var review=new StorageCleanupView(policy,token=>candidates is null?policy.TemporaryFiles(temp,DateTime.UtcNow,token):policy.Review(candidates,token),()=>{sessionCache=null;StorageSnapshotCache.Invalidate();snapshot=null;measuredAt=null;});
        review.Back+=async()=>{reviewingCleanup=false;Content=previous;if(NeedsMeasurement&&scan is null)await Refresh();};Content=review;
    }
    sealed record ProgramRow(string Name,string Detail);
    void RenderPrograms()
    {
        programs.Children.Clear();if(snapshot?.General is not {} analysis)return;
        var items=analysis.Programs.Select(p=>new ProgramRow(p.Name,string.Join(" · ",new[]{p.Publisher,p.Version,p.ReportedBytes is {} size?UiText.Get("Storage.ReportedSize",StorageUsage.FormatBytes(size)):UiText.Get("Storage.UnreportedSize")}.Where(v=>v.Length>0)))).ToArray();
        var list=new ListBox{ItemsSource=items,MaxHeight=300,Background=System.Windows.Media.Brushes.Transparent,BorderThickness=new Thickness(0),HorizontalContentAlignment=HorizontalAlignment.Stretch};
        list.SetResourceReference(ForegroundProperty,"Ink");
        VirtualizingPanel.SetIsVirtualizing(list,true);VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
        var row=new FrameworkElementFactory(typeof(StackPanel));var name=new FrameworkElementFactory(typeof(TextBlock));name.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding(nameof(ProgramRow.Name)));row.AppendChild(name);
        var detail=new FrameworkElementFactory(typeof(TextBlock));detail.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding(nameof(ProgramRow.Detail)));detail.SetValue(TextBlock.FontSizeProperty,11d);detail.SetResourceReference(TextBlock.ForegroundProperty,"Muted");detail.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);row.AppendChild(detail);list.ItemTemplate=new DataTemplate{VisualTree=row};
        var body=new StackPanel();body.Children.Add(Label(UiText.Get("Storage.RegistryNote"),11));body.Children.Add(list);
        var expander=new Expander{Header=UiText.Get("Storage.ProgramCount",items.Length),Content=body,Margin=new Thickness(0,12,0,4)};expander.SetResourceReference(ForegroundProperty,"Ink");programs.Children.Add(expander);
    }
    static TextBlock Label(string text,double size,bool strong=false)=>new(){Text=text,FontSize=size,FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,0)};
}
