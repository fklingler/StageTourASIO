using System;
using System.Linq;
using System.Reflection;
using System.Threading;

/// <summary>Each public method is a test, run in a process of its own: "Tests.dll NAME". Without a name it lists them.</summary>
internal static class Tests
{
    private const string Vm = "Voicemeeter Virtual ASIO", Flow = "FLOW ASIO Driver";
    private static readonly string[] Both = { $"OutputDevice = {Vm}", $"InputDevice = {Flow}" };

    [STAThread]
    private static int Main(string[] args)
    {
        MethodInfo[] tests = typeof(Tests).GetMethods(BindingFlags.Static | BindingFlags.Public);
        if (args.Length == 0)
        {
            foreach (MethodInfo t in tests) Console.WriteLine(t.Name);
            return 0;
        }
        try { tests.First(t => t.Name == args[0]).Invoke(null, null); }
        catch (Exception e) { Check.That(false, e.ToString()); }
        Console.WriteLine(Check.Failures == 0 ? "PASSED" : "FAILED");
        return Check.Failures;
    }

    public static void NewInstallKeepsWindowsAudio()
    {
        Game.Start();
        Game.Run(1);
        Check.Has(Game.Status, "Choose a driver", "status");
        Check.That(Game.FmodOutput != 7, "FMOD is not on ASIO");
        Game.Press("Open Output Driver Panel");
        Check.Has(Game.Row("Open Output Driver Panel").Description, "Choose an ASIO driver first", "panel without a driver");
        Game.Apply("OutputDevice", Vm);
        Check.Has(Game.Status, "ASIO active", "after choosing a driver");
        Game.Apply("OutputDevice", "Windows Audio");
        Check.That(Game.FmodOutput != 7, "back on Windows audio");
        Game.StopAudio();
    }

    public static void PageIsInOrder()
    {
        Game.Start(Both);
        static void Order(string category, params string[] rows) => Check.That(Game.Rows(category).SequenceEqual(rows), $"{category}: {string.Join(", ", Game.Rows(category))}");
        Order("General", "Status", "Delay", "Enabled", "Apply Changes");
        Order("Output", "Output Device", "First Output Channel", "Output Volume", "Test Output", "Open Output Driver Panel");
        Order("Input", "Input Device", "Input Volume", "Input To Test", "Mic Level", "Test Microphone", "Open Input Driver Panel");
        Check.That(Game.Row("Output Volume").Step == 0.01, "volumes move by 1%");
        Game.StopAudio();
    }

    public static void OutputAndTestSound()
    {
        Game.Start(Both);
        Check.Has(Game.Status, $"ASIO active: Output: {Vm}, outputs 1-2. Microphones: {Flow}, 10 inputs", "status");
        Check.That(Game.Value("Delay") == "Out 20 ms, in 14 ms", $"delay: {Game.Value("Delay")}");
        Game.Press("Test Output", 5);
        Check.Has(Game.Status, "Test finished", "test");
        Game.Apply("Enabled", false);
        double[] peaks = Game.Peaks(0);
        Check.That(peaks[0] > 0.1 && peaks[1] > 0.1 && peaks[2] == 0, $"played on 1-2: {string.Join(" ", peaks)}");
        Check.Has(Game.Status, "ASIO off", "status");

        Game.Set("Enabled", true);
        Game.Set("FirstOutputChannel", 3);
        Game.ClosePage(); // applies
        Game.OpenPage();
        Game.Press("Test Output", 5);
        Game.StopAudio();
        peaks = Game.Peaks(0);
        Check.That(peaks[0] == 0 && peaks[2] > 0.1 && peaks[3] > 0.1, $"played on 3-4: {string.Join(" ", peaks)}");
    }

    public static void RoutingSurvivesAudioRestart()
    {
        Game.Start($"OutputDevice = {Vm}", "FirstOutputChannel = 3");
        Game.StopAudio();
        Game.StartAudio();
        Game.Press("Test Output", 5);
        Game.StopAudio();
        double[] peaks = Game.Peaks(0);
        Check.That(peaks[0] == 0 && peaks[2] > 0.1, $"still on 3-4: {string.Join(" ", peaks)}");
    }

    public static void Volumes()
    {
        Game.Start(Both);
        Check.Near(Game.Record(0).Loudest, 0.1, "microphone at 100%");
        Game.Set("InputVolume", 2f);
        Check.Near(Game.Record(0).Loudest, 0.2, "at 200%");
        Check.Near(Game.Record(0, asFloat: true).Loudest, 0.2, "at 200%, float");
        Game.Apply("InputDevice", "Same as Output");
        var (quietest, loudest) = Game.Record(0);
        Check.Near(loudest, 0.2, "at 200% through FMOD");
        Check.Near(quietest, 0.2, "at 200% through FMOD, every frame");
        Game.Set("OutputVolume", 0f);
        Game.Press("Test Output");
        Check.Has(Game.Status, "Silence", "output at 0%");
        Game.StopAudio();
    }

