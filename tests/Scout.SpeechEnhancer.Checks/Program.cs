using System.Reflection;
using Scout;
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

static float[] SynthesizeSine(int length, double freqHz, float amplitude = 0.5f)
{
    float[] pcm = new float[length];
    for (int i = 0; i < length; i++)
    {
        pcm[i] = amplitude * MathF.Sin((float)(2.0 * Math.PI * freqHz * i / StftFrameProcessor.SampleRate));
    }

    return pcm;
}

static float[] SynthesizeSpeechLike(int length, float amplitude = 0.45f)
{
    float[] pcm = new float[length];
    for (int i = 0; i < length; i++)
    {
        double t = (double)i / StftFrameProcessor.SampleRate;
        double env = 0.5 + (0.5 * Math.Sin(2.0 * Math.PI * 3.5 * t));
        double sig = (0.55 * Math.Sin(2.0 * Math.PI * 420.0 * t))
            + (0.30 * Math.Sin(2.0 * Math.PI * 1350.0 * t))
            + (0.15 * Math.Sin(2.0 * Math.PI * 2650.0 * t));
        pcm[i] = Math.Clamp((float)(amplitude * env * sig), -1f, 1f);
    }

    return pcm;
}

static float[] AddWhiteNoise(ReadOnlySpan<float> clean, float noiseAmplitude, int seed)
{
    var rng = new Random(seed);
    float[] noisy = new float[clean.Length];
    for (int i = 0; i < clean.Length; i++)
    {
        float noise = (float)(((rng.NextDouble() * 2.0) - 1.0) * noiseAmplitude);
        noisy[i] = Math.Clamp(clean[i] + noise, -1f, 1f);
    }

    return noisy;
}

static double ComputeSnrDb(ReadOnlySpan<float> reference, ReadOnlySpan<float> test)
{
    double signalEnergy = 0d;
    double errorEnergy = 0d;
    int len = Math.Min(reference.Length, test.Length);
    for (int i = 0; i < len; i++)
    {
        double r = reference[i];
        double e = test[i] - r;
        signalEnergy += r * r;
        errorEnergy += e * e;
    }

    if (errorEnergy <= 1e-18d)
    {
        return 120d;
    }

    return 10.0 * Math.Log10(Math.Max(signalEnergy, 1e-18d) / errorEnergy);
}

// 1. Sqrt-Hann window COLA identity: w[n]^2 + w[n + 160]^2 == 1.0
{
    ReadOnlySpan<float> w = StftFrameProcessor.Window;
    Check(w.Length == 320, "StftFrameProcessor.Window length is 320");
    float maxColaError = 0f;
    for (int i = 0; i < StftFrameProcessor.HopSize; i++)
    {
        float sum = (w[i] * w[i]) + (w[i + StftFrameProcessor.HopSize] * w[i + StftFrameProcessor.HopSize]);
        maxColaError = Math.Max(maxColaError, Math.Abs(sum - 1f));
    }

    Check(maxColaError < 1e-6f, $"Sqrt-Hann 50% overlap COLA sum == 1.0 (maxErr={maxColaError:E3})");
}

// 2. StftFrameProcessor perfect reconstruction on sine wave (< 1e-4 error)
{
    var stft = new StftFrameProcessor();
    int totalSamples = StftFrameProcessor.HopSize * 20; // 200 ms
    float[] original = SynthesizeSine(totalSamples, 440.0, 0.5f);
    float[] processed = (float[])original.Clone();

    int n = stft.ProcessInPlace(processed);
    Check(n == totalSamples, "STFT ProcessInPlace returns exact sample count");

    // Constant algorithmic latency for ProcessInPlace is FrameSize (320 samples): processed[i + 320] == original[i]
    float maxErr = 0f;
    for (int i = 0; i < totalSamples - StftFrameProcessor.FrameSize; i++)
    {
        float err = Math.Abs(processed[i + StftFrameProcessor.FrameSize] - original[i]);
        if (err > maxErr) maxErr = err;
    }

    Check(maxErr < 1e-4f, $"STFT sine reconstruction error < 1e-4 (maxErr={maxErr:E3})");

    // Feeding FrameSize zeros via ProcessInPlace flushes the remaining 320 samples cleanly
    float[] tail = new float[StftFrameProcessor.FrameSize];
    stft.ProcessInPlace(tail);
    float tailErr = 0f;
    for (int i = 0; i < StftFrameProcessor.FrameSize; i++)
    {
        float err = Math.Abs(tail[i] - original[totalSamples - StftFrameProcessor.FrameSize + i]);
        if (err > tailErr) tailErr = err;
    }

    Check(tailErr < 1e-4f, $"STFT tail flush reconstruction error < 1e-4 (tailErr={tailErr:E3})");
}

