using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

[assembly: InternalsVisibleTo("Scout.Hash.Checks")]

namespace Scout.Core;

/// <summary>
/// Unified XXH3-128 hashing using SIMD kernels in <c>scout_identity.dll</c> with a
/// bit-for-bit identical managed XXH3-128 fallback so native and portable builds emit
/// the exact same internal change/dedup keys. External security proofs keep SHA-256.
/// </summary>
internal static class NativeHashing
{
    static readonly Lazy<bool> available = new(Detect);

    public static bool IsNativeAvailable => available.Value;

    static bool Detect()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            Span<byte> scratch16 = stackalloc byte[16];
            return XxHash128Native(ref Unsafe.NullRef<byte>(), 0, ref MemoryMarshal.GetReference(scratch16)) == 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    }

    public static bool TryXxHash128(ReadOnlySpan<byte> data, Span<byte> destination16)
    {
        if (destination16.Length < 16)
        {
            throw new ArgumentException("Destination buffer must be at least 16 bytes.", nameof(destination16));
        }
        if (!available.Value) return false;

        ref byte src = ref (data.IsEmpty ? ref Unsafe.NullRef<byte>() : ref MemoryMarshal.GetReference(data));
        return XxHash128Native(ref src, (nuint)data.Length, ref MemoryMarshal.GetReference(destination16)) == 0;
    }

    public static void ComputeXxHash128(ReadOnlySpan<byte> data, Span<byte> destination16)
    {
        if (destination16.Length < 16)
        {
            throw new ArgumentException("Destination buffer must be at least 16 bytes.", nameof(destination16));
        }
        if (TryXxHash128(data, destination16))
        {
            return;
        }
        ManagedXxHash128(data, destination16);
    }

    /// <summary>
    /// Canonical 128-bit XXH3 digest over UTF-16 LE code units (<c>xxh3:...</c>) for internal
    /// change/dedup keys (never for cryptographic contracts). Produces identical keys with and
    /// without <c>scout_identity.dll</c>.
    /// </summary>
    public static string BodyDigest128(string body)
    {
        Span<byte> digest = stackalloc byte[16];
        if (BitConverter.IsLittleEndian)
        {
            ComputeXxHash128(MemoryMarshal.AsBytes(body.AsSpan()), digest);
            return "xxh3:" + Convert.ToHexString(digest);
        }

        int byteCount = Encoding.Unicode.GetByteCount(body);
        byte[]? rented = byteCount > 512 ? ArrayPool<byte>.Shared.Rent(byteCount) : null;
        try
        {
            Span<byte> utf16Le = rented is not null ? rented.AsSpan(0, byteCount) : stackalloc byte[512];
            int written = Encoding.Unicode.GetBytes(body.AsSpan(), utf16Le);
            ComputeXxHash128(utf16Le[..written], digest);
            return "xxh3:" + Convert.ToHexString(digest);
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    // =========================================================================
    // Bit-for-bit XXH3-128 managed fallback (matches native/scout_identity)
    // =========================================================================

    const ulong Prime32_1 = 0x9E3779B1UL;
    const ulong Prime32_2 = 0x85EBCA77UL;
    const ulong Prime32_3 = 0xC2B2AE3DUL;
    const ulong Prime64_1 = 0x9E3779B185EBCA87UL;
    const ulong Prime64_2 = 0xC2B2AE3D27D4EB4FUL;
    const ulong Prime64_3 = 0x165667B19E3779F9UL;
    const ulong Prime64_4 = 0x85EBCA77C2B2AE63UL;
    const ulong Prime64_5 = 0x27D4EB2F165667C5UL;
    const ulong PrimeMx1 = 0x165667919E3779F9UL;
    const ulong PrimeMx2 = 0x9FB21C651E98DF25UL;

    static ReadOnlySpan<byte> DefaultSecret =>
    [
        0xb8, 0xfe, 0x6c, 0x39, 0x23, 0xa4, 0x4b, 0xbe, 0x7c, 0x01, 0x81, 0x2c, 0xf7, 0x21, 0xad, 0x1c,
        0xde, 0xd4, 0x6d, 0xe9, 0x83, 0x90, 0x97, 0xdb, 0x72, 0x40, 0xa4, 0xa4, 0xb7, 0xb3, 0x67, 0x1f,
        0xcb, 0x79, 0xe6, 0x4e, 0xcc, 0xc0, 0xe5, 0x78, 0x82, 0x5a, 0xd0, 0x7d, 0xcc, 0xff, 0x72, 0x21,
        0xb8, 0x08, 0x46, 0x74, 0xf7, 0x43, 0x24, 0x8e, 0xe0, 0x35, 0x90, 0xe6, 0x81, 0x3a, 0x26, 0x4c,
        0x3c, 0x28, 0x52, 0xbb, 0x91, 0xc3, 0x00, 0xcb, 0x88, 0xd0, 0x65, 0x8b, 0x1b, 0x53, 0x2e, 0xa3,
        0x71, 0x64, 0x48, 0x97, 0xa2, 0x0d, 0xf9, 0x4e, 0x38, 0x19, 0xef, 0x46, 0xa9, 0xde, 0xac, 0xd8,
        0xa8, 0xfa, 0x76, 0x3f, 0xe3, 0x9c, 0x34, 0x3f, 0xf9, 0xdc, 0xbb, 0xc7, 0xc7, 0x0b, 0x4f, 0x1d,
        0x8a, 0x51, 0xe0, 0x4b, 0xcd, 0xb4, 0x59, 0x31, 0xc8, 0x9f, 0x7e, 0xc9, 0xd9, 0x78, 0x73, 0x64,
        0xea, 0xc5, 0xac, 0x83, 0x34, 0xd3, 0xeb, 0xc3, 0xc5, 0x81, 0xa0, 0xff, 0xfa, 0x13, 0x63, 0xeb,
        0x17, 0x0d, 0xdd, 0x51, 0xb7, 0xf0, 0xda, 0x49, 0xd3, 0x16, 0x55, 0x26, 0x29, 0xd4, 0x68, 0x9e,
        0x2b, 0x16, 0xbe, 0x58, 0x7d, 0x47, 0xa1, 0xfc, 0x8f, 0xf8, 0xb8, 0xd1, 0x7a, 0xd0, 0x31, 0xce,
        0x45, 0xcb, 0x3a, 0x8f, 0x95, 0x16, 0x04, 0x28, 0xaf, 0xd7, 0xfb, 0xca, 0xbb, 0x4b, 0x40, 0x7e,
    ];

    internal static void ManagedXxHash128(ReadOnlySpan<byte> input, Span<byte> destination16)
    {
        var (low, high) = input.Length switch
        {
            0 => Xxh3_128_0(),
            <= 3 => Xxh3_128_1to3(input),
            <= 8 => Xxh3_128_4to8(input),
            <= 16 => Xxh3_128_9to16(input),
            <= 128 => Xxh3_128_17to128(input),
            <= 240 => Xxh3_128_129to240(input),
            _ => Xxh3_128_Long(input),
        };
        BinaryPrimitives.WriteUInt64LittleEndian(destination16, low);
        BinaryPrimitives.WriteUInt64LittleEndian(destination16.Slice(8, 8), high);
    }

    static ulong Avalanche(ulong x)
    {
        x ^= x >> 37;
        x *= PrimeMx1;
        x ^= x >> 32;
        return x;
    }

    static ulong Xxh64Avalanche(ulong x)
    {
        x ^= x >> 33;
        x *= Prime64_2;
        x ^= x >> 29;
        x *= Prime64_3;
        x ^= x >> 32;
        return x;
    }

    static ulong MulFold(ulong a, ulong b)
    {
        ulong hi = Math.BigMul(a, b, out ulong lo);
        return lo ^ hi;
    }

    static ulong Mix16B(ReadOnlySpan<byte> input, int inputOff, int secretOff)
    {
        ulong i0 = BinaryPrimitives.ReadUInt64LittleEndian(input.Slice(inputOff, 8));
        ulong i1 = BinaryPrimitives.ReadUInt64LittleEndian(input.Slice(inputOff + 8, 8));
        ulong s0 = BinaryPrimitives.ReadUInt64LittleEndian(DefaultSecret.Slice(secretOff, 8));
        ulong s1 = BinaryPrimitives.ReadUInt64LittleEndian(DefaultSecret.Slice(secretOff + 8, 8));
        return MulFold(i0 ^ s0, i1 ^ s1);
    }

    static void Mix32B(ref ulong acc0, ref ulong acc1, ReadOnlySpan<byte> input, int off1, int off2, int secOff)
    {
        ulong i1_0 = BinaryPrimitives.ReadUInt64LittleEndian(input.Slice(off1, 8));
        ulong i1_1 = BinaryPrimitives.ReadUInt64LittleEndian(input.Slice(off1 + 8, 8));
        ulong i2_0 = BinaryPrimitives.ReadUInt64LittleEndian(input.Slice(off2, 8));
        ulong i2_1 = BinaryPrimitives.ReadUInt64LittleEndian(input.Slice(off2 + 8, 8));
        acc0 += Mix16B(input, off1, secOff);
        acc1 += Mix16B(input, off2, secOff + 16);
        acc0 ^= i2_0 + i2_1;
        acc1 ^= i1_0 + i1_1;
    }

    static (ulong Low, ulong High) FinalizeMedium(ulong acc0, ulong acc1, ulong len)
    {
        ulong low = acc0 + acc1;
        ulong high = (acc0 * Prime64_1) + (acc1 * Prime64_4) + (len * Prime64_2);
        return (Avalanche(low), 0UL - Avalanche(high));
    }

    static (ulong Low, ulong High) Xxh3_128_0()
    {
        ulong s0 = BinaryPrimitives.ReadUInt64LittleEndian(DefaultSecret.Slice(64, 8));
        ulong s1 = BinaryPrimitives.ReadUInt64LittleEndian(DefaultSecret.Slice(72, 8));
        ulong s2 = BinaryPrimitives.ReadUInt64LittleEndian(DefaultSecret.Slice(80, 8));
        ulong s3 = BinaryPrimitives.ReadUInt64LittleEndian(DefaultSecret.Slice(88, 8));
        return (Xxh64Avalanche(s0 ^ s1), Xxh64Avalanche(s2 ^ s3));
    }

    static (ulong Low, ulong High) Xxh3_128_1to3(ReadOnlySpan<byte> input)
    {
        uint c1 = input[0];
        uint c2 = input[input.Length >> 1];
        uint c3 = input[^1];
        uint combined = c3 | ((uint)input.Length << 8) | (c1 << 16) | (c2 << 24);
        uint s0 = BinaryPrimitives.ReadUInt32LittleEndian(DefaultSecret.Slice(0, 4));
        uint s1 = BinaryPrimitives.ReadUInt32LittleEndian(DefaultSecret.Slice(4, 4));
        uint s2 = BinaryPrimitives.ReadUInt32LittleEndian(DefaultSecret.Slice(8, 4));
        uint s3 = BinaryPrimitives.ReadUInt32LittleEndian(DefaultSecret.Slice(12, 4));
        ulong low = (s0 ^ s1) ^ combined;
        ulong high = (s2 ^ s3) ^ BitOperations.RotateLeft(BinaryPrimitives.ReverseEndianness(combined), 13);
        return (Xxh64Avalanche(low), Xxh64Avalanche(high));
    }

    static (ulong Low, ulong High) Xxh3_128_4to8(ReadOnlySpan<byte> input)
    {
        ulong first = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(0, 4));
        ulong last = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(input.Length - 4, 4));
        ulong combined = first | (last << 32);
        ulong s0 = BinaryPrimitives.ReadUInt64LittleEndian(DefaultSecret.Slice(16, 8));
        ulong s1 = BinaryPrimitives.ReadUInt64LittleEndian(DefaultSecret.Slice(24, 8));
        ulong lhs = (s0 ^ s1) ^ combined;
        ulong rhs = Prime64_1 + ((ulong)input.Length << 2);
        ulong high = Math.BigMul(lhs, rhs, out ulong low);
        high += low << 1;
        low ^= high >> 3;
        low ^= low >> 35;
        low *= PrimeMx2;
        low ^= low >> 28;
        return (low, Avalanche(high));
    }

    static (ulong Low, ulong High) Xxh3_128_9to16(ReadOnlySpan<byte> input)
    {
        ulong first = BinaryPrimitives.ReadUInt64LittleEndian(input.Slice(0, 8));
        ulong last = BinaryPrimitives.ReadUInt64LittleEndian(input.Slice(input.Length - 8, 8));
        ulong s0 = BinaryPrimitives.ReadUInt64LittleEndian(DefaultSecret.Slice(32, 8));
        ulong s1 = BinaryPrimitives.ReadUInt64LittleEndian(DefaultSecret.Slice(40, 8));
        ulong s2 = BinaryPrimitives.ReadUInt64LittleEndian(DefaultSecret.Slice(48, 8));
        ulong s3 = BinaryPrimitives.ReadUInt64LittleEndian(DefaultSecret.Slice(56, 8));
        ulong val1 = (s0 ^ s1) ^ first ^ last;
        ulong val2 = (s2 ^ s3) ^ last;
        ulong mulHi = Math.BigMul(val1, Prime64_1, out ulong mulLo);
        ulong low = mulLo + ((ulong)(input.Length - 1) << 54);
        ulong high = mulHi + ((val2 >> 32) << 32) + ((ulong)(uint)val2 * Prime32_2);
        low ^= BinaryPrimitives.ReverseEndianness(high);
        UInt128 combined = new UInt128(high, low) * Prime64_2;
        return (Avalanche((ulong)combined), Avalanche((ulong)(combined >> 64)));
    }

    static (ulong Low, ulong High) Xxh3_128_17to128(ReadOnlySpan<byte> input)
    {
        int len = input.Length;
        ulong acc0 = (ulong)len * Prime64_1, acc1 = 0;
        if (len > 32)
        {
            if (len > 64)
            {
                if (len > 96) Mix32B(ref acc0, ref acc1, input, 48, len - 64, 96);
                Mix32B(ref acc0, ref acc1, input, 32, len - 48, 64);
            }
            Mix32B(ref acc0, ref acc1, input, 16, len - 32, 32);
        }
        Mix32B(ref acc0, ref acc1, input, 0, len - 16, 0);
        return FinalizeMedium(acc0, acc1, (ulong)len);
    }

    static (ulong Low, ulong High) Xxh3_128_129to240(ReadOnlySpan<byte> input)
    {
        int len = input.Length;
        ulong acc0 = (ulong)len * Prime64_1, acc1 = 0;
        for (int i = 0; i < 4; i++)
            Mix32B(ref acc0, ref acc1, input, i * 32, i * 32 + 16, i * 32);
        acc0 = Avalanche(acc0);
        acc1 = Avalanche(acc1);
        int nbRounds = len / 32;
        for (int j = 4; j < nbRounds; j++)
            Mix32B(ref acc0, ref acc1, input, j * 32, j * 32 + 16, (j - 4) * 32 + 3);
        Mix32B(ref acc0, ref acc1, input, len - 16, len - 32, 103);
        return FinalizeMedium(acc0, acc1, (ulong)len);
    }

    static void Accumulate512(Span<ulong> acc, ReadOnlySpan<byte> stripe, ReadOnlySpan<byte> secret)
    {
        for (int i = 0; i < 8; i++)
        {
            ulong dataVal = BinaryPrimitives.ReadUInt64LittleEndian(stripe.Slice(i * 8, 8));
            ulong dataKey = dataVal ^ BinaryPrimitives.ReadUInt64LittleEndian(secret.Slice(i * 8, 8));
            acc[i ^ 1] += dataVal;
            acc[i] += (ulong)(uint)dataKey * (dataKey >> 32);
        }
    }

    static void ScrambleAcc(Span<ulong> acc)
    {
        for (int i = 0; i < 8; i++)
        {
            ulong key64 = BinaryPrimitives.ReadUInt64LittleEndian(DefaultSecret.Slice(128 + i * 8, 8));
            ulong a = acc[i];
            a ^= a >> 47;
            a ^= key64;
            acc[i] = a * Prime32_1;
        }
    }

    static ulong MergeAccs(ReadOnlySpan<ulong> acc, int secretOff, ulong init)
    {
        ulong result = init;
        for (int i = 0; i < 4; i++)
        {
            ulong sa = BinaryPrimitives.ReadUInt64LittleEndian(DefaultSecret.Slice(secretOff + i * 16, 8));
            ulong sb = BinaryPrimitives.ReadUInt64LittleEndian(DefaultSecret.Slice(secretOff + i * 16 + 8, 8));
            result += MulFold(acc[i * 2] ^ sa, acc[i * 2 + 1] ^ sb);
        }
        return Avalanche(result);
    }

    static (ulong Low, ulong High) Xxh3_128_Long(ReadOnlySpan<byte> input)
    {
        Span<ulong> acc = [Prime32_3, Prime64_1, Prime64_2, Prime64_3, Prime64_4, Prime32_2, Prime64_5, Prime32_1];
        ReadOnlySpan<byte> secret = DefaultSecret;
        const int StripesPerBlock = (192 - 64) / 8; // 16
        const int BlockLen = 64 * StripesPerBlock; // 1024
        int nbBlocks = (input.Length - 1) / BlockLen;

        for (int b = 0; b < nbBlocks; b++)
        {
            int blockStart = b * BlockLen;
            for (int n = 0; n < StripesPerBlock; n++)
                Accumulate512(acc, input.Slice(blockStart + n * 64, 64), secret.Slice(n * 8, 64));
            ScrambleAcc(acc);
        }

        int lastBlockStart = nbBlocks * BlockLen;
        int nbStripes = (input.Length - lastBlockStart - 1) / 64;
        for (int n = 0; n < nbStripes; n++)
            Accumulate512(acc, input.Slice(lastBlockStart + n * 64, 64), secret.Slice(n * 8, 64));

        Accumulate512(acc, input.Slice(input.Length - 64, 64), secret.Slice(192 - 71, 64));
        ulong len64 = (ulong)input.Length;
        ulong low = MergeAccs(acc, 11, len64 * Prime64_1);
        ulong high = MergeAccs(acc, 192 - 75, ~(len64 * Prime64_2));
        return (low, high);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_xxh3_128_hash", CallingConvention = CallingConvention.Cdecl)]
    static extern int XxHash128Native(ref byte data, nuint len, ref byte out16);
}
