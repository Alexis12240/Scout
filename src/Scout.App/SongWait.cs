namespace Scout;

/// <summary>Tells when the song that was asked for starts, looking four times a second at a page that may still be playing
/// the one before.</summary>
/// <param name="before">Where the page was when the song was asked for; null when it was not open.</param>
internal sealed class SongWait(string? before)
{
    internal static readonly System.TimeSpan Look=System.TimeSpan.FromMilliseconds(250);
    /// <summary>A sound shorter than this is not the song.</summary>
    internal const int Sure=3;
    /// <summary>The browser goes on saying for a couple of seconds that it plays what already ended.</summary>
    internal const int SureOverAnother=16;

    bool quiet;
    int heard;

    /// <summary>One look. True once the new song is playing.</summary>
    internal bool Plays(bool playing,string? address)
    {
        if(!playing){quiet=true;heard=0;return false;}
        // Until it moves on, what sounds is the song before.
        if(!quiet&&address==before)return false;
        return ++heard>=(quiet?Sure:SureOverAnother);
    }
}
