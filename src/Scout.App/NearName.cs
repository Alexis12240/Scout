using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
namespace Scout;

/// <summary>
/// Finds the word the user probably meant when nothing matched. It only knows the names it is given
/// (apps, commands, favorites and what is opened often), so it never offers something Scout does not have.
/// </summary>
internal static class NearName
{
    /// <summary>Shorter words have too many neighbors for a guess to be worth reading.</summary>
    const int ShortestWord=4,LongWord=8;

    internal static string? Find(string query,IEnumerable<string> names)
    {
        var asked=Words(query);
        if(asked.Count==0||!asked.Any(word=>word.Length>=ShortestWord))return null;
        // The first spelling wins, so callers put first what is used the most.
        var known=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var word in names.SelectMany(Words))known.TryAdd(Fold(word),word);
        bool changed=false;
        for(int i=0;i<asked.Count;i++)
        {
            string word=Fold(asked[i]);
            if(word.Length<ShortestWord||word.Any(char.IsDigit)||known.ContainsKey(word))continue;
            int best=(word.Length>=LongWord?2:1)+1;string? meant=null;
            foreach(var (folded,spelled) in known)
            {
                if(folded.Length<ShortestWord||Math.Abs(folded.Length-word.Length)>=best)continue;
                int distance=Distance(word,folded,best);
                if(distance<best){best=distance;meant=spelled;}
            }
            if(meant is null)return null;
            asked[i]=meant.ToLower(CultureInfo.CurrentCulture);changed=true;
        }
        return changed?string.Join(' ',asked):null;
    }

    static List<string> Words(string text)
    {
        var words=new List<string>();int start=-1;
        for(int i=0;i<=text.Length;i++)
        {
            bool letter=i<text.Length&&char.IsLetterOrDigit(text[i]);
            if(letter&&start<0)start=i;
            else if(!letter&&start>=0){words.Add(text[start..i]);start=-1;}
        }
        return words;
    }

    static string Fold(string word)
    {
        var plain=new StringBuilder(word.Length);
        foreach(char c in word.Normalize(NormalizationForm.FormD))
            if(CharUnicodeInfo.GetUnicodeCategory(c)!=UnicodeCategory.NonSpacingMark)plain.Append(char.ToLowerInvariant(c));
        return plain.ToString();
    }

    /// <summary>Letters added, missing, changed or swapped with the next one; stops counting at <paramref name="limit"/>.</summary>
    static int Distance(string a,string b,int limit)
    {
        int[] before=new int[b.Length+1],last=new int[b.Length+1],now=new int[b.Length+1];
        for(int j=0;j<=b.Length;j++)last[j]=j;
        for(int i=1;i<=a.Length;i++)
        {
            now[0]=i;int row=i;
            for(int j=1;j<=b.Length;j++)
            {
                int cost=a[i-1]==b[j-1]?0:1;
                now[j]=Math.Min(Math.Min(now[j-1],last[j])+1,last[j-1]+cost);
                if(i>1&&j>1&&a[i-1]==b[j-2]&&a[i-2]==b[j-1])now[j]=Math.Min(now[j],before[j-2]+1);
                row=Math.Min(row,now[j]);
            }
            if(row>=limit)return limit;
            (before,last,now)=(last,now,before);
        }
        return last[b.Length];
    }
}
