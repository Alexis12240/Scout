using System.Buffers.Binary;
using System.Text;
using Scout.Core;

int passed = 0;

void Check(bool condition, string name)
{
    if (!condition)
    {
        throw new InvalidOperationException($"FAIL: {name}");
    }

    passed++;
}

void CheckThrows<TException>(Action action, string name) where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        passed++;
        return;
    }

    throw new InvalidOperationException($"FAIL (expected {typeof(TException).Name}): {name}");
}

async Task CheckThrowsAsync<TException>(Func<Task> action, string name) where TException : Exception
{
    try
    {
        await action();
    }
    catch (TException)
    {
        passed++;
        return;
    }

    throw new InvalidOperationException($"FAIL (expected {typeof(TException).Name}): {name}");
}

// ============================================================================
// 1. DictationOptions normalization
// ============================================================================
{
    var defaults = new DictationOptions();
    Check(defaults.NormalizedLanguage() == "auto", "options_default_lang_auto");
    Check(defaults.EffectiveMaxUtteranceSeconds == 60, "options_default_max_utterance_60s");
    Check(defaults.EffectiveIdleTimeout == TimeSpan.FromSeconds(90), "options_default_idle_timeout_90s");

    Check(new DictationOptions(Language: " ES ").NormalizedLanguage() == "es", "options_lang_es");
    Check(new DictationOptions(Language: "en").NormalizedLanguage() == "en", "options_lang_en");
    Check(new DictationOptions(Language: "fr").NormalizedLanguage() == "fr", "options_lang_valid_iso");
    Check(new DictationOptions(Language: "es-MX;rm").NormalizedLanguage() == "auto", "options_lang_invalid_fallback_auto");
    Check(new DictationOptions(LiveLanguage: "es").NormalizedLiveLanguage() == "es", "options_live_lang_assumed_when_auto");
    Check(new DictationOptions(LiveLanguage: "es").NormalizedLanguage() == "auto", "options_final_lang_still_auto");
    Check(new DictationOptions(Language: "en", LiveLanguage: "es").NormalizedLiveLanguage() == "en", "options_live_lang_chosen_wins");
    Check(new DictationOptions().NormalizedLiveLanguage() == "auto", "options_live_lang_unknown_auto");
    Check(new DictationOptions(LiveLanguage: "es").NormalizedFinalLanguage() == "auto-es", "options_final_lang_spanish_or_english");
    Check(new DictationOptions(Language: "es", LiveLanguage: "en").NormalizedFinalLanguage() == "es", "options_final_lang_chosen_wins");
    Check(new DictationOptions().NormalizedFinalLanguage() == "auto", "options_final_lang_unknown_auto");
    Check(DictationText.ForSearch(" Busca Spotify. ") == "Busca Spotify" && DictationText.ForSearch("¿Qué hora es?") == "¿Qué hora es?", "search_text_without_full_stop");
    Check(new DictationOptions(MaxUtteranceSeconds: 500).EffectiveMaxUtteranceSeconds == 120, "options_max_utterance_clamped_high");
    Check(new DictationOptions(MaxUtteranceSeconds: -5).EffectiveMaxUtteranceSeconds == 60, "options_max_utterance_nonpositive_defaults");
}

// ============================================================================
// 2. DictationRevisionGate (monotonic IDs, stale rejection, cancel)
// ============================================================================
{
    var gate = new DictationRevisionGate();
    Check(gate.CurrentState == DictationState.Idle && !gate.IsActive, "gate_initial_idle");
    Check(gate.Cancel() is null, "gate_cancel_when_idle_returns_null");

    var (s1, r1) = gate.BeginSession();
    Check(s1 == 1 && r1 == 1 && gate.CurrentState == DictationState.Starting && gate.IsActive, "gate_begin_session_1");

    Check(gate.TryAdvance(s1, DictationState.Listening, out long r2) && r2 == 2, "gate_advance_listening");
    Check(gate.TryAdvance(s1, DictationState.Transcribing, out long r3) && r3 == 3, "gate_advance_transcribing");

    // Stale revision from same session must be rejected.
    var staleRev = new DictationEvent(s1, r2, DictationState.Finalized, "stale", IsFinal: true);
    Check(!gate.TryAccept(staleRev), "gate_rejects_stale_revision");
    Check(gate.CurrentState == DictationState.Transcribing, "gate_state_unchanged_after_stale_rev");

    // Wrong session ID must be rejected.
    var wrongSession = new DictationEvent(s1 + 99, r3 + 1, DictationState.Finalized, "wrong", IsFinal: true);
    Check(!gate.TryAccept(wrongSession), "gate_rejects_wrong_session");

    // Cancel (e.g. Escape / hide window) while transcribing.
    var cancelled = gate.Cancel();
    Check(cancelled is not null && cancelled.SessionId == s1 && cancelled.Revision == 4 && cancelled.State == DictationState.Cancelled && cancelled.IsFinal, "gate_cancel_emits_terminal_event");
    Check(!gate.IsActive, "gate_inactive_after_cancel");

    // Late transcript arriving after Cancel must be rejected.
    var lateAfterCancel = new DictationEvent(s1, 5, DictationState.Finalized, "late text", IsFinal: true);
    Check(!gate.TryAccept(lateAfterCancel), "gate_rejects_late_event_after_cancel");
    Check(!gate.TryAdvance(s1, DictationState.Finalized, out _), "gate_rejects_advance_after_cancel");
    Check(gate.Cancel() is null, "gate_second_cancel_returns_null");

    // Reset keeps SessionId monotonic.
    gate.Reset();
    Check(gate.CurrentState == DictationState.Idle, "gate_reset_idle");
    var (s2, s2r1) = gate.BeginSession();
    Check(s2 == 2 && s2r1 == 1, "gate_monotonic_session_2");

    // Event from session 1 rejected during session 2.
    Check(!gate.TryAccept(new DictationEvent(s1, 99, DictationState.Finalized, "old", IsFinal: true)), "gate_rejects_old_session_during_new");

    // Finalize session 2 cleanly, then verify further events are rejected.
    var finalEvt = new DictationEvent(s2, 2, DictationState.Finalized, "hola mundo", IsFinal: true);
    Check(gate.TryAccept(finalEvt), "gate_accepts_valid_final");
    Check(gate.CurrentState == DictationState.Finalized && !gate.IsActive, "gate_state_finalized");
    Check(!gate.TryAccept(new DictationEvent(s2, 3, DictationState.Finalized, "duplicate", IsFinal: true)), "gate_rejects_event_after_finalized");
}

