using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Scout.Core;

public enum DictationState
{
    Idle = 0,
    Starting = 1,
    Listening = 2,
    Transcribing = 3,
    Finalized = 4,
    Cancelled = 5,
    Error = 6
}

public sealed record DictationOptions(
    string Language = "auto",
    string? DeviceId = null,
    TimeSpan IdleTimeout = default,
    int MaxUtteranceSeconds = 60,
    bool UseGpu = true,
    int GpuDevice = DictationOptions.AutoGpuDevice,
    int Threads = 4,
    string? InitialPrompt = null,
    string? LiveLanguage = null)
{
    /// <summary>Let the worker choose, preferring a discrete GPU. Vulkan lists integrated GPUs first on many
    /// laptops, where large Whisper models run ~20x slower.</summary>
    public const int AutoGpuDevice = -1;

    public TimeSpan EffectiveIdleTimeout =>
        IdleTimeout > TimeSpan.Zero ? IdleTimeout : TimeSpan.FromSeconds(90);

    public int EffectiveMaxUtteranceSeconds =>
        Math.Clamp(MaxUtteranceSeconds <= 0 ? 60 : MaxUtteranceSeconds, 1, 120);

    public int EffectiveThreads =>
        Math.Clamp(Threads <= 0 ? 4 : Threads, 1, Math.Max(1, Environment.ProcessorCount));

    /// <summary>The language for the live text. Whisper guesses "auto" with a whole extra pass over 30 s of sound, and a
    /// second or two of voice is too little to guess right: Scout's own language is assumed until the final pass.</summary>
    public string NormalizedLiveLanguage()
    {
        string language = NormalizedLanguage();
        return language == "auto" && !string.IsNullOrWhiteSpace(LiveLanguage)
            ? (this with { Language = LiveLanguage }).NormalizedLanguage()
            : language;
    }

    /// <summary>The language for the final text. With "auto" it goes as "auto-es": Whisper then only weighs Spanish against
    /// English. Among its 99 languages it took "Busca mi cronograma" for another one and wrote "Buska mikronograma".</summary>
    public string NormalizedFinalLanguage()
    {
        string language = NormalizedLanguage(), live = NormalizedLiveLanguage();
        return language == "auto" && live is ("es" or "en") ? "auto-" + live : language;
    }

    public string NormalizedLanguage()
    {
        if (string.IsNullOrWhiteSpace(Language))
        {
            return "auto";
        }

        string trimmed = Language.Trim().ToLowerInvariant();
        if (trimmed is "auto" or "es" or "en")
        {
            return trimmed;
        }

        if (trimmed.Length is >= 2 and <= 8 && trimmed.All(char.IsAsciiLetter))
        {
            return trimmed;
        }

        return "auto";
    }
}

public static partial class DictationText
{
    /// <summary>What was dictated, as it is written in the bar: a search has no full stop at the end.</summary>
    public static string ForSearch(string? text) => (text ?? "").Trim().TrimEnd('.', '…', ',', ' ');

    /// <summary>What was heard, with the beginning of a reminder and the names of the applications as they were said.</summary>
    public static string FixOrders(string text, IReadOnlyCollection<string> titles) => FixAppNames(FixReminder(FixFirst(text)), titles);

    const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\b(?:en|dentro de|a las?|ma[ñn]ana|minutos?|media hora|horas?|el (?:lunes|martes|mi[eé]rcoles|jueves|viernes|s[aá]bado|domingo)|el [\p{L}\d]+(?: y [\p{L}]+)? de (?:enero|febrero|marzo|abril|mayo|junio|julio|agosto|septiembre|octubre|noviembre|diciembre))\b", Loose)]
    private static partial Regex SaysWhen();
    [GeneratedRegex(@"^(?:y |e )?(?:(?:es|pro|a|re|rea)cu[eé]rdame(?:n|nte)?|recu[eé]rdan(?:me)?|recu[eé]rda (?:(?:a )?m[ií]|a?me|de)) (?=\S)", Loose)]
    private static partial Regex Reminded();
    [GeneratedRegex(@"^(?:con|pone) un (?=recordatorio\b)", Loose)]
    private static partial Regex Placed();
    [GeneratedRegex(@"^(Recuérdame) (?:el |y )?(?=(?:un minuto|una hora|media hora)\b)", Loose)]
    private static partial Regex Bare();

    [GeneratedRegex(@"^(?:con|como|por|pong|pongo|pone|pona|ponen|bon|pom|home) (?=(?:un|el) (?:temporizador|timer) (?:de|para|por) .*\b(?:segundos?|minutos?|horas?)\b|(?:una|la) alarma (?:a|al|para|en|ma[ñn]ana)\b)", Loose)]
    private static partial Regex Put();
    [GeneratedRegex(@"^(?:ahora|abren|abra|abro|abri|aura|habra|hable) (?:en )?(?=(?:la|mi) carpeta (?:de |del )?\S)", Loose)]
    private static partial Regex Opened();

    /// <summary>«Con un temporizador de diez minutos», «ahora en la carpeta de descargas»: what comes behind leaves no doubt of the verb.</summary>
    static string FixFirst(string text) => Opened().Replace(Put().Replace(text, "Pon "), "Abre ");

    /// <summary>The first word of an order is the one heard worst: «recuerdan en media hora», «acuérdame», «con un recordatorio».
    /// Only when it also says when is it a reminder.</summary>
    static string FixReminder(string text) =>
        SaysWhen().IsMatch(text) ? Bare().Replace(Placed().Replace(Reminded().Replace(text, "Recuérdame "), "Pon un "), "$1 en ") : text;

