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
    static long nativeScoredBlocks;
    static long nativeScoredVectors;

    /// <summary>True when scout_score_block_f32 is loaded and verified for dispatch.</summary>
    public static bool IsScoringAvailable => simdLevel.Value >= 0;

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
}
