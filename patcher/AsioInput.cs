using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using BepInEx.Logging;
using Microsoft.Win32;

namespace StageTourAsio;

/// <summary>
/// A small ASIO host that captures from one driver, separate from the one FMOD plays through (FMOD
/// can only run a single ASIO driver). Captures all the time once opened. ASIO callbacks carry no
/// context pointer, so only one instance can be open at once.
/// </summary>
internal sealed unsafe class AsioInput
{
    public const int RingSize = 1 << 16;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct BufferInfo { public int IsInput, Channel; public IntPtr Buffer0, Buffer1; }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct ChannelInfo { public int Channel, IsInput, IsActive, Group, Type; public fixed byte Name[32]; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Callbacks { public IntPtr BufferSwitch, RateChanged, Message, BufferSwitchTimeInfo; }

    private delegate void BufferSwitchFn(int index, int direct);
    private delegate void RateChangedFn(double rate);
    private delegate int MessageFn(int selector, int value, IntPtr message, IntPtr opt);
    private delegate IntPtr BufferSwitchTimeInfoFn(IntPtr time, int index, int direct);

    [DllImport("ole32")] private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, out IntPtr obj);
    [DllImport("user32")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32")] private static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr* handles, uint ms, uint wakeMask, uint flags);
    [DllImport("user32")] private static extern int PeekMessageW(out Msg msg, IntPtr window, uint min, uint max, uint remove);
    [DllImport("user32")] private static extern IntPtr DispatchMessageW(ref Msg msg);
    [StructLayout(LayoutKind.Sequential)] private struct Msg { public IntPtr Window; public uint Id; public IntPtr W, L; public uint Time; public int X, Y; }

    private static AsioInput _current;
    private static readonly BufferSwitchFn OnBuffer = (i, _) => _current?.Capture(i);
    private static readonly RateChangedFn OnRate = _ => _current?.RequestReset();
    private static readonly MessageFn OnMessage = (selector, value, _, _) => Message(selector, value);
    private static readonly BufferSwitchTimeInfoFn OnBufferTime = (_, i, _) => { _current?.Capture(i); return IntPtr.Zero; };

    private readonly ManualLogSource _log;
    private readonly AutoResetEvent _wake = new(false);
    private volatile bool _quit, _reset;
    /// <summary>Why the running driver gives no sound now, or null. It is retried until it works.</summary>
    public volatile string Lost;
    /// <summary>Lost was set or cleared. Called on the host thread.</summary>
    public Action Changed;
    private Thread _thread;

    // Driver state, touched only by the host thread (and read by the callback while running)
    private IntPtr _driver, _callbacks;
    private bool _buffersMade;
    private BufferInfo[] _infos;
    private int[] _types;
    private int _bufferSize, _wantedBuffer;

    public string Name { get; private set; }
    public string[] ChannelNames { get; private set; } = Array.Empty<string>();
    public double Rate { get; private set; }
    public int BufferSize => _bufferSize;
    /// <summary>From the microphone to us, as the driver reports it.</summary>
    public double LatencyMs { get; private set; }

    /// <summary>Latest samples of each channel; sample n is at index n % RingSize.</summary>
    public float[][] Rings { get; private set; }
    private long _written;
    public long Written => Volatile.Read(ref _written);
    /// <summary>Signalled after each captured block.</summary>
    public readonly AutoResetEvent Captured = new(false);

    private AsioInput(ManualLogSource log) => _log = log;

    public static string[] InstalledDrivers()
    {
        using RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\ASIO");
        return key?.GetSubKeyNames() ?? Array.Empty<string>();
    }

    /// <summary>The full registered name for a name or part of one, or null.</summary>
    public static string FindDriver(string wanted)
    {
        if (string.IsNullOrWhiteSpace(wanted)) return null;
        string[] names = InstalledDrivers();
        return names.FirstOrDefault(n => n.Equals(wanted, StringComparison.OrdinalIgnoreCase))
            ?? names.FirstOrDefault(n => n.Contains(wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The COM class id a driver is registered with; FMOD uses it as the device's GUID.</summary>
    public static Guid? ClassId(string name)
    {
        using RegistryKey key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\ASIO\{FindDriver(name) ?? name}");
        return Guid.TryParse(key?.GetValue("CLSID") as string, out Guid id) ? id : null;
    }

    /// <summary>The one FMOD lists first: it goes through the same registry key.</summary>
    public static Guid? FirstDriver() => InstalledDrivers() is { Length: > 0 } names ? ClassId(names[0]) : null;

    /// <summary>A new instance of a driver, not started. Returns a COM result, negative for failure.</summary>
    public static int Create(Guid clsid, out IntPtr driver)
    {
        int hr = CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref clsid, out driver); // ASIO uses the class id as interface id
        if (hr < 0) driver = IntPtr.Zero;
        return hr;
    }

    public static unsafe bool Initialize(IntPtr driver) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(void***)driver)[3])(driver, GetDesktopWindow()) != 0;

    /// <summary>Whether a driver would start now, tried with an instance that is let go at once.</summary>
    public static unsafe bool IsAvailable(string name)
    {
        if (ClassId(name) is not { } id || Create(id, out IntPtr driver) < 0) return false;
        try { return Initialize(driver); }
        finally { ((delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(void***)driver)[2])(driver); }
    }

    public static void PumpMessages()
    {
        while (PeekMessageW(out Msg msg, IntPtr.Zero, 0, 0, 1) != 0) DispatchMessageW(ref msg);
    }

    /// <summary>The name a class id is registered under, or null.</summary>
    public static string NameOf(Guid id) => InstalledDrivers().FirstOrDefault(n => ClassId(n) == id);

    /// <summary>Opens a driver and starts capturing. Null, and why, if that fails.</summary>
    public static AsioInput Open(string name, int buffer, ManualLogSource log, out string problem)
    {
        problem = null;
        var input = new AsioInput(log) { Name = name, _wantedBuffer = buffer };
        string error = "the driver did not answer within 10 seconds";
        using var ready = new ManualResetEventSlim();
        _current = input;
        input._thread = new Thread(() => input.Run(e => { error = e; ready.Set(); })) { IsBackground = true, Name = "ASIO input" };
        // Most ASIO drivers are apartment-threaded COM objects: one thread makes all the calls.
        input._thread.SetApartmentState(ApartmentState.STA);
        input._thread.Start();
        ready.Wait(10000);
        if (error == null) return input;

        problem = $"Could not open '{name}' for input: {error}";
        input._quit = true;
        input._wake.Set();
        return null;
    }

    public void Close()
    {
        _quit = true;
        _wake.Set();
        _thread.Join(3000);
    }

    // --- Host thread ---

    private void Run(Action<string> report)
    {
        DriverWatch.Ignore = true;
        string error;
        try { error = Start(); }
        catch (Exception e) { error = e.Message; }
        if (error != null) Shutdown();
        try { report(error); } catch (ObjectDisposedException) { } // the opener stopped waiting
        if (error != null) return;

        IntPtr handle = _wake.SafeWaitHandle.DangerousGetHandle();
        long seen = Written, seenAt = Environment.TickCount64, triedAt = 0, lostAt = 0;
        while (!_quit)
        {
            const uint allInput = 0x04FF, inputAvailable = 4;
            MsgWaitForMultipleObjectsEx(1, &handle, 500, allInput, inputAvailable);
            PumpMessages();
            if (_quit) break;

            long now = Environment.TickCount64;
            if (Written != seen)
            {
                seen = Written;
                seenAt = now;
                if (Lost != null && _driver != IntPtr.Zero)
                {
                    Lost = null;
                    _log.LogInfo($"'{Name}' is back");
                    Changed?.Invoke();
                }
            }
            bool asked = _reset;
            // Less often after a minute: it may stay away for the whole session.
            int pause = Lost != null && now - lostAt > 60000 ? 10000 : 3000;
            if (!asked && (now - seenAt < 2000 || now - triedAt < pause)) continue;
            _reset = false;
            if (asked) _log.LogInfo($"'{Name}' asked for a restart");
            Shutdown();
            triedAt = now;
            seen = Written; // nothing counts as "back" but new sound
            try { error = Start(); } catch (Exception e) { error = e.Message; }
            if (error != null) Shutdown();
            seenAt = Environment.TickCount64;
            if (Lost != null || error == null && asked) continue;
            lostAt = now;
            Lost = error ?? "it stopped sending sound";
            _log.LogWarning($"'{Name}' was lost ({Lost}). Trying again until it's back");
            Changed?.Invoke();
        }
        Shutdown();
        if (_current == this) _current = null;
    }

    private string Start()
    {
        if (ClassId(Name) is not { } clsid) return "it is not installed";
        int hr = Create(clsid, out _driver);
        if (hr < 0) { return $"Windows could not load it (0x{hr:X8})"; }
        IntPtr d = _driver;
        void** v = *(void***)d;

        if (!Initialize(d))
            return $"it refused to start ({ErrorText()}). It may be disconnected, or in use by another program";

        int inputs = 0, outputs = 0;
        int r = ((delegate* unmanaged[Stdcall]<IntPtr, int*, int*, int>)v[9])(d, &inputs, &outputs);
        if (r != 0 || inputs <= 0) return "it has no inputs";
        int count = inputs;
        // The channel list was already given to the game, so a restart can't change its length.
        if (Rings != null && count != Rings.Length) return "its number of inputs changed; restart the game";

        // Leave the device's own rate alone, other programs may be using it. The reader converts.
        double rate = 0;
        ((delegate* unmanaged[Stdcall]<IntPtr, double*, int>)v[13])(d, &rate);
        if (rate < 8000)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, double, int>)v[14])(d, 48000);
            rate = 48000;
        }

        int min, max, preferred = 0, granularity;
        r = ((delegate* unmanaged[Stdcall]<IntPtr, int*, int*, int*, int*, int>)v[11])(d, &min, &max, &preferred, &granularity);
        if (r != 0 || preferred <= 0 || preferred > RingSize / 4) return $"unusable buffer size {preferred} (ASIO error {r})";

        var types = new int[count];
        var names = new string[count];
        for (int i = 0; i < count; i++)
        {
            var ci = new ChannelInfo { Channel = i, IsInput = 1 };
            r = ((delegate* unmanaged[Stdcall]<IntPtr, ChannelInfo*, int>)v[18])(d, &ci);
            if (r != 0) return $"no information about input {i + 1} (ASIO error {r})";
            types[i] = ci.Type;
            if (BytesPerSample(ci.Type) == 0) return $"unsupported sample type {ci.Type}";
            ci.Name[31] = 0;
            names[i] = (Marshal.PtrToStringAnsi((IntPtr)ci.Name) ?? "").Trim();
        }

        _infos = Enumerable.Range(0, count).Select(i => new BufferInfo { IsInput = 1, Channel = i }).ToArray();
        _types = types;
        _bufferSize = _wantedBuffer > 0 ? Allowed(_wantedBuffer, min, Math.Min(max, RingSize / 4), preferred, granularity) : preferred;
        Rate = rate;
        ChannelNames = names;
        Rings ??= Enumerable.Range(0, count).Select(_ => new float[RingSize]).ToArray();

        if (_callbacks == IntPtr.Zero) _callbacks = Marshal.AllocHGlobal(sizeof(Callbacks));
        *(Callbacks*)_callbacks = new Callbacks
        {
            BufferSwitch = Marshal.GetFunctionPointerForDelegate(OnBuffer),
            RateChanged = Marshal.GetFunctionPointerForDelegate(OnRate),
            Message = Marshal.GetFunctionPointerForDelegate(OnMessage),
            BufferSwitchTimeInfo = Marshal.GetFunctionPointerForDelegate(OnBufferTime),
        };
        fixed (BufferInfo* infos = _infos)
        {
            var createBuffers = (delegate* unmanaged[Stdcall]<IntPtr, BufferInfo*, int, int, IntPtr, int>)v[19];
            r = createBuffers(d, infos, count, _bufferSize, _callbacks);
            if (r != 0 && _bufferSize != preferred)
            {
                // Some drivers only take the size from their control panel, or what another program already uses.
                _log.LogWarning($"'{Name}' refused a buffer of {_bufferSize}, using its own setting of {preferred}");
                _bufferSize = preferred;
                r = createBuffers(d, infos, count, _bufferSize, _callbacks);
            }
        }
        if (r != 0) return $"it could not create its buffers (ASIO error {r}, {ErrorText()}). Another program may be using it";
        _buffersMade = true;

        r = ((delegate* unmanaged[Stdcall]<IntPtr, int>)v[7])(d);
        if (r != 0) return $"it could not start (ASIO error {r}, {ErrorText()}). Another program may be using it";
        LatencyMs = DriverWatch.Ask(d, out _).InputMs;
        _log.LogInfo($"ASIO input is active: '{Name}', {rate:0} Hz, buffer {_bufferSize} ({_bufferSize * 1000 / rate:0.0} ms), {inputs} input(s), delay {LatencyMs:0.0} ms");
        return null;
    }

    /// <summary>The size nearest to the wanted one that the driver says it supports.</summary>
    private static int Allowed(int wanted, int min, int max, int preferred, int granularity)
    {
        if (min <= 0 || max < min) return preferred;
        if (granularity == 0) return min == max ? min : preferred;
        int best = min;
        for (long size = min; size <= max; size = granularity < 0 ? size * 2 : size + granularity)
            if (Math.Abs(size - wanted) < Math.Abs(best - wanted)) best = (int)size;
        return best;
    }

    private void Shutdown()
    {
        IntPtr d = _driver;
        if (d == IntPtr.Zero) return;
        _driver = IntPtr.Zero;
        void** v = *(void***)d;
        if (_buffersMade)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, int>)v[8])(d);
            ((delegate* unmanaged[Stdcall]<IntPtr, int>)v[20])(d);
            _buffersMade = false;
        }
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)v[2])(d);
    }

    private string ErrorText()
    {
        byte* text = stackalloc byte[256];
        text[0] = 0;
        void** v = *(void***)_driver;
        ((delegate* unmanaged[Stdcall]<IntPtr, byte*, void>)v[6])(_driver, text);
        text[255] = 0;
        string s = Marshal.PtrToStringAnsi((IntPtr)text)?.Trim();
        return string.IsNullOrEmpty(s) ? "no details from the driver" : s;
    }

    // --- Driver callbacks (any thread; must be quick and never throw) ---

    private void RequestReset() { _reset = true; _wake.Set(); }

    private static int Message(int selector, int value)
    {
        switch (selector)
        {
            case 1: return value is 1 or 2 or 3 or 5 or 6 ? 1 : 0; // which selectors we support
            case 2: return 2;                                      // ASIO version
            case 3: _current?.RequestReset(); return 1;            // driver wants a restart
            case 5: case 6: return 1;                              // resync, latency changed: nothing to do
            default: return 0;
        }
    }

    private void Capture(int half)
    {
        long at = _written;
        for (int c = 0; c < _infos.Length; c++)
        {
            byte* p = (byte*)(half == 0 ? _infos[c].Buffer0 : _infos[c].Buffer1);
            float[] ring = Rings[c];
            int type = _types[c];
            if (p == null) continue;
            for (int i = 0; i < _bufferSize; i++) ring[(at + i) & (RingSize - 1)] = Sample(p, i, type);
        }
        Volatile.Write(ref _written, at + _bufferSize);
        Captured.Set();
    }

    private static int BytesPerSample(int type) => type switch { 16 => 2, 17 => 3, 18 or 19 or 24 or 25 or 26 or 27 => 4, 20 => 8, _ => 0 };

    private static float Sample(byte* p, int i, int type) => type switch
    {
        16 => ((short*)p)[i] / 32768f,
        17 => (((p[i * 3] << 8) | (p[i * 3 + 1] << 16) | (p[i * 3 + 2] << 24)) >> 8) / 8388608f,
        18 => ((int*)p)[i] / 2147483648f,
        19 => ((float*)p)[i],
        20 => (float)((double*)p)[i],
        24 => ((int*)p)[i] / 32768f,   // 16 to 24 bits, right-aligned in 32
        25 => ((int*)p)[i] / 131072f,
        26 => ((int*)p)[i] / 524288f,
        27 => ((int*)p)[i] / 8388608f,
        _ => 0f,
    };
}
