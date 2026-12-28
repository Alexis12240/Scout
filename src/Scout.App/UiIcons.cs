using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scout.Core;

namespace Scout;

/// <summary>Resolves semantic icon keys, command identifiers, hit kinds, storage categories,
/// Material Symbols (Apache 2.0), OpenMoji-style category badges, and legacy glyph codes
/// to active vector icon resources (Lucide, Tabler, and Material Symbols).</summary>
internal static class UiIcons
{
    static readonly Dictionary<string, string> CommandIdKeys = new(StringComparer.Ordinal)
    {
        ["lock"] = "LockIcon",
        ["restart"] = "ReloadIcon",
        ["shutdown"] = "PowerIcon",
        ["sleep"] = "MoonIcon",
        ["hibernate"] = "MoonIcon",
        ["signout"] = "ExitIcon",
        ["desktop"] = "CenterIcon",
        ["close-active"] = "CloseIcon",
        ["close-all"] = "CloseIcon",
        ["close-others"] = "CloseIcon",
        ["window-maximize"] = "MaximizeIcon",
        ["window-minimize"] = "MinusIcon",
        ["window-restore"] = "RestoreIcon",
        ["window-snap-left"] = "PanelLeftIcon",
        ["window-snap-right"] = "PanelRightIcon",
        ["mute"] = "VolumeMuteIcon",
        ["volume-up"] = "VolumeIcon",
        ["volume-down"] = "VolumeIcon",
        ["play-pause"] = "PlayIcon",
        ["media-next"] = "SkipForwardIcon",
        ["media-prev"] = "SkipBackIcon",
        ["clipboard-clear"] = "ClipboardIcon",
        ["recycle-empty"] = "TrashIcon",
        ["settings"] = "SettingsIcon",
        ["settings-sound"] = "VolumeIcon",
        ["settings-display"] = "MonitorIcon",
        ["settings-wifi"] = "WifiIcon",
        ["settings-bluetooth"] = "BluetoothIcon",
        ["settings-power"] = "BatteryIcon",
        ["settings-apps"] = "AppsIcon",
        ["taskmgr"] = "ActivityIcon",
        ["explorer"] = "FolderIcon",
        ["terminal"] = "TerminalIcon",
        ["windows-terminal"] = "TerminalIcon",
        ["screenshot"] = "CenterIcon",
        ["downloads"] = "DownloadIcon",
        ["documents"] = "FileIcon",
        ["desktop-folder"] = "FolderIcon",
        ["magnifier"] = "SearchIcon",
        ["on-screen-keyboard"] = "KeyboardIcon",
        ["narrator"] = "SparklesIcon",
        ["character-map"] = "TypeIcon",
        ["windows-calculator"] = "CalculatorIcon",
        ["notepad"] = "FileTextIcon",
        ["disk-cleanup"] = "HardDriveIcon",
        ["device-manager"] = "CpuIcon",
        ["disk-management"] = "HardDriveIcon",
        ["event-viewer"] = "ActivityIcon",
        ["services"] = "SettingsIcon",
        ["computer-management"] = "MonitorIcon",
        ["system-information"] = "InfoIcon",
        ["resource-monitor"] = "ActivityIcon",
        ["control-panel"] = "SlidersIcon",
        [QuickToggles.Wifi] = "WifiIcon",
        [QuickToggles.Bluetooth] = "BluetoothIcon",
        [QuickToggles.Hotspot] = "HotspotIcon",
        [QuickToggles.Theme] = "SunMoonIcon",
        [QuickToggles.ProjectPc] = "MonitorIcon",
        [QuickToggles.ProjectDuplicate] = "MonitorIcon",
        [QuickToggles.ProjectExtend] = "MonitorIcon",
        [QuickToggles.ProjectSecond] = "MonitorIcon",
        [QuickToggles.Cast] = "CastIcon",
        ["scout-news"] = "InfoIcon",
        ["scout-updates"] = "UpdateIcon",
        ["scout-about"] = "InfoIcon",
        ["scout-status"] = "InfoIcon",
        ["scout-preferences"] = "SettingsIcon",
        ["scout-appearance"] = "PaintIcon",
        ["scout-identity"] = "PaintIcon",
        ["scout-semantic-settings"] = "SparklesIcon",
        ["scout-widgets"] = "WidgetDrawerIcon",
        ["scout-favorites"] = "StarIcon",
        ["scout-ntfs"] = "ShieldIcon",
        ["scout-storage"] = "HardDriveIcon",
        ["scout-center"] = "CenterIcon",
        ["scout-folders"] = "FolderIcon",
        ["scout-index"] = "ReloadIcon",
        ["scout-pause"] = "PauseIcon",
        ["scout-resume"] = "PlayIcon",
        ["scout-refresh-apps"] = "ReloadIcon",
        ["scout-semantic-start"] = "SparklesIcon",
        ["scout-semantic-pause"] = "PauseIcon",
        ["scout-semantic-resume"] = "PlayIcon",
        ["scout-semantic-cancel"] = "StopIcon",
        ["scout-release-model"] = "MemoryIcon",
        ["scout-mode-maximum"] = "CpuIcon",
        ["scout-mode-balanced"] = "CpuIcon",
        ["scout-mode-economy"] = "CpuIcon",
        ["scout-exit"] = "ExitIcon"
    };

