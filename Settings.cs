using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;

namespace StageTourASIO;

/// <summary>
/// The config file, shared by the patcher (which reads it) and the settings plugin (which shows it in
/// Mod Settings). Compiled into both, so the two always agree on names, defaults and limits.
/// </summary>
internal sealed class Settings
{
    public const string Guid = "community.stagetour.asio";
    public const string Version = BuildInfo.Version; // from thunderstore/manifest.json
    public const string WindowsAudio = "Windows Audio", SameAsOutput = "Same as Output";

    /// <summary>AppDomain slots shared by the patcher and the settings plugin, which don't reference each other.</summary>
    public const string OutputSlot = "StageTourASIO.OutputDevice", InputSlot = "StageTourASIO.InputDevice";
    /// <summary>Holds an Action&lt;string, string, Action&lt;string, string&gt;&gt;: command, argument, report(short text, details).</summary>
    public const string CommandSlot = "StageTourASIO.Command";
    public const string
        ApplyCommand = "apply",
        StatusCommand = "status",
        /// <summary>Applies only the two volumes, straight away.</summary>
        VolumeCommand = "volume",
        /// <summary>Reports the output and input delay in ms, as invariant numbers; with a + when it is only the buffer.</summary>
        DelayCommand = "delay",
        TestOutputCommand = "test output",
        /// <summary>Argument: the input to play back, or anything else for the loudest.</summary>
        TestInputCommand = "test input",
        /// <summary>Reports how many inputs there are.</summary>
        InputsCommand = "inputs",
        /// <summary>Keeps reporting the level of the input in the argument, until MeterOff.</summary>
        MeterCommand = "meter",
        MeterOffCommand = "meter off",
        /// <summary>Opens the control panel of the driver in the argument.</summary>
        PanelCommand = "panel";

    public const string General = "General", Output = "Output", Input = "Input",
        OutputAdvanced = "Output Advanced (Needs a Game Restart)", InputAdvanced = "Input Advanced";

    /// <summary>Read by Mod Settings, which recognizes it by its name.</summary>
    internal sealed class ConfigurationManagerAttributes
    {
        public int? Order;
        public string Category;
        public bool? ReadOnly = null, ShowRangeAsPercent;
        public double? Increment;
    }

    public readonly ConfigEntry<bool> Enabled;
    public readonly ConfigEntry<string> OutputDevice, InputDevice;
    public readonly ConfigEntry<float> OutputVolume, InputVolume;
    public readonly ConfigEntry<int> FirstOutputChannel, OutputBufferSize, OutputSampleRate, InputBufferSize;

    /// <param name="outputs">Driver names to offer as a list, or null to accept any text.</param>
    /// <param name="inputs">The same for the input driver.</param>
    public Settings(ConfigFile c, IEnumerable<string> outputs = null, IEnumerable<string> inputs = null)
    {
        const string s = "ASIO";
        static AcceptableValueList<string> List(string first, IEnumerable<string> names) =>
            names == null ? null : new AcceptableValueList<string>(names.Prepend(first).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        static ConfigDescription About(string text, string category, int order, AcceptableValueBase accepts = null) =>
            new(text, accepts, new ConfigurationManagerAttributes { Category = category, Order = order });

        static ConfigDescription Volume(string text, string category, int order, float max) =>
            new(text, new AcceptableValueRange<float>(0, max), new ConfigurationManagerAttributes { Category = category, Order = order, ShowRangeAsPercent = true, Increment = 0.01 });
        static AcceptableValueList<int> Buffers() => new(0, 32, 48, 64, 96, 128, 192, 256, 384, 480, 512, 1024);

        Enabled = c.Bind(s, "Enabled", true, About("Turns the whole mod on or off. When off, the game uses Windows audio and microphones.", General, 90));

        OutputDevice = c.Bind(s, "OutputDevice", WindowsAudio, About("ASIO driver that plays the game's sound. Windows Audio leaves the game's sound as it is.", Output, 80, List(WindowsAudio, outputs)));
        FirstOutputChannel = c.Bind(s, "FirstOutputChannel", 1, About("Output for the left channel; the right channel uses the next one. 1 means outputs 1-2, 3 means outputs 3-4.", Output, 79, new AcceptableValueRange<int>(1, 31)));
        OutputVolume = c.Bind(s, "OutputVolume", 1f, Volume("Volume of the whole game, on top of its own volume settings. Changes at once. Above 100%, loud parts can distort.", Output, 78, 2));

        OutputBufferSize = c.Bind(s, "OutputBufferSize", 0, About("Output buffer in samples: smaller means less delay, but can crackle. 0 keeps the game's value. Some drivers only follow their own control panel, so set it there too. Changes when the game restarts.", OutputAdvanced, 72, Buffers()));
        OutputSampleRate = c.Bind(s, "OutputSampleRate", 0, About("Sample rate in Hz. The driver is switched to it, also for other programs that use it. 0 is the game's own rate, normally 48000. If your device must stay at another rate, choose that one. Changes when the game restarts.", OutputAdvanced, 70, new AcceptableValueList<int>(0, 44100, 48000, 88200, 96000)));

        InputDevice = c.Bind(s, "InputDevice", SameAsOutput, About("ASIO driver for microphones, if different from the output. Each of its inputs then appears as a microphone in the game: choose yours in the game's microphone settings.", Input, 60, List(SameAsOutput, inputs)));
        InputVolume = c.Bind(s, "InputVolume", 1f, Volume("Volume of the microphones, as the game hears them. Changes at once. If you can, set the gain on your audio interface first: it gives a cleaner sound.", Input, 59, 4));

        InputBufferSize = c.Bind(s, "InputBufferSize", 0, About("Microphone buffer in samples: smaller means less delay, but can crackle. 0 uses the size set in the driver's control panel. Needs no restart. Only used when Input Device is a separate driver.", InputAdvanced, 50, Buffers()));
    }
}
