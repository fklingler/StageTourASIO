using System;
using System.Threading;

namespace StageTourAsio;

/// <summary>
/// Waits, on its own thread, for a driver that can't be used now: device unplugged, or a program
/// such as Voicemeeter not running yet. Only counts if the driver was seen unavailable first: one
/// that says it's fine but still won't play would otherwise be tried, and interrupt the sound, forever.
/// </summary>
internal sealed class DriverProbe
{
    private readonly string _name;
    private readonly ManualResetEventSlim _quit = new();
    private readonly Thread _thread;
    private readonly Action _changed;
    private volatile bool _back;

    /// <summary>The driver was seen unavailable, and will be used when that ends.</summary>
    public volatile bool Waiting;

    public DriverProbe(string name, bool knownUnavailable, Action changed)
    {
        _name = name;
        _changed = changed;
        Waiting = knownUnavailable;
        _thread = new Thread(() => Run(knownUnavailable)) { IsBackground = true, Name = "ASIO reconnect" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    /// <summary>True once, when the driver can be used again. The probe has let go of it and has ended by then.</summary>
    public bool TakeBack()
    {
        if (!_back || !_thread.Join(0)) return false;
        _back = false;
        return true;
    }

    public void Stop()
    {
        _quit.Set();
        _thread.Join(500);
    }

    private void Run(bool wasUnavailable)
    {
        // Less often after a minute: it may stay away for the whole session.
        for (int tries = 0; !_quit.Wait(!wasUnavailable ? 500 : tries < 30 ? 2000 : 10000); tries++)
        {
            bool available;
            try { available = AsioInput.IsAvailable(_name); }
            catch { available = false; }
            if (available && wasUnavailable) { _back = true; return; }
            if (available) return; // it fails for another reason: leave it to the player
            if (wasUnavailable) continue;
            wasUnavailable = Waiting = true;
            _changed();
        }
    }
}
