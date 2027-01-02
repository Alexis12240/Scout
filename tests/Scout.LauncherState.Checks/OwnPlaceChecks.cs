using Scout;
using Scout.Core;

/// <summary>What is of Scout, asked for by its name: what opens it, what only suggests it and what is still a search. A new way of saying it goes here first.</summary>
static class OwnPlaceChecks
{
    internal static void Run(Action<bool,string> check)
    {
        foreach(var (command,said) in new (string,string[])[]
        {
            ("scout-storage",["abre el almacenamiento","muéstrame el almacenamiento","quiero que me muestres el almacenamiento","Scout, enséñame el almacenamiento","ver almacenamiento","abre el almacenamiento de Scout","almacenamiento de Scout","ve al almacenamiento",
                "muéstrame qué ocupa espacio","muéstrame el almacenamiento de mi laptop","ajustes de almacenamiento","show me the storage","¿puedes abrir el almacenamiento, por favor?"]),
            ("scout-models",["abre los modelos","muéstrame los modelos","quiero ver los modelos","que me muestre los modelos","tus modelos","los modelos de Scout","modelos que usas en Scout","abre la sección de modelos","ajustes de modelos","descargar modelos","show me the models"]),
            ("scout-preferences",["abre ajustes","abre los ajustes","abre tus ajustes","muéstrame tus ajustes","llévame a los ajustes de Scout","tu configuración","abre la configuración de Scout","ajustes de Scout","abre las preferencias","Scout ajustes"]),
            ("scout-voice",["ajustes de voz","abre los ajustes de voz","configuración de voz","ajustes de dictado","¿dónde cambio la voz?","configura el dictado"]),
            ("scout-widget-settings",["ajustes de widgets","abre los ajustes de los widgets"]),("scout-search-settings",["ajustes de búsqueda","la configuración del buscador"]),
            ("scout-appearance",["abre la apariencia","ajustes de apariencia","cambia el aspecto","tu apariencia"]),("scout-identity",["cambia la mascota","tu mascota"]),
            ("scout-status",["muéstrame tu estado","abre el estado de Scout"]),("scout-favorites",["muéstrame mis favoritos"]),("scout-folders",["tus carpetas","carpetas de Scout"]),("scout-updates",["ver actualizaciones"]),
            ("win:storage",["almacenamiento de Windows","abre el almacenamiento de Windows","muéstrame el almacenamiento de windows"]),("settings",["abre los ajustes de Windows"]),("win:update",["abre las actualizaciones de Windows"])
        })
            foreach(string text in said)
            {
                var asked=WidgetOrders.Parse(text);
                check(asked is {Order:WidgetOrder.Command,Whole:true,Firm:true}&&asked.Value==command,$"own place: «{text}» opens {command} ({asked})");
                check(!LauncherQueryPlan.Resolve(text,SearchModes.All).Documents,$"own place: «{text}» does not look for files");
                check(First(text)==command,$"own place: «{text}» has it first in the bar ({First(text)})");
            }
        foreach(string text in new[]{"widgets","abre los widgets","muéstrame tus widgets","que me abra widgets"})check(WidgetOrders.Parse(text)?.Order==WidgetOrder.Widgets&&First(text)=="scout-widgets",$"own place: «{text}» opens the widgets");

        // The name alone may also be a file: the place goes first and the files stay below.
        foreach(var (text,command) in new[]{("almacenamiento","scout-storage"),("modelos","scout-models"),("Modelos de voz","scout-models"),("ajustes","scout-preferences"),("voz","scout-voice"),("apariencia","scout-appearance"),("favoritos","scout-favorites"),
            ("busca los ajustes","scout-preferences"),("¿dónde están los modelos?","scout-models"),("actualizaciones","scout-updates"),("diagnóstico","scout-status")})
        {
            check(WidgetOrders.Parse(text) is {Order:WidgetOrder.Command,Firm:false} asked&&asked.Value==command&&First(text)==command,$"own place: «{text}» suggests {command} ({WidgetOrders.Parse(text)}, {First(text)})");
            check(LauncherQueryPlan.Resolve(text,SearchModes.All).Documents,$"own place: «{text}» still finds files");
        }
        foreach(var (text,command) in new[]{("almac","scout-storage"),("almacenam","scout-storage"),("ajus","scout-preferences"),("model","scout-models"),("modelo","scout-models"),("aparien","scout-appearance"),("widg","scout-widgets")})
            check(First(text)==command&&WidgetOrders.Parse(text) is null,$"own place: half written, «{text}» offers {command} ({First(text)})");
        foreach(var (text,first,second) in new[]{("almacenamiento","scout-storage","win:storage"),("almac","scout-storage","win:storage"),("almacenamiento de windows","win:storage","scout-storage"),("ajustes","scout-preferences","settings"),("abre la configuración","settings","scout-preferences"),("configuración","settings","scout-preferences")})
            check(Rows(text) is [var one,var two,..]&&one==first&&two==second,$"own place: «{text}» has the other one just below ({string.Join(",",Rows(text).Take(3))})");

        foreach(string text in new[]{"factura modelos 2024","modelos 2025.xlsx","modelo de contrato","almacenamiento en la nube","almacén","ajustes de sonido","ajustes de wifi","ajustes de pantalla","carpetas","estado","estado de cuenta","opciones","motor","buscar","la voz de Juan","voz de mamá",
            "abre Modelos 2024","abre motor","tema","descargar voz","borra los modelos","no abras los modelos","ajuste de cuentas","mascota perdida","apariencia de Word","windows","abre","ver","scout","dictado de inglés","favoritos de Chrome"})
            check(WidgetOrders.Parse(text) is not {Order:WidgetOrder.Command or WidgetOrder.Widgets} other||!other.Value!.StartsWith("scout",StringComparison.Ordinal),$"own place: «{text}» is not one ({WidgetOrders.Parse(text)})");
        check(First("ajustes de sonido")=="win:sound"&&First("abre bluetooth")=="win:bluetooth","own place: what only Windows has still opens it");
        foreach(string id in new[]{ScoutPlaces.Models,ScoutPlaces.Voice,ScoutPlaces.Search,ScoutPlaces.WidgetSettings,ScoutPlaces.Storage,ScoutPlaces.Widgets,ScoutPlaces.Preferences,ScoutPlaces.WindowsStorage,ScoutPlaces.WindowsSettings,ScoutPlaces.WindowsUpdate,"scout-pref-atajo-alternativo"})
            check(CommandCatalog.All.Any(command=>command.Id==id),"own place: the command exists: "+id);

        static IReadOnlyList<string> Rows(string text)
        {
            var plan=LauncherQueryPlan.Resolve(text,SearchModes.All);
            return LauncherSelection.Commands(plan.Query,plan.Mode,plan.SettingsQuery,new(false,false,false,false,false,false,SemanticModes.Balanced),new Dictionary<string,int>()).Select(command=>command.Id).ToArray();
        }
        static string? First(string text)=>Rows(text).FirstOrDefault();
    }
}
