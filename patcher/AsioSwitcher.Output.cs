using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using static StageTourAsio.Fmod;

namespace StageTourAsio;

/// <summary>Choosing what FMOD plays through, and which driver the microphones come from.</summary>
internal sealed unsafe partial class AsioSwitcher
{
    // --- Output ---

    private bool WantsAsioOutput => _settings.Enabled.Value && _settings.OutputDevice.Value.Trim() is { Length: > 0 } wanted
        && !wanted.Equals(Settings.WindowsAudio, StringComparison.OrdinalIgnoreCase);

    /// <summary>Points FMOD at the wanted ASIO driver, before or after it has started. False (see _problem) if that fails.</summary>
    private bool SelectOutput(IntPtr core)
    {
        if (!_asio && !SwitchToAsio(core)) return false;
        if (_devices.Count == 0) return Problem("No ASIO driver found");
        if (Find(_settings.OutputDevice.Value) is not { } device) return Problem($"No ASIO driver matches '{_settings.OutputDevice.Value}'");

        RouteOutputs(core, _settings.FirstOutputChannel.Value);
        _log.LogInfo($"Selecting output '{device.Name}'");
        DriverWatch.Expect(device.Guid, _log);
        int result = SetAsioDriver(core, device.Id);
        if (result != OK) return Problem($"'{device.Name}' could not start (FMOD error {result}). Another program may be using it");
        _output = device;
        return true;
    }

    private bool SwitchToAsio(IntPtr core)
    {
        if (_core != IntPtr.Zero && AsioInput.FirstDriver() is { } first)
        {
            // Switching while it plays starts the first driver at once, so don't be using it. OpenInput comes after.
            if (SharesFirstDriver()) _mics.Close();
            DriverWatch.Expect(first, _log);
        }
        int r = FMOD5_System_SetOutput(core, OUTPUT_ASIO);
        if (r != OK) return Problem($"FMOD could not switch to ASIO (FMOD error {r})");
        // While it plays, this starts the first driver at once. If that one can't start, FMOD plays
        // nothing and the other drivers are out of reach.
        if (!RunsAsio(core)) return Problem("The first ASIO driver on this PC could not start, so ASIO can't be turned on while the game runs. Restart the game to use it");
        // Show the names Windows has, as in the settings; FMOD's can be cut short.
        _devices = OutputDevices(core).Select(d => d with { Name = AsioInput.NameOf(d.Guid) ?? d.Name }).ToList();
        foreach (Device d in _devices) _log.LogInfo($"ASIO driver {d.Id}: '{d.Name}', {d.Rate} Hz, {d.Channels} channel(s)");
        return true;
    }

    /// <summary>When a driver fails, FMOD can go silent and still say OK: also check what it runs on.</summary>
    private static int SetAsioDriver(IntPtr core, int id)
    {
        int result = FMOD5_System_SetDriver(core, id);
        return result == OK && !RunsAsio(core) ? ERR_OUTPUT_INIT : result;
    }

    private static bool RunsAsio(IntPtr core) => FMOD5_System_GetOutput(core, out int output) == OK && output == OUTPUT_ASIO;

