using Scout.Core;
using Scout.Glass;

static class TrackLineChecks
{
    internal static void Run(Action<bool,string> check)
    {
        static bool Near(double a,double b)=>Math.Abs(a-b)<1e-6;
        // The two clocks go together: this is the time of day at the millisecond zero of the other one.
        var zero=new DateTimeOffset(2026,12,27,12,0,0,TimeSpan.Zero);
        DateTimeOffset At(long now)=>zero.AddMilliseconds(now);
        TrackLine Follow(TrackLine line,NowPlayingSnapshot before,NowPlayingSnapshot next,long now)=>TrackLine.Follow(line,before,next,now,At(now));
        var song=NowPlayingSnapshot.Empty with{IsAvailable=true,Title="Noche de verano",PlaybackState=MediaPlaybackState.Playing,Position=TimeSpan.FromSeconds(20),Duration=TimeSpan.FromSeconds(200),MeasuredAt=At(1_000)};
        var none=NowPlayingSnapshot.Empty;
        var line=Follow(default,none,song,1_000);
        check(Near(line.At(1_000),.1)&&Near(line.At(21_000),.2),"track line: between two reports it advances with the clock");
        check(Near(line.At(900_000),1),"track line: it stops at the end");
        var paused=song with{PlaybackState=MediaPlaybackState.Paused};
        var held=Follow(line,song,paused,21_000);
        check(Near(held.At(21_000),.2)&&Near(held.At(90_000),.2)&&held.Step(311) is null,"track line: a pause that repeats an old position leaves it where it was, and stops the clock");
        check(Near(Follow(held,paused,song,90_000).At(110_000),.3),"track line: it goes on from there");
        check(Near(Follow(line,song,song with{Position=TimeSpan.FromSeconds(100),MeasuredAt=At(5_000)},5_000).At(5_000),.5),"track line: a jump in the application moves it at once");
        check(Near(Follow(line,song,song with{Title="Otra",Position=TimeSpan.Zero,MeasuredAt=At(21_000)},21_000).At(21_000),0),"track line: a new song starts from zero");
        check(!Follow(line,song,song with{Duration=TimeSpan.Zero},5_000).Visible,"track line: live radio has none");
        check(line.Step(311) is {} step&&Near(step.TotalSeconds,200/311d)&&line.Step(10)==TimeSpan.FromSeconds(2)&&line.Step(10_000)==TimeSpan.FromSeconds(.25),"track line: it is drawn once per pixel, between 0.25 and 2 seconds");

        // What Windows says about when it was measured and how fast it goes.
        check(Near(Follow(default,none,song,61_000).At(61_000),.4),"track line: a report that comes a minute late already counts that minute");
        check(Near(Follow(default,none,paused,61_000).At(61_000),.1),"track line: in pause the age of the report adds nothing");
        check(Near(Follow(line,song,song with{MeasuredAt=At(31_000)},31_000).At(31_000),.1),"track line: the same place measured again is a song that went back, not an old report");
        var quick=Follow(default,none,song with{Rate=1.5},1_000);
        check(Near(quick.At(41_000),.4)&&quick.Step(400) is {} soon&&Near(soon.TotalSeconds,200/1.5/400),"track line: a podcast at 1.5 advances at 1.5, and is drawn more often");
        check(Near(Follow(quick,song with{Rate=1.5},song with{Rate=2},41_000).At(51_000),.5),"track line: a change of speed goes on from where it was");
        foreach(var date in new[]{default,new DateTimeOffset(1601,1,1,0,0,0,TimeSpan.Zero),At(60_000)})
        {
            var plain=Follow(default,none,song with{MeasuredAt=date},1_000);
            check(Near(plain.At(1_000),.1)&&Near(plain.At(41_000),.1)&&plain.Step(311) is null,"track line: without a date that makes sense it stays where the application says");
        }
    }
}
