using System;
using System.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Scout.Core;

namespace Scout;

/// <summary>What Windows is playing, only to take it away from what the microphone hears. Windows says when each piece was
/// played, and it gives nothing while nothing plays. It is never saved nor given to anything else.</summary>
sealed class PlaybackTap : IDisposable
{
    const int LookAgain = 5000;
    /// <summary>What Windows keeps for whoever comes late, in units of 100 ns.</summary>
    const long Buffer = 5_000_000;

    internal static readonly System.Collections.Generic.List<(double At, double Now, int Frames, int Flags, long Position)> Log = new();
    readonly Action<float[], double> played;
    readonly ManualResetEventSlim leaving = new();
    readonly Thread thread;

    internal PlaybackTap(Action<float[], double> played)
    {
        this.played = played;
        thread = new Thread(Listen) { IsBackground = true, Name = "Scout playback" };
        thread.Start();
    }

    /// <summary>The clock of what is given, in seconds.</summary>
    internal static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    void Listen()
    {
        while (!leaving.IsSet)
        {
            try
            {
                ListenToSpeakers();
            }
            catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException or InvalidCastException or UnauthorizedAccessException)
            {
                // No speakers, or a program has them only for itself: «Hey Scout» goes on as without this.
            }

            leaving.Wait(LookAgain);
        }
    }

    /// <summary>Until the speakers are others, or Windows takes them away.</summary>
    void ListenToSpeakers()
    {
        using var devices = new MMDeviceEnumerator();
        using MMDevice speakers = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        using AudioClient client = speakers.AudioClient;
        WaveFormat format = client.MixFormat;
        if (format.BitsPerSample != 32)
        {
            return; // What Windows mixes is always this.
        }

        client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.Loopback | AudioClientStreamFlags.EventCallback, Buffer, 0, format, Guid.Empty);
        // Windows calls when there is something: nothing is spent while nothing plays, and the first piece is not late.
        using var ready = new AutoResetEvent(false);
        client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle());
        WaitHandle[] either = [leaving.WaitHandle, ready];
        AudioCaptureClient sound = client.AudioCaptureClient;
        client.Start();
        int frameBytes = format.BlockAlign, piece = format.SampleRate / 100;
        byte[] bytes = new byte[piece * frameBytes];
        int have = 0;
        long looked = Environment.TickCount64;
        try
        {
            while (WaitHandle.WaitAny(either, LookAgain) != 0)
            {
                while (sound.GetNextPacketSize() > 0)
                {
                    IntPtr data = sound.GetBuffer(out int frames, out AudioClientBufferFlags flags, out long position, out long at);
                    lock (Log) { Log.Add((at / 1e7, Now, frames, (int)flags, position)); }
                    try
                    {
                        // Ten milliseconds each time: they come out whole at 16 kHz, whatever the speakers use.
                        double begins = (at / 1e7) - (have / (double)format.SampleRate);
                        for (int read = 0; read < frames;)
                        {
                            int take = Math.Min(piece - have, frames - read);
                            if ((flags & AudioClientBufferFlags.Silent) != 0)
                            {
                                Array.Clear(bytes, have * frameBytes, take * frameBytes);
                            }
                            else
                            {
                                Marshal.Copy(data + (read * frameBytes), bytes, have * frameBytes, take * frameBytes);
                            }

                            read += take;
                            have += take;
                            if (have == piece)
                            {
                                float[] mono = PcmAudioResampler.ResampleFloat32BytesTo16kMono(bytes, format.SampleRate, format.Channels);
                                played(mono, begins);
                                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(mono.AsSpan()));
                                begins += .01;
                                have = 0;
                            }
                        }
                    }
                    finally
                    {
                        sound.ReleaseBuffer(frames);
                    }
                }

                if (Environment.TickCount64 - looked > LookAgain)
                {
                    looked = Environment.TickCount64;
                    using MMDevice now = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    if (now.ID != speakers.ID)
                    {
                        return;
                    }
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            client.Stop();
        }
    }

    public void Dispose()
    {
        leaving.Set();
        // Without waiting: it may be giving a piece to whoever closes it, and Windows can take long to let go of the speakers.
    }
}
