using System;
using System.Globalization;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using Microsoft.Win32;

namespace StageTourASIO;

/// <summary>
/// Gives the patcher a page in the Mod Settings mod, which lists the config of every loaded plugin
/// but can't see patchers. Optional: ASIO works without this plugin, and without Mod Settings.
/// </summary>
[BepInPlugin(Settings.Guid, "Stage Tour ASIO", Settings.Version)]
[BepInDependency(ModSettingsPage.Guid, BepInDependency.DependencyFlags.SoftDependency)] // loads it first when present
public sealed class SettingsPlugin : BasePlugin
{
    private Action<string, string, Action<string, string>> _command;
    private ConfigEntry<string> _status, _testInput, _delay, _level;
    private ModSettingsPage _page;
    private bool _changed;
    private const string Loudest = "Loudest";
    private string _lastInput = Loudest;
    private const string Apply = "Apply Changes", TestOutput = "Test Output", TestMicrophone = "Test Microphone",
        OutputPanel = "Open Output Driver Panel", InputPanel = "Open Input Driver Panel";
    private volatile string _pressed; // the button whose description shows its progress

    public override void Load()
    {
        var current = AppDomain.CurrentDomain.GetData(Settings.OutputSlot) as string;
        _command = AppDomain.CurrentDomain.GetData(Settings.CommandSlot) as Action<string, string, Action<string, string>>;
        if (current == null) Log.LogError("The ASIO patcher is not running: StageTourASIO.dll must be in BepInEx/patchers");

        string[] drivers = RegisteredDrivers();
        var settings = new Settings(Config, With(drivers, current), With(drivers, AppDomain.CurrentDomain.GetData(Settings.InputSlot) as string));
        if (_command == null) return;

        _page = ModSettingsPage.Find(Settings.Guid, Log);
        if (_page == null) return;
        Config.SettingChanged += (_, e) =>
        {
            if (e.ChangedSetting == settings.OutputVolume || e.ChangedSetting == settings.InputVolume) { _command(Settings.VolumeCommand, null, Report); return; }
            _changed = true;
            Report("Changes not applied", "Press Apply Changes, or just leave this screen.");
        };

        // Only for the page, never saved.
        var memory = new ConfigFile(Path.Combine(Paths.CachePath, Settings.Guid + ".page.cfg"), false) { SaveOnConfigSet = false };
        static ConfigDescription About(string text, string category, int order, AcceptableValueBase accepts = null, bool readOnly = false) =>
            new(text, accepts, new Settings.ConfigurationManagerAttributes { Category = category, Order = order, ReadOnly = readOnly });
        _status = memory.Bind("Page", "Status", "", About("What the game's audio is using now.", Settings.General, 100, readOnly: true));
        _testInput = memory.Bind("Page", "InputToTest", Loudest, About("Which input Mic Level shows and Test Microphone plays back. Loudest finds the one your microphone is on.", Settings.Input, 58,
            new AcceptableValueList<string>(Enumerable.Range(1, 512).Select(i => i.ToString()).Prepend(Loudest).ToArray())));

        _delay = memory.Bind("Page", "Delay", "", About("Delay reported by the drivers, out and in. The real delay is higher: this leaves out your speakers or headphones, any wireless link and the game itself. Virtual drivers such as Voicemeeter only count their own part. A + means the driver gave no figure, so only its buffer is counted. Use it as a starting point for the game's calibration.", Settings.General, 99, readOnly: true));

        _level = memory.Bind("Page", "MicLevel", "", About("What comes in now, with Input Volume. Sing at your loudest: it should reach yellow, but not red. Only with ASIO.", Settings.Input, 57, readOnly: true));
        memory.SettingChanged += (_, e) => { if (e.ChangedSetting == _testInput) InputChosen(); };

        _page.AddEntry(_status);
        _page.AddEntry(_delay);
        _page.AddButton(Settings.General, Apply, () => Run(Apply, Settings.ApplyCommand), "Uses the settings on this page now, without restarting. Leaving this screen does the same.", 85);
        _page.AddButton(Settings.Output, TestOutput, () => Run(TestOutput, Settings.TestOutputCommand), "Plays a guitar: one note on the left, one on the right, then a chord across both sides.", 75);
        const string panel = "Opens the driver's own control panel in a window, for example to change its buffer size. It may open behind the game: press Alt+Tab.";
        _page.AddButton(Settings.Output, OutputPanel, () => Panel(OutputPanel, settings.OutputDevice.Value), panel, 74);
        _page.AddEntry(_level);
        _page.AddEntry(_testInput);
        _page.AddButton(Settings.Input, TestMicrophone, () => Run(TestMicrophone, Settings.TestInputCommand), "Records for 4 seconds, then plays it back with Input Volume. Mic Level shows how loud you are; this lets you hear crackling, hum or distortion.", 56);
        _page.AddButton(Settings.Input, InputPanel, () => Panel(InputPanel, settings.InputDevice.Value == Settings.SameAsOutput ? settings.OutputDevice.Value : settings.InputDevice.Value), panel, 55);
        _page.OnToggled(open =>
        {
            if (!open && _changed) Run(Apply, Settings.ApplyCommand);
            if (!open) { _command(Settings.MeterOffCommand, null, null); return; }
            foreach (string button in new[] { Apply, TestOutput, TestMicrophone, OutputPanel, InputPanel }) _page.Describe(button, null);
            _pressed = null;
            _command(Settings.StatusCommand, null, Report);
            InputChosen();
        });
    }

