using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using Scout;

internal static partial class Program
{
    static async Task RunBinaryProtocolChecks(LlamaBackendOptions options)
    {
        // MaxSequences bounds validation.
        Check(options.MaxSequences == 16, "LlamaBackendOptions defaults MaxSequences to 16");
        await Expect<ArgumentOutOfRangeException>(
            () => Task.FromResult(new Fixture(options with { MaxSequences = 0 }).Backend()),
            "Rechaza MaxSequences menor que 1");
        await Expect<ArgumentOutOfRangeException>(
            () => Task.FromResult(new Fixture(options with { MaxSequences = 65 }).Backend()),
            "Rechaza MaxSequences mayor que 64");

        // Profile isolation (|ipc-b11671-v2) and unchanged MediaProfile contract.
        await using (var workerBackend = new NativeWorkerBackend(options))
        await using (var cpuWorker = new NativeWorkerBackend(options with { Device = "none", MaxSequences = 8 }))
        {
            Check(workerBackend.Profile.Id.EndsWith("|ipc-b11671-v2|chunk=1600-256|title=document-name", StringComparison.Ordinal),
                "NativeWorkerBackend expone el perfil aislado |ipc-b11671-v2 con el troceo y título que realmente vectoriza");
            await using var legacyBackend = new LlamaEmbeddingBackend(options);
            string legacyBase = legacyBackend.Profile.Id;
            Check(workerBackend.Profile.Id[..workerBackend.Profile.Id.IndexOf("|ipc-b11671-", StringComparison.Ordinal)] == legacyBase,
                "la parte previa a |ipc-b11671- sigue siendo el perfil del runtime anterior, cuyo índice se sigue consultando");
            Check(workerBackend.Profile.Id == cpuWorker.Profile.Id,
                "MaxSequences y dispositivo no fragmentan la identidad del perfil nativo");
            await Expect<ArgumentException>(
                () => workerBackend.EmbedAsync(Enumerable.Repeat("texto", 33).ToArray(), EmbeddingInputKind.Document, CancellationToken.None),
                "NativeWorkerBackend rechaza lotes mayores a 32 textos");
        }

        // A native worker that never answers must surface as an exceeded deadline, never as
        // a cancellation: "The operation was canceled." reached the user as an engine
        // verification failure, indistinguishable from their own cancel, and Auto never
        // fell back to CPU because cancellations are not retried.
        static Process? Stalled(ProcessStartInfo info)
        {
            var silent = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            silent.ArgumentList.Add("-NoProfile"); silent.ArgumentList.Add("-Command"); silent.ArgumentList.Add("Start-Sleep -Seconds 60");
            return Process.Start(silent);
        }
        await using (var stalled = new NativeWorkerBackend(options with { StartupTimeout = TimeSpan.FromMilliseconds(1500) }, Stalled))
            await Expect<TimeoutException>(() => stalled.StartAsync(CancellationToken.None),
                "un worker nativo que no termina de arrancar se notifica como plazo excedido, no como cancelación");
        await Expect<TimeoutException>(() => NativeWorkerBackend.EnumerateDevices(options, CancellationToken.None, Stalled, TimeSpan.FromMilliseconds(1500)),
            "un inventario nativo que no responde se notifica como plazo excedido, no como cancelación");
        await using (var cancelled = new NativeWorkerBackend(options with { StartupTimeout = TimeSpan.FromSeconds(30) }, Stalled))
        {
            using var cancel = new CancellationTokenSource(500);
            await Expect<OperationCanceledException>(() => cancelled.StartAsync(cancel.Token),
                "cancelar de verdad el arranque del worker nativo sigue siendo una cancelación");
        }

        // Binary text request round-trip for 32 diverse texts (English, Spanish, code).
        string[] texts = Enumerable.Range(0, 32)
            .Select(i => i % 3 == 0
                ? $"title: Doc {i} | text: Configuración de sensores y reconexión automática #{i}"
                : i % 3 == 1
                    ? $"task: code retrieval | query: public static int Parse_{i}(ReadOnlySpan<byte> frame) => frame[{i}];"
                    : $"task: search result | query: vulkan multi-sequence batching throughput {i}")
            .ToArray();
        using (var pipe = new MemoryStream())
        {
            await NativeWorkerProtocol.WriteTextRequestAsync(pipe, texts, CancellationToken.None);
            pipe.Position = 0;
            byte[] frame = await NativeWorkerProtocol.ReadFrameAsync(pipe, CancellationToken.None);
            var (op, decodedTexts, decodedMedia) = NativeWorkerProtocol.ReadBinaryRequest(frame);
            Check(op == 1 && decodedMedia is null && decodedTexts is not null && decodedTexts.SequenceEqual(texts),
                "Protocolo binario IPC preserva exactamente 32 textos UTF-8");
        }

        // Binary media request round-trip without Base64 bloat.
        byte[] media = Enumerable.Range(0, 4096).Select(i => (byte)(i * 31)).ToArray();
        using (var pipe = new MemoryStream())
        {
            await NativeWorkerProtocol.WriteMediaRequestAsync(pipe, media, CancellationToken.None);
            pipe.Position = 0;
            byte[] frame = await NativeWorkerProtocol.ReadFrameAsync(pipe, CancellationToken.None);
            var (op, decodedTexts, decodedMedia) = NativeWorkerProtocol.ReadBinaryRequest(frame);
            Check(frame.Length == 6 + media.Length && op == 2 && decodedTexts is null && decodedMedia is not null && decodedMedia.SequenceEqual(media),
                "Protocolo binario IPC envía medios sin sobrecarga Base64/JSON");
        }

        // Binary 32x256 float vectors response round-trip and exact compact byte size.
        float[][] vectors = Enumerable.Range(0, 32)
            .Select(row => Enumerable.Range(0, 256).Select(col => (row + 1) * 0.01f + col * 0.0001f).ToArray())
            .ToArray();
        using (var pipe = new MemoryStream())
        {
            await NativeWorkerProtocol.WriteBinaryVectorsResponseAsync(pipe, vectors, 16, CancellationToken.None);
            pipe.Position = 0;
            byte[] frame = await NativeWorkerProtocol.ReadFrameAsync(pipe, CancellationToken.None);
            Check(frame.Length == 14 + 32 * 256 * sizeof(float),
                "Respuesta binaria IPC de 32x256 floats ocupa exactamente 32782 bytes");
            var (decodedVectors, maxSubBatchSize) = NativeWorkerProtocol.ReadVectorsResponse(frame, 32);
            Check(maxSubBatchSize == 16 && decodedVectors.Length == 32 &&
                  Enumerable.Range(0, 32).All(i => decodedVectors[i].SequenceEqual(vectors[i])),
                "Respuesta binaria IPC reconstruye exactamente los 32x256 floats y maxSubBatchSize");
        }

        // Binary error response round-trip.
        using (var pipe = new MemoryStream())
        {
            await NativeWorkerProtocol.WriteBinaryErrorResponseAsync(pipe, nameof(InvalidDataException), CancellationToken.None);
            pipe.Position = 0;
            byte[] frame = await NativeWorkerProtocol.ReadFrameAsync(pipe, CancellationToken.None);
            bool threw = false;
            try { NativeWorkerProtocol.ReadVectorsResponse(frame, 1); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("InvalidDataException", StringComparison.Ordinal)) { threw = true; }
            Check(threw, "Respuesta binaria IPC propaga errores tipados del worker");
        }

        // Reject truncated / malformed binary frames.
        bool rejectedTruncated = false;
        try { NativeWorkerProtocol.ReadVectorsResponse([0x03, 0x00, 0x01, 0x00, 0x00, 0x00], 1); }
        catch (InvalidDataException) { rejectedTruncated = true; }
        Check(rejectedTruncated, "Rechaza marcos binarios truncados o malformados");

        bool rejectedTrailing = false;
        try
        {
            using var pipe = new MemoryStream();
            await NativeWorkerProtocol.WriteTextRequestAsync(pipe, ["hola"], CancellationToken.None);
            byte[] valid = pipe.ToArray()[4..];
            byte[] trailing = [.. valid, 0x00];
            NativeWorkerProtocol.ReadBinaryRequest(trailing);
        }
        catch (InvalidDataException) { rejectedTrailing = true; }
        Check(rejectedTrailing, "Rechaza marcos binarios de texto con bytes sobrantes");
    }

