using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;

namespace Scout.Core;

/// <summary>
/// HEIC/HEIF photos decoded by Scout's pinned FFmpeg in software. Through the Windows
/// codecs they went through Media Foundation's hardware HEVC decoder: on the owner's AMD
/// integrated GPU the image worker crashed twice in atidxx64.dll (access violation) while
/// 0.13.36 analysed the trip photos, and machines without the HEVC extension cannot decode
/// them at all. FFmpeg composes the tile grid phones write (a 2556x1179 photo is 15 tiles of
/// 512x512) and scales it down in one pass.
/// </summary>
public static class HeifImage
{
    // A pinned 222 MB FFmpeg is hashed once per process while its length and write time hold,
    // not once per photo (that alone took ~1 s of each ~1.1 s conversion).
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Length, long Ticks)> Verified = new(StringComparer.OrdinalIgnoreCase);
    static async Task<bool> VerifiedAsync(MediaArtifact artifact, CancellationToken token)
    {
        var file = new FileInfo(artifact.Path);
        if (!file.Exists) return false;
        string key = file.FullName + "|" + artifact.Sha256.ToUpperInvariant();
        if (Verified.TryGetValue(key, out var stamp) && stamp == (file.Length, file.LastWriteTimeUtc.Ticks)) return true;
        if (!await artifact.VerifyAsync(token).ConfigureAwait(false)) return false;
        Verified[key] = (file.Length, file.LastWriteTimeUtc.Ticks);
        return true;
    }

    public static bool IsHeif(string path) =>
        Path.GetExtension(path) is { } extension && (extension.Equals(".heic", StringComparison.OrdinalIgnoreCase) || extension.Equals(".heif", StringComparison.OrdinalIgnoreCase));

    /// <summary>Writes a PNG of at most <paramref name="maxSide"/> pixels on its long side and
    /// returns its size. Tries the primary tile grid first, then a single coded image.</summary>
    public static async Task<(int Width, int Height)> ToPngAsync(MediaArtifact ffmpeg, string source, string destination, int maxSide, CancellationToken token)
    {
        if (!ffmpeg.IsConfigured || !await VerifiedAsync(ffmpeg, token).ConfigureAwait(false)) throw new InvalidDataException("FFmpeg no coincide con su artefacto fijado.");
        string scale = string.Create(CultureInfo.InvariantCulture, $"scale=w={maxSide}:h={maxSide}:force_original_aspect_ratio=decrease");
        string[][] attempts =
        [
            ["-filter_complex", "[0:g:0]" + scale + "[o]", "-map", "[o]"],
            ["-map", "0:v:0", "-vf", scale],
        ];
        string? failure = null;
        foreach (var selection in attempts)
        {
            token.ThrowIfCancellationRequested();
            File.Delete(destination);
            var info = new ProcessStartInfo(ffmpeg.Path) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = Path.GetDirectoryName(destination)! };
            foreach (string argument in new[] { "-v", "error", "-nostdin", "-protocol_whitelist", "file", "-format_whitelist", "mov", "-i", source }
                .Concat(selection).Concat(["-frames:v", "1", "-update", "1", "-y", destination]))
                info.ArgumentList.Add(argument);
            using var process = Process.Start(info) ?? throw new IOException("No se pudo iniciar FFmpeg.");
            var error = process.StandardError.ReadToEndAsync(token);
            _ = process.StandardOutput.ReadToEndAsync(token);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(60));
            try { await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { try { process.Kill(true); } catch (InvalidOperationException) { } throw; }
            failure = (await error.ConfigureAwait(false)).Trim();
            if (process.ExitCode == 0 && File.Exists(destination) && Size(destination) is { } size) return size;
        }
        throw new InvalidDataException("FFmpeg no pudo decodificar la foto HEIF" + (string.IsNullOrEmpty(failure) ? "." : ": " + failure[..Math.Min(200, failure.Length)]));
    }

    /// <summary>Width and height from a PNG's IHDR chunk, or null for anything else.</summary>
    public static (int Width, int Height)? Size(string png)
    {
        Span<byte> header = stackalloc byte[24];
        using var stream = File.OpenRead(png);
        if (stream.Read(header) != 24 || header[0] != 0x89 || header[1] != (byte)'P' || header[12] != (byte)'I' || header[13] != (byte)'H') return null;
        int width = BinaryPrimitives.ReadInt32BigEndian(header[16..]), height = BinaryPrimitives.ReadInt32BigEndian(header[20..]);
        return width > 0 && height > 0 ? (width, height) : null;
    }
}
