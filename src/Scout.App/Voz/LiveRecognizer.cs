using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Scout.Core;
using SherpaOnnx;

namespace Scout;

/// <summary>An engine that writes Spanish while it hears.</summary>
internal interface ILiveRecognizer : IDisposable
{
    /// <param name="samples">Everything said so far.</param>
    /// <param name="partial">The person is still speaking.</param>
    string Transcribe(float[] samples, bool partial);
}

/// <summary>Kroko, for who downloaded it and does not have TinyASR yet. Writes while it hears. Scout always sends everything said so far. The engine works in pieces of 1.3 s, too
/// long to see the words appear, so an order is worked out whole each time, about a quarter of a second. A long
/// dictation goes piece by piece, and each step costs the same. On the processor, about 290 MB.</summary>
internal sealed class LiveRecognizer : ILiveRecognizer
{
    const int Rate = 16000;
    const int OrderSamples = Rate * 8;

    readonly OnlineRecognizer recognizer;
    OnlineStream? stream;
    VoiceLeveler leveler = new();
    int heard;
    byte[] heardHash = [];
    string written = "";

    internal LiveRecognizer(LiveSpeechModel model)
    {
        // By name and from its own folder: the engine does not open paths with accents.
        Environment.CurrentDirectory = Path.GetDirectoryName(model.Encoder.Path)!;
        var config = new OnlineRecognizerConfig();
        config.FeatConfig.SampleRate = Rate;
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.Transducer.Encoder = Name(model.Encoder);
        config.ModelConfig.Transducer.Decoder = Name(model.Decoder);
        config.ModelConfig.Transducer.Joiner = Name(model.Joiner);
        config.ModelConfig.Tokens = Name(model.Tokens);
        config.ModelConfig.NumThreads = 1;
        config.ModelConfig.Provider = "cpu";
        // Without it the model is loaded twice, the first time only to find out which one it is.
        config.ModelConfig.ModelType = "zipformer2";
        config.DecodingMethod = "greedy_search";
        recognizer = new OnlineRecognizer(config);
        // The first sentence should not pay for the preparation either.
        Transcribe(new float[Rate], partial: false);

        string Name(SpeechModelFile file) =>
            string.Equals(Path.GetDirectoryName(file.Path), Environment.CurrentDirectory, StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileName(file.Path)
                : throw new InvalidDataException("The files of the model are not together.");
    }

    public string Transcribe(float[] samples, bool partial)
    {
        if (partial && samples.Length <= OrderSamples)
        {
            Forget();
            return written = Finish(samples);
        }

        if (stream is null || samples.Length < heard || !Hash(samples.AsSpan(0, heard)).AsSpan().SequenceEqual(heardHash))
        {
            Restart();
        }

        Hear(leveler.Append(samples.AsSpan(heard)));
        heard = samples.Length;
        heardHash = Hash(samples);
        if (partial)
        {
            string text = Work();
            // The piece being heard is not worked out yet: words already in the bar are not taken away meanwhile.
            return written.StartsWith(text, StringComparison.OrdinalIgnoreCase) ? written : written = text;
        }

        string final = Finish([]);
        written = "";
        return final;
    }

    /// <summary>With <paramref name="whole"/>, from the beginning; without it, what the current recording still lacks.</summary>
    string Finish(float[] whole)
    {
        if (stream is null)
        {
            Restart();
            Hear(leveler.Append(whole));
        }

        Hear(leveler.Flush());
        // Silence, so that the last word is worked out as well.
        Hear(new float[Rate]);
        stream!.InputFinished();
        string text = Work();
        Forget();
        return text;
    }

    string Work()
    {
        while (recognizer.IsReady(stream!))
        {
            recognizer.Decode(stream!);
        }

        // It writes the pauses as commas, and an order or a search has none.
        return recognizer.GetResult(stream!).Text.Replace(", ", " ", StringComparison.Ordinal);
    }

    void Forget()
    {
        stream?.Dispose();
        stream = null;
        heard = 0;
    }

    void Restart()
    {
        Forget();
        stream = recognizer.CreateStream();
        leveler = new VoiceLeveler();
        heardHash = Hash([]);
        stream.AcceptWaveform(Rate, VoiceLeadIn.Quiet());
    }

    void Hear(float[] sound)
    {
        if (sound.Length > 0)
        {
            stream!.AcceptWaveform(Rate, sound);
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(sound.AsSpan()));
        }
    }

    static byte[] Hash(ReadOnlySpan<float> samples) => SHA256.HashData(MemoryMarshal.AsBytes(samples));

    public void Dispose()
    {
        stream?.Dispose();
        recognizer.Dispose();
    }
}