    static readonly Dictionary<string, string> GlyphKeys = new(StringComparer.Ordinal)
    {
        ["Aa"] = "TypeIcon",
        ["\uE701"] = "WifiIcon",
        ["\uE702"] = "BluetoothIcon",
        ["\uE704"] = "HotspotIcon",
        ["\uE706"] = "BrightnessIcon",
        ["\uE708"] = "MoonIcon",
        ["\uE70B"] = "FileTextIcon",
        ["\uE713"] = "SettingsIcon",
        ["\uE714"] = "VideoIcon",
        ["\uE71A"] = "StopIcon",
        ["\uE71D"] = "AppsIcon",
        ["\uE71E"] = "SearchIcon",
        ["\uE720"] = "MicIcon",
        ["\uE721"] = "SearchIcon",
        ["\uE72C"] = "ReloadIcon",
        ["\uE72D"] = "StartupIcon",
        ["\uE72E"] = "LockIcon",
        ["\uE734"] = "StarIcon",
        ["\uE748"] = "ExitIcon",
        ["\uE74C"] = "LayersIcon",
        ["\uE74D"] = "TrashIcon",
        ["\uE74F"] = "VolumeMuteIcon",
        ["\uE756"] = "TerminalIcon",
        ["\uE765"] = "KeyboardIcon",
        ["\uE767"] = "VolumeIcon",
        ["\uE768"] = "PlayIcon",
        ["\uE769"] = "PauseIcon",
        ["\uE770"] = "MonitorIcon",
        ["\uE772"] = "CpuIcon",
        ["\uE774"] = "GlobeIcon",
        ["\uE777"] = "ReloadIcon",
        ["\uE77F"] = "ClipboardIcon",
        ["\uE782"] = "CommandIcon",
        ["\uE790"] = "PaintIcon",
        ["\uE7E8"] = "PowerIcon",
        ["\uE7F1"] = "HardDriveIcon",
        ["\uE7F4"] = "MonitorIcon",
        ["\uE892"] = "SkipBackIcon",
        ["\uE893"] = "SkipForwardIcon",
        ["\uE895"] = "UpdateIcon",
        ["\uE896"] = "DownloadIcon",
        ["\uE8A5"] = "FileIcon",
        ["\uE8A7"] = "CenterIcon",
        ["\uE8A9"] = "SlidersIcon",
        ["\uE8AA"] = "PanelRightIcon",
        ["\uE8B7"] = "FolderIcon",
        ["\uE8B9"] = "ImageIcon",
        ["\uE8BB"] = "CloseIcon",
        ["\uE8C1"] = "LanguageIcon",
        ["\uE8CB"] = "SlidersIcon",
        ["\uE8D2"] = "TypeIcon",
        ["\uE8D4"] = "SparklesIcon",
        ["\uE8D6"] = "MusicIcon",
        ["\uE8EF"] = "CalculatorIcon",
        ["\uE921"] = "MinusIcon",
        ["\uE922"] = "MaximizeIcon",
        ["\uE923"] = "RestoreIcon",
        ["\uE943"] = "CodeIcon",
        ["\uE945"] = "CpuIcon",
        ["\uE946"] = "InfoIcon",
        ["\uE968"] = "DatabaseIcon",
        ["\uE9D9"] = "ActivityIcon",
        ["\uEB9F"] = "ImageIcon",
        ["\uEC15"] = "CastIcon",
        ["\uEDA2"] = "HardDriveIcon"
    };