    /// <summary>
    /// Mod Settings needs the whole list before any driver is open, so it holds more numbers than the
    /// device has inputs. Skip those: after the last input comes Loudest, and the other way round.
    /// </summary>
    private void InputChosen()
    {
        int inputs = 0;
        _command(Settings.InputsCommand, null, (count, _) => int.TryParse(count, out inputs));
        string before = _lastInput;
        _lastInput = _testInput.Value;
        if (int.TryParse(_testInput.Value, out int n) && n > inputs)
        {
            _testInput.Value = before == Loudest && inputs > 0 ? inputs.ToString() : Loudest; // comes back here
            return;
        }
        Meter();
    }

    private void Meter() => _command(Settings.MeterCommand, _testInput.Value, (text, _) => _level.Value = text);

    /// <summary>Its messages belong to the button only, and it doesn't apply anything.</summary>
    private void Panel(string button, string device) => _command(Settings.PanelCommand, device, (_, text) => _page.Describe(button, text));

    private void Run(string button, string command)
    {
        if (_pressed != null) _page.Describe(_pressed, null);
        _pressed = button;
        _changed = false;
        _command(command, _testInput.Value, Report);
        InputChosen(); // the device may have changed
    }

    private void ShowDelays() => _command(Settings.DelayCommand, null, (output, input) =>
    {
        static string Ms(string figure) => double.TryParse(figure.TrimEnd('+'), NumberStyles.Float, CultureInfo.InvariantCulture, out double ms) && ms > 0
            ? $"{ms:0}{(figure.EndsWith('+') ? "+" : "")} ms" : "unknown";
        _delay.Value = $"Out {Ms(output)}, in {Ms(input)}";
    });

    /// <summary>Called from any thread; Mod Settings picks the new texts up on its next frame.</summary>
    private void Report(string text, string details)
    {
        _status.Value = text;
        _page.Describe("Status", details);
        ShowDelays();
        if (_pressed != null) _page.Describe(_pressed, details); // the row that's highlighted
    }

    // Without the current value in the list, BepInEx would silently replace it.
    private static string[] With(string[] names, string current) =>
        string.IsNullOrWhiteSpace(current) ? names : names.Append(current).ToArray();

    private string[] RegisteredDrivers()
    {
        if (!OperatingSystem.IsWindows()) return Array.Empty<string>();
        try
        {
            using RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\ASIO");
            return key?.GetSubKeyNames() ?? Array.Empty<string>();
        }
        catch (Exception e) { Log.LogWarning($"Could not list ASIO drivers: {e.Message}"); return Array.Empty<string>(); }
    }
}
