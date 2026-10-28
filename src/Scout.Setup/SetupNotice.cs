using System;
using System.IO;

namespace Scout.Setup;

internal sealed record SetupNotice(string Spanish,string English,bool BlocksLaunch=false)
{
    internal string Text(bool english)=>english?English:Spanish;
    internal static SetupNotice FromException(Exception error,string spanishPrefix="",string englishPrefix="")=>
        error is SetupIntegrationException localized
            ? new(spanishPrefix+localized.Notice.Spanish,englishPrefix+localized.Notice.English)
            : new(spanishPrefix+error.Message,englishPrefix+error.Message);
}

internal sealed class SetupIntegrationException(string spanish,string english):IOException(spanish)
{
    internal SetupNotice Notice {get;}=new(spanish,english);
}
