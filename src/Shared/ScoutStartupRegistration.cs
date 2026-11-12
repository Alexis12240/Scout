#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Scout.Shell;

internal enum StartupRegistrationAction { None, Write, Delete, Conflict }
internal sealed record StartupRegistrationPlan(StartupRegistrationAction Action,string Command);

// Shared source: the app and setup must agree on command identity. Ownership is
// the exact known executable AND profile, not merely a filename ending Scout.exe.
internal static class ScoutStartupRegistration
{
    internal static StartupRegistrationPlan Plan(object? existing,bool enabled,string executable,string? profile=null,
        bool ntfsAttempted=false,IEnumerable<string>? recognizedExecutables=null)
    {
        string command=CreateCommand(executable,profile,ntfsAttempted);
        if(existing is null)return new(enabled?StartupRegistrationAction.Write:StartupRegistrationAction.None,command);
        if(existing is not string entry||!IsOwnedCommand(entry,recognizedExecutables??new[]{executable},profile))
            return new(StartupRegistrationAction.Conflict,command);
        return new(enabled?StartupRegistrationAction.Write:StartupRegistrationAction.Delete,command);
    }

    internal static string CreateCommand(string executable,string? profile=null,bool ntfsAttempted=false)
        =>Quote(NormalizePath(executable))+" "+CreateArguments(profile,ntfsAttempted);
    internal static string CreateArguments(string? profile=null,bool ntfsAttempted=false)
    {
        var result=new StringBuilder();
        if(profile is not null)result.Append("--data-directory ").Append(Quote(NormalizePath(profile))).Append(' ');
        result.Append("--background");
        if(ntfsAttempted)result.Append(" --ntfs-preparation-attempted");
        return result.ToString();
    }

    internal static bool IsOwnedCommand(string command,IEnumerable<string> recognizedExecutables,string? profile=null)
    {
        if(!TryArguments(command,out var arguments)||arguments.Count==0)return false;
        try
        {
            string executable=NormalizePath(arguments[0]);bool known=false;
            foreach(string candidate in recognizedExecutables)
                if(string.Equals(executable,NormalizePath(candidate),StringComparison.OrdinalIgnoreCase)){known=true;break;}
            if(!known)return false;
            string? actualProfile=null;bool background=false,receipt=false,hasProfile=false;
            for(int i=1;i<arguments.Count;i++)
                switch(arguments[i])
                {
                    // Both flags are optional for older installer registrations.
                    // Duplicates and all other options remain outside our authority.
                    case "--background" when !background:background=true;break;
                    case "--ntfs-preparation-attempted" when !receipt:receipt=true;break;
                    case "--data-directory" when !hasProfile&&i+1<arguments.Count:
                        actualProfile=NormalizePath(arguments[++i]);hasProfile=true;break;
                    default:return false;
                }
            return profile is null?!hasProfile:hasProfile&&string.Equals(actualProfile,NormalizePath(profile),StringComparison.OrdinalIgnoreCase);
        }
        catch(Exception error)when(error is ArgumentException or NotSupportedException or PathTooLongException){return false;}
    }

    static string NormalizePath(string value)
    {
        if(string.IsNullOrWhiteSpace(value)||!Path.IsPathFullyQualified(value)||value.IndexOf('"')>=0)
            throw new ArgumentException("El inicio de Scout requiere rutas absolutas válidas.");
        foreach(char c in value)if(c<' ')throw new ArgumentException("El inicio de Scout no admite caracteres de control.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
    }

    static string Quote(string value)
    {
        // Windows consumes pairs of backslashes before a closing quote. Preserve
        // a custom profile at a drive/UNC root instead of swallowing that quote.
        int trailing=value.Length-value.TrimEnd('\\').Length;
        return "\""+value+new string('\\',trailing)+"\"";
    }

    static bool TryArguments(string command,out List<string> arguments)
    {
        arguments=new();
        if(string.IsNullOrWhiteSpace(command)||command.Length>32767)return false;
        foreach(char c in command)if(c<' '&&c!='\t')return false;
        int index=0;
        while(index<command.Length)
        {
            while(index<command.Length&&command[index] is ' ' or '\t')index++;
            if(index==command.Length)break;
            var word=new StringBuilder();bool quoted=false;
            while(index<command.Length)
            {
                char current=command[index];
                if(!quoted&&current is ' ' or '\t')break;
                if(current=='\\')
                {
                    int start=index;while(index<command.Length&&command[index]=='\\')index++;
                    int count=index-start;
                    if(index<command.Length&&command[index]=='"')
                    {
                        word.Append('\\',count/2);
                        if((count&1)!=0)word.Append('"');else quoted=!quoted;
                        index++;
                    }
                    else word.Append('\\',count);
                    continue;
                }
                if(current=='"')quoted=!quoted;else word.Append(current);
                index++;
            }
            if(quoted||arguments.Count>=8)return false;
            arguments.Add(word.ToString());
        }
        return arguments.Count>0;
    }
}
