using System.Numerics;
using System.Runtime.InteropServices;

namespace Scout.Core;

/// <summary>
/// Native Rust SIMD batch vector scoring bridge backed by scout_identity.dll,
/// with graceful DllNotFoundException / EntryPointNotFoundException fallback to managed SIMD.
/// </summary>
public static class NativeIdentity
{
    static readonly Lazy<int> simdLevel = new(DetectScoringSimdLevel);
    static readonly Lazy<bool> int8ScoringAvailable = new(DetectInt8ScoringAvailable);
    static readonly Lazy<bool> rmsAvailable = new(DetectRmsAvailable);
    static readonly Lazy<bool> lensAvailable = new(DetectLensAvailable);
    static long nativeScoredBlocks;
    static long nativeScoredVectors;

    /// <summary>True when scout_score_block_f32 is loaded and verified for dispatch.</summary>
    public static bool IsScoringAvailable => simdLevel.Value >= 0;

    /// <summary>True when scout_score_block_i8 is loaded and verified for dispatch.</summary>
    public static bool IsInt8ScoringAvailable => int8ScoringAvailable.Value;

    /// <summary>True when scout_rms_f32 is loaded and verified for dispatch.</summary>
    public static bool IsRmsAvailable => rmsAvailable.Value;

    /// <summary>True when scout_lens_* functions are loaded and verified for dispatch.</summary>
    public static bool IsLensAvailable => lensAvailable.Value;

    /// <summary>Detected Rust SIMD tier (0=scalar, 1=SSE2, 2=AVX2, 3=AVX2+FMA), or -1 when using managed fallback.</summary>
    public static int ScoringSimdLevel => simdLevel.Value;

    public static string ScoringBackendName => simdLevel.Value switch
    {
        3 => "Rust AVX2+FMA",
        2 => "Rust AVX2",
        1 => "Rust SSE2",
        0 => "Rust scalar",
        _ => Vector.IsHardwareAccelerated ? "Managed SIMD fallback" : "Managed scalar fallback"
    };

    public static long NativeScoredBlocks => Interlocked.Read(ref nativeScoredBlocks);
    public static long NativeScoredVectors => Interlocked.Read(ref nativeScoredVectors);

    static int DetectScoringSimdLevel()
    {
        if (!OperatingSystem.IsWindows())
        {
            return -1;
        }
        try
        {
            if (AbiVersion() != 1)
            {
                return -1;
            }
            uint level = GetScoringSimdLevel();
            float probeVec = 1.0f;
            float probeQuery = 1.0f;
            float probeScore = 0.0f;
            if (ScoreBlockUnmaskedNative(in probeVec, in probeQuery, 1, 1, IntPtr.Zero, IntPtr.Zero, 0, ref probeScore) != 0
                || probeScore != 1.0f)
            {
                return -1;
            }
            return (int)level;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return -1;
        }
    }