    static async Task BatchVerify(string server, string model, string device)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var runtime = await LlamaPinnedRuntime.CreateAsync(server, model, deadline.Token);
        var baseOptions = runtime.CreateOptions(device, threads: 4);

        string[] diverse =
        [
            "title: Firmware | text: Microcontroller sensor reconnection and watchdog recovery over SPI bus.",
            "title: Contrato | text: La cláusula cuarta establece los límites de retención de datos y auditoría local.",
            "title: Code | text: public static async Task<int> ComputeAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct) => buffer.Length;",
            "task: search result | query: how to configure Vulkan backend memory limits on Windows 11",
            "task: code retrieval | query: parse little endian int32 header from pipe stream",
            "title: Notes | text: Short note about baking sourdough bread with 75% hydration and cold fermentation.",
            "title: Redes | text: Análisis de latencia TCP en redes locales y diagnóstico de paquetes perdidos.",
            "title: Math | text: Eigenvalues of symmetric positive semi-definite matrices are always non-negative real numbers.",
            "title: SQL | text: SELECT path, title FROM documents WHERE updated_utc > @cutoff ORDER BY rank DESC LIMIT 25;",
            "task: search result | query: buscar documentos sobre facturación electrónica y certificados digitales",
            "title: Audio | text: Whisper speech transcription pipeline with 16kHz mono PCM resampling via ffmpeg.",
            "title: Physics | text: Conservation of angular momentum in closed orbital systems under central forces.",
            "task: code retrieval | query: sqlite pragma journal_mode wal synchronous normal cache_size",
            "title: Arquitectura | text: Separación de privilegios entre el servicio NTFS privilegiado y la interfaz WPF.",
            "title: Chemistry | text: Buffer capacity reaches its maximum when pH equals the pKa of the weak acid.",
            "task: search result | query: diferencia entre índice léxico FTS5 y vectores semánticos cuantizados"
        ];
        string[] batch32 = diverse.Concat(Enumerable.Range(16, 16)
            .Select(i => $"title: Fragmento {i} | text: " + string.Concat(Enumerable.Repeat($"Evaluación de lote nativo {i} con múltiples secuencias en llama.cpp. ", 3)))).ToArray();