// ============================================================================
// 3. PcmAudioResampler (48 kHz stereo -> 16 kHz mono, 44.1 kHz int16 -> 16 kHz mono, RMS)
// ============================================================================
{
    // 48 kHz stereo -> 16 kHz mono (exact 3:1 downsample, 0.1s = 4800 stereo frames -> 1600 mono samples)
    int frames48k = 4800;
    float[] stereo48k = new float[frames48k * 2];
    for (int i = 0; i < frames48k; i++)
    {
        float left = 0.6f;
        float right = 0.2f;
        stereo48k[i * 2] = left;
        stereo48k[i * 2 + 1] = right;
    }

    float[] mono16k = PcmAudioResampler.ResampleFloat32To16kMono(stereo48k, 48000, 2);
    Check(mono16k.Length == 1600, "resampler_48k_stereo_length");
    Check(Math.Abs(mono16k[0] - 0.4f) < 1e-4f && Math.Abs(mono16k[800] - 0.4f) < 1e-4f, "resampler_48k_stereo_downmix_average");

    // Sine wave 440 Hz @ 48 kHz stereo -> 16 kHz mono preserves RMS (~0.5 / sqrt(2) = 0.3535)
    float[] sine48k = new float[48000 * 2];
    for (int i = 0; i < 48000; i++)
    {
        float v = 0.5f * MathF.Sin(2f * MathF.PI * 440f * i / 48000f);
        sine48k[i * 2] = v;
        sine48k[i * 2 + 1] = v;
    }

    float[] sine16k = PcmAudioResampler.ResampleFloat32To16kMono(sine48k, 48000, 2);
    Check(sine16k.Length == 16000, "resampler_48k_sine_length");
    float sineRms = PcmAudioResampler.ComputeRms(sine16k);
    Check(Math.Abs(sineRms - (0.5f / MathF.Sqrt(2f))) < 0.02f, "resampler_48k_sine_rms_preserved");

    // IEEE float32 bytes overload
    byte[] floatBytes = new byte[stereo48k.Length * sizeof(float)];
    Buffer.BlockCopy(stereo48k, 0, floatBytes, 0, floatBytes.Length);
    float[] fromBytes = PcmAudioResampler.ResampleFloat32BytesTo16kMono(floatBytes, 48000, 2);
    Check(fromBytes.Length == 1600 && Math.Abs(fromBytes[10] - 0.4f) < 1e-4f, "resampler_float32_bytes_overload");

    // 44.1 kHz int16 mono PCM bytes -> 16 kHz mono
    int frames44k = 4410; // 100 ms
    byte[] pcm44k = new byte[frames44k * sizeof(short)];
    for (int i = 0; i < frames44k; i++)
    {
        short sample = (short)(16384 * Math.Sin(2.0 * Math.PI * 500.0 * i / 44100.0));
        BinaryPrimitives.WriteInt16LittleEndian(pcm44k.AsSpan(i * 2, 2), sample);
    }

    float[] resampled44k = PcmAudioResampler.ResampleInt16To16kMono(pcm44k, 44100, 1);
    Check(resampled44k.Length == 1600, "resampler_44100_int16_length");
    float rms44k = PcmAudioResampler.ComputeRms(resampled44k);
    Check(Math.Abs(rms44k - (0.5f / MathF.Sqrt(2f))) < 0.03f, "resampler_44100_int16_rms");

    // 16 kHz mono fast-path + NaN/Infinity clamping
    float[] dirty = [float.NaN, float.PositiveInfinity, float.NegativeInfinity, 2.5f, -3.0f, 0.25f];
    float[] clean = PcmAudioResampler.ResampleFloat32To16kMono(dirty, 16000, 1);
    Check(clean.Length == 6 && clean[0] == 0f && clean[1] == 0f && clean[2] == 0f && clean[3] == 1f && clean[4] == -1f && clean[5] == 0.25f, "resampler_sanitizes_nan_inf_and_clamps");

    // RMS & speech activity gating: silence vs speech
    float[] silence = new float[1600];
    Check(PcmAudioResampler.ComputeRms(silence) == 0f, "rms_silence_zero");
    Check(!PcmAudioResampler.HasSpeechActivity(silence), "vad_silence_false");
    Check(PcmAudioResampler.HasSpeechActivity(sine16k), "vad_speech_true");
    Check(PcmAudioResampler.ComputeRms([]) == 0f, "rms_empty_zero");

    // NativeRmsAccelerator & NativeRmsSpanAccelerator hooks + safe managed fallback
    var prevArrayAccel = PcmAudioResampler.NativeRmsAccelerator;
    var prevSpanAccel = PcmAudioResampler.NativeRmsSpanAccelerator;
    try
    {
        int arrayCalls = 0;
        PcmAudioResampler.NativeRmsSpanAccelerator = null;
        PcmAudioResampler.NativeRmsAccelerator = samples =>
        {
            arrayCalls++;
            return 0.42f;
        };
        Check(Math.Abs(PcmAudioResampler.ComputeRms(sine16k) - 0.42f) < 1e-6f && arrayCalls == 1, "rms_array_accelerator_invoked");

        // Clamps accelerated values > 1.0f
        PcmAudioResampler.NativeRmsAccelerator = _ => 2.5f;
        Check(PcmAudioResampler.ComputeRms(sine16k) == 1f, "rms_array_accelerator_clamps_to_one");

        // Null or NaN return falls back cleanly to managed scalar RMS
        PcmAudioResampler.NativeRmsAccelerator = _ => null;
        float fallbackNull = PcmAudioResampler.ComputeRms(sine16k);
        Check(Math.Abs(fallbackNull - sineRms) < 1e-5f, "rms_array_accelerator_null_falls_back");

        PcmAudioResampler.NativeRmsAccelerator = _ => float.NaN;
        float fallbackNan = PcmAudioResampler.ComputeRms(sine16k);
        Check(Math.Abs(fallbackNan - sineRms) < 1e-5f, "rms_array_accelerator_nan_falls_back");

        // Zero-allocation span accelerator hook
        int spanCalls = 0;
        PcmAudioResampler.NativeRmsAccelerator = null;
        PcmAudioResampler.NativeRmsSpanAccelerator = (ReadOnlySpan<float> _, out float rms) =>
        {
            spanCalls++;
            rms = 0.33f;
            return true;
        };
        Check(Math.Abs(PcmAudioResampler.ComputeRms(sine16k) - 0.33f) < 1e-6f && spanCalls == 1, "rms_span_accelerator_invoked");

        PcmAudioResampler.NativeRmsSpanAccelerator = (ReadOnlySpan<float> _, out float rms) =>
        {
            rms = 0f;
            return false;
        };
        Check(Math.Abs(PcmAudioResampler.ComputeRms(sine16k) - sineRms) < 1e-5f, "rms_span_accelerator_false_falls_back");
    }
    finally
    {
        PcmAudioResampler.NativeRmsAccelerator = prevArrayAccel;
        PcmAudioResampler.NativeRmsSpanAccelerator = prevSpanAccel;
    }
}