    static bool DetectInt8ScoringAvailable()
    {
        if (!IsScoringAvailable)
        {
            return false;
        }
        try
        {
            sbyte probeQuery = 10;
            sbyte probeVec = 20;
            float probeVecScale = 0.5f;
            float probeScore = 0.0f;
            return ScoreBlockInt8UnmaskedNative(
                in probeQuery,
                0.25f,
                in probeVec,
                in probeVecScale,
                IntPtr.Zero,
                IntPtr.Zero,
                0,
                1,
                1,
                ref probeScore) == 0 && probeScore == 25.0f;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    }

    static bool DetectRmsAvailable()
    {
        if (!IsScoringAvailable)
        {
            return false;
        }
        try
        {
            float probeSample = 2.0f;
            return ComputeRmsNative(in probeSample, 1, out float rms) == 0 && rms == 2.0f;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    }

    static bool DetectLensAvailable()
    {
        if (!IsScoringAvailable)
        {
            return false;
        }
        try
        {
            const int w = 4;
            const int h = 4;
            const int len = w * h;
            Span<int> src = stackalloc int[len];
            Span<int> dst = stackalloc int[len];
            Span<int> map = stackalloc int[len];
            Span<int> offsets = stackalloc int[len];
            Span<int> table = stackalloc int[len * 2];
            for (int i = 0; i < len; i++)
            {
                src[i] = 0x00102030;
            }
            LensWarp14Native(IntPtr.Zero, ref MemoryMarshal.GetReference(map), w, h, 0.0);
            for (int i = 0; i < len; i++)
            {
                if (map[i] != (i << 8))
                {
                    return false;
                }
            }
            LensOffsets7Native(in MemoryMarshal.GetReference(map), ref MemoryMarshal.GetReference(offsets), (nuint)w, (nuint)h, 2);
            LensSteady7Native(in MemoryMarshal.GetReference(src), ref MemoryMarshal.GetReference(dst), in MemoryMarshal.GetReference(map), in MemoryMarshal.GetReference(offsets), (nuint)w, (nuint)h, 0);
            LensRender6Native(in MemoryMarshal.GetReference(src), ref MemoryMarshal.GetReference(dst), in MemoryMarshal.GetReference(map), (nuint)w, (nuint)h, 0, 0);
            LensTileMap9Native(in MemoryMarshal.GetReference(map), in MemoryMarshal.GetReference(offsets), ref MemoryMarshal.GetReference(table), (nuint)w, (nuint)h, (nuint)w);
            LensTile11Native(in MemoryMarshal.GetReference(src), ref MemoryMarshal.GetReference(dst), in MemoryMarshal.GetReference(map), in MemoryMarshal.GetReference(table), (nuint)len, (nuint)len, 0, (nuint)w, 0, (nuint)w);
            return dst[0] == src[0];
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// Computes the packed Q4 subpixel refraction displacement map for a <paramref name="width"/>×<paramref name="height"/> BGRA surface.
    /// Returns false when the native lens kernel is unavailable or arguments are invalid.
    /// </summary>
    public static bool TryLensWarp14(ReadOnlySpan<int> source, Span<int> destination, int width, int height, double gain)
    {
        return TryLensWarp14(destination, width, height, gain);
    }

    /// <summary>
    /// Computes the packed Q4 subpixel refraction displacement map into <paramref name="destination"/>.
    /// Returns false when the native lens kernel is unavailable or arguments are invalid.
    /// </summary>
    public static bool TryLensWarp14(Span<int> destination, int width, int height, double gain)
    {
        if (!IsLensAvailable || width <= 0 || height <= 0)
        {
            return false;
        }
        long len = (long)width * height;
        if (len > destination.Length || len > int.MaxValue)
        {
            return false;
        }
        LensWarp14Native(IntPtr.Zero, ref MemoryMarshal.GetReference(destination), width, height, gain);
        return true;
    }

    /// <summary>
    /// Runs the animated fixed-point subpixel refraction pass (<c>scout_lens_render6</c>).
    /// Returns false when the native lens kernel is unavailable or arguments are invalid.
    /// </summary>
    public static bool TryLensRender6(
        ReadOnlySpan<int> source,
        Span<int> output,
        ReadOnlySpan<int> field,
        int width,
        int height,
        int blend,
        int dispersion)
    {
        if (!IsLensAvailable || width <= 0 || height <= 0)
        {
            return false;
        }
        long len = (long)width * height;
        if (len > source.Length || len > output.Length || len > field.Length)
        {
            return false;
        }
        LensRender6Native(
            in MemoryMarshal.GetReference(source),
            ref MemoryMarshal.GetReference(output),
            in MemoryMarshal.GetReference(field),
            (nuint)width,
            (nuint)height,
            blend,
            dispersion);
        return true;
    }

    /// <summary>
    /// Precomputes chromatic dispersion offsets (<c>scout_lens_offsets7</c>) for steady-state rendering.
    /// </summary>
    public static bool TryLensOffsets7(
        ReadOnlySpan<int> field,
        Span<int> offsets,
        int width,
        int height,
        int spread)
    {
        if (!IsLensAvailable || width <= 0 || height <= 0)
        {
            return false;
        }
        long len = (long)width * height;
        if (len > field.Length || len > offsets.Length)
        {
            return false;
        }
        LensOffsets7Native(
            in MemoryMarshal.GetReference(field),
            ref MemoryMarshal.GetReference(offsets),
            (nuint)width,
            (nuint)height,
            spread);
        return true;
    }

    /// <summary>
    /// Runs the steady-state refraction pass (<c>scout_lens_steady7</c>) with precomputed chromatic offsets.
    /// </summary>
    public static bool TryLensSteady7(
        ReadOnlySpan<int> source,
        Span<int> output,
        ReadOnlySpan<int> field,
        ReadOnlySpan<int> offsets,
        int width,
        int height,
        int prism)
    {
        if (!IsLensAvailable || width <= 0 || height <= 0)
        {
            return false;
        }
        long len = (long)width * height;
        if (len > source.Length || len > output.Length || len > field.Length)
        {
            return false;
        }
        if (prism != 0 && len > offsets.Length)
        {
            return false;
        }
        if (prism != 0)
        {
            LensSteady7Native(
                in MemoryMarshal.GetReference(source),
                ref MemoryMarshal.GetReference(output),
                in MemoryMarshal.GetReference(field),
                in MemoryMarshal.GetReference(offsets),
                (nuint)width,
                (nuint)height,
                prism);
        }
        else
        {
            LensSteady7NoOffsetsNative(
                in MemoryMarshal.GetReference(source),
                ref MemoryMarshal.GetReference(output),
                in MemoryMarshal.GetReference(field),
                IntPtr.Zero,
                (nuint)width,
                (nuint)height,
                0);
        }
        return true;
    }

    /// <summary>
    /// Converts a dense displacement field and chromatic offsets into a strided padded-tile lookup table (<c>scout_lens_tile_map9</c>).
    /// </summary>
    public static bool TryLensTileMap9(
        ReadOnlySpan<int> field,
        ReadOnlySpan<int> offsets,
        Span<int> table,
        int width,
        int height,
        int stride)
    {
        if (!IsLensAvailable || width <= 0 || height <= 0 || stride < width)
        {
            return false;
        }
        long len = (long)width * height;
        if (len > field.Length || len > offsets.Length || len * 2 > table.Length)
        {
            return false;
        }
        LensTileMap9Native(
            in MemoryMarshal.GetReference(field),
            in MemoryMarshal.GetReference(offsets),
            ref MemoryMarshal.GetReference(table),
            (nuint)width,
            (nuint)height,
            (nuint)stride);
        return true;
    }

    /// <summary>
    /// Renders a visible lens from a padded capture tile into <paramref name="output"/> (<c>scout_lens_tile11</c>).
    /// </summary>
    public static bool TryLensTile11(
        ReadOnlySpan<int> source,
        Span<int> output,
        ReadOnlySpan<int> field,
        ReadOnlySpan<int> table,
        int width,
        int height,
        int start,
        int stride,
        int prism)
    {
        if (!IsLensAvailable || width <= 0 || height <= 0 || stride < width || start < 0)
        {
            return false;
        }
        long len = (long)width * height;
        long lastRowEnd = start + (long)(height - 1) * stride + width;
        if (len > output.Length || len > field.Length || len * 2 > table.Length || lastRowEnd > source.Length)
        {
            return false;
        }
        LensTile11Native(
            in MemoryMarshal.GetReference(source),
            ref MemoryMarshal.GetReference(output),
            in MemoryMarshal.GetReference(field),
            in MemoryMarshal.GetReference(table),
            (nuint)len,
            (nuint)source.Length,
            (nuint)start,
            (nuint)stride,
            prism,
            (nuint)width);
        return true;
    }

    /// <summary>
    /// Renders a visible lens from a padded capture tile directly into a pinned/locked BGRA back buffer (<c>scout_lens_tile11</c>).
    /// </summary>
    public static bool TryLensTile11Direct(
        ReadOnlySpan<int> source,
        IntPtr outputBackBuffer,
        ReadOnlySpan<int> field,
        ReadOnlySpan<int> table,
        int width,
        int height,
        int start,
        int stride,
        int prism)
    {
        if (!IsLensAvailable || outputBackBuffer == IntPtr.Zero || width <= 0 || height <= 0 || stride < width || start < 0)
        {
            return false;
        }
        long len = (long)width * height;
        long lastRowEnd = start + (long)(height - 1) * stride + width;
        if (len > field.Length || len * 2 > table.Length || lastRowEnd > source.Length)
        {
            return false;
        }
        LensTile11DirectNative(
            in MemoryMarshal.GetReference(source),
            outputBackBuffer,
            in MemoryMarshal.GetReference(field),
            in MemoryMarshal.GetReference(table),
            (nuint)len,
            (nuint)source.Length,
            (nuint)start,
            (nuint)stride,
            prism,
            (nuint)width);
        return true;
    }

    /// <summary>
    /// Computes the root-mean-square (RMS) energy of <paramref name="samples"/> using native Rust SIMD.
    /// Returns false when the native kernel is unavailable.
    /// </summary>
    public static bool TryComputeRms(ReadOnlySpan<float> samples, out float rms)
    {
        rms = 0.0f;
        if (!IsRmsAvailable)
        {
            return false;
        }
        if (samples.IsEmpty)
        {
            return true;
        }
        return ComputeRmsNative(in MemoryMarshal.GetReference(samples), (uint)samples.Length, out rms) == 0;
    }

    /// <summary>
    /// Scores `count` contiguous `dimension`-length vectors against `query` into `outScores`,
    /// skipping any row where `documents[i]` is out of bounds or `docAllowed[documents[i]] == 0`
    /// (writing <see cref="float.NegativeInfinity"/> for skipped rows).
    /// Returns false when the native library is unavailable or arguments cannot be dispatched natively.
    /// </summary>
    public static bool TryScoreBlock(
        ReadOnlySpan<float> vectors,
        ReadOnlySpan<float> query,
        int count,
        int dimension,
        ReadOnlySpan<int> documents,
        ReadOnlySpan<byte> docAllowed,
        int docCount,
        Span<float> outScores)
    {
        if (!IsScoringAvailable || count < 0 || dimension < 0 || docCount < 0)
        {
            return false;
        }
        if (count == 0)
        {
            return true;
        }
        if (outScores.Length < count
            || documents.Length < count
            || docAllowed.Length < docCount
            || query.Length < dimension
            || (long)count * dimension > vectors.Length)
        {
            return false;
        }
        // Handle empty docAllowed cleanly when docCount == 0: every row is masked out.
        if (docCount == 0)
        {
            outScores.Slice(0, count).Fill(float.NegativeInfinity);
            return true;
        }

        int status = ScoreBlockMaskedNative(
            in MemoryMarshal.GetReference(vectors),
            in MemoryMarshal.GetReference(query),
            (uint)count,
            (uint)dimension,
            in MemoryMarshal.GetReference(documents),
            in MemoryMarshal.GetReference(docAllowed),
            (uint)docCount,
            ref MemoryMarshal.GetReference(outScores));
        if (status != 0)
        {
            return false;
        }
        Interlocked.Increment(ref nativeScoredBlocks);
        Interlocked.Add(ref nativeScoredVectors, count);
        return true;
    }

    /// <summary>
    /// Scores `count` contiguous `dimension`-length vectors against `query` into `outScores`
    /// without document masking. Returns false when native scoring is unavailable.
    /// </summary>
    public static bool TryScoreBlock(
        ReadOnlySpan<float> vectors,
        ReadOnlySpan<float> query,
        int count,
        int dimension,
        Span<float> outScores)
    {
        if (!IsScoringAvailable || count < 0 || dimension < 0)
        {
            return false;
        }
        if (count == 0)
        {
            return true;
        }
        if (outScores.Length < count
            || query.Length < dimension
            || (long)count * dimension > vectors.Length)
        {
            return false;
        }

        int status = ScoreBlockUnmaskedNative(
            in MemoryMarshal.GetReference(vectors),
            in MemoryMarshal.GetReference(query),
            (uint)count,
            (uint)dimension,
            IntPtr.Zero,
            IntPtr.Zero,
            0,
            ref MemoryMarshal.GetReference(outScores));
        if (status != 0)
        {
            return false;
        }
        Interlocked.Increment(ref nativeScoredBlocks);
        Interlocked.Add(ref nativeScoredVectors, count);
        return true;
    }

    /// <summary>
    /// Managed SIMD fallback matching <see cref="TryScoreBlock(ReadOnlySpan{float}, ReadOnlySpan{float}, int, int, ReadOnlySpan{int}, ReadOnlySpan{byte}, int, Span{float})"/>.
    /// </summary>
    public static void ScoreBlockManaged(
        ReadOnlySpan<float> vectors,
        ReadOnlySpan<float> query,
        int count,
        int dimension,
        ReadOnlySpan<int> documents,
        ReadOnlySpan<byte> docAllowed,
        int docCount,
        Span<float> outScores)
    {
        bool useSimd = Vector.IsHardwareAccelerated && dimension >= Vector<float>.Count;
        ReadOnlySpan<float> querySlice = query.Slice(0, dimension);
        int offset = 0;
        for (int i = 0; i < count; i++, offset += dimension)
        {
            int doc = documents[i];
            if ((uint)doc >= (uint)docCount || docAllowed[doc] == 0)
            {
                outScores[i] = float.NegativeInfinity;
                continue;
            }
            outScores[i] = SemanticMath.DotSpanUnchecked(querySlice, vectors.Slice(offset, dimension), useSimd);
        }
    }

    /// <summary>
    /// Managed SIMD fallback matching unmasked <see cref="TryScoreBlock(ReadOnlySpan{float}, ReadOnlySpan{float}, int, int, Span{float})"/>.
    /// </summary>
    public static void ScoreBlockManaged(
        ReadOnlySpan<float> vectors,
        ReadOnlySpan<float> query,
        int count,
        int dimension,
        Span<float> outScores)
    {
        bool useSimd = Vector.IsHardwareAccelerated && dimension >= Vector<float>.Count;
        ReadOnlySpan<float> querySlice = query.Slice(0, dimension);
        int offset = 0;
        for (int i = 0; i < count; i++, offset += dimension)
        {
            outScores[i] = SemanticMath.DotSpanUnchecked(querySlice, vectors.Slice(offset, dimension), useSimd);
        }
    }

    /// <summary>
    /// Scores `count` contiguous quantized `sbyte` vectors of length `dimension` against `query`
    /// using per-vector scales, skipping any row where `documents[i]` is out of bounds or
    /// `docAllowed[documents[i]] == 0` (writing <see cref="float.NegativeInfinity"/>).
    /// </summary>
    public static bool TryScoreBlockInt8(
        ReadOnlySpan<sbyte> vectors,
        ReadOnlySpan<float> vectorScales,
        ReadOnlySpan<sbyte> query,
        float queryScale,
        int count,
        int dimension,
        ReadOnlySpan<int> documents,
        ReadOnlySpan<byte> docAllowed,
        int docCount,
        Span<float> outScores)
    {
        if (!IsInt8ScoringAvailable || count < 0 || dimension < 0 || docCount < 0)
        {
            return false;
        }
        if (count == 0)
        {
            return true;
        }
        if (outScores.Length < count
            || documents.Length < count
            || docAllowed.Length < docCount
            || (dimension > 0 && (vectorScales.Length < count || query.Length < dimension || (long)count * dimension > vectors.Length)))
        {
            return false;
        }
        if (docCount == 0)
        {
            outScores.Slice(0, count).Fill(float.NegativeInfinity);
            return true;
        }

        int status = dimension == 0
            ? ScoreBlockInt8ZeroDimMaskedNative(
                IntPtr.Zero,
                queryScale,
                IntPtr.Zero,
                IntPtr.Zero,
                in MemoryMarshal.GetReference(documents),
                in MemoryMarshal.GetReference(docAllowed),
                (uint)docCount,
                (uint)count,
                0,
                ref MemoryMarshal.GetReference(outScores))
            : ScoreBlockInt8MaskedNative(
                in MemoryMarshal.GetReference(query),
                queryScale,
                in MemoryMarshal.GetReference(vectors),
                in MemoryMarshal.GetReference(vectorScales),
                in MemoryMarshal.GetReference(documents),
                in MemoryMarshal.GetReference(docAllowed),
                (uint)docCount,
                (uint)count,
                (uint)dimension,
                ref MemoryMarshal.GetReference(outScores));
        if (status != 0)
        {
            return false;
        }
        Interlocked.Increment(ref nativeScoredBlocks);
        Interlocked.Add(ref nativeScoredVectors, count);
        return true;
    }

    /// <summary>
    /// Scores `count` contiguous quantized `sbyte` vectors of length `dimension` against `query`
    /// without document masking. Returns false when native int8 scoring is unavailable.
    /// </summary>
    public static bool TryScoreBlockInt8(
        ReadOnlySpan<sbyte> vectors,
        ReadOnlySpan<float> vectorScales,
        ReadOnlySpan<sbyte> query,
        float queryScale,
        int count,
        int dimension,
        Span<float> outScores)
    {
        if (!IsInt8ScoringAvailable || count < 0 || dimension < 0)
        {
            return false;
        }
        if (count == 0)
        {
            return true;
        }
        if (outScores.Length < count
            || (dimension > 0 && (vectorScales.Length < count || query.Length < dimension || (long)count * dimension > vectors.Length)))
        {
            return false;
        }

        int status = dimension == 0
            ? ScoreBlockInt8ZeroDimUnmaskedNative(
                IntPtr.Zero,
                queryScale,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                0,
                (uint)count,
                0,
                ref MemoryMarshal.GetReference(outScores))
            : ScoreBlockInt8UnmaskedNative(
                in MemoryMarshal.GetReference(query),
                queryScale,
                in MemoryMarshal.GetReference(vectors),
                in MemoryMarshal.GetReference(vectorScales),
                IntPtr.Zero,
                IntPtr.Zero,
                0,
                (uint)count,
                (uint)dimension,
                ref MemoryMarshal.GetReference(outScores));
        if (status != 0)
        {
            return false;
        }
        Interlocked.Increment(ref nativeScoredBlocks);
        Interlocked.Add(ref nativeScoredVectors, count);
        return true;
    }

    /// <summary>
    /// Managed SIMD fallback matching <see cref="TryScoreBlockInt8(ReadOnlySpan{sbyte}, ReadOnlySpan{float}, ReadOnlySpan{sbyte}, float, int, int, ReadOnlySpan{int}, ReadOnlySpan{byte}, int, Span{float})"/>.
    /// </summary>
    public static void ScoreBlockInt8Managed(
        ReadOnlySpan<sbyte> vectors,
        ReadOnlySpan<float> vectorScales,
        ReadOnlySpan<sbyte> query,
        float queryScale,
        int count,
        int dimension,
        ReadOnlySpan<int> documents,
        ReadOnlySpan<byte> docAllowed,
        int docCount,
        Span<float> outScores)
    {
        if (dimension == 0)
        {
            for (int i = 0; i < count; i++)
            {
                int doc = documents[i];
                outScores[i] = (uint)doc < (uint)docCount && docAllowed[doc] != 0 ? 0.0f : float.NegativeInfinity;
            }
            return;
        }

        ReadOnlySpan<sbyte> querySlice = query.Slice(0, dimension);
        bool useSimd = Vector.IsHardwareAccelerated && dimension >= Vector<sbyte>.Count;
        int offset = 0;
        for (int i = 0; i < count; i++, offset += dimension)
        {
            int doc = documents[i];
            if ((uint)doc >= (uint)docCount || docAllowed[doc] == 0)
            {
                outScores[i] = float.NegativeInfinity;
                continue;
            }
            int dot = DotInt8Span(querySlice, vectors.Slice(offset, dimension), useSimd);
            outScores[i] = dot * queryScale * vectorScales[i];
        }
    }

    /// <summary>
    /// Managed SIMD fallback matching unmasked <see cref="TryScoreBlockInt8(ReadOnlySpan{sbyte}, ReadOnlySpan{float}, ReadOnlySpan{sbyte}, float, int, int, Span{float})"/>.
    /// </summary>
    public static void ScoreBlockInt8Managed(
        ReadOnlySpan<sbyte> vectors,
        ReadOnlySpan<float> vectorScales,
        ReadOnlySpan<sbyte> query,
        float queryScale,
        int count,
        int dimension,
        Span<float> outScores)
    {
        if (dimension == 0)
        {
            outScores.Slice(0, count).Clear();
            return;
        }

        ReadOnlySpan<sbyte> querySlice = query.Slice(0, dimension);
        bool useSimd = Vector.IsHardwareAccelerated && dimension >= Vector<sbyte>.Count;
        int offset = 0;
        for (int i = 0; i < count; i++, offset += dimension)
        {
            int dot = DotInt8Span(querySlice, vectors.Slice(offset, dimension), useSimd);
            outScores[i] = dot * queryScale * vectorScales[i];
        }
    }

    static int DotInt8Span(ReadOnlySpan<sbyte> a, ReadOnlySpan<sbyte> b, bool useSimd)
    {
        int i = 0;
        int sum = 0;
        if (useSimd)
        {
            int vecCount = Vector<sbyte>.Count;
            var acc0 = Vector<int>.Zero;
            var acc1 = Vector<int>.Zero;
            var acc2 = Vector<int>.Zero;
            var acc3 = Vector<int>.Zero;
            for (; i <= a.Length - vecCount; i += vecCount)
            {
                Vector.Widen(new Vector<sbyte>(a.Slice(i)), out Vector<short> al, out Vector<short> ah);
                Vector.Widen(new Vector<sbyte>(b.Slice(i)), out Vector<short> bl, out Vector<short> bh);
                Vector.Widen(al, out Vector<int> al0, out Vector<int> al1);
                Vector.Widen(bl, out Vector<int> bl0, out Vector<int> bl1);
                Vector.Widen(ah, out Vector<int> ah0, out Vector<int> ah1);
                Vector.Widen(bh, out Vector<int> bh0, out Vector<int> bh1);
                acc0 += al0 * bl0;
                acc1 += al1 * bl1;
                acc2 += ah0 * bh0;
                acc3 += ah1 * bh1;
            }
            sum = Vector.Sum((acc0 + acc1) + (acc2 + acc3));
        }
        for (; i < a.Length; i++)
        {
            sum += a[i] * b[i];
        }
        return sum;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_identity_abi_version", CallingConvention = CallingConvention.Cdecl)]
    static extern uint AbiVersion();

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_scoring_simd_level", CallingConvention = CallingConvention.Cdecl)]
    static extern uint GetScoringSimdLevel();

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_score_block_f32", CallingConvention = CallingConvention.Cdecl)]
    static extern int ScoreBlockMaskedNative(
        in float vectors,
        in float query,
        uint count,
        uint dim,
        in int documents,
        in byte docAllowed,
        uint docCount,
        ref float outScores);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_score_block_f32", CallingConvention = CallingConvention.Cdecl)]
    static extern int ScoreBlockUnmaskedNative(
        in float vectors,
        in float query,
        uint count,
        uint dim,
        IntPtr documents,
        IntPtr docAllowed,
        uint docCount,
        ref float outScores);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_score_block_i8", CallingConvention = CallingConvention.Cdecl)]
    static extern int ScoreBlockInt8MaskedNative(
        in sbyte query,
        float queryScale,
        in sbyte vectors,
        in float vectorScales,
        in int documents,
        in byte docAllowed,
        uint docCount,
        uint rowCount,
        uint dim,
        ref float outScores);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_score_block_i8", CallingConvention = CallingConvention.Cdecl)]
    static extern int ScoreBlockInt8UnmaskedNative(
        in sbyte query,
        float queryScale,
        in sbyte vectors,
        in float vectorScales,
        IntPtr documents,
        IntPtr docAllowed,
        uint docCount,
        uint rowCount,
        uint dim,
        ref float outScores);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_score_block_i8", CallingConvention = CallingConvention.Cdecl)]
    static extern int ScoreBlockInt8ZeroDimMaskedNative(
        IntPtr query,
        float queryScale,
        IntPtr vectors,
        IntPtr vectorScales,
        in int documents,
        in byte docAllowed,
        uint docCount,
        uint rowCount,
        uint dim,
        ref float outScores);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_score_block_i8", CallingConvention = CallingConvention.Cdecl)]
    static extern int ScoreBlockInt8ZeroDimUnmaskedNative(
        IntPtr query,
        float queryScale,
        IntPtr vectors,
        IntPtr vectorScales,
        IntPtr documents,
        IntPtr docAllowed,
        uint docCount,
        uint rowCount,
        uint dim,
        ref float outScores);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_rms_f32", CallingConvention = CallingConvention.Cdecl)]
    static extern int ComputeRmsNative(
        in float samples,
        uint count,
        out float outRms);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_lens_warp14", CallingConvention = CallingConvention.Cdecl)]
    static extern void LensWarp14Native(
        IntPtr source,
        ref int destination,
        int width,
        int height,
        double gain);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_lens_render6", CallingConvention = CallingConvention.Cdecl)]
    static extern void LensRender6Native(
        in int source,
        ref int output,
        in int field,
        nuint width,
        nuint height,
        int blend,
        int dispersion);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_lens_offsets7", CallingConvention = CallingConvention.Cdecl)]
    static extern void LensOffsets7Native(
        in int field,
        ref int offsets,
        nuint width,
        nuint height,
        int spread);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_lens_steady7", CallingConvention = CallingConvention.Cdecl)]
    static extern void LensSteady7Native(
        in int source,
        ref int output,
        in int field,
        in int offsets,
        nuint width,
        nuint height,
        int prism);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_lens_steady7", CallingConvention = CallingConvention.Cdecl)]
    static extern void LensSteady7NoOffsetsNative(
        in int source,
        ref int output,
        in int field,
        IntPtr offsets,
        nuint width,
        nuint height,
        int prism);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_lens_tile_map9", CallingConvention = CallingConvention.Cdecl)]
    static extern void LensTileMap9Native(
        in int field,
        in int offsets,
        ref int table,
        nuint width,
        nuint height,
        nuint stride);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_lens_tile11", CallingConvention = CallingConvention.Cdecl)]
    static extern void LensTile11Native(
        in int source,
        ref int output,
        in int field,
        in int table,
        nuint len,
        nuint capacity,
        nuint start,
        nuint stride,
        int prism,
        nuint width);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_lens_tile11", CallingConvention = CallingConvention.Cdecl)]
    static extern void LensTile11DirectNative(
        in int source,
        IntPtr output,
        in int field,
        in int table,
        nuint len,
        nuint capacity,
        nuint start,
        nuint stride,
        int prism,
        nuint width);
}
