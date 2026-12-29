using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Scout.VoiceTrial;

/// <summary>What was recorded, in a folder next to the program and nowhere else.</summary>
internal sealed class Recordings(string folder)
{
    internal const int Rate = 16000;
    internal string Folder { get; } = Directory.CreateDirectory(folder).FullName;
    string Sound(string id) => Path.Combine(Folder, id + ".wav");
    string Levels(string id) => Path.Combine(Folder, id + ".txt");

    internal bool Has(string id) => File.Exists(Sound(id));
    internal IEnumerable<Phrase> Done => Phrases.All.Where(one => Has(one.Id));

    /// <param name="levels">The volume that Scout measures while it listens, with its moment in milliseconds.</param>
    internal void Save(string id, float[] samples, IReadOnlyList<(int At, float Level)> levels)
    {
        using var file = new BinaryWriter(File.Create(Sound(id)));
        file.Write("RIFF"u8); file.Write(36 + samples.Length * 2); file.Write("WAVEfmt "u8); file.Write(16); file.Write((short)1); file.Write((short)1);
        file.Write(Rate); file.Write(Rate * 2); file.Write((short)2); file.Write((short)16); file.Write("data"u8); file.Write(samples.Length * 2);
        foreach (float one in samples) file.Write((short)Math.Round(Math.Clamp(one, -1f, 1f) * short.MaxValue));
        File.WriteAllLines(Levels(id), levels.Select(one => FormattableString.Invariant($"{one.At} {one.Level:0.000000}")));
    }

    internal float[] Load(string id)
    {
        byte[] file = File.ReadAllBytes(Sound(id));
        int at = 12;
        while (at + 8 <= file.Length && !file.AsSpan(at, 4).SequenceEqual("data"u8)) at += 8 + BitConverter.ToInt32(file, at + 4);
        int length = Math.Min(BitConverter.ToInt32(file, at + 4), file.Length - at - 8) / 2;
        var samples = new float[length];
        for (int i = 0; i < length; i++) samples[i] = BitConverter.ToInt16(file, at + 8 + i * 2) / 32768f;
        return samples;
    }

    /// <summary>For a sound that was not recorded here, they are measured in it.</summary>
    internal IReadOnlyList<(int At, float Level)> LevelsOf(string id, float[] samples)
    {
        if (File.Exists(Levels(id)))
            return [.. File.ReadLines(Levels(id)).Select(line => line.Split(' ')).Select(part => (int.Parse(part[0], CultureInfo.InvariantCulture), float.Parse(part[1], CultureInfo.InvariantCulture)))];
        const int Piece = Rate / 20;
        return [.. Enumerable.Range(0, samples.Length / Piece).Select(i => (i * 50 + 50, MathF.Sqrt(samples.AsSpan(i * Piece, Piece).ToArray().Average(one => one * one))))];
    }

    internal void Clear()
    {
        foreach (var one in Phrases.All) { File.Delete(Sound(one.Id)); File.Delete(Levels(one.Id)); }
    }
}