    static readonly HashSet<string> OpenVerbs = new(StringComparer.Ordinal)
    {
        "abre", "abrir", "abras", "abra", "abres", "abreme", "cierra", "cerrar", "cierres", "inicia", "iniciar", "lanza", "ejecuta", "open", "close", "launch", "start"
    };

    static readonly HashSet<string> Articles = new(StringComparer.Ordinal) { "el", "la", "los", "las", "the" };

    // The verb as it is misheard most often. Only with the name of an installed application behind it is it one.
    static readonly string[][] MisheardOpen = [["a", "ver"], ["ahora"], ["abren"], ["abe"], ["abri"], ["abry"], ["aura"], ["aure"], ["haber"], ["pobre"], ["cabe"], ["hable"], ["our"],
        ["habras"], ["habra"], ["dabras"], ["gabras"], ["cabras"], ["hablas"], ["arres"]];

    /// <summary>What the engine writes for names that are said in English, by the letters alone.</summary>
    static readonly Dictionary<string, string[]> Misheard = new(StringComparer.Ordinal)
    {
        ["whatsapp"] = ["guasa", "wasa", "wasap", "guasap", "whats", "uasap", "cuasap"], ["chrome"] = ["crom", "cron", "crome", "com", "google", "googlecom", "googlecrom", "googlecron"],
        ["claude"] = ["clo", "clou", "clod", "clot", "claud", "cloud", "clau", "clous", "cloude", "glode"], ["chatgpt"] = ["chatgtt", "chatquept", "chateat", "chatkpt", "chatgp", "chatgdt", "chatqt", "chatgepete", "chatyipiti", "chatjipiti", "chatjepete", "chatpt", "chatgpete", "chattypitty", "chattypiti", "tgtt"],
        ["notion"] = ["nauson", "noson", "nocion", "noshon", "naushon", "neson", "newson"], ["gmail"] = ["yimeil", "jimeil", "imeil", "jemail", "gemail", "email", "mail", "tumail", "elemail"], ["word"] = ["wor", "guord", "world", "uord", "ward", "work", "hord"], ["excel"] = ["exel", "eksel", "exce"],
        ["steam"] = ["estim", "ysteam", "stim", "elsteam", "stin", "stem"], ["outlook"] = ["ampluc", "autluc", "autluk", "anpluc", "ampluca"], ["photoshop"] = ["fotosolo", "fotossolo", "fotoshop", "fotochop"], ["onedrive"] = ["onedray", "oneray", "uandraiv", "onedrai"],
        ["youtube"] = ["yutub", "yotuve", "yutu", "youtuber"], ["teams"] = ["tims", "tim"], ["zoom"] = ["sum", "zum", "zom"], ["edge"] = ["ech", "edch", "etch", "eche", "each"], ["discord"] = ["discor", "discort", "disco"], ["github"] = ["gitjab", "guitjab", "gitab"], ["obs"] = ["obese", "obeese"]
    };

    static readonly string[] Makers = ["google", "microsoft", "adobe", "mozilla", "the"];

