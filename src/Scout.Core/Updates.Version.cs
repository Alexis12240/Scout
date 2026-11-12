using System.Numerics;
using System.Text.RegularExpressions;

namespace Scout.Core;

/// <summary>Release precedence follows SemVer. Build metadata never upgrades a release.</summary>
public sealed class ScoutUpdateVersion : IComparable<ScoutUpdateVersion>
{
    static readonly Regex Format=new(@"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?\z",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    readonly BigInteger major,minor,patch;
    readonly string[] prerelease;
    public string Value {get;}
    public bool IsPrerelease=>prerelease.Length!=0;
    ScoutUpdateVersion(string value,Match match)
    {Value=value;major=BigInteger.Parse(match.Groups[1].Value);minor=BigInteger.Parse(match.Groups[2].Value);patch=BigInteger.Parse(match.Groups[3].Value);prerelease=match.Groups[4].Success?match.Groups[4].Value.Split('.'):[];}
    public static bool TryParse(string? value,out ScoutUpdateVersion? version)
    {
        version=null;if(string.IsNullOrWhiteSpace(value)||value.Length>128)return false;
        var match=Format.Match(value);if(!match.Success)return false;
        if(match.Groups[4].Success&&match.Groups[4].Value.Split('.').Any(p=>p.Length>1&&p.All(char.IsAsciiDigit)&&p[0]=='0'))return false;
        version=new(value,match);return true;
    }
    public static ScoutUpdateVersion Parse(string value)=>TryParse(value,out var result)?result!:throw new ArgumentException("Invalid Scout release version.",nameof(value));
    public int CompareTo(ScoutUpdateVersion? other)
    {
        if(other is null)return 1;
        foreach(int order in new[]{major.CompareTo(other.major),minor.CompareTo(other.minor),patch.CompareTo(other.patch)})if(order!=0)return order;
        if(prerelease.Length==0||other.prerelease.Length==0)return prerelease.Length==other.prerelease.Length?0:prerelease.Length==0?1:-1;
        for(int i=0;i<Math.Min(prerelease.Length,other.prerelease.Length);i++)
        {
            string a=prerelease[i],b=other.prerelease[i];bool an=a.All(char.IsAsciiDigit),bn=b.All(char.IsAsciiDigit);
            int order=an&&bn?BigInteger.Parse(a).CompareTo(BigInteger.Parse(b)):an!=bn?an?-1:1:string.CompareOrdinal(a,b);
            if(order!=0)return order;
        }
        return prerelease.Length.CompareTo(other.prerelease.Length);
    }
    public override string ToString()=>Value;
}
