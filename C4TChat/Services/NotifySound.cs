using System;
using System.IO;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace C4TChat.Services;

internal static class NotifySound
{
    public const int GameMax = 16;
    public const int WebWhisper = 17;
    public const int WebMessage = 18;
    public const int Max = WebMessage;

    private const uint SndAsync = 0x0001;
    private const uint SndNoDefault = 0x0002;
    private const uint SndMemory = 0x0004;

    private static GCHandle whisperHandle;
    private static GCHandle messageHandle;

    [DllImport("winmm.dll", SetLastError = false)]
    private static extern bool PlaySound(IntPtr sound, IntPtr module, uint flags);

    public static int Clamp(int effect) => Math.Clamp(effect, 1, Max);

    public static string Label(int effect) => effect switch
    {
        WebWhisper => Loc.T("Settings.SoundWebWhisper"),
        WebMessage => Loc.T("Settings.SoundWebMessage"),
        _ => Loc.T("Settings.SoundEffectFormat").Replace("%d", effect.ToString()),
    };

    public static unsafe void Play(int effect)
    {
        effect = Clamp(effect);
        if (effect <= GameMax)
        {
            UIGlobals.PlayChatSoundEffect((uint)effect);
            return;
        }

        try
        {
            if (effect == WebWhisper)
            {
                if (!whisperHandle.IsAllocated)
                {
                    whisperHandle = GCHandle.Alloc(BuildChime(880, 1175), GCHandleType.Pinned);
                }

                PlaySound(whisperHandle.AddrOfPinnedObject(), IntPtr.Zero, SndAsync | SndNoDefault | SndMemory);
            }
            else
            {
                if (!messageHandle.IsAllocated)
                {
                    messageHandle = GCHandle.Alloc(BuildChime(660, 880), GCHandleType.Pinned);
                }

                PlaySound(messageHandle.AddrOfPinnedObject(), IntPtr.Zero, SndAsync | SndNoDefault | SndMemory);
            }
        }
        catch
        {
        }
    }

    public static void Release()
    {
        try
        {
            PlaySound(IntPtr.Zero, IntPtr.Zero, 0);
        }
        catch
        {
        }

        if (whisperHandle.IsAllocated)
        {
            whisperHandle.Free();
        }

        if (messageHandle.IsAllocated)
        {
            messageHandle.Free();
        }
    }

    private static byte[] BuildChime(double first, double second)
    {
        const int rate = 44100;
        const double step = 0.13;
        var total = (int)(rate * (step * 2 + 0.02));
        var samples = new double[total];
        AddTone(samples, rate, first, 0);
        AddTone(samples, rate, second, step);

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var dataBytes = total * 2;
        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataBytes);
        foreach (var sample in samples)
        {
            writer.Write((short)Math.Clamp(sample * short.MaxValue, short.MinValue, short.MaxValue));
        }

        writer.Flush();
        return stream.ToArray();
    }

    private static void AddTone(double[] samples, int rate, double frequency, double offset)
    {
        const double floor = 0.0001;
        const double peak = 0.2;
        var start = (int)(offset * rate);
        var length = (int)(0.13 * rate);
        for (var i = 0; i < length && start + i < samples.Length; i++)
        {
            var t = (double)i / rate;
            double gain;
            if (t < 0.02)
            {
                gain = floor * Math.Pow(peak / floor, t / 0.02);
            }
            else if (t < 0.12)
            {
                gain = peak * Math.Pow(floor / peak, (t - 0.02) / 0.10);
            }
            else
            {
                gain = floor;
            }

            samples[start + i] += gain * Math.Sin(2 * Math.PI * frequency * t);
        }
    }
}
