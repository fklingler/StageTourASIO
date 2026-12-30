using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;

/// <summary>Does what the game does with FMOD and with the mod: starts it, updates it every frame, records a microphone.</summary>
internal static unsafe class Game
{
    private const string Lib = "fmodstudio";
    [DllImport(Lib)] private static extern IntPtr TestCreate();
    [DllImport(Lib)] private static extern int FMOD_Studio_System_Initialize(IntPtr studio, int channels, uint studioFlags, uint flags, IntPtr extra);
    [DllImport(Lib)] private static extern int FMOD_Studio_System_Update(IntPtr studio);
    [DllImport(Lib)] private static extern int FMOD_Studio_System_Release(IntPtr studio);
    [DllImport(Lib)] private static extern int FMOD5_System_SetOutput(IntPtr system, int output);
    [DllImport(Lib)] private static extern int FMOD5_System_GetOutput(IntPtr system, out int output);
    [DllImport(Lib)] private static extern int FMOD5_System_SetSoftwareFormat(IntPtr system, int rate, int mode, int speakers);
    [DllImport(Lib)] private static extern int FMOD5_System_SetDSPBufferSize(IntPtr system, uint length, int count);
    [DllImport(Lib)] private static extern int FMOD5_System_GetRecordNumDrivers(IntPtr system, out int count, out int connected);
    [DllImport(Lib)] private static extern int FMOD5_System_CreateSound(IntPtr system, IntPtr name, uint mode, int[] info, out IntPtr sound);
    [DllImport(Lib)] private static extern int FMOD5_System_RecordStart(IntPtr system, int id, IntPtr sound, int loop);
    [DllImport(Lib)] private static extern int FMOD5_System_RecordStop(IntPtr system, int id);
    [DllImport(Lib)] private static extern int FMOD5_System_GetRecordPosition(IntPtr system, int id, out uint position);
    [DllImport(Lib)] private static extern int FMOD5_Sound_Lock(IntPtr sound, uint offset, uint length, out IntPtr p1, out IntPtr p2, out uint l1, out uint l2);
    [DllImport(Lib)] private static extern int FMOD5_Sound_Release(IntPtr sound);

    private static readonly IntPtr Studio = (IntPtr)1;
    private static readonly string Dir = Environment.GetEnvironmentVariable("TEST_DIR");
    private static IntPtr _core;
    private static ModSettings.ModPage _page;
    private static ConfigFile _config;

    private sealed class Listener : ILogListener
    {
        public LogLevel LogLevelFilter => LogLevel.All;
        public void LogEvent(object sender, LogEventArgs e) => Console.WriteLine($"    [{e.Level}] {e.Data}");
        public void Dispose() { }
    }

    /// <summary>How many times the mod is installed.</summary>
    public static int Copies = 1;

