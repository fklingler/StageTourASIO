using System;
using System.Collections.Generic;
using static StageTourASIO.Fmod;

namespace StageTourASIO;

/// <summary>
/// Input volume for microphones FMOD records itself (Input Device on "Same as Output"). FMOD writes
/// straight into the game's sound, so the part added since last time is scaled when the game asks
/// how far the recording is, just before it reads it.
/// </summary>
internal sealed unsafe class FmodInputGain
{
    private sealed class Recording { public IntPtr Sound; public uint Length, Done; public int Format, FrameBytes; }

    private readonly Dictionary<int, Recording> _recordings = new();

    public void Started(int id, IntPtr sound)
    {
        lock (_recordings)
        {
            _recordings.Remove(id);
            if (FMOD5_Sound_GetFormat(sound, out _, out int format, out int channels, out int bits) != OK || format is < FORMAT_PCM16 or > FORMAT_FLOAT) return;
            if (FMOD5_Sound_GetLength(sound, out uint length, TIMEUNIT_PCM) != OK || length == 0) return;
            _recordings[id] = new Recording { Sound = sound, Length = length, Format = format, FrameBytes = channels * bits / 8 };
        }
    }

    public void Stopped(int id) { lock (_recordings) _recordings.Remove(id); }

    public void Forget(IntPtr sound)
    {
        lock (_recordings)
            foreach (var (id, r) in _recordings) if (r.Sound == sound) { _recordings.Remove(id); return; }
    }

    public void Reached(int id, uint position, float gain)
    {
        lock (_recordings)
        {
            if (!_recordings.TryGetValue(id, out Recording r) || position == r.Done || position > r.Length) return;
            uint from = r.Done;
            r.Done = position;
            if (gain == 1f) return;
            if (position > from) Scale(r, from, position - from, gain);
            else
            {
                Scale(r, from, r.Length - from, gain);
                Scale(r, 0, position, gain);
            }
        }
    }

    private static void Scale(Recording r, uint from, uint frames, float gain)
    {
        if (frames == 0 || FMOD5_Sound_Lock(r.Sound, from * (uint)r.FrameBytes, frames * (uint)r.FrameBytes, out IntPtr p1, out IntPtr p2, out uint l1, out uint l2) != OK) return;
        byte* p = (byte*)p1, end = p + l1;
        switch (r.Format)
        {
            case FORMAT_PCM16: for (; p < end; p += 2) *(short*)p = (short)Math.Clamp(*(short*)p * gain, short.MinValue, short.MaxValue); break;
            case FORMAT_PCM24:
                for (; p + 2 < end; p += 3)
                {
                    int v = (int)Math.Clamp((((p[0] << 8) | (p[1] << 16) | (p[2] << 24)) >> 8) * gain, -8388608f, 8388607f);
                    p[0] = (byte)v; p[1] = (byte)(v >> 8); p[2] = (byte)(v >> 16);
                }
                break;
            case FORMAT_PCM32: for (; p < end; p += 4) *(int*)p = (int)Math.Clamp(*(int*)p * (double)gain, int.MinValue, int.MaxValue); break;
            default: for (; p < end; p += 4) *(float*)p = Math.Clamp(*(float*)p * gain, -1f, 1f); break;
        }
        FMOD5_Sound_Unlock(r.Sound, p1, p2, l1, l2);
    }
}
