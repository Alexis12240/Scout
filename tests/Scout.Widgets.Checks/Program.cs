using Scout;
using Scout.Core;

int checks = 0;
void Check(bool condition, string message)
{
    if (!condition)
        throw new Exception("FAIL: " + message);
    checks++;
    Console.WriteLine("PASS " + message);
}

// 1. WidgetMath.ClampPercent (int & double)
Check(WidgetMath.ClampPercent(-25) == 0, "ClampPercent(int) clamps negative to 0");
Check(WidgetMath.ClampPercent(0) == 0, "ClampPercent(int) preserves 0");
Check(WidgetMath.ClampPercent(42) == 42, "ClampPercent(int) preserves mid-range");
Check(WidgetMath.ClampPercent(100) == 100, "ClampPercent(int) preserves 100");
Check(WidgetMath.ClampPercent(145) == 100, "ClampPercent(int) clamps >100 to 100");

Check(WidgetMath.ClampPercent(-0.5) == 0, "ClampPercent(double) clamps negative to 0");
Check(WidgetMath.ClampPercent(49.5) == 50, "ClampPercent(double) rounds midpoint away from zero");
Check(WidgetMath.ClampPercent(100.4) == 100, "ClampPercent(double) clamps >100 to 100");
Check(WidgetMath.ClampPercent(double.NaN) == 0, "ClampPercent(double) maps NaN to 0");
Check(WidgetMath.ClampPercent(double.NegativeInfinity) == 0, "ClampPercent(double) maps -Infinity to 0");
Check(WidgetMath.ClampPercent(double.PositiveInfinity) == 100, "ClampPercent(double) maps +Infinity to 100");

// 2. Scalar <-> Percent conversions
Check(Math.Abs(WidgetMath.PercentToScalar(-10) - 0f) < 0.0001f, "PercentToScalar clamps below 0");
Check(Math.Abs(WidgetMath.PercentToScalar(50) - 0.5f) < 0.0001f, "PercentToScalar converts 50 to 0.5");
Check(Math.Abs(WidgetMath.PercentToScalar(150) - 1f) < 0.0001f, "PercentToScalar clamps above 100");
Check(WidgetMath.ScalarToPercent(0.75f) == 75, "ScalarToPercent converts 0.75 to 75");
Check(WidgetMath.ScalarToPercent(-0.2f) == 0, "ScalarToPercent clamps negative scalar");
Check(WidgetMath.ScalarToPercent(1.5f) == 100, "ScalarToPercent clamps >1 scalar");
Check(WidgetMath.ScalarToPercent(float.NaN) == 0, "ScalarToPercent maps NaN to 0");

// 3. WidgetMath.FormatMediaTime
Check(WidgetMath.FormatMediaTime(TimeSpan.FromSeconds(-5)) == "0:00", "FormatMediaTime clamps negative duration to 0:00");
Check(WidgetMath.FormatMediaTime(TimeSpan.Zero) == "0:00", "FormatMediaTime formats zero as 0:00");
Check(WidgetMath.FormatMediaTime(TimeSpan.FromSeconds(9)) == "0:09", "FormatMediaTime zero-pads seconds");
Check(WidgetMath.FormatMediaTime(TimeSpan.FromSeconds(222)) == "3:42", "FormatMediaTime formats minutes:seconds");
Check(WidgetMath.FormatMediaTime(new TimeSpan(0, 59, 59)) == "59:59", "FormatMediaTime formats 59:59 without hours");
Check(WidgetMath.FormatMediaTime(new TimeSpan(1, 0, 0)) == "1:00:00", "FormatMediaTime switches to h:mm:ss at 1 hour");
Check(WidgetMath.FormatMediaTime(new TimeSpan(2, 5, 9)) == "2:05:09", "FormatMediaTime zero-pads minutes and seconds with hours");
Check(WidgetMath.FormatMediaTime(TimeSpan.FromHours(25) + TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(4)) == "25:03:04",
    "FormatMediaTime preserves total hours >= 24h");

