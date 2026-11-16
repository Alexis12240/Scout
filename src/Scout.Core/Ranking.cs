using System.Globalization;
using System.Text;
namespace Scout.Core;
public static class Ranking
{
    public static string Normalize(string text)
    {
        if(System.Text.Ascii.IsValid(text))return text.ToLowerInvariant();
        var output=new StringBuilder();
        foreach(var c in text.Normalize(NormalizationForm.FormD))
            if(CharUnicodeInfo.GetUnicodeCategory(c)!=UnicodeCategory.NonSpacingMark)output.Append(char.ToLowerInvariant(c));
        return output.ToString().Normalize(NormalizationForm.FormC);
    }
    public static int Score(string title,string query,int uses=0,string aliases="")
    {
        var name=Normalize(title); var q=Normalize(query.Trim());
        var words=System.Text.RegularExpressions.Regex.Matches(name+" "+Normalize(aliases),@"[\p{L}\p{N}]+").Select(m=>m.Value).ToArray();
        var tokens=System.Text.RegularExpressions.Regex.Matches(q,@"[\p{L}\p{N}]+").Select(m=>m.Value).ToArray();
        int score;
        if(q.Length==0)score=100;
        else if(name==q)score=2000;
        else if(name.StartsWith(q))score=1400;
        else if(words.Any(w=>w.StartsWith(q,StringComparison.Ordinal)))score=1100;
        // Short input is a word prefix, never an arbitrary interior syllable:
        // "que" must not offer Bloquear equipo or VisualizeQueue.
        else if(tokens.Length==1&&q.Length>=4&&name.Contains(q))score=800;
        else if(tokens.Length>0&&tokens.All(t=>words.Any(w=>w.StartsWith(t,StringComparison.Ordinal))))score=500;
        else if(q.Length>=4&&tokens.Length==1&&words.Any(word=>FuzzyPrefix(word,q)))score=300;
        else return int.MinValue;
        score-=AuxiliaryPenalty(name);
        return score+Math.Min(uses,20)*8-Math.Min(title.Length,100);
    }
    static readonly string[] AuxiliaryNames=["activate ","deactivate ","uninstall","desinstalar","activation","documentation","release notes"];
    internal static int AuxiliaryPenalty(string normalizedTitle)=>AuxiliaryNames.Any(normalizedTitle.Contains)?650:0;
    static bool FuzzyPrefix(string word,string query)
    {
        if(word.Length<query.Length||word[0]!=query[0])return false;
        int at=1,gaps=0;for(int i=1;i<query.Length;i++){int next=word.IndexOf(query[i],at);if(next<0)return false;gaps+=next-at;if(gaps>3)return false;at=next+1;}return true;
    }

}
public sealed record CommandSpec(string Id,string Title,string Category,string Glyph,string Detail,string Aliases="",bool Confirm=false);
public static class CommandCatalog
{
    public static IReadOnlyList<CommandSpec> All { get; }=Build();
    static List<CommandSpec> Build()
    {
        var list=new List<CommandSpec> {
            new("lock","Bloquear equipo","Sesión","\uE72E","Bloquea tu sesión de Windows.","lock workstation"),
            new("restart","Reiniciar equipo","Energía","\uE777","Guarda tu trabajo antes de continuar.","restart reboot",true),
            new("shutdown","Apagar equipo","Energía","\uE7E8","Guarda tu trabajo antes de continuar.","shutdown power off",true),
            new("sleep","Suspender equipo","Energía","\uE708","Suspende según la configuración del equipo.","sleep suspend",true),
            new("hibernate","Hibernar equipo","Energía","\uE708","Requiere que Windows tenga habilitada la hibernación.","hibernate",true),
            new("signout","Cerrar sesión","Sesión","\uE748","Solicita cerrar la sesión actual sin forzar las apps.","sign out log out",true),
            new("desktop","Mostrar escritorio","Ventanas","\uE8A7","Alterna entre escritorio y ventanas.","show desktop"),
            new("close-active","Cerrar la app anterior","Ventanas","\uE8BB","Solicita cerrar la ventana que usabas antes de abrir Scout.","quit active app close application",true),
            new("close-all","Cerrar todas las apps","Ventanas","\uE8BB","Solicita cerrar las ventanas visibles. No termina procesos por la fuerza.","quit all apps",true),
            new("close-others","Cerrar apps excepto la anterior","Ventanas","\uE8BB","Conserva la ventana anterior y solicita cerrar las demás.","quit all apps except frontmost",true),
            new("mute","Silenciar / activar sonido","Audio","\uE74F","Alterna el silencio del dispositivo de salida predeterminado.","mute unmute sound"),
            new("volume-up","Subir volumen 10%","Audio","\uE767","Ajusta el volumen de salida.","volume up sound"),
            new("volume-down","Bajar volumen 10%","Audio","\uE767","Ajusta el volumen de salida.","volume down sound"),
            new("play-pause","Reproducir / pausar","Multimedia","\uE768","Envía la tecla multimedia de reproducción.","toggle play pause media"),
            new("media-next","Siguiente pista","Multimedia","\uE893","Envía la tecla multimedia de siguiente pista.","next track"),
            new("media-prev","Pista anterior","Multimedia","\uE892","Envía la tecla multimedia de pista anterior.","previous track"),
            new("clipboard-clear","Limpiar portapapeles","Utilidades","\uE77F","Borra el contenido actual del portapapeles.","clear clipboard",true),
            new("recycle-empty","Vaciar papelera","Utilidades","\uE74D","Windows muestra su confirmación de eliminación.","empty recycle bin"),
            new("settings","Configuración de Windows","Ajustes","\uE713","Abrir configuración.","settings"),
            new("settings-sound","Ajustes de sonido","Ajustes","\uE767","Dispositivos y audio.","sound settings"),
            new("settings-display","Ajustes de pantalla","Ajustes","\uE7F4","Resolución, escala y pantallas.","display settings"),
            new("settings-wifi","Ajustes de Wi-Fi","Ajustes","\uE701","Conexiones inalámbricas.","wifi network"),
            new("settings-bluetooth","Ajustes de Bluetooth","Ajustes","\uE702","Dispositivos Bluetooth.","bluetooth"),
            new("settings-power","Ajustes de energía","Ajustes","\uE7E8","Batería y energía.","battery power settings"),
            new("settings-apps","Aplicaciones instaladas","Ajustes","\uE71D","Administrar aplicaciones desde Windows.","installed apps uninstall"),
            new("taskmgr","Administrador de tareas","Herramientas","\uE9D9","Procesos y rendimiento.","task manager"),
            new("explorer","Explorador de archivos","Herramientas","\uE8B7","Abre el Explorador.","file explorer"),
            new("terminal","Abrir terminal","Herramientas","\uE756","Abre PowerShell 7 si está instalado; si falta, Windows PowerShell.","terminal powershell"),
            new("screenshot","Recorte de pantalla","Herramientas","\uE8A7","Abre la herramienta de recorte de Windows.","screenshot snip captura de pantalla capturar pantalla herramienta recortes"),
            new("downloads","Descargas","Carpetas","\uE896","Abrir carpeta Descargas.","downloads"),
            new("documents","Documentos","Carpetas","\uE8A5","Abrir carpeta Documentos.","documents"),
            new("desktop-folder","Carpeta Escritorio","Carpetas","\uE8B7","Abrir carpeta Escritorio.","desktop folder"),
            new("scout-folders","Carpetas de proyectos","Scout","\uE8B7","Elegir qué carpetas indexar.","projects index folders carpetas proyectos scout"),
            new("scout-index","Actualizar índice","Scout","\uE72C","Reanudar y revisar cambios.","refresh index actualizar indice scout"),
            new("scout-pause","Pausar indexación","Scout","\uE769","Pausa también las actualizaciones automáticas.","pause indexing pausar indice indexacion scout"),
            new("scout-exit","Salir de Scout","Scout","\uE8BB","Cierra Scout y libera el atajo.","quit scout exit",true)
        };
        foreach(var percent in new[]{0,25,50,75,100})
            list.Add(new($"volume-{percent}",$"Volumen al {percent}%","Audio","\uE767","Ajusta el volumen del dispositivo predeterminado.",$"set volume {percent}"));
        foreach(var percent in new[]{25,50,75,100})
            list.Add(new($"brightness-{percent}",$"Brillo al {percent}%","Pantalla","\uE706","Compatible con pantallas que expongan control de brillo WMI.",$"brightness {percent}"));
        list.AddRange(WindowsSystemCommands.Commands);
        list.AddRange(SettingsCatalog.Commands);
        list.AddRange(ScoutActions.All);
        list.AddRange(ScoutPreferenceCatalog.All.Select(entry=>entry.Command));
        return list.Select(c=>c with{Aliases=c.Aliases+" "+ActionLanguageCatalog.Aliases(c.Id)+" "+CommandLocalization.Title(c,"en-US")}).ToList();
    }
}
