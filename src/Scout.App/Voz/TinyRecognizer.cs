using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Scout.Core;

namespace Scout;

/// <summary>Writes while it hears, with TinyASR: every 0.32 s it goes over the sentence that is still open, and it only hears
/// each piece of sound once. On the processor, one thread and about 120 MB. Scout always sends everything said so far.</summary>
internal sealed unsafe class TinyRecognizer : ILiveRecognizer
{
    const string Library = "tinyasr.dll";
    const int Rate = 16000, ErrorBytes = 512;

    nint models, session;
    VoiceLeveler leveler = new();
    SteadyWords steady = new();
    readonly List<string> done = [];
    readonly List<string> open = [];
    int heard;
    byte[] heardHash = [];

    /// <summary>It is built with Scout. A computer without the tools for it builds Scout all the same, without this engine.</summary>
    internal static bool Built => File.Exists(Path.Combine(AppContext.BaseDirectory, Library));

    internal TinyRecognizer(TinySpeechModel model)
    {
        byte* error = stackalloc byte[ErrorBytes];
        byte* words = Unpack(model.Words.Path, out nuint wordsLength), voice = null;
        try
        {
            voice = Unpack(model.Voice.Path, out nuint voiceLength);
            models = tinyasr_load(words, wordsLength, voice, voiceLength, error, ErrorBytes);
        }
        finally
        {
            NativeMemory.Free(words);
            NativeMemory.Free(voice);
        }

        if (models == 0)
        {
            throw new InvalidOperationException("TinyASR: " + Marshal.PtrToStringUTF8((nint)error));
        }

        // The first sentence should not pay for the preparation.
        Transcribe(new float[Rate], partial: false);
    }

    public string Transcribe(float[] samples, bool partial)
    {
        if (session == 0 || samples.Length < heard || !Hash(samples.AsSpan(0, heard)).AsSpan().SequenceEqual(heardHash))
        {
            Restart();
        }

        Hear(leveler.Append(samples.AsSpan(heard)));
        heard = samples.Length;
        if (partial)
        {
            heardHash = Hash(samples);
            return Written(steady.Show([.. done, .. open], samples.Length));
        }

        Hear(leveler.Flush());
        Take(tinyasr_session_finish(session));
        string text = Written(done);
        Forget();
        return text;
    }

    /// <summary>It writes the pauses as commas and closes every phrase, and an order or a search has neither.</summary>
    static string Written(IEnumerable<string> words) =>
        string.Join(' ', words).Replace(", ", " ", StringComparison.Ordinal).TrimEnd('.', '…', ',', ' ');

    void Hear(float[] sound)
    {
        if (sound.Length == 0)
        {
            return;
        }

        fixed (float* start = sound)
        {
            Take(tinyasr_session_push(session, start, (nuint)sound.Length));
        }

        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(sound.AsSpan()));
    }

    void Take(nint answer)
    {
        using var events = JsonDocument.Parse(Marshal.PtrToStringUTF8(answer) ?? "[]");
        foreach (var one in events.RootElement.EnumerateArray())
        {
            switch (one.GetProperty("type").GetString())
            {
                case "commit":
                    open.Clear();
                    Add(done, one.GetProperty("words"));
                    break;
                case "partial":
                    open.Clear();
                    Add(open, one.GetProperty("open"));
                    Add(open, one.GetProperty("tail"));
                    break;
            }
        }

        static void Add(List<string> to, JsonElement words)
        {
            foreach (var word in words.EnumerateArray())
            {
                if (word.GetProperty("text").GetString()?.Trim() is { Length: > 0 } text)
                {
                    to.Add(text);
                }
            }
        }
    }

    void Restart()
    {
        Forget();
        byte* error = stackalloc byte[ErrorBytes];
        session = tinyasr_session_new(models, "es", 0, 0, 0, error, ErrorBytes);
        if (session == 0)
        {
            throw new InvalidOperationException("TinyASR: " + Marshal.PtrToStringUTF8((nint)error));
        }

        leveler = new VoiceLeveler();
        steady = new SteadyWords();
        heardHash = Hash([]);
        Hear(VoiceLeadIn.Quiet());
    }

    void Forget()
    {
        tinyasr_session_free(session);
        session = 0;
        heard = 0;
        done.Clear();
        open.Clear();
    }

    static byte[] Hash(ReadOnlySpan<float> samples) => SHA256.HashData(MemoryMarshal.AsBytes(samples));

    /// <summary>The model travels compressed. It is only needed whole while the engine takes it, so it is not left to the
    /// memory that .NET keeps.</summary>
    static byte* Unpack(string path, out nuint length)
    {
        using var file = File.OpenRead(path);
        Span<byte> size = stackalloc byte[4];
        file.Seek(-4, SeekOrigin.End);
        file.ReadExactly(size);
        file.Position = 0;
        length = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(size);
        byte* bytes = (byte*)NativeMemory.Alloc(length);
        try
        {
            using var zip = new GZipStream(file, CompressionMode.Decompress);
            using var target = new UnmanagedMemoryStream(bytes, 0, (long)length, FileAccess.Write);
            zip.CopyTo(target);
            return target.Length == (long)length ? bytes : throw new InvalidDataException("The model is incomplete.");
        }
        catch
        {
            NativeMemory.Free(bytes);
            throw;
        }
    }

    public void Dispose()
    {
        Forget();
        tinyasr_free(models);
        models = 0;
    }

    [DllImport(Library)] static extern nint tinyasr_load(byte* asr, nuint asrLength, byte* vad, nuint vadLength, byte* error, nuint errorLength);
    [DllImport(Library)] static extern void tinyasr_free(nint models);
    [DllImport(Library)] static extern nint tinyasr_session_new(nint models, [MarshalAs(UnmanagedType.LPUTF8Str)] string language, nint clock, uint beam, int lowCpu, byte* error, nuint errorLength);
    [DllImport(Library)] static extern nint tinyasr_session_push(nint session, float* samples, nuint count);
    [DllImport(Library)] static extern nint tinyasr_session_finish(nint session);
    [DllImport(Library)] static extern void tinyasr_session_free(nint session);
}