    /// <summary>
    /// The settings hold the name a driver is registered under in Windows, FMOD reports the one the
    /// driver gives itself. They can differ, so match on the class id first.
    /// </summary>
    private Device? Find(string wanted)
    {
        wanted = wanted.Trim();
        Guid? id = AsioInput.ClassId(wanted);
        foreach (Device d in _devices) if (d.Guid == id) return d;
        foreach (Device d in _devices) if (d.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) return d;
        foreach (Device d in _devices) if (d.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase)) return d;
        return null;
    }

    private void RouteOutputs(IntPtr core, int first)
    {
        first = Math.Clamp(first, 1, 31);
        if (first == _firstChannel) return;
        // The settings struct changes between FMOD versions, so don't touch it in one we don't know.
        if (_version >> 8 != 0x0203) { _log.LogWarning("FirstOutputChannel ignored: unknown FMOD version"); return; }

        var a = new AdvancedSettings { cbSize = Marshal.SizeOf<AdvancedSettings>() };
        int r = FMOD5_System_GetAdvancedSettings(core, ref a);
        if (r != OK) { Warn(r, "FirstOutputChannel"); return; }

        // One speaker per ASIO channel. FMOD may keep the pointer, so this is never freed.
        int[] speakers = Enumerable.Repeat(SPEAKER_NONE, first + 1).ToArray();
        speakers[first - 1] = SPEAKER_FRONT_LEFT;
        speakers[first] = SPEAKER_FRONT_RIGHT;
        IntPtr list = Marshal.AllocHGlobal(speakers.Length * sizeof(int));
        Marshal.Copy(speakers, 0, list, speakers.Length);
        a.cbSize = Marshal.SizeOf<AdvancedSettings>();
        a.ASIONumChannels = speakers.Length;
        a.ASIOSpeakerList = list;
        r = FMOD5_System_SetAdvancedSettings(core, ref a);
        Warn(r, "FirstOutputChannel");
        if (r == OK) _firstChannel = first;
    }

    private void Report(IntPtr core)
    {
        FMOD5_System_GetOutput(core, out int output);
        FMOD5_System_GetDSPBufferSize(core, out uint len, out int count);
        FMOD5_System_GetSoftwareFormat(core, out int rate, out _, out _);
        if (output != OUTPUT_ASIO) _log.LogWarning($"FMOD runs on output type {output} instead of ASIO");
        else _log.LogInfo($"ASIO is active: '{_output.Name}', {rate} Hz, buffer {len} x {count} ({len * 1000.0 / Math.Max(rate, 1):0.0} ms per buffer), driver delay {DriverWatch.Of(_output.Guid)?.OutputMs ?? 0:0.0} ms");
        if (RateProblem() is { } problem) _log.LogWarning(problem);
    }

    /// <summary>FMOD asks the driver for its own rate, but doesn't notice when the driver won't switch.</summary>
    private string RateProblem()
    {
        if (!_asio || DriverWatch.Of(_output.Guid) is not { Rate: > 0 } f) return null;
        FMOD5_System_GetSoftwareFormat(_core, out int rate, out _, out _);
        if (rate <= 0 || Math.Abs(f.Rate - rate) < rate * 0.005) return null;
        return $"{_output.Name} stays at {f.Rate:0} Hz while the game plays at {rate} Hz, so everything sounds {(f.Rate < rate ? "slow and low" : "fast and high")}. Set Output Sample Rate to {f.Rate:0} and restart the game, or change the rate in the driver's control panel";
    }

    /// <summary>Delays the drivers report, in ms; 0 = unknown. The input is for the microphones the game uses now.</summary>
    private (double output, double input) Delays()
    {
        DriverWatch.Facts? f = _asio ? DriverWatch.Of(_output.Guid) : null;
        return (f?.OutputMs ?? 0, _mics.Count > 0 ? _mics.LatencyMs : f?.InputMs ?? 0);
    }

    /// <summary>One buffer of each, in ms: sound can't get through faster, whatever the driver says.</summary>
    private (double output, double input) BufferTimes()
    {
        double output = 0;
        if (_asio && FMOD5_System_GetDSPBufferSize(_core, out uint length, out _) == OK && FMOD5_System_GetSoftwareFormat(_core, out int rate, out _, out _) == OK && rate > 0)
            output = length * 1000.0 / rate;
        return (output, _mics.Count > 0 ? _mics.BufferMs : output);
    }

    /// <summary>"7.3" as reported, "10+" when only the buffer is known, "0" when nothing is.</summary>
    private static string Figure(double reported, double buffer) =>
        reported > 0 ? reported.ToString(CultureInfo.InvariantCulture) : buffer > 0 ? buffer.ToString(CultureInfo.InvariantCulture) + "+" : "0";

    // --- Input ---

    /// <summary>The driver to open ourselves, or null when FMOD's own input will do.</summary>
    private string WantedInput()
    {
        string wanted = _settings.InputDevice.Value.Trim();
        if (!_settings.Enabled.Value || wanted.Length == 0 || wanted.Equals(Settings.SameAsOutput, StringComparison.OrdinalIgnoreCase)) return null;
        string name = AsioInput.FindDriver(wanted) ?? wanted;
        if (_asio && AsioInput.ClassId(name) == _output.Guid) return null; // a driver can't be opened twice
        return name;
    }

    private void OpenInput()
    {
        string wanted = WantedInput();
        _inputProblem = null;
        _inputProbe?.Stop();
        _inputProbe = null;
        int buffer = Math.Max(0, _settings.InputBufferSize.Value);
        if (wanted == _mics.DriverName && (wanted == null || buffer == _mics.WantedBuffer)) return;
        _mics.Close();
        if (wanted == null) return;
        _mics.Open(wanted, buffer);
        if (_mics.Count > 0) return;
        _log.LogError(_inputProblem = _mics.Problem);
        _inputProbe = new DriverProbe(wanted, false, News);
    }
}