// ============================================================================
// 4. BoundedPcmRingBuffer (overflow drop-oldest, wrap-around, ClearAndZero, DrainAndZero)
// ============================================================================
{
    var ring = new BoundedPcmRingBuffer(capacitySamples: 5);
    Check(ring.Capacity == 5 && ring.Count == 0 && ring.DroppedSamples == 0, "ring_initial_state");

    ring.Write([1f, 2f, 3f]);
    Check(ring.Count == 3 && ring.DroppedSamples == 0, "ring_write_under_capacity");
    Check(ring.Snapshot().SequenceEqual([1f, 2f, 3f]), "ring_snapshot_order");

    // Write 4 more -> total 7 into cap 5 -> drops oldest 2 (1f, 2f), retains [3, 4, 5, 6, 7]
    ring.Write([4f, 5f, 6f, 7f]);
    Check(ring.Count == 5 && ring.DroppedSamples == 2, "ring_overflow_drops_oldest");
    Check(ring.Snapshot().SequenceEqual([3f, 4f, 5f, 6f, 7f]), "ring_overflow_chronological_order");

    // Write larger than capacity -> keeps last 5, drops previous 5 + excess 3 = +8 dropped (total 10)
    ring.Write([10f, 11f, 12f, 13f, 14f, 15f, 16f, 17f]);
    Check(ring.Count == 5 && ring.DroppedSamples == 10, "ring_oversized_write_drops_correctly");
    Check(ring.Snapshot().SequenceEqual([13f, 14f, 15f, 16f, 17f]), "ring_oversized_write_retains_tail");

    // DrainAndZero returns current contents and empties buffer
    float[] drained = ring.DrainAndZero();
    Check(drained.SequenceEqual([13f, 14f, 15f, 16f, 17f]), "ring_drain_returns_data");
    Check(ring.Count == 0 && ring.Snapshot().Length == 0, "ring_drain_zeroes_and_empties");

    // ClearAndZero wipes data
    ring.Write([0.5f, -0.5f]);
    Check(ring.Count == 2, "ring_write_after_drain");
    ring.ClearAndZero();
    Check(ring.Count == 0 && ring.Snapshot().Length == 0, "ring_clear_and_zero_empties");

    // Concurrent write + snapshot safety
    var concurrentRing = new BoundedPcmRingBuffer(capacitySamples: 256);
    var writer = Task.Run(() =>
    {
        float[] chunk = new float[32];
        for (int i = 0; i < 200; i++)
        {
            Array.Fill(chunk, i);
            concurrentRing.Write(chunk);
        }
    });
    var reader = Task.Run(() =>
    {
        for (int i = 0; i < 200; i++)
        {
            float[] snap = concurrentRing.Snapshot();
            if (snap.Length > 256)
            {
                throw new InvalidOperationException("Ring exceeded capacity.");
            }
        }
    });
    await Task.WhenAll(writer, reader);
    Check(concurrentRing.Count == 256 && concurrentRing.DroppedSamples == (200 * 32) - 256, "ring_concurrent_access_consistent");
}

// ============================================================================
// 5. DictationFraming (round-trip all message types + oversized/malformed rejection)
// ============================================================================
{
    using var pipe = new MemoryStream();

    // Init round-trip
    var init = new DictationWorkerInit(
        WhisperDllPath: @"C:\Scout\runtime\speech\Release\whisper.dll",
        WhisperDllSha256: new string('a', 64),
        ModelPath: @"C:\Scout\runtime\speech-models\ggml-base.bin",
        ModelSha256: new string('b', 64),
        VadModelPath: @"C:\Scout\runtime\speech-models\ggml-silero-v6.2.0.bin",
        VadModelSha256: new string('c', 64),
        Dependencies: new Dictionary<string, string> { ["ggml.dll"] = new string('d', 64) },
        UseGpu: true,
        GpuDevice: 0,
        Threads: 4,
        IdleTimeoutSeconds: 90);

    await DictationFraming.WriteFrameAsync(pipe, DictationMessageKind.Init, DictationFraming.EncodeInit(init), DictationFraming.MaxControlFrameBytes, CancellationToken.None);

    // Transcribe round-trip
    float[] audio = [-1f, -0.25f, 0f, 0.25f, 0.75f, 1f];
    await DictationFraming.WriteFrameAsync(pipe, DictationMessageKind.Transcribe, DictationFraming.EncodeTranscribe("es", audio), DictationFraming.MaxTranscribeFrameBytes, CancellationToken.None);

    // Ready, Transcript (with accents), Error, Shutdown round-trip
    await DictationFraming.WriteFrameAsync(pipe, DictationMessageKind.Ready, ReadOnlyMemory<byte>.Empty, DictationFraming.MaxResponseFrameBytes, CancellationToken.None);
    await DictationFraming.WriteFrameAsync(pipe, DictationMessageKind.Transcript, DictationFraming.EncodeTranscript("Buscar presentación de física"), DictationFraming.MaxResponseFrameBytes, CancellationToken.None);
    await DictationFraming.WriteFrameAsync(pipe, DictationMessageKind.Error, DictationFraming.EncodeError("mic_disconnected"), DictationFraming.MaxResponseFrameBytes, CancellationToken.None);
    await DictationFraming.WriteFrameAsync(pipe, DictationMessageKind.Shutdown, ReadOnlyMemory<byte>.Empty, DictationFraming.MaxControlFrameBytes, CancellationToken.None);

    pipe.Position = 0;

    var f1 = await DictationFraming.ReadFrameAsync(pipe, DictationFraming.MaxControlFrameBytes, CancellationToken.None);
    Check(f1 is not null && f1.Value.Kind == DictationMessageKind.Init, "framing_read_init_kind");
    var decodedInit = DictationFraming.DecodeInit(f1!.Value.Body);
    Check(decodedInit.WhisperDllPath == init.WhisperDllPath && decodedInit.UseGpu && decodedInit.Threads == 4 && decodedInit.Dependencies["ggml.dll"] == new string('d', 64), "framing_init_roundtrip");

    var f2 = await DictationFraming.ReadFrameAsync(pipe, DictationFraming.MaxTranscribeFrameBytes, CancellationToken.None);
    Check(f2 is not null && f2.Value.Kind == DictationMessageKind.Transcribe, "framing_read_transcribe_kind");
    var (decodedLang, decodedSamples) = DictationFraming.DecodeTranscribe(f2!.Value.Body);
    Check(decodedLang == "es" && decodedSamples.SequenceEqual(audio), "framing_transcribe_roundtrip");

    var f3 = await DictationFraming.ReadFrameAsync(pipe, DictationFraming.MaxResponseFrameBytes, CancellationToken.None);
    Check(f3 is not null && f3.Value.Kind == DictationMessageKind.Ready && f3.Value.Body.Length == 0, "framing_ready_roundtrip");

    var f4 = await DictationFraming.ReadFrameAsync(pipe, DictationFraming.MaxResponseFrameBytes, CancellationToken.None);
    Check(f4 is not null && f4.Value.Kind == DictationMessageKind.Transcript && DictationFraming.DecodeTranscript(f4.Value.Body) == "Buscar presentación de física", "framing_transcript_utf8_roundtrip");

    var f5 = await DictationFraming.ReadFrameAsync(pipe, DictationFraming.MaxResponseFrameBytes, CancellationToken.None);
    Check(f5 is not null && f5.Value.Kind == DictationMessageKind.Error && DictationFraming.DecodeError(f5.Value.Body) == "mic_disconnected", "framing_error_roundtrip");

    var f6 = await DictationFraming.ReadFrameAsync(pipe, DictationFraming.MaxControlFrameBytes, CancellationToken.None);
    Check(f6 is not null && f6.Value.Kind == DictationMessageKind.Shutdown && f6.Value.Body.Length == 0, "framing_shutdown_roundtrip");

    // Clean EOF returns null
    var eof = await DictationFraming.ReadFrameAsync(pipe, DictationFraming.MaxControlFrameBytes, CancellationToken.None);
    Check(eof is null, "framing_eof_returns_null");

    // A real pipe with nobody writing: the wait ends when it is cancelled, not when data arrives.
    using (var silent = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.In))
    {
        using var impatient = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        bool gaveUp = false;
        try { await DictationFraming.ReadFrameAsync(silent, 64, impatient.Token).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (OperationCanceledException) { gaveUp = true; }
        catch (TimeoutException) { }
        Check(gaveUp, "framing_read_on_silent_pipe_is_cancellable");
    }

    // Oversized frame rejected on write
    using var oversizedOut = new MemoryStream();
    await CheckThrowsAsync<InvalidDataException>(
        () => DictationFraming.WriteFrameAsync(oversizedOut, DictationMessageKind.Ready, new byte[128], maxBytes: 64, CancellationToken.None),
        "framing_write_rejects_oversized");

    // Oversized frame rejected on read
    byte[] fakeHugeHeader = new byte[4];
    BinaryPrimitives.WriteInt32LittleEndian(fakeHugeHeader, DictationFraming.MaxControlFrameBytes + 1);
    using var oversizedIn = new MemoryStream(fakeHugeHeader);
    await CheckThrowsAsync<InvalidDataException>(
        () => DictationFraming.ReadFrameAsync(oversizedIn, DictationFraming.MaxControlFrameBytes, CancellationToken.None),
        "framing_read_rejects_oversized");

    // Zero length rejected on read
    byte[] zeroHeader = new byte[4];
    using var zeroIn = new MemoryStream(zeroHeader);
    await CheckThrowsAsync<InvalidDataException>(
        () => DictationFraming.ReadFrameAsync(zeroIn, DictationFraming.MaxControlFrameBytes, CancellationToken.None),
        "framing_read_rejects_zero_length");

    // Unknown message kind rejected on read
    byte[] badKind = [1, 0, 0, 0, 250];
    using var badKindIn = new MemoryStream(badKind);
    await CheckThrowsAsync<InvalidDataException>(
        () => DictationFraming.ReadFrameAsync(badKindIn, DictationFraming.MaxControlFrameBytes, CancellationToken.None),
        "framing_read_rejects_unknown_kind");

    // Oversized transcribe PCM array rejected on encode
    CheckThrows<InvalidDataException>(
        () => DictationFraming.EncodeTranscribe("en", new float[(DictationFraming.MaxTranscribeFrameBytes / sizeof(float)) + 10]),
        "framing_encode_transcribe_rejects_oversized");
}

