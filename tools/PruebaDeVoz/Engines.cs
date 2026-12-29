using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout.VoiceTrial;

internal interface IEngine : IAsyncDisposable
{
    string Name { get; }
    /// <summary>For the report: what it runs on.</summary>
    string Where { get; }
    Task LoadAsync(CancellationToken token);
    /// <summary>What it hears in a whole phrase. The samples are not changed.</summary>
    Task<string> HearAsync(float[] samples, CancellationToken token);
}

/// <summary>The engine that writes live in Scout, with Scout's own code.</summary>
internal sealed class Kroko(ModelStore store) : IEngine
{
    LiveRecognizer? recognizer;
    public string Name => "Kroko";
    public string Where => "procesador";

    public Task LoadAsync(CancellationToken token) => Task.Run(() =>
    {
        var parts = ModelCatalog.SpanishDictation.Parts;
        recognizer = new LiveRecognizer(new(File(ModelCatalog.SpanishDictation), File(parts[0]), File(parts[1]), File(parts[2])));
        SpeechModelFile File(CatalogModel model) => new(Path.GetFullPath(store.PathOf(model)), model.Sha256);
    }, token);

    public Task<string> HearAsync(float[] samples, CancellationToken token) => Task.Run(() => recognizer!.Transcribe((float[])samples.Clone(), partial: false).Trim(), token);
    /// <summary>What would be in the bar at that moment.</summary>
    internal string SoFar(float[] samples) => recognizer!.Transcribe(samples, partial: true).Trim();
    public ValueTask DisposeAsync() { recognizer?.Dispose(); return default; }
}

/// <summary>The larger one that hears the phrase again in Scout, with Scout's own code, but without a limit of time.</summary>
internal sealed class Cohere(ModelStore store) : IEngine
{
    CarefulHearing? hearing;
    public string Name => "Cohere";
    public string Where => hearing?.Device is null or "none" ? "procesador" : "tarjeta gráfica (" + hearing.Device + ")";

    public async Task LoadAsync(CancellationToken token)
    {
        hearing = new CarefulHearing(() => store) { Patience = TimeSpan.FromSeconds(60) };
        if (!await hearing.PrepareAsync(token)) throw new InvalidOperationException("Cohere no abrió: " + hearing.State);
    }

    public async Task<string> HearAsync(float[] samples, CancellationToken token)
    {
        // It is unloaded after a while without use, and the person may take a rest.
        if (!hearing!.Ready && !await hearing.PrepareAsync(token)) throw new InvalidOperationException("Cohere se cerró: " + hearing.State);
        return await hearing.HearAsync(samples, token) ?? "";
    }

    public ValueTask DisposeAsync() => hearing?.DisposeAsync() ?? default;
}

/// <summary>TinyASR (Apache 2.0), which is not in Scout: its library and its model come with this program.</summary>
internal sealed unsafe class Tiny(string folder) : IEngine
{
    const string Library = "tinyasr";
    [DllImport(Library)] static extern nint tinyasr_load_file([MarshalAs(UnmanagedType.LPUTF8Str)] string asr, [MarshalAs(UnmanagedType.LPUTF8Str)] string vad, byte* error, nuint length);
    [DllImport(Library)] static extern void tinyasr_free(nint models);
    [DllImport(Library)] static extern void tinyasr_set_threads(nint models, uint threads);
    [DllImport(Library)] static extern nint tinyasr_session_new(nint models, [MarshalAs(UnmanagedType.LPUTF8Str)] string language, nint clock, uint beam, int lowCpu, byte* error, nuint length);
    [DllImport(Library)] static extern nint tinyasr_session_push(nint session, float* samples, nuint count);
    [DllImport(Library)] static extern nint tinyasr_session_finish(nint session);
    [DllImport(Library)] static extern void tinyasr_session_free(nint session);

    nint models;
    public string Name => "TinyASR";
    public string Where => "procesador";

    public Task LoadAsync(CancellationToken token) => Task.Run(() =>
    {
        NativeLibrary.SetDllImportResolver(typeof(Tiny).Assembly, (name, _, _) => name == Library ? NativeLibrary.Load(Path.Combine(folder, "tinyasr.dll")) : 0);
        byte* error = stackalloc byte[512];
        models = tinyasr_load_file(Path.Combine(folder, "en-es-it-pt.tzf"), Path.Combine(folder, "silero_vad.onnx"), error, 512);
        if (models == 0) throw new InvalidOperationException("TinyASR no abrió: " + Marshal.PtrToStringUTF8((nint)error));
        tinyasr_set_threads(models, 2);
    }, token);

    public Task<string> HearAsync(float[] samples, CancellationToken token) => Task.Run(() => Hear(samples), token);

    /// <summary>Fed as if it were live, a tenth of a second each time, and then its second pass over the whole phrase.</summary>
    string Hear(float[] samples)
    {
        byte* error = stackalloc byte[512];
        nint session = tinyasr_session_new(models, "es", 0, 0, 0, error, 512);
        if (session == 0) throw new InvalidOperationException("TinyASR: " + Marshal.PtrToStringUTF8((nint)error));
        try
        {
            float loudest = samples.Length == 0 ? 0 : samples.Max(Math.Abs), gain = Math.Min(20f, .5f / Math.Max(.015f, loudest));
            float[] raised = [.. samples.Select(one => Math.Clamp(one * gain, -1f, 1f))];
            var done = new System.Collections.Generic.List<string>();
            for (int at = 0; at < raised.Length; at += 1600)
            {
                fixed (float* start = &raised[at]) Take(tinyasr_session_push(session, start, (nuint)Math.Min(1600, raised.Length - at)));
            }

            Take(tinyasr_session_finish(session));
            return string.Join(' ', done).Trim();

            void Take(nint answer)
            {
                using var events = JsonDocument.Parse(Marshal.PtrToStringUTF8(answer) ?? "[]");
                foreach (var one in events.RootElement.EnumerateArray())
                {
                    string type = one.GetProperty("type").GetString()!;
                    if (type is not ("commit" or "replace")) continue;
                    if (type == "replace") done.Clear();
                    done.AddRange(one.GetProperty("words").EnumerateArray().Select(word => word.GetProperty("text").GetString()!.Trim()));
                }
            }
        }
        finally
        {
            tinyasr_session_free(session);
        }
    }

    public ValueTask DisposeAsync() { if (models != 0) tinyasr_free(models); models = 0; return default; }
}