    /// <summary>The engine writes the names it does not know by ear: "abre Spotific", "blog de notas". Where an order names
    /// an application (after "abre", or after the last "en"), the installed one that sounds the same is written.</summary>
    public static string FixAppNames(string text, IReadOnlyCollection<string> titles)
    {
        if (titles.Count == 0 || string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int verb = OrderText.VerbAt(words, called: true);
        string[] order = verb < 0 && words.Length > 3 && Letters(words[0]) is "quiero" or "necesito" && Letters(words[1]) == "que" ? words[2..] : words;
        // «Abrecrom»: the verb and the name in one word.
        if (verb < 0 && order is [var joined] && Letters(joined) is ['a', 'b', 'r', 'e', _, _, _, ..] glued && Installed(glued[4..], titles) is { } inside)
        {
            return "Abre " + inside;
        }

        if (verb < 0 && MisheardOpen.FirstOrDefault(open => order.Length > open.Length && open.SequenceEqual(order[..open.Length].Select(Letters))) is { } misheard)
        {
            string[] rest = order[misheard.Length..OrderText.EndOf(order, misheard.Length + 1)];
            if (rest.Length > 1 && Articles.Contains(Letters(rest[0]))) rest = rest[1..];
            return Installed(Letters(string.Concat(rest)), titles) is { } meant ? "Abre " + meant : text;
        }

        int start = verb >= 0 && OpenVerbs.Contains(Letters(words[verb])) ? verb + 1 : Array.FindLastIndex(words, word => Letters(word) is "en" or "on") + 1;
        if (verb >= 0 && start == verb + 1 && words.Length > start + 1 && Articles.Contains(Letters(words[start])))
        {
            start++;
        }

        if (start == 0 || start >= words.Length)
        {
            return text;
        }

        int end = OrderText.EndOf(words, start + 1);
        string heard = Letters(string.Concat(words[start..end]));
        string? named = Installed(heard, titles);
        // «Que abras Antigravity» is heard as «que abra santigravity», and «que abras WhatsApp» as «que abra su WhatsApp».
        if (named is null && verb >= 0 && Letters(words[verb]) == "abra" && heard.Length > 5 && heard[0] == 's')
        {
            named = Installed(heard[1..], titles) ?? (heard[1] == 'u' ? Installed(heard[2..], titles) : null);
        }

        // Already right, and written as whoever dictated would write it.
        return named is null || Ranking.Normalize(string.Join(' ', words[start..end])).Trim(' ', '.', ',', '?', '!') is var written && (written == Ranking.Normalize(named) || written == Short(named))
            ? text
            : string.Join(' ', words[..start].Append(named).Concat(words[end..]));
    }

    /// <summary>The name without who makes it: «Chrome», «Word».</summary>
    static string Short(string title)
    {
        string name = Ranking.Normalize(title);
        int space = name.IndexOf(' ');
        return space > 0 && Makers.Contains(name[..space]) ? name[(space + 1)..] : name;
    }

    /// <summary>The installed application that was heard, by its letters or by how it sounds. Null when none is close enough.</summary>
    static string? Installed(string heard, IReadOnlyCollection<string> titles)
    {
        if (heard.Length < 2) return null;
        if (titles.FirstOrDefault(title => Letters(title) == heard) is { } same) return same;

        string sound = Sound(heard);
        string? best = null;
        int least = heard.Length >= 8 ? 3 : heard.Length >= 5 ? 2 : 1;
        foreach (string title in titles)
        {
            foreach (string name in new[] { Letters(title), Letters(Short(title)) }.Distinct())
            {
                if (name == heard || Misheard.TryGetValue(name, out var wrong) && wrong.Contains(heard)) return title;
                string like = Sound(name);
                if (name.Length < 4 || sound.Length < 3 || like.Length == 0 || like[0] != sound[0]) continue;
                int distance = Math.Min(EditDistance(heard, name), EditDistance(sound, like));
                if (distance < least) (least, best) = (distance, title);
            }
        }

        return best;
    }

    /// <summary>How a name sounds to who writes it by ear in Spanish: «guasap» and «WhatsApp», «espotifai» and «Spotify», «clod» and «Claude».</summary>
    public static string Sound(string letters)
    {
        letters = letters.Replace("ou", "o").Replace("au", "o").Replace("oo", "u").Replace("ea", "i").Replace("ee", "i");
        if (letters.Length > 3 && letters[^1] == 'e' && !"aeiou".Contains(letters[^2])) letters = letters[..^1];
        var heard = new StringBuilder(letters.Length + 1);
        for (int i = 0; i < letters.Length; i++)
        {
            char c = letters[i], next = i + 1 < letters.Length ? letters[i + 1] : ' ';
            if (i == 0 && c == 's' && "bcdfgklmnpqtv".Contains(next)) heard.Append('e');
            if (i == 0 && c is 'g' or 'h' && next == 'u' && letters.Length > 2 && "aeio".Contains(letters[2])) { c = 'w'; i++; }
            else if (c == 'p' && next == 'h') { c = 'f'; i++; }
            else if (c == 'h') { if (i == 0 || letters[i - 1] != 'c') continue; }
            else if (c == 'c' && next != 'h') c = next is 'e' or 'i' ? 's' : 'k';
            else if (c == 'q') c = 'k';
            else c = c switch { 'v' => 'b', 'z' => 's', 'y' => 'i', _ => c };
            if (heard.Length == 0 || heard[^1] != c) heard.Append(c);
        }

        return heard.ToString();
    }

    public static string Letters(string text)
    {
        var kept = new StringBuilder(text.Length);
        foreach (char c in text.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(c))
            {
                kept.Append(char.ToLowerInvariant(c));
            }
        }

        return kept.ToString();
    }

    internal static int EditDistance(string a, string b)
    {
        int[] row = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++)
        {
            row[j] = j;
        }

        for (int i = 1; i <= a.Length; i++)
        {
            int corner = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int replaced = corner + (a[i - 1] == b[j - 1] ? 0 : 1);
                corner = row[j];
                row[j] = Math.Min(replaced, Math.Min(row[j], row[j - 1]) + 1);
            }
        }

        return row[b.Length];
    }
}

/// <summary>Raises a quiet voice while it is being spoken, using only what has been heard so far. The live engine loses
/// whole words of a low recording: with the same noise, 35 of every 100 words wrong became 6. A blow, such as the key that
/// opened the microphone, lasts less than a syllable: it is lowered where it sounds, and the voice after it is raised the same.</summary>
public sealed class VoiceLeveler
{
    /// <summary>100 ms at 16 kHz.</summary>
    public const int BlockSamples = 1600;
    const float Target = .5f, Quietest = .015f, MostGain = 20f, Release = .995f;

    readonly float[] pending = new float[BlockSamples];
    int waiting;
    float peak = .02f, gain, before, earlier;

    /// <summary>The leveled sound of every whole block; what is left over waits for the next call.</summary>
    public float[] Append(ReadOnlySpan<float> samples)
    {
        var leveled = new float[(waiting + samples.Length) / BlockSamples * BlockSamples];
        int written = 0;
        while (!samples.IsEmpty)
        {
            int taken = Math.Min(BlockSamples - waiting, samples.Length);
            samples[..taken].CopyTo(pending.AsSpan(waiting));
            samples = samples[taken..];
            waiting += taken;
            if (waiting == BlockSamples)
            {
                Level(leveled.AsSpan(written, BlockSamples));
                written += BlockSamples;
            }
        }

        return leveled;
    }

    /// <summary>What was still waiting, at the end.</summary>
    public float[] Flush()
    {
        var leveled = new float[waiting];
        Level(leveled);
        return leveled;
    }

    void Level(Span<float> output)
    {
        float loudest = 0;
        foreach (float sample in pending.AsSpan(0, output.Length))
        {
            loudest = Math.Max(loudest, Math.Abs(sample));
        }

        // Only what has lasted three blocks is remembered as the voice.
        peak = Math.Max(Math.Max(Math.Min(loudest, Math.Min(before, earlier)), peak * Release), Quietest);
        (earlier, before) = (before, loudest);
        float next = Math.Min(MostGain, Target / Math.Max(peak, loudest));
        // Going down is immediate, or a sudden loud word would be cut off; going up is gradual.
        float from = gain == 0 ? next : Math.Min(gain, next);
        for (int i = 0; i < output.Length; i++)
        {
            output[i] = pending[i] * (from + ((next - from) * i / output.Length));
        }

        gain = next;
        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(pending.AsSpan()));
        waiting = 0;
    }
}

