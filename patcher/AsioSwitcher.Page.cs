using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using static StageTourAsio.Fmod;

namespace StageTourAsio;

/// <summary>Everything the settings page asks for: applying changes, status, tests, driver panels and the live level.</summary>
internal sealed unsafe partial class AsioSwitcher
{
    // --- Commands from the settings page (the game's main thread) ---

    public void Command(string command, string argument, Action<string, string> report)
    {
        try
        {
            if (_core == IntPtr.Zero) { report("Not running", "The game's audio is not running."); return; }
            if (command == Settings.VolumeCommand)
            {
                // Straight away, also during a test. Nothing else on the page is applied by this.
                _config.Reload();
                ApplyVolumes();
                return;
            }
            if (command == Settings.MeterCommand)
            {
                _meterInput = argument;
                _meterPage = report;
                if (_test is not { IsAlive: true }) ResumeMeter();
                return;
            }
            if (command == Settings.MeterOffCommand)
            {
                _meterPage = null;
                StopMeter();
                return;
            }
            if (command == Settings.InputsCommand)
            {
                report(InputCount().ToString(CultureInfo.InvariantCulture), null);
                return;
            }
            if (command == Settings.PanelCommand)
            {
                OpenPanel(argument, report);
                return;
            }
            if (_test is { IsAlive: true })
            {
                if (command is Settings.StatusCommand or Settings.DelayCommand) return; // the test is reporting
                StopTest();
            }
            switch (command)
            {
                case Settings.StatusCommand: _page = report; Status(report); break;
                case Settings.DelayCommand:
                    var (output, input) = Delays();
                    var (outputBuffer, inputBuffer) = BufferTimes();
                    report(Figure(output, outputBuffer), Figure(input, inputBuffer));
                    break;
                case Settings.ApplyCommand: Apply(report); break;
                case Settings.TestOutputCommand: Apply(report); if (_problem == null) Start(() => TestOutput(report)); break;
                case Settings.TestInputCommand: Apply(report); if (_inputProblem == null) Start(() => TestInput(argument, report)); break;
            }
        }
        catch (Exception e) { _log.LogError($"{command}: {e}"); report("Error", $"Something went wrong: {e.Message}"); }
    }

    /// <summary>Makes the running audio match the settings.</summary>
    private void Apply(Action<string, string> report)
    {
        _config.Reload(); // the settings page writes the file through its own copy
        StopMeter();
        DriverPanel.Close();
        _page = report;
        _losses = 0;
        _problem = null;
        _ownCall = true;
        try
        {
            // Free the input driver first if the output is about to need it.
            if (_mics.DriverName != null && WantsAsioOutput && AsioInput.ClassId(_mics.DriverName) is { } id
                && _devices.Count > 0 && Find(_settings.OutputDevice.Value)?.Guid == id) _mics.Close();

            _outputProbe?.Stop();
            _outputReady = _outputWaits = false;
            if (WantsAsioOutput) ApplyOutput();
            else if (_asio)
            {
                NormalOutput();
                _log.LogInfo("Back to Windows audio");
            }
            OpenInput();
            ApplyVolumes();
            WaitForOutput(false);
            _clockMovedAt = Environment.TickCount64;
            ResumeMeter();
        }
        finally { _ownCall = false; }
        Status(report);
    }

    private void ApplyOutput()
    {
        if (_asio && Find(_settings.OutputDevice.Value) is { } d && d.Id == _output.Id && _settings.FirstOutputChannel.Value == _firstChannel) return;
        bool was = _asio;
        Device before = _output;
        if (SelectOutput(_core)) { _asio = true; Report(_core); return; }

        // Back to what worked. The failure may have left FMOD on "no sound", so switch it on again if needed.
        string problem = _problem;
        if (was && (RunsAsio(_core) || SwitchToAsio(_core)) && SetAsioDriver(_core, before.Id) == OK) _log.LogInfo($"Back on '{before.Name}'");
        else
        {
            NormalOutput();
            _log.LogInfo("Back to Windows audio");
        }
        _problem = problem;
    }

