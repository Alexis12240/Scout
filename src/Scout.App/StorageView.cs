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
    const int FirstTiles=6;
    readonly StackPanel rows=new();
    readonly System.Windows.Controls.Primitives.UniformGrid legend=new(){Columns=3,Margin=new Thickness(-4,4,-4,0)};
    readonly Button moreTiles=new(){HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(PageCard.TextLine-PageCard.QuietPadding,4,0,0),Visibility=Visibility.Collapsed};
    readonly TextBlock summary=new(){FontSize=14.5,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
    readonly StorageMap map=new(){Height=28,Margin=new Thickness(0,14,0,0)};
    readonly TextBlock categoryHint=new(){MinHeight=20,FontSize=12.5,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,2,0,0)};
    readonly StackPanel categoryDetails=new();
    readonly StackPanel programs=new();
    readonly TextBlock note=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,16,4,8),FontSize=12.5};
    readonly GlowRing diskRing=new(){Radius=40,Stroke=8,Margin=new Thickness(-9)};
    readonly TextBlock diskShare=new(){FontSize=20,FontWeight=FontWeights.SemiBold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
    readonly Grid diskFigure=new(){Width=88,Height=88,Margin=new Thickness(0,0,20,0),VerticalAlignment=VerticalAlignment.Center,Visibility=Visibility.Collapsed};
    readonly TextBlock diskSummary=new(){FontSize=20,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
    readonly TextBlock diskTotal=new(){FontSize=12.5,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)};
    readonly ComboBox volumes=new(){MinWidth=90,Margin=new Thickness(12,0,0,0),VerticalAlignment=VerticalAlignment.Top};
    readonly Grid segments=new(){Height=16};
    readonly Button refresh=new(){Margin=new Thickness(0,0,8,8)};
    readonly Button expandedScan=new(){Margin=new Thickness(0,0,8,8)};
    readonly Button duplicates=new(){Margin=new Thickness(0,0,8,8)},clutter=new(){Margin=new Thickness(0,0,8,8)};
    readonly Expander scoutDetails=new();
    readonly TextBlock cleanupTitle=new(){FontSize=14.5,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap},cleanupWhy=new(){FontSize=12.5,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)};
    readonly Button cleanup=new(){Margin=new Thickness(12,0,0,0),VerticalAlignment=VerticalAlignment.Center};
    bool reviewingCleanup,everyTile;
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
        SetResourceReference(TextElement.ForegroundProperty,"Ink");
        summary.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
        diskSummary.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
        note.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        categoryHint.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        productionMeasurement=measure is null;
        if(productionMeasurement&&sessionCache is null&&StorageSnapshotCache.Read() is {} persisted)sessionCache=(persisted.Profile,persisted.Snapshot,persisted.Measured);
        if(productionMeasurement&&sessionCache is {} cached&&cached.Profile==ScoutSettings.DataDirectory){snapshot=cached.Snapshot;measuredAt=cached.Measured;}
        this.measure=measure??(token=>Measure(token,count=>Dispatcher.BeginInvoke(new Action(()=>{if(!token.IsCancellationRequested)note.Text=UiText.Get(UiStrings.StorageAnalyzing,count);})),expandedAnalysis,partial=>Dispatcher.BeginInvoke(new Action(()=>
        {
            if(token.IsCancellationRequested||scan is null||scan.Token!=token||measuredAt is not null)return;
            snapshot=partial;if(partial.General is null)Render();else RenderVolume(true);
            note.Text=partial.General is {} general?UiText.Get(UiStrings.StorageAnalyzing,general.Files):UiText.Get(UiStrings.StorageMeasuringCategories);
        }))));
        // First how much is left, then what it goes in, and at the end what can be done.
        diskRing.SetResourceReference(GlowRing.ColorBrushProperty,"Accent");diskFigure.Children.Add(diskRing);diskFigure.Children.Add(diskShare);
        diskTotal.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        DockPanel.SetDock(diskFigure,Dock.Left);DockPanel.SetDock(volumes,Dock.Right);
        var answer=new DockPanel{Children={diskFigure,volumes,new StackPanel{VerticalAlignment=VerticalAlignment.Center,Children={diskSummary,diskTotal}}}};
        // The bar is drawn by the map; these are its shares for whoever does not see it.
        segments.Visibility=Visibility.Collapsed;
        var panel=new StackPanel{Children={Card(new StackPanel{Children={answer,map,categoryHint}},0),legend,moreTiles,categoryDetails}};
        DockPanel.SetDock(cleanup,Dock.Right);
        panel.Children.Add(Card(new DockPanel{Children={cleanup,new StackPanel{VerticalAlignment=VerticalAlignment.Center,Children={cleanupTitle,cleanupWhy}}}},8));
        cleanupWhy.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        scoutDetails.Header=summary;scoutDetails.Content=rows;scoutDetails.SetResourceReference(ForegroundProperty,"Ink");panel.Children.Add(Card(scoutDetails,8));
        panel.Children.Add(programs);panel.Children.Add(note);panel.Children.Add(new WrapPanel{Children={duplicates,clutter,refresh,expandedScan}});
        moreTiles.SetResourceReference(StyleProperty,"QuietButton");moreTiles.Click+=(_,_)=>{everyTile=true;RenderVolume();};
        map.Highlighted+=ShowHighlight;
        categoryHint.SetBinding(ToolTipProperty,new System.Windows.Data.Binding(nameof(TextBlock.Text)){Source=categoryHint});
        map.Selected+=key=>{ShowCategory(key);ShowHighlight(key);};
        Glass.TextScale.SetFactor(diskFigure,Math.Min(Glass.TextScale.Current,1.2));
        SizeChanged+=(_,_)=>legend.Columns=ActualWidth<560*Glass.TextScale.Current?2:3;
        Content=panel;
        refresh.Click+=async(_,_)=>await Refresh();
        WriteActions();cleanup.Click+=(_,_)=>OpenCleanup();
        duplicates.Click+=(_,_)=>OpenOptimize(StorageOptimizeMode.Duplicates);clutter.Click+=(_,_)=>OpenOptimize(StorageOptimizeMode.Clutter);
        expandedScan.Click+=async(_,_)=>{expandedAnalysis=true;try{await Refresh();}finally{expandedAnalysis=false;}};
        volumes.SelectionChanged+=(_,_)=>RenderVolume();
        Loaded+=async(_,_)=>{UiText.Changed-=LanguageChanged;UiText.Changed+=LanguageChanged;ThemePalette.Changed-=RefreshTheme;ThemePalette.Changed+=RefreshTheme;if(snapshot is not null)Render();if(NeedsMeasurement&&scan is null)await Refresh();};
        Unloaded+=(_,_)=>{UiText.Changed-=LanguageChanged;ThemePalette.Changed-=RefreshTheme;scan?.Cancel();};
        IsVisibleChanged+=async(_,_)=>{if(!IsVisible)scan?.Cancel();else{if(snapshot is not null)Render();if(IsLoaded&&NeedsMeasurement&&scan is null)await Refresh();}};
        AutomationProperties.SetName(volumes,UiText.Get(UiStrings.StorageDrive));
        if(snapshot is not null)Render();else{diskSummary.Text=UiText.Get(UiStrings.StorageMeasuring);volumes.Visibility=Visibility.Collapsed;}
    }
    bool NeedsMeasurement=>!reviewingCleanup&&(snapshot is null||productionMeasurement&&(measuredAt is null||DateTime.Now-measuredAt.Value>TimeSpan.FromMinutes(30)));
    static Border Card(UIElement content,double above)=>new Border{CornerRadius=new CornerRadius(13),Padding=new Thickness(16,14,16,14),Margin=new Thickness(0,above,0,0),Child=content}.UseTheme(Border.BackgroundProperty,"GlassControlFill");
    void WriteActions()
    {
        cleanupTitle.Text=UiText.Get(UiStrings.StorageCleanTitle);cleanupWhy.Text=UiText.Get(UiStrings.StorageCleanWhy);cleanup.Content=UiText.Get(UiStrings.CleanupReviewTemp);
        duplicates.Content=UiText.Get(UiStrings.StorageDuplicates);clutter.Content=UiText.Get(UiStrings.StorageClutter);
        refresh.Content=UiText.Get(UiStrings.StorageRefresh);expandedScan.Content=UiText.Get(UiStrings.StorageExpandedScan);expandedScan.ToolTip=UiText.Get(UiStrings.StorageExpandedScanHint);
    }
    void RefreshTheme(){if(snapshot is not null)Render();}

    void LanguageChanged()
    {
        WriteActions();
        if(snapshot is not null)Render();
        else{summary.Text=UiText.Get(UiStrings.StorageMeasuring);note.Text=UiText.Get(UiStrings.StorageReadOnly);note.ToolTip=null;}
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
        refresh.IsEnabled=false;expandedScan.IsEnabled=false;map.Scanning=true;summary.Text=UiText.Get(UiStrings.StorageMeasuring);note.Text=UiText.Get(UiStrings.StorageReadOnly);note.ToolTip=null;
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
        catch(Exception){if(ReferenceEquals(scan,current)){summary.Text=UiText.Get(UiStrings.StorageError);note.Text=UiText.Get(UiStrings.StorageUnknown);note.ToolTip=null;}}
        finally
        {
            bool resume=ReferenceEquals(scan,current)&&current.IsCancellationRequested&&IsLoaded&&IsVisible&&NeedsMeasurement;
            if(ReferenceEquals(scan,current)){refresh.IsEnabled=true;expandedScan.IsEnabled=true;scan=null;map.Scanning=false;}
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
        SetResourceReference(TextElement.ForegroundProperty,"Ink");
        summary.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
        diskSummary.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
        note.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        categoryHint.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        foreach(var button in new[]{refresh,expandedScan,cleanup,duplicates,clutter})button.SetResourceReference(ForegroundProperty,"Ink");
        WriteActions();
        summary.Text=result.Buckets.Count==0?UiText.Get(UiStrings.StorageMeasuring):UiText.Get(UiStrings.StorageTotal,StorageUsage.FormatBytes(result.ExclusiveBytes));
        // The visible note only says when and whether something was left out; the counts are in its tooltip.
        note.Text=measuredAt is {} timestamp?UiText.Get(UiStrings.StorageMeasuredAtBrief,timestamp.ToString("g")):"";
        if(result.Incomplete||result.General is {Limited:true})note.Text+=(note.Text.Length>0?". ":"")+UiText.Get(UiStrings.StorageSomeLeft);
        note.ToolTip=result.General switch
        {
            {MeasuresAllocation:true} physical=>UiText.Get(UiStrings.StorageLocalScope,physical.Files,physical.OnlineOnlySkipped,physical.AllocationUnavailable),
            {} analysis=>UiText.Get(UiStrings.StorageAnalysisScope,analysis.Files,analysis.Unreadable,analysis.SkippedLinks),
            _=>UiText.Get(UiStrings.StorageNote)
        };
        summary.ToolTip=UiText.Get(UiStrings.StorageShared,StorageUsage.FormatBytes(result.SharedBytes))+" "+UiText.Get(UiStrings.StorageNote);
        AutomationProperties.SetName(volumes,UiText.Get(UiStrings.StorageDrive));
        SetVolumes(result);RenderVolume();
        rows.Children.Clear();
        foreach(var bucket in result.Buckets)
        {
            var block=new StackPanel{Margin=new Thickness(0,14,0,4)};
            string amount=result.LimitReached&&bucket.Bytes==0?UiText.Get(UiStrings.StorageUnknown):StorageUsage.FormatBytes(bucket.Bytes);
            block.Children.Add(Label(UiText.Get(BucketText(bucket.Key))+" · "+amount,14,true));
            block.Children.Add(Label(bucket.Location,12.5));
            string state=bucket.Missing?UiText.Get(UiStrings.StorageMissing):UiText.Get(UiStrings.StorageFiles,bucket.Files);
            if(bucket.Unreadable>0||bucket.SkippedLinks>0)state+=" · "+UiText.Get(UiStrings.StorageIssues,bucket.Unreadable,bucket.SkippedLinks);
            block.Children.Add(Label(state,12.5));
            if(bucket.Key=="Indexes"&&result.IndexFiles is {Count:>0} files)
            {
                var detail=new StackPanel();
                foreach(var file in files.Take(12))
                {
                    detail.Children.Add(Label(file.Name+" · "+StorageUsage.FormatBytes(file.Bytes),12.5,true));
                    detail.Children.Add(Label(UiText.Get(RoleText(file.Role)),12.5));
                }
                var expander=new Expander{Header=UiText.Get(UiStrings.StorageDetails),Content=detail,Margin=new Thickness(0,8,0,0)};expander.SetResourceReference(ForegroundProperty,"Ink");block.Children.Add(expander);
            }
            rows.Children.Add(block);
        }
    }
    void RenderVolume(bool progressive=false)
    {
        segments.Children.Clear();segments.ColumnDefinitions.Clear();if(!progressive)legend.Children.Clear();
        var volume=snapshot?.Volumes.FirstOrDefault(v=>v.Root==(volumes.SelectedItem as string))??snapshot?.Volumes.FirstOrDefault();
        if(volume?.TotalBytes is not {} total||volume.FreeBytes is not {} free||volume.UsedBytes is not {} used)
        {diskSummary.Text=UiText.Get(UiStrings.StorageDriveUnknown);diskTotal.Text="";diskFigure.Visibility=Visibility.Collapsed;map.SetParts([]);return;}
        diskSummary.Text=UiText.Get(UiStrings.StorageLeft,StorageUsage.FormatBytes(free));
        diskTotal.Text=UiText.Get(UiStrings.StorageLeftOf,StorageUsage.FormatBytes(total),volume.Root.TrimEnd('\\'));
        // The first figure stands at once; another drive makes the arc travel.
        bool ringShown=diskFigure.Visibility==Visibility.Visible;double share=total>0?Math.Round((double)used/total,2):0;
        diskFigure.Visibility=Visibility.Visible;diskShare.Text=StatusRing.Percent(share);AutomationProperties.SetName(diskShare,UiText.Get(UiStrings.StorageDriveHeading,StorageUsage.FormatBytes(used),StorageUsage.FormatBytes(total)));
        diskRing.Show(share,ringShown&&diskRing.IsVisible&&ScoutMotion.Enabled);
        // Keep measured logical bytes distinct from physical drive occupancy.
        // The map is bounded to actual used space; labels retain measured values.
        var categories=snapshot?.General?.Categories.Where(c=>string.Equals(c.Root,volume.Root,StringComparison.OrdinalIgnoreCase)).ToArray();
        var parts=new List<StorageMapPart>();
        if(categories is {Length:>0})
        {
            long measured=categories.Sum(c=>c.Bytes);double factor=measured>used&&measured>0?(double)used/measured:1;
            string[] order={"Programs","Development","Images","Video","Documents","Audio","Data","Archives","Caches","Trash","Scout","OtherFiles"};
            foreach(var category in categories.OrderBy(c=>Array.IndexOf(order,c.Key) is var index&&index>=0?index:int.MaxValue)){long display=(long)(category.Bytes*factor);parts.Add(new(category.Key,UiText.Get(CategoryText(category.Key))+" · "+StorageUsage.FormatBytes(category.Bytes),display));}
            long remainder=Math.Max(0,used-parts.Sum(p=>p.Bytes));parts.Add(new("Other",UiText.Get(UiStrings.StorageOther)+" · "+StorageUsage.FormatBytes(remainder),remainder));
        }
        else
        {
            if(snapshot?.Buckets.Count>0)parts.Add(new("Scout",UiText.Get(UiStrings.StorageDiskScout)+" · "+StorageUsage.FormatBytes(volume.AttributedBytes),volume.AttributedBytes));
            parts.Add(new("Other",UiText.Get(UiStrings.StorageOther)+" · "+StorageUsage.FormatBytes(volume.OtherBytes??0),volume.OtherBytes??0));
        }
        parts.Add(new("Free",UiText.Get(UiStrings.StorageFree)+" · "+StorageUsage.FormatBytes(free),free));map.SetParts(parts);
        foreach(var part in parts)segments.ColumnDefinitions.Add(new(){Width=new GridLength(total>0?(double)part.Bytes/total:0,GridUnitType.Star)});
        long Measured(StorageMapPart part)=>categories?.FirstOrDefault(c=>c.Key==part.Key)?.Bytes??part.Bytes;
        // What takes the most goes first. What is free is the answer above, and what nobody has classified goes last.
        var tiles=parts.Where(p=>p.Key!="Free").OrderBy(p=>p.Key=="Other").ThenByDescending(Measured).ToArray();
        foreach(var part in tiles)
        {
            if(legend.Children.OfType<Button>().FirstOrDefault(b=>Equals(b.Tag,part.Key)) is {} existing)
            {((TextBlock)((StackPanel)((DockPanel)existing.Content).Children[1]).Children[1]).Text=StorageUsage.FormatBytes(Measured(part));existing.ToolTip=part.Label;AutomationProperties.SetName(existing,part.Label);continue;}
            if(!everyTile&&legend.Children.Count>=FirstTiles)continue;
            legend.Children.Add(Tile(part,Measured(part)));
        }
        moreTiles.Content=UiText.Get(UiStrings.StorageMoreKinds,tiles.Length-legend.Children.Count);moreTiles.Visibility=tiles.Length>legend.Children.Count?Visibility.Visible:Visibility.Collapsed;
        AutomationProperties.SetName(segments,string.Join("; ",parts.Select(p=>p.Label)));AutomationProperties.SetName(map,string.Join("; ",parts.Select(p=>p.Label)));
        ShowCategory(map.SelectedKey);ShowHighlight(map.ActiveKey);if(!progressive)RenderPrograms();
    }
    Button Tile(StorageMapPart part,long bytes)
    {
        var icon=UiIcons.CreateIcon(UiIcons.KeyForStorageCategory(part.Key),16,"Ink",1.65);icon.HorizontalAlignment=HorizontalAlignment.Center;icon.VerticalAlignment=VerticalAlignment.Center;
        // White over its color, as the icons of the settings of a phone.
        if(icon.Stroke is not null)icon.Stroke=Brushes.White;if(icon.Fill is not null)icon.Fill=Brushes.White;
        var badge=new Border{Width=32,Height=32,CornerRadius=new CornerRadius(16),Background=StorageMap.Paint(part.Key),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,0),Child=icon};DockPanel.SetDock(badge,Dock.Left);
        var content=new DockPanel{Children={badge,new StackPanel{VerticalAlignment=VerticalAlignment.Center,Children={
            new TextBlock{Text=CategoryName(part.Key),FontSize=12.5,FontWeight=FontWeights.Medium,TextTrimming=TextTrimming.CharacterEllipsis}.UseTheme(TextBlock.ForegroundProperty,"Ink"),
            new TextBlock{Text=StorageUsage.FormatBytes(bytes),FontSize=12.5,Margin=new Thickness(0,1,0,0)}.UseTheme(TextBlock.ForegroundProperty,"Muted")}}}};
        var button=new Button{Tag=part.Key,Content=content,Template=CategoryButtonTemplate(),HorizontalContentAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(4),ToolTip=part.Label};
        AutomationProperties.SetName(button,part.Label);
        button.Click+=(_,_)=>map.Select(map.SelectedKey==part.Key?null:part.Key);button.MouseEnter+=(_,_)=>map.Highlight(part.Key);button.MouseLeave+=(_,_)=>map.Highlight(null);
        button.GotKeyboardFocus+=(_,_)=>map.Highlight(part.Key);button.LostKeyboardFocus+=(_,_)=>map.Highlight(null);return button;
    }
    static string CategoryName(string key)=>UiText.Get(LegendText(key));
    static ControlTemplate CategoryButtonTemplate()
    {
        var chrome=new FrameworkElementFactory(typeof(Border),"LegendChrome");chrome.SetValue(Border.CornerRadiusProperty,new CornerRadius(13));chrome.SetValue(Border.PaddingProperty,new Thickness(14,12,14,12));chrome.SetResourceReference(Border.BackgroundProperty,"GlassControlFill");
        var content=new FrameworkElementFactory(typeof(ContentPresenter));content.SetValue(ContentPresenter.ContentSourceProperty,"Content");content.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Stretch);chrome.AppendChild(content);
        var template=new ControlTemplate(typeof(Button)){VisualTree=chrome};
        foreach(var property in new[]{IsMouseOverProperty,IsKeyboardFocusWithinProperty}){var trigger=new Trigger{Property=property,Value=true};trigger.Setters.Add(new Setter(Border.BackgroundProperty,new DynamicResourceExtension("HoverBrush"),"LegendChrome"));template.Triggers.Add(trigger);}
        return template;
    }
    void ShowHighlight(string? key)
    {
        var volume=snapshot?.Volumes.FirstOrDefault(v=>v.Root==(volumes.SelectedItem as string))??snapshot?.Volumes.FirstOrDefault();
        if(volume is null){categoryHint.Text=UiText.Get(UiStrings.StorageMeasuring);return;}
        // The answer above already says it; the line stays so that nothing moves when a part is pointed at.
        if(key is null){categoryHint.Text=volume is {FreeBytes:{} free,UsedBytes:{} used}?UiText.Get(UiStrings.StorageUsedAndFree,StorageUsage.FormatBytes(used),StorageUsage.FormatBytes(free)):UiText.Get(UiStrings.StorageUnknown);return;}
        if(key=="Free"){categoryHint.Text=UiText.Get(UiStrings.StorageAvailable,StorageUsage.FormatBytes(volume.FreeBytes??0));return;}
        if(key=="Other"){categoryHint.Text=UiText.Get(UiStrings.StorageUnattributedHint);return;}
        var category=snapshot?.General?.Categories.FirstOrDefault(c=>c.Key==key&&string.Equals(c.Root,volume.Root,StringComparison.OrdinalIgnoreCase));
        if(category is null){categoryHint.Text=CategoryName(key);return;}
        if(key=="Trash"){categoryHint.Text=UiText.Get(UiStrings.StorageTrashHint,StorageUsage.FormatBytes(category.Bytes),category.Files);return;}
        categoryHint.Text=CategoryName(key)+" · "+StorageUsage.FormatBytes(category.Bytes)+" · "+UiText.Get(UiStrings.StorageShortFiles,category.Files);
        var largest=snapshot?.General?.LargestFiles.Where(f=>f.Category==key&&string.Equals(Path.GetPathRoot(f.Path),volume.Root,StringComparison.OrdinalIgnoreCase)).OrderByDescending(f=>f.Bytes).FirstOrDefault();
        if(largest is not null)categoryHint.Text+=" · "+UiText.Get(UiStrings.StorageLargest,Path.GetFileName(largest.Path),StorageUsage.FormatBytes(largest.Bytes));
    }
    void ShowCategory(string? key)
    {
        categoryDetails.Children.Clear();
        if(snapshot?.General is not {} analysis)return;
        if(key is null)return;
        string? selectedRoot=volumes.SelectedItem as string;
        var selected=analysis.Categories.Where(c=>c.Key==key&&(selectedRoot is null||string.Equals(c.Root,selectedRoot,StringComparison.OrdinalIgnoreCase))).ToArray();
        if(selected.Length==0)return;
        var body=new StackPanel();categoryDetails.Children.Add(Card(body,4));
        body.Children.Add(new TextBlock{Text=UiText.Get(CategoryText(key))+" · "+StorageUsage.FormatBytes(selected.Sum(c=>c.Bytes)),FontSize=14.5,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap}.UseTheme(TextBlock.ForegroundProperty,"Ink"));
        if(key=="Trash")
        {
            body.Children.Add(Label(UiText.Get(UiStrings.StorageTrashHint,StorageUsage.FormatBytes(selected.Sum(c=>c.Bytes)),selected.Sum(c=>c.Files)),12.5));
            var bin=new Button{Content=UiText.Get(UiStrings.CleanupOpenBin),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,12,0,0)};bin.Click+=(_,_)=>{try{StorageRecycle.OpenBin();}catch(Exception){categoryHint.Text=UiText.Get(UiStrings.CleanupOpenFailed);}};body.Children.Add(bin);return;
        }
        body.Children.Add(Label(UiText.Get(UiStrings.StorageFiles,selected.Sum(c=>c.Files)),12.5));
        var largest=analysis.LargestFiles.Where(f=>f.Category==key&&(selectedRoot is null||string.Equals(Path.GetPathRoot(f.Path),selectedRoot,StringComparison.OrdinalIgnoreCase))).ToArray();
        foreach(var file in largest.Take(6))
        {
            var size=new TextBlock{Text=StorageUsage.FormatBytes(file.Bytes),FontSize=12.5,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0,0,0)}.UseTheme(TextBlock.ForegroundProperty,"Muted");DockPanel.SetDock(size,Dock.Right);
            body.Children.Add(new DockPanel{Margin=new Thickness(0,10,0,0),ToolTip=file.Path,Children={size,new TextBlock{Text=Path.GetFileName(file.Path),FontSize=12.5,TextTrimming=TextTrimming.CharacterEllipsis}.UseTheme(TextBlock.ForegroundProperty,"Ink")}});
        }
        if(largest.Length>0)
        {
            var review=new Button{Content=UiText.Get(UiStrings.CleanupReviewFiles),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,14,0,0)};
            review.Click+=(_,_)=>OpenCleanup(largest.Select(f=>f.Path).ToArray());body.Children.Add(review);
        }
    }
    static (string[] Roots, string Temp, StorageCleanupPolicy Policy) CreateUserCleanupScope()
    {
        string profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),temp=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp");
        var roots=new[]{Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),Path.Combine(profile,"Downloads"),temp};
        var protectedRoots=new[]{AppContext.BaseDirectory,ScoutSettings.DataDirectory,Environment.GetFolderPath(Environment.SpecialFolder.Windows),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),Path.Combine(profile,".codex"),Path.Combine(profile,".ssh")};
        return (roots,temp,new StorageCleanupPolicy(roots,protectedRoots));
    }
    void OpenCleanup(string[]? candidates=null)
    {
        reviewingCleanup=true;scan?.Cancel();object previous=Content;
        var (_,temp,policy)=CreateUserCleanupScope();
        var review=new StorageCleanupView(policy,token=>candidates is null?policy.TemporaryFiles(temp,DateTime.UtcNow,token):policy.Review(candidates,token),()=>{sessionCache=null;StorageSnapshotCache.Invalidate();snapshot=null;measuredAt=null;});
        review.Back+=async()=>{reviewingCleanup=false;Content=previous;if(NeedsMeasurement&&scan is null)await Refresh();};Content=review;
    }
    void OpenOptimize(StorageOptimizeMode mode)
    {
        reviewingCleanup=true;scan?.Cancel();object previous=Content;
        var (roots,_,policy)=CreateUserCleanupScope();
        var view=new StorageOptimizeView(mode,roots,policy,()=>{sessionCache=null;StorageSnapshotCache.Invalidate();snapshot=null;measuredAt=null;});
        view.Back+=async()=>{reviewingCleanup=false;Content=previous;if(NeedsMeasurement&&scan is null)await Refresh();};Content=view;
    }
    sealed record ProgramRow(string Name,string Detail);
    void RenderPrograms()
    {
        programs.Children.Clear();if(snapshot?.General is not {} analysis)return;
        var items=analysis.Programs.Select(p=>new ProgramRow(p.Name,string.Join(" · ",new[]{p.Publisher,p.Version,p.ReportedBytes is {} size?UiText.Get(UiStrings.StorageReportedSize,StorageUsage.FormatBytes(size)):UiText.Get(UiStrings.StorageUnreportedSize)}.Where(v=>v.Length>0)))).ToArray();
        var list=new ListBox{ItemsSource=items,MaxHeight=300,Background=System.Windows.Media.Brushes.Transparent,BorderThickness=new Thickness(0),HorizontalContentAlignment=HorizontalAlignment.Stretch};
        list.SetResourceReference(ForegroundProperty,"Ink");
        VirtualizingPanel.SetIsVirtualizing(list,true);VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
        var row=new FrameworkElementFactory(typeof(StackPanel));var name=new FrameworkElementFactory(typeof(TextBlock));name.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding(nameof(ProgramRow.Name)));name.SetResourceReference(TextBlock.ForegroundProperty,"Ink");row.AppendChild(name);
        var detail=new FrameworkElementFactory(typeof(TextBlock));detail.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding(nameof(ProgramRow.Detail)));detail.SetValue(TextBlock.FontSizeProperty,12.5);detail.SetResourceReference(TextBlock.ForegroundProperty,"Muted");detail.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);row.AppendChild(detail);list.ItemTemplate=new DataTemplate{VisualTree=row};
        var body=new StackPanel();body.Children.Add(Label(UiText.Get(UiStrings.StorageProgramsNote),12.5));body.Children.Add(list);
        var expander=new Expander{Header=UiText.Get(UiStrings.StorageProgramCount,items.Length),Content=body};expander.SetResourceReference(ForegroundProperty,"Ink");programs.Children.Add(Card(expander,8));
    }
    // Storage identifiers come from Scout.Core (StorageUsage, DiskStorageUsage); an unknown one is a programming error.
    static UiString BucketText(string key)=>key switch{"Application"=>UiStrings.StorageBucketApplication,"Runtime"=>UiStrings.StorageBucketRuntime,"Indexes"=>UiStrings.StorageBucketIndexes,"Models"=>UiStrings.StorageBucketModels,"Cache"=>UiStrings.StorageBucketCache,"Profile"=>UiStrings.StorageBucketProfile,"SharedModels"=>UiStrings.StorageBucketSharedModels,"External"=>UiStrings.StorageBucketExternal,"Native"=>UiStrings.StorageBucketNative,_=>throw new KeyNotFoundException("Missing UI string: Storage.Bucket."+key)};
    static UiString RoleText(string role)=>role switch{"Wal"=>UiStrings.StorageRoleWal,"Shm"=>UiStrings.StorageRoleShm,"Semantic"=>UiStrings.StorageRoleSemantic,"Index"=>UiStrings.StorageRoleIndex,"Database"=>UiStrings.StorageRoleDatabase,_=>throw new KeyNotFoundException("Missing UI string: Storage.Role."+role)};
    static UiString CategoryText(string key)=>key switch{"Programs"=>UiStrings.StorageCategoryPrograms,"Video"=>UiStrings.StorageCategoryVideo,"Audio"=>UiStrings.StorageCategoryAudio,"Images"=>UiStrings.StorageCategoryImages,"Documents"=>UiStrings.StorageCategoryDocuments,"Development"=>UiStrings.StorageCategoryDevelopment,"Data"=>UiStrings.StorageCategoryData,"Archives"=>UiStrings.StorageCategoryArchives,"Caches"=>UiStrings.StorageCategoryCaches,"Trash"=>UiStrings.StorageCategoryTrash,"Scout"=>UiStrings.StorageCategoryScout,"OtherFiles"=>UiStrings.StorageCategoryOtherFiles,_=>throw new KeyNotFoundException("Missing UI string: Storage.Category."+key)};
    static UiString LegendText(string key)=>key switch{"Programs"=>UiStrings.StorageLegendPrograms,"Development"=>UiStrings.StorageLegendDevelopment,"Images"=>UiStrings.StorageLegendImages,"Video"=>UiStrings.StorageLegendVideo,"Documents"=>UiStrings.StorageLegendDocuments,"Audio"=>UiStrings.StorageLegendAudio,"Data"=>UiStrings.StorageLegendData,"Archives"=>UiStrings.StorageLegendArchives,"Caches"=>UiStrings.StorageLegendCaches,"Trash"=>UiStrings.StorageLegendTrash,"Scout"=>UiStrings.StorageLegendScout,"OtherFiles"=>UiStrings.StorageLegendOtherFiles,"Other"=>UiStrings.StorageLegendOther,"Free"=>UiStrings.StorageLegendFree,_=>throw new KeyNotFoundException("Missing UI string: Storage.Legend."+key)};    static TextBlock Label(string text,double size,bool strong=false){var block=new TextBlock{Text=text,FontSize=size,FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,0)};block.SetResourceReference(TextBlock.ForegroundProperty,"Ink");return block;}
}