public sealed record DictationEvent(
    long SessionId,
    long Revision,
    DictationState State,
    string Text,
    bool IsFinal,
    string? ErrorCode = null);

/// <summary>Thread-safe monotonic session and revision gate that discards stale
/// callbacks after Escape, window hide, cancellation, or session replacement.</summary>
public sealed class DictationRevisionGate
{
    readonly object sync = new();
    long currentSessionId;
    long currentRevision;
    DictationState currentState = DictationState.Idle;

    public long CurrentSessionId { get { lock (sync) return currentSessionId; } }
    public DictationState CurrentState { get { lock (sync) return currentState; } }

    public bool IsActive
    {
        get
        {
            lock (sync)
            {
                return IsActiveState(currentState);
            }
        }
    }

    public (long SessionId, long Revision) BeginSession()
    {
        lock (sync)
        {
            currentSessionId++;
            currentRevision = 1;
            currentState = DictationState.Starting;
            return (currentSessionId, currentRevision);
        }
    }

    public bool TryAdvance(long sessionId, DictationState nextState, out long revision)
    {
        lock (sync)
        {
            if (sessionId != currentSessionId || !IsActiveState(currentState))
            {
                revision = 0;
                return false;
            }

            currentRevision++;
            currentState = nextState;
            revision = currentRevision;
            return true;
        }
    }

    public bool TryAccept(DictationEvent candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        lock (sync)
        {
            if (candidate.SessionId != currentSessionId)
            {
                return false;
            }

            if (!IsActiveState(currentState))
            {
                return false;
            }

            if (candidate.Revision < currentRevision)
            {
                return false;
            }

            currentRevision = candidate.Revision;
            currentState = candidate.State;
            return true;
        }
    }

    public DictationEvent? Cancel()
    {
        lock (sync)
        {
            if (!IsActiveState(currentState))
            {
                return null;
            }

            currentRevision++;
            currentState = DictationState.Cancelled;
            return new DictationEvent(currentSessionId, currentRevision, DictationState.Cancelled, string.Empty, IsFinal: true);
        }
    }

    public void Reset()
    {
        lock (sync)
        {
            currentState = DictationState.Idle;
        }
    }

    static bool IsActiveState(DictationState state) =>
        state is DictationState.Starting or DictationState.Listening or DictationState.Transcribing;
}

/// <summary>Pure managed PCM resampler to 16 kHz mono float32 plus RMS energy helper.</summary>
public static class PcmAudioResampler
{
    public const int TargetSampleRate = 16000;

    /// <summary>Zero-allocation span delegate for native RMS acceleration (e.g. <c>NativeIdentity.TryComputeRms</c>).</summary>
    public delegate bool NativeRmsSpanDelegate(ReadOnlySpan<float> samples, out float rms);

    /// <summary>Optional array-based RMS accelerator hook (checked before <see cref="NativeRmsSpanAccelerator"/>).</summary>
    public static Func<float[], float?>? NativeRmsAccelerator { get; set; }

    /// <summary>Optional zero-allocation span RMS accelerator hook (wired to Rust <c>scout_rms_f32</c> in production).</summary>
    public static NativeRmsSpanDelegate? NativeRmsSpanAccelerator { get; set; }