// ============================================================================
// 6. Speech ModelStore fallback selection (used by DictationController)
// ============================================================================
{
    string tempModels = Path.Combine(Path.GetTempPath(), "scout-dictation-models-" + Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(tempModels);
        var store = new ModelStore(tempModels);
        var syntheticModel = new CatalogModel(
            "whisper-test-small",
            ModelCatalog.Speech,
            "Whisper test",
            "ggml-test-small.bin",
            null,
            new string('a', 64),
            Bytes: 4,
            ModelHardware.Cpu,
            Quality: 2,
            Bundled: false,
            License: "MIT");

        string modelPath = store.PathOf(syntheticModel);
        File.WriteAllBytes(modelPath, [1, 2, 3, 4]);
        Check(!store.Installed(syntheticModel), "speech_model_store_rejects_unverified_without_receipt");

        var info = new FileInfo(modelPath);
        File.WriteAllText(modelPath + ".sha256", $"{syntheticModel.Sha256} {info.Length} {info.LastWriteTimeUtc.Ticks}");
        Check(store.Installed(syntheticModel), "speech_model_store_accepts_verified_receipt");

        CatalogModel cpuCatalogModel = ModelCatalog.All.First(m => m.Kind == ModelCatalog.Speech && !m.Bundled && m.Hardware == ModelHardware.Cpu);
        CatalogModel? chosen = ModelCatalog.Choose(ModelCatalog.Speech, ModelCatalog.Automatic, gpu: false, m => m.Id == cpuCatalogModel.Id);
        Check(chosen is not null && chosen.Id == cpuCatalogModel.Id,
            "speech_model_catalog_choose_selects_installed_fallback_when_bundled_absent");
    }
    finally
    {
        try { Directory.Delete(tempModels, recursive: true); } catch { }
    }
}

