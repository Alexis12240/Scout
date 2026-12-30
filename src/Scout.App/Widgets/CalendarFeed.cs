using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
namespace Scout;

internal enum CalendarProblem{None,NotALink,NotACalendar,Refused,Offline}

/// <summary>The calendar behind a private link. Whoever has the link can see the calendar, so it is kept encrypted for this
/// Windows user, apart from the preferences, and no failure of this class ever carries it.</summary>
internal sealed class CalendarFeed(string folder,HttpMessageHandler? handler=null)
{
    const long MostBytes=16<<20;
    internal static readonly TimeSpan Every=TimeSpan.FromMinutes(15);
    static readonly TimeSpan Before=TimeSpan.FromHours(1),Covered=TimeSpan.FromDays(8),Needed=TimeSpan.FromDays(2);
    readonly HttpClient client=new(handler??new SocketsHttpHandler{AutomaticDecompression=DecompressionMethods.All}){Timeout=TimeSpan.FromSeconds(30),MaxResponseContentBufferSize=MostBytes};
    readonly SemaphoreSlim turn=new(1,1);
    string? link;
    DateTime covers;

    string LinkFile=>Path.Combine(folder,"link.bin");
    string LastFile=>Path.Combine(folder,"last.bin");

    internal bool Connected=>link is not null;
    /// <summary>The page of the service the link is of, or null when it is not one of ours.</summary>
    internal string? Keeper=>link is {} address?CalendarPlaces.Keeper(address):null;
    /// <summary>It was read, it could not be, or it was forgotten.</summary>
    internal event Action? Changed;
    internal IReadOnlyList<Appointment> Agenda{get;private set;}=[];
    /// <summary>When the calendar was last read, in universal time.</summary>
    internal DateTime? ReadAt{get;private set;}
    internal CalendarProblem Problem{get;private set;}
    internal bool Stale=>ReadAt is {} at&&DateTime.UtcNow-at>Every*3;

    /// <summary>What was left from the last time.</summary>
    internal async Task Load()
    {
        await turn.WaitAsync();
        try
        {
            if(await Task.Run(()=>Open(LinkFile)) is not {} saved)return;
            link=saved;
            await ReadLast();
        }
        finally{turn.Release();}
        Changed?.Invoke();
    }

    internal async Task<CalendarProblem> Connect(string text)
    {
        if(Address(text) is not {} address)return CalendarProblem.NotALink;
        await turn.WaitAsync();
        try
        {
            var (calendar,problem)=await Fetch(address);
            if(calendar is null)return problem;
            await Task.Run(()=>Keep(LinkFile,address));
            link=address;Problem=CalendarProblem.None;
            await Take(calendar);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or CryptographicException){return CalendarProblem.Offline;}
        finally{turn.Release();}
        Changed?.Invoke();
        return CalendarProblem.None;
    }

    internal async Task Refresh()
    {
        await turn.WaitAsync();
        try
        {
            if(link is not {} address)return;
            var (calendar,problem)=await Fetch(address);
            Problem=problem;
            if(calendar is not null)await Take(calendar);
            else if(DateTime.UtcNow+Needed>covers)await ReadLast();
        }
        finally{turn.Release();}
        Changed?.Invoke();
    }

    internal async Task Forget()
    {
        await turn.WaitAsync();
        try
        {
            link=null;Agenda=[];ReadAt=null;Problem=CalendarProblem.None;covers=default;
            await Task.Run(()=>{Drop(LinkFile);Drop(LastFile);});
        }
        finally{turn.Release();}
        Changed?.Invoke();
    }

    async Task Take(string calendar)
    {
        await Task.Run(()=>
        {
            try{Keep(LastFile,calendar);}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or CryptographicException){}
        });
        await Read(calendar,DateTime.UtcNow);
    }

    async Task ReadLast()
    {
        var (calendar,at)=await Task.Run(()=>(Open(LastFile),File.Exists(LastFile)?File.GetLastWriteTimeUtc(LastFile):default));
        if(calendar is not null)await Read(calendar,at);
    }

    async Task Read(string calendar,DateTime at)
    {
        var now=DateTimeOffset.UtcNow;
        Agenda=await Task.Run(()=>Scout.Agenda.Read(calendar,now-Before,now+Covered,TimeZoneInfo.Local));
        covers=(now+Covered).UtcDateTime;ReadAt=at;
    }

    async Task<(string?,CalendarProblem)> Fetch(string address)
    {
        try
        {
            using var answer=await client.GetAsync(address);
            if(answer.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Gone)return (null,CalendarProblem.Refused);
            if(!answer.IsSuccessStatusCode)return (null,CalendarProblem.Offline);
            // The format is UTF-8 whatever the header says.
            string text=Encoding.UTF8.GetString(await answer.Content.ReadAsByteArrayAsync());
            return Scout.Agenda.IsCalendar(text)?(text,CalendarProblem.None):(null,CalendarProblem.NotACalendar);
        }
        catch(Exception error) when(error is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException){return (null,CalendarProblem.Offline);}
    }

    /// <summary>Only over a protected connection; «webcal» is how some calendars write the same link.</summary>
    internal static string? Address(string text)
    {
        text=text.Trim();
        if(text.StartsWith("webcal://",StringComparison.OrdinalIgnoreCase))text="https://"+text[9..];
        return Uri.TryCreate(text,UriKind.Absolute,out var uri)&&uri.Scheme==Uri.UriSchemeHttps&&uri.UserInfo.Length==0?uri.AbsoluteUri:null;
    }

    void Keep(string file,string text)
    {
        Directory.CreateDirectory(folder);
        string fresh=file+".new";
        File.WriteAllBytes(fresh,ProtectedData.Protect(Encoding.UTF8.GetBytes(text),null,DataProtectionScope.CurrentUser));
        File.Move(fresh,file,true);
    }

    static string? Open(string file)
    {
        try{return File.Exists(file)?Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(file),null,DataProtectionScope.CurrentUser)):null;}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or CryptographicException){return null;}
    }

    static void Drop(string file)
    {
        try{File.Delete(file);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
    }
}