    /// <summary>Both volumes belong to ASIO: with Windows audio, Windows has its own.</summary>
    private void ApplyVolumes()
    {
        if (FMOD5_System_GetMasterChannelGroup(_core, out IntPtr master) == OK)
            Warn(FMOD5_ChannelGroup_SetVolume(master, _asio ? Math.Clamp(_settings.OutputVolume.Value, 0f, 2f) : 1f), "OutputVolume");
        _mics.Gain = Math.Clamp(_settings.InputVolume.Value, 0f, 4f);
    }

    private void NormalOutput()
    {
        _asio = false;
        int output = _original.Output == OUTPUT_NOSOUND ? OUTPUT_AUTODETECT : _original.Output;
        Warn(FMOD5_System_SetOutput(_core, output), "normal audio");
        FMOD5_System_SetDriver(_core, _gameDriver);
    }

    private void Status(Action<string, string> report)
    {
        string output = _asio ? $"Output: {_output.Name}, outputs {_firstChannel}-{_firstChannel + 1}." : "Output: Windows audio.";
        string details = $"{output} {InputStatus()}";
        string problem = string.Join(". ", new[] { _problem, _inputProblem }.Where(p => p != null));
        if (_mics.Lost is { } lost)
            problem += $"{(problem.Length > 0 ? ". " : "")}'{_mics.DriverName}' gives no sound ({lost}). It will be used again when it's back";
        else if (problem.Length > 0 && _outputWaits)
            problem += ". It is available again and will be used when the game stops using the microphone, or when you press Apply Changes";
        else if (problem.Length > 0 && (_outputProbe?.Waiting == true || _inputProbe?.Waiting == true))
            problem += ". It will be used as soon as it's available";
        if (problem.Length > 0) { report("Problem", $"{problem}. {details}"); return; }
        if (RateProblem() is { } wrong) { report("Wrong sample rate", $"{wrong}. {details}"); return; }
        if (_settings.Enabled.Value && Wanted() != _startup) report("Restart needed", $"{details} Restart the game to change the output buffer or sample rate.");
        else if (_asio) report("ASIO active", details);
        else if (!_settings.Enabled.Value) report("ASIO off", details);
        else if (_mics.Count > 0) report("ASIO input only", details);
        else report("Choose a driver", "The game uses Windows audio. To use ASIO, choose an Output Device below, then try Test Output.");
    }

    private string InputStatus()
    {
        if (_mics.DriverName == null) return _asio ? "Microphones: same driver as the output." : "Microphones: Windows devices.";
        bool refused = _mics.WantedBuffer > 0 && _mics.WantedBuffer != _mics.Buffer;
        return $"Microphones: {_mics.DriverName}, {_mics.Count} input{(_mics.Count == 1 ? "" : "s")}, buffer {_mics.Buffer}{(refused ? $" (the driver did not accept {_mics.WantedBuffer})" : "")}.";
    }

    // --- Driver panels and the live microphone level ---

    private void OpenPanel(string device, Action<string, string> report)
    {
        if (AsioInput.FindDriver(device) is not { } name) { report("", "Choose an ASIO driver first."); return; }
        DriverPanel.Open(name, _log, text => report("", text));
    }

    private void ResumeMeter()
    {
        if (_meterPage is not { } page || _meter is { IsAlive: true }) return;
        var stop = _stopMeter = new ManualResetEventSlim();
        _meter = new Thread(() =>
        {
            _ownCall = true;
            try { LevelMeter.Run(OpenLevels, () => _meterInput, () => _mics.Gain, stop, text => page(text, null)); }
            catch (Exception e) { LogOnce($"Mic level: {e}"); }
        }) { IsBackground = true, Name = "ASIO mic level" };
        _meter.Start();
    }

    private void StopMeter()
    {
        _stopMeter?.Set();
        _meter?.Join(2000);
        _meter = null;
    }

    /// <summary>How many inputs the level and the test can choose from; 0 if there's no microphone.</summary>
    private int InputCount()
    {
        if (_mics.Count > 0) return _mics.Count;
        bool before = _ownCall;
        _ownCall = true;
        try { return InputDevices(_core) is { Count: > 0 } devices ? FmodChannels(devices.FirstOrDefault(d => d.IsDefault, devices[0])) : 0; }
        finally { _ownCall = before; }
    }

