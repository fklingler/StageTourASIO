using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using static StageTourAsio.Fmod;

namespace StageTourAsio;

/// <summary>The peak of every input since the last look, for the live level on the settings page.</summary>
internal interface ILevels : IDisposable
{
    /// <summary>Null when there's nothing to read (any more).</summary>
    float[] Read();
}

/// <summary>Levels of a recording FMOD makes just for this.</summary>
internal sealed unsafe class FmodLevels : ILevels
{
    private readonly IntPtr _core, _sound;
    private readonly int _id, _channels;
    private readonly uint _length;
    private uint _last;

    private FmodLevels(IntPtr core, IntPtr sound, int id, int channels, uint length) { _core = core; _sound = sound; _id = id; _channels = channels; _length = length; }

    /// <summary>Null when it can't record, such as when the game is using the device.</summary>
    public static FmodLevels Start(IntPtr core, Device d)
    {
        if (FMOD5_System_IsRecording(core, d.Id, out int busy) != OK || busy != 0) return null;
        int rate = d.Rate > 0 ? d.Rate : 48000, channels = FmodChannels(d);
        var info = new CreateSoundExInfo
        {
            cbsize = Marshal.SizeOf<CreateSoundExInfo>(), length = (uint)(rate * channels * 2),
            numchannels = channels, defaultfrequency = rate, format = FORMAT_PCM16,
        };
        if (FMOD5_System_CreateSound(core, IntPtr.Zero, MODE_LOOP_NORMAL | MODE_2D | MODE_OPENUSER, ref info, out IntPtr sound) != OK) return null;
        if (FMOD5_System_RecordStart(core, d.Id, sound, 1) == OK) return new FmodLevels(core, sound, d.Id, channels, (uint)rate);
        FMOD5_Sound_Release(sound);
        return null;
    }

    public float[] Read()
    {
        if (FMOD5_System_GetRecordPosition(_core, _id, out uint now) != OK) return null;
        var peaks = new float[_channels];
        if (now == _last || FMOD5_Sound_Lock(_sound, 0, _length * (uint)_channels * 2, out IntPtr p, out IntPtr p2, out uint l1, out uint l2) != OK) return peaks;
        for (; _last != now; _last = (_last + 1) % _length)
            for (int c = 0; c < _channels; c++) peaks[c] = Math.Max(peaks[c], Math.Abs(((short*)p)[_last * _channels + c] / 32768f));
        FMOD5_Sound_Unlock(_sound, p, p2, l1, l2);
        return peaks;
    }

    public void Dispose()
    {
        FMOD5_System_RecordStop(_core, _id);
        FMOD5_Sound_Release(_sound);
    }
}

internal static class LevelMeter
{
    private const int Cells = 20;
    private const float Floor = -60;

    /// <summary>Shows levels until told to stop. Runs on a thread of its own.</summary>
    /// <param name="open">Opens a source; called again when one ends. Null if there is none now.</param>
    /// <param name="input">Which input to show: a number, or anything else for the loudest.</param>
    public static void Run(Func<ILevels> open, Func<string> input, Func<float> gain, ManualResetEventSlim stop, Action<string> show)
    {
        ILevels source = null;
        float[] held = null;
        try
        {
            for (int wait = 0; !stop.Wait(wait); wait = 60)
            {
                source ??= open();
                float[] peaks = source?.Read();
                if (peaks == null)
                {
                    source?.Dispose();
                    source = null;
                    show("Not available");
                    if (stop.Wait(1000)) break;
                    continue;
                }
                if (held?.Length != peaks.Length) held = new float[peaks.Length];
                for (int i = 0; i < peaks.Length; i++) held[i] = Math.Max(peaks[i], held[i] * 0.85f); // falls slowly, to be readable
                int pick = int.TryParse(input(), out int n) ? n - 1 : Array.IndexOf(held, Max(held));
                show(pick < held.Length ? Bar(pick, held.Length, held[pick] * gain()) : $"There are {held.Length} inputs");
            }
        }
        finally { source?.Dispose(); }
    }

    private static float Max(float[] values)
    {
        float max = 0;
        foreach (float v in values) max = Math.Max(max, v);
        return max;
    }

    /// <summary>Every digit equally wide and room for the longest number, so the rest doesn't move when it changes.</summary>
    private static string Fixed(string number, int width) => $"<mspace=0.62em>{number.PadLeft(width)}</mspace>";

    /// <summary>A bar in the game's rich text: green, yellow from -12 dB, red from -3 dB.</summary>
    private static string Bar(int input, int inputs, float peak)
    {
        double db = Math.Max(Floor, 20 * Math.Log10(Math.Max(peak, 1e-6)));
        int lit = (int)Math.Ceiling(Math.Min(Cells, (db - Floor) / -Floor * Cells));
        var text = new StringBuilder($"{Fixed((input + 1).ToString(), inputs.ToString().Length)}: ");
        string colour = null;
        for (int i = 0; i < Cells; i++)
        {
            string wanted = i >= lit ? "#FFFFFF30" : i >= Cells - 1 ? "#FF5046" : i >= Cells - 4 ? "#FFD23C" : "#50DC78";
            if (wanted != colour) text.Append(colour == null ? "" : "</color>").Append($"<color={wanted}>");
            colour = wanted;
            text.Append('|');
        }
        return text.Append("</color> ").Append(db <= Floor ? "silent" : $"{Fixed($"{db:0}", 3)} dB").ToString();
    }
}
