using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using BepInEx.Configuration;
using BepInEx.Logging;
using static StageTourASIO.Fmod;

namespace StageTourASIO;

[UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate int InitializeFn(IntPtr studio, int maxChannels, uint studioFlags, uint flags, IntPtr extra);
[UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate int SetIntFn(IntPtr system, int value);
[UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate int RecordStartFn(IntPtr system, int id, IntPtr sound, int loop);

/// <summary>
/// Runs the game's FMOD on ASIO: at startup, and again when the player applies other settings. FMOD
/// lets the output mode, driver and channels change while it plays; the buffer and sample rate only
/// before it starts. The hook methods are called by the game's native code, so no exception may
/// escape them. If ASIO can't start, everything is put back and the game keeps its normal audio.
/// This file starts and stops it; the other parts are in AsioSwitcher.*.cs.
/// </summary>
internal sealed unsafe partial class AsioSwitcher
{
    private readonly ManualLogSource _log;
    private readonly ConfigFile _config;
    private readonly Settings _settings;
    private readonly Microphones _mics;
    private readonly FmodInputGain _fmodGain = new();

    public InitializeFn OriginalInitialize;
    public SetIntFn OriginalSetOutput, OriginalSetDriver;
    public RecordStartFn OriginalRecordStart;
    public RecordStopFn OriginalRecordStop;
    public RecordCountFn OriginalRecordCount;
    public RecordInfoFn OriginalRecordInfo;
    public RecordQueryFn OriginalRecordPosition, OriginalIsRecording;
    public HandleFn OriginalSoundRelease, OriginalStudioRelease, OriginalStudioUpdate;

    private IntPtr _studio, _core;   // the running system, or zero
    private bool _asio;              // it plays through ASIO
    private Original _original;      // how the game set it up
    private int _gameDriver;         // Windows device the game last asked for
    private List<Device> _devices = new();
    private Device _output;
    private uint _version;
    private int _firstChannel = 1;
    private (int size, int rate) _startup; // what the running system was started with
    private bool _gaveUp;            // ASIO failed at startup: leave later attempts of the game alone
    private int _rescueOutput = -1;  // replaces the game's "no sound" fallback after an ASIO failure
    private string _problem, _inputProblem; // why the last attempt for the output, or the input, failed
    private Thread _test;
    private volatile bool _cancelTest;
    private Action<string, string> _page;   // where the settings page wants news about the status
    private Action<string, string> _meterPage; // where it wants the live level, or null
    private volatile string _meterInput;
    private Thread _meter;
    private ManualResetEventSlim _stopMeter;

    // Watching for drivers that disappear and come back
    private DriverProbe _outputProbe, _inputProbe;
    private long _tickAt, _clockMovedAt, _regainedAt;
    private ulong _clock;
    private int _losses;
    private bool _outputReady, _outputWaits; // available again; but not used yet, as the game is recording
    private readonly HashSet<string> _logged = new();
    [ThreadStatic] private static bool _ownCall;

    public AsioSwitcher(ManualLogSource log, ConfigFile config, Settings settings)
    {
        _log = log;
        _config = config;
        _settings = settings;
        _mics = new Microphones(log) { Changed = News };
    }

    // --- Starting and stopping ---

    public int Initialize(IntPtr studio, int maxChannels, uint studioFlags, uint flags, IntPtr extra)
    {
        LogOnce("The game is starting FMOD");
        bool switched = false;
        IntPtr core = IntPtr.Zero;
        _ownCall = true;
        try
        {
            if (!_gaveUp && FMOD_Studio_System_GetCoreSystem(studio, out core) == OK)
            {
                _original = new Original(core);
                _gameDriver = _original.Driver;
                FMOD5_System_GetVersion(core, out _version, out _);
                _log.LogInfo($"FMOD {_version >> 16:x}.{(_version >> 8) & 0xff:x2}.{_version & 0xff:x2}; game settings: {_original.Rate} Hz, buffer {_original.BufferLength} x {_original.BufferCount}");
                if (WantsAsioOutput && _original.Output != OUTPUT_NOSOUND)
                {
                    ApplyStartupSettings(core);
                    switched = SelectOutput(core);
                    if (!switched) { _gaveUp = true; _original.Restore(core); }
                }
            }
        }
        catch (Exception e) { _log.LogError($"Could not prepare ASIO: {e}"); _gaveUp = true; }
        finally { _ownCall = false; }

        int result = OriginalInitialize(studio, maxChannels, studioFlags, flags, extra);
        if (result != OK && switched)
        {
            Problem($"FMOD could not start '{_output.Name}' (FMOD error {result}). Another program may be using it");
            _gaveUp = true;
            switched = false;
            _ownCall = true;
            try { _original.Restore(core); }
            catch (Exception e) { _log.LogError($"Going back to normal audio: {e}"); }
            finally { _ownCall = false; }
            result = OriginalInitialize(studio, maxChannels, studioFlags, flags, extra);
            // FMOD's Unity code now builds a new system in "no sound" mode. Swap that for the normal output.
            if (result != OK) _rescueOutput = _original.Output;
        }
        if (result != OK) return result;

        _ownCall = true;
        try
        {
            if (core == IntPtr.Zero && FMOD_Studio_System_GetCoreSystem(studio, out core) != OK) return result;
            _studio = studio;
            _core = core;
            _asio = switched;
            if (!switched) _startup = default;
            else Report(core);
            if (_settings.Enabled.Value) OpenInput();
            ApplyVolumes();
            WaitForOutput(false);
        }
        catch (Exception e) { _log.LogError($"After FMOD init: {e}"); }
        finally { _ownCall = false; }
        return result;
    }

    public int StudioRelease(IntPtr studio)
    {
        // The game is quitting (or restarting its audio): stop everything of ours before it unloads.
        try
        {
            if (studio == _studio)
            {
                StopTest();
                StopMeter();
                _outputProbe?.Stop();
                _inputProbe?.Stop();
                _outputProbe = _inputProbe = null;
                _outputReady = _outputWaits = false;
                DriverPanel.Close();
                _studio = _core = IntPtr.Zero;
                _asio = false;
                _mics.Close();
            }
            _firstChannel = 1; // a new FMOD system starts with its own routing
        }
        catch (Exception e) { _log.LogError($"Stopping ASIO: {e}"); }
        return OriginalStudioRelease(studio);
    }

    /// <summary>How the game configured FMOD, to go back to.</summary>
    private sealed class Original
    {
        public readonly int Output, Driver, BufferCount, Rate, SpeakerMode, RawSpeakers;
        public readonly uint BufferLength;

        public Original(IntPtr core)
        {
            FMOD5_System_GetOutput(core, out Output);
            FMOD5_System_GetDriver(core, out Driver);
            FMOD5_System_GetDSPBufferSize(core, out BufferLength, out BufferCount);
            FMOD5_System_GetSoftwareFormat(core, out Rate, out SpeakerMode, out RawSpeakers);
        }

        public void Restore(IntPtr core)
        {
            FMOD5_System_SetOutput(core, Output);
            FMOD5_System_SetDriver(core, Driver);
            FMOD5_System_SetDSPBufferSize(core, BufferLength, BufferCount);
            FMOD5_System_SetSoftwareFormat(core, Rate, SpeakerMode, RawSpeakers);
        }
    }

    /// <summary>The settings FMOD only accepts before it starts.</summary>
    private void ApplyStartupSettings(IntPtr core)
    {
        _startup = Wanted();
        if (_startup.size > 0) Warn(FMOD5_System_SetDSPBufferSize(core, (uint)_startup.size, _original.BufferCount), "OutputBufferSize");
        if (_startup.rate > 0) Warn(FMOD5_System_SetSoftwareFormat(core, _startup.rate, _original.SpeakerMode, _original.RawSpeakers), "OutputSampleRate");
    }

    private (int size, int rate) Wanted() => (Math.Max(0, _settings.OutputBufferSize.Value), Math.Max(0, _settings.OutputSampleRate.Value));

    // --- Shared by all parts ---

    private bool IsAsio(IntPtr system) => _asio && system == _core;
    private bool Problem(string text) { _problem = text; _log.LogError(text); return false; }
    private void Warn(int result, string what) { if (result != OK) _log.LogWarning($"FMOD refused {what} (FMOD error {result})"); }
    private void LogOnce(string text) { lock (_logged) if (!_logged.Add(text)) return; _log.LogInfo(text); }
}