// 3. StftFrameProcessor perfect reconstruction on speech-like multi-formant signal (< 1e-4 error)
{
    var stft = new StftFrameProcessor();
    int totalSamples = StftFrameProcessor.SampleRate / 2; // 500 ms = 8000 samples
    float[] original = SynthesizeSpeechLike(totalSamples, 0.45f);
    float[] processed = (float[])original.Clone();

    stft.ProcessInPlace(processed);

    float maxErr = 0f;
    for (int i = 0; i < totalSamples - StftFrameProcessor.FrameSize; i++)
    {
        float err = Math.Abs(processed[i + StftFrameProcessor.FrameSize] - original[i]);
        if (err > maxErr) maxErr = err;
    }

    Check(maxErr < 1e-4f, $"STFT speech-like reconstruction error < 1e-4 (maxErr={maxErr:E3})");
}

// 4. StftFrameProcessor arbitrary non-hop-aligned chunk sizes
{
    var stft = new StftFrameProcessor();
    int totalSamples = 3200;
    float[] original = SynthesizeSpeechLike(totalSamples, 0.4f);
    float[] processed = (float[])original.Clone();

    int[] chunkSizes = [73, 153, 241, 441, 19, 311];
    int offset = 0;
    int chunkIdx = 0;
    while (offset < totalSamples)
    {
        int len = Math.Min(chunkSizes[chunkIdx % chunkSizes.Length], totalSamples - offset);
        stft.ProcessInPlace(processed.AsSpan(offset, len));
        offset += len;
        chunkIdx++;
    }

    // Constant latency is always FrameSize (320 samples) regardless of arbitrary chunk sizes!
    int expectedDelay = StftFrameProcessor.FrameSize;
    float maxErr = 0f;
    for (int i = 0; i < totalSamples - expectedDelay; i++)
    {
        float err = Math.Abs(processed[i + expectedDelay] - original[i]);
        if (err > maxErr) maxErr = err;
    }

    Check(maxErr < 1e-4f, $"STFT arbitrary chunk sizes reconstruction error < 1e-4 (maxErr={maxErr:E3})");
}

// 5. StftFrameProcessor zero-allocation hot path
{
    var stft = new StftFrameProcessor();
    float[] frame = SynthesizeSine(StftFrameProcessor.HopSize, 660.0, 0.3f);
    // Warmup JIT
    for (int i = 0; i < 10; i++)
    {
        stft.ProcessInPlace(frame);
    }

    long before = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < 100; i++)
    {
        stft.ProcessInPlace(frame);
    }

    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Check(allocated == 0, $"STFT hot path allocates 0 bytes (allocated={allocated})");
}