// 4. WidgetMath.FriendlyMediaAppName
foreach (var (raw, expected) in new (string?, string)[]
{
    ("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App", "Apple Music"),
    ("AppleMusic.exe", "Apple Music"),
    ("iTunes.exe", "iTunes"),
    ("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify"),
    ("Spotify.exe", "Spotify"),
    ("chrome.exe", "Google Chrome"),
    ("Google.Chrome.12345", "Google Chrome"),
    ("MSEdge", "Microsoft Edge"),
    ("Microsoft.MicrosoftEdge.Stable_8wekyb3d8bbwe!App", "Microsoft Edge"),
    ("firefox.exe", "Firefox"),
    ("308046B0AF4A39CB", "Firefox"),
    ("vlc.exe", "VLC"),
    ("VideoLAN.VLC_abc123!App", "VLC"),
    ("brave.exe", "Brave"),
    ("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "Media Player"),
    ("foobar2000.exe", "foobar2000"),
    ("TIDAL.exe", "TIDAL"),
    ("music.youtube.com-1234", "YouTube Music"),
    ("C:\\Apps\\CustomPlayer.exe", "CustomPlayer"),
    ("Vendor.MyAudioPlayer_hash123!App", "MyAudioPlayer"),
    ("", ""),
    ("   ", ""),
    (null, "")
})
{
    var actual = WidgetMath.FriendlyMediaAppName(raw);
    Check(actual == expected, $"FriendlyMediaAppName('{raw ?? "<null>"}') -> '{expected}' (got '{actual}')");
}

// 5. WebWidgetCatalog opt-in & idle teardown invariants
Check(WebWidgetCatalog.Presets.Count >= 4, "WebWidgetCatalog exposes curated web widget presets");
Check(WebWidgetCatalog.Presets.All(p => p.IsOptIn), "All curated web widgets are strictly opt-in");
Check(WebWidgetCatalog.Presets.All(p => p.UnloadAfterIdleSeconds == WebWidgetCatalog.DefaultUnloadAfterIdleSeconds),
    "All curated web widgets default to 180s idle teardown");
Check(WebWidgetCatalog.Presets.All(p => p.UnloadAfterIdleSeconds >= WebWidgetCatalog.MinUnloadAfterIdleSeconds),
    "All curated web widgets respect minimum idle teardown threshold");
Check(WebWidgetCatalog.Presets.All(p => WebWidgetCatalog.IsAllowedWidgetUrl(p.Url)),
    "All curated web widget URLs are valid HTTPS origins");
Check(WebWidgetCatalog.Presets.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == WebWidgetCatalog.Presets.Count,
    "All curated web widget IDs are unique");

Check(WebWidgetCatalog.FindById("whatsapp-web")?.Url == "https://web.whatsapp.com/", "WhatsApp Web preset registered");
Check(WebWidgetCatalog.FindById("apple-music-web")?.Url == "https://music.apple.com/", "Apple Music Web preset registered");
Check(WebWidgetCatalog.FindById("spotify-web")?.Url == "https://open.spotify.com/", "Spotify Web preset registered");
Check(WebWidgetCatalog.FindById("google-calendar") is not null, "Google Calendar preset registered");
Check(WebWidgetCatalog.FindById("WHATSAPP-WEB")?.Id == "whatsapp-web", "FindById is case-insensitive");
Check(WebWidgetCatalog.FindById("nonexistent") is null, "FindById returns null for unknown widget");

Check(WebWidgetCatalog.ResolveEnabled(null).Count == 0, "ResolveEnabled(null) enables zero widgets by default");
Check(WebWidgetCatalog.ResolveEnabled([]).Count == 0, "ResolveEnabled([]) enables zero widgets by default");
var resolved = WebWidgetCatalog.ResolveEnabled(["whatsapp-web", "unknown-id", "WHATSAPP-WEB", "spotify-web"]);
Check(resolved.Count == 2 && resolved[0].Id == "whatsapp-web" && resolved[1].Id == "spotify-web",
    "ResolveEnabled deduplicates, ignores unknown IDs, and preserves user order");

Check(WebWidgetCatalog.IsAllowedWidgetUrl("https://web.whatsapp.com/"), "IsAllowedWidgetUrl accepts HTTPS");
Check(!WebWidgetCatalog.IsAllowedWidgetUrl("http://web.whatsapp.com/"), "IsAllowedWidgetUrl rejects insecure HTTP");
Check(!WebWidgetCatalog.IsAllowedWidgetUrl("file:///C:/Windows/win.ini"), "IsAllowedWidgetUrl rejects file://");
Check(!WebWidgetCatalog.IsAllowedWidgetUrl("javascript:alert(1)"), "IsAllowedWidgetUrl rejects javascript:");
Check(!WebWidgetCatalog.IsAllowedWidgetUrl(""), "IsAllowedWidgetUrl rejects empty string");

var customDescriptor = new WebWidgetDescriptor("custom", "Custom", "https://example.com/", "globe");
Check(customDescriptor.IsOptIn && customDescriptor.UnloadAfterIdleSeconds == 180,
    "WebWidgetDescriptor defaults to IsOptIn=true and UnloadAfterIdleSeconds=180");

// 5b. The cover of a song is read once, not at every position report.
{
    int reads = 0; byte[] picture = [1, 2, 3];
    var covers = new TrackCover();
    Task<byte[]?> Read() { reads++; return Task.FromResult<byte[]?>((byte[])picture.Clone()); }
    Task<byte[]?> Ask(string title) => covers.GetAsync("player", title, "artist", "album", Read);
    var first = await Ask("one");
    for (int i = 0; i < 20; i++) Check(ReferenceEquals(await Ask("one"), first), "position report " + i + " keeps the same cover");
    Check(reads == 1, "twenty position reports read the cover once");
    covers.Announce();
    Check(ReferenceEquals(await Ask("one"), first) && reads == 2, "announced data is read again and an equal cover keeps its array");
    picture = [9]; covers.Announce();
    Check((await Ask("one"))!.SequenceEqual(new byte[] { 9 }), "a new cover for the same song is shown");
    int before = reads; await Ask("two"); Check(reads == before + 1, "another song reads its cover");
    var late = await covers.GetAsync("player", "two", "artist", "album", () => { reads++; return Task.FromResult<byte[]?>(null); });
    Check(late is not null, "a kept cover needs no read");
    covers.Clear(); before = reads; await Ask("two"); Check(reads == before + 1, "nothing playing lets the picture go");
    var racing = new TrackCover(); before = reads;
    await racing.GetAsync("player", "x", "", "", () => { reads++; racing.Announce(); return Task.FromResult<byte[]?>([1]); });
    await racing.GetAsync("player", "x", "", "", Read);
    Check(reads == before + 2, "data announced while the cover was being read is not missed");
    var paused = new TrackCover(); var kept = await paused.GetAsync("player", "z", "", "", Read);
    paused.Announce();
    Check(ReferenceEquals(await paused.GetAsync("player", "z", "", "", () => Task.FromResult<byte[]?>(null)), kept), "a song keeps its cover when its player stops giving it");
    Check(await paused.GetAsync("player", "other", "", "", () => Task.FromResult<byte[]?>(null)) is null, "the cover of a song is never lent to another");
    var empty = new TrackCover(); before = reads;
    for (int i = 0; i < 2; i++) await empty.GetAsync("player", "y", "", "", () => { reads++; return Task.FromResult<byte[]?>(null); });
    Check(reads == before + 2, "a song without a cover yet is asked again");
}

// 6. NowPlayingSnapshot equality & state transitions
Check(!NowPlayingSnapshot.Empty.IsAvailable && !NowPlayingSnapshot.Empty.IsPlaying && !NowPlayingSnapshot.Empty.HasTrackMetadata,
    "NowPlayingSnapshot.Empty represents unavailable idle state");

var trackA1 = new NowPlayingSnapshot(
    IsAvailable: true,
    SourceAppId: "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App",
    SourceDisplayName: "Apple Music",
    Title: "Instant Crush",
    Artist: "Daft Punk",
    Album: "Random Access Memories",
    PlaybackState: MediaPlaybackState.Playing,
    CanPlayPause: true,
    CanNext: true,
    CanPrevious: true,
    Position: TimeSpan.FromSeconds(45),
    Duration: TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(37),
    ThumbnailBytes: [1, 2, 3, 4]);

var trackA2 = new NowPlayingSnapshot(
    IsAvailable: true,
    SourceAppId: "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App",
    SourceDisplayName: "Apple Music",
    Title: "Instant Crush",
    Artist: "Daft Punk",
    Album: "Random Access Memories",
    PlaybackState: MediaPlaybackState.Playing,
    CanPlayPause: true,
    CanNext: true,
    CanPrevious: true,
    Position: TimeSpan.FromSeconds(45),
    Duration: TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(37),
    ThumbnailBytes: [1, 2, 3, 4]);

var trackDifferentThumb = trackA1 with { ThumbnailBytes = [1, 2, 3, 9] };
var trackPaused = trackA1 with { PlaybackState = MediaPlaybackState.Paused };
var trackStopped = trackA1 with { PlaybackState = MediaPlaybackState.Stopped };
var trackUnavailable = trackA1 with { IsAvailable = false };

Check(trackA1.Equals(trackA2) && trackA1 == trackA2, "NowPlayingSnapshot value equality compares ThumbnailBytes by content");
Check(trackA1.GetHashCode() == trackA2.GetHashCode(), "Equal NowPlayingSnapshot instances share identical hash code");
Check(!trackA1.Equals(trackDifferentThumb), "NowPlayingSnapshot detects ThumbnailBytes changes");
Check(!trackA1.Equals(trackA1 with { ThumbnailBytes = null }), "NowPlayingSnapshot distinguishes null vs non-null ThumbnailBytes");
Check(!trackA1.Equals(trackA1 with { Rate = 1.5 }) && !trackA1.Equals(trackA1 with { MeasuredAt = DateTimeOffset.UnixEpoch }), "NowPlayingSnapshot detects a new speed and a new measure of the same position");
Check(trackA1.IsPlaying && trackA1.HasTrackMetadata, "Playing snapshot reports IsPlaying and HasTrackMetadata");
Check(!trackPaused.IsPlaying && trackPaused.PlaybackState == MediaPlaybackState.Paused, "Paused transition clears IsPlaying");
Check(!trackStopped.IsPlaying && trackStopped.PlaybackState == MediaPlaybackState.Stopped, "Stopped transition clears IsPlaying");
Check(!trackUnavailable.IsPlaying && !trackUnavailable.HasTrackMetadata, "Unavailable snapshot clears IsPlaying and HasTrackMetadata");

// 7. HardwareLevelsSnapshot clamping & equality
Check(!HardwareLevelsSnapshot.Unavailable.VolumeAvailable && !HardwareLevelsSnapshot.Unavailable.BrightnessAvailable
    && HardwareLevelsSnapshot.Unavailable.VolumePercent == 0 && HardwareLevelsSnapshot.Unavailable.BrightnessPercent == 0,
    "HardwareLevelsSnapshot.Unavailable defaults to unavailable and 0%");

var clampedHigh = new HardwareLevelsSnapshot(140, false, true, 250, true);
Check(clampedHigh.VolumePercent == 100 && clampedHigh.BrightnessPercent == 100,
    "HardwareLevelsSnapshot constructor clamps >100 values to 100");

var clampedLow = new HardwareLevelsSnapshot(-20, true, true, -5, false);
Check(clampedLow.VolumePercent == 0 && clampedLow.BrightnessPercent == 0 && clampedLow.IsMuted && !clampedLow.BrightnessAvailable,
    "HardwareLevelsSnapshot constructor clamps <0 values to 0 and preserves flags");

var mutatedHigh = clampedLow with { VolumePercent = 135, BrightnessPercent = 999, BrightnessAvailable = true };
Check(mutatedHigh.VolumePercent == 100 && mutatedHigh.BrightnessPercent == 100 && mutatedHigh.BrightnessAvailable,
    "HardwareLevelsSnapshot with-expression clamps updated percentages to 0..100");

var mutatedLow = mutatedHigh with { VolumePercent = -1, BrightnessPercent = -99 };
Check(mutatedLow.VolumePercent == 0 && mutatedLow.BrightnessPercent == 0,
    "HardwareLevelsSnapshot with-expression clamps negative percentages to 0");

var hw1 = new HardwareLevelsSnapshot(65, false, true, 80, true);
var hw2 = new HardwareLevelsSnapshot(65, false, true, 80, true);
Check(hw1 == hw2 && hw1 != (hw2 with { IsMuted = true }), "HardwareLevelsSnapshot supports record value equality");

// 8. QuickLevels Volume mute/restore and Brightness dim/restore state logic
{
    var state = new QuickLevelToggleHarness();

    // Volume: non-zero -> mute saves previous -> unmute restores previous
    var muteStep = state.ToggleVolume(currentVolume: 68, isMuted: false);
    Check(muteStep.Mute && muteStep.RestorePercent is null && state.LastNonZeroVolume == 68,
        "Volume toggle from 68% mutes and saves lastNonZeroVolume=68");

    var unmuteStep = state.ToggleVolume(currentVolume: 68, isMuted: true);
    Check(!unmuteStep.Mute && unmuteStep.RestorePercent == 68,
        "Volume toggle while muted unmutes and restores saved 68%");

    // Volume: zero/muted with no saved non-zero volume restores default 50%
    var freshVol = new QuickLevelToggleHarness();
    var defaultFromMuted = freshVol.ToggleVolume(currentVolume: 0, isMuted: true);
    Check(!defaultFromMuted.Mute && defaultFromMuted.RestorePercent == 50,
        "Volume toggle while muted with no saved level restores default 50%");

    var defaultFromZero = new QuickLevelToggleHarness().ToggleVolume(currentVolume: 0, isMuted: false);
    Check(!defaultFromZero.Mute && defaultFromZero.RestorePercent == 50,
        "Volume toggle from 0% unmuted with no saved level restores default 50%");

    // Volume: user slider drag updates lastNonZeroVolume
    state.RecordUserLevel(brightnessMode: false, value: 35);
    Check(state.LastNonZeroVolume == 35, "User volume slider drag >0 updates lastNonZeroVolume");
    var restoreDragged = state.ToggleVolume(currentVolume: 0, isMuted: true);
    Check(!restoreDragged.Mute && restoreDragged.RestorePercent == 35,
        "Volume restore after slider drag uses updated lastNonZeroVolume=35");

    // Brightness: non-zero -> dim saves previous & sets isDimmed -> restore brings back previous
    var dimTarget = state.ToggleBrightness(currentBrightness: 80);
    Check(dimTarget == 0 && state.IsDimmed && state.LastNonZeroBrightness == 80,
        "Brightness toggle from 80% dims to 0%, sets isDimmed, and saves lastNonZeroBrightness=80");

    var restoreBright = state.ToggleBrightness(currentBrightness: 0);
    Check(restoreBright == 80 && !state.IsDimmed,
        "Brightness toggle while dimmed restores saved 80% and clears isDimmed");

    // Brightness: already at 0 with no saved brightness restores default 50%
    var freshBright = new QuickLevelToggleHarness();
    var defaultBright = freshBright.ToggleBrightness(currentBrightness: 0);
    Check(defaultBright == 50 && !freshBright.IsDimmed,
        "Brightness toggle from 0% with no saved level restores default 50%");

    // Brightness: user slider drag >0 updates lastNonZeroBrightness and clears isDimmed
    _ = state.ToggleBrightness(currentBrightness: 80);
    Check(state.IsDimmed, "Brightness enters dimmed state before drag");
    state.RecordUserLevel(brightnessMode: true, value: 64);
    Check(!state.IsDimmed && state.LastNonZeroBrightness == 64,
        "User brightness slider drag >0 updates lastNonZeroBrightness=64 and clears isDimmed");
    Check(state.ToggleBrightness(currentBrightness: 64) == 0 && state.IsDimmed,
        "Subsequent brightness toggle dims to 0%");
    Check(state.ToggleBrightness(currentBrightness: 0) == 64 && !state.IsDimmed,
        "Subsequent brightness restore returns dragged 64%");

    // Source-contract guards for QuickLevels.cs and HardwareSliderService.cs
    var appRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Scout.App"));
    var quickLevelsSource = File.ReadAllText(Path.Combine(appRoot, "Musica","QuickLevels.cs"));
    Check(quickLevelsSource.Contains("LastNonZeroVolume", StringComparison.Ordinal)
        && quickLevelsSource.Contains("LastNonZeroBrightness", StringComparison.Ordinal)
        && quickLevelsSource.Contains("IsDimmed", StringComparison.Ordinal)
        && quickLevelsSource.Contains("DefaultRestorePercent = 50", StringComparison.Ordinal)
        && quickLevelsSource.Contains("ToggleLevelIcon()", StringComparison.Ordinal),
        "QuickLevels.cs implements Volume mute/restore and Brightness dim/restore with default 50%");

    var hwSource = File.ReadAllText(Path.Combine(appRoot, "Musica","HardwareSliderService.cs"));
    Check(hwSource.Contains("volatile HardwareLevelsSnapshot _currentLevels", StringComparison.Ordinal)
        && hwSource.Contains("CurrentLevels => _currentLevels;", StringComparison.Ordinal)
        && hwSource.Contains("TrySetVolumeAndMuteAsync", StringComparison.Ordinal),
        "HardwareSliderService.cs exposes lock-free cached CurrentLevels and atomic TrySetVolumeAndMuteAsync");
}

// 12. The widgets drawn by Scout
{
    var now = new DateTime(2026, 12, 26, 11, 5, 0);
    var spanish = System.Globalization.CultureInfo.GetCultureInfo("es-MX");
    PdfViewPosition Left(int page, int pages, int hoursAgo, long stamp = 7) => new(stamp, page, 0.2, 1, false, pages, now.AddHours(-hoursAgo));
    long? Stamp(string path) => path == "gone.pdf" ? null : 7;
    ReadingItem? Pick(params (string Path, PdfViewPosition Position)[] all) =>
        OwnWidgets.KeepReading(all.Select(p => KeyValuePair.Create(p.Path, p.Position)), Stamp);

    Check(Pick(("a.pdf", Left(2, 12, 5)), ("b.pdf", Left(4, 9, 1))) is { Path: "b.pdf", Page: 5, Pages: 9 }, "Keep reading offers the last document, with its page counted from one");
    Check(Pick(("done.pdf", Left(11, 12, 1)), ("a.pdf", Left(2, 12, 5)))?.Path == "a.pdf", "A finished document gives way to the previous one");
    Check(Pick(("opened.pdf", Left(0, 12, 1))) is null, "A document left on its first page was not being read");
    Check(Pick(("second.pdf", Left(1, 3, 1)))?.Page == 2, "The second page of three still counts");
    Check(Pick(("gone.pdf", Left(2, 12, 1)), ("changed.pdf", Left(2, 12, 2, stamp: 3))) is null, "Moved, deleted or changed files are not offered");
    Check(Pick(("old.pdf", new PdfViewPosition(7, 2, 0, 1, false))) is null, "Positions saved by an older Scout have no pages nor date and are skipped");
    var saved = System.Text.Json.JsonSerializer.Deserialize<PdfViewPosition>("""{"Stamp":7,"Page":2,"Fraction":0.5,"Zoom":1,"Sidebar":true}""");
    Check(saved is { Page: 2, Sidebar: true, Pages: 0, ReadAt: null }, "Older settings still load");

    Check(OwnWidgets.When(now.AddHours(-1), now, spanish).StartsWith("hoy, "), "Earlier today");
    Check(OwnWidgets.When(now.AddHours(-12), now, spanish).StartsWith("ayer, "), "Last night is yesterday, even if less than a day ago");
    Check(OwnWidgets.When(now.AddDays(-3), now, spanish) == "miércoles", "This week, the day");

    var download = new ScoutTask(ScoutTaskKind.Download, "d", "", 0.1);
    var meaning = new ScoutTask(ScoutTaskKind.Meaning, "m", "", 0.5);
    Check(OwnWidgets.Foremost([]) is null, "Nothing running, no widget");
    Check(OwnWidgets.Foremost([meaning, download]) is { Kind: ScoutTaskKind.Download, Others: 1 }, "One task is shown and the others are counted");
    Check(OwnWidgets.Foremost([download with { Failed = true }, meaning])?.Kind == ScoutTaskKind.Meaning, "What runs goes before what failed");

    Check(OwnWidgets.Free(121L << 30, false) == "121 GB libres", "Free space");
    var laptop = new MachineState("C", 1, 2, 0.41, TimeSpan.FromMinutes(130));
    Check(OwnWidgets.Battery(laptop, false) == "41 % · 2 h 10 min", "Battery shows its percentage and the time left when Windows knows it");
    Check(OwnWidgets.Battery(laptop with { Left = null }, false) == "41 %", "Otherwise only the percentage");
    var steady = new SteadyTime(); var minute = new DateTime(2026, 12, 28, 2, 0, 0, DateTimeKind.Utc);
    TimeSpan? After(params int[] readings) { foreach (int left in readings) { minute = minute.AddMinutes(1); steady.Hear(TimeSpan.FromMinutes(left), minute); } return steady.Left(minute); }
    Check(After(606) is null && After(75, 80, 78) is null, "A time that jumps from ten hours to one is not said");
    Check(After(77, 76, 75, 74, 73, 73, 72, 72, 71, 70) == TimeSpan.FromMinutes(75), "Once it has held for a while it is, without false precision");
    steady.Hear(null, minute); Check(steady.Left(minute) is null && After(75, 75) is null, "Plugged in and out again, it starts over");
    Check(new MachineState("C", 1, 4).FreeShare == 0.25 && new MachineState("C", 0, 0).FreeShare == 0, "The drive bar shows what is free, as its text says");
    Check(OwnWidgets.Battery(laptop with { Charging = true }, false) == "41 %, cargando", "And says that it is charging");
}

// A song asked for by its name, typed or said
{
    void Asks(string text, string song, string? page) =>
        Check(MusicOrder.Parse(text) is { } read && read.Song == song && read.Page?.Id == page, $"«{text}» asks for «{song}» ({MusicOrder.Parse(text)})");
    Asks("oye Scout, reproduce Noche de verano en Spotify", "Noche de verano", "spotify-web");
    Asks("Reproduce Noche de verano en Spotify.", "Noche de verano", "spotify-web");
    Asks("reproduce noche de verano, en espotifai", "noche de verano", "spotify-web");
    Asks("pon Noche de verano en Apple Music", "Noche de verano", "apple-music-web");
    Asks("pon música de Los Faroles en YouTube Music por favor", "Los Faroles", "youtube-music");
    Asks("busca Corazón en you tube music", "Corazón", "youtube-music");
    Asks("abre Spotify y pon Noche de verano", "Noche de verano", "spotify-web");
    Asks("play Summer in the City on Spotify", "Summer in the City", "spotify-web");
    Asks("reproduce Bailando en la lluvia", "Bailando en la lluvia", null);
    Asks("reproduce la canción Noche de verano", "Noche de verano", null);
    Asks("pon una canción de Los Faroles", "Los Faroles", null);
    Asks("play music by The Lanterns", "The Lanterns", null);
    // Other ways of asking, an artist alone, and what the dictation writes when it mishears
    Asks("Reproduces la bon armado en YouTube Music", "Eslabon Armado", "youtube-music");
    Asks("reproduce Eslabón Armado", "Eslabon Armado", null);
    Asks("pon a Shakira", "Shakira", null);
    Asks("quiero escuchar Coldplay", "Coldplay", null);
    Asks("¿Puedes poner Bad Bunny en Spotify?", "Bad Bunny", "spotify-web");
    Asks("en Spotify pon Noche de verano", "Noche de verano", "spotify-web");
    Asks("reproduce en YouTube Music Noche de verano", "Noche de verano", "youtube-music");
    Asks("Se produce noche de verano en Spotify", "noche de verano", "spotify-web");
    Asks("Con música de Los Faroles en Napole Music", "Los Faroles", "apple-music-web");
    Asks("Pon la cafeta Cuba en YouTube Music", "Café Tacvba", "youtube-music");
    Asks("reproduce La Llorona de natalia, la forcade", "La Llorona de Natalia Lafourcade", null);
    Asks("reproduce A Dios le pido", "A Dios le pido", null);
    Asks("reproduce Serena", "Serena", null);
    Check(MusicOrder.Parse("busca Corazón en Spotify") is { Plays: false } && MusicOrder.Parse("abre Spotify y busca Corazón") is { Plays: false }, "«busca» only looks for it");
    foreach (var text in new[] { "reproduce Corazón en Spotify", "pon a Shakira", "abre Spotify y pon Corazón", "reproduce Corazón", "Pon la cafeta Cuba en YouTube Music", "quiero escuchar Coldplay" })
        Check(MusicOrder.Parse(text) is { Plays: true }, $"«{text}» asks for it to sound");
    foreach (var text in new[] { "", "con música de fondo", "se produce acero en México", "una factura en Spotify", "pon a cargar el celular", "toca pagar la luz", "reproduce el video de Shakira", "reproduce", "reproduce música", "reproduce la música", "reproduce la siguiente canción", "pon música", "pon la música en Spotify", "play", "play store", "pon Spotify", "abre Spotify",
        "pon el modo oscuro", "busca Noche de verano", "reproduce el video de la boda", "reproduce boda.mp4", "reproduce tacos en YouTube", "sube el volumen al 60", "presupuesto en Spotify" })
        Check(MusicOrder.Parse(text) is null, $"«{text}» does not ask for a song ({MusicOrder.Parse(text)})");

    Check(MusicOrder.Address("spotify-web", "Ámame / 50 % & más?") == "https://open.spotify.com/search/%C3%81mame%20%2F%2050%20%25%20%26%20m%C3%A1s%3F", "What was said cannot change the address");
    Check(MusicOrder.Address("apple-music-web", "a b", "MX") == "https://music.apple.com/mx/search?term=a%20b" && MusicOrder.Address("apple-music-web", "a", "419") == "https://music.apple.com/us/search?term=a", "Apple Music opens the shop of the country");
    Check(MusicOrder.Address("youtube-music", "a b") == "https://music.youtube.com/search?q=a%20b" && MusicOrder.Address("whatsapp-web", "a") is null, "Only the pages of music are searched");
    foreach (var page in WebWidgetCatalog.Presets.Where(MusicOrder.IsMusic))
        Check(WebWidgetCatalog.IsAllowedWidgetUrl(page.Url) && new Uri(MusicOrder.Address(page.Id, "a")!).Host == new Uri(page.Url).Host, $"{page.Title} is searched on its own site");

    Check(MusicOrder.Usual("youtube-music", ["spotify-web", "youtube-music"])?.Id == "youtube-music", "With no page named, the last one used");
    Check(MusicOrder.Usual("youtube-music", ["whatsapp-web", "spotify-web"])?.Id == "spotify-web", "One that was turned off gives way to one that is on");
    Check(MusicOrder.Usual("youtube-music", [])?.Id == "youtube-music" && MusicOrder.Usual(null, ["whatsapp-web"]) is null && MusicOrder.Usual("whatsapp-web", []) is null, "And with none, nowhere is made up");
    Check(MusicOrder.Others(WebWidgetCatalog.FindById("spotify-web")!, ["youtube-music", "whatsapp-web", "spotify-web"]).Select(p => p.Id).SequenceEqual(["youtube-music"]), "The other pages offered are of music, and are on");

    const string old = "https://open.spotify.com/search/a", fresh = "https://open.spotify.com/search/b";
    int Looks(SongWait wait, int silent, string? at)
    {
        for (int i = 0; i < silent; i++) if (wait.Plays(false, at)) return -1;
        for (int i = 1; i <= 100; i++) if (wait.Plays(true, at)) return i;
        return 0;
    }
    Check(Looks(new SongWait(null), 4, fresh) == SongWait.Sure, "A song that starts is noticed");
    Check(Looks(new SongWait(old), 0, old) == 0, "The song before is not taken for the new one");
    Check(Looks(new SongWait(old), 0, fresh) == SongWait.SureOverAnother, "Nor its last echo, once the page moved on");
    Check(Looks(new SongWait(old), 1, old) == SongWait.Sure, "Looking again for the same song also counts");
    var click = new SongWait(null);
    Check(!click.Plays(false, fresh) && !click.Plays(true, fresh) && !click.Plays(false, fresh) && Looks(click, 0, fresh) == SongWait.Sure, "A short sound is not a song");
    string last = Path.Combine(Path.GetTempPath(), "scout-music-" + Guid.NewGuid().ToString("N") + ".txt");
    new LastMusicPage(last).Use(WebWidgetCatalog.FindById("apple-music-web")!);
    new LastMusicPage(last).Use(WebWidgetCatalog.FindById("whatsapp-web")!);
    Check(new LastMusicPage(last).Id == "apple-music-web" && File.ReadAllText(last) == "apple-music-web", "The last page of music is remembered, and nothing else");
    File.Delete(last);
}

// 12b. The page of Scout behind the music
{
    NowPlayingSnapshot Song(string app, string title, bool playing = true) => NowPlayingSnapshot.Empty with { IsAvailable = true, SourceAppId = app, Title = title, PlaybackState = playing ? MediaPlaybackState.Playing : MediaPlaybackState.Paused };
    PlayingPages.Heard music = new("youtube-music", "Clair de Lune", true), chat = new("whatsapp-web", "WhatsApp", false), quiet = new("spotify-web", "Spotify", false);
    Check(!PlayingPages.MayBePage("Spotify.exe") && !PlayingPages.MayBePage("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App") && PlayingPages.MayBePage("MSEdge") && PlayingPages.MayBePage("msedgewebview2.exe"), "Only a browser may be a page of Scout");
    Check(PlayingPages.IsMusicApp("Spotify.exe") && PlayingPages.IsMusicApp("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App") && !PlayingPages.IsMusicApp("MSEdge") && !PlayingPages.IsMusicApp("Chrome") && !PlayingPages.IsMusicApp("vlc.exe"), "Only an application made for music is paused by another music");
    Check(PlayingPages.Find(Song("MSEdge", "Clair de Lune"), [chat, music], null) == "youtube-music", "The page that says the same song is the one");
    Check(PlayingPages.Find(Song("MSEdge", "Another song"), [chat, music], null) is null, "The user's own Edge is not taken for a page of Scout");
    Check(PlayingPages.Find(Song("msedgewebview2.exe", "Another song"), [chat, music], null) == "youtube-music", "The browser inside Scout is the only page playing");
    Check(PlayingPages.Find(Song("msedgewebview2.exe", "Clair de Lune", false), [chat, quiet], "spotify-web") == "spotify-web", "In pause it is still the last one");
    Check(PlayingPages.Find(Song("msedgewebview2.exe", "Clair de Lune", false), [chat], "spotify-web") is null, "A page that was closed is not opened again");
}

// 13. The timer: what counts as one, and a countdown that keeps the hour it ends
{
    void Reads(string text, int seconds, string? name = null) =>
        Check(TimerText.Parse(text) is { } read && read.Time == TimeSpan.FromSeconds(seconds) && read.Name == name, $"«{text}» is a timer");
    Reads("25 min", 1500); Reads("25min", 1500); Reads("25 minutos", 1500); Reads("5 m", 300); Reads("90 s", 90); Reads("90 segundos", 90);
    Reads("1 h 30", 5400); Reads("1h30", 5400); Reads("2 horas", 7200); Reads("1 hora y 15 minutos", 4500); Reads("1 hora y media", 5400);
    Reads("25 min estudio", 1500, "estudio"); Reads("10 min de pan", 600, "pan"); Reads("1 h 30 repaso", 5400, "repaso"); Reads("1 h 20 min 30 s", 4830); Reads("1 h 40 segundos", 3640); Reads("20 minutes for tea", 1200, "tea");
    foreach (var text in new[] { "", "25", "25 de diciembre", "informe 25 min", "2026", "0 min", "30 h", "10 mm", "3 mosqueteros", "1 hoja", "7 samuráis", "media hora", "min" })
        Check(TimerText.Parse(text) is null, $"«{text}» is still a search");
    Reads("temporizador 25 min", 1500); Reads("Temporizador de 10 minutos", 600); Reads("temporizador 10", 600); Reads("pon un temporizador de 5 min pasta", 300, "pasta"); Reads("timer 90 s", 90); Reads("set a timer for 1 h 30", 5400);
    foreach (var text in new[] { "temporizador", "Timer ", "pon un temporizador", "temporizador de" })
        Check(TimerText.Asks(text) && TimerText.Parse(text) is null, $"«{text}» asks for a timer without a time");
    foreach (var text in new[] { "temporizadores", "timers.xlsx", "informe temporizador", "temporizador cocina", "25 min" })
        Check(!TimerText.Asks(text), $"«{text}» does not open the timer");
    void Said(string text, int seconds, string? name = null) =>
        Check(TimerText.Ordered(text) is { } read && read.Time == TimeSpan.FromSeconds(seconds) && read.Name == name, $"«{text}» said is a timer");
    Said("Pon un temporizador de 10 minutos.", 600); Said("¿Puedes poner un temporizador de cinco minutos, por favor?", 300); Said("Quiero que pongas un temporizador de diez minutos", 600); Said("¿Ponme un temporizador de diez minutos?", 600); Said("Temporizador de media hora", 1800); Said("pon un temporizador de una hora y media", 5400);
    Said("Avísame en veinticinco minutos.", 1500); Said("avísame dentro de una hora", 3600); Said("pon un temporizador de cinco minutos para la pasta", 300, "la pasta"); Said("Set a timer for twenty five minutes.", 1500); Said("remind me in half an hour", 1800);
    foreach (var text in new[] { "25 min", "pon música", "avísame", "avísame cuando llegue", "abre el temporizador" })
        Check(TimerText.Ordered(text) is null && !TimerText.Asks(text), $"«{text}» said is another order");

    // A profile from before the widgets: the ones of Scout are on, and nothing the user had is lost.
    string old = Path.Combine(Path.GetTempPath(), "scout-old-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(old);
    File.WriteAllText(Path.Combine(old, "settings.json"), """{"IdentityVersion":1,"Theme":"Oscuro","EnabledWebWidgets":["whatsapp-web"]}""");
    var before = ScoutSettings.Load(old); before.Save(old); var after = ScoutSettings.Load(old);
    Check(after.EnabledOwnWidgets.SequenceEqual(["reading", "tasks", "machine", "timer", "agenda"]) && after.EnabledWebWidgets.SequenceEqual(["whatsapp-web"]), "An older profile gets the widgets of Scout");
    Directory.Delete(old, true);
    Check(TimerText.Parse("temporizador cocina") is null, "A file about timers is still a search");

    var now = new DateTime(2026, 12, 26, 16, 5, 0, DateTimeKind.Utc);
    var timer = new ScoutTimer(() => now);
    Check(!timer.Active && !timer.Due, "A timer starts at rest");
    timer.Start(TimeSpan.FromMinutes(25), "estudio");
    now = now.AddSeconds(396);
    Check(TimerWords.Clock(timer.Left) == "18:24" && TimerWords.Detail(timer, false) == "Quedan de 25 minutos · Estudio", "The countdown reads as in the manual");
    timer.Pause(); now = now.AddHours(1);
    Check(timer.Paused && !timer.Due && TimerWords.Clock(timer.Left) == "18:24", "Paused, it does not move");
    timer.Resume(); now = now.AddMinutes(18).AddSeconds(23);
    Check(!timer.Due && TimerWords.Clock(timer.Left) == "0:01", "It goes on from where it was");
    now = now.AddSeconds(1);
    Check(timer.Due && TimerWords.Over(timer, false) == "25 minutos · estudio", "It ends at its hour");
    now = now.AddMinutes(12);
    Check(timer.Due && TimerWords.Over(timer, false) == "25 minutos, hace 12 min · estudio", "After a sleep it says how long ago it ended");
    timer.Pause();
    Check(timer.Due, "What is over cannot be paused");
    timer.Restart();
    Check(!timer.Due && timer.Left == TimeSpan.FromMinutes(25), "It starts again with the same time");
    timer.Clear();
    Check(!timer.Active && !timer.Due, "Touching the notice removes it");
    // Closing Scout: the countdown is written down and taken up again.
    string file = Path.Combine(Path.GetTempPath(), "scout-timer-" + Guid.NewGuid().ToString("N") + ".json");
    int changes = 0;
    timer.Changed += () => { changes++; TimerFile.Write(file, timer.Keep()); };
    ScoutTimer Reopened(out bool taken) { var other = new ScoutTimer(() => now); taken = other.Restore(TimerFile.Read(file)); return other; }
    timer.Start(TimeSpan.FromMinutes(25), "estudio"); now = now.AddMinutes(10);
    Check(Reopened(out bool went) is { Left.TotalMinutes: 15, Name: "estudio", Paused: false } && went, "The countdown goes on after closing Scout");
    timer.Pause(); now = now.AddHours(3);
    Check(Reopened(out went) is { Left.TotalMinutes: 15, Paused: true } && went, "Paused, it is still paused");
    timer.Resume(); now = now.AddMinutes(27);
    Check(TimerWords.Over(Reopened(out went), false) == "25 minutos, hace 12 min · estudio" && went, "If it ended meanwhile, it says how long ago");
    now = now.AddDays(2);
    Check(!Reopened(out went).Active && !went, "One from the day before yesterday is forgotten");
    timer.Clear();
    Check(!File.Exists(file) && !Reopened(out went).Active && changes == 4, "Removed, nothing is left on disk");
    File.WriteAllText(file, "{roto");
    Check(!Reopened(out went).Active && !went, "A damaged file is as if there were none");
    File.WriteAllText(file, "{\"Ends\":\"2020-01-01T00:00:00Z\",\"Total\":\"-00:05:00\"}");
    Check(!Reopened(out went).Active, "Nor is a time that cannot be");
    File.Delete(file);
    Check(TimerWords.Length(TimeSpan.FromMinutes(90), false) == "1 hora y 30 minutos" && TimerWords.Length(TimeSpan.FromSeconds(90), false) == "90 segundos" && TimerWords.Length(TimeSpan.FromMinutes(1), true) == "1 minute", "Lengths are written out");
    Check(TimerWords.Clock(TimeSpan.FromMinutes(65)) == "1:05:00", "Hours show when there are any");
    var spanish = System.Globalization.CultureInfo.GetCultureInfo("es-MX");
    Check(TimerWords.OfferDetail("estudio", new DateTime(2026, 12, 26, 11, 30, 0), spanish).StartsWith("estudio · termina a las 11:30") && TimerWords.OfferDetail(null, new DateTime(2026, 12, 26, 13, 5, 0), spanish).StartsWith("Termina a la "), "The offer says when it ends");
}

// 14. The size of each web page
{
    string folder = Path.Combine(Path.GetTempPath(), "scout-widgets-" + Guid.NewGuid().ToString("N")), file = Path.Combine(folder, "sizes.json");
    try
    {
        var sizes = new WebWidgetState(file);
        Check(sizes.SizeOf("apple-music-web") == new WebWidgetState.Size(400, 520), "A page opens at 400 by 520 the first time");
        Check(sizes.SizeOf("spotify-web") == new WebWidgetState.Size(640, 620) && sizes.SizeOf("whatsapp-web") == new WebWidgetState.Size(780, 620), "The pages made for a wide window open wider");
        Directory.CreateDirectory(folder); File.WriteAllText(file, "{\"spotify-web\":{\"Width\":400,\"Height\":520}}");
        Check(new WebWidgetState(file) is var old && old.Opened("spotify-web") && old.SizeOf("spotify-web").Width == 640, "The old first size, that nobody chose, does not stay");
        sizes.Keep("spotify-web", 512.4, 700); sizes.Keep("whatsapp-web", 10, double.NaN);
        var again = new WebWidgetState(file);
        Check(again.SizeOf("SPOTIFY-WEB") == new WebWidgetState.Size(512, 700), "Each page remembers its size");
        Check(again.SizeOf("whatsapp-web") == new WebWidgetState.Size(558, 620), "A size that makes no sense is corrected");
        Check(WebWidgetState.LeastWidthOf("spotify-web") == 510 && WebWidgetState.LeastWidthOf("whatsapp-web") == 558 && WebWidgetState.LeastWidthOf("youtube-music") == 320, "No window gets so narrow that its page is cut");
        Check(again.SizeOf("google-calendar") == new WebWidgetState.Size(400, 520), "The size of one page does not reach the others");
        Check(!sizes.Opened("google-calendar") && sizes.Opened("spotify-web"), "It knows which pages have been opened");
        sizes.MarkOpened("google-calendar"); sizes.MarkOpened("spotify-web");
        Check(sizes.Opened("google-calendar") && sizes.SizeOf("spotify-web").Width == 512, "Opening a page again does not lose its size");
        File.WriteAllText(file, "{ broken");
        File.WriteAllText(file, "{\"whatsapp-web\":{\"Width\":520,\"Height\":560},\"spotify-web\":{\"Width\":700,\"Height\":600}}");
        Check(new WebWidgetState(file) is var older && older.SizeOf("whatsapp-web") == new WebWidgetState.Size(780, 620) && older.SizeOf("spotify-web") == new WebWidgetState.Size(700, 600), "The first size of before grows, and one chosen by hand stays");
        File.WriteAllText(file, "{\"whatsapp-web\":{\"Width\":640,\"Height\":620}}");
        Check(new WebWidgetState(file).SizeOf("whatsapp-web").Width == 780, "The one that left the chats of WhatsApp cut grows too");
        File.WriteAllText(file, "{\"whatsapp-web\":{\"Width\":660,\"Height\":700}}");
        Check(new WebWidgetState(file).SizeOf("whatsapp-web") == new WebWidgetState.Size(660, 700), "Unless the user had chosen another");
        File.WriteAllText(file, "{");
        Check(new WebWidgetState(file).SizeOf("spotify-web") == new WebWidgetState.Size(640, 620), "A damaged file goes back to the first size");
    }
    finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
}

// 14b. How a page fits in its place, and where its links go
{
    // When a page that arrived can be used: [things to use, something says it loads, pieces, asked for].
    static int Looks(params int[][] seen) { var calm = new PageCalm(); for (int at = 0; at < seen.Length; at++) if (calm.Look(seen[at])) return at + 1; return 0; }
    static int[][] Same(int times, params int[] page) => Enumerable.Repeat(page, times).ToArray();
    Check(Looks(Same(40, 0, 0, 12, 4, 0)) == 0, "A page with nothing to use yet is not ready");
    Check(Looks(Same(40, 2, 1, 60, 4, 6)) == 0, "Nor one that says it is still loading");
    Check(Looks(Same(9, 3, 0, 60, 4, 6)) == 4, "A small page, like a sign-in, is ready as soon as it is still");
    Check(Looks(Same(9, 20, 1, 900, 80, 20)) == 3, "Something that turns in a page full of things does not hold it");
    Check(Looks([.. Enumerable.Range(1, 6).Select(n => new[] { 5, 0, n * 100, n * 10, 6 }), .. Same(9, 5, 0, 700, 70, 6)]) == 10, "While it grows it is not ready");
    Check(PageCalm.Read("[3,0,60,4,7]") is [3, 0, 60, 4, 7] && PageCalm.Read("null") is null && PageCalm.Read("\"x\"") is null && PageCalm.Read("[1]") is null, "Whatever a page answers is read with care");
    Check(PageCalm.Missing([-1, 0, 0, 0, 0]) && !PageCalm.Missing([0, 0, 0, 0, 0]), "The notice of the browser is not an empty page");
    Check(Looks(Same(12, 9, 0, 700, 70, 1)) == 0 && Looks(Same(40, 9, 0, 700, 70, 1)) == 17, "A frame with nothing in the middle waits longer, though not for ever");
    Check(Looks([.. Enumerable.Range(1, 9).Select(n => new[] { 20, 0, n * 900, n * 40, 24 })]) == 3, "A page plainly drawn is ready even if it never stops loading");
    var busy = new PageCalm();
    Check(!busy.Drew && !busy.Look([20, 0, 8000, 80, 36]) && busy.Drew, "One look is enough to know that it is drawn, and then it is not waited for if it stops answering");
    Check(!busy.Look([3, 0, 60, 4, 7]) && !busy.Drew, "A sign-in that takes its place is waited for again");
    var log = new PagePlayerLog();
    static string Told(string id, params string[] said) => System.Text.Json.JsonSerializer.Serialize(new { playerId = id, events = said.Select(value => new { timestamp = 1.0, value }) });
    static string Tracks(string id, string tracks) => System.Text.Json.JsonSerializer.Serialize(new { playerId = id, properties = new[] { new { name = "kBitrate", value = "128017" }, new { name = "kAudioTracks", value = tracks } } });
    Check(!log.Events(Told("a", "{\"event\":\"kPlay\"}", "{\"duration\":200.5,\"event\":\"kDurationChanged\"}")) && !log.Playing, "A player with nothing to hear is not a song");
    Check(log.Properties(Tracks("a", "[{\"codec\":\"aac\"}]")) && log is { Playing: true, Longest: 200.5 }, "With sound it starts, whoever plays it");
    Check(!log.Events(Told("a", "{\"event\":\"kPause\"}")) && !log.Playing && log.Longest == 0 && log.Events(Told("a", "{\"event\":\"kPlay\"}")), "It stops and starts again");
    Check(!log.Events(Told("a", "{\"event\":\"kEnded\"}")) && log.Playing, "A song that repeats reaches its end and goes on");
    Check(log.Events("{\"playerId\":\"a\",\"events\":[{\"timestamp\":8.2,\"value\":\"{\\\"event\\\":\\\"kPlay\\\"}\"},{\"timestamp\":8.1,\"value\":\"{\\\"event\\\":\\\"kPause\\\"}\"}]}") && log.Playing, "Paused and played again at once, it plays, whatever comes first");
    Check(!log.Properties(Tracks("b", "[]")) && !log.Events(Told("b", "{\"event\":\"kPlay\"}")), "A moving cover is silent");
    Check(!log.Events(Told("a", "{\"event\":\"kWebMediaPlayerDestroyed\"}")) && !log.Playing && !log.Events("not told") && !log.Events("{}"), "One that is gone does not play, and what is not understood is left");
    Check(PageStep.SameSite("https://music.apple.com/mx/home", "https://music.apple.com/library") && !PageStep.SameSite("https://accounts.google.com/", "https://music.youtube.com/") && !PageStep.SameSite(null, "https://music.apple.com/"), "Only inside the same site is a link of the page looked for");
    var fit = new PageFit();
    fit.Visit("https://open.spotify.com/search/x");
    Check(Math.Abs(fit.Zoom(530) - 530 / 800.0) < 1e-9 && fit.Zoom(800) == 1 && fit.Zoom(1200) == 1, "A wide page shrinks to fit, and grows back with its place");
    Check(fit.Zoom(300) == PageFit.Least, "It never shrinks until it cannot be read");
    Check(!fit.Learn("[812,370]") && fit.Zoom(800) == 1, "A few pixels out do not count");
    fit.Choose(fit.Zoom(600) * 1.2, 600);
    Check(Math.Abs(fit.Zoom(600) - 0.9) < 1e-9 && Math.Abs(fit.Zoom(400) - 0.72) < 1e-9, "What the user enlarged stays larger at another size");
    fit.Restore(); Check(fit.Zoom(600) == 0.75, "And goes back when asked");
    fit.Visit("https://web.whatsapp.com/");
    // In its first window: the rail and the list take 53 % of the page, and a photo in a chat needs some 400.
    double chat = (780 - WebWidgetState.Sides) / fit.Zoom(780 - WebWidgetState.Sides) * 0.47;
    Check(chat >= 400 && fit.Zoom(780 - WebWidgetState.Sides) > 0.8, $"A chat of WhatsApp has room for its photos and can still be read ({chat:0})");
    fit.Visit("https://accounts.spotify.com/login"); Check(fit.Zoom(370) == 1, "The sign-in of a wide page is not shrunk");
    fit.Visit("https://calendar.google.com/"); Check(fit.Zoom(370) == 1, "Unknown, a page is left as it is");
    Check(!fit.Learn(null) && !fit.Learn("null") && !fit.Learn("{}") && !fit.Learn("[370,370]") && !fit.Learn("[90000,370]"), "An answer that makes no sense changes nothing");
    Check(fit.Learn("[500,370]") && Math.Abs(fit.Zoom(370) - 0.74) < 1e-9, "It learns the width a page asks for");
    fit.Visit("https://www.google.com/"); fit.Visit("https://calendar.google.com/"); Check(Math.Abs(fit.Zoom(370) - 0.74) < 1e-9, "And remembers it on the way back");

    var wish = new SizeWish();
    Check(wish.Fit(900, 700) == 700 && wish.Of(700) == 900, "A small screen cuts a window without changing the size that the user chose");
    Check(wish.Fit(700, 1000) == 900 && wish.Of(900) == 900, "And with room it goes back to it");
    wish.Fit(900, 700); Check(wish.Of(640) == 640, "A size chosen by hand afterwards is the one that counts");

    Check(PageLinks.For("spotify-web", "https://www.spotify.com/account", true) == PageLinks.Way.InScout, "A link of the same service stays in Scout, where its session is");
    Check(PageLinks.For("apple-music-web", "about:blank", true) == PageLinks.Way.InScout && PageLinks.For("apple-music-web", "", true) == PageLinks.Way.InScout, "A window that opens empty is not lost");
    Check(PageLinks.For("whatsapp-web", "https://example.com/nota", true) == PageLinks.Way.Outside && PageLinks.For("whatsapp-web", "https://notwhatsapp.com/", true) == PageLinks.Way.Outside, "Any other goes to the browser of the user");
    Check(PageLinks.For("spotify-web", "https://www.spotify.com/", false) == PageLinks.Way.Nowhere && PageLinks.For("whatsapp-web", "file:///c:/x", true) == PageLinks.Way.Nowhere, "Nobody asked, or it is not a page: nothing opens");
}

// 14c. The welcome of the pages of music
{
    foreach (var page in WebWidgetCatalog.Presets)
    {
        var places = MusicPlaces.Of(page);
        Check(places.Count == (MusicOrder.IsMusic(page) ? 3 : 0), page.Title + (places.Count > 0 ? " has three shortcuts" : " has no shortcuts of music"));
        Check(places.All(place => WebWidgetCatalog.IsAllowedWidgetUrl(place.Address) && new Uri(place.Address).Host == new Uri(page.Url).Host && MusicPlaces.Name(place.Kind, false).Length > 0), page.Title + ": its shortcuts stay in the service");
    }
}

// 14d. The welcome of the calendars
{
    foreach (var page in WebWidgetCatalog.Presets)
    {
        string? compose = CalendarPlaces.NewEvent(page);
        Check(compose is not null == (page.IconKey == "calendar"), page.Title + (compose is null ? " has no welcome of a calendar" : " knows where a new event is written"));
        if (compose is not null) Check(WebWidgetCatalog.IsAllowedWidgetUrl(compose) && new Uri(compose).Host == new Uri(page.Url).Host, page.Title + ": a new event stays in the service");
    }
    Check(CalendarPlaces.Keeper("https://calendar.google.com/calendar/ical/x/private-y/basic.ics") == "google-calendar" && CalendarPlaces.Keeper("https://outlook.live.com/owa/calendar/x/y/calendar.ics") == "outlook-calendar" && CalendarPlaces.Keeper("https://outlook.office365.com/owa/calendar/x/calendar.ics") == "outlook-calendar", "Each link is known by its service");
    Check(CalendarPlaces.Keeper("https://calendar.google.com.example.org/basic.ics") is null && CalendarPlaces.Keeper("https://p01-caldav.icloud.com/x") is null && CalendarPlaces.Keeper("nada") is null, "One of another service is not taken for ours");
    var at = new DateTime(2026, 12, 27, 11, 5, 0);
    DateTimeOffset Local(DateTime wall) => new(wall, TimeZoneInfo.Local.GetUtcOffset(wall));
    var now = Local(at);
    Appointment One(string title, DateTime wall) => new(title, title, Local(wall));
    var agenda = new[] { One("martes", at.Date.AddDays(2).AddHours(9)), One("junta", at.AddMinutes(25)), One("vieja", at.AddMinutes(-11)), One("mañana", at.Date.AddDays(1).AddHours(9)), One("tarde", at.Date.AddHours(17)), One("recién", at.AddMinutes(-5)) };
    var next = CalendarPlaces.Next(agenda, now);
    Check(next.Select(a => a.Title).SequenceEqual(["recién", "junta", "tarde"]), "Three at most, in order, and what just started stays");
    var spanish = System.Globalization.CultureInfo.GetCultureInfo("es-MX");
    string When(int n) => CalendarPlaces.When(agenda[n], now, spanish);
    string Hour(int n) => agenda[n].Start.LocalDateTime.ToString("t", spanish);
    Check(When(1) == "En 25 minutos · " + Hour(1) && When(5) == "Empezó hace 5 minutos · " + Hour(5) && When(4) == "Hoy · " + Hour(4) && When(3) == "Mañana · " + Hour(3) && When(0) == "Martes 29 · " + Hour(0), "It says when in the words of a person: " + string.Join(", ", new[] { 1, 5, 4, 3, 0 }.Select(When)));
}

// 15. News of the web pages
{
    Check(WebNews.CountFrom("(3) WhatsApp") == 3 && WebNews.CountFrom(" (12+) Correo") == 12 && WebNews.CountFrom("WhatsApp") == 0 && WebNews.CountFrom("Informe (3)") == 0 && WebNews.CountFrom("(2026) Agenda") == 0 && WebNews.CountFrom(null) == 0, "The count is read from the start of the title");
    var now = new DateTime(2026, 12, 26, 16, 0, 0, DateTimeKind.Utc);
    var news = new WebNews(() => now);
    Check(!news.Title("WhatsApp") && !news.Any, "A page without a count has no news");
    Check(news.Title("(2) WhatsApp") && news.Any && news.Unread == 2, "A higher count is announced");
    Check(!news.Title("(2) WhatsApp"), "The same count is not announced twice");
    news.Title("WhatsApp"); now = now.AddSeconds(1);
    Check(!news.Title("(2) WhatsApp") && news.Unread == 2, "A title that blinks is not news again");
    Check(news.Title("(3) WhatsApp"), "One more is");
    news.Seen();
    Check(!news.Any && news.Unread == 3, "What was in front of the user is not news");
    Check(news.Title("(4) WhatsApp") && news.Any, "What comes after is");
    news.Title("(1) WhatsApp"); now = now.AddSeconds(6);
    Check(news.Settle() && news.Unread == 1 && !news.Any, "Read on the phone, it goes away by itself");
    Check(news.Title("(2) WhatsApp"), "And the next one is announced");
    var quiet = new WebNews(() => now);
    Check(quiet.Notice("Calendario") && quiet.Unread == 1 && quiet.Notice("Calendario") && quiet.Unread == 2, "Without a count in the title, each notice of the page adds one");
    var both = new WebNews(() => now);
    both.Title("(5) WhatsApp");
    Check(!both.Notice("(5) WhatsApp") && both.Unread == 5, "A notice already counted in the title is not counted twice");

    both.Seen(); now = now.AddMinutes(1);
    Check(both.Notice("(5) WhatsApp") && both.Any && both.Unread == 5, "Another message in a conversation already counted is announced");
    both.Seen();
    Check(!both.Any, "And seeing it is enough");
    both.Notice("(5) WhatsApp"); both.Title("(4) WhatsApp"); now = now.AddSeconds(6); both.Settle();
    Check(!both.Any, "Read on the phone, it goes away too");

    var music = WebNap.Quiet(TimeSpan.FromSeconds(2), true, 180);
    Check(!music.Sleeps && !music.Leaves && music.Next > TimeSpan.FromMinutes(2), "The silence between two songs neither stops nor closes the page");
    var paused = WebNap.Quiet(TimeSpan.FromMinutes(4), true, 180);
    Check(paused.Sleeps && !paused.Leaves, "Music left paused sleeps, and is still there");
    Check(WebNap.Quiet(TimeSpan.FromMinutes(15), true, 180).Leaves, "And closes in the end");
    Check(WebNap.Quiet(TimeSpan.Zero, false, 180) is { Sleeps: true, Leaves: false } silent && silent.Next == TimeSpan.FromMinutes(3) && WebNap.Quiet(TimeSpan.FromMinutes(3), false, 180).Leaves, "Any other page sleeps at once and closes after three minutes");
    Check(WebWidgetCatalog.Presets.Where(WebNap.Listens).Select(p => p.Id).SequenceEqual(["whatsapp-web"]), "Only the page of messages stays connected");

    Check(WebNap.Every(TimeSpan.FromMinutes(10)) == TimeSpan.FromMinutes(2) && WebNap.Every(TimeSpan.FromHours(2)) == TimeSpan.FromMinutes(5), "It looks every two minutes, and every five after an hour unused");
    var all = WebWidgetCatalog.Presets;
    Check(WebNap.Watched(all, _ => true).Select(p => p.Id).SequenceEqual(["whatsapp-web", "google-calendar"]), "Two pages at most are watched, and never music");
    Check(WebNap.Watched(all, id => id == "outlook-calendar").Single().Id == "outlook-calendar" && WebNap.Watched(all, _ => false).Count == 0, "A page never opened is not watched");
    Check(WebNap.Words(all[0], 1, false) == "1 mensaje sin leer" && WebNap.Words(all[0], 3, false) == "3 mensajes sin leer" && WebNap.Words(all[3], 2, false) == "2 avisos nuevos", "The words agree with the number");
}

// The order of the cards
{
    Check(OwnWidgets.Order([]).SequenceEqual(OwnWidgets.DefaultOrder), "Until the user changes it, the order is the usual one");
    Check(OwnWidgets.Order(["machine", "gone", "timer", "machine"]).SequenceEqual(["agenda", "tasks", "machine", "open", "timer", "notes", "reading", "copied"]), "What was kept is respected, and new cards go after the one they follow");
    Check(OwnWidgets.Arrange(["agenda", "tasks", "timer", "reading", "copied", "machine", "open"], ["machine", "timer", "copied", "open"]).SequenceEqual(["agenda", "tasks", "machine", "reading", "timer", "copied", "open"]), "The cards that are off do not move");
    string folder = Path.Combine(Path.GetTempPath(), "scout-order-" + Guid.NewGuid().ToString("N"));
    var kept = ScoutSettings.Load(folder); kept.WidgetOrder = ["open", "timer"]; kept.Save(folder);
    Check(ScoutSettings.Load(folder).WidgetOrder.SequenceEqual(["open", "timer"]), "The order is remembered");
    Directory.Delete(folder, true);
}

// The tone of the timer and its place on the screen
{
    var fresh = new ScoutSettings();
    Check(fresh is { TimerTone: TimerTones.Wood, TimerOnScreen: true, TimerLeft: false, TimerAcross: null, TimerHeight: 0.75 }, "The timer starts on screen, at the right and with the wooden tone");
    Check(TimerTones.All.Length == 7 && TimerTones.All.All(tone => TimerTones.Label(tone) is not null && TimerTones.Normalize(tone) == tone) && TimerTones.Normalize("bell") == TimerTones.Wood && TimerTones.Normalize(null) == TimerTones.Wood, "Every tone has a name, and an unknown one is the usual");
    string folder = Path.Combine(Path.GetTempPath(), "scout-tone-" + Guid.NewGuid().ToString("N"));
    var kept = ScoutSettings.Load(folder); kept.TimerTone = TimerTones.Harp; kept.TimerToneFile = "a.mp3"; kept.TimerLeft = true; kept.TimerAcross = 0.3; kept.TimerHeight = 0.2; kept.TimerOnScreen = false; kept.Save(folder);
    Check(ScoutSettings.Load(folder) is { TimerTone: TimerTones.Harp, TimerToneFile: "a.mp3", TimerLeft: true, TimerAcross: 0.3, TimerHeight: 0.2, TimerOnScreen: false }, "What the user chose is remembered");
    kept.TimerTone = "gone"; kept.TimerHeight = 7; kept.TimerAcross = -2; kept.Save(folder);
    Check(ScoutSettings.Load(folder) is { TimerTone: TimerTones.Wood, TimerHeight: 1, TimerAcross: 0 }, "A setting that makes no sense does not break it");
    Directory.Delete(folder, true);
}

// Last things copied
{
    var texts = new CopiedTexts();
    int changes = 0;
    texts.Changed += () => changes++;
    foreach (string text in new[] { "a", "b", "c", "d", "e", "f" }) texts.Heard(text, 0);
    Check(texts.Items.SequenceEqual(["f", "e", "d", "c", "b"]), "The last five are kept, newest first");
    texts.Heard("d", 9);
    Check(texts.Items.SequenceEqual(["d", "f", "e", "c", "b"]), "Copying the same again moves it up instead of repeating it");
    changes = 0;
    texts.Heard("d", 10);
    texts.Heard("  \n", 11);
    texts.Heard(new string('x', CopiedTexts.Longest + 1), 12);
    Check(changes == 0 && texts.Items.Count == 5, "The same text, blanks and very long texts change nothing");
    texts.Heard("f \r\n", 13);
    Check(texts.Items.SequenceEqual(["f \r\n", "d", "e", "c", "b"]), "The same words with another space or line at the end are the same text");
    texts.Heard("f", 14); texts.Heard("d", 15); changes = 0;
    texts.PutBack(20, 23);
    texts.Heard("c", 21);
    texts.Heard("c", 23);
    Check(changes == 0 && texts.Items[0] == "d", "What Scout puts back does not move the list");
    texts.Heard("c", 24);
    Check(texts.Items[0] == "c", "The next copy counts again");
    texts.PutBack(uint.MaxValue, 1);
    texts.Heard("z", 0);
    Check(texts.Items[0] == "c", "The number of the clipboard may start over");
    changes = 0;
    texts.Remove("d");
    texts.Remove("never copied");
    Check(changes == 1 && !texts.Items.Contains("d") && texts.Items.Count == 4, "One text can be forgotten without touching the others");
    var three = texts.Items.ToArray();
    int place = texts.Remove(three[1]);
    texts.Restore(three[1], place);
    Check(place == 1 && texts.Items.SequenceEqual(three), "Taking back a removal puts the text in the same place");
    place = texts.Remove(three[2]); texts.Heard(three[2] + " ", 30); texts.Restore(three[2], place);
    Check(texts.Items.Count(text => text.Trim() == three[2].Trim()) == 1, "Copied again before taking it back, it is not repeated");
    texts.Remove("w"); foreach (string text in new[] { "p", "q", "r", "s", "t" }) texts.Add(text);
    texts.Remove("p"); texts.Add("u"); texts.Restore("p", 4);
    Check(texts.Items.Count == CopiedTexts.Kept, "What comes back never makes the list longer than it is");
    texts.Clear();
    Check(texts.Items.Count == 0, "Emptying forgets everything");

    Check(CopiedTexts.Kind(@"C:\Documentos\a.pdf") == CopiedKind.Path && CopiedTexts.Kind("\"D:\\Mis cosas\"") == CopiedKind.Path && CopiedTexts.Kind(@"\\equipo\carpeta") == CopiedKind.Path, "Paths are told apart");
    Check(CopiedTexts.Kind("https://example.com/a?b=1") == CopiedKind.Link, "Links are told apart");
    Check(CopiedTexts.Kind("192.168.4.1") == CopiedKind.Text && CopiedTexts.Kind("mira https://example.com") == CopiedKind.Text && CopiedTexts.Kind("C:\\a\nC:\\b") == CopiedKind.Text, "Everything else is text");
    Check(CopiedTexts.Preview("  uno\r\n\r\n\tdos ") == "uno dos" && CopiedTexts.Preview(new string('x', 900)).Length == CopiedTexts.Shown + 1, "The row shows a single short line");
    Check(!new ScoutSettings().EnabledOwnWidgets.Contains(ScoutSettings.CopiedWidget), "It starts off");
}

// The next appointment
{
    var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Mexico_City");
    IReadOnlyList<Appointment> Read(string events) => Agenda.Read("BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" + events.ReplaceLineEndings("\r\n") + "\r\nEND:VCALENDAR\r\n", At("2026-12-01T00:00Z"), At("2027-01-31T00:00Z"), zone);
    static DateTimeOffset At(string text) => DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
    static string Hours(IEnumerable<Appointment> found) => string.Join(" ", found.Select(a => a.Start.UtcDateTime.ToString("MMdd'T'HHmm")));

    var one = Read("""
        BEGIN:VEVENT
        UID:a
        DTSTART;TZID=America/Mexico_City:20261226T113000
        SUMMARY:Asesoría\, residencia
        LOCATION:Sala 4\, edificio con un nombre tan largo que el calendario lo pa
         rte en dos
        BEGIN:VALARM
        TRIGGER:-PT10M
        SUMMARY:No es la cita
        END:VALARM
        END:VEVENT
        BEGIN:VEVENT
        UID:b
        DTSTART;VALUE=DATE:20261226
        SUMMARY:Todo el día
        END:VEVENT
        BEGIN:VEVENT
        UID:c
        STATUS:CANCELLED
        DTSTART:20261226T100000Z
        END:VEVENT
        """);
    Check(one.Count == 1 && one[0].Title == "Asesoría, residencia" && one[0].Place == "Sala 4, edificio con un nombre tan largo que el calendario lo parte en dos" && one[0].Start == At("2026-12-26T17:30Z"), "Titles, long lines and time zones are read; whole days and cancelled ones stay out");

    var series = Read("""
        BEGIN:VEVENT
        UID:s
        DTSTART;TZID="Central Standard Time (Mexico)":20251202T090000
        RRULE:FREQ=WEEKLY;BYDAY=WE;UNTIL=20261231T000000Z
        EXDATE;TZID=America/Mexico_City:20261209T090000
        SUMMARY:Clase
        END:VEVENT
        BEGIN:VEVENT
        UID:s
        RECURRENCE-ID;TZID=America/Mexico_City:20261216T090000
        DTSTART;TZID=America/Mexico_City:20261217T120000
        SUMMARY:Clase movida
        END:VEVENT
        """);
    Check(Hours(series) == "1202T1500 1217T1800 1223T1500 1230T1500", "A series skips the day removed and follows the one moved");
    Check(Hours(Read("BEGIN:VEVENT\nUID:x\nDTSTART:20200131T100000Z\nRRULE:FREQ=MONTHLY;BYDAY=-1FR\nEND:VEVENT")) == "1225T1000 0129T1000", "The last Friday of the month");
    Check(Hours(Read("BEGIN:VEVENT\nUID:x\nDTSTART:20261224T100000Z\nRRULE:FREQ=DAILY;COUNT=3\nEND:VEVENT")) == "1224T1000 1225T1000 1226T1000", "A number of times");
    Check(Hours(Read("BEGIN:VEVENT\nUID:x\nDTSTART:20261224T100000Z\nRRULE:FREQ=HOURLY\nEND:VEVENT")) == "1224T1000", "What is not understood is not made up");
    Check(Hours(Read("BEGIN:VEVENT\nUID:x\nDTSTART:roto\nEND:VEVENT\nBEGIN:VEVENT\nDTSTART:20261224T100000Z")) == "", "Broken events are left out");
    string? Call(string line) => Read("BEGIN:VEVENT\nUID:x\nDTSTART:20261224T100000Z\n" + line + "\nEND:VEVENT").Single().Call;
    Check(Call("X-GOOGLE-CONFERENCE:https://meet.google.com/abc-defg-hij") == "https://meet.google.com/abc-defg-hij" && Call("DESCRIPTION:Entra aquí:\\nhttps://us02web.zoom.us/j/123?pwd=a1\\nGracias") == "https://us02web.zoom.us/j/123?pwd=a1", "Video calls are found");
    Check(Call("LOCATION:https://meet.google.com.example.com/abc-defg") is null && Call("DESCRIPTION:https://example.com/zoom.us/j/1") is null && Call("LOCATION:http://zoom.us/j/1") is null, "Only the services Scout knows open as a call");
    Check(Agenda.IsCalendar("\uFEFFBEGIN:VCALENDAR") && !Agenda.IsCalendar("<!DOCTYPE html>"), "A page is not a calendar");

    var noon = new DateTimeOffset(new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Local));
    Appointment In(int minutes, string id = "a", string place = "Sala 4", string? call = null) => new(id, "Asesoría", noon.AddMinutes(minutes), place, call);
    Check(AgendaReminder.Next([In(300, "b"), In(25), In(-30, "c")], noon)?.Id == "a" && AgendaReminder.Next([In(-3)], noon) is not null && AgendaReminder.Next([In(60 * 37)], noon) is null, "Next is today's or tomorrow's, and one just started stays a while");
    var reminder = new AgendaReminder();
    Check(reminder.Due([In(11)], noon) is null && reminder.Due([In(11)], noon.AddMinutes(1)) is not null && reminder.Due([In(11)], noon.AddMinutes(2)) is null, "It is said once, ten minutes before");
    reminder.Postpone(In(11), noon.AddMinutes(2));
    Check(reminder.Postponed(In(11)) && reminder.Due([In(11)], noon.AddMinutes(6)) is null && reminder.Due([In(11)], noon.AddMinutes(7)) is not null, "Postponing says it again five minutes later");
    Check(!reminder.CanPostpone(In(11), noon.AddMinutes(7)), "It is not postponed past its start");
    var early = new AgendaReminder();
    early.Postpone(In(25), noon);
    Check(early.NoticeAt(In(25)) == noon.AddMinutes(20), "Postponed early, it moves the notice that was coming");
    Check(new AgendaReminder().Due([In(-20)], noon) is null, "After a long sleep, an old one is not announced");

    var spanish = System.Globalization.CultureInfo.GetCultureInfo("es-MX");
    Check(AgendaWords.Detail(In(25), noon, spanish).EndsWith(", en 25 minutos · Sala 4") && AgendaWords.Detail(In(60 * 20), noon, spanish).StartsWith("mañana, "), "Hour, how long and place");
    Check(AgendaWords.Left(In(1), noon, false) == "en 1 minuto" && AgendaWords.Left(In(0), noon, false) == "ahora" && AgendaWords.Left(In(-2), noon, false) == "empezó hace 2 minutos" && AgendaWords.Left(In(150), noon, false) == "en 2 h 30 min", "How long is left in words");
    Check(AgendaWords.Action(In(5), false) == "Ver mapa" && AgendaWords.Action(In(5, call: "https://meet.google.com/a-b"), false) == "Entrar" && AgendaWords.Action(In(5, place: ""), false) == "", "Map only with a place, and the call goes first");
    Check(AgendaWords.Address(In(5, place: "Sala 4 & más"))!.EndsWith("query=Sala%204%20%26%20m%C3%A1s"), "The place cannot change the address of the map");
}

// What the computer and the tasks have to say, and the session of a page turned off
{
    var battery = new LowAlert(OwnWidgets.BatteryWarns, OwnWidgets.BatteryClears);
    Check(new[] { .40, .16, .15, .10, .20, .14, .25, .15 }.Select(battery.Update).SequenceEqual([false, false, true, false, false, false, false, true]), "It warns at 15 % and again only after going over 25 %");

    var now = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
    var watch = new TaskWatch(() => now);
    watch.Look(["a", "b"]);
    now = now.AddSeconds(20);
    Check(watch.Look(["a"]).Count == 0, "A short task is not news");
    now = now.AddSeconds(20);
    Check(watch.Look([]).Single() == "a" && watch.Look([]).Count == 0, "One of more than 30 seconds is, once");
    Check(OwnWidgets.About(TimeSpan.FromMinutes(40), false) == "unos 40 minutos" && OwnWidgets.About(TimeSpan.FromMinutes(130), false) == "unos 2 h 10 min", "About how long the battery lasts");

    Check(WebSession.Leaving("whatsapp-web", ["spotify-web"]).SequenceEqual(["whatsapp.com"]), "Each page takes its own site with it");
    Check(WebSession.Leaving("youtube-music", ["google-calendar", "youtube-music"]).SequenceEqual(["youtube.com"]) && WebSession.Shared("youtube-music", ["google-calendar"])?.Id == "google-calendar" && WebSession.Shared("whatsapp-web", ["google-calendar"]) is null, "An account that another page uses stays open");
    Check(WebSession.Owns(["google.com"], ".google.com") && WebSession.Owns(["google.com"], "accounts.google.com.mx") && !WebSession.Owns(["google.com"], "notgoogle.com") && !WebSession.Owns(["google.com"], "google.example.com") && !WebSession.Owns(["live.com"], "alive.com"), "Only its own cookies are erased");
    var places = WebSession.Origins("https://music.apple.com/", ["apple.com"], [".apple.com", "xp.apple.com", ".idmsa.apple.com", ".example.com"]);
    Check(places[0] == "https://music.apple.com" && new[] { "idmsa", "appleid", "authorize.music", "xp" }.All(door => places.Contains($"https://{door}.apple.com")) && places.Count == places.Distinct().Count() && places.All(place => WebSession.Owns(["apple.com"], new Uri(place).Host)), "Signing out also empties where the account signs in, and nobody else's");
    Check(!WebSession.Origins("https://music.youtube.com/", ["youtube.com"], []).Any(place => place.Contains("google.com")), "An account another page still uses keeps what it has");
    Check(WebNap.NoticeScriptFor(WebWidgetCatalog.FindById("whatsapp-web")!).StartsWith("if(location.host===\"web.whatsapp.com\")(()=>") && !WebNap.Rings(WebWidgetCatalog.FindById("apple-music-web")!), "Nothing is changed in the pages where an account signs in");
    Check(WebSession.SignedIn("spotify-web", [("sp_t", ".spotify.com"), ("sp_dc", ".spotify.com")]) && !WebSession.SignedIn("spotify-web", [("sp_t", ".spotify.com")]) && !WebSession.SignedIn("spotify-web", [("sp_dc", ".example.com")]), "A session is told by its mark, on its own site");
    Check(!WebSession.Tells("whatsapp-web") && !WebSession.Tells("outlook-calendar") && !WebSession.SignedIn("whatsapp-web", [("sid", ".whatsapp.com")]), "Where there is no mark to trust, nothing is claimed");
    Check(WebSession.IsRefusal("https://accounts.google.com/v3/signin/rejected?continue=x") && WebSession.IsRefusal("https://accounts.google.com/signin/oauth/error?authError=disallowed_useragent") && !WebSession.IsRefusal("https://accounts.google.com/v3/signin/identifier") && !WebSession.IsRefusal("https://example.com/v3/signin/rejected") && !WebSession.IsRefusal(null), "Only Google's own refusal counts as one");
    Check(WebSession.Together("google-calendar", ["youtube-music", "google-calendar", "spotify-web"]).Select(page => page.Id).SequenceEqual(["youtube-music"]) && WebSession.Together("spotify-web", ["youtube-music", "apple-music-web"]).Count == 0, "Signing out names who else uses the account");
    Check(WebSession.Keeper(WebWidgetCatalog.FindById("youtube-music")!) == "Google" && WebSession.Keeper(WebWidgetCatalog.FindById("spotify-web")!) == "Spotify", "The one that refuses is named");

    var accountsFolder = Directory.CreateTempSubdirectory("scout-accounts");
    try
    {
        string accountsFile = Path.Combine(accountsFolder.FullName, "accounts.json"); int told = 0;
        WebAccounts Kept() => new(accountsFile, page => page is "whatsapp-web" or "spotify-web");
        var accounts = Kept(); accounts.Changed += () => told++;
        Check(accounts.Of("whatsapp-web") == WebAccount.Opened && accounts.Of("spotify-web") == WebAccount.None && accounts.Of("apple-music-web") == WebAccount.None, "Opening a page is not having a session");
        accounts.Saw("spotify-web", false); accounts.Saw("spotify-web", true); accounts.Saw("spotify-web", true);
        Check(told == 1 && accounts.Of("spotify-web") == WebAccount.In && Kept().Of("spotify-web") == WebAccount.In, "A session is kept, and told once");
        accounts.Refuse("google-calendar"); accounts.Saw("google-calendar", false);
        Check(Kept().Of("google-calendar") == WebAccount.Refused, "A refusal stays until it is tried again");
        accounts.Retry("google-calendar"); accounts.Retry("spotify-web");
        Check(accounts.Of("google-calendar") == WebAccount.None && accounts.Of("spotify-web") == WebAccount.In, "Trying again only forgets the refusal");
        accounts.Saw("spotify-web", false);
        Check(accounts.Of("spotify-web") == WebAccount.None, "A session that ended is not claimed");
        File.WriteAllText(accountsFile, "{"); Check(Kept().Of("spotify-web") == WebAccount.None, "A damaged file starts over");
    }
    finally { accountsFolder.Delete(true); }

    var permissionsFolder = Directory.CreateTempSubdirectory("scout-permissions");
    try
    {
        const string site = "https://example.com"; string permissionsFile = Path.Combine(permissionsFolder.FullName, "permissions.json"); int told = 0;
        PagePermissions Kept() => new(permissionsFile);
        var permissions = Kept(); permissions.Changed += () => told++;
        Check(PagePermissions.SiteOf("https://Example.com:443/a?b") == site && PagePermissions.SiteOf("http://example.com") is null && PagePermissions.SiteOf("https://[*.]example.com") is null && PagePermissions.SiteOf(null) is null, "A permission belongs to a secure site, not to one address of it");
        permissions.Answered(site, PageAsk.Copied, false);
        Check(told == 1 && Kept().Of(site, PageAsk.Copied) == false && Kept().Of(site, PageAsk.Notices) is null && Kept().Waiting.Count == 0, "An answer is kept, only for what was asked");
        permissions.Change(site, PageAsk.Copied, true);
        var first = Kept().Waiting.Single();
        Check(first.Allowed == true && Kept().Of(site, PageAsk.Copied) == true, "A change waits for the browser, even if Scout is closed");
        permissions.Learn(site, PageAsk.Copied, false);
        Check(permissions.Of(site, PageAsk.Copied) == true, "What the browser had does not undo a change that is waiting");
        permissions.Change(site, PageAsk.Copied, null); permissions.Applied(first);
        Check(permissions.Waiting.Single().Allowed is null && permissions.Shown([]).Count == 0, "The last change wins over one that was on its way");
        permissions.Applied(permissions.Waiting.Single());
        Check(Kept().Waiting.Count == 0 && Kept().Of(site, PageAsk.Copied) is null, "Once the browser forgets, nothing is left");
        permissions.Learn(site, PageAsk.Notices, true); permissions.Learn("https://open.spotify.com", PageAsk.Notices, true);
        Check(permissions.Shown([]).Single() == new PageAnswer(site, PageAsk.Notices, true, false), "Answers from before are listed, and the switches of the widgets are not taken for answers");
        permissions.Answered("https://open.spotify.com", PageAsk.Notices, false); permissions.Answered("https://open.spotify.com", PageAsk.Copied, false);
        Check(permissions.Shown([]).Count == 3 && permissions.Shown(["spotify-web"]).Count == 2, "The notices of a web shortcut that is on are decided by its own switch");
        File.WriteAllText(permissionsFile, "[null,{\"Site\":\"http://a.com\",\"Allowed\":true}]"); Check(Kept().Shown([]).Count == 0, "A damaged list never allows anything");
    }
    finally { permissionsFolder.Delete(true); }
    Check(WebWidgetCatalog.Presets.All(page => WebSession.Leaving(page.Id, []).Count > 0 && WebSession.Owns(WebSession.Leaving(page.Id, []), new Uri(page.Url).Host)), "Every page of the catalog has its site");
}

// The mascot while it listens.
{
    ListeningPose Run(MascotListening ear, double seconds, Func<double, double>? voice = null)
    {
        for (double at = 0; at < seconds; at += 1 / 60d) { if (voice is not null) ear.Hear(voice(at)); ear.Advance(1 / 60d); }
        return ear.Pose;
    }
    // Four syllables a second over a quiet room, as loud as asked.
    static Func<double, double> Talk(double top) => at => at % .25 < .14 ? top : top - 16;
    double Moved(MascotListening ear, double seconds, Func<double, double> voice)
    {
        double most = 0;
        for (double at = 0; at < seconds; at += 1 / 60d) { ear.Hear(voice(at)); ear.Advance(1 / 60d); most = Math.Max(most, Math.Abs(ear.Pose.Tilt)); }
        return most;
    }
    var ear = new MascotListening();
    Check(!ear.Active, "Without listening the mascot has nothing to do");
    ear.Sleep();
    Check(Run(ear, 1) is { Round: > .9, EyeHeight: < 6, Turn: 0 } && ear.Attending, "Before being sure it is a ball with its eyes closed");
    ear.Attend(); var awake = Run(ear, 1.5);
    Check(awake.Round < .02 && awake.EyeHeight > 45 && Math.Abs(awake.Turn - 90) < 1, "It wakes turning into the star, with its eyes open");
    ear.Hear(-70); double still = Moved(ear, 1, _ => -70); int none = ear.Beats;
    double lively = Moved(ear, 2, Talk(-28)); int beats = ear.Beats;
    Check(none == 0 && beats is >= 6 and <= 10 && lively > still + 5, $"Each syllable moves it and a silent room does not ({none}, {beats}, {still:0.0} and {lively:0.0} degrees)");
    MascotListening.Usual = -28; Run(ear, 1.5, Talk(-28)); int normal = ear.Loudness; Run(ear, 1.5, Talk(-6)); int loud = ear.Loudness; double wide = ear.Pose.EyeHeight;
    MascotListening.Usual = -28; Run(ear, 2.5, Talk(-43)); int soft = ear.Loudness; double narrow = ear.Pose.EyeHeight;
    Check(normal == 0 && loud == 1 && soft == -1 && wide > narrow + 15, $"Loud it opens its eyes and quiet it squints ({normal}, {loud}, {soft}; {wide:0} and {narrow:0})");
    for (int i = 0; i < 400; i++)
    {
        ear.Hear(i % 7 == 0 ? 0 : -60); ear.Advance(i % 50 == 0 ? 3 : 1 / 60d);
        var wild = ear.Pose;
        if (!double.IsFinite(wild.Tilt + wild.BodyX + wild.BodyY + wild.Turn) || Math.Abs(wild.BodyX) > 60 || Math.Abs(wild.BodyY) > 60 || wild.Stretch is < -.2 or > .13 || wild.Reach(0) is < .69 or > 1.47) throw new Exception($"FAIL: with any sound it stays inside its place ({wild})");
    }
    Check(true, "With any sound, and with late frames, it stays inside its place");
    ear.Hear(double.NaN); ear.Hear(double.NegativeInfinity);
    ear.Understand(); Check(!ear.Attending && ear.Active, "Having understood it no longer attends");
    Run(ear, 2.5); Check(!ear.Active && ear.Pose is { Tilt: 0, BodyX: 0, Turn: 0, Round: 0, Stretch: 0 }, "And it goes back to being the star of always");
}
// Where Scout listens without its bar.
{
    var folder = Directory.CreateTempSubdirectory("scout-talk-").FullName;
    Check(ScoutSettings.Load(folder).TalkPlace == TalkPlaces.Capsule, "Scout listens in one piece from the start");
    var kept = ScoutSettings.Load(folder); kept.TalkPlace = TalkPlaces.Edge; kept.Save(folder);
    Check(ScoutSettings.Load(folder).TalkPlace == TalkPlaces.Edge, "Peeking out of the edge is remembered");
    Check(kept.LowerMusicForOthers, "The music goes down for other programs from the start"); kept.LowerMusicForOthers = false; kept.Save(folder);
    Check(!ScoutSettings.Load(folder).LowerMusicForOthers, "Turned off, it is remembered");
    kept.TalkPlace = "gone"; kept.Save(folder);
    Check(TalkPlaces.Normalize(ScoutSettings.Load(folder).TalkPlace) == TalkPlaces.Capsule, "An unknown place is the usual one");
    Directory.Delete(folder, true);
}

// The music goes down while the microphone is open.
{
    var folder = Directory.CreateTempSubdirectory("scout-music-").FullName; string note = Path.Combine(folder, "music-volume.json");
    var music = new FakeSound("music#1", "music", 1f); var web = new FakeSound("web#1", "web", .6f); var quiet = new FakeSound("quiet#1", "quiet", .8f) { On = false };
    var playing = new List<SoundSession> { music, web, quiet }; var faults = new List<Exception>();
    MusicDucking New(int before = 0) => new(() => playing.ToArray(), () => note, faults.Add) { Down = TimeSpan.FromMilliseconds(16), Up = TimeSpan.FromMilliseconds(16), Before = TimeSpan.FromMilliseconds(before), Every = TimeSpan.FromMilliseconds(20) };
    static bool Near(float one, float other) => Math.Abs(one - other) < .01f;
    static bool Soon(Func<bool> ready) { for (int i = 0; i < 300 && !ready(); i++) Thread.Sleep(10); return ready(); }
    // Read while it is written: the usual way of reading would not let the note be written, and what was in it would stay.
    static string Read(string path) { using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return new StreamReader(file).ReadToEnd(); }
    var ducking = New();
    ducking.Begin();
    Check(Soon(() => Near(music.Volume, .15f) && Near(web.Volume, .09f)) && quiet.Volume == .8f && File.Exists(note), "music: what is playing goes down, each from its own volume, and what is silent is not touched");
    ducking.End();
    Check(Soon(() => !File.Exists(note)) && music.Volume == 1f && web.Volume == .6f, "music: it all comes back, exactly");
    ducking.Begin(); Soon(() => Near(music.Volume, .15f) && Near(web.Volume, .09f));
    web.Volume = .4f; ducking.End();
    Check(Soon(() => !File.Exists(note)) && music.Volume == 1f && web.Volume == .4f, "music: a volume that was moved meanwhile is respected");
    web.Volume = .6f;

    // Many openings and closings in a row, as when a dictation is cancelled and another begins.
    for (int i = 0; i < 60; i++) { ducking.Begin(); if (i % 3 == 0) Thread.Sleep(i % 11); ducking.End(); if (i % 4 == 0) Thread.Sleep(i % 7); }
    Check(Soon(() => !File.Exists(note) && music.Volume == 1f && web.Volume == .6f), $"music: opened and closed many times, it ends where it was ({music.Volume}, {web.Volume})");
    var patient = New(before: 300); patient.Begin(); Soon(() => Near(music.Volume, .15f)); int changes = music.Changes;
    patient.End(); Thread.Sleep(40); patient.Begin(); Thread.Sleep(400);
    Check(Near(music.Volume, .15f) && music.Changes == changes, $"music: listening again right away, it does not go up and down ({music.Volume}, {music.Changes} of {changes})");
    patient.End(); var clock = System.Diagnostics.Stopwatch.StartNew(); patient.Finish(TimeSpan.FromSeconds(2));
    Check(music.Volume == 1f && web.Volume == .6f && clock.ElapsedMilliseconds < 250, $"music: leaving Scout gives it back at once ({clock.ElapsedMilliseconds} ms)");
    patient.Finish(TimeSpan.FromSeconds(2));

    // Another song of the same program, which Windows starts with the volume the program had.
    ducking.Begin(); Soon(() => Near(music.Volume, .15f) && Near(web.Volume, .09f));
    var next = new FakeSound("music#2", "music", music.Volume); playing[0] = next; ducking.End();
    Check(Soon(() => !File.Exists(note)) && next.Volume == 1f, "music: a song that began meanwhile comes back too");

    // It closes while it was low: Windows gives it that volume the next time.
    ducking.Begin(); Soon(() => Near(next.Volume, .15f) && Near(web.Volume, .09f)); playing.Remove(next); ducking.End();
    Check(Soon(() => web.Volume == .6f) && Soon(() => File.Exists(note) && !Read(note).Contains("web")), "music: what is owed to a program that closed is not forgotten");
    var back = new FakeSound("music#3", "music", .15f); playing.Add(back);
    ducking.Begin(); Thread.Sleep(150); Check(Near(back.Volume, .15f), "music: back again and low, it is not lowered twice");
    ducking.End(); Check(Soon(() => back.Volume == 1f && !File.Exists(note)), "music: and it gets what it had at first");

    // Closed and opened again before it comes back up, with a song that has just begun.
    var again = New(300); again.Begin(); Soon(() => Near(back.Volume, .15f) && Near(web.Volume, .09f)); again.End(); Thread.Sleep(50);
    var begun = new FakeSound("begun#1", "begun", .8f); playing.Add(begun); again.Begin();
    Check(Soon(() => Near(begun.Volume, .12f)) && Near(back.Volume, .15f), "music: opened again right away, a song that has just begun goes down too");
    again.End(); Check(Soon(() => begun.Volume == .8f && back.Volume == 1f && web.Volume == .6f && !File.Exists(note)), "music: and all of it comes back"); playing.Remove(begun);
    // Scout ends badly in the middle.
    bool alive = true; var lost = new MusicDucking(() => alive ? playing.ToArray() : [], () => alive ? note : note + ".lost", faults.Add) { Down = TimeSpan.FromMilliseconds(16) }; lost.Begin(); Soon(() => Near(back.Volume, .15f) && Near(web.Volume, .09f)); web.Volume = .5f; Thread.Sleep(30); alive = false;
    var after = New(); after.Recover();
    Check(back.Volume == 1f && web.Volume == .5f && !File.Exists(note), "music: the next Scout gives back what the one before could not");
    // Nothing plays when Scout begins to listen, or it could not be asked.
    web.Volume = .6f; var open = playing.ToArray(); playing.Clear(); var late = New(); late.Begin(); Thread.Sleep(60); playing.AddRange(open);
    Check(Soon(() => Near(back.Volume, .15f) && Near(web.Volume, .09f)), "music: a song that begins with the microphone already open goes down, without anything telling");
    var changed = new FakeSound("back#9", "back", .8f); playing.Add(changed); Check(Soon(() => Near(changed.Volume, .12f)), $"music: and so does another one ({changed.Volume})");
    web.Volume = .5f; Thread.Sleep(80); Check(web.Volume == .5f, "music: turned up by hand while Scout listens, it stays");
    object first = new(), second = new(); late.Begin(first); late.End(); late.Begin(second); late.End(first); Thread.Sleep(80);
    Check(Near(back.Volume, .15f), "music: a microphone that closes late does not speak for the one that is open");
    late.End(second); Check(Soon(() => back.Volume == 1f && changed.Volume == .8f && !File.Exists(note)), "music: with the last one closed, it comes back"); playing.Remove(changed);
    web.Volume = .6f; bool deaf = true; var retry = new MusicDucking(() => deaf ? throw new IOException() : playing.ToArray(), () => note, _ => { }) { Down = TimeSpan.Zero, Up = TimeSpan.Zero, Before = TimeSpan.Zero, Every = TimeSpan.FromMilliseconds(20) };
    retry.Begin(); Thread.Sleep(50); deaf = false; Check(Soon(() => Near(back.Volume, .15f)), "music: if Windows does not answer at first, it is asked again");
    retry.Finish(TimeSpan.FromSeconds(2)); Check(back.Volume == 1f && web.Volume == .6f && !File.Exists(note), "music: and leaving gives it all back");
    // Another program uses the microphone, for long.
    web.Volume = .6f; var call = new FakeSound("call#1", "call", .9f) { Talks = true }; playing.Add(call); int calm = call.Changes;
    var long1 = New(); void Long(bool use) => long1.Others(use);
    Long(true); Check(Soon(() => Near(back.Volume, .15f) && Near(web.Volume, .09f)) && call.Volume == .9f, "music: with another program at the microphone the music goes down, and the voice of the call does not");
    var song = new FakeSound("song#1", "song", .5f); playing.Add(song); Long(true);
    Check(Soon(() => Near(song.Volume, .075f)) && Near(back.Volume, .15f), "music: a song that begins during the call goes down too");
    var following = new FakeSound("song#2", "song", song.Volume); playing[playing.IndexOf(song)] = following; Long(true); Thread.Sleep(60);
    Check(Near(following.Volume, .075f), "music: and the next one of the same program is not lowered twice");
    web.Volume = .3f; for (int i = 0; i < 5; i++) { Long(true); Thread.Sleep(20); }
    Check(web.Volume == .3f, "music: turned up by hand during the call, it stays as it was left");
    Check(call.Changes == calm, "music: the call was never touched");
    long1.Begin(); Check(Soon(() => Near(call.Volume, .135f)), "music: while Scout listens, also the program that is at the microphone goes down");
    long1.End(); Check(Soon(() => call.Volume == .9f), "music: and its voice comes back when Scout ends, with the call still going");
    Check(Near(back.Volume, .15f) && web.Volume == .3f, "music: Scout listening during the call does not bring it back up, nor touches what was moved");
    Check(long1.TakeRaised() && !long1.TakeRaised(), "music: it is known that somebody turned it up");
    long1.Begin(); Check(Soon(() => Near(web.Volume, .045f)), "music: turned up during a call and all, to talk to Scout it goes down");
    long1.End(); Check(Soon(() => web.Volume == .3f) && Near(back.Volume, .15f), "music: and then goes back to where it was turned up to");
    back.Talks = true; Long(true); Check(Soon(() => back.Volume == 1f), "music: a program that joins the call gets its volume back");
    Long(false); Check(Soon(() => !File.Exists(note)) && following.Volume == .5f && back.Volume == 1f && web.Volume == .3f && call.Volume == .9f, "music: when they hang up it all comes back");
    Long(true); Soon(() => Near(following.Volume, .075f)); long1.Finish(TimeSpan.FromSeconds(2)); Check(following.Volume == .5f && !File.Exists(note), "music: leaving Scout during a call gives it back too");
    back.Talks = false; web.Volume = .6f; playing.Remove(call); playing.Remove(following);

    // Which processes are the same program.
    var tree = new Dictionary<int, (int, string)> { [10] = (4, "explorer.exe"), [20] = (10, "chrome.exe"), [21] = (20, "chrome.exe"), [22] = (20, "chrome.exe"), [30] = (10, "Scout.exe"), [31] = (30, "msedgewebview2.exe"), [32] = (31, "msedgewebview2.exe"),
        [40] = (10, "ms-teams.exe"), [41] = (40, "msedgewebview2.exe"), [42] = (41, "msedgewebview2.exe"), [50] = (30, "Spotify.exe"), [60] = (61, "loop.exe"), [61] = (60, "loop.exe"), [70] = (999, "alone.exe") };
    int Root(int id) => ProgramFamily.Root(id, one => tree.TryGetValue(one, out var found) ? found : null);
    Check(Root(21) == 20 && Root(22) == 20 && Root(20) == 20, "microphone: a browser that records and plays from two processes is one program");
    Check(Root(42) == 40 && Root(41) == 40 && Root(32) == 30, "microphone: the web pages of a program are that program");
    Check(Root(50) == 50 && Root(70) == 70 && Root(12345) == 12345 && Root(60) is 60 or 61, "microphone: one opened from another is not the other, and nothing goes round for ever");
    Check(ProgramFamily.AlwaysListens("nvidia broadcast.exe") && !ProgramFamily.AlwaysListens("chrome.exe") && !ProgramFamily.AlwaysListens(null), "microphone: what keeps it all day does not count");

    Check(ProgramFamily.IsMediaOf("Chrome", "chrome.exe") && ProgramFamily.IsMediaOf("MSEdge", "msedge.exe") && ProgramFamily.IsMediaOf("308046B0AF4A39CB", "firefox.exe"), "microphone: what a browser plays is known to be of that browser");
    Check(!ProgramFamily.IsMediaOf("msedgewebview2.exe", "msedge.exe") && !ProgramFamily.IsMediaOf("Chrome", "msedge.exe") && !ProgramFamily.IsMediaOf("Spotify.exe", "chrome.exe"), "microphone: and what another plays is not");
    Check(ProgramFamily.IsMediaOf("msedgewebview2.exe", "Scout.exe") && !ProgramFamily.IsMediaOf("msedgewebview2.exe", "ms-teams.exe"), "microphone: the pages inside Scout are of Scout");
    var turns = new MicrophoneTurns(); IReadOnlyList<int> Talks(double second, params int[] who) => turns.Look(who, TimeSpan.FromSeconds(second), id => id >= 20, id => id < 30);
    Check(Talks(0, 1).Count == 0 && Talks(500, 1).Count == 0, "microphone: a program that had it before Scout came does not count");
    Check(Talks(501, 1, 20).SequenceEqual([20]) && Talks(9000, 1, 20).SequenceEqual([20]), "microphone: a browser that takes it later does, for as long as the call lasts");
    Check(Talks(9001, 1).Count == 0 && Talks(9002).Count == 0 && Talks(9003, 1).SequenceEqual([1]), "microphone: and one that left it and takes it again counts too");
    Check(Talks(9060, 1).Count == 1 && Talks(9064, 1).Count == 0 && Talks(9999, 1).Count == 0, "microphone: without a window, only for a minute");
    Check(Talks(10000, 30).Count == 1 && Talks(10290, 30).Count == 1 && Talks(10301, 30).Count == 0, "microphone: a page that keeps it without a voice, five minutes");
    Check(Talks(10302, 21).Count == 1, "microphone: a call again"); turns.Settle(); Check(Talks(10303, 21).Count == 0 && Talks(10304, 21, 22).SequenceEqual([22]), "microphone: with the music turned up it no longer counts, and a new one does");

    // Somebody has the note open for a moment, as an antivirus does.
    web.Volume = .6f; var busy = New(); busy.Begin(); Soon(() => Near(back.Volume, .15f) && Near(web.Volume, .09f));
    var held = new FileStream(note, FileMode.Open, FileAccess.Read, FileShare.None); busy.End();
    Soon(() => back.Volume == 1f && web.Volume == .6f); Thread.Sleep(30); held.Dispose();
    Check(Soon(() => !File.Exists(note)) && faults.Count == 0, "music: a note that is held for a moment is still brought up to date"); web.Volume = .5f;
    File.WriteAllText(note, "{broken"); New().Recover(); Check(back.Volume == 1f && faults.Count == 1, "music: a damaged note is not a reason to fail");
    back.Broken = true; var hurt = New(); hurt.Begin(); Check(Soon(() => Near(web.Volume, .075f)), "music: a program that fails does not stop the others"); hurt.End(); Check(Soon(() => web.Volume == .5f), "music: nor keeps them low");
    Directory.Delete(folder, true);
}

Console.WriteLine($"OK {checks} checks passed.");

sealed class QuickLevelToggleHarness
{
    public const int DefaultRestorePercent = 50;
    public int LastNonZeroVolume { get; private set; }
    public int LastNonZeroBrightness { get; private set; }
    public bool IsDimmed { get; private set; }

    public void RecordUserLevel(bool brightnessMode, int value)
    {
        int clamped = WidgetMath.ClampPercent(value);
        if (brightnessMode)
        {
            if (clamped > 0)
            {
                LastNonZeroBrightness = clamped;
                IsDimmed = false;
            }
            else
            {
                IsDimmed = true;
            }
        }
        else if (clamped > 0)
        {
            LastNonZeroVolume = clamped;
        }
    }

    public (bool Mute, int? RestorePercent) ToggleVolume(int currentVolume, bool isMuted)
    {
        int clamped = WidgetMath.ClampPercent(currentVolume);
        if (isMuted || clamped <= 0)
            return (false, LastNonZeroVolume > 0 ? LastNonZeroVolume : DefaultRestorePercent);

        LastNonZeroVolume = clamped;
        return (true, null);
    }

    public int ToggleBrightness(int currentBrightness)
    {
        int clamped = WidgetMath.ClampPercent(currentBrightness);
        if (clamped <= 0 || IsDimmed)
        {
            IsDimmed = false;
            return LastNonZeroBrightness > 0 ? LastNonZeroBrightness : DefaultRestorePercent;
        }

        LastNonZeroBrightness = clamped;
        IsDimmed = true;
        return 0;
    }
}

sealed class FakeSound(string id, string program, float volume) : SoundSession
{
    public bool On = true, Broken, Talks; public int Changes;
    float volume = volume;
    public override string Id => id;
    public override string Program => program;
    public override bool Playing => On;
    public override bool Speaking => Talks;
    public override float Volume { get => volume; set { if (Broken) throw new InvalidOperationException("closed"); Changes++; volume = value; } }
}
