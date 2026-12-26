using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Scout.Core;

/// <summary>Coordinates refer to the oriented, decoded bitmap, not engineering measurements.</summary>
public sealed record MediaRegion(double X, double Y, double Width, double Height, int BitmapWidth, int BitmapHeight);
public sealed record MediaEvidence(string Channel, int StartUtf16, int LengthUtf16, int? Page = null,
    double? StartSeconds = null, double? EndSeconds = null, int? Track = null,
    MediaRegion? Region = null, double? Confidence = null);

/// <summary>Only explicitly configured local artifacts are eligible for process launch.</summary>
public sealed class MediaArtifact
{
    public string Path { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string License { get; set; } = "";
    public string Build { get; set; } = "";
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Path) && System.IO.Path.IsPathFullyQualified(Path) && Sha256 is { Length: 64 }
        && Sha256.All(Uri.IsHexDigit) && !string.IsNullOrWhiteSpace(License) && !string.IsNullOrWhiteSpace(Build);
    public async Task<bool> VerifyAsync(CancellationToken token)
    {
        if (!IsConfigured || !File.Exists(Path)) return false;
        await using var input = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, true);
        return string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(input, token)), Sha256, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class MediaOptions
{
    public bool NativeMultimodalEnabled { get; set; } = true;
    public bool OcrEnabled { get; set; }
    public bool PdfSelectiveOcrEnabled { get; set; } = true;
    public bool AsrEnabled { get; set; }
    public bool TimelineManagedAsr {get;set;}
    public bool AllowExternalProcesses { get; set; }
    public string OcrLanguage { get; set; } = ""; // Empty uses an installed user language; no download.
    public string AsrLanguage { get; set; } = "auto";
    public int MaxPages { get; set; } = 20;
    public int MaxPixels { get; set; } = 20_000_000;
    public int MaxSeconds { get; set; } = 60;
    public int TimeoutSeconds { get; set; } = 120;
    public MediaArtifact Ffmpeg { get; set; } = new();
    public MediaArtifact Whisper { get; set; } = new();
    public MediaArtifact WhisperModel { get; set; } = new();
    /// <summary>Optional voice-activity model: without it whisper reads music and engine
    /// noise as words ("¡Suscríbete al canal!") and spans silence in its timestamps.</summary>
    public MediaArtifact WhisperVad { get; set; } = new();
    /// <summary>GPU for speech ("Vulkan1"), or "" for CPU. A device choice, not part of
    /// the transcript identity.</summary>
    public string AsrDevice { get; set; } = "";
    public Dictionary<string,string> WhisperDependencies {get;set;}=new();
    public bool IsValid => MaxPages is >= 1 and <= 100 && MaxPixels is >= 1024 and <= 40_000_000
        && MaxSeconds is >= 1 and <= 600 && TimeoutSeconds is >= 1 and <= 600
        && Ffmpeg is not null && Whisper is not null && WhisperModel is not null && WhisperVad is not null && AsrDevice is not null
        && OcrLanguage is not null && (AsrLanguage == "auto" || AsrLanguage is { Length: >= 2 and <= 8 } && AsrLanguage.All(char.IsAsciiLetter));
    public int Version(string path)
    {
        bool applicable = MediaFormats.IsImage(path) || System.IO.Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
            ? OcrEnabled : MediaFormats.IsAudioVideo(path) && AsrEnabled;
        if (!applicable) return 0;
        bool ocr=MediaFormats.IsImage(path)||System.IO.Path.GetExtension(path).Equals(".pdf",StringComparison.OrdinalIgnoreCase);
        // Unrelated channel settings must not invalidate this extraction.
        string contract=ocr?JsonSerializer.Serialize(new{Schema="ocr-v2",OcrLanguage,MaxPages,MaxPixels,TimeoutSeconds})
            :JsonSerializer.Serialize(new{Schema="asr-v3",TimelineManagedAsr,AsrLanguage,MaxSeconds,TimeoutSeconds,AllowExternalProcesses,Ffmpeg,Whisper,WhisperModel,WhisperVad});
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(contract));
        return 1000 + (int)(BitConverter.ToUInt32(hash, 0) % 1_000_000_000);
    }
}

public static class MediaFormats
{
    // HEIC/HEIF is what phones save (127 of the 131 photos of the owner's trip folder were
    // .HEIC and were never analysed); WebP is common in downloads.
    static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".gif", ".heic", ".heif", ".webp" };
    static readonly HashSet<string> Audio = new(StringComparer.OrdinalIgnoreCase) { ".wav", ".mp3", ".m4a", ".flac", ".ogg", ".aac", ".wma", ".opus" };
    static readonly HashSet<string> Video = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".m4v" };
    static readonly HashSet<string> AudioVideo = new(StringComparer.OrdinalIgnoreCase) { ".wav", ".mp3", ".m4a", ".flac", ".ogg", ".aac", ".wma", ".opus", ".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".m4v" };
    public static bool IsImage(string path) => Images.Contains(System.IO.Path.GetExtension(path));
    public static bool IsAudio(string path) => Audio.Contains(System.IO.Path.GetExtension(path));
    public static bool IsVideo(string path) => Video.Contains(System.IO.Path.GetExtension(path));
    public static bool IsAudioVideo(string path) => AudioVideo.Contains(System.IO.Path.GetExtension(path));
}

public sealed record MediaText(string Text, IReadOnlyList<MediaEvidence> Evidence);

public static class MediaTranscript
{
    /// <summary>Read whisper.cpp JSON offsets (milliseconds), reject malformed/nonmonotonic evidence.</summary>
    public static MediaText ParseWhisperJson(string json, double maxSeconds, int maxChars = ContentReader.MaxTextChars)
    {
        if (maxSeconds <= 0 || !double.IsFinite(maxSeconds) || maxChars < 1) throw new ArgumentOutOfRangeException(nameof(maxSeconds));
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        var output = new StringBuilder(); var evidence = new List<MediaEvidence>(); double priorStart = 0;
        foreach (var segment in doc.RootElement.GetProperty("transcription").EnumerateArray())
        {
            var offsets = segment.GetProperty("offsets");
            double start = offsets.GetProperty("from").GetDouble() / 1000, end = offsets.GetProperty("to").GetDouble() / 1000;
            if (!double.IsFinite(start) || !double.IsFinite(end) || start < priorStart || start < 0 || end < start)
                throw new InvalidDataException("asr_invalid_timestamps");
            priorStart = start;
            // whisper.cpp decodes in 30 s frames and often closes the last segment past
            // the end of a shorter window. Evidence never points outside the audio: the
            // end is clamped to the window, and a segment starting after it is dropped.
            if (start >= maxSeconds) continue;
            end = Math.Min(end, maxSeconds);
            string text = (segment.GetProperty("text").GetString() ?? "").Trim();
            if (text.Length == 0) continue;
            int available = maxChars - output.Length;
            if (available <= 1) break;
            int length = Math.Min(text.Length, available - 1);
            if (length < text.Length && char.IsHighSurrogate(text[length - 1])) length--;
            int offset = output.Length; output.Append(text.AsSpan(0, length)).Append('\n');
            evidence.Add(new("asr", offset, length, StartSeconds: start, EndSeconds: end, Track: 0));
            if (length < text.Length) break;
        }
        return new(output.ToString(), evidence);
    }
}