    static readonly HashSet<string> MaterialSymbolKeys = new(StringComparer.Ordinal)
    {
        "CalculateMaterialIcon",
        "CaptureMaterialIcon",
        "CloseMaterialIcon",
        "TimerMaterialIcon",
        "BellMaterialIcon",
        "CalendarMaterialIcon",
        "CompactMaterialIcon",
        "DescriptionMaterialIcon",
        "EqualizerMaterialIcon",
        "FolderMaterialIcon",
        "FileMaterialIcon",
        "MicMaterialIcon",
        "PaletteMaterialIcon",
        "PauseMaterialIcon",
        "PlayMaterialIcon",
        "SkipNextMaterialIcon",
        "SkipPreviousMaterialIcon",
        "NowPlayingPulseIcon",
        "MusicNoteIcon",
        "SettingsMaterialIcon",
        "SparklesGlassIcon",
        "SlidersMaterialIcon",
        "KeyboardMaterialIcon",
        "RefreshMaterialIcon",
        "VolumeMaterialIcon",
        "VolumeMuteMaterialIcon",
        "BrightnessMaterialIcon",
        "WidgetDrawerIcon",
        "WizardMascotIcon",
        "ChangelogIcon",
        "SearchMaterialIcon",
        "AppsMaterialIcon",
        "GlobeMaterialIcon",
        "TerminalMaterialIcon",
        "ImageMaterialIcon",
        "VideoMaterialIcon",
        "CodeMaterialIcon",
        "StarMaterialIcon",
        "InfoMaterialIcon",
        "DatabaseMaterialIcon",
        "TrashMaterialIcon",
        "HardDriveMaterialIcon",
        "LayersMaterialIcon",
        "AddMaterialIcon",
        "BackMaterialIcon",
        "BatteryMaterialIcon",
        "BluetoothMaterialIcon",
        "BrainMaterialIcon",
        "CastMaterialIcon",
        "CenterMaterialIcon",
        "CheckMaterialIcon",
        "ClipboardMaterialIcon",
        "CommandMaterialIcon",
        "CopyMaterialIcon",
        "CpuMaterialIcon",
        "DownloadMaterialIcon",
        "DragHandleMaterialIcon",
        "ExitMaterialIcon",
        "ExternalMaterialIcon",
        "EyeMaterialIcon",
        "HotspotMaterialIcon",
        "LanguageMaterialIcon",
        "LinkMaterialIcon",
        "ListMaterialIcon",
        "LockMaterialIcon",
        "MaximizeMaterialIcon",
        "MemoryMaterialIcon",
        "MonitorMaterialIcon",
        "MoonMaterialIcon",
        "PanelLeftMaterialIcon",
        "PinMaterialIcon",
        "PowerMaterialIcon",
        "RemoveMaterialIcon",
        "RestoreMaterialIcon",
        "ShieldMaterialIcon",
        "StartupMaterialIcon",
        "StopMaterialIcon",
        "SunMoonMaterialIcon",
        "TypeMaterialIcon",
        "UpdateMaterialIcon",
        "ViewSidebarMaterialIcon",
        "WifiMaterialIcon"
    };