// 6. SpectralGateSpeechEnhancer SNR improvement on noisy sine
{
    using var enhancer = new SpectralGateSpeechEnhancer(new SpeechEnhancerOptions(Enabled: true, Mode: SpeechEnhancerMode.SpectralGate));
    int totalSamples = StftFrameProcessor.SampleRate; // 1.0 s
    float[] clean = SynthesizeSine(totalSamples, 440.0, 0.35f);
    float[] noisy = AddWhiteNoise(clean, 0.08f, seed: 101);
    float[] enhanced = (float[])noisy.Clone();

    for (int off = 0; off < enhanced.Length; off += StftFrameProcessor.HopSize)
    {
        enhancer.ProcessInPlace(enhanced.AsSpan(off, StftFrameProcessor.HopSize));
    }

    // Compare steady-state region (skip initial 150 ms adaptation + account for 320-sample STFT latency)
    int start = 2400;
    int evalLen = totalSamples - start - StftFrameProcessor.FrameSize;
    double snrBefore = ComputeSnrDb(clean.AsSpan(start, evalLen), noisy.AsSpan(start, evalLen));
    double snrAfter = ComputeSnrDb(clean.AsSpan(start, evalLen), enhanced.AsSpan(start + StftFrameProcessor.FrameSize, evalLen));

    Check(snrAfter > snrBefore + 3.0, $"SpectralGate improves noisy sine SNR by >3 dB (before={snrBefore:F2} dB, after={snrAfter:F2} dB)");
}

// 7. SpectralGateSpeechEnhancer SNR improvement on noisy speech-like signal
{
    using var enhancer = new SpectralGateSpeechEnhancer(new SpeechEnhancerOptions(Enabled: true, Mode: SpeechEnhancerMode.SpectralGate));
    int noisePrefix = StftFrameProcessor.SampleRate / 4; // 250 ms stationary noise lead-in
    int speechLen = StftFrameProcessor.SampleRate;       // 1000 ms speech
    int totalSamples = noisePrefix + speechLen;

    float[] clean = new float[totalSamples];
    float[] speechPart = SynthesizeSpeechLike(speechLen, 0.45f);
    Array.Copy(speechPart, 0, clean, noisePrefix, speechLen);

    float[] noisy = AddWhiteNoise(clean, 0.07f, seed: 202);
    float[] enhanced = (float[])noisy.Clone();

    for (int off = 0; off < enhanced.Length; off += StftFrameProcessor.HopSize)
    {
        enhancer.ProcessInPlace(enhanced.AsSpan(off, StftFrameProcessor.HopSize));
    }

    // Check noise-only region attenuation
    float noiseRmsBefore = PcmAudioResampler.ComputeRms(noisy.AsSpan(800, noisePrefix - 1000));
    float noiseRmsAfter = PcmAudioResampler.ComputeRms(enhanced.AsSpan(800 + StftFrameProcessor.FrameSize, noisePrefix - 1000));
    Check(noiseRmsAfter < noiseRmsBefore * 0.4f, $"SpectralGate attenuates stationary noise >60% (before={noiseRmsBefore:F4}, after={noiseRmsAfter:F4})");

    // Check overall SNR improvement during speech
    int evalLen = speechLen - StftFrameProcessor.FrameSize;
    double snrBefore = ComputeSnrDb(clean.AsSpan(noisePrefix, evalLen), noisy.AsSpan(noisePrefix, evalLen));
    double snrAfter = ComputeSnrDb(clean.AsSpan(noisePrefix, evalLen), enhanced.AsSpan(noisePrefix + StftFrameProcessor.FrameSize, evalLen));
    Check(snrAfter > snrBefore + 2.5, $"SpectralGate improves noisy speech SNR by >2.5 dB (before={snrBefore:F2} dB, after={snrAfter:F2} dB)");

    SpeechEnhancerMetrics metrics = enhancer.GetMetrics();
    Check(metrics.ProcessedFrames > 0 && metrics.ProcessedSamples == totalSamples, "SpectralGate tracks processed frames/samples");
    Check(metrics.AverageRtf < 0.25 && !metrics.BypassedByRtf, $"SpectralGate real-time RTF << 0.25 (avgRtf={metrics.AverageRtf:F5})");
}

