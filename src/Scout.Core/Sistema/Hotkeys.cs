namespace Scout.Core;

public sealed record HotkeyPreset(uint Modifiers,uint Key,string Label);

public static class Hotkeys
{
    public const uint Alt=1;
    public const uint Control=2;
    public const uint Shift=4;
    public const uint Windows=8;
    public const uint Space=32;
    public const uint F4=115;

    public static IReadOnlyList<HotkeyPreset> NonWindowsPresets { get; } =
    [
        new(Alt,Space,"Alt + Space"),
        new(Control,Space,"Ctrl + Space"),
        new(Control|Alt,Space,"Ctrl + Alt + Space"),
        new(Control|Shift,Space,"Ctrl + Shift + Space"),
        new(Control|Alt,(uint)'S',"Ctrl + Alt + S"),
        new(Alt|Shift,Space,"Alt + Shift + Space"),
    ];

    public static bool IsNonWindows(uint modifiers)=>(modifiers&Windows)==0&&(modifiers&(Alt|Control|Shift))!=0;

    /// <summary>
    /// Rejects combinations reserved by Windows or essential editing shortcuts so users
    /// cannot accidentally hijack system close, lock, typing or clipboard keys globally.
    /// </summary>
    public static bool IsReservedSystemCombo(uint modifiers,uint key)
    {
        if(modifiers==Alt&&key==F4)return true;
        if(modifiers==Windows&&key==(uint)'L')return true;
        if(modifiers==Shift&&(key==Space||(key>='0'&&key<='9')||(key>='A'&&key<='Z')))return true;
        if(modifiers==Control&&(key is (uint)'C' or (uint)'V' or (uint)'X' or (uint)'Z'))return true;
        return false;
    }

    public static bool Valid(uint modifiers,uint key)=>
        modifiers>0
        &&modifiers<=15
        &&(key==Space||(key>='0'&&key<='9')||(key>='A'&&key<='Z')||(key>=112&&key<=122))
        &&!IsReservedSystemCombo(modifiers,key);

    public static string Describe(uint modifiers,uint key)=>Describe(modifiers,key,"es-MX");
    public static string Describe(uint modifiers,uint key,string? language)
    {
        var names=new List<string>();if((modifiers&Control)!=0)names.Add("Ctrl");if((modifiers&Alt)!=0)names.Add("Alt");if((modifiers&Shift)!=0)names.Add("Shift");if((modifiers&Windows)!=0)names.Add("Win");
        names.Add(key==Space ? ScoutLocalization.Text(UiStrings.HotkeySpace,language) : key>=112 && key<=122 ? "F"+(key-111) : ((char)key).ToString());return string.Join(" + ",names);
    }
}