    public static void TestMicrophone()
    {
        Game.Start(Both);
        Game.Press("Test Microphone", 9.5);
        Check.Has(Game.Status, "You heard 10: IN 10", "loudest");
        Game.Row("Input To Test").Entry.BoxedValue = "1";
        Game.Press("Test Microphone", 9.5);
        Check.Has(Game.Status, "You heard 1: IN 1", "chosen input");
        Game.Press("Test Microphone", 1);
        Game.StopAudio(); // in the middle of a test
    }

    public static void LevelMeter()
    {
        Game.Start(Both);
        Check.Has(Game.Level, "10: |||||||||||||||||||| ", "loudest");
        Check.Has(Game.Level, " -6 dB", "loudest");
        Game.Row("Input To Test").Entry.BoxedValue = "1";
        Check.Has(Game.Level, " 1: ||||||||||||||||||||", "input 1 is as wide as input 10");
        Check.Near(Game.Record(0).Loudest, 0.1, "the game records meanwhile");
        Game.Apply("InputDevice", "Same as Output");
        Check.Has(Game.Level, " 1: ||||||||||||||||||||", "through FMOD");
        Game.ClosePage();
        Check.Near(Game.Record(0).Loudest, 0.1, "the game can record after the page closes");
        Game.OpenPage();
        Game.Apply("Enabled", false);
        Game.Run(1);
        Check.Has(Game.Level, "Not available", "off");
        Game.StopAudio();
    }

    public static void AnyNumberOfInputs()
    {
        Game.Start(Both);
        static string Choose(string value)
        {
            var entry = Game.Row("Input To Test").Entry;
            entry.BoxedValue = value;
            return (string)entry.BoxedValue;
        }
        foreach (int n in new[] { 1, 2, 100 })
        {
            Game.Apply("Enabled", false);
            Game.Inputs(n);
            Game.Apply("Enabled", true);
            Check.That(Game.Microphones == n + 1, $"{n} inputs: {Game.Microphones} microphones, with FMOD's own");
            Choose(n.ToString());
            Check.That(Choose((n + 1).ToString()) == "Loudest", "right of the last input is Loudest");
            Check.That(Choose("512") == n.ToString(), "left of Loudest is the last input");
            Check.Near(Game.Record(n - 1).Loudest, 0.5, "the last one records");
        }
        Game.StopAudio();
    }

    public static void InputBuffer()
    {
        Game.Start(Both);
        Game.Apply("InputBufferSize", 128);
        Check.Has(Game.Status, "10 inputs, buffer 128.", "accepted");
        Game.Flag("fixed1");
        Game.Apply("InputBufferSize", 64);
        Check.Has(Game.Status, "buffer 512 (the driver did not accept 64)", "refused");
        Game.StopAudio();
    }

    public static void DriversSwapRoles()
    {
        Game.Start(Both);
        Game.Apply("OutputDevice", Flow);
        Check.Has(Game.Status, $"Output: {Flow}, outputs 1-2. Microphones: same driver", "one driver for both");
        Game.Apply("OutputDevice", Vm);
        Check.Has(Game.Status, $"Output: {Vm}, outputs 1-2. Microphones: {Flow}", "apart again");
        Game.StopAudio();
    }

    public static void BusyDriver()
    {
        Game.Start($"OutputDevice = {Flow}");
        Game.Flag("busy0");
        Game.Apply("OutputDevice", Vm);
        Check.Has(Game.Status, "could not start", "problem");
        Check.Has(Game.Status, $"Output: {Flow}", "stays on what worked");
        Game.Flag("busy0", false);
        Game.Press("Apply Changes");
        Check.Has(Game.Status, $"ASIO active: Output: {Vm}", "works when free");
        Game.StopAudio();
    }

    public static void OutputBufferNeedsRestart()
    {
        Game.Start(Both);
        Game.Apply("OutputBufferSize", 128);
        Check.Has(Game.Status, "Restart needed", "status");
        Game.StopAudio();
        Game.StartAudio();
        Game.Press("Apply Changes");
        Check.Has(Game.Status, "ASIO active", "after a restart");
        Game.StopAudio();
    }

    public static void WrongSampleRate()
    {
        Game.Flag("norate");
        Game.Start($"OutputDevice = {Vm}");
        Check.Has(Game.Status, "Wrong sample rate", "status");
        Game.StopAudio();
    }