// 8. Exact silence preservation & non-finite sample sanitization
{
    using var enhancer = new SpectralGateSpeechEnhancer();
    float[] silence = new float[StftFrameProcessor.HopSize * 10];
    enhancer.ProcessInPlace(silence);

    float maxAbs = 0f;
    for (int i = 0; i < silence.Length; i++)
    {
        maxAbs = Math.Max(maxAbs, Math.Abs(silence[i]));
    }

    Check(maxAbs == 0f, $"SpectralGate preserves exact silence (maxAbs={maxAbs:E3})");

    float[] bad = new float[StftFrameProcessor.HopSize * 2];
    bad[10] = float.NaN;
    bad[50] = float.PositiveInfinity;
    bad[100] = float.NegativeInfinity;
    enhancer.ProcessInPlace(bad);
    bool allFinite = true;
    for (int i = 0; i < bad.Length; i++)
    {
        if (!float.IsFinite(bad[i]))
        {
            allFinite = false;
            break;
        }
    }

    Check(allFinite, "SpectralGate sanitizes NaN/Infinity samples to finite output");
}

// 9. SpectralGate zero-allocation hot path
{
    using var enhancer = new SpectralGateSpeechEnhancer();
    float[] frame = SynthesizeSine(StftFrameProcessor.HopSize, 500.0, 0.3f);
    for (int i = 0; i < 10; i++)
    {
        enhancer.ProcessInPlace(frame);
    }

    long before = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < 100; i++)
    {
        enhancer.ProcessInPlace(frame);
    }

    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Check(allocated == 0, $"SpectralGate hot path allocates 0 bytes (allocated={allocated})");
}

// 10. RTF bypass guard + Reset recovery
{
    long fakeTick = 0;
    const long fakeFreq = 1_000_000; // 1 tick = 1 microsecond
    // Each ProcessInPlace call reads startTicks then endTicks -> simulate 4 ms elapsed per 10 ms frame => RTF = 0.40 > 0.25
    bool toggle = false;
    long SlowClock()
    {
        toggle = !toggle;
        if (!toggle)
        {
            fakeTick += 4_000; // 4 ms
        }

        return fakeTick;
    }

    using var enhancer = new SpectralGateSpeechEnhancer(
        new SpeechEnhancerOptions(Enabled: true, Mode: SpeechEnhancerMode.SpectralGate, MaxRtfBudget: 0.25),
        timestampProvider: SlowClock,
        timestampFrequency: fakeFreq);

    float[] hop = SynthesizeSine(StftFrameProcessor.HopSize, 440.0, 0.4f);
    for (int i = 0; i < 3; i++)
    {
        float[] copy = (float[])hop.Clone();
        enhancer.ProcessInPlace(copy);
    }

    SpeechEnhancerMetrics tripped = enhancer.GetMetrics();
    Check(tripped.BypassedByRtf && !enhancer.IsActive, "RTF watchdog trips bypass after consecutive over-budget frames");

    // Once bypassed, samples must pass through untouched
    float[] passthrough = (float[])hop.Clone();
    enhancer.ProcessInPlace(passthrough);
    bool exactMatch = true;
    for (int i = 0; i < hop.Length; i++)
    {
        if (passthrough[i] != hop[i])
        {
            exactMatch = false;
            break;
        }
    }

    Check(exactMatch, "Bypassed enhancer passes audio through bit-for-bit untouched");
    Check(enhancer.GetMetrics().BypassedFrames >= 1, "BypassedFrames counter increments when bypassed");

    // Reset clears bypass and zeroes internal buffers
    enhancer.Reset();
    Check(enhancer.IsActive && !enhancer.GetMetrics().BypassedByRtf, "Reset clears RTF bypass state");
}

