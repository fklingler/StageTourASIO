using System;
using static StageTourASIO.Fmod;

namespace StageTourASIO;

/// <summary>What the game's own calls to FMOD do while the mod is active. Our microphones take ids 0 to Count-1; FMOD's follow.</summary>
internal sealed unsafe partial class AsioSwitcher
{
    // --- Hooks on the game's own choices ---

    public int SetOutput(IntPtr system, int output)
    {
        if (_ownCall) return OriginalSetOutput(system, output);
        if (IsAsio(system)) { LogOnce($"Ignored the game's request to change audio output to type {output}: ASIO is active"); return OK; }
        if (output == OUTPUT_NOSOUND && _rescueOutput >= 0)
        {
            output = _rescueOutput;
            _rescueOutput = -1;
        }
        return OriginalSetOutput(system, output);
    }

    public int SetDriver(IntPtr system, int driver)
    {
        if (_ownCall) return OriginalSetDriver(system, driver);
        if (system == _core) _gameDriver = driver;
        if (IsAsio(system)) { LogOnce("Ignored the game's output device choice: ASIO is active, use Output Device in the mod's settings"); return OK; }
        return OriginalSetDriver(system, driver);
    }

    // --- Hooks on recording devices: ours first (ids 0..Count-1), then FMOD's own ---

    private bool Mine(ref int id)
    {
        if (_ownCall || id < 0) return false;
        if (id < _mics.Count) return true;
        id -= _mics.Count;
        return false;
    }

    public int RecordCount(IntPtr system, int* count, int* connected)
    {
        int result = OriginalRecordCount(system, count, connected);
        if (_ownCall || result != OK) return result;
        if (count != null) *count += _mics.Count;
        if (connected != null) *connected += _mics.Count;
        return result;
    }

    public int RecordInfo(IntPtr system, int id, byte* name, int nameLen, Guid* guid, int* rate, int* speakerMode, int* channels, uint* state)
    {
        try { if (Mine(ref id)) return _mics.Info(id, name, nameLen, guid, rate, speakerMode, channels, state); }
        catch (Exception e) { LogOnce($"Mic info: {e.Message}"); return ERR_RECORD; }
        int result = OriginalRecordInfo(system, id, name, nameLen, guid, rate, speakerMode, channels, state);
        if (!_ownCall && _mics.Count > 0 && result == OK && state != null) *state &= ~DRIVER_DEFAULT; // only one default
        return result;
    }

    public int RecordPosition(IntPtr system, int id, uint* position)
    {
        if (!Mine(ref id))
        {
            int result = OriginalRecordPosition(system, id, position);
            if (result == OK && !_ownCall && position != null && IsAsio(system)) _fmodGain.Reached(id, *position, _mics.Gain);
            return result;
        }
        if (position != null) *position = _mics.Position(id);
        return OK;
    }

    public int IsRecording(IntPtr system, int id, uint* recording)
    {
        if (!Mine(ref id)) return OriginalIsRecording(system, id, recording);
        if (recording != null) *recording = _mics.IsRecording(id) ? 1u : 0u;
        return OK;
    }

    public int RecordStop(IntPtr system, int id)
    {
        if (!Mine(ref id))
        {
            if (!_ownCall) _fmodGain.Stopped(id);
            return OriginalRecordStop(system, id);
        }
        _mics.Stop(id);
        return OK;
    }

    public int SoundRelease(IntPtr sound)
    {
        if (_mics.Count > 0) _mics.Forget(sound);
        _fmodGain.Forget(sound);
        return OriginalSoundRelease(sound);
    }

    public int RecordStart(IntPtr system, int id, IntPtr sound, int loop)
    {
        if (_ownCall) return OriginalRecordStart(system, id, sound, loop);
        bool mine = Mine(ref id);
        int result;
        try { result = mine ? _mics.Start(id, sound, loop != 0) : OriginalRecordStart(system, id, sound, loop); }
        catch (Exception e) { LogOnce($"Mic start: {e}"); return ERR_RECORD; }
        if (!mine && !IsAsio(system)) return result;
        if (!mine && result == OK) _fmodGain.Started(id, sound);

        _ownCall = true;
        try
        {
            string input = mine ? _mics.NameOf(id) : _output.Name;
            FMOD5_Sound_GetFormat(sound, out _, out _, out int channels, out int bits);
            LogOnce($"Mic recording on '{input}', {channels} channel(s), {bits} bit: {(result == OK ? "OK" : $"FAILED (FMOD error {result})")}");
        }
        catch (Exception e) { LogOnce($"Mic info: {e.Message}"); }
        finally { _ownCall = false; }
        return result;
    }
}