    /// <summary>Only with ASIO: opening this page is no reason to start recording from a Windows microphone.</summary>
    private ILevels OpenLevels()
    {
        if (_mics.Count > 0) return _mics.Levels();
        if (!_asio) return null;
        List<Device> devices = InputDevices(_core);
        return devices.Count == 0 ? null : FmodLevels.Start(_core, devices.FirstOrDefault(d => d.IsDefault, devices[0]));
    }

    // --- Tests (on their own thread, FMOD's API allows that) ---

    private void Start(Action test)
    {
        _cancelTest = false;
        StopMeter();
        _test = new Thread(() =>
        {
            _ownCall = true;
            try { test(); } catch (Exception e) { _log.LogError($"Test: {e}"); }
            if (!_cancelTest) ResumeMeter();
        }) { IsBackground = true, Name = "ASIO test" };
        _test.Start();
    }

    private void StopTest()
    {
        _cancelTest = true;
        _test?.Join(3000);
    }

    private void TestOutput(Action<string, string> report)
    {
        if (_asio && _settings.OutputVolume.Value <= 0) { report("Silence", "Output Volume is at 0%."); return; }
        report("Playing...", "You should hear one note on the left, one on the right, then a chord across both sides.");
        int r = AudioTest.Play(_core, AudioTest.Guitar(), AudioTest.GuitarRate, () => _cancelTest);
        if (_cancelTest) return;
        if (r != OK) { report("Test failed", $"FMOD could not play the test sound (error {r})."); return; }
        report("Test finished", "Left, right, then both. If you heard nothing, check Output Device and First Output Channel.");
    }

    private void TestInput(string argument, Action<string, string> report)
    {
        const double seconds = 4;
        report("Recording...", $"Speak or sing now. In {seconds:0} seconds you'll hear it back.");
        float[][] inputs;
        int rate, r = OK;
        Func<int, string> name;
        if (_mics.Count > 0)
        {
            inputs = _mics.Record(seconds, () => _cancelTest, out rate);
            name = _mics.NameOf;
        }
        else
        {
            List<Device> devices = InputDevices(_core);
            if (devices.Count == 0) { report("No microphone", "No recording device was found."); return; }
            Device d = devices.FirstOrDefault(x => x.IsDefault, devices[0]);
            rate = d.Rate > 0 ? d.Rate : 48000;
            r = AudioTest.Record(_core, d.Id, rate, FmodChannels(d), seconds, () => _cancelTest, out inputs);
            name = i => $"input {i + 1} of {d.Name}";
        }
        if (_cancelTest) return;
        if (inputs == null) { report("Test failed", r == OK ? "The driver stopped sending sound." : $"FMOD could not record (error {r}). The game may be using this microphone."); return; }

        float[] peaks = inputs.Select(s => s.Max(Math.Abs)).ToArray();
        int pick = int.TryParse(argument, out int n) ? n - 1 : Array.IndexOf(peaks, peaks.Max());
        if (pick >= inputs.Length) { report("No such input", $"This driver has {inputs.Length} inputs."); return; }
        float gain = _mics.Count > 0 || _asio ? _mics.Gain : 1;
        double level = 20 * Math.Log10(Math.Max(peaks[pick] * gain, 1e-6));
        _log.LogInfo($"Microphone test, peak per input (dB): {string.Join(", ", peaks.Select((p, i) => $"{i + 1}: {20 * Math.Log10(Math.Max(p, 1e-6)):0}"))}");
        if (gain == 0) { report("Silence", "Input Volume is at 0%."); return; }
        if (level < -60) { report("Silence", $"No sound on {(n > 0 ? name(pick) : "any input")}. Check the cable, gain and mute."); return; }

        report("Playing back...", $"This is {name(pick)}, peak {level:0} dB.");
        r = AudioTest.Play(_core, new[] { inputs[pick].Select(x => x * gain).ToArray() }, rate, () => _cancelTest);
        if (_cancelTest) return;
        string advice = level > -1 ? " It's too loud: lower Input Volume or the gain." : level < -35 ? " It's quiet: raise the gain or Input Volume." : "";
        report(r == OK ? "Test finished" : "Test failed", r == OK ? $"You heard {name(pick)}, peak {level:0} dB.{advice}" : $"FMOD could not play the recording (error {r}).");
    }
}
