using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Scout.Core;
namespace Scout;

internal enum WebAccount{None,Opened,In,Refused}

/// <summary>What is known about the account of each web page: whether its session is there, never whose it is or what it
/// holds. No WPF, so it can be checked anywhere.</summary>
/// <param name="opened">Whether the user has ever opened the page here.</param>
internal sealed class WebAccounts(string file,Func<string,bool> opened)
{
    sealed record Kept(List<string>? In,List<string>? Refused,bool Offered);

    readonly Dictionary<string,WebAccount> known=new(StringComparer.OrdinalIgnoreCase);
    bool read,offered;

    internal event Action? Changed;

    internal WebAccount Of(string page)
    {
        Read();
        if(known.TryGetValue(page,out var state))return state;
        // Where a session leaves no trace that can be trusted, only what is certain is said.
        return !WebSession.Tells(page)&&opened(page)?WebAccount.Opened:WebAccount.None;
    }

    /// <summary>The invitation to sign in is made once.</summary>
    internal bool Offered{get{Read();return offered;}set{Read();if(offered==value)return;offered=value;Write();}}

    /// <summary>The page has just loaded, with its session or without it.</summary>
    internal void Saw(string page,bool session)
    {
        if(session)Set(page,WebAccount.In);
        else if(Of(page)==WebAccount.In)Set(page,null);
    }

    internal void Refuse(string page)=>Set(page,WebAccount.Refused);
    /// <summary>It is being tried again.</summary>
    internal void Retry(string page){if(Of(page)==WebAccount.Refused)Set(page,null);}
    internal void Forget(string page)=>Set(page,null);

    void Set(string page,WebAccount? state)
    {
        Read();
        if(state is {} value?known.TryGetValue(page,out var before)&&before==value:!known.ContainsKey(page))return;
        if(state is {} now)known[page]=now;else known.Remove(page);
        Write();
        Changed?.Invoke();
    }

    void Read()
    {
        if(read)return;
        read=true;
        Kept? kept=null;
        try{if(File.Exists(file))kept=JsonSerializer.Deserialize<Kept>(File.ReadAllText(file));}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException){}
        foreach(string page in kept?.In??[])if(WebWidgetCatalog.FindById(page) is not null)known[page]=WebAccount.In;
        foreach(string page in kept?.Refused??[])if(WebWidgetCatalog.FindById(page) is not null)known[page]=WebAccount.Refused;
        offered=kept?.Offered==true;
    }

    void Write()
    {
        List<string> Those(WebAccount state)=>[..known.Where(one=>one.Value==state).Select(one=>one.Key)];
        try{Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,JsonSerializer.Serialize(new Kept(Those(WebAccount.In),Those(WebAccount.Refused),offered)));}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
    }

    internal static UiString Text(WebAccount state)=>state switch
    {
        WebAccount.In=>UiStrings.AccountIn,WebAccount.Refused=>UiStrings.AccountRefused,WebAccount.Opened=>UiStrings.AccountOpened,_=>UiStrings.AccountNone
    };
    internal static UiString Act(WebAccount state)=>state switch
    {
        WebAccount.In=>UiStrings.AccountSignOut,WebAccount.Refused=>UiStrings.AccountRetry,WebAccount.Opened=>UiStrings.AccountOpen,_=>UiStrings.AccountSignIn
    };
}
