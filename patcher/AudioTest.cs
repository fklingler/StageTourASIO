using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using BepInEx;
using static StageTourAsio.Fmod;

namespace StageTourAsio;

/// <summary>Sounds for the Test buttons: a guitar made in code, and playing a recording back.</summary>
internal static class AudioTest
{
    private const int Rate = 48000;

    /// <summary>A note on the left, a note on the right, then a chord strummed from left to right.</summary>
    public static float[][] Guitar()
    {
        var mix = new[] { new float[Rate * 4], new float[Rate * 4] };
        var random = new Random(1);
        void Pluck(double at, double hz, double pan, double volume)
        {
            // Karplus-Strong: a burst of noise going round a delay line as long as one period.
            int start = (int)(at * Rate);
            double period = Rate / hz - 0.5;
            int size = (int)period;
            double fraction = period - size, last = 0;
            var line = new double[size + 1];
            for (int i = 0; i < line.Length; i++) line[i] = last = 0.6 * (random.NextDouble() * 2 - 1) + 0.4 * last;
            double left = Math.Cos(pan * Math.PI / 2) * volume, right = Math.Sin(pan * Math.PI / 2) * volume;
            for (int i = start, p = 0; i < mix[0].Length; i++, p = (p + 1) % line.Length)
            {
                double a = line[p], b = line[(p + 1) % line.Length], c = line[(p + 2) % line.Length];
                double sample = a + (b - a) * fraction;
                line[p] = 0.998 * 0.5 * (sample + b + (c - b) * fraction);
                mix[0][i] += (float)(sample * left);
                mix[1][i] += (float)(sample * right);
            }
        }
        Pluck(0.0, 164.81, 0, 0.8);
        Pluck(0.7, 246.94, 1, 0.8);
        double[] chord = { 82.41, 123.47, 164.81, 207.65, 246.94, 329.63 }; // E major
        for (int i = 0; i < chord.Length; i++) Pluck(1.4 + i * 0.03, chord[i], i / 5.0, 0.6);

        foreach (float[] side in mix)
            for (int i = 0; i < side.Length; i++)
            {
                double fade = Math.Min(1, (side.Length - i) / (Rate * 0.8));
                side[i] = (float)(Math.Tanh(side[i] * 1.6) * 0.45 * fade); // a little amp warmth
            }
        return mix;
    }

    public static int GuitarRate => Rate;

    /// <summary>Plays samples (one array per channel) and waits for the end. Returns an FMOD result.</summary>
    public static int Play(IntPtr core, float[][] sides, int rate, Func<bool> cancelled)
    {
        // Through a file: that's the one way to load a sound that needs no version-specific structs.
        string path = Path.Combine(Paths.CachePath, "StageTourAsio.test.wav");
        Directory.CreateDirectory(Paths.CachePath);
        WriteWav(path, sides, rate);
        int r = FMOD5_System_CreateSound(core, Encoding.UTF8.GetBytes(path + "\0"), MODE_LOOP_OFF | MODE_2D | MODE_CREATESAMPLE, IntPtr.Zero, out IntPtr sound);
        try { File.Delete(path); } catch (IOException) { }
        if (r != OK) return r;

        r = FMOD5_System_PlaySound(core, sound, IntPtr.Zero, 0, out IntPtr channel);
        var end = DateTime.UtcNow.AddSeconds((double)sides[0].Length / rate + 2);
        while (r == OK && !cancelled() && DateTime.UtcNow < end && FMOD5_Channel_IsPlaying(channel, out int playing) == OK && playing != 0) Thread.Sleep(30);
        if (r == OK) FMOD5_Channel_Stop(channel);
        FMOD5_Sound_Release(sound);
        return r;
    }

    private static void WriteWav(string path, float[][] sides, int rate)
    {
        int channels = sides.Length, frames = sides[0].Length, bytes = frames * channels * 2;
        using var w = new BinaryWriter(File.Create(path));
        w.Write(0x46464952); w.Write(36 + bytes); w.Write(0x45564157);
        w.Write(0x20746D66); w.Write(16); w.Write((short)1); w.Write((short)channels); w.Write(rate); w.Write(rate * channels * 2); w.Write((short)(channels * 2)); w.Write((short)16);
        w.Write(0x61746164); w.Write(bytes);
        for (int i = 0; i < frames; i++)
            foreach (float[] side in sides) w.Write((short)(Math.Clamp(side[i], -1f, 1f) * 32767));
    }

    /// <summary>Records from one of FMOD's own devices. One array per channel.</summary>
    public static unsafe int Record(IntPtr core, int id, int rate, int channels, double seconds, Func<bool> cancelled, out float[][] sides)
    {
        sides = null;
        if (FMOD5_System_IsRecording(core, id, out int busy) == OK && busy != 0) return ERR_RECORD;
        int frames = (int)(rate * seconds);
        var info = new CreateSoundExInfo
        {
            cbsize = Marshal.SizeOf<CreateSoundExInfo>(), length = (uint)(frames * channels * 2),
            numchannels = channels, defaultfrequency = rate, format = FORMAT_PCM16,
        };
        int r = FMOD5_System_CreateSound(core, IntPtr.Zero, MODE_LOOP_OFF | MODE_2D | MODE_OPENUSER, ref info, out IntPtr sound);
        if (r != OK) return r;
        try
        {
            r = FMOD5_System_RecordStart(core, id, sound, 0);
            if (r != OK) return r;
            var end = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < end && !cancelled()) Thread.Sleep(30);
            FMOD5_System_RecordStop(core, id);

            r = FMOD5_Sound_Lock(sound, 0, info.length, out IntPtr p1, out IntPtr p2, out uint l1, out uint l2);
            if (r != OK) return r;
            sides = new float[channels][];
            for (int c = 0; c < channels; c++)
            {
                sides[c] = new float[frames];
                for (int i = 0; i < frames && (i * channels + c) * 2 < l1; i++) sides[c][i] = ((short*)p1)[i * channels + c] / 32768f;
            }
            FMOD5_Sound_Unlock(sound, p1, p2, l1, l2);
            return OK;
        }
        finally { FMOD5_Sound_Release(sound); }
    }
}
