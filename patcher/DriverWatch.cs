using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using BepInEx.Logging;

namespace StageTourAsio;

/// <summary>
/// Learns the delay and the real sample rate of the driver FMOD plays through, which FMOD doesn't
/// tell. All instances of a driver share one table of methods: we replace its "start" by one that
/// calls the original, then asks. So it doesn't matter how FMOD creates its instance, which differs
/// between its versions.
/// </summary>
internal static unsafe class DriverWatch
{
    public readonly record struct Facts(double Rate, double InputMs, double OutputMs);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int StartFn(IntPtr self);
    [DllImport("kernel32", SetLastError = true)] private static extern int GetModuleHandleExW(uint flags, IntPtr address, out IntPtr module);

    private const int ReleaseMethod = 2, StartMethod = 7, LatenciesMethod = 10, GetRateMethod = 13;

    /// <summary>A method table we changed. Drivers from one maker can share it, so it also says which one is about to start.</summary>
    private sealed class Table { public IntPtr Start; public Guid Expected; }

    private static readonly Dictionary<IntPtr, Table> Tables = new();
    private static readonly ConcurrentDictionary<Guid, Facts> Known = new();
    private static readonly StartFn Start = OnStart; // kept alive: native code calls it
    private static ManualLogSource _log;

    /// <summary>Set on threads that start a driver for us rather than for FMOD.</summary>
    [ThreadStatic] public static bool Ignore;

    public static Facts? Of(Guid driver) => Known.TryGetValue(driver, out Facts f) ? f : null;

    /// <summary>Call before FMOD may start this driver.</summary>
    public static void Expect(Guid driver, ManualLogSource log)
    {
        _log = log;
        try
        {
            int hr = AsioInput.Create(driver, out IntPtr instance);
            if (hr < 0) { log.LogWarning($"Driver delay will be unknown: Windows could not load it (0x{hr:X8})"); return; }
            IntPtr table = *(IntPtr*)instance;
            lock (Tables)
            {
                if (!Tables.TryGetValue(table, out Table t))
                {
                    const uint pin = 1, fromAddress = 4; // keep the DLL loaded: its table now points to us
                    GetModuleHandleExW(pin | fromAddress, table, out _);
                    IntPtr* slot = (IntPtr*)table + StartMethod;
                    Tables[table] = t = new Table { Start = *slot, Expected = driver };
                    uint old = ExportHook.Protect((IntPtr)slot, 8, ExportHook.PAGE_READWRITE);
                    *slot = Marshal.GetFunctionPointerForDelegate(Start);
                    ExportHook.Protect((IntPtr)slot, 8, old);
                }
                t.Expected = driver;
            }
            ((delegate* unmanaged[Stdcall]<IntPtr, uint>)((void**)table)[ReleaseMethod])(instance);
        }
        catch (Exception e) { log.LogWarning($"Driver delay will be unknown: {e.Message}"); }
    }

    private static int OnStart(IntPtr driver)
    {
        Table t;
        lock (Tables) t = Tables[*(IntPtr*)driver];
        int result = ((delegate* unmanaged[Stdcall]<IntPtr, int>)t.Start)(driver);
        if (result != 0 || Ignore) return result;
        try
        {
            Guid id = t.Expected;
            Known[id] = Ask(driver, out string answer);
            _log.LogInfo($"FMOD started '{AsioInput.NameOf(id)}', which reports: {answer}");
        }
        catch (Exception e) { _log.LogWarning($"Driver delay: {e.Message}"); }
        return result;
    }

    /// <summary>For a started driver. Zero where it gives no answer.</summary>
    public static Facts Ask(IntPtr driver, out string answer)
    {
        void** m = *(void***)driver;
        double rate = 0;
        int input = 0, output = 0;
        int r1 = ((delegate* unmanaged[Stdcall]<IntPtr, double*, int>)m[GetRateMethod])(driver, &rate);
        int r2 = ((delegate* unmanaged[Stdcall]<IntPtr, int*, int*, int>)m[LatenciesMethod])(driver, &input, &output);
        answer = $"{rate:0} Hz{(r1 == 0 ? "" : $" (error {r1})")}, delay in {input} / out {output} samples{(r2 == 0 ? "" : $" (error {r2})")}";
        if (r1 != 0 || rate < 1000) return default;
        if (r2 != 0) return new Facts(rate, 0, 0);
        return new Facts(rate, Math.Max(0, input) * 1000 / rate, Math.Max(0, output) * 1000 / rate);
    }
}