    public static float[] ResampleFloat32To16kMono(ReadOnlySpan<float> interleaved, int sourceSampleRate, int channels)
    {
        if (sourceSampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceSampleRate));
        }

        if (channels <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(channels));
        }

        int frameCount = interleaved.Length / channels;
        if (frameCount == 0)
        {
            return [];
        }

        if (sourceSampleRate == TargetSampleRate && channels == 1)
        {
            float[] direct = new float[frameCount];
            for (int i = 0; i < frameCount; i++)
            {
                direct[i] = SanitizeSample(interleaved[i]);
            }

            return direct;
        }

        float[] mono = ArrayPool<float>.Shared.Rent(frameCount);
        try
        {
            float invChannels = 1f / channels;
            for (int frame = 0; frame < frameCount; frame++)
            {
                float sum = 0f;
                int baseIndex = frame * channels;
                for (int ch = 0; ch < channels; ch++)
                {
                    sum += SanitizeSample(interleaved[baseIndex + ch]);
                }

                mono[frame] = sum * invChannels;
            }

            if (sourceSampleRate == TargetSampleRate)
            {
                float[] exact = new float[frameCount];
                Array.Copy(mono, 0, exact, 0, frameCount);
                return exact;
            }

            return ResampleMonoSpan(mono.AsSpan(0, frameCount), sourceSampleRate, TargetSampleRate);
        }
        finally
        {
            Array.Clear(mono, 0, frameCount);
            ArrayPool<float>.Shared.Return(mono);
        }
    }

    public static float[] ResampleFloat32BytesTo16kMono(ReadOnlySpan<byte> ieeeFloatBytes, int sourceSampleRate, int channels)
    {
        if (sourceSampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceSampleRate));
        }

        if (channels <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(channels));
        }

        int sampleCount = ieeeFloatBytes.Length / sizeof(float);
        int frameCount = sampleCount / channels;
        if (frameCount == 0)
        {
            return [];
        }

        int usableSamples = frameCount * channels;
        if (BitConverter.IsLittleEndian)
        {
            ReadOnlySpan<float> floatSpan = MemoryMarshal.Cast<byte, float>(ieeeFloatBytes.Slice(0, usableSamples * sizeof(float)));
            return ResampleFloat32To16kMono(floatSpan, sourceSampleRate, channels);
        }

        float[] temp = ArrayPool<float>.Shared.Rent(usableSamples);
        try
        {
            for (int i = 0; i < usableSamples; i++)
            {
                temp[i] = BinaryPrimitives.ReadSingleLittleEndian(ieeeFloatBytes.Slice(i * sizeof(float), sizeof(float)));
            }

            return ResampleFloat32To16kMono(temp.AsSpan(0, usableSamples), sourceSampleRate, channels);
        }
        finally
        {
            Array.Clear(temp, 0, usableSamples);
            ArrayPool<float>.Shared.Return(temp);
        }
    }

    public static float[] ResampleInt16To16kMono(ReadOnlySpan<byte> pcmBytes, int sourceSampleRate, int channels)
    {
        if (sourceSampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceSampleRate));
        }

        if (channels <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(channels));
        }

        int sampleCount = pcmBytes.Length / sizeof(short);
        int frameCount = sampleCount / channels;
        if (frameCount == 0)
        {
            return [];
        }

        float[] mono = ArrayPool<float>.Shared.Rent(frameCount);
        try
        {
            float scale = 1f / (32768f * channels);
            for (int frame = 0; frame < frameCount; frame++)
            {
                int sum = 0;
                int byteBase = frame * channels * sizeof(short);
                for (int ch = 0; ch < channels; ch++)
                {
                    sum += BinaryPrimitives.ReadInt16LittleEndian(pcmBytes.Slice(byteBase + (ch * sizeof(short)), sizeof(short)));
                }

                mono[frame] = Math.Clamp(sum * scale, -1f, 1f);
            }

            if (sourceSampleRate == TargetSampleRate)
            {
                float[] exact = new float[frameCount];
                Array.Copy(mono, 0, exact, 0, frameCount);
                return exact;
            }

            return ResampleMonoSpan(mono.AsSpan(0, frameCount), sourceSampleRate, TargetSampleRate);
        }
        finally
        {
            Array.Clear(mono, 0, frameCount);
            ArrayPool<float>.Shared.Return(mono);
        }
    }

    public static float[] ResampleInt16To16kMono(ReadOnlySpan<short> interleaved, int sourceSampleRate, int channels)
    {
        if (sourceSampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceSampleRate));
        }

        if (channels <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(channels));
        }

        int frameCount = interleaved.Length / channels;
        if (frameCount == 0)
        {
            return [];
        }

        float[] mono = ArrayPool<float>.Shared.Rent(frameCount);
        try
        {
            float scale = 1f / (32768f * channels);
            for (int frame = 0; frame < frameCount; frame++)
            {
                int sum = 0;
                int baseIndex = frame * channels;
                for (int ch = 0; ch < channels; ch++)
                {
                    sum += interleaved[baseIndex + ch];
                }

                mono[frame] = Math.Clamp(sum * scale, -1f, 1f);
            }

            if (sourceSampleRate == TargetSampleRate)
            {
                float[] exact = new float[frameCount];
                Array.Copy(mono, 0, exact, 0, frameCount);
                return exact;
            }

            return ResampleMonoSpan(mono.AsSpan(0, frameCount), sourceSampleRate, TargetSampleRate);
        }
        finally
        {
            Array.Clear(mono, 0, frameCount);
            ArrayPool<float>.Shared.Return(mono);
        }
    }

    public static float ComputeRms(ReadOnlySpan<float> samples)
    {
        if (samples.Length == 0)
        {
            return 0f;
        }

        var arrayAccelerator = NativeRmsAccelerator;
        if (arrayAccelerator is not null)
        {
            float? accelerated = arrayAccelerator(samples.ToArray());
            if (accelerated.HasValue && float.IsFinite(accelerated.Value) && accelerated.Value >= 0f)
            {
                return Math.Min(1f, accelerated.Value);
            }
        }
        else
        {
            var spanAccelerator = NativeRmsSpanAccelerator;
            if (spanAccelerator is not null
                && spanAccelerator(samples, out float nativeRms)
                && float.IsFinite(nativeRms)
                && nativeRms >= 0f)
            {
                return Math.Min(1f, nativeRms);
            }
        }

        double sumSquares = 0d;
        int valid = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            float s = samples[i];
            if (!float.IsFinite(s))
            {
                continue;
            }

            sumSquares += (double)s * s;
            valid++;
        }

        if (valid == 0)
        {
            return 0f;
        }

        return (float)Math.Min(1d, Math.Sqrt(sumSquares / valid));
    }

    public static bool HasSpeechActivity(ReadOnlySpan<float> samples, float rmsThreshold = 0.008f) =>
        ComputeRms(samples) >= rmsThreshold;

    /// <summary>True when any fifth of a second is loud enough. The average of the whole recording is not used:
    /// one quiet word followed by a pause fell below the threshold and was dropped unheard.</summary>
    public static bool HasSpeechActivityAnywhere(ReadOnlySpan<float> samples, float rmsThreshold = 0.008f) =>
        LoudestRms(samples) >= rmsThreshold;

    /// <summary>A muted or disconnected microphone, not a quiet room.</summary>
    public static bool IsDeadSilence(ReadOnlySpan<float> samples) => LoudestRms(samples) < 0.0001f;

    static float LoudestRms(ReadOnlySpan<float> samples)
    {
        const int window = TargetSampleRate / 5;
        float loudest = 0f;
        for (int at = 0; at < samples.Length; at += window)
        {
            loudest = Math.Max(loudest, ComputeRms(samples.Slice(at, Math.Min(window, samples.Length - at))));
        }

        return loudest;
    }

    static float[] ResampleMonoSpan(ReadOnlySpan<float> mono, int sourceRate, int targetRate)
    {
        int outputLength = (int)Math.Max(1, Math.Round((double)mono.Length * targetRate / sourceRate));
        float[] output = new float[outputLength];
        double ratio = (double)sourceRate / targetRate;

        if (ratio >= 1.5)
        {
            // Area-averaging (box filter) when downsampling to reduce aliasing.
            for (int i = 0; i < outputLength; i++)
            {
                double start = i * ratio;
                double end = Math.Min(mono.Length, (i + 1) * ratio);
                int first = Math.Clamp((int)Math.Floor(start), 0, mono.Length - 1);
                int last = Math.Clamp((int)Math.Ceiling(end) - 1, first, mono.Length - 1);
                double acc = 0d;
                int count = 0;
                for (int j = first; j <= last; j++)
                {
                    acc += mono[j];
                    count++;
                }

                output[i] = count > 0 ? (float)(acc / count) : 0f;
            }

            return output;
        }

        // Linear interpolation for upsampling or near-1:1 ratios.
        for (int i = 0; i < outputLength; i++)
        {
            double pos = i * ratio;
            int idx0 = Math.Clamp((int)Math.Floor(pos), 0, mono.Length - 1);
            int idx1 = Math.Min(idx0 + 1, mono.Length - 1);
            float frac = (float)(pos - idx0);
            output[i] = mono[idx0] + ((mono[idx1] - mono[idx0]) * frac);
        }

        return output;
    }

    static float SanitizeSample(float value) =>
        float.IsFinite(value) ? Math.Clamp(value, -1f, 1f) : 0f;
}

