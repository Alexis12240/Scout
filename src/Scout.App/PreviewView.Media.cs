using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Core;

namespace Scout;

public partial class PreviewView
{
    async Task LoadMediaPreview(Hit hit, IndexStore store)
    {
        var mediaData = await Task.Run(() =>
        {
            var evidence = store.ContentEvidenceFor(hit.Path, hit.Preview);
            string? body = evidence.Media.Count > 0 ? store.DocumentBody(hit.Path) : null;
            return (evidence, body);
        }, cancellation.Token);
        if (cancellation.IsCancellationRequested) return;

        var moments = BuildMediaMoments(hit, mediaData.evidence, mediaData.body);
        var primaryTime = hit.Media?.StartSeconds ?? moments.FirstOrDefault().Seconds as double?;
        if (moments.Count == 0) primaryTime = hit.Media?.StartSeconds ?? mediaData.evidence.Media.FirstOrDefault(m => m.StartSeconds.HasValue)?.StartSeconds;
        ShowSurface(PreviewSurface.Video);
        if (suspended) Video.Suspend();
        Video.Open(new Uri(hit.Path), TimeSpan.FromSeconds(primaryTime ?? 0), moments);
        mediaPath = hit.Path;
        if (await FilePictureAsync(hit.Path, cancellation.Token) is { } picture) Video.SetPicture(picture);
    }

    string mediaPath = "";
    bool maximizedForVideo;

    void InitializeVideo()
    {
        Video.FullScreenRequested += () => { if (Video.FullScreen) LeaveFullScreen(); else EnterFullScreen(); };
        Video.OutsideRequested += () =>
        {
            try { Launcher.OpenWith(mediaPath); }
            catch (IOException error) { Note.Text = error.Message; Note.Visibility = Visibility.Visible; }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (!e.Handled && currentSurface == PreviewSurface.Video) e.Handled = Video.Press(e.Key, Keyboard.Modifiers, e.OriginalSource);
        };
    }

    /// <summary>The video takes the whole preview, and the preview the whole screen.</summary>
    void EnterFullScreen()
    {
        Video.FullScreen = true;
        HeaderRow.Visibility = Visibility.Collapsed;
        Frame.Margin = new Thickness(0);
        maximizedForVideo = stateSource is { WindowState: not WindowState.Maximized };
        if (maximizedForVideo) MaximizeRequested?.Invoke();
    }

    void LeaveFullScreen()
    {
        if (!Video.FullScreen) return;
        Video.FullScreen = false;
        HeaderRow.Visibility = Visibility.Visible;
        Frame.Margin = new Thickness(14);
        if (maximizedForVideo && stateSource is { WindowState: WindowState.Maximized }) MaximizeRequested?.Invoke();
        maximizedForVideo = false;
    }

    /// <summary>The picture Windows has of a file: a frame of a video or the cover of a song. Null when it has none.</summary>
    static async Task<ImageSource?> FilePictureAsync(string path, CancellationToken token)
    {
        var done = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try { done.TrySetResult(ShellThumbnailLoader.LoadOnStaThread(path, 512, token)); }
            catch (Exception) { done.TrySetResult(null); }
        }) { IsBackground = true, Name = "Scout file picture" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        var picture = await done.Task;
        return token.IsCancellationRequested ? null : picture;
    }

    static bool ContainsMediaCoverageLabel(string text)
    {
        string active = UiText.Get(UiStrings.MediaCoverage);
        string stored = ScoutLocalization.Text(UiStrings.MediaCoverage, "es-MX");
        return text.Contains(active, StringComparison.Ordinal)
            || (!string.Equals(stored, active, StringComparison.Ordinal) && text.Contains(stored, StringComparison.Ordinal));
    }

    static List<(double Seconds, string? Snippet)> BuildMediaMoments(Hit hit, IndexedContentEvidence evidence, string? body)
    {
        var moments = new List<(double Seconds, string? Snippet)>();
        var seenSeconds = new HashSet<long>();
        void AddMoment(double seconds, string? rawSnippet)
        {
            long bucket = (long)Math.Round(Math.Max(0, seconds));
            if (!seenSeconds.Add(bucket)) return;
            string? clean = CleanMediaSnippet(rawSnippet);
            moments.Add((Math.Max(0, seconds), clean));
        }

        if (hit.Media?.StartSeconds is double hitStart)
            AddMoment(hitStart, hit.Preview);

        foreach (var segment in evidence.Media)
        {
            if (segment.StartSeconds is not double start) continue;
            string? snippet = null;
            if (!string.IsNullOrEmpty(body) && segment.StartUtf16 >= 0 && segment.LengthUtf16 > 0 && segment.StartUtf16 + segment.LengthUtf16 <= body.Length)
                snippet = body.Substring(segment.StartUtf16, segment.LengthUtf16);
            AddMoment(start, snippet);
            if (moments.Count >= 8) break;
        }
        return moments;
    }

    static string? CleanMediaSnippet(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = raw.Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal).Trim();
        clean = Regex.Replace(clean, @"\s+", " ");
        if (ContainsMediaCoverageLabel(clean)) return null;
        return clean.Length > 60 ? clean[..59].TrimEnd() + "…" : clean;
    }

    MediaArtifact ResolveFfmpegArtifact()
    {
        var opts = preferences ?? new ScoutSettings();
        if (opts.Media.Ffmpeg.IsConfigured) return opts.Media.Ffmpeg;
        var paths = NativeSemanticEngineAdapter.ResolveRuntimePaths(
            new SemanticEngineOptions(opts.SemanticBackend, opts.SemanticDevice, opts.SemanticNativeDevice, opts.SemanticNativeRuntimePath, opts.SemanticNativeModelPath, opts.SemanticMode),
            AppContext.BaseDirectory);
        return NativeMediaTools.Load(paths.ModelPath, paths.RuntimePath)?.Ffmpeg ?? new MediaArtifact();
    }

    async Task<PreviewImage> LoadHeifImageAsync(string path, CancellationToken token)
    {
        var ffmpeg = await Task.Run(ResolveFfmpegArtifact, token);
        string work = Path.Combine(Path.GetTempPath(), "Scout-heif-preview-" + Guid.NewGuid().ToString("N"));
        string png = Path.Combine(work, "image.png");
        Directory.CreateDirectory(work);
        try
        {
            await HeifImage.ToPngAsync(ffmpeg, path, png, 1600, token);
            return await Task.Run(() => BoundedPreviewImage.Load(png, 1600, token), token);
        }
        finally
        {
            try { if (File.Exists(png)) File.Delete(png); if (Directory.Exists(work)) Directory.Delete(work); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