// ============================================================================
// 7. Word-by-Word Streaming Partial Transcription Progression & Cancellation
// ============================================================================
{
    var streamGate = new DictationRevisionGate();
    var emitted = new List<DictationEvent>();

    var (sid, rStart) = streamGate.BeginSession();
    emitted.Add(new DictationEvent(sid, rStart, DictationState.Starting, string.Empty, IsFinal: false));

    Check(streamGate.TryAdvance(sid, DictationState.Listening, out long rListen), "stream_enter_listening");
    emitted.Add(new DictationEvent(sid, rListen, DictationState.Listening, string.Empty, IsFinal: false));

    // Simulate progressive word-by-word partial transcripts emitted while Listening
    // from a warm worker pipe + live ring buffer snapshots.
    var liveTap = new BoundedPcmRingBuffer(capacitySamples: 16000 * 10);
    string[] partialWords = ["open", "open my", "open my project", "open my project notes"];

    using var warmWorkerPipe = new MemoryStream();
    for (int step = 0; step < partialWords.Length; step++)
    {
        // Append 600 ms of voiced 16 kHz audio chunk into the live tap without blocking capture.
        float[] chunk = new float[9600];
        for (int i = 0; i < chunk.Length; i++)
        {
            chunk[i] = 0.25f * MathF.Sin(2f * MathF.PI * (420f + (step * 40f)) * i / 16000f);
        }

        liveTap.Write(chunk);
        float[] snapshot = liveTap.Snapshot();
        Check(snapshot.Length == (step + 1) * 9600 && PcmAudioResampler.HasSpeechActivity(snapshot),
            $"stream_tap_snapshot_grows_step_{step}");

        // Round-trip partial Transcribe + Transcript frames over the same warm IPC pipe.
        warmWorkerPipe.SetLength(0);
        await DictationFraming.WriteFrameAsync(
            warmWorkerPipe,
            DictationMessageKind.Transcribe,
            DictationFraming.EncodeTranscribe("en", snapshot),
            DictationFraming.MaxTranscribeFrameBytes,
            CancellationToken.None);
        await DictationFraming.WriteFrameAsync(
            warmWorkerPipe,
            DictationMessageKind.Transcript,
            DictationFraming.EncodeTranscript(partialWords[step]),
            DictationFraming.MaxResponseFrameBytes,
            CancellationToken.None);
        warmWorkerPipe.Position = 0;

        var reqFrame = await DictationFraming.ReadFrameAsync(warmWorkerPipe, DictationFraming.MaxTranscribeFrameBytes, CancellationToken.None);
        var resFrame = await DictationFraming.ReadFrameAsync(warmWorkerPipe, DictationFraming.MaxResponseFrameBytes, CancellationToken.None);
        Check(reqFrame is { Kind: DictationMessageKind.Transcribe } && resFrame is { Kind: DictationMessageKind.Transcript },
            $"stream_warm_pipe_roundtrip_step_{step}");

        string partialText = DictationFraming.DecodeTranscript(resFrame!.Value.Body);
        Check(streamGate.TryAdvance(sid, DictationState.Listening, out long rPartial), $"stream_advance_partial_step_{step}");
        emitted.Add(new DictationEvent(sid, rPartial, DictationState.Listening, partialText, IsFinal: false));
    }

    // Finalization pass: Stop -> Transcribing -> Finalized
    float[] finalPcm = liveTap.DrainAndZero();
    Check(finalPcm.Length == 9600 * partialWords.Length && liveTap.Count == 0, "stream_final_drain_zeroes_tap");

    Check(streamGate.TryAdvance(sid, DictationState.Transcribing, out long rTrans), "stream_enter_transcribing");
    emitted.Add(new DictationEvent(sid, rTrans, DictationState.Transcribing, string.Empty, IsFinal: false));

    Check(streamGate.TryAdvance(sid, DictationState.Finalized, out long rFinal), "stream_enter_finalized");
    emitted.Add(new DictationEvent(sid, rFinal, DictationState.Finalized, "open my project notes.", IsFinal: true));

    // Verify strict monotonic revisions and progressive word-by-word partial sequence before FinalText
    var partials = emitted.Where(e => e.State == DictationState.Listening && !string.IsNullOrEmpty(e.Text)).ToList();
    Check(partials.Count == 4, $"stream_emitted_4_progressive_partials (actual={partials.Count})");
    Check(partials.All(p => !p.IsFinal), "stream_partials_are_non_final");
    Check(partials.Select(p => p.Text).SequenceEqual(partialWords), "stream_partials_progress_word_by_word");
    for (int i = 1; i < emitted.Count; i++)
    {
        Check(emitted[i].Revision > emitted[i - 1].Revision, $"stream_monotonic_revision_{i}");
    }

    Check(emitted[^1].State == DictationState.Finalized && emitted[^1].IsFinal && emitted[^1].Text == "open my project notes.",
        "stream_final_event_follows_partials");

    // Late/stale partial arriving after Finalized or Cancel must be strictly rejected
    Check(!streamGate.TryAdvance(sid, DictationState.Listening, out _), "stream_rejects_late_partial_after_finalized");

    var (sid2, _) = streamGate.BeginSession();
    Check(streamGate.TryAdvance(sid2, DictationState.Listening, out _), "stream_session2_listening");
    Check(streamGate.TryAdvance(sid2, DictationState.Listening, out _), "stream_session2_partial_1");
    DictationEvent? cancelled = streamGate.Cancel();
    Check(cancelled is { State: DictationState.Cancelled, IsFinal: true }, "stream_session2_cancel_clean");
    Check(!streamGate.TryAdvance(sid2, DictationState.Listening, out _), "stream_rejects_partial_after_cancel");
}

// ============================================================================
// 8. Dynamic Index Hotword Prompt (Zero Hardcoding)
// ============================================================================
{
    Check(DictationHotwordPrompt.Build(null, null) is null, "hotword_prompt_null_on_empty");
    Check(DictationHotwordPrompt.Build(["", "   ", "12345", "a", @"C:\Windows\System32"], null) is null,
        "hotword_prompt_filters_noise_and_paths");

    string? prompt = DictationHotwordPrompt.Build(
        ["TeXSync", "texsync", "ESP32 Studio", "Arduino IDE", "9999"],
        ["Residencia", "Arduino IDE", "firmware_pid"],
        maxChars: 80);
    Check(prompt is not null, "hotword_prompt_built_from_dynamic_terms");
    Check(prompt!.Contains("TeXSync", StringComparison.Ordinal)
        && prompt.Contains("ESP32 Studio", StringComparison.Ordinal)
        && prompt.Contains("Residencia", StringComparison.Ordinal),
        "hotword_prompt_preserves_casing_and_folders");
    Check(prompt.Split(", ").Length == prompt.Split(", ").Distinct(StringComparer.OrdinalIgnoreCase).Count(),
        "hotword_prompt_deduplicates_case_insensitively");
    Check(prompt.Length <= 80, $"hotword_prompt_respects_max_chars (len={prompt.Length})");

    var opts = new DictationOptions(Language: "es", InitialPrompt: prompt);
    Check(opts.InitialPrompt == prompt, "dictation_options_carries_initial_prompt");
}