        // Long chunks (~684 tokens each) to force token-budget splitting within BatchTokens=4096.
        string longBody = string.Concat(Enumerable.Repeat("Control de sensores, firmware y reconexión de una red de microcontroladores. ", 45))[..3000];
        string[] longBatch16 = Enumerable.Range(0, 16).Select(i => $"title: Largo {i} | text: {longBody}").ToArray();

        static double Cosine(float[] a, float[] b) => a.Zip(b, (x, y) => (double)x * y).Sum();

        // 1. Baseline Sequences = 1 (Embed per item, 1 warmup + 3 timed passes).
        float[][] baseline32;
        float[][] baselineLong16;
        double seq1DiverseMs, seq1LongMs;
        using (var api1 = new NativeLlamaApi(baseOptions with { MaxSequences = 1 }))
        {
            baseline32 = batch32.Select(api1.Embed).ToArray(); // warmup
            var sw = Stopwatch.StartNew();
            for (int pass = 0; pass < 3; pass++)
                for (int i = 0; i < batch32.Length; i++)
                    _ = api1.Embed(batch32[i]);
            sw.Stop();
            seq1DiverseMs = sw.Elapsed.TotalMilliseconds / 3.0;

            baselineLong16 = longBatch16.Select(api1.Embed).ToArray(); // warmup
            var swLong = Stopwatch.StartNew();
            for (int pass = 0; pass < 3; pass++)
                for (int i = 0; i < longBatch16.Length; i++)
                    _ = api1.Embed(longBatch16[i]);
            swLong.Stop();
            seq1LongMs = swLong.Elapsed.TotalMilliseconds / 3.0;
        }

        var results = new List<object>
        {
            new
            {
                sequences = 1,
                diverse_32_ms = Math.Round(seq1DiverseMs, 2),
                diverse_texts_per_sec = Math.Round(32.0 / (seq1DiverseMs / 1000.0), 2),
                long16_ms = Math.Round(seq1LongMs, 2),
                long16_texts_per_sec = Math.Round(16.0 / (seq1LongMs / 1000.0), 2),
                min_cosine_diverse = 1.0,
                min_cosine_long = 1.0
            }
        };

        // 2. Test Sequences = 8, 16, 32 on diverse32 & long16 (warmup + 3 timed passes).
        foreach (int seqs in new[] { 8, 16, 32 })
        {
            using var api = new NativeLlamaApi(baseOptions with { MaxSequences = seqs });
            var got32 = api.EmbedBatch(batch32, out int sub32); // warmup
            var gotLong16 = api.EmbedBatch(longBatch16, out int subLong); // warmup

            double minCos32 = Enumerable.Range(0, 32).Min(i => Cosine(baseline32[i], got32[i]));
            if (minCos32 < 0.9999)
                throw new InvalidDataException($"Cosine equivalence below 0.9999 for Sequences={seqs} (diverse32): {minCos32}");

            double minCosLong = Enumerable.Range(0, 16).Min(i => Cosine(baselineLong16[i], gotLong16[i]));
            if (minCosLong < 0.9999)
                throw new InvalidDataException($"Cosine equivalence below 0.9999 for Sequences={seqs} (long16): {minCosLong}");

            var sw = Stopwatch.StartNew();
            for (int pass = 0; pass < 3; pass++)
                _ = api.EmbedBatch(batch32, out _);
            sw.Stop();
            double diverseMs = sw.Elapsed.TotalMilliseconds / 3.0;

            var swLong = Stopwatch.StartNew();
            for (int pass = 0; pass < 3; pass++)
                _ = api.EmbedBatch(longBatch16, out _);
            swLong.Stop();
            double longMs = swLong.Elapsed.TotalMilliseconds / 3.0;

            results.Add(new
            {
                sequences = seqs,
                max_sub_batch_diverse32 = sub32,
                diverse_32_ms = Math.Round(diverseMs, 2),
                diverse_texts_per_sec = Math.Round(32.0 / (diverseMs / 1000.0), 2),
                max_sub_batch_long16 = subLong,
                long16_ms = Math.Round(longMs, 2),
                long16_texts_per_sec = Math.Round(16.0 / (longMs / 1000.0), 2),
                min_cosine_diverse = Math.Round(minCos32, 7),
                min_cosine_long = Math.Round(minCosLong, 7)
            });
        }

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            kind = "native-batch-hardware-verification",
            device,
            context_tokens = baseOptions.ContextTokens,
            batch_tokens = baseOptions.BatchTokens,
            results
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