    static readonly Dictionary<string, string> MaterialNameKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["calculate"] = "CalculateMaterialIcon",
        ["calculator"] = "CalculateMaterialIcon",
        ["capture"] = "CaptureMaterialIcon",
        ["screenshot"] = "CaptureMaterialIcon",
        ["close"] = "CloseMaterialIcon",
        ["compact"] = "CompactMaterialIcon",
        ["description"] = "DescriptionMaterialIcon",
        ["document"] = "DescriptionMaterialIcon",
        ["equalizer"] = "EqualizerMaterialIcon",
        ["folder"] = "FolderMaterialIcon",
        ["file"] = "FileMaterialIcon",
        ["insert_drive_file"] = "FileMaterialIcon",
        ["mic"] = "MicMaterialIcon",
        ["microphone"] = "MicMaterialIcon",
        ["dictate"] = "MicMaterialIcon",
        ["palette"] = "PaletteMaterialIcon",
        ["theme"] = "PaletteMaterialIcon",
        ["pause"] = "PauseMaterialIcon",
        ["play"] = "PlayMaterialIcon",
        ["play_arrow"] = "PlayMaterialIcon",
        ["skip_next"] = "SkipNextMaterialIcon",
        ["next"] = "SkipNextMaterialIcon",
        ["skip_previous"] = "SkipPreviousMaterialIcon",
        ["previous"] = "SkipPreviousMaterialIcon",
        ["now-playing"] = "NowPlayingPulseIcon",
        ["nowplaying"] = "NowPlayingPulseIcon",
        ["pulse"] = "NowPlayingPulseIcon",
        ["music"] = "MusicNoteIcon",
        ["audio"] = "MusicNoteIcon",
        ["settings"] = "SettingsMaterialIcon",
        ["preferences"] = "SettingsMaterialIcon",
        ["sparkles"] = "SparklesGlassIcon",
        ["semantic"] = "SparklesGlassIcon",
        ["glass"] = "SparklesGlassIcon",
        ["sliders"] = "SlidersMaterialIcon",
        ["tune"] = "SlidersMaterialIcon",
        ["keyboard"] = "KeyboardMaterialIcon",
        ["refresh"] = "RefreshMaterialIcon",
        ["volume"] = "VolumeMaterialIcon",
        ["volume-mute"] = "VolumeMuteMaterialIcon",
        ["mute"] = "VolumeMuteMaterialIcon",
        ["brightness"] = "BrightnessMaterialIcon",
        ["widgets"] = "WidgetDrawerIcon",
        ["widget-drawer"] = "WidgetDrawerIcon",
        ["wizard"] = "WizardMascotIcon",
        ["mascot"] = "WizardMascotIcon",
        ["changelog"] = "ChangelogIcon",
        ["whats-new"] = "ChangelogIcon",
        ["search"] = "SearchMaterialIcon",
        ["apps"] = "AppsMaterialIcon",
        ["web"] = "GlobeMaterialIcon",
        ["globe"] = "GlobeMaterialIcon",
        ["terminal"] = "TerminalMaterialIcon",
        ["command"] = "TerminalMaterialIcon",
        ["image"] = "ImageMaterialIcon",
        ["video"] = "VideoMaterialIcon",
        ["code"] = "CodeMaterialIcon",
        ["star"] = "StarMaterialIcon",
        ["favorites"] = "StarMaterialIcon",
        ["info"] = "InfoMaterialIcon",
        ["database"] = "DatabaseMaterialIcon",
        ["trash"] = "TrashMaterialIcon",
        ["drive"] = "HardDriveMaterialIcon",
        ["layers"] = "LayersMaterialIcon"
    };

    /// <summary>Returns true when <paramref name="resourceKey"/> identifies a filled 24x24 Material Symbol geometry.</summary>
    internal static bool PreferMaterial {get;set;}
    internal static string PreferredKey(string key)
    {
        if(!PreferMaterial||IsMaterialSymbol(key)||!key.EndsWith("Icon",StringComparison.Ordinal))return key;
        var name=key[..^4] switch {
            "Calculator"=>"Calculate","FileText"=>"Description","SkipBack"=>"SkipPrevious",
            "SkipForward"=>"SkipNext","Paint"=>"Palette","Music"=>"MusicNote","Activity"=>"Equalizer",
            "Launcher"=>"Apps","AppWindow"=>"Apps","Reload"=>"Refresh","Minus"=>"Remove","Plus"=>"Add",
            "PanelRight"=>"ViewSidebar",var other=>other
        };
        var candidate=name switch{"MusicNote"=>"MusicNoteIcon","Sparkles"=>"SparklesGlassIcon",_=>name+"MaterialIcon"};
        return MaterialSymbolKeys.Contains(candidate)?candidate:key;
    }
    internal static bool IsMaterialSymbol(string? resourceKey) =>
        !string.IsNullOrWhiteSpace(resourceKey) && MaterialSymbolKeys.Contains(resourceKey);

    /// <summary>Resolves a Material Symbol short name or resource key to its registered <c>MaterialSymbols.xaml</c> key.</summary>
    internal static string KeyForMaterial(string? nameOrKey, string fallbackKey = "SettingsMaterialIcon")
    {
        if (string.IsNullOrWhiteSpace(nameOrKey))
            return fallbackKey;
        if (MaterialSymbolKeys.Contains(nameOrKey))
            return nameOrKey;
        return MaterialNameKeys.TryGetValue(nameOrKey, out var key) ? key : fallbackKey;
    }

    /// <summary>Resolves a storage category or <see cref="HitKinds"/> identifier to a Material Symbol key for OpenMoji-style category badges.</summary>
    internal static string KeyForCategoryMaterial(string? category) => category switch
    {
        "Programs" or HitKinds.App => "AppsMaterialIcon",
        "Development" => "CodeMaterialIcon",
        "Images" => "ImageMaterialIcon",
        "Video" => "VideoMaterialIcon",
        "Documents" => "DescriptionMaterialIcon",
        "Audio" => "MusicNoteIcon",
        "Data" => "DatabaseMaterialIcon",
        "Archives" or HitKinds.Folder => "FolderMaterialIcon",
        "Caches" => "LayersMaterialIcon",
        "Trash" => "TrashMaterialIcon",
        "Scout" => "InfoMaterialIcon",
        "Free" => "HardDriveMaterialIcon",
        HitKinds.File => "FileMaterialIcon",
        HitKinds.Web => "GlobeMaterialIcon",
        HitKinds.Semantic => "SparklesGlassIcon",
        HitKinds.Calculator => "CalculateMaterialIcon",
        HitKinds.Command => "TerminalMaterialIcon",
        _ => "SettingsMaterialIcon"
    };

    /// <summary>Returns an OpenMoji-inspired flat vector accent color for a category badge.</summary>
    internal static Color CategoryAccentColor(string? category) => category switch
    {
        "Programs" or HitKinds.App => Color.FromRgb(0x61, 0xB2, 0xE4),
        "Development" or HitKinds.Command => Color.FromRgb(0x9B, 0x9B, 0x9A),
        "Images" => Color.FromRgb(0xEA, 0x5A, 0x47),
        "Video" => Color.FromRgb(0xB3, 0x99, 0xC8),
        "Documents" or HitKinds.File => Color.FromRgb(0x92, 0xD3, 0xF5),
        "Audio" => Color.FromRgb(0xF4, 0xAA, 0x41),
        "Data" => Color.FromRgb(0x5C, 0x9E, 0x31),
        "Archives" or HitKinds.Folder => Color.FromRgb(0xFC, 0xEA, 0x2B),
        "Caches" => Color.FromRgb(0xA5, 0x79, 0x39),
        "Trash" => Color.FromRgb(0xD2, 0x2F, 0x27),
        "Scout" or HitKinds.Semantic => Color.FromRgb(0x89, 0x67, 0xAA),
        "Free" => Color.FromRgb(0xB1, 0xCC, 0x33),
        HitKinds.Web => Color.FromRgb(0x61, 0xB2, 0xE4),
        HitKinds.Calculator => Color.FromRgb(0xF1, 0xB3, 0x1C),
        _ => Color.FromRgb(0x42, 0x9C, 0xFF)
    };

    /// <summary>Resolves a semantic icon key or legacy glyph code to a resource key.</summary>
    internal static string KeyForGlyph(string? iconKeyOrGlyph, string fallbackKey = "FileIcon")
    {
        if (string.IsNullOrWhiteSpace(iconKeyOrGlyph))
            return fallbackKey;
        if (iconKeyOrGlyph.EndsWith("Icon", StringComparison.Ordinal))
            return iconKeyOrGlyph;
        return GlyphKeys.TryGetValue(iconKeyOrGlyph, out var key) ? key : fallbackKey;
    }

    /// <summary>Resolves a <see cref="HitKind"/> to its vector icon resource key.</summary>
    internal static string KeyForHitKind(string? hitKind) => hitKind switch
    {
        HitKinds.Folder => "FolderIcon",
        HitKinds.File => "FileIcon",
        HitKinds.Web => "GlobeIcon",
        HitKinds.Semantic => "SparklesIcon",
        HitKinds.Calculator => "CalculatorIcon",
        HitKinds.App => "AppsIcon",
        HitKinds.Command => "TerminalIcon",
        _ => "FileIcon"
    };

    /// <summary>Resolves a command identifier (including volume-*, brightness-*, win:*, scout-pref-*) to its icon key.</summary>
    internal static string KeyForCommandId(string? commandId, string? fallbackGlyph = null)
    {
        if (string.IsNullOrWhiteSpace(commandId))
            return KeyForGlyph(fallbackGlyph, "LauncherIcon");
        if (CommandIdKeys.TryGetValue(commandId, out var direct))
            return direct;
        if (commandId.StartsWith("volume-", StringComparison.Ordinal))
            return "VolumeIcon";
        if (commandId.StartsWith("brightness-", StringComparison.Ordinal))
            return "BrightnessIcon";
        if (commandId.StartsWith("win:", StringComparison.Ordinal))
            return KeyForWindowsSetting(commandId[4..]);
        if (commandId.StartsWith("scout-pref-", StringComparison.Ordinal))
            return KeyForPreference(commandId);
        return KeyForGlyph(fallbackGlyph, "LauncherIcon");
    }

    /// <summary>Resolves a <see cref="CommandSpec"/> to its active icon resource key.</summary>
    internal static string KeyForCommand(CommandSpec command) =>
        KeyForCommandId(command.Id, command.Glyph);

    /// <summary>Resolves a search <see cref="Hit"/> and optional <see cref="CommandSpec"/> to its icon resource key.</summary>
    internal static string KeyForHit(Hit hit, CommandSpec? command = null) =>
        command is not null ? KeyForCommand(command) : KeyForHitKind(hit.Kind);

    /// <summary>Resolves a storage map category key from <c>StorageView</c> to its icon resource key.</summary>
    internal static string KeyForStorageCategory(string? category) => category switch
    {
        "Programs" => "AppsIcon",
        "Development" => "CodeIcon",
        "Images" => "ImageIcon",
        "Video" => "VideoIcon",
        "Documents" => "FileIcon",
        "Audio" => "MusicIcon",
        "Data" => "DatabaseIcon",
        "Archives" => "FolderIcon",
        "Caches" => "LayersIcon",
        "Trash" => "TrashIcon",
        "Scout" => "InfoIcon",
        "Free" => "HardDriveIcon",
        _ => "SettingsIcon"
    };

    /// <summary>Looks up a <see cref="Geometry"/> in <see cref="Application.Current"/> resources,
    /// accepting either a semantic key or a legacy glyph code, with safe fallback.</summary>
    internal static Geometry Resolve(string? iconKeyOrGlyph, string fallbackKey = "LauncherIcon")
    {
        var key = KeyForGlyph(iconKeyOrGlyph, fallbackKey);
        return FindGeometry(key) ?? FindGeometry(fallbackKey) ?? FindGeometry("LauncherIcon") ?? FindGeometry("FileIcon") ?? Geometry.Empty;
    }

    /// <summary>Looks up the <see cref="Geometry"/> for a result hit and optional command.</summary>
    internal static Geometry Resolve(Hit hit, CommandSpec? command = null) =>
        Resolve(KeyForHit(hit, command), KeyForHitKind(hit.Kind));

    /// <summary>Looks up the <see cref="Geometry"/> for a <see cref="CommandSpec"/>.</summary>
    internal static Geometry ResolveCommand(CommandSpec command) =>
        Resolve(KeyForCommand(command), "LauncherIcon");

    /// <summary>Looks up the <see cref="Geometry"/> for a storage category.</summary>
    internal static Geometry ResolveStorageCategory(string? category) =>
        Resolve(KeyForStorageCategory(category), "FileIcon");

    /// <summary>Creates a vector WPF <see cref="System.Windows.Shapes.Path"/> bound to the active icon pack and theme brush.
    /// Stroke-based Lucide/Tabler icons use <c>Stroke</c>; filled Material Symbols automatically use <c>Fill</c>.</summary>
    internal static System.Windows.Shapes.Path CreateIcon(
        string? iconKeyOrGlyph,
        double size = 16,
        string brushKey = "Ink",
        double strokeThickness = 1.65,
        string fallbackKey = "LauncherIcon")
    {
        var key = KeyForGlyph(iconKeyOrGlyph, fallbackKey);
        if (FindGeometry(key) is null)
            key = FindGeometry(fallbackKey) is not null ? fallbackKey : "LauncherIcon";
        key=PreferredKey(key);
        var filled = IsMaterialSymbol(key);
        var path = new System.Windows.Shapes.Path
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            StrokeThickness = filled ? 0 : strokeThickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false
        };
        path.SetResourceReference(System.Windows.Shapes.Path.DataProperty, key);
        path.SetResourceReference(
            filled ? System.Windows.Shapes.Shape.FillProperty : System.Windows.Shapes.Shape.StrokeProperty,
            brushKey);
        return path;
    }

    /// <summary>Creates a 24x24-aligned filled Material Symbol inside a <see cref="Viewbox"/>.</summary>
    internal static Viewbox CreateMaterialIcon(
        string? nameOrKey,
        double size = 16,
        string brushKey = "Ink",
        string fallbackKey = "SettingsMaterialIcon")
    {
        var key = KeyForMaterial(nameOrKey, fallbackKey);
        if (FindGeometry(key) is null)
            key = FindGeometry(fallbackKey) is not null ? fallbackKey : "SettingsMaterialIcon";
        var path = new System.Windows.Shapes.Path { IsHitTestVisible = false };
        path.SetResourceReference(System.Windows.Shapes.Path.DataProperty, key);
        path.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brushKey);
        var canvas = new Canvas { Width = 24, Height = 24, IsHitTestVisible = false };
        canvas.Children.Add(path);
        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
            Child = canvas
        };
    }

    /// <summary>Creates an OpenMoji-style flat vector category badge using a Material Symbol glyph.</summary>
    internal static Border CreateCategoryBadge(string? category, double size = 24, double glyphSize = 14)
    {
        var key = KeyForCategoryMaterial(category);
        var accent = CategoryAccentColor(category);
        var highContrast = SystemParameters.HighContrast;
        var bg = highContrast
            ? SystemColors.WindowBrush
            : new SolidColorBrush(Color.FromArgb(0x2E, accent.R, accent.G, accent.B));
        var border = highContrast
            ? SystemColors.WindowTextBrush
            : new SolidColorBrush(Color.FromArgb(0x66, accent.R, accent.G, accent.B));
        var icon = CreateMaterialIcon(key, glyphSize, highContrast ? "Ink" : "Ink");
        if (!highContrast && icon.Child is Canvas canvas && canvas.Children[0] is System.Windows.Shapes.Path path)
        {
            var fg = new SolidColorBrush(accent);
            fg.Freeze();
            path.Fill = fg;
        }
        if (bg is SolidColorBrush b && !b.IsFrozen) b.Freeze();
        if (border is SolidColorBrush br && !br.IsFrozen) br.Freeze();
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(Math.Max(4, size * 0.28)),
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
            Child = icon
        };
    }

    static Geometry? FindGeometry(string key)
    {
        if (Application.Current is not { } app)
            return null;
        return app.TryFindResource(key) as Geometry;
    }

    static string KeyForWindowsSetting(string id) => id switch
    {
        "visual" or "colors" or "background" or "themes" or "contrast" => "PaintIcon",
        "taskbar" or "start" or "multitasking" => "AppWindowIcon",
        "lockscreen" or "signin" or "accounts" or "users" => "LockIcon",
        "fonts" or "textsize" => "TypeIcon",
        "display" or "display-resolution" or "display-scale" => "MonitorIcon",
        "display-brightness" => "BrightnessIcon",
        "sound" or "sound-output" => "VolumeIcon",
        "sound-input" or "microphone" => "MicIcon",
        "power" or "energysaver" => "BatteryIcon",
        "storage" => "HardDriveIcon",
        "network" or "network-advanced" or "network-properties" or "wifi" or "wifi-random" or "ethernet" or "airplane" or "vpn" or "proxy" => "WifiIcon",
        "hotspot" => "HotspotIcon",
        "bluetooth" => "BluetoothIcon",
        "apps" or "defaultapps" => "AppsIcon",
        "startup" => "StartupIcon",
        "date" or "language" => "LanguageIcon",
        "camera" => "VideoIcon",
        "location" => "GlobeIcon",
        "security" => "ShieldIcon",
        "update" => "UpdateIcon",
        "recovery" => "ReloadIcon",
        "magnifier" => "SearchIcon",
        "keyboard" => "KeyboardIcon",
        "clipboard" => "ClipboardIcon",
        "about" => "InfoIcon",
        _ => "SettingsIcon"
    };

    static string KeyForPreference(string id) => id switch
    {
        "scout-pref-tema" => "SunMoonIcon",
        "scout-pref-transparencia" or "scout-pref-color-de-scout" => "PaintIcon",
        "scout-pref-oscurecimiento" => "BrightnessIcon",
        "scout-pref-tipografia" => "TypeIcon",
        "scout-pref-movimiento" => "PlayIcon",
        "scout-pref-idioma-de-la-interfaz" => "GlobeIcon",
        "scout-pref-idioma-del-texto-en-imagenes" => "LanguageIcon",
        "scout-pref-actualizaciones" or "scout-pref-buscar-actualizaciones" => "UpdateIcon",
        "scout-pref-monitor-de-apertura" or "scout-pref-dispositivo-del-motor-nativo" => "MonitorIcon",
        "scout-pref-tecla-windows" => "CommandIcon",
        "scout-pref-atajo-alternativo" => "KeyboardIcon",
        "scout-pref-inicio-automatico" => "StartupIcon",
        "scout-pref-nucleo-de-indexacion-ntfs" or "scout-pref-alcance-del-siguiente-plan" or "scout-pref-ejecutable-nativo" or "scout-pref-modelo-nativo" => "FolderIcon",
        "scout-pref-barra-compacta" => "SearchIcon",
        "scout-pref-favoritos-automaticos" or "scout-pref-recordar-mis-elecciones-de-busqueda" or "scout-pref-mascota-de-scout" => "StarIcon",
        "scout-pref-preferencias-de-busqueda-locales" => "CloseIcon",
        "scout-pref-desplazamiento-suavizado" or "scout-pref-iconos-de-controles" => "SlidersIcon",
        "scout-pref-busqueda-por-significado" => "SparklesIcon",
        "scout-pref-leer-texto-de-imagenes" or "scout-pref-ocr-selectivo-de-paginas-pdf" or "scout-pref-contenido-multimedia" => "ImageIcon",
        "scout-pref-transcribir-audio" => "MicIcon",
        "scout-pref-lo-ultimo-que-abriste" => "FolderIcon",
        "scout-pref-motor" or "scout-pref-procesamiento" or "scout-pref-rutas-efectivas-del-motor" => "CpuIcon",
        _ => "SettingsIcon"
    };
}
