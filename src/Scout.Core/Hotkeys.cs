namespace Scout.Core;
public static class Hotkeys
{
    public static bool Valid(uint modifiers,uint key)=>modifiers>0 && modifiers<=15 && (key==32 || key>=48 && key<=90 || key>=112 && key<=122);
    public static string Describe(uint modifiers,uint key)=>Describe(modifiers,key,"es-MX");
    public static string Describe(uint modifiers,uint key,string? language)
    {
        var names=new List<string>();if((modifiers&2)!=0)names.Add("Ctrl");if((modifiers&1)!=0)names.Add("Alt");if((modifiers&4)!=0)names.Add("Shift");if((modifiers&8)!=0)names.Add("Win");
        names.Add(key==32 ? ScoutLocalization.NormalizeLanguage(language)=="en-US"?"Space":"Espacio" : key>=112 && key<=122 ? "F"+(key-111) : ((char)key).ToString());return string.Join(" + ",names);
    }
}