// ============================================================================
// 9. Live dictation: names of applications and level of the voice
// ============================================================================
{
    string[] apps = ["Spotify", "Bloc de notas", "Word", "WhatsApp", "Visual Studio Code", "Fotos", "Antigravity", "PowerPoint"];
    string Fix(string text) => DictationText.FixAppNames(text, apps);
    Check(Fix("Abre Spotific") == "Abre Spotify", "names_after_open");
    Check(Fix("Abre el blog de notas") == "Abre el Bloc de notas", "names_with_article_and_several_words");
    Check(Fix("Reproduce hasta la raíz en Spotific") == "Reproduce hasta la raíz en Spotify", "names_after_last_in");
    Check(Fix("Busca fotos de cocodrilo") == "Busca fotos de cocodrilo", "names_never_change_a_search");
    Check(Fix("Busca el blog de notas") == "Busca el blog de notas", "names_only_where_an_app_is_named");
    Check(Fix("Abre la carpeta de descargas") == "Abre la carpeta de descargas", "names_unknown_left_alone");
    Check(Fix("Abre spotify") == "Abre spotify", "names_already_right_left_alone");
    foreach (string heard in new[] { "Abre anti gravity", "Abre anti-gravity", "Abre antigarity", "Abre antigraviti", "Abre antigravite", "Abre antiguavidy" })
        Check(Fix(heard) == "Abre Antigravity", $"names_by_ear ({heard} -> {Fix(heard)})");
    Check(Fix("Abre guasap") == "Abre WhatsApp" && Fix("Abre watsap") == "Abre WhatsApp" && Fix("Abre Espotifai") == "Abre Spotify" && Fix("Abre Power Points") == "Abre PowerPoint", "names_as_they_sound_in_spanish");
    Check(Fix("Quiero que abras Spotific") == "Quiero que abras Spotify" && Fix("Oye Scout, abre Spotific") == "Oye Scout, abre Spotify" && Fix("¿Puedes abrir el blog de notas") == "¿Puedes abrir el Bloc de notas", "names_after_a_longer_order");
    Check(Fix("Abre antigraviti por favor") == "Abre Antigravity por favor", "names_before_please");
    string[] known = [.. apps, "Google Chrome", "Claude", "ChatGPT", "Microsoft Edge", "Gmail", "Notion", "Excel", "Discord", "YouTube Music", "Configuración"];
    foreach (var (said, name) in new[]
    {
        ("Abre crom", "Google Chrome"), ("Abre cloud", "Claude"), ("Abre clo", "Claude"), ("Abre Chat GTT", "ChatGPT"), ("Abre chat que PT", "ChatGPT"), ("Abre Guasa", "WhatsApp"), ("Abre nauson", "Notion"), ("Abre yimeil", "Gmail"),
        ("A ver WhatsApp", "WhatsApp"), ("Ahora Spotific", "Spotify"), ("Pobre Wor", "Word"), ("Aure antiguabity", "Antigravity"), ("Abrecrom", "Google Chrome"), ("Quiero que gabras Excel", "Excel"), ("Abe Google Com", "Google Chrome"), ("Abre yutub music", "YouTube Music")
    })
        Check(DictationText.FixAppNames(said, known) == "Abre " + name, $"names_said_in_english ({said} -> {DictationText.FixAppNames(said, known)})");
    foreach (string said in new[] { "Abre Chrome", "Abre edge", "A ver si llueve", "Ahora vuelvo", "A ver", "Ahora la tarea de cálculo", "Abre el documento", "Abre notas de clase", "Busca Chrome", "Pobre gente", "Quiero que hables con Juan", "Abrebotellas", "Abreviaturas", "Abre la nube" })
        Check(DictationText.FixAppNames(said, known) == said, $"names_not_named ({said} -> {DictationText.FixAppNames(said, known)})");
    Check(Fix("Quiero que abra santigravity") == "Quiero que abra Antigravity" && Fix("Quiero que abra santi gravite") == "Quiero que abra Antigravity" && Fix("Quiero que abra Spotify") == "Quiero que abra Spotify", "names_joined_to_the_verb");
    Check(Fix("Abre la gravedad") == "Abre la gravedad" && Fix("Abre palabra") == "Abre palabra", "names_far_away_left_alone");
    foreach (var (said, meant) in new[]
    {
        ("Recuerdan en media hora sacar la ropa", "Recuérdame en media hora sacar la ropa"), ("y acuérdame en un minuto poner pausa", "Recuérdame en un minuto poner pausa"),
        ("Recuerda mí poner pausa dentro de un minuto", "Recuérdame poner pausa dentro de un minuto"), ("Recuérdame media hora sacar la ropa", "Recuérdame en media hora sacar la ropa"),
        ("Recuerdamente en un minuto poner pausa", "Recuérdame en un minuto poner pausa"), ("Con un recordatorio en veinte minutos para salir", "Pon un recordatorio en veinte minutos para salir"),
        ("Recuérdame dentro de un minuto poner pausa", "Recuérdame dentro de un minuto poner pausa"),
        ("Acuérdame el quince de enero pagar la renta", "Recuérdame el quince de enero pagar la renta"), ("Recuerdan el lunes sacar la basura", "Recuérdame el lunes sacar la basura"),
        ("Con un temporizador de diez minutos.", "Pon un temporizador de diez minutos."), ("Home un temporizador de media hora", "Pon un temporizador de media hora"), ("Por el temporizador de 5 minutos", "Pon el temporizador de 5 minutos"),
        ("Pone una alarma a las seis cuarenta de la mañana", "Pon una alarma a las seis cuarenta de la mañana"), ("Por una alarma mañana a las siete", "Pon una alarma mañana a las siete"),
        ("Ahora en la carpeta de descargas.", "Abre la carpeta de descargas."), ("Ahora la carpeta de descargas", "Abre la carpeta de descargas"), ("Abren mi carpeta de fotos", "Abre mi carpeta de fotos")
    })
        Check(DictationText.FixOrders(said, apps) == meant, $"reminder_misheard ({said} -> {DictationText.FixOrders(said, apps)})");
    foreach (string said in new[] { "Recuerdan a mi abuela", "Con un recordatorio basta", "Recuerda de quién es", "Busca acuerdo en un minuto", "Recuerda no poner pausa en un minuto",
        "Con un temporizador", "Con un temporizador de cocina", "Por una alarma falsa", "Con una alarma", "Ahora la carpeta", "Ahora no", "Recuerdan los días de enero", "Busca con un temporizador de diez minutos", "Pon un temporizador de diez minutos", "Abre la carpeta de descargas" })
        Check(DictationText.FixOrders(said, apps) == said, $"reminder_not_asked ({said} -> {DictationText.FixOrders(said, apps)})");
    Check(Fix("Abre") == "Abre" && Fix("") == "" && DictationText.FixAppNames("Abre Spotific", []) == "Abre Spotific", "names_nothing_to_fix");

    var random = new Random(3);
    var quiet = Enumerable.Range(0, 16000 * 2 + 700).Select(i => MathF.Sin(i * .05f) * .03f * (random.NextSingle() * .2f + .8f)).ToArray();
    float[] Level(params int[] pieces)
    {
        var leveler = new VoiceLeveler();
        var all = new List<float>();
        int at = 0;
        foreach (int piece in pieces) { all.AddRange(leveler.Append(quiet.AsSpan(at, piece))); at += piece; }
        all.AddRange(leveler.Append(quiet.AsSpan(at)));
        all.AddRange(leveler.Flush());
        return [.. all];
    }
    float[] whole = Level();
    Check(whole.Length == quiet.Length, "leveler_keeps_every_sample");
    Check(whole.Max(Math.Abs) is > .4f and < .6f, $"leveler_raises_a_quiet_voice (peak={whole.Max(Math.Abs):0.00})");
    Check(whole.AsSpan().SequenceEqual(Level(1, 4799, 1600, 333)), "leveler_same_result_in_any_pieces");
    var loud = new VoiceLeveler();
    loud.Append(quiet.AsSpan(0, 16000));
    Check(loud.Append(Enumerable.Range(0, 1600).Select(i => MathF.Sin(i * .05f) * .9f).ToArray()).Max(Math.Abs) <= .6f, "leveler_sudden_loud_word_not_cut");
    // The key that opened the microphone, across two blocks: neither cut nor remembered.
    foreach (int at in new[] { 400, 1500, 4000 })
    {
        var struck = (float[])quiet.Clone();
        for (int i = 0; i < 320; i++) struck[at + i] = MathF.Sin(i * .9f) * .9f;
        float[] after = new VoiceLeveler().Append(struck);
        Check(after.Max(Math.Abs) <= .6f && after.AsSpan(16000).ToArray().Max(Math.Abs) > .4f, $"leveler_forgets_a_blow (at={at} after={after.AsSpan(16000).ToArray().Max(Math.Abs):0.00})");
    }
    Check(new VoiceLeveler().Append(new float[1600]).All(sample => sample == 0f), "leveler_silence_stays_silence");
}

