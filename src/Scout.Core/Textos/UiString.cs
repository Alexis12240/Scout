#nullable enable
using System;
using System.Collections.Generic;

namespace Scout.Core;

/// <summary>One translatable UI string. <see cref="Key"/> is a stable, non-display identifier
/// (also the XAML resource name <c>Ui.&lt;Key&gt;</c>); the texts live only in <see cref="UiStrings"/>.</summary>
public sealed class UiString
{
    internal UiString(string key,string spanish,string english){Key=key;Spanish=spanish;English=english;}
    public string Key {get;}
    internal string Spanish {get;}
    internal string English {get;}
    public override string ToString()=>Key;
}

public static partial class UiStrings
{
    static List<UiString>? all;
    static HashSet<string>? keys;
    // Explicit static constructor: every field initializer has run before any member is used.
    static UiStrings(){}
    /// <summary>Every UI string, in declaration order.</summary>
    public static IReadOnlyList<UiString> All=>all!;
    static UiString S(string key,string spanish,string english)
    {
        all??=new();keys??=new(StringComparer.Ordinal);
        if(!keys.Add(key))throw new InvalidOperationException("Duplicate UI string key: "+key);
        var value=new UiString(key,spanish,english);all.Add(value);return value;
    }
}
