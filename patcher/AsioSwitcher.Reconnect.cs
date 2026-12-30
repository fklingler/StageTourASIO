using System;
using static StageTourAsio.Fmod;

namespace StageTourAsio;

/// <summary>Notices drivers that stop, plays through Windows meanwhile, and goes back when they return.</summary>
internal sealed unsafe partial class AsioSwitcher
{
    /// <summary>Called by the game every frame, on its main thread.</summary>
    public int StudioUpdate(IntPtr studio)
    {
        if (studio == _studio && _core != IntPtr.Zero)
        {
            _ownCall = true;
            try { Watch(); }
            catch (Exception e) { LogOnce($"Watching the drivers: {e}"); }
            finally { _ownCall = false; }
        }
        return OriginalStudioUpdate(studio);
    }

    private void Watch()
    {
        long now = Environment.TickCount64;
        if (now - _tickAt < 500 || _test is { IsAlive: true }) return;
        if (now - _tickAt > 2000) _clockMovedAt = now; // the game itself was busy: start counting again
        _tickAt = now;

        if (_asio && FMOD5_System_GetMasterChannelGroup(_core, out IntPtr master) == OK && FMOD5_ChannelGroup_GetDSPClock(master, out ulong clock, out _) == OK)
        {
            // An ASIO driver drives FMOD's clock. If it stands still, the driver is gone, and so is the sound.
            if (clock != _clock) { _clock = clock; _clockMovedAt = now; }
            else if (now - _clockMovedAt > 2500) LoseOutput(now);
        }
        if (_outputProbe?.TakeBack() == true) _outputReady = true;
        if (_outputReady)
        {
            // Going back to ASIO ends what FMOD records, and sometimes ours: never while someone may be singing.
            StopMeter();
            bool busy = FmodIsRecording() || SharesFirstDriver() && _mics.AnyRecording;
            if (!busy) RegainOutput(now);
            else
            {
                if (!_outputWaits) { _outputWaits = true; _log.LogInfo("The output driver is available again, waiting for the game to stop recording"); News(); }
                ResumeMeter();
            }
        }
        if (_inputProbe?.TakeBack() == true)
        {
            // The new microphones shift the numbers of FMOD's own: not while the game records from one.
            StopMeter(); // may be recording itself
            if (FmodIsRecording())
            {
                if (WantedInput() is { } wanted) _inputProbe = new DriverProbe(wanted, true, News);
                ResumeMeter();
                return;
            }
            _log.LogInfo("The input driver is available again");
            OpenInput();
            ResumeMeter();
            News();
        }
    }

    private void LoseOutput(long now)
    {
        if (now - _regainedAt > 60000) _losses = 0;
        _losses++;
        Problem($"'{_output.Name}' stopped, so the game plays through Windows for now");
        StopMeter();
        NormalOutput();
        ApplyVolumes();
        if (_losses <= 3) WaitForOutput(true);
        else Problem($"'{_output.Name}' keeps stopping, so the game plays through Windows. Press Apply Changes to try again");
        ResumeMeter();
        News();
    }

    private bool SharesFirstDriver() => _mics.DriverName != null && AsioInput.ClassId(_mics.DriverName) == AsioInput.FirstDriver();

    private void RegainOutput(long now)
    {
        _outputReady = _outputWaits = false;
        _log.LogInfo("The output driver is available again");
        _problem = null;
        StopMeter();
        ApplyOutput();
        OpenInput();
        ApplyVolumes();
        WaitForOutput(false);
        _clockMovedAt = _regainedAt = now;
        ResumeMeter();
        News();
    }

    /// <summary>If the chosen output isn't playing, use it as soon as it becomes available.</summary>
    private void WaitForOutput(bool knownUnavailable)
    {
        _outputProbe?.Stop();
        _outputProbe = null;
        _outputReady = _outputWaits = false;
        if (_asio || !WantsAsioOutput || AsioInput.FindDriver(_settings.OutputDevice.Value.Trim()) is not { } name) return;
        _outputProbe = new DriverProbe(name, knownUnavailable, News);
    }

    private bool FmodIsRecording()
    {
        FMOD5_System_GetRecordNumDrivers(_core, out int count, out _);
        for (int i = 0; i < count; i++)
            if (FMOD5_System_IsRecording(_core, i, out int recording) == OK && recording != 0) return true;
        return false;
    }

    /// <summary>Tells the settings page, if it was ever opened.</summary>
    private void News()
    {
        if (_page != null && _core != IntPtr.Zero && _test is not { IsAlive: true }) Status(_page);
    }
}