// ============================================================================
// 10. Live dictation: when it is used
// ============================================================================
{
    foreach (var (model, files, revision) in new[] { (ModelCatalog.SpanishDictation, 2, "0b8ad96c026b90e3d47e20fa2b3d7b0c87a68239"), (ModelCatalog.EarlierDictation, 4, "20cf7a4921613397841d31168796cade5b866585") })
    {
        CatalogModel[] all = [model, .. model.Parts];
        Check(model.TotalBytes == all.Sum(file => file.Bytes) && all.Length == files, $"live_model_counts_all_its_files ({model.Name})");
        Check(all.All(file => file.Sha256.Length == 64 && file.Url!.Contains($"/resolve/{revision}/", StringComparison.Ordinal))
            && all.Select(file => file.File).Distinct().Count() == files, $"live_model_files_pinned_and_distinct ({model.Name})");
    }

    var live = new LiveSpeechModel(new("a", "1"), new("b", "2"), new("c", "3"), new("d", "4"));
    var init = new DictationWorkerInit("", "", "", "", null, null, [], false, -1, 1, 300, Live: live);
    Check(DictationFraming.DecodeInit(DictationFraming.EncodeInit(init)).Live == live, "live_model_travels_to_the_voice_process");
    var tiny = new TinySpeechModel(new("a", "1"), new("b", "2"));
    Check(DictationFraming.DecodeInit(DictationFraming.EncodeInit(init with { Live = null, Tiny = tiny })) is { Live: null } arrived && arrived.Tiny == tiny, "tiny_model_travels_to_the_voice_process");
    Check(init.WritesLive && (init with { Live = null, Tiny = tiny }).WritesLive && !(init with { Live = null }).WritesLive, "both_engines_write_live_and_whisper_does_not");

    var steady = new SteadyWords();
    long at = 0;
    string Shown(string heard, int more = SteadyWords.Between) => string.Join(' ', steady.Show(heard.Split(' ', StringSplitOptions.RemoveEmptyEntries), at += more));
    Check(Shown("abre pos") == "abre", "steady_the_first_word_shows_at_once");
    Check(Shown("Abre Spotify") == "Abre", "steady_a_word_waits_until_it_is_heard_twice");
    Check(Shown("Abre Spotify", 1600) == "Abre", "steady_the_same_answer_again_is_not_another_hearing");
    Check(Shown("Abre Spotify", 3520) == "Abre Spotify", "steady_heard_twice_it_shows");
    Check(Shown("Sobre Spotify y") == "Abre Spotify", "steady_what_shows_does_not_change_for_one_hearing");
    Check(Shown("Abre Spotify y pon") == "Abre Spotify", "steady_and_it_goes_on_from_there");
    Check(Shown("Abre Spotify y pon música") == "Abre Spotify y pon", "steady_several_words_at_once");
    Check(Shown("Abre YouTube y pon música") == "Abre Spotify y pon" && Shown("Abre YouTube y ponme música") == "Abre YouTube y ponme", "steady_a_correction_shows_when_heard_twice_and_takes_no_words_away");
    Check(Shown("") == "Abre YouTube y ponme", "steady_nothing_heard_takes_nothing_away");
}

// ============================================================================
// 11. The phrase is heard again by a larger engine
// ============================================================================
{
    string[] apps = ["Spotify", "WhatsApp"];
    string Heard(string live, string careful) => SecondHearing.Choose(live, careful, text => VoiceOrders.Understood(text, apps));
    Check(VoiceOrders.Understood("Abre Spotify.", apps) && VoiceOrders.Understood("sube el volumen al 70", apps), "again_orders_are_understood");
    Check(!VoiceOrders.Understood("abre Photoshop", apps) && !VoiceOrders.Understood("contrato de la renta", apps), "again_what_is_not_there_or_not_an_order_is_not");
    Check(Heard("abre es potifai", "Abre Spotify.") == "Abre Spotify.", "again_the_order_it_heard_wins");
    Check(Heard("abre Spotify", "Ahora es por ti.") == "abre Spotify", "again_an_order_is_not_lost_to_a_made_up_phrase");
    Check(Heard("busca a natalia la fourcade", "Busca a Natalia Lafourcade.") == "Busca a Natalia Lafourcade.", "again_names_are_corrected");
    // The worse the live one hears, the less both look alike.
    Check(Heard("su volumen atento", "Sube el volumen al sesenta.") == "Sube el volumen al sesenta." && Heard("mañate a disocia la tierra", "Mañana te aviso si cierra.") == "Mañana te aviso si cierra.", "again_the_careful_one_counts_though_they_look_different");
    Check(Heard("cuánto es doscientos cuarenta por doce", "¿Cuánto es 240 por 12?") == "¿Cuánto es 240 por 12?", "again_figures_are_not_another_phrase");
    Check(Heard("", "Abre Spotify.") == "Abre Spotify.", "again_what_only_the_careful_one_heard_counts");
    Check(Heard("", "...") == "" && Heard("fotos de la playa", " ") == "fotos de la playa" && Heard("fotos", null!) == "fotos", "again_without_one_of_them_the_live_one_counts");
    var model = ModelCatalog.CarefulHearing;
    var files = new[] { model }.Concat(model.Parts).ToArray();
    Check(files.All(file => file.Sha256.Length == 64 && file.Url!.StartsWith("https://", StringComparison.Ordinal) && !file.Url.Contains("/main/", StringComparison.Ordinal)) && files.Select(file => file.File).Distinct().Count() == 3 && files.All(file => file.Bytes <= model.Bytes), "again_model_files_pinned_and_the_largest_shows_progress");
}

