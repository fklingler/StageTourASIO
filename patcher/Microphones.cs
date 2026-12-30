using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using BepInEx.Logging;
using static StageTourASIO.Fmod;

namespace StageTourASIO;

[UnmanagedFunctionPointer(CallingConvention.StdCall)] internal unsafe delegate int RecordCountFn(IntPtr system, int* count, int* connected);
[UnmanagedFunctionPointer(CallingConvention.StdCall)] internal unsafe delegate int RecordInfoFn(IntPtr system, int id, byte* name, int nameLen, Guid* guid, int* rate, int* speakerMode, int* channels, uint* state);
[UnmanagedFunctionPointer(CallingConvention.StdCall)] internal unsafe delegate int RecordQueryFn(IntPtr system, int id, uint* value);
[UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate int RecordStopFn(IntPtr system, int id);
[UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate int HandleFn(IntPtr handle);

/// <summary>
/// Presents each channel of the ASIO input driver to the game as an FMOD recording device, and does
/// what FMOD's recorder would: fills the game's sound as a ring buffer and reports the write position.
/// Our devices take ids 0..Count-1; FMOD's own follow, shifted by Count.
/// </summary>
internal sealed unsafe class Microphones
{
    private sealed class Recording
    {
        public IntPtr Sound;
        public bool Loop;
        public uint Length, Cursor;
        public int Format, FrameBytes, Channels;
        public double Rate, Source; // the sound's rate; next source sample to read
    }

    private readonly ManualLogSource _log;
    private readonly object _gate = new();
    private volatile AsioInput _input;
    /// <summary>The connection was lost or came back. Called on another thread.</summary>
    public Action Changed;
    public string Lost => _input?.Lost;
    private Recording[] _recordings = Array.Empty<Recording>();
    private float[] _block = new float[4096];

    public Microphones(ManualLogSource log) => _log = log;

    public int Count { get; private set; }
    public string DriverName => _input?.Name;
    /// <summary>Why the last Open failed.</summary>
    public string Problem { get; private set; }

    /// <summary>1 = unchanged. Used from the next block on.</summary>
    public volatile float Gain = 1;
    /// <summary>The buffer size that was asked for, and the one the driver runs with.</summary>
    public int WantedBuffer { get; private set; }
    public int Buffer => _input?.BufferSize ?? 0;
    public double LatencyMs => _input?.LatencyMs ?? 0;
    public double BufferMs => _input is { Rate: > 0 } i ? i.BufferSize * 1000 / i.Rate : 0;

    public void Open(string device, int buffer)
    {
        Close();
        AsioInput input = AsioInput.Open(device, buffer, _log, out string problem);
        WantedBuffer = buffer;
        Problem = problem;
        if (input == null) return;
        input.Changed = () => Changed?.Invoke();
        lock (_gate)
        {
            _input = input;
            _recordings = new Recording[input.ChannelNames.Length];
            Count = _recordings.Length;
        }
        for (int i = 0; i < Count; i++) _log.LogInfo($"Microphone {i}: '{NameOf(i)}'");
        new Thread(() => Pump(input)) { IsBackground = true, Name = "ASIO input to FMOD", Priority = ThreadPriority.AboveNormal }.Start();
    }

    public void Close()
    {
        AsioInput input;
        lock (_gate)
        {
            input = _input;
            _input = null;
            Count = 0;
            _recordings = Array.Empty<Recording>();
        }
        if (input == null) return;
        input.Close();
        input.Captured.Set(); // lets the pump thread notice and end
    }

    public string NameOf(int id)
    {
        string channel = _input.ChannelNames[id];
        return $"{id + 1}: {(channel.Length == 0 ? "Input" : channel)} ({_input.Name})";
    }

    public int Info(int id, byte* name, int nameLen, Guid* guid, int* rate, int* speakerMode, int* channels, uint* state)
    {
        string text = NameOf(id);
        if (name != null && nameLen > 0)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(text);
            int n = Math.Min(utf8.Length, nameLen - 1);
            while (n < utf8.Length && n > 0 && (utf8[n] & 0xC0) == 0x80) n--; // don't cut a character in half
            Marshal.Copy(utf8, 0, (IntPtr)name, n);
            name[n] = 0;
        }
        // Stable between runs, so the game can remember the choice. Changing this text makes it forget.
        if (guid != null) *guid = new Guid(MD5.HashData(Encoding.UTF8.GetBytes($"StageTourAsio/{_input.Name}/{id}")));
        if (rate != null) *rate = (int)Math.Round(_input.Rate);
        if (speakerMode != null) *speakerMode = 2; // mono
        if (channels != null) *channels = 1;
        if (state != null) *state = id == 0 ? DRIVER_CONNECTED | DRIVER_DEFAULT : DRIVER_CONNECTED;
        return OK;
    }

    public int Start(int id, IntPtr sound, bool loop)
    {
        int r = FMOD5_Sound_GetFormat(sound, out _, out int format, out int channels, out int bits);
        uint length = 0;
        if (r == OK) r = FMOD5_Sound_GetLength(sound, out length, TIMEUNIT_PCM);
        float rate = 0;
        if (r == OK) r = FMOD5_Sound_GetDefaults(sound, out rate, out _);
        if (r != OK) return r;
        if (length == 0 || channels < 1 || rate <= 0 || format is < FORMAT_PCM16 or > FORMAT_FLOAT) return ERR_INVALID_PARAM;

        lock (_gate)
        {
            if (id >= _recordings.Length) return ERR_RECORD;
            _recordings[id] = new Recording
            {
                Sound = sound, Loop = loop, Length = length, Format = format, Channels = channels,
                FrameBytes = channels * bits / 8, Rate = rate, Source = _input.Written,
            };
        }
        return OK;
    }

    public void Stop(int id) { lock (_gate) if (id < _recordings.Length) _recordings[id] = null; }

    /// <summary>The game is about to free this sound: never write to it again.</summary>
    public void Forget(IntPtr sound)
    {
        lock (_gate)
            for (int i = 0; i < _recordings.Length; i++)
                if (_recordings[i]?.Sound == sound) _recordings[i] = null;
    }

    public uint Position(int id) { lock (_gate) return id < _recordings.Length ? _recordings[id]?.Cursor ?? 0 : 0; }
    public bool AnyRecording { get { lock (_gate) return Array.Exists(_recordings, r => r != null); } }
    public bool IsRecording(int id) { lock (_gate) return id < _recordings.Length && _recordings[id] != null; }

    /// <summary>Records every input for a while, for the Test button. Null if the driver stops.</summary>
    public float[][] Record(double seconds, Func<bool> cancelled, out int rate)
    {
        AsioInput input = _input;
        rate = 0;
        if (input == null) return null;
        rate = (int)Math.Round(input.Rate);
        int frames = (int)(seconds * rate), done = 0;
        var sides = new float[input.Rings.Length][];
        for (int c = 0; c < sides.Length; c++) sides[c] = new float[frames];
        long read = input.Written;
        var end = DateTime.UtcNow.AddSeconds(seconds + 1);
        while (done < frames && DateTime.UtcNow < end && !cancelled() && _input == input)
        {
            Thread.Sleep(20);
            int n = (int)Math.Min(input.Written - read, frames - done);
            for (int c = 0; c < sides.Length; c++)
                for (int i = 0; i < n; i++) sides[c][done + i] = input.Rings[c][(read + i) & (AsioInput.RingSize - 1)];
            read += n;
            done += n;
        }
        return done > 0 ? sides : null;
    }

    public ILevels Levels() => _input is { } input ? new RingLevels(this, input) : null;

    private sealed class RingLevels : ILevels
    {
        private readonly Microphones _mics;
        private readonly AsioInput _from;
        private long _read;
        public RingLevels(Microphones mics, AsioInput from) { _mics = mics; _from = from; _read = from.Written; }

        public float[] Read()
        {
            if (_mics._input != _from || _from.Lost != null) return null;
            long now = _from.Written;
            _read = Math.Max(_read, now - AsioInput.RingSize / 2);
            var peaks = new float[_from.Rings.Length];
            for (int c = 0; c < peaks.Length; c++)
                for (long i = _read; i < now; i++) peaks[c] = Math.Max(peaks[c], Math.Abs(_from.Rings[c][i & (AsioInput.RingSize - 1)]));
            _read = now;
            return peaks;
        }

        public void Dispose() { }
    }

    // --- Writing captured audio into the game's sounds ---

    private void Pump(AsioInput input)
    {
        while (true)
        {
            input.Captured.WaitOne();
            try
            {
                lock (_gate)
                {
                    if (_input != input) return;
                    for (int i = 0; i < _recordings.Length; i++)
                        if (_recordings[i] != null && !Write(_recordings[i], input, i)) _recordings[i] = null;
                }
            }
            catch (Exception e) { _log.LogError($"ASIO input: {e}"); return; }
        }
    }

    /// <summary>Moves everything captured since last time. False when the recording is over.</summary>
    private bool Write(Recording rec, AsioInput input, int channel)
    {
        float[] ring = input.Rings[channel];
        long written = input.Written;
        double step = input.Rate / rec.Rate;
        if (written - rec.Source > AsioInput.RingSize / 2) rec.Source = written - AsioInput.RingSize / 4; // fell behind: skip

        while (true)
        {
            int n = 0;
            int room = (int)Math.Min((uint)_block.Length, rec.Length - rec.Cursor);
            for (; n < room && rec.Source + 1 < written; n++, rec.Source += step)
            {
                long i = (long)rec.Source;
                float f = (float)(rec.Source - i), a = ring[i & (AsioInput.RingSize - 1)];
                _block[n] = f == 0 ? a : a + (ring[(i + 1) & (AsioInput.RingSize - 1)] - a) * f;
            }
            if (n == 0) return true;

            if (FMOD5_Sound_Lock(rec.Sound, rec.Cursor * (uint)rec.FrameBytes, (uint)(n * rec.FrameBytes), out IntPtr p1, out IntPtr p2, out uint l1, out uint l2) != OK) return false;
            Convert(rec, (byte*)p1, Math.Min(n, (int)(l1 / rec.FrameBytes)));
            FMOD5_Sound_Unlock(rec.Sound, p1, p2, l1, l2);

            rec.Cursor += (uint)n;
            if (rec.Cursor < rec.Length) continue;
            rec.Cursor = 0;
            if (!rec.Loop) return false;
        }
    }

    private void Convert(Recording rec, byte* p, int frames)
    {
        float gain = Gain;
        for (int i = 0; i < frames; i++)
        {
            float s = Math.Clamp(_block[i] * gain, -1f, 1f);
            for (int c = 0; c < rec.Channels; c++)
                switch (rec.Format)
                {
                    case FORMAT_PCM16: *(short*)p = (short)(s * 32767f); p += 2; break;
                    case FORMAT_PCM24: int v = (int)(s * 8388607f); p[0] = (byte)v; p[1] = (byte)(v >> 8); p[2] = (byte)(v >> 16); p += 3; break;
                    case FORMAT_PCM32: *(int*)p = (int)(s * 2147483647.0); p += 4; break;
                    default: *(float*)p = s; p += 4; break;
                }
        }
    }
}