    /// <param name="settings">Lines for the config file; none is a new install.</param>
    public static void Start(params string[] settings)
    {
        foreach (string f in Directory.GetFiles(Dir, "peaks*").Concat(Directory.GetFiles(Dir, "panel*"))) File.Delete(f);
        string config = Path.Combine(Dir, @"Game\BepInEx\config\community.stagetour.asio.cfg");
        Directory.CreateDirectory(Path.GetDirectoryName(config));
        File.Delete(config);
        if (settings.Length > 0) File.WriteAllText(config, "[ASIO]\n" + string.Join("\n", settings));

        MethodInfo setPath = typeof(Paths).GetMethod("SetExecutablePath", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        object[] args = setPath.GetParameters().Select(p => p.HasDefaultValue ? p.DefaultValue : null).ToArray();
        args[0] = Path.Combine(Dir, @"Game\G.exe");
        setPath.Invoke(null, args);
        Logger.Listeners.Add(new Listener());
        _ = typeof(ModSettings.ModSettingsApi).Assembly; // loaded, so the mod finds it
        NativeLibrary.SetDllImportResolver(typeof(Game).Assembly, (_, _, _) => NativeLibrary.Load(Path.Combine(Dir, @"Game\G_Data\Plugins\x86_64\fmodstudio.dll")));

        for (int i = 0; i < Copies; i++) new StageTourAsio.Patcher().Initialize();
        var plugin = new StageTourAsio.SettingsPlugin();
        plugin.Load();
        _config = plugin.Config;
        _page = ModSettings.TestPage.Build(_config);
        StartAudio();
        OpenPage();
    }

    public static void StartAudio()
    {
        static int Try(int output)
        {
            _core = TestCreate();
            FMOD5_System_SetOutput(_core, output);
            FMOD5_System_SetSoftwareFormat(_core, 48000, 3, 0);
            FMOD5_System_SetDSPBufferSize(_core, 480, 4);
            return FMOD_Studio_System_Initialize(Studio, 512, 0, 0, IntPtr.Zero);
        }
        int result = Try(0);
        if (result != 0) // FMOD's Unity code then starts a new system without sound
        {
            FMOD_Studio_System_Release(Studio);
            result = Try(2);
        }
        Check.That(result == 0, $"FMOD starts (result {result})");
        Run(0.3);
    }

    public static void StopAudio() => Check.That(FMOD_Studio_System_Release(Studio) == 0, "FMOD stops");
    public static int FmodOutput { get { FMOD5_System_GetOutput(_core, out int o); return o; } }
    public static int Microphones { get { FMOD5_System_GetRecordNumDrivers(_core, out int n, out _); return n; } }

    /// <summary>Lets the game run for a while.</summary>
    public static void Run(double seconds)
    {
        for (var end = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < end; Thread.Sleep(15)) FMOD_Studio_System_Update(Studio);
    }

    // --- The settings page ---

    public static void OpenPage() => ModSettings.TestPage.Toggle(true);
    public static void ClosePage() => ModSettings.TestPage.Toggle(false);
    public static ModSettings.SettingItem Row(string name) => _page.Items.First(i => i.Name == name);
    public static string[] Rows(string category) => _page.Items.Where(i => i.Category == category).Select(i => i.Name).ToArray();
    public static string Value(string row) => Row(row).ValueText();
    public static string Status => $"{Value("Status")}: {Row("Status").Description}";
    public static void Set(string key, object value) => _config["ASIO", key].BoxedValue = value;

    public static void Apply(string key, object value)
    {
        Set(key, value);
        Press("Apply Changes");
    }

    public static void Press(string button, double wait = 0.5)
    {
        Row(button).OnPress();
        Run(wait);
    }

    /// <summary>The live level without its colours.</summary>
    public static string Level
    {
        get
        {
            Run(0.4);
            return Regex.Replace(Value("Mic Level"), "<[^>]*>", "");
        }
    }

    // --- The fake drivers ---

    public static void Flag(string name, bool on = true)
    {
        string path = Path.Combine(Dir, name);
        if (on) File.WriteAllText(path, ""); else File.Delete(path);
    }

    public static bool HasFlag(string name) => File.Exists(Path.Combine(Dir, name));
    public static void Inputs(int count) => File.WriteAllText(Path.Combine(Dir, "inputs"), count.ToString());

    /// <summary>What a driver played, per output, from its last start to its last stop.</summary>
    public static double[] Peaks(int driver) => File.ReadAllText(Path.Combine(Dir, "peaks" + driver))
        .Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();

    // --- Singing ---

    private static IntPtr _sound;
    private const int Pcm16 = 2, Float = 5, Rate = 48000;

    public static void Sing(int microphone, int format = Pcm16)
    {
        int bytes = format == Float ? 4 : 2;
        var info = new int[80]; // FMOD_CREATESOUNDEXINFO
        info[0] = 224; info[1] = Rate * bytes; info[3] = 1; info[4] = Rate; info[5] = format;
        const uint loop = 2, twoD = 8, openUser = 0x400;
        Check.That(FMOD5_System_CreateSound(_core, IntPtr.Zero, loop | twoD | openUser, info, out _sound) == 0, "a sound to record into");
        Check.That(FMOD5_System_RecordStart(_core, microphone, _sound, 1) == 0, $"microphone {microphone} starts");
    }

    public static bool Hears(int microphone)
    {
        FMOD5_System_GetRecordPosition(_core, microphone, out uint before);
        Run(0.2);
        FMOD5_System_GetRecordPosition(_core, microphone, out uint after);
        return before != after;
    }

    public static void StopSinging(int microphone)
    {
        FMOD5_System_RecordStop(_core, microphone);
        FMOD5_Sound_Release(_sound);
    }

    /// <summary>Records for a while, reading only what's new each frame like the game. Returns the peak of the quietest and loudest frame.</summary>
    public static (double Quietest, double Loudest) Record(int microphone, bool asFloat = false)
    {
        Sing(microphone, asFloat ? Float : Pcm16);
        int bytes = asFloat ? 4 : 2;
        double low = 9, high = 0;
        uint last = 0;
        DateTime start = DateTime.UtcNow, end = start.AddSeconds(2.5);
        while (DateTime.UtcNow < end)
        {
            Run(0.015);
            FMOD5_System_GetRecordPosition(_core, microphone, out uint now);
            if (now == last) continue;
            FMOD5_Sound_Lock(_sound, 0, (uint)(Rate * bytes), out IntPtr p, out _, out _, out _);
            double peak = 0;
            for (; last != now; last = (last + 1) % Rate) peak = Math.Max(peak, Math.Abs(asFloat ? ((float*)p)[last] : ((short*)p)[last] / 32768.0));
            high = Math.Max(high, peak);
            if (DateTime.UtcNow > start.AddSeconds(0.4)) low = Math.Min(low, peak);
        }
        StopSinging(microphone);
        return (low, high);
    }
}

internal static class Check
{
    public static int Failures;

    public static void That(bool ok, string what)
    {
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
        if (!ok) Failures++;
    }

    public static void Near(double value, double expected, string what) => That(Math.Abs(value - expected) < 0.02, $"{what}: {value:0.000}, expected {expected:0.000}");
    public static void Has(string text, string part, string what) => That(text.Contains(part), $"{what}: \"{text}\" has \"{part}\"");
}
