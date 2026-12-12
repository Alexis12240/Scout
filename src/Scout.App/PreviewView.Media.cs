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
using System.Windows.Controls;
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
        initialMediaPosition = primaryTime.HasValue ? TimeSpan.FromSeconds(primaryTime.Value) : null;

        PopulateMediaMoments(moments);
        ShowSurface(PreviewSurface.Video);
        Video.IsMuted = true;
        playing = resumeVideo = true;
        Video.Source = new Uri(hit.Path);
        Video.Play();
        ShowPlayback();
        Note.Text = UiText.Get(UiStrings.LocalPlayback)
            + (hit.Media?.StartSeconds is double start ? " · " + UiText.Get(UiStrings.MediaEvidence) + $" {TimeSpan.FromSeconds(start):hh\\:mm\\:ss}" + (hit.Media.EndSeconds is double end ? $"–{TimeSpan.FromSeconds(end):hh\\:mm\\:ss}" : "") : "")
            + (hit.Media?.StartSeconds is not null && !ContainsMediaCoverageLabel(hit.Preview) && !string.IsNullOrWhiteSpace(hit.Preview) ? " · «" + hit.Preview.Trim() + "»" : "")
            + UiText.Get(UiStrings.FormatsDependWindowsCodecs);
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
        return clean.Length > 28 ? clean[..27] + "…" : clean;
    }

    void PopulateMediaMoments(List<(double Seconds, string? Snippet)> moments)
    {
        MediaMoments.Children.Clear();
        mediaMomentButtons.Clear();
        if (moments.Count == 0)
        {
            MediaMoments.Visibility = Visibility.Collapsed;
            return;
        }

        var label = new TextBlock
        {
            Text = UiText.Get(UiStrings.PreviewMatchedMoments),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 4)
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        MediaMoments.Children.Add(label);

        foreach (var (seconds, snippet) in moments)
        {
            string clock = MediaChannels.Clock(seconds);
            string caption = string.IsNullOrWhiteSpace(snippet) ? clock : $"{clock} · «{snippet}»";
            var pill = new Button
            {
                Content = caption,
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 6, 4),
                FontSize = 11,
                Tag = seconds
            };
            pill.Click += MediaMoment_Click;
            MediaMoments.Children.Add(pill);
            mediaMomentButtons.Add((seconds, pill));
        }
        MediaMoments.Visibility = Visibility.Visible;
        if (initialMediaPosition is { } pos) HighlightNearestMediaMoment(pos.TotalSeconds);
    }

    void MediaMoment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: double seconds } || Video.Source is null) return;
        var target = TimeSpan.FromSeconds(seconds);
        if (Video.NaturalDuration.HasTimeSpan && target >= Video.NaturalDuration.TimeSpan)
            target = Video.NaturalDuration.TimeSpan > TimeSpan.FromSeconds(1) ? Video.NaturalDuration.TimeSpan - TimeSpan.FromSeconds(1) : TimeSpan.Zero;
        Video.Position = target;
        if (!playing && !suspended) { Video.Play(); playing = true; resumeVideo = true; ShowPlayback(); timer.Start(); }
        if (Video.NaturalDuration.HasTimeSpan)
        {
            updating = true;
            Seek.Value = target.TotalSeconds;
            Time.Text = $"{target:mm\\:ss} / {Video.NaturalDuration.TimeSpan:mm\\:ss}";
            updating = false;
        }
        HighlightNearestMediaMoment(target.TotalSeconds);
    }

    void HighlightNearestMediaMoment(double currentSeconds)
    {
        if (mediaMomentButtons.Count == 0) return;
        int nearestIndex = -1;
        double bestDistance = double.MaxValue;
        for (int i = 0; i < mediaMomentButtons.Count; i++)
        {
            double d = Math.Abs(mediaMomentButtons[i].Seconds - currentSeconds);
            if (d < bestDistance) { bestDistance = d; nearestIndex = i; }
        }
        for (int i = 0; i < mediaMomentButtons.Count; i++)
        {
            var pill = mediaMomentButtons[i].Pill;
            if (i == nearestIndex)
            {
                pill.SetResourceReference(Control.BackgroundProperty, "AccentSoft");
                pill.FontWeight = FontWeights.SemiBold;
            }
            else
            {
                pill.ClearValue(Control.BackgroundProperty);
                pill.FontWeight = FontWeights.Normal;
            }
        }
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

    void Video_Opened(object sender, RoutedEventArgs e)
    {
        if (Video.NaturalDuration.HasTimeSpan)
        {
            Seek.Maximum = Video.NaturalDuration.TimeSpan.TotalSeconds;
            if (initialMediaPosition is { } position)
            {
                var target = position < Video.NaturalDuration.TimeSpan ? position : TimeSpan.Zero;
                Video.Position = target;
                updating = true;
                Seek.Value = target.TotalSeconds;
                Time.Text = $"{target:mm\\:ss} / {Video.NaturalDuration.TimeSpan:mm\\:ss}";
                updating = false;
                HighlightNearestMediaMoment(target.TotalSeconds);
                initialMediaPosition = null;
            }
        }
        Play.Content = UiText.Get(UiStrings.Pause);
        if (suspended) { Video.Pause(); return; }
        Video.Play();
        playing = true;
        resumeVideo = true;
        timer.Start();
    }

    void Video_Failed(object sender, ExceptionRoutedEventArgs e) { Video.Stop(); Note.Text = UiText.Get(UiStrings.WindowsCouldNotPlay) + e.ErrorException.Message; }
    void Video_Ended(object sender, RoutedEventArgs e) { Video.Pause(); Video.Position = TimeSpan.Zero; playing = false; ShowPlayback(); }
    void Play_Click(object sender, RoutedEventArgs e) { if (playing) Video.Pause(); else Video.Play(); playing = !playing; ShowPlayback(); }
    void Mute_Click(object sender, RoutedEventArgs e) { Video.IsMuted = !Video.IsMuted; ShowPlayback(); }

    // Media buttons name what they will do next and follow the language like the rest of the view.
    void ShowPlayback()
    {
        Play.SetResourceReference(ContentProperty, "Ui." + (playing ? UiStrings.Pause : UiStrings.Play).Key);
        Mute.SetResourceReference(ContentProperty, "Ui." + (Video.IsMuted ? UiStrings.Unmute : UiStrings.Mute).Key);
    }

    void Seek_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!updating && Video is not null && Video.NaturalDuration.HasTimeSpan)
        {
            Video.Position = TimeSpan.FromSeconds(e.NewValue);
            HighlightNearestMediaMoment(e.NewValue);
        }
    }
}
