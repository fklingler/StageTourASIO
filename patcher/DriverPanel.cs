using System;
using System.Runtime.InteropServices;
using System.Threading;
using BepInEx.Logging;

namespace StageTourAsio;

/// <summary>
/// Opens a driver's own control panel, through an extra instance on a separate thread: some drivers
/// don't return until their window is closed, which would freeze the game.
/// </summary>
internal static class DriverPanel
{
    private delegate bool WindowFn(IntPtr window, IntPtr data);
    [DllImport("user32")] private static extern bool EnumThreadWindows(uint thread, WindowFn callback, IntPtr data);
    [DllImport("user32")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();

    private static volatile ManualResetEventSlim _close;
    private static Thread _thread;

    public static void Open(string name, ManualLogSource log, Action<string> say)
    {
        Close();
        var close = _close = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            try { Run(name, close, say); }
            catch (Exception e) { log.LogWarning($"Driver panel: {e}"); say($"Could not open it: {e.Message}"); }
        }) { IsBackground = true, Name = "ASIO driver panel" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    /// <summary>Lets go of the driver, as some allow only one user.</summary>
    public static void Close()
    {
        _close?.Set();
        _thread?.Join(500);
        _thread = null;
    }

    private static unsafe void Run(string name, ManualResetEventSlim close, Action<string> say)
    {
        const string elsewhere = "Open it from the Windows notification area or the driver's own program instead.";
        if (AsioInput.ClassId(name) is not { } id) { say($"'{name}' is not installed."); return; }
        if (AsioInput.Create(id, out IntPtr driver) < 0) { say($"Windows could not load '{name}'."); return; }
        void** m = *(void***)driver;
        try
        {
            if (!AsioInput.Initialize(driver)) { say($"'{name}' is busy or disconnected. {elsewhere}"); return; }
            say($"Opening the panel of '{name}'. If you don't see it, it's behind the game: press Alt+Tab.");
            int result = ((delegate* unmanaged[Stdcall]<IntPtr, int>)m[21])(driver);
            if (result is not (0 or 0x3F4847A0)) { say($"'{name}' has no control panel here. {elsewhere}"); return; }

            // Its window, if it lives on this thread, needs us until it's closed. One in a program of its own may not show here.
            uint thread = GetCurrentThreadId();
            bool seen = false;
            for (int ms = 0; !close.IsSet; ms += 20)
            {
                AsioInput.PumpMessages();
                bool visible = false;
                EnumThreadWindows(thread, (w, _) =>
                {
                    if (!IsWindowVisible(w)) return true;
                    if (!seen) SetForegroundWindow(w);
                    return !(visible = seen = true);
                }, IntPtr.Zero);
                if (seen ? !visible : ms > 60000) break;
                Thread.Sleep(20);
            }
        }
        finally { ((delegate* unmanaged[Stdcall]<IntPtr, uint>)m[2])(driver); }
    }
}
