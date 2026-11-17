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
/// <summary>A launcher command. <see cref="Title"/> and <see cref="Detail"/> are the Spanish catalog texts (also
/// the search title); <see cref="TitleText"/> and <see cref="DetailText"/> are their UI strings when the command has them.</summary>
public sealed record CommandSpec(string Id,string Title,string Category,string Glyph,string Detail,string Aliases="",bool Confirm=false)
{
    public CommandSpec(string Id,UiString Title,string Category,string Glyph,UiString Detail,string Aliases="",bool Confirm=false)
        :this(Id,Title.Spanish,Category,Glyph,Detail.Spanish,Aliases,Confirm){TitleText=Title;DetailText=Detail;}
    public UiString? TitleText {get;init;}
    public UiString? DetailText {get;init;}
}
public static class CommandCatalog
{
    public static IReadOnlyList<CommandSpec> All { get; }=Build();
    static List<CommandSpec> Build()
    {
        var list=new List<CommandSpec> {
            new("lock",UiStrings.CommandLockTitle,CommandCategories.Session,"\uE72E",UiStrings.CommandLockDetail,"lock workstation"),
            new("restart",UiStrings.CommandRestartTitle,CommandCategories.Power,"\uE777",UiStrings.CommandRestartDetail,"restart reboot",true),
            new("shutdown",UiStrings.CommandShutdownTitle,CommandCategories.Power,"\uE7E8",UiStrings.CommandShutdownDetail,"shutdown power off",true),
            new("sleep",UiStrings.CommandSleepTitle,CommandCategories.Power,"\uE708",UiStrings.CommandSleepDetail,"sleep suspend",true),
            new("hibernate",UiStrings.CommandHibernateTitle,CommandCategories.Power,"\uE708",UiStrings.CommandHibernateDetail,"hibernate",true),
            new("signout",UiStrings.CommandSignoutTitle,CommandCategories.Session,"\uE748",UiStrings.CommandSignoutDetail,"sign out log out",true),
            new("desktop",UiStrings.CommandDesktopTitle,CommandCategories.Windows,"\uE8A7",UiStrings.CommandDesktopDetail,"show desktop"),
            new("close-active",UiStrings.CommandCloseActiveTitle,CommandCategories.Windows,"\uE8BB",UiStrings.CommandCloseActiveDetail,"quit active app close application",true),
            new("close-all",UiStrings.CommandCloseAllTitle,CommandCategories.Windows,"\uE8BB",UiStrings.CommandCloseAllDetail,"quit all apps",true),
            new("close-others",UiStrings.CommandCloseOthersTitle,CommandCategories.Windows,"\uE8BB",UiStrings.CommandCloseOthersDetail,"quit all apps except frontmost",true),
            new("mute",UiStrings.CommandMuteTitle,CommandCategories.Audio,"\uE74F",UiStrings.CommandMuteDetail,"mute unmute sound"),
            new("volume-up",UiStrings.CommandVolumeUpTitle,CommandCategories.Audio,"\uE767",UiStrings.CommandVolumeUpDetail,"volume up sound"),
            new("volume-down",UiStrings.CommandVolumeDownTitle,CommandCategories.Audio,"\uE767",UiStrings.CommandVolumeDownDetail,"volume down sound"),
            new("play-pause",UiStrings.CommandPlayPauseTitle,CommandCategories.Media,"\uE768",UiStrings.CommandPlayPauseDetail,"toggle play pause media"),
            new("media-next",UiStrings.CommandMediaNextTitle,CommandCategories.Media,"\uE893",UiStrings.CommandMediaNextDetail,"next track"),
            new("media-prev",UiStrings.CommandMediaPrevTitle,CommandCategories.Media,"\uE892",UiStrings.CommandMediaPrevDetail,"previous track"),
            new("clipboard-clear",UiStrings.CommandClipboardClearTitle,CommandCategories.Utilities,"\uE77F",UiStrings.CommandClipboardClearDetail,"clear clipboard",true),
            new("recycle-empty",UiStrings.CommandRecycleEmptyTitle,CommandCategories.Utilities,"\uE74D",UiStrings.CommandRecycleEmptyDetail,"empty recycle bin"),
            new("settings",UiStrings.CommandSettingsTitle,CommandCategories.Settings,"\uE713",UiStrings.CommandSettingsDetail,"settings"),
            new("settings-sound",UiStrings.CommandSettingsSoundTitle,CommandCategories.Settings,"\uE767",UiStrings.CommandSettingsSoundDetail,"sound settings"),
            new("settings-display",UiStrings.CommandSettingsDisplayTitle,CommandCategories.Settings,"\uE7F4",UiStrings.CommandSettingsDisplayDetail,"display settings"),
            new("settings-wifi",UiStrings.CommandSettingsWifiTitle,CommandCategories.Settings,"\uE701",UiStrings.CommandSettingsWifiDetail,"wifi network"),
            new("settings-bluetooth",UiStrings.CommandSettingsBluetoothTitle,CommandCategories.Settings,"\uE702",UiStrings.CommandSettingsBluetoothDetail,"bluetooth"),
            new("settings-power",UiStrings.CommandSettingsPowerTitle,CommandCategories.Settings,"\uE7E8",UiStrings.CommandSettingsPowerDetail,"battery power settings"),
            new("settings-apps",UiStrings.CommandSettingsAppsTitle,CommandCategories.Settings,"\uE71D",UiStrings.CommandSettingsAppsDetail,"installed apps uninstall"),
            new("taskmgr",UiStrings.CommandTaskmgrTitle,CommandCategories.Tools,"\uE9D9",UiStrings.CommandTaskmgrDetail,"task manager"),
            new("explorer",UiStrings.CommandExplorerTitle,CommandCategories.Tools,"\uE8B7",UiStrings.CommandExplorerDetail,"file explorer"),
            new("terminal",UiStrings.CommandTerminalTitle,CommandCategories.Tools,"\uE756",UiStrings.CommandTerminalDetail,"terminal powershell"),
            new("screenshot",UiStrings.CommandScreenshotTitle,CommandCategories.Tools,"\uE8A7",UiStrings.CommandScreenshotDetail,"screenshot snip captura de pantalla capturar pantalla herramienta recortes"),
            new("downloads",UiStrings.CommandDownloadsTitle,CommandCategories.Folders,"\uE896",UiStrings.CommandDownloadsDetail,"downloads"),
            new("documents",UiStrings.CommandDocumentsTitle,CommandCategories.Folders,"\uE8A5",UiStrings.CommandDocumentsDetail,"documents"),
            new("desktop-folder",UiStrings.CommandDesktopFolderTitle,CommandCategories.Folders,"\uE8B7",UiStrings.CommandDesktopFolderDetail,"desktop folder"),
            new("scout-folders",UiStrings.CommandScoutFoldersTitle,CommandCategories.Scout,"\uE8B7",UiStrings.CommandScoutFoldersDetail,"projects index folders carpetas proyectos scout"),
            new("scout-index",UiStrings.CommandScoutIndexTitle,CommandCategories.Scout,"\uE72C",UiStrings.CommandScoutIndexDetail,"refresh index actualizar indice scout"),
            new("scout-pause",UiStrings.CommandScoutPauseTitle,CommandCategories.Scout,"\uE769",UiStrings.CommandScoutPauseDetail,"pause indexing pausar indice indexacion scout"),
            new("scout-exit",UiStrings.CommandScoutExitTitle,CommandCategories.Scout,"\uE8BB",UiStrings.CommandScoutExitDetail,"quit scout exit",true)
        };
        foreach(var percent in new[]{0,25,50,75,100})
            list.Add(new($"volume-{percent}",ScoutLocalization.Get(UiStrings.CommandVolumeAt,"es-MX",percent),CommandCategories.Audio,"\uE767",UiStrings.CommandVolumeDetail.Spanish,$"set volume {percent}"){DetailText=UiStrings.CommandVolumeDetail});
        foreach(var percent in new[]{25,50,75,100})
            list.Add(new($"brightness-{percent}",ScoutLocalization.Get(UiStrings.CommandBrightnessAt,"es-MX",percent),CommandCategories.Screen,"\uE706",UiStrings.CommandBrightnessDetail.Spanish,$"brightness {percent}"){DetailText=UiStrings.CommandBrightnessDetail});
        list.AddRange(WindowsSystemCommands.Commands);
        list.AddRange(SettingsCatalog.Commands);
        list.AddRange(ScoutActions.All);
        list.AddRange(ScoutPreferenceCatalog.All.Select(entry=>entry.Command));
        return list.Select(c=>c with{Aliases=c.Aliases+" "+ActionLanguageCatalog.Aliases(c.Id)+" "+CommandLocalization.Title(c,"en-US")}).ToList();
    }
}