// ============================================================================
// 12. «Hey Scout» over a song: what the computer plays is taken away from the microphone
// ============================================================================
{
    const int rate = 16000, seconds = 14;
    var chance = new Random(7);
    float Noise() => (float)(chance.NextDouble() + chance.NextDouble() - 1);
    float[] song = new float[rate * seconds], room = new float[1600];
    float low = 0;
    for (int i = 0; i < song.Length; i++) song[i] = (low = (.9f * low) + (.1f * Noise())) * (.6f + (.4f * MathF.Sin(i * .0008f)));
    room[500] = .8f;
    for (int i = 501; i < room.Length; i++) room[i] = Noise() * .15f * MathF.Exp(-(i - 500) / 250f);
    // It stops for two seconds, when Windows gives nothing, and begins again.
    Array.Clear(song, rate * 6, rate * 2);
    float[] voice = new float[song.Length], heard = new float[song.Length], jumped = new float[song.Length];
    for (int at = rate * 11, i = 0; i < rate; i++) voice[at + i] = MathF.Sin(i * .09f) * .05f * MathF.Sin(i * MathF.PI / rate);
    for (int i = 0; i < heard.Length; i++)
    {
        float Echo(int later)
        {
            float echo = 0;
            for (int d = 500; d < room.Length && d + later <= i; d++) echo += song[i - d - later] * room[d];
            return echo;
        }

        // After the pause the same sound comes nine samples later, as Windows does.
        float noise = Noise() * .0005f;
        heard[i] = Echo(i >= rate * 7 ? 9 : 0) + voice[i] + noise;
        // A computer that chokes: ten milliseconds are lost in the middle of the song, and later they come back.
        jumped[i] = i < rate * 4 ? heard[i] : Echo(i < rate * 9 ? -160 : 27) + voice[i] + noise;
    }

    float[]? closed = null;
    float[] Run(bool told, bool busy = false, float[]? microphone = null)
    {
        var canceller = new PlaybackCanceller();
        var late = new Random(3);
        List<float> clean = [];
        closed = null;
        int givenMicrophone = 0, givenSong = 0;
        for (int i = 0; i < song.Length; i += 160)
        {
            // With the computer busy, twice every second what plays arrives up to 150 ms late, all at once.
            for (; told && givenSong <= i && !(busy && i % (rate / 2) < 2400); givenSong += 160)
            {
                bool quiet = givenSong >= rate * 6 && givenSong < rate * 8;
                if (!quiet) canceller.Play(song.AsSpan(givenSong, 160), 100 + ((givenSong + (late.NextDouble() * 12)) / rate));
            }

            // The microphone arrives in pieces of 50 ms, up to 15 ms late.
            if (i + 160 - givenMicrophone < 800) continue;
            clean.AddRange(canceller.Hear((microphone ?? heard).AsSpan(givenMicrophone, 800), 100 + ((i + 160) / (double)rate) + (late.NextDouble() * .015)));
            givenMicrophone += 800;
        }

        closed = canceller.Rest();
        Check(clean.Count + closed.Length == givenMicrophone && canceller.Rest().Length == 0, "all_that_was_heard_comes_out_when_it_closes");
        return [.. clean];
    }

    double Left(float[] clean, double from, double to)
    {
        double left = 0, was = 0;
        for (int i = (int)(from * rate); i < (int)(to * rate); i++) { left += clean[i] * clean[i]; was += heard[i] * heard[i]; }
        return 10 * Math.Log10(left / was);
    }

    float[] without = Run(told: true), untouched = Run(told: false), last = closed!;
    Check(Left(without, 4, 5.8) < -12, $"song_is_taken_away ({Left(without, 4, 5.8):0.0} dB)");
    Check(Left(without, 10, 11) < -12, $"song_is_taken_away_after_a_pause ({Left(without, 10, 11):0.0} dB)");
    float[] busy = Run(told: true, busy: true);
    Check(Left(busy, 4, 5.8) < -12 && Left(busy, 10, 11) < -12, $"song_is_taken_away_with_the_computer_busy ({Left(busy, 4, 5.8):0.0} dB, {Left(busy, 10, 11):0.0} dB)");
    float[] moved = Run(told: true, microphone: jumped);
    Check(Left(moved, 4.4, 5.8) < -12 && Left(moved, 9.4, 11) < -12, $"song_that_jumps_is_followed_at_once ({Left(moved, 4.4, 5.8):0.0} dB, {Left(moved, 9.4, 11):0.0} dB)");
    // The clock of what plays may be wrong by more: the song is heard before Windows says that it was played, from the first moment
    // or in the middle, and without looking for it nothing of it was ever taken away again.
    float[] early = [.. heard.AsSpan(900), .. new float[900]], earlier = [.. heard.AsSpan(0, rate * 3), .. heard.AsSpan((rate * 3) + 1400), .. new float[1400]];
    foreach (var (name, microphone) in new[] { ("from_the_start", early), ("in_the_middle", earlier) })
    {
        float[] found = Run(told: true, microphone: microphone);
        Check(Left(found, 4.8, 5.8) < -12 && Left(found, 10, 10.8) < -12, $"song_heard_before_its_time_{name} ({Left(found, 4.8, 5.8):0.0} dB, {Left(found, 10, 10.8):0.0} dB)");
    }

    // After a silence it comes back just where it was. The room is known: learning it again, two seconds of the song were half left.
    float[] again = new float[song.Length];
    for (int i = 0; i < again.Length; i++) for (int d = 500; d < room.Length && d <= i; d++) again[i] += song[i - d] * room[d];
    var back = new PlaybackCanceller();
    List<float> rest = [];
    for (int i = 0; i + 160 <= song.Length; i += 160)
    {
        if (i < rate * 6 || i >= rate * 8) back.Play(song.AsSpan(i, 160), 100 + (i / (double)rate));
        rest.AddRange(back.Hear(again.AsSpan(i, 160), 100 + ((i + 160) / (double)rate)));
    }

    double soon = Left([.. rest], 8.4, 8.8);
    Check(soon < -20, $"song_that_comes_back_where_it_was_is_known_at_once ({soon:0.0} dB)");

    double same = 0, own = 0, given = 0;
    for (int i = rate * 11; i < rate * 12; i++) { same += without[i] * voice[i]; own += voice[i] * voice[i]; given += without[i] * without[i]; }
    Check(same / Math.Sqrt(own * given) > .9 && same / own is > .8 and < 1.2, $"voice_over_the_song_stays ({same / Math.Sqrt(own * given):0.00}, {same / own:0.00})");
    Check(untouched.AsSpan().SequenceEqual(heard.AsSpan(0, untouched.Length)) && untouched.Length > heard.Length - 1100, "with_nothing_playing_the_microphone_is_not_touched");
    Check(last.AsSpan().SequenceEqual(heard.AsSpan(untouched.Length, last.Length)) && last.Length >= 768, "the_end_of_the_last_word_is_not_lost");
    Check(VoiceOrders.OutOfWords(VoiceOrders.WholePause, 2100) && !VoiceOrders.OutOfWords(VoiceOrders.WholePause, 1900) && !VoiceOrders.OutOfWords(VoiceOrders.UnfinishedPause, 5000), "no_new_words_ends_it");
}

Console.WriteLine($"Scout.Dictation.Checks: {passed}/{passed} passed.");
