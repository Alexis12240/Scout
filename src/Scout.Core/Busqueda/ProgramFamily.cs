using System;
using System.Collections.Generic;
namespace Scout.Core;

/// <summary>
/// Which processes are one and the same program. A browser records from one process and plays from another, and a call made with web
/// pages, such as those of Teams or WhatsApp, plays from a process of Windows that hangs from the program.
/// </summary>
public static class ProgramFamily
{
    const string WebPages="msedgewebview2.exe";
    /// <summary>These keep the microphone all day to clean it, mix it or record, without anybody talking to them: with them the music would always be low.</summary>
    static readonly HashSet<string> always=new(StringComparer.OrdinalIgnoreCase)
    {
        "NVIDIA Broadcast.exe","NVIDIA Broadcast UI.exe","nvcontainer.exe","NVIDIA Overlay.exe","krisp.exe","Voicemod.exe","VoicemodDesktop.exe","VoicemodV3.exe",
        "voicemeeter.exe","voicemeeter8.exe","voicemeeter8x64.exe","voicemeeterpro.exe","voicemeeterpro_x64.exe","voicemeeter_x64.exe","WaveLink.exe","Elgato.WaveLink.exe",
        "SteelSeriesSonar.exe","SteelSeriesEngine.exe","obs64.exe","obs32.exe","Streamlabs OBS.exe","Streamlabs Desktop.exe","audiodg.exe","svchost.exe","GameBar.exe","GameBarFTServer.exe","Overwolf.exe","Medal.exe"
    };
    public static bool AlwaysListens(string? name)=>name is not null&&always.Contains(name);

    /// <summary>Whether what Windows says is playing belongs to that program: «Chrome» to chrome.exe, «MSEdge» to msedge.exe.
    /// The web pages inside other programs all give the same name, so they are nobody's, except for Scout: there they are most likely its own.</summary>
    public static bool IsMediaOf(string appId,string program)
    {
        string name=program.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)?program[..^4]:program;
        if(appId.Contains("webview",StringComparison.OrdinalIgnoreCase))return Same("Scout",name);
        if(name.Length<3)return false;
        return appId.Contains(name,StringComparison.OrdinalIgnoreCase)||Same("firefox",name)&&appId.StartsWith("308046B0AF4A39CB",StringComparison.OrdinalIgnoreCase);
        static bool Same(string one,string other)=>string.Equals(one,other,StringComparison.OrdinalIgnoreCase);
    }

    /// <param name="process">The parent and the file name of a process, or null when it is gone.</param>
    public static int Root(int id,Func<int,(int Parent,string Name)?> process)
    {
        int root=id;
        for(int depth=0;depth<32;depth++)
        {
            if(process(root) is not {} own||own.Parent<=4||own.Parent==root||process(own.Parent) is not {} parent)return root;
            // Up to the program that opened the web pages, or to the first process of the same program.
            if(!Same(own.Name,WebPages)&&!Same(own.Name,parent.Name))return root;
            root=own.Parent;
        }
        return root;
        static bool Same(string one,string other)=>string.Equals(one,other,StringComparison.OrdinalIgnoreCase);
    }
}