/// <summary>Fixed-capacity thread-safe float32 PCM ring buffer that drops oldest samples
/// on overflow and securely zeroes memory on cancel/stop.</summary>
public sealed class BoundedPcmRingBuffer
{
    readonly object sync = new();
    readonly float[] buffer;
    int head;
    int count;
    long droppedSamples;

    public BoundedPcmRingBuffer(int capacitySamples = 60 * PcmAudioResampler.TargetSampleRate)
    {
        if (capacitySamples <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacitySamples));
        }

        buffer = new float[capacitySamples];
    }

    public int Capacity => buffer.Length;
    public int Count { get { lock (sync) return count; } }
    public long DroppedSamples { get { lock (sync) return droppedSamples; } }

    public void Write(ReadOnlySpan<float> samples)
    {
        if (samples.Length == 0)
        {
            return;
        }

        lock (sync)
        {
            int cap = buffer.Length;
            if (samples.Length >= cap)
            {
                droppedSamples += count + (samples.Length - cap);
                samples.Slice(samples.Length - cap, cap).CopyTo(buffer);
                head = 0;
                count = cap;
                return;
            }

            int overflow = (count + samples.Length) - cap;
            if (overflow > 0)
            {
                head = (head + overflow) % cap;
                count -= overflow;
                droppedSamples += overflow;
            }

            int tail = (head + count) % cap;
            int firstPart = Math.Min(samples.Length, cap - tail);
            samples.Slice(0, firstPart).CopyTo(buffer.AsSpan(tail, firstPart));
            int remaining = samples.Length - firstPart;
            if (remaining > 0)
            {
                samples.Slice(firstPart, remaining).CopyTo(buffer.AsSpan(0, remaining));
            }

            count += samples.Length;
        }
    }

    public float[] Snapshot()
    {
        lock (sync)
        {
            return CopyChronologicalLocked();
        }
    }

    public float[] DrainAndZero()
    {
        lock (sync)
        {
            float[] result = CopyChronologicalLocked();
            ZeroBufferLocked();
            return result;
        }
    }

    public void ClearAndZero()
    {
        lock (sync)
        {
            ZeroBufferLocked();
        }
    }

    float[] CopyChronologicalLocked()
    {
        if (count == 0)
        {
            return [];
        }

        float[] result = new float[count];
        int firstPart = Math.Min(count, buffer.Length - head);
        Array.Copy(buffer, head, result, 0, firstPart);
        int remaining = count - firstPart;
        if (remaining > 0)
        {
            Array.Copy(buffer, 0, result, firstPart, remaining);
        }

        return result;
    }

    void ZeroBufferLocked()
    {
        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(buffer.AsSpan()));
        head = 0;
        count = 0;
    }
}

public enum DictationMessageKind : byte
{
    Init = 1,
    Transcribe = 2,
    Shutdown = 3,
    Ready = 10,
    Transcript = 11,
    Error = 12,
    /// <summary>What has been said so far, while the user is still talking: speed counts more than the last detail.</summary>
    TranscribePartial = 13
}

public sealed record DictationWorkerInit(
    string WhisperDllPath,
    string WhisperDllSha256,
    string ModelPath,
    string ModelSha256,
    string? VadModelPath,
    string? VadModelSha256,
    Dictionary<string, string> Dependencies,
    bool UseGpu,
    int GpuDevice,
    int Threads,
    int IdleTimeoutSeconds,
    string? InitialPrompt = null,
    bool RequireGpu = false,
    LiveSpeechModel? Live = null,
    TinySpeechModel? Tiny = null)
{
    /// <summary>Whether it writes while it hears. These engines want the sound as it comes, and only what they write is heard again.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool WritesLive => Live is not null || Tiny is not null;
}

public sealed record SpeechModelFile(string Path, string Sha256);

/// <summary>An engine that writes as it hears, on the processor. When it is there, Whisper is not loaded.</summary>
public sealed record LiveSpeechModel(SpeechModelFile Encoder, SpeechModelFile Decoder, SpeechModelFile Joiner, SpeechModelFile Tokens)
{
    public IReadOnlyList<SpeechModelFile> Files => [Encoder, Decoder, Joiner, Tokens];
}

/// <summary>TinyASR: the model that writes and the one that tells a voice from the rest.</summary>
public sealed record TinySpeechModel(SpeechModelFile Words, SpeechModelFile Voice)
{
    public IReadOnlyList<SpeechModelFile> Files => [Words, Voice];
}