    public static void InputComesBack()
    {
        Game.Start(Both);
        Game.Sing(0);
        Game.Flag("gone1");
        Game.Run(5);
        Check.Has(Game.Status, "gives no sound", "unplugged");
        Check.Has(Game.Level, "Not available", "level");
        Game.Flag("gone1", false);
        Game.Run(5);
        Check.Has(Game.Status, "ASIO active", "plugged in again");
        Check.That(Game.Hears(0), "the same recording goes on");
        Game.StopSinging(0);

        Game.Flag("gone1");
        Game.Apply("InputBufferSize", 128);
        Game.Run(2);
        Check.Has(Game.Status, "It will be used as soon as it's available", "missing when applied");
        Game.Flag("gone1", false);
        Game.Run(4);
        Check.Has(Game.Status, "ASIO active", "found later");
        Game.StopAudio();
    }

    public static void UnplugInput()
    {
        Game.Start(Both);
        for (int i = 0; i < 6; i++)
        {
            if (i % 2 == 1) Game.Sing(0);
            Game.Flag("gone1"); Game.Run(i == 0 ? 20 : 4);
            Check.Has(Game.Status, "gives no sound", "unplugged");
            Game.Flag("gone1", false); Game.Run(5);
            Check.Has(Game.Status, "ASIO active", "back");
            if (i % 2 == 1) Game.StopSinging(0);
        }
        Game.StopAudio();
    }

    public static void UnplugBoth()
    {
        Game.Start(Both);
        for (int i = 0; i < 4; i++)
        {
            Game.Flag("gone0"); Game.Flag("gone1"); Game.Run(6);
            Check.Has(Game.Status, "Problem", "unplugged");
            Game.Flag("gone0", false); Game.Flag("gone1", false); Game.Run(8);
            Check.Has(Game.Status, "ASIO active", "back");
            Game.Press("Apply Changes");
        }
        Game.StopAudio();
    }

    public static void OutputComesBack()
    {
        Game.Start(Both);
        Game.Sing(0);
        Game.Flag("gone0");
        Game.Run(5);
        Check.Has(Game.Status, "plays through Windows for now", "stopped");
        Check.That(Game.FmodOutput != 7 && Game.Hears(0), "Windows audio, and the singer is still heard");
        Game.Flag("gone0", false);
        Game.Run(5);
        Check.Has(Game.Status, "when the game stops using the microphone", "waits for the singer");
        Check.That(Game.Hears(0), "the singer is still heard");
        Game.StopSinging(0);
        Game.Run(2);
        Check.Has(Game.Status, "ASIO active", "back after the song");
        Check.Near(Game.Record(0).Loudest, 0.1, "microphone works");

        Thread.Sleep(5000);
        Game.Run(3);
        Check.Has(Game.Status, "ASIO active", "a frozen game is not a lost driver");
        Game.StopAudio();
    }

    public static void OutputThatKeepsStopping()
    {
        Game.Start($"OutputDevice = {Vm}");
        Game.Flag("stall0");
        Game.Run(30);
        Check.Has(Game.Status, "keeps stopping", "gives up");
        Game.Flag("stall0", false);
        Game.Press("Apply Changes", 3);
        Check.Has(Game.Status, "ASIO active", "Apply Changes tries again");
        Game.StopAudio();
    }

    public static void OutputMissingAtStart()
    {
        Game.Flag("gone0");
        Game.Start(Both);
        Game.Run(3);
        Check.Has(Game.Status, "It will be used as soon as it's available", "missing");
        Game.Flag("gone0", false);
        Game.Run(5);
        Check.Has(Game.Status, "ASIO active", "found later");
        Game.StopAudio();
    }

    public static void DriverPanels()
    {
        Game.Start(Both);
        Game.Press("Open Output Driver Panel", 1);
        Game.Press("Open Input Driver Panel", 1);
        Check.That(Game.HasFlag("panel0") && Game.HasFlag("panel1"), "both open");
        Check.Has(Game.Status, "ASIO active", "sound goes on");
        Game.Flag("nopanel1");
        Game.Press("Open Input Driver Panel", 1);
        Check.Has(Game.Row("Open Input Driver Panel").Description, "has no control panel here", "none");
        Game.StopAudio();
    }

    public static void InstalledTwice()
    {
        Game.Copies = 2;
        Game.Start(Both);
        Game.Press("Apply Changes");
        Check.That(Game.Microphones == 11, $"microphones are added once: {Game.Microphones}");
        Check.Has(Game.Status, "ASIO active", "status");
        Game.StopAudio();
    }

    /// <summary>Run once for each TEST_FAIL: whatever goes wrong, the game must have sound.</summary>
    public static void StartFails()
    {
        Game.Start($"OutputDevice = {Vm}");
        Check.That(Game.FmodOutput != 7, $"FMOD plays without ASIO (output type {Game.FmodOutput})");
        Check.Has(Game.Status, "Problem", "status");
        Game.StopAudio();
    }
}