// 11. ZeroMemory verification on Reset
{
    using var enhancer = new SpectralGateSpeechEnhancer();
    float[] loud = SynthesizeSpeechLike(StftFrameProcessor.HopSize * 6, 0.8f);
    enhancer.ProcessInPlace(loud);
    enhancer.Reset();

    FieldInfo stftField = typeof(SpectralGateSpeechEnhancer).GetField("stft", BindingFlags.Instance | BindingFlags.NonPublic)!;
    object stftObj = stftField.GetValue(enhancer)!;
    float[] analysisBuf = (float[])typeof(StftFrameProcessor).GetField("analysisBuffer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(stftObj)!;
    float[] olaTail = (float[])typeof(StftFrameProcessor).GetField("olaTail", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(stftObj)!;
    float[] noisePower = (float[])typeof(SpectralGateSpeechEnhancer).GetField("noisePower", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(enhancer)!;

    bool allZero = analysisBuf.All(v => v == 0f) && olaTail.All(v => v == 0f) && noisePower.All(v => v == 0f);
    Check(allZero, "Reset cryptographically zeroes STFT and SpectralGate internal buffers");
}

// 12. FastDpdfNetEnhancer graceful fallback when model is absent
{
    string missingModel = Path.Combine(Path.GetTempPath(), $"missing_dpdfnet_{Guid.NewGuid():N}.onnx");
    using var enhancer = new FastDpdfNetEnhancer(new SpeechEnhancerOptions(
        Enabled: true,
        Mode: SpeechEnhancerMode.Auto,
        ModelPath: missingModel));

    Check(!enhancer.IsUsingOnnxModel, "FastDpdfNetEnhancer does not report ONNX active when model missing");
    Check(enhancer.FallbackReason == "model_not_found", $"FallbackReason is model_not_found (actual={enhancer.FallbackReason})");
    Check(enhancer.IsActive, "FastDpdfNetEnhancer remains active via SpectralGate fallback");
    Check(enhancer.EnhancerId.Contains("spectral-gate", StringComparison.Ordinal), $"EnhancerId reflects fallback ({enhancer.EnhancerId})");

    float[] clean = SynthesizeSine(StftFrameProcessor.SampleRate / 2, 500.0, 0.35f);
    float[] noisy = AddWhiteNoise(clean, 0.08f, seed: 303);
    float[] enhanced = (float[])noisy.Clone();
    for (int off = 0; off < enhanced.Length; off += StftFrameProcessor.HopSize)
    {
        enhancer.ProcessInPlace(enhanced.AsSpan(off, StftFrameProcessor.HopSize));
    }

    int start = 1600;
    int evalLen = clean.Length - start - StftFrameProcessor.FrameSize;
    double snrBefore = ComputeSnrDb(clean.AsSpan(start, evalLen), noisy.AsSpan(start, evalLen));
    double snrAfter = ComputeSnrDb(clean.AsSpan(start, evalLen), enhanced.AsSpan(start + StftFrameProcessor.FrameSize, evalLen));
    Check(snrAfter > snrBefore + 2.5, $"FastDpdfNetEnhancer fallback improves SNR (before={snrBefore:F2} dB, after={snrAfter:F2} dB)");
}

// 13. FastDpdfNetEnhancer SHA-256 verification rejects tampered model and falls back cleanly
{
    string tempModel = Path.Combine(Path.GetTempPath(), $"scout_test_dpdfnet_{Guid.NewGuid():N}.onnx");
    try
    {
        File.WriteAllBytes(tempModel, [0x08, 0x07, 0x12, 0x04, 0x74, 0x65, 0x73, 0x74]);
        string actualSha = FastDpdfNetEnhancer.ComputeFileSha256Hex(tempModel);
        Check(actualSha.Length == 64 && FastDpdfNetEnhancer.VerifyFileSha256(tempModel, actualSha), "ComputeFileSha256Hex + VerifyFileSha256 round-trip succeeds");

        string wrongSha = new string('0', 64);
        using var badShaEnhancer = new FastDpdfNetEnhancer(new SpeechEnhancerOptions(
            Enabled: true,
            Mode: SpeechEnhancerMode.FastDpdfNet,
            ModelPath: tempModel,
            ModelSha256: wrongSha));

        Check(!badShaEnhancer.IsUsingOnnxModel, "Tampered SHA-256 model is rejected");
        Check(badShaEnhancer.FallbackReason == "model_sha256_mismatch", $"Tampered model FallbackReason is model_sha256_mismatch (actual={badShaEnhancer.FallbackReason})");
        Check(badShaEnhancer.IsActive, "Tampered model falls back safely to SpectralGate");

        using var goodShaEnhancer = new FastDpdfNetEnhancer(new SpeechEnhancerOptions(
            Enabled: true,
            Mode: SpeechEnhancerMode.FastDpdfNet,
            ModelPath: tempModel,
            ModelSha256: actualSha));

        Check(!goodShaEnhancer.IsUsingOnnxModel, "Without ONNX Runtime provisioned, good SHA-256 falls back cleanly");
        Check(goodShaEnhancer.FallbackReason == "onnx_runtime_unavailable", $"Valid SHA-256 without ORT reports onnx_runtime_unavailable (actual={goodShaEnhancer.FallbackReason})");
    }
    finally
    {
        if (File.Exists(tempModel))
        {
            File.Delete(tempModel);
        }
    }
}

// 14. FastDpdfNetEnhancer Mode=Off / Enabled=false passthrough
{
    using var offEnhancer = new FastDpdfNetEnhancer(new SpeechEnhancerOptions(Enabled: false, Mode: SpeechEnhancerMode.Off));
    Check(!offEnhancer.IsActive && offEnhancer.EnhancerId == "off", "Disabled enhancer is inactive with EnhancerId='off'");

    float[] original = SynthesizeSine(StftFrameProcessor.HopSize, 440.0, 0.3f);
    float[] copy = (float[])original.Clone();
    offEnhancer.ProcessInPlace(copy);
    Check(original.SequenceEqual(copy), "Disabled enhancer leaves samples bit-for-bit untouched");
}

// 15. WakeWordListenerService integration with optional ISpeechEnhancer
{
    var fakeEngine = new CountingWakeWordEngine();
    using var enhancer = new FastDpdfNetEnhancer(new SpeechEnhancerOptions(Enabled: true, Mode: SpeechEnhancerMode.SpectralGate));
    using var listener = new WakeWordListenerService(
        engine: fakeEngine,
        isBatterySaverActive: () => false,
        useHardwareCapture: false,
        speechEnhancer: enhancer);

    listener.Enable(new WakeWordOptions(Enabled: true, Sensitivity: 0.25f, RmsGateThreshold: 0.01f));
    Check(listener.State == WakeWordState.ListeningIdle, "WakeWordListenerService enters ListeningIdle with enhancer");

    float[] frame = SynthesizeSpeechLike(StftFrameProcessor.HopSize * 4, 0.35f);
    listener.ProcessPcm16kFrame(frame);

    SpeechEnhancerMetrics? metrics = listener.SpeechEnhancerMetrics;
    Check(metrics is not null && metrics.ProcessedSamples == frame.Length, "WakeWordListenerService routes PCM through ISpeechEnhancer");
    Check(fakeEngine.EvaluatedFrames > 0, "WakeWordListenerService passes enhanced speech to IWakeWordEngine");

    listener.Disable();
    Check(listener.State == WakeWordState.Disabled, "WakeWordListenerService disables cleanly and resets enhancer");
}

// 16. SpectralGateSpeechEnhancer preserves quiet/normal conversational speech (RMS ~0.006, peak ~0.025)
{
    using var enhancer = new SpectralGateSpeechEnhancer(new SpeechEnhancerOptions(Enabled: true, Mode: SpeechEnhancerMode.SpectralGate));
    int leadSilence = StftFrameProcessor.SampleRate / 4; // 250 ms quiet room floor
    int speechLen = StftFrameProcessor.SampleRate;       // 1000 ms normal-volume speech
    float[] clean = new float[leadSilence + speechLen];
    float[] quietSpeech = SynthesizeSpeechLike(speechLen, amplitude: 0.025f);
    Array.Copy(quietSpeech, 0, clean, leadSilence, speechLen);

    float[] noisy = AddWhiteNoise(clean, noiseAmplitude: 0.001f, seed: 404);
    float[] enhanced = (float[])noisy.Clone();
    for (int off = 0; off < enhanced.Length; off += StftFrameProcessor.HopSize)
    {
        enhancer.ProcessInPlace(enhanced.AsSpan(off, StftFrameProcessor.HopSize));
    }

    int evalLen = speechLen - StftFrameProcessor.FrameSize;
    float cleanRms = PcmAudioResampler.ComputeRms(clean.AsSpan(leadSilence, evalLen));
    float enhancedRms = PcmAudioResampler.ComputeRms(enhanced.AsSpan(leadSilence + StftFrameProcessor.FrameSize, evalLen));
    float retention = enhancedRms / Math.Max(cleanRms, 1e-6f);
    Check(retention >= 0.70f, $"SpectralGate preserves normal/quiet conversational speech gain (cleanRms={cleanRms:F5}, enhancedRms={enhancedRms:F5}, retention={retention:F3})");
}

// 17. FarFieldAudioFrontEnd: 80 Hz HPF rumble/DC removal, 8x (+18 dB) max gain & 2.4x noise gate,
//     -38 dBFS -> ~-20 dBFS boost, zero gain pumping on silence & steady noise, soft limiter <= 0.95,
//     and zero-alloc hot path
{
    Check(MathF.Abs(FarFieldAudioFrontEnd.DefaultMaxGain - 8.0f) < 1e-6f,
        $"FarFieldAudioFrontEnd.DefaultMaxGain is 8.0x (+18 dB) (actual={FarFieldAudioFrontEnd.DefaultMaxGain:F2})");
    Check(MathF.Abs(FarFieldAudioFrontEnd.DefaultNoiseGateRatio - 2.4f) < 1e-6f,
        $"FarFieldAudioFrontEnd.DefaultNoiseGateRatio is 2.4x (actual={FarFieldAudioFrontEnd.DefaultNoiseGateRatio:F2})");

    var frontEnd = new FarFieldAudioFrontEnd();

    // 17a. 80 Hz HPF removes 25 Hz desk rumble + DC offset while preserving 500 Hz speech tone
    float[] rumble = SynthesizeSine(StftFrameProcessor.SampleRate, 25.0, amplitude: 0.14f);
    for (int i = 0; i < rumble.Length; i++)
    {
        rumble[i] += 0.08f; // add DC bias
    }

    float rumbleInRms = PcmAudioResampler.ComputeRms(rumble.AsSpan(1600));
    // Measure pure HPF attenuation on a frontEnd with maxGain=1.0 so AGC doesn't mask HPF attenuation
    var hpfOnly = new FarFieldAudioFrontEnd(maxGain: 1.0f);
    float[] rumbleFiltered = (float[])rumble.Clone();
    hpfOnly.ProcessInPlace(rumbleFiltered);
    float rumbleOutRms = PcmAudioResampler.ComputeRms(rumbleFiltered.AsSpan(1600));
    Check(rumbleOutRms < rumbleInRms * 0.35f, $"FarFieldAudioFrontEnd 80 Hz HPF removes DC + 25 Hz desk rumble (in={rumbleInRms:F4}, out={rumbleOutRms:F4})");

    // 17b. Zero gain pumping on pure silence and steady ambient noise
    frontEnd.Reset();
    float[] silence = new float[StftFrameProcessor.SampleRate / 2];
    frontEnd.ProcessInPlace(silence);
    Check(silence.All(s => s == 0f) && frontEnd.IsGainFrozen && frontEnd.CurrentGain <= 1.001f,
        $"FarFieldAudioFrontEnd preserves exact silence with zero gain pumping (gain={frontEnd.CurrentGain:F3})");

    frontEnd.Reset();
    float[] steadyNoise = AddWhiteNoise(new float[StftFrameProcessor.SampleRate], noiseAmplitude: 0.015f, seed: 505);
    float noiseInRms = PcmAudioResampler.ComputeRms(steadyNoise.AsSpan(1600));
    frontEnd.ProcessInPlace(steadyNoise);
    float noiseOutRms = PcmAudioResampler.ComputeRms(steadyNoise.AsSpan(1600));
    Check(frontEnd.IsGainFrozen && frontEnd.CurrentGain <= 1.05f && noiseOutRms <= noiseInRms * 1.15f,
        $"FarFieldAudioFrontEnd freezes gain on steady noise without pumping (inRms={noiseInRms:F5}, outRms={noiseOutRms:F5}, gain={frontEnd.CurrentGain:F3})");

    // 17c. Far-field -38 dBFS (~0.0126 RMS) speech boosted toward -20 dBFS (~0.10 RMS)
    frontEnd.Reset();
    float[] leadRoom = AddWhiteNoise(new float[StftFrameProcessor.SampleRate / 4], noiseAmplitude: 0.0015f, seed: 506);
    frontEnd.ProcessInPlace(leadRoom);

    float[] rawSpeech = SynthesizeSpeechLike(StftFrameProcessor.SampleRate, amplitude: 0.10f);
    float rawRms = PcmAudioResampler.ComputeRms(rawSpeech);
    float targetFarFieldRms = MathF.Pow(10f, -38f / 20f); // ~0.01259 (-38 dBFS)
    float scaleToMinus38 = targetFarFieldRms / rawRms;
    float[] farFieldSpeech = new float[rawSpeech.Length];
    for (int i = 0; i < rawSpeech.Length; i++)
    {
        farFieldSpeech[i] = rawSpeech[i] * scaleToMinus38;
    }

    float farInRms = PcmAudioResampler.ComputeRms(farFieldSpeech);
    for (int off = 0; off < farFieldSpeech.Length; off += FarFieldAudioFrontEnd.SubFrameSamples)
    {
        frontEnd.ProcessInPlace(farFieldSpeech.AsSpan(off, FarFieldAudioFrontEnd.SubFrameSamples));
    }

    // Check steady-state boosted region (after 200 ms ramp)
    float farOutRms = PcmAudioResampler.ComputeRms(farFieldSpeech.AsSpan(3200));
    Check(farOutRms is >= 0.065f and <= 0.145f,
        $"FarFieldAudioFrontEnd boosts -38 dBFS speech to ~-20 dBFS (inRms={farInRms:F5}, outRms={farOutRms:F5}, gain={frontEnd.CurrentGain:F2}x)");

    // 17d. Soft limiter caps extreme peaks strictly <= 0.95
    float[] loudSpike = SynthesizeSine(FarFieldAudioFrontEnd.SubFrameSamples * 4, 440.0, amplitude: 2.5f);
    frontEnd.ProcessInPlace(loudSpike);
    float maxPeak = 0f;
    for (int i = 0; i < loudSpike.Length; i++)
    {
        maxPeak = Math.Max(maxPeak, MathF.Abs(loudSpike[i]));
    }

    Check(maxPeak <= FarFieldAudioFrontEnd.DefaultSoftLimitCeiling + 1e-6f,
        $"FarFieldAudioFrontEnd soft limiter clamps peaks <= 0.95 (maxPeak={maxPeak:F4})");

    // 17e. Zero-allocation hot path
    float[] hotFrame = SynthesizeSine(FarFieldAudioFrontEnd.SubFrameSamples, 500.0, amplitude: 0.05f);
    for (int i = 0; i < 10; i++)
    {
        frontEnd.ProcessInPlace(hotFrame);
    }

    long beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < 100; i++)
    {
        frontEnd.ProcessInPlace(hotFrame);
    }

    long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - beforeAlloc;
    Check(allocatedBytes == 0, $"FarFieldAudioFrontEnd hot path allocates 0 bytes (allocated={allocatedBytes})");
}

Console.WriteLine($"Scout.SpeechEnhancer.Checks: {passed} checks passed.");
return 0;

sealed class CountingWakeWordEngine : IWakeWordEngine
{
    public string EngineId => "test-counting-kws";
    public int EvaluatedFrames { get; private set; }
    public int ResetCount { get; private set; }

    public float EvaluateFrame(ReadOnlySpan<float> pcm16kMono)
    {
        EvaluatedFrames++;
        return 0.1f;
    }

    public void Reset() => ResetCount++;
    public void Dispose() { }
}
