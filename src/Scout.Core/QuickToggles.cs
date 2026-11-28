namespace Scout.Core;

/// <summary>Windows 11 quick-settings switches that Scout changes directly, the way the
/// Windows panel does, instead of opening a Settings page. Only settings Windows exposes
/// through a public interface are here; the rest stay as Settings shortcuts.</summary>
public static class QuickToggles
{
    public const string Wifi="toggle-wifi",Bluetooth="toggle-bluetooth",Hotspot="toggle-hotspot",Theme="toggle-theme",
        ProjectPc="project-pc",ProjectDuplicate="project-duplicate",ProjectExtend="project-extend",ProjectSecond="project-second",Cast="cast";
    /// <summary>Settings opened by Scout but whose current state it can still show.</summary>
    public const string EnergySaver="win:energysaver";

    public static IReadOnlyList<CommandSpec> Commands { get; }=[
        new(Wifi,UiStrings.CommandToggleWifiTitle,CommandCategories.Network,"\uE701",UiStrings.CommandToggleDetail,"wifi wi-fi wireless inalambrica encender apagar activar desactivar on off"),
        new(Bluetooth,UiStrings.CommandToggleBluetoothTitle,CommandCategories.Devices,"\uE702",UiStrings.CommandToggleDetail,"bluetooth encender apagar activar desactivar on off"),
        new(Hotspot,UiStrings.CommandToggleHotspotTitle,CommandCategories.Network,"\uE704",UiStrings.CommandToggleDetail,"zona con cobertura inalambrica punto de acceso compartir internet mobile hotspot tethering encender apagar activar desactivar"),
        new(Theme,UiStrings.CommandToggleThemeTitle,CommandCategories.Personalization,"\uE790",UiStrings.CommandToggleThemeDetail,"tema oscuro claro modo oscuro modo claro dark light mode theme"),
        new(ProjectPc,UiStrings.CommandProjectPcTitle,CommandCategories.Screen,"\uE7F4",UiStrings.CommandProjectDetail,"proyectar project solo pantalla del pc pc screen only monitor"),
        new(ProjectDuplicate,UiStrings.CommandProjectDuplicateTitle,CommandCategories.Screen,"\uE7F4",UiStrings.CommandProjectDetail,"proyectar project duplicar duplicate clonar espejo mirror monitor pantalla"),
        new(ProjectExtend,UiStrings.CommandProjectExtendTitle,CommandCategories.Screen,"\uE7F4",UiStrings.CommandProjectDetail,"proyectar project extender extend monitor segunda pantalla"),
        new(ProjectSecond,UiStrings.CommandProjectSecondTitle,CommandCategories.Screen,"\uE7F4",UiStrings.CommandProjectDetail,"proyectar project solo segunda pantalla second screen only monitor externo"),
        new(Cast,UiStrings.CommandCastTitle,CommandCategories.Screen,"\uEC15",UiStrings.CommandCastDetail,"transmitir cast miracast pantalla inalambrica wireless display tv television")
    ];

    /// <summary>Rows that show the current on/off state of their setting.</summary>
    public static bool ShowsState(string id)=>id is Wifi or Bluetooth or Hotspot or Theme or EnergySaver;

    /// <summary>Commands represented as clickable boolean switches in launcher results.</summary>
    public static bool IsToggle(string id)=>id is Wifi or Bluetooth or Hotspot or Theme
        or "scout-pause" or "scout-resume" or "scout-semantic-start" or "scout-semantic-pause" or "scout-semantic-resume";

    /// <summary>Commands whose non-boolean state indicator is shown as a badge in launcher results.</summary>
    public static bool IsStateBadge(string id)=>id==EnergySaver||ProjectionArgument(id) is not null;

    /// <summary>Commands whose result belongs in their own row; Scout stays open.</summary>
    public static bool ReportsInRow(string id)=>id is Wifi or Bluetooth or Hotspot or Theme
        or ProjectPc or ProjectDuplicate or ProjectExtend or ProjectSecond;

    /// <summary>DisplaySwitch.exe argument for each Windows projection mode.</summary>
    public static string? ProjectionArgument(string id)=>id switch
    {
        ProjectPc=>"/internal",ProjectDuplicate=>"/clone",ProjectExtend=>"/extend",ProjectSecond=>"/external",_=>null
    };
}
