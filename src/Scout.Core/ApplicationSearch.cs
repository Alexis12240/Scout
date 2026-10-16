namespace Scout.Core;

/// <summary>Local app names and common aliases. No model, disk or COM work while typing.</summary>
public static class ApplicationSearch
{
    static readonly (string Name,string[] Aliases)[] Known =
    [
        ("visual studio code", ["vs code", "vscode", "code"]),
        ("visual studio", ["vs", "visualstudio"]),
        ("powershell", ["pwsh", "power shell"]),
        ("windows terminal", ["wt", "terminal"]),
        ("command prompt", ["cmd", "simbolo del sistema"]),
        ("símbolo del sistema", ["cmd", "command prompt"]),
        ("google chrome", ["chrome"]),
        ("microsoft edge", ["edge"]),
        ("bloc de notas", ["notepad"])
    ];
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string,(string[] Words,string[] Aliases)> prepared=new(StringComparer.Ordinal);
    static (string[] Words,string[] Aliases) Prepare(string title)
    {
        var name=Words(title);if(name.StartsWith("microsoft ",StringComparison.Ordinal))name=name[10..];var aliases=new List<string>();
        foreach(var entry in Known)
        {
            var canonical=Words(entry.Name);if(canonical.StartsWith("microsoft ",StringComparison.Ordinal))canonical=canonical[10..];
            // VS Code is its own product: never inherit the IDE's "vs" alias alone.
            if(canonical=="visual studio"&&name.Contains("visual studio code",StringComparison.Ordinal))continue;
            if(name==canonical||name.StartsWith(canonical+" ",StringComparison.Ordinal)){aliases.Add(canonical);aliases.AddRange(entry.Aliases);}
        }
        var words=name.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        var initials=string.Concat(words.Where(w=>char.IsLetter(w[0])).Select(w=>w[0]));
        if(initials.Length>=2)aliases.Add(initials);
        return(words,aliases.ToArray());
    }
    public static int Score(string title,string query,int uses=0)
    {
        var app=prepared.GetOrAdd(title,Prepare);var q=LaunchSubject(Words(query));
        var score=Ranking.Score(title,q,uses,string.Join(' ',app.Aliases));
        if(q.Length>0&&app.Aliases.Contains(q,StringComparer.Ordinal))score=Math.Max(score,1700+Math.Min(uses,20)*8-Math.Min(title.Length,100)-Ranking.AuxiliaryPenalty(Ranking.Normalize(title)));
        // One insertion, omission, substitution or adjacent transposition in a word.
        // Keep this app-only so short commands and destructive actions stay precise.
        if(score==int.MinValue&&q.Length>=4&&!q.Contains(' ')&&app.Words.Any(w=>OneTypo(w,q)))score=250-Math.Min(title.Length,100);
        return score;
    }
    static string LaunchSubject(string query)
    {
        // Only explicit leading launch requests. Questions, negation and other
        // subjects remain intact; "no abras Edge" must not become "Edge".
        foreach(var prefix in new[]{"por favor abre ","por favor abrir ","quiero abrir ","quisiera abrir ","necesito abrir ","puedes abrir ","abre ","abrir ","inicia ","iniciar ","ejecuta ","ejecutar ","open ","launch "})
            if(query.StartsWith(prefix,StringComparison.Ordinal)&&query.Length>prefix.Length)return query[prefix.Length..];
        return query;
    }
    static string Words(string value)=>string.Join(' ',System.Text.RegularExpressions.Regex.Matches(Ranking.Normalize(value),@"[\p{L}\p{N}]+").Select(m=>m.Value));
    static bool OneTypo(string word,string query)
    {
        if(Math.Abs(word.Length-query.Length)>1)return false;
        if(word.Length==query.Length)
        {
            var differences=Enumerable.Range(0,word.Length).Where(i=>word[i]!=query[i]).Take(3).ToArray();
            return differences.Length==1||(differences.Length==2&&differences[1]==differences[0]+1&&word[differences[0]]==query[differences[1]]&&word[differences[1]]==query[differences[0]]);
        }
        var longer=word.Length>query.Length?word:query;var shorter=word.Length>query.Length?query:word;int i=0,j=0;
        while(i<longer.Length&&j<shorter.Length){if(longer[i]==shorter[j]){i++;j++;}else if(i==j)i++;else return false;}
        return true;
    }
}