/// <summary>Bounded length-prefixed binary framing for dictation worker IPC.</summary>
public static class DictationFraming
{
    public const int MaxControlFrameBytes = 64 * 1024;
    public const int MaxTranscribeFrameBytes = 8 * 1024 * 1024;
    public const int MaxResponseFrameBytes = 256 * 1024;
    public const int MaxLanguageUtf8Bytes = 32;
    public const int MaxErrorCodeUtf8Bytes = 256;

    /// <summary>The pipes between Scout and its voice process ignore cancellation once a read or a write has begun,
    /// so the wait is what gets cancelled. The stream cannot be used again after that: the process must be stopped.</summary>
    static async Task<T> CancellableAsync<T>(Func<Task<T>> transfer, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Task<T> running = Task.Run(transfer, CancellationToken.None);
        try
        {
            return await running.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!running.IsCompleted)
        {
            _ = running.ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            throw;
        }
    }

    public static Task WriteFrameAsync(
        Stream stream,
        DictationMessageKind kind,
        ReadOnlyMemory<byte> body,
        int maxBytes,
        CancellationToken token) =>
        CancellableAsync(async () =>
        {
            await WriteFrameCoreAsync(stream, kind, body, maxBytes, token).ConfigureAwait(false);
            return true;
        }, token);

    public static Task<(DictationMessageKind Kind, byte[] Body)?> ReadFrameAsync(
        Stream stream,
        int maxBytes,
        CancellationToken token) =>
        CancellableAsync(() => ReadFrameCoreAsync(stream, maxBytes, token), token);

    static async Task WriteFrameCoreAsync(
        Stream stream,
        DictationMessageKind kind,
        ReadOnlyMemory<byte> body,
        int maxBytes,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (maxBytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }

        int payloadLength = checked(1 + body.Length);
        if (payloadLength > maxBytes)
        {
            throw new InvalidDataException("Dictation IPC frame exceeds maximum size.");
        }

        byte[] header = new byte[5];
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0, 4), payloadLength);
        header[4] = (byte)kind;
        await stream.WriteAsync(header, token).ConfigureAwait(false);
        if (!body.IsEmpty)
        {
            await stream.WriteAsync(body, token).ConfigureAwait(false);
        }

        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    static async Task<(DictationMessageKind Kind, byte[] Body)?> ReadFrameCoreAsync(
        Stream stream,
        int maxBytes,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (maxBytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }

        byte[] header = new byte[4];
        int first = await stream.ReadAsync(header.AsMemory(0, 1), token).ConfigureAwait(false);
        if (first == 0)
        {
            return null;
        }

        await stream.ReadExactlyAsync(header.AsMemory(1, 3), token).ConfigureAwait(false);
        int payloadLength = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (payloadLength < 1 || payloadLength > maxBytes)
        {
            throw new InvalidDataException("Invalid dictation IPC frame length.");
        }

        byte[] payload = new byte[payloadLength];
        await stream.ReadExactlyAsync(payload, token).ConfigureAwait(false);
        var kind = (DictationMessageKind)payload[0];
        if (!Enum.IsDefined(kind))
        {
            throw new InvalidDataException("Unknown dictation IPC message kind.");
        }

        byte[] body = payloadLength == 1 ? [] : payload.AsSpan(1).ToArray();
        return (kind, body);
    }

    public static byte[] EncodeInit(DictationWorkerInit init)
    {
        ArgumentNullException.ThrowIfNull(init);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(init);
        if (json.Length + 1 > MaxControlFrameBytes)
        {
            throw new InvalidDataException("Dictation init payload exceeds maximum size.");
        }

        return json;
    }

    public static DictationWorkerInit DecodeInit(ReadOnlySpan<byte> body)
    {
        if (body.Length == 0 || body.Length + 1 > MaxControlFrameBytes)
        {
            throw new InvalidDataException("Invalid dictation init payload.");
        }

        try
        {
            return JsonSerializer.Deserialize<DictationWorkerInit>(body)
                ?? throw new InvalidDataException("Empty dictation init payload.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Malformed dictation init JSON.", ex);
        }
    }

    public static byte[] EncodeTranscribe(string language, ReadOnlySpan<float> pcm16kMono)
    {
        string normalized = string.IsNullOrWhiteSpace(language) ? "auto" : language.Trim();
        byte[] langBytes = Encoding.UTF8.GetBytes(normalized);
        if (langBytes.Length == 0 || langBytes.Length > MaxLanguageUtf8Bytes)
        {
            throw new InvalidDataException("Invalid dictation language.");
        }

        int pcmBytesLength = checked(pcm16kMono.Length * sizeof(float));
        int totalBody = checked(4 + langBytes.Length + 4 + pcmBytesLength);
        if (totalBody + 1 > MaxTranscribeFrameBytes)
        {
            throw new InvalidDataException("Dictation audio payload exceeds maximum frame size.");
        }

        byte[] body = new byte[totalBody];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0, 4), langBytes.Length);
        langBytes.CopyTo(body.AsSpan(4));
        int sampleCountOffset = 4 + langBytes.Length;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(sampleCountOffset, 4), pcm16kMono.Length);
        if (!pcm16kMono.IsEmpty)
        {
            if (BitConverter.IsLittleEndian)
            {
                MemoryMarshal.AsBytes(pcm16kMono).CopyTo(body.AsSpan(sampleCountOffset + 4));
            }
            else
            {
                int dst = sampleCountOffset + 4;
                for (int i = 0; i < pcm16kMono.Length; i++)
                {
                    BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(dst + (i * sizeof(float)), sizeof(float)), pcm16kMono[i]);
                }
            }
        }

        return body;
    }

    public static (string Language, float[] Samples) DecodeTranscribe(ReadOnlySpan<byte> body)
    {
        if (body.Length < 8 || body.Length + 1 > MaxTranscribeFrameBytes)
        {
            throw new InvalidDataException("Invalid dictation transcribe payload.");
        }

        int langLen = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(0, 4));
        if (langLen < 1 || langLen > MaxLanguageUtf8Bytes || 4 + langLen + 4 > body.Length)
        {
            throw new InvalidDataException("Invalid dictation language length.");
        }

        string language = Encoding.UTF8.GetString(body.Slice(4, langLen));
        int sampleCountOffset = 4 + langLen;
        int sampleCount = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(sampleCountOffset, 4));
        if (sampleCount < 0)
        {
            throw new InvalidDataException("Negative dictation sample count.");
        }

        long expectedPcmBytes = (long)sampleCount * sizeof(float);
        int actualPcmBytes = body.Length - (sampleCountOffset + 4);
        if (expectedPcmBytes != actualPcmBytes)
        {
            throw new InvalidDataException("Dictation PCM payload length mismatch.");
        }

        if (sampleCount == 0)
        {
            return (language, []);
        }

        float[] samples = new float[sampleCount];
        ReadOnlySpan<byte> pcmSpan = body.Slice(sampleCountOffset + 4, actualPcmBytes);
        if (BitConverter.IsLittleEndian)
        {
            pcmSpan.CopyTo(MemoryMarshal.AsBytes(samples.AsSpan()));
        }
        else
        {
            for (int i = 0; i < sampleCount; i++)
            {
                samples[i] = BinaryPrimitives.ReadSingleLittleEndian(pcmSpan.Slice(i * sizeof(float), sizeof(float)));
            }
        }

        return (language, samples);
    }

    public static byte[] EncodeTranscript(string text)
    {
        string value = text ?? string.Empty;
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        if (utf8.Length + 5 > MaxResponseFrameBytes)
        {
            throw new InvalidDataException("Transcript response exceeds maximum frame size.");
        }

        byte[] body = new byte[4 + utf8.Length];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0, 4), utf8.Length);
        utf8.CopyTo(body.AsSpan(4));
        return body;
    }

    public static string DecodeTranscript(ReadOnlySpan<byte> body)
    {
        if (body.Length < 4 || body.Length + 1 > MaxResponseFrameBytes)
        {
            throw new InvalidDataException("Invalid transcript response payload.");
        }

        int len = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(0, 4));
        if (len < 0 || 4 + len != body.Length)
        {
            throw new InvalidDataException("Invalid transcript UTF-8 length.");
        }

        return len == 0 ? string.Empty : Encoding.UTF8.GetString(body.Slice(4, len));
    }

    public static byte[] EncodeError(string errorCode)
    {
        string code = string.IsNullOrWhiteSpace(errorCode) ? "dictation_error" : errorCode.Trim();
        byte[] utf8 = Encoding.UTF8.GetBytes(code);
        if (utf8.Length > MaxErrorCodeUtf8Bytes)
        {
            utf8 = utf8[..MaxErrorCodeUtf8Bytes];
        }

        byte[] body = new byte[4 + utf8.Length];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0, 4), utf8.Length);
        utf8.CopyTo(body.AsSpan(4));
        return body;
    }

    public static string DecodeError(ReadOnlySpan<byte> body)
    {
        if (body.Length < 4 || body.Length > 4 + MaxErrorCodeUtf8Bytes)
        {
            throw new InvalidDataException("Invalid error response payload.");
        }

        int len = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(0, 4));
        if (len < 0 || 4 + len != body.Length)
        {
            throw new InvalidDataException("Invalid error code length.");
        }

        return len == 0 ? "dictation_error" : Encoding.UTF8.GetString(body.Slice(4, len));
    }
}

