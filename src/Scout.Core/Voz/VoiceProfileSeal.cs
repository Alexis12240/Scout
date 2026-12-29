using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Scout.Core;

/// <summary>The voice of the person is written encrypted, with the key that Windows keeps for their account: from another
/// account or another computer it cannot be read, and «Hey Scout» is trained again. In memory it stays as it was.</summary>
internal sealed partial class VoiceProfileSeal : JsonConverter<string>
{
    const string Mark = "windows:";

    public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String ? Open(reader.GetString()!) : throw new JsonException();

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(Close(value));

    internal static string Close(string profile)
    {
        if (profile.Length == 0)
        {
            return "";
        }

        byte[] plain = Encoding.UTF8.GetBytes(profile);
        try
        {
            return Mark + Convert.ToBase64String(Crypt(plain, protect: true));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>What an earlier version wrote comes as it is.</summary>
    internal static string Open(string written)
    {
        if (!written.StartsWith(Mark, StringComparison.Ordinal))
        {
            return written;
        }

        try
        {
            byte[] plain = Crypt(Convert.FromBase64String(written[Mark.Length..]), protect: false);
            try
            {
                return Encoding.UTF8.GetString(plain);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch (Exception error) when (error is FormatException or CryptographicException)
        {
            return "";
        }
    }

    // Also in a damaged file, where the text may not end.
    [GeneratedRegex("(\"WakeWordProfileJson\"\\s*:\\s*)(\"(?:[^\"\\\\]|\\\\.)*(?:\"|\\\\?$))", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Written();

    /// <summary>Encrypts the voice that earlier versions left readable in the settings and in every copy of them.</summary>
    internal static void SealFiles(string directory)
    {
        foreach (string file in Directory.EnumerateFiles(directory, "settings.json*"))
        {
            try
            {
                string text = File.ReadAllText(file), closed = Written().Replace(text, found => found.Groups[1].Value + Closed(found.Groups[2].Value));
                if (closed == text)
                {
                    continue;
                }

                string fresh = file + ".sealed";
                File.WriteAllText(fresh, closed);
                File.Move(fresh, file, overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
            {
                // In use, or it cannot be written: the next time Scout opens.
            }
        }
    }

    static string Closed(string literal)
    {
        string? profile;
        try
        {
            profile = JsonSerializer.Deserialize<string>(literal);
        }
        catch (JsonException)
        {
            return "\"\""; // Cut in the middle: it is of no use, and it is still the voice.
        }

        return profile is null or "" || profile.StartsWith(Mark, StringComparison.Ordinal) ? literal : JsonSerializer.Serialize(Close(profile));
    }

    static byte[] Crypt(byte[] data, bool protect)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new CryptographicException("Windows keeps the key.");
        }

        var held = GCHandle.Alloc(data, GCHandleType.Pinned);
        Blob given = new() { Size = data.Length, Data = held.AddrOfPinnedObject() }, made = default;
        try
        {
            const int NoWindow = 1;
            bool done = protect
                ? CryptProtectData(ref given, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, NoWindow, out made)
                : CryptUnprotectData(ref given, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, NoWindow, out made);
            if (!done)
            {
                throw new CryptographicException(new Win32Exception(Marshal.GetLastPInvokeError()).Message);
            }

            byte[] result = new byte[made.Size];
            Marshal.Copy(made.Data, result, 0, result.Length);
            return result;
        }
        finally
        {
            held.Free();
            if (made.Data != IntPtr.Zero)
            {
                Marshal.Copy(new byte[made.Size], 0, made.Data, made.Size);
                LocalFree(made.Data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Blob
    {
        internal int Size;
        internal IntPtr Data;
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CryptProtectData(ref Blob plain, string? name, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob closed);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CryptUnprotectData(ref Blob closed, IntPtr name, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob plain);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr memory);
}
