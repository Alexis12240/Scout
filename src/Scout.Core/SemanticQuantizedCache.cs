using System.Buffers;
using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Scout.Core;

internal sealed class SemanticQuantizedCache
{
    static readonly byte[] HeaderMagic = "SCOUTSQ8"u8.ToArray();
    static readonly byte[] TrailerMagic = "SQ8END01"u8.ToArray();
    const int FormatVersion = 1;
    const int FixedHeaderBytes = 8 + 4 + 4 + 4 + 4 + 8 * 7 + 4 + 4; // 88 bytes

    internal sealed record Header(
        string CachePath,
        string Identity,
        long Revision,
        string Profile,
        int Dimension,
        int DocCount,
        int VectorCount,
        long DocsOffset,
        long VectorsOffset,
        long DocIndicesOffset,
        long OrdinalsOffset,
        long ScalesOffset,
        long TotalFileBytes)
    {
        internal DocumentMeta[]? CachedDocuments;

        internal DocumentMeta[] GetOrReadDocuments(MemoryMappedFile mmf, CancellationToken token)
        {
            var cached = Volatile.Read(ref CachedDocuments);
            if (cached is not null)
            {
                return cached;
            }
            var loaded = ReadDocuments(mmf, this, token);
            Volatile.Write(ref CachedDocuments, loaded);
            return loaded;
        }
    }

    internal sealed record DocumentMeta(string Path, string Root);

    internal sealed class ScanAccumulator(byte[] hasScore, float[] bestScore, int[] bestOrdinal)
    {
        public readonly byte[] HasScore = hasScore;
        public readonly float[] BestScore = bestScore;
        public readonly int[] BestOrdinal = bestOrdinal;
        public int MinDoc = int.MaxValue;
        public int MaxDoc = -1;
    }

    public static string GetCachePath(string databasePath) => databasePath + ".sq8.cache";

    public static float QuantizeVector(ReadOnlySpan<float> source, Span<sbyte> destination)
    {
        float maxAbs = 0f;
        int i = 0;
        if (Vector.IsHardwareAccelerated && source.Length >= Vector<float>.Count)
        {
            var maxVec = Vector<float>.Zero;
            int vecCount = Vector<float>.Count;
            for (; i <= source.Length - vecCount; i += vecCount)
            {
                maxVec = Vector.Max(maxVec, Vector.Abs(new Vector<float>(source.Slice(i))));
            }
            for (int lane = 0; lane < vecCount; lane++)
            {
                float v = maxVec[lane];
                if (!float.IsFinite(v))
                {
                    destination.Clear();
                    return 0f;
                }
                if (v > maxAbs)
                {
                    maxAbs = v;
                }
            }
        }
        for (; i < source.Length; i++)
        {
            float v = MathF.Abs(source[i]);
            if (!float.IsFinite(v))
            {
                destination.Clear();
                return 0f;
            }
            if (v > maxAbs)
            {
                maxAbs = v;
            }
        }

        if (maxAbs <= 0f)
        {
            destination.Clear();
            return 0f;
        }

        float scale = maxAbs / 127.0f;
        float invScale = 127.0f / maxAbs;
        int j = 0;
        if (Vector.IsHardwareAccelerated && source.Length >= Vector<float>.Count)
        {
            int vecCount = Vector<float>.Count;
            var invVec = new Vector<float>(invScale);
            var halfPos = new Vector<float>(0.5f);
            var halfNeg = new Vector<float>(-0.5f);
            var zero = Vector<float>.Zero;
            var minClamp = new Vector<float>(-127.0f);
            var maxClamp = new Vector<float>(127.0f);
            for (; j <= source.Length - vecCount; j += vecCount)
            {
                var scaled = new Vector<float>(source.Slice(j)) * invVec;
                var clamped = Vector.Min(maxClamp, Vector.Max(minClamp, scaled));
                var bias = Vector.ConditionalSelect(Vector.GreaterThanOrEqual(clamped, zero), halfPos, halfNeg);
                var rounded = Vector.ConvertToInt32(clamped + bias);
                for (int lane = 0; lane < vecCount; lane++)
                {
                    destination[j + lane] = (sbyte)Math.Clamp(rounded[lane], -127, 127);
                }
            }
        }
        for (; j < source.Length; j++)
        {
            int q = (int)MathF.Round(source[j] * invScale);
            destination[j] = (sbyte)Math.Clamp(q, -127, 127);
        }
        return scale;
    }

