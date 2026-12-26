using Scout.Core;
using Scout.Glass;

static class TrackLineChecks
{
    internal static void Run(Action<bool,string> check)
    {
        static bool Near(double a,double b)=>Math.Abs(a-b)<1e-6;
        var song=NowPlayingSnapshot.Empty with{IsAvailable=true,Title="Noche de verano",PlaybackState=MediaPlaybackState.Playing,Position=TimeSpan.FromSeconds(20),Duration=TimeSpan.FromSeconds(200)};
        var none=NowPlayingSnapshot.Empty;
        var line=TrackLine.Follow(default,none,song,1_000);
        check(Near(line.At(1_000),.1)&&Near(line.At(21_000),.2),"track line: between two reports it advances with the clock");
        check(Near(line.At(900_000),1),"track line: it stops at the end");
        var paused=song with{PlaybackState=MediaPlaybackState.Paused};
        var held=TrackLine.Follow(line,song,paused,21_000);
        check(Near(held.At(21_000),.2)&&Near(held.At(90_000),.2)&&held.Step(311) is null,"track line: a pause that repeats an old position leaves it where it was, and stops the clock");
        check(Near(TrackLine.Follow(held,paused,song,90_000).At(110_000),.3),"track line: it goes on from there");
        check(Near(TrackLine.Follow(line,song,song with{Position=TimeSpan.FromSeconds(100)},5_000).At(5_000),.5),"track line: a jump in the application moves it at once");
        check(Near(TrackLine.Follow(line,song,song with{Title="Otra",Position=TimeSpan.Zero},21_000).At(21_000),0),"track line: a new song starts from zero");
        check(!TrackLine.Follow(line,song,song with{Duration=TimeSpan.Zero},5_000).Visible,"track line: live radio has none");
        check(line.Step(311) is {} step&&Near(step.TotalSeconds,200/311d)&&line.Step(10)==TimeSpan.FromSeconds(2)&&line.Step(10_000)==TimeSpan.FromSeconds(.25),"track line: it is drawn once per pixel, between 0.25 and 2 seconds");
    }
}