/// <summary>Builds a compact, dynamic Whisper initial_prompt from the user's own
/// indexed app and project/folder names (no hardcoded brand or app lists) so proper
/// nouns and technical terms transcribe accurately without irreversible post-editing.</summary>
public static class DictationHotwordPrompt
{
    public const int DefaultMaxChars = 220;

    public static string? Build(
        IEnumerable<string>? appNames,
        IEnumerable<string>? folderNames = null,
        int maxChars = DefaultMaxChars)
    {
        if (maxChars < 16)
        {
            return null;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var selected = new List<string>(24);
        int length = 0;

        void TryAddSequence(IEnumerable<string>? source)
        {
            if (source is null)
            {
                return;
            }

            foreach (string raw in source)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                string candidate = NormalizeTerm(raw);
                if (candidate.Length is < 3 or > 36 || !IsUsefulHotword(candidate))
                {
                    continue;
                }

                if (!seen.Add(candidate))
                {
                    continue;
                }

                int added = selected.Count == 0 ? candidate.Length : candidate.Length + 2;
                if (length + added > maxChars)
                {
                    continue;
                }

                selected.Add(candidate);
                length += added;
                if (length >= maxChars - 4)
                {
                    break;
                }
            }
        }

        TryAddSequence(appNames);
        TryAddSequence(folderNames);

        return selected.Count == 0 ? null : string.Join(", ", selected);
    }

    static string NormalizeTerm(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        bool prevSpace = false;
        foreach (char ch in raw.Trim())
        {
            if (ch is '\r' or '\n' or '\t' or ',')
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }

                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }

                continue;
            }

            sb.Append(ch);
            prevSpace = false;
        }

        return sb.ToString().Trim();
    }

    static bool IsUsefulHotword(string term)
    {
        if (term.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0)
        {
            return false;
        }

        bool hasLetter = false;
        foreach (char ch in term)
        {
            if (char.IsLetter(ch))
            {
                hasLetter = true;
                break;
            }
        }

        return hasLetter;
    }
}