    public static Header? TryOpenExisting(
        string cachePath,
        string identity,
        long revision,
        string profile,
        int dimension,
        bool allowOlderRevision = false)
    {
        try
        {
            var info = new FileInfo(cachePath);
            if (!info.Exists || info.Length < FixedHeaderBytes + TrailerMagic.Length)
            {
                return null;
            }

            using var fs = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length != info.Length)
            {
                return null;
            }

            Span<byte> fixedHeader = stackalloc byte[FixedHeaderBytes];
            if (!TryReadExact(fs, fixedHeader))
            {
                return null;
            }
            if (!fixedHeader[..8].SequenceEqual(HeaderMagic))
            {
                return null;
            }

            int offset = 8;
            int version = ReadInt32(fixedHeader, ref offset);
            int fileDim = ReadInt32(fixedHeader, ref offset);
            int docCount = ReadInt32(fixedHeader, ref offset);
            int vectorCount = ReadInt32(fixedHeader, ref offset);
            long fileRevision = ReadInt64(fixedHeader, ref offset);
            long docsOffset = ReadInt64(fixedHeader, ref offset);
            long vectorsOffset = ReadInt64(fixedHeader, ref offset);
            long docIndicesOffset = ReadInt64(fixedHeader, ref offset);
            long ordinalsOffset = ReadInt64(fixedHeader, ref offset);
            long scalesOffset = ReadInt64(fixedHeader, ref offset);
            long totalBytes = ReadInt64(fixedHeader, ref offset);
            int idLen = ReadInt32(fixedHeader, ref offset);
            int profLen = ReadInt32(fixedHeader, ref offset);

            bool revisionValid = allowOlderRevision
                ? (fileRevision >= 0 && fileRevision <= revision)
                : fileRevision == revision;

            if (version != FormatVersion
                || fileDim != dimension
                || !revisionValid
                || docCount < 0
                || vectorCount < 0
                || totalBytes != fs.Length
                || idLen < 0 || idLen > 4096
                || profLen < 0 || profLen > 4096
                || docsOffset < FixedHeaderBytes + idLen + profLen
                || vectorsOffset < docsOffset
                || docIndicesOffset < vectorsOffset + (long)vectorCount * dimension
                || ordinalsOffset < docIndicesOffset + (long)vectorCount * sizeof(int)
                || scalesOffset < ordinalsOffset + (long)vectorCount * sizeof(int)
                || totalBytes < scalesOffset + (long)vectorCount * sizeof(float) + TrailerMagic.Length)
            {
                return null;
            }

            byte[] strBuf = ArrayPool<byte>.Shared.Rent(idLen + profLen);
            try
            {
                if (!TryReadExact(fs, strBuf.AsSpan(0, idLen + profLen)))
                {
                    return null;
                }
                string fileIdentity = Encoding.UTF8.GetString(strBuf, 0, idLen);
                string fileProfile = Encoding.UTF8.GetString(strBuf, idLen, profLen);
                if (!string.Equals(fileIdentity, identity, StringComparison.Ordinal)
                    || !string.Equals(fileProfile, profile, StringComparison.Ordinal))
                {
                    return null;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(strBuf);
            }

            fs.Seek(totalBytes - TrailerMagic.Length, SeekOrigin.Begin);
            Span<byte> trailer = stackalloc byte[TrailerMagic.Length];
            if (!TryReadExact(fs, trailer) || !trailer.SequenceEqual(TrailerMagic))
            {
                return null;
            }

            return new Header(
                cachePath,
                identity,
                fileRevision,
                profile,
                dimension,
                docCount,
                vectorCount,
                docsOffset,
                vectorsOffset,
                docIndicesOffset,
                ordinalsOffset,
                scalesOffset,
                totalBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static Header? TryBuild(
        SqliteConnection db,
        SqliteTransaction transaction,
        string cachePath,
        string identity,
        long revision,
        string profile,
        int dimension,
        int expectedDocCount,
        long expectedVectorCount,
        CancellationToken token)
    {
        if (expectedDocCount <= 0 || expectedVectorCount <= 0 || expectedVectorCount > int.MaxValue || dimension <= 0)
        {
            return null;
        }

        string tempPath = $"{cachePath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            using var cancel = token.Register(command.Cancel);

            var docs = new DocumentMeta[expectedDocCount];
            var index = new Dictionary<string, int>(expectedDocCount, StringComparer.Ordinal);
            Dictionary<string, int>? aliases = null;

            command.CommandText = "SELECT path, root FROM semantic_documents WHERE profile=$profile";
            command.Parameters.AddWithValue("$profile", profile);
            int docCount = 0;
            using (var rows = command.ExecuteReader())
            {
                while (rows.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (docCount >= docs.Length)
                    {
                        Array.Resize(ref docs, Math.Max(docs.Length * 2, docCount + 1));
                    }
                    string path = rows.GetString(0);
                    string root = rows.GetString(1);
                    docs[docCount] = new DocumentMeta(path, root);
                    index[path] = docCount;
                    docCount++;
                }
            }
            if (docCount == 0)
            {
                return null;
            }

            byte[] identityBytes = Encoding.UTF8.GetBytes(identity);
            byte[] profileBytes = Encoding.UTF8.GetBytes(profile);
            long docsOffset = Align16(FixedHeaderBytes + identityBytes.Length + profileBytes.Length);

            int maxRows = (int)expectedVectorCount;
            var docIndices = new int[maxRows];
            var ordinals = new int[maxRows];
            var scales = new float[maxRows];

            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 65536))
            {
                // Reserve header space; patched before closing.
                fs.SetLength(docsOffset);
                fs.Seek(docsOffset, SeekOrigin.Begin);

                WriteDocumentsSection(fs, docs, docCount, token);

                long vectorsOffset = Align16(fs.Position);
                WritePadding(fs, vectorsOffset - fs.Position);

                command.CommandText = "SELECT c.path, c.ordinal, c.vector FROM semantic_documents d JOIN semantic_chunks c ON c.path COLLATE NOCASE = d.path WHERE d.profile=$profile AND length(c.vector)=$bytes";
                command.Parameters.AddWithValue("$bytes", checked(dimension * sizeof(float)));

                int expectedBytes = checked(dimension * sizeof(float));
                var quantizedBuf = new sbyte[dimension];
                var quantizedBytes = MemoryMarshal.AsBytes(quantizedBuf.AsSpan());
                int actualRows = 0;

                using (var rows = command.ExecuteReader())
                {
                    while (rows.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        string path = rows.GetString(0);
                        if (!index.TryGetValue(path, out int docIdx))
                        {
                            aliases ??= BuildAsciiAliasMap(index);
                            if (!aliases.TryGetValue(path, out docIdx))
                            {
                                continue;
                            }
                        }

                        var rawBytes = (byte[])rows.GetValue(2);
                        if (rawBytes.Length != expectedBytes)
                        {
                            continue;
                        }

                        if (actualRows >= docIndices.Length)
                        {
                            int nextCap = Math.Max(docIndices.Length * 2, actualRows + 1);
                            Array.Resize(ref docIndices, nextCap);
                            Array.Resize(ref ordinals, nextCap);
                            Array.Resize(ref scales, nextCap);
                        }

                        var vecSpan = MemoryMarshal.Cast<byte, float>(rawBytes.AsSpan());
                        float scale = QuantizeVector(vecSpan, quantizedBuf);
                        docIndices[actualRows] = docIdx;
                        ordinals[actualRows] = rows.GetInt32(1);
                        scales[actualRows] = scale;
                        fs.Write(quantizedBytes);
                        actualRows++;
                    }
                }

                long docIndicesOffset = Align16(fs.Position);
                WritePadding(fs, docIndicesOffset - fs.Position);
                fs.Write(MemoryMarshal.AsBytes(docIndices.AsSpan(0, actualRows)));

                long ordinalsOffset = fs.Position;
                fs.Write(MemoryMarshal.AsBytes(ordinals.AsSpan(0, actualRows)));

                long scalesOffset = fs.Position;
                fs.Write(MemoryMarshal.AsBytes(scales.AsSpan(0, actualRows)));

                fs.Write(TrailerMagic);
                long totalBytes = fs.Position;

                // Patch header at offset 0.
                fs.Seek(0, SeekOrigin.Begin);
                Span<byte> headerBuf = stackalloc byte[FixedHeaderBytes];
                HeaderMagic.CopyTo(headerBuf);
                int pos = 8;
                WriteInt32(headerBuf, ref pos, FormatVersion);
                WriteInt32(headerBuf, ref pos, dimension);
                WriteInt32(headerBuf, ref pos, docCount);
                WriteInt32(headerBuf, ref pos, actualRows);
                WriteInt64(headerBuf, ref pos, revision);
                WriteInt64(headerBuf, ref pos, docsOffset);
                WriteInt64(headerBuf, ref pos, vectorsOffset);
                WriteInt64(headerBuf, ref pos, docIndicesOffset);
                WriteInt64(headerBuf, ref pos, ordinalsOffset);
                WriteInt64(headerBuf, ref pos, scalesOffset);
                WriteInt64(headerBuf, ref pos, totalBytes);
                WriteInt32(headerBuf, ref pos, identityBytes.Length);
                WriteInt32(headerBuf, ref pos, profileBytes.Length);
                fs.Write(headerBuf);
                fs.Write(identityBytes);
                fs.Write(profileBytes);
                fs.Flush();

                var built = new Header(
                    cachePath,
                    identity,
                    revision,
                    profile,
                    dimension,
                    docCount,
                    actualRows,
                    docsOffset,
                    vectorsOffset,
                    docIndicesOffset,
                    ordinalsOffset,
                    scalesOffset,
                    totalBytes)
                {
                    CachedDocuments = docCount == docs.Length ? docs : docs[..docCount]
                };

                fs.Dispose();
                File.Move(tempPath, cachePath, overwrite: true);
                return built;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CleanupTemp(tempPath);
            return null;
        }
        catch
        {
            CleanupTemp(tempPath);
            throw;
        }
    }

    public static DocumentMeta[] ReadDocuments(MemoryMappedFile mmf, Header header, CancellationToken token)
    {
        var docs = new DocumentMeta[header.DocCount];
        long sectionLength = header.VectorsOffset - header.DocsOffset;
        if (header.DocCount == 0 || sectionLength <= 0)
        {
            return docs;
        }

        using var accessor = mmf.CreateViewAccessor(header.DocsOffset, sectionLength, MemoryMappedFileAccess.Read);
        byte[]? rented = null;
        try
        {
            long cursor = 0;
            for (int d = 0; d < header.DocCount; d++)
            {
                if ((d & 127) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }

                int pathLen = accessor.ReadInt32(cursor);
                cursor += sizeof(int);
                string path = ReadUtf8(accessor, cursor, pathLen, ref rented);
                cursor += pathLen;

                int rootLen = accessor.ReadInt32(cursor);
                cursor += sizeof(int);
                string root = ReadUtf8(accessor, cursor, rootLen, ref rented);
                cursor += rootLen;

                docs[d] = new DocumentMeta(path, root);
            }
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
        return docs;
    }

    public static void ScoreAllBlocks(
        MemoryMappedFile mmf,
        Header header,
        sbyte[] queryI8,
        float queryScale,
        byte[] docAllowed,
        byte[] mergedHas,
        float[] mergedScore,
        int[] mergedOrdinal,
        int blockRows,
        int parallelThreshold,
        CancellationToken token)
    {
        int vectorCount = header.VectorCount;
        int docCount = header.DocCount;
        int dim = header.Dimension;
        if (vectorCount == 0 || docCount == 0)
        {
            return;
        }

        int blockCount = (vectorCount + blockRows - 1) / blockRows;
        if (vectorCount <= parallelThreshold || blockCount <= 1 || Environment.ProcessorCount <= 1)
        {
            using var accessor = mmf.CreateViewAccessor(0, header.TotalFileBytes, MemoryMappedFileAccess.Read);
            int minDoc = int.MaxValue, maxDoc = -1;
            var vecBuf = ArrayPool<sbyte>.Shared.Rent(checked(blockRows * dim));
            var scaleBuf = ArrayPool<float>.Shared.Rent(blockRows);
            var docBuf = ArrayPool<int>.Shared.Rent(blockRows);
            var ordBuf = ArrayPool<int>.Shared.Rent(blockRows);
            var scoreBuf = ArrayPool<float>.Shared.Rent(blockRows);
            try
            {
                for (int b = 0; b < blockCount; b++)
                {
                    ScoreSingleBlock(
                        accessor, header, b, blockRows, queryI8, queryScale, docAllowed, docCount,
                        vecBuf, scaleBuf, docBuf, ordBuf, scoreBuf,
                        mergedHas, mergedScore, mergedOrdinal, token, ref minDoc, ref maxDoc);
                }
            }
            finally
            {
                ArrayPool<sbyte>.Shared.Return(vecBuf);
                ArrayPool<float>.Shared.Return(scaleBuf);
                ArrayPool<int>.Shared.Return(docBuf);
                ArrayPool<int>.Shared.Return(ordBuf);
                ArrayPool<float>.Shared.Return(scoreBuf);
            }
            return;
        }

        int workerCount = Math.Min(Environment.ProcessorCount, blockCount);
        var accumulators = new ScanAccumulator?[workerCount];
        int nextBlock = -1;
        var parallelOptions = new ParallelOptions
        {
            CancellationToken = token,
            MaxDegreeOfParallelism = workerCount
        };
        try
        {
            Parallel.For(0, workerCount, parallelOptions, workerIndex =>
            {
                int blockIdx = Interlocked.Increment(ref nextBlock);
                if (blockIdx >= blockCount)
                {
                    return;
                }

                byte[]? localHas = null;
                float[]? localScore = null;
                int[]? localOrdinal = null;
                ScanAccumulator acc;
                try
                {
                    localHas = ArrayPool<byte>.Shared.Rent(docCount);
                    localHas.AsSpan(0, docCount).Clear();
                    localScore = ArrayPool<float>.Shared.Rent(docCount);
                    localOrdinal = ArrayPool<int>.Shared.Rent(docCount);
                    acc = new ScanAccumulator(localHas, localScore, localOrdinal);
                    accumulators[workerIndex] = acc;
                }
                catch
                {
                    if (localHas is not null) ArrayPool<byte>.Shared.Return(localHas);
                    if (localScore is not null) ArrayPool<float>.Shared.Return(localScore);
                    if (localOrdinal is not null) ArrayPool<int>.Shared.Return(localOrdinal);
                    throw;
                }

                using var accessor = mmf.CreateViewAccessor(0, header.TotalFileBytes, MemoryMappedFileAccess.Read);
                var vecBuf = ArrayPool<sbyte>.Shared.Rent(checked(blockRows * dim));
                var scaleBuf = ArrayPool<float>.Shared.Rent(blockRows);
                var docBuf = ArrayPool<int>.Shared.Rent(blockRows);
                var ordBuf = ArrayPool<int>.Shared.Rent(blockRows);
                var scoreBuf = ArrayPool<float>.Shared.Rent(blockRows);
                try
                {
                    do
                    {
                        ScoreSingleBlock(
                            accessor, header, blockIdx, blockRows, queryI8, queryScale, docAllowed, docCount,
                            vecBuf, scaleBuf, docBuf, ordBuf, scoreBuf,
                            acc.HasScore, acc.BestScore, acc.BestOrdinal, token, ref acc.MinDoc, ref acc.MaxDoc);
                        blockIdx = Interlocked.Increment(ref nextBlock);
                    }
                    while (blockIdx < blockCount);
                }
                finally
                {
                    ArrayPool<sbyte>.Shared.Return(vecBuf);
                    ArrayPool<float>.Shared.Return(scaleBuf);
                    ArrayPool<int>.Shared.Return(docBuf);
                    ArrayPool<int>.Shared.Return(ordBuf);
                    ArrayPool<float>.Shared.Return(scoreBuf);
                }
            });

            token.ThrowIfCancellationRequested();
            for (int w = 0; w < workerCount; w++)
            {
                var acc = accumulators[w];
                if (acc is null || acc.MaxDoc < acc.MinDoc)
                {
                    continue;
                }
                var localHas = acc.HasScore;
                var localScore = acc.BestScore;
                var localOrdinal = acc.BestOrdinal;
                int end = acc.MaxDoc;
                for (int d = acc.MinDoc; d <= end; d++)
                {
                    if (localHas[d] == 0)
                    {
                        continue;
                    }
                    float score = localScore[d];
                    int ordinal = localOrdinal[d];
                    if (mergedHas[d] == 0 || score > mergedScore[d] || (score == mergedScore[d] && ordinal < mergedOrdinal[d]))
                    {
                        mergedScore[d] = score;
                        mergedOrdinal[d] = ordinal;
                        mergedHas[d] = 1;
                    }
                }
            }
        }
        finally
        {
            for (int w = 0; w < workerCount; w++)
            {
                var acc = accumulators[w];
                if (acc is not null)
                {
                    ArrayPool<byte>.Shared.Return(acc.HasScore);
                    ArrayPool<float>.Shared.Return(acc.BestScore);
                    ArrayPool<int>.Shared.Return(acc.BestOrdinal);
                }
            }
        }
    }

    static void ScoreSingleBlock(
        MemoryMappedViewAccessor accessor,
        Header header,
        int blockIndex,
        int blockRows,
        sbyte[] queryI8,
        float queryScale,
        byte[] docAllowed,
        int docCount,
        sbyte[] vecBuf,
        float[] scaleBuf,
        int[] docBuf,
        int[] ordBuf,
        float[] scoreBuf,
        byte[] hasScore,
        float[] bestScore,
        int[] bestOrdinal,
        CancellationToken token,
        ref int minDoc,
        ref int maxDoc)
    {
        token.ThrowIfCancellationRequested();
        long rowStart = (long)blockIndex * blockRows;
        int sliceCount = (int)Math.Min(blockRows, header.VectorCount - rowStart);
        if (sliceCount <= 0)
        {
            return;
        }

        int dim = header.Dimension;
        accessor.ReadArray(header.VectorsOffset + rowStart * dim, vecBuf, 0, sliceCount * dim);
        accessor.ReadArray(header.ScalesOffset + rowStart * sizeof(float), scaleBuf, 0, sliceCount);
        accessor.ReadArray(header.DocIndicesOffset + rowStart * sizeof(int), docBuf, 0, sliceCount);
        accessor.ReadArray(header.OrdinalsOffset + rowStart * sizeof(int), ordBuf, 0, sliceCount);

        if (!NativeIdentity.TryScoreBlockInt8(
                vecBuf,
                scaleBuf,
                queryI8,
                queryScale,
                sliceCount,
                dim,
                docBuf,
                docAllowed,
                docCount,
                scoreBuf))
        {
            NativeIdentity.ScoreBlockInt8Managed(
                vecBuf,
                scaleBuf,
                queryI8,
                queryScale,
                sliceCount,
                dim,
                docBuf,
                docAllowed,
                docCount,
                scoreBuf);
        }

        for (int i = 0; i < sliceCount; i++)
        {
            float score = scoreBuf[i];
            if (!float.IsFinite(score))
            {
                continue;
            }
            int document = docBuf[i];
            if ((uint)document >= (uint)docCount)
            {
                continue;
            }
            int ordinal = ordBuf[i];
            if (hasScore[document] == 0 || score > bestScore[document] || (score == bestScore[document] && ordinal < bestOrdinal[document]))
            {
                bestScore[document] = score;
                bestOrdinal[document] = ordinal;
                hasScore[document] = 1;
                if (document < minDoc) minDoc = document;
                if (document > maxDoc) maxDoc = document;
            }
        }
    }

    static Dictionary<string, int> BuildAsciiAliasMap(Dictionary<string, int> exact)
    {
        var map = new Dictionary<string, int>(exact.Count, AsciiPathComparer.Instance);
        foreach (var pair in exact)
        {
            map.TryAdd(pair.Key, pair.Value);
        }
        return map;
    }

    sealed class AsciiPathComparer : IEqualityComparer<string>
    {
        public static readonly AsciiPathComparer Instance = new();
        static char Fold(char c) => c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;
        public bool Equals(string? a, string? b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a is null || b is null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (Fold(a[i]) != Fold(b[i])) return false;
            return true;
        }
        public int GetHashCode(string value)
        {
            var hash = new HashCode();
            foreach (char c in value) hash.Add(Fold(c));
            return hash.ToHashCode();
        }
    }

    static void WriteDocumentsSection(FileStream fs, DocumentMeta[] docs, int docCount, CancellationToken token)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        byte[]? rented = null;
        try
        {
            for (int i = 0; i < docCount; i++)
            {
                if ((i & 127) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }
                WriteUtf8WithLength(fs, docs[i].Path, lenBuf, ref rented);
                WriteUtf8WithLength(fs, docs[i].Root, lenBuf, ref rented);
            }
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    static void WriteUtf8WithLength(FileStream fs, string value, Span<byte> lenBuf, ref byte[]? rented)
    {
        int maxBytes = Encoding.UTF8.GetMaxByteCount(value.Length);
        if (rented is null || rented.Length < maxBytes)
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
            rented = ArrayPool<byte>.Shared.Rent(Math.Max(maxBytes, 256));
        }
        int byteCount = Encoding.UTF8.GetBytes(value, rented);
        MemoryMarshal.Write(lenBuf, byteCount);
        fs.Write(lenBuf);
        fs.Write(rented, 0, byteCount);
    }

    static string ReadUtf8(MemoryMappedViewAccessor accessor, long offset, int byteCount, ref byte[]? rented)
    {
        if (byteCount == 0) return string.Empty;
        if (rented is null || rented.Length < byteCount)
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
            rented = ArrayPool<byte>.Shared.Rent(Math.Max(byteCount, 256));
        }
        accessor.ReadArray(offset, rented, 0, byteCount);
        return Encoding.UTF8.GetString(rented, 0, byteCount);
    }

    static void WritePadding(FileStream fs, long padding)
    {
        if (padding <= 0) return;
        Span<byte> zeros = stackalloc byte[16];
        zeros.Clear();
        fs.Write(zeros[..(int)padding]);
    }

    static long Align16(long offset) => (offset + 15L) & ~15L;

    static void CleanupTemp(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static bool TryReadExact(Stream stream, Span<byte> buffer)
    {
        int readTotal = 0;
        while (readTotal < buffer.Length)
        {
            int read = stream.Read(buffer.Slice(readTotal));
            if (read == 0) return false;
            readTotal += read;
        }
        return true;
    }

    static int ReadInt32(ReadOnlySpan<byte> span, ref int offset)
    {
        int value = MemoryMarshal.Read<int>(span.Slice(offset, sizeof(int)));
        offset += sizeof(int);
        return value;
    }

    static long ReadInt64(ReadOnlySpan<byte> span, ref int offset)
    {
        long value = MemoryMarshal.Read<long>(span.Slice(offset, sizeof(long)));
        offset += sizeof(long);
        return value;
    }

    static void WriteInt32(Span<byte> span, ref int offset, int value)
    {
        MemoryMarshal.Write(span.Slice(offset, sizeof(int)), value);
        offset += sizeof(int);
    }

    static void WriteInt64(Span<byte> span, ref int offset, long value)
    {
        MemoryMarshal.Write(span.Slice(offset, sizeof(long)), value);
        offset += sizeof(long);
    }
}
