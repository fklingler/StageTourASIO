using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace StageTourAsio;

/// <summary>
/// Redirects functions a DLL exports by editing its export table, so that GetProcAddress returns our
/// function. IL2CPP looks FMOD's functions up that way on first use, which is always after a patcher
/// has run. FMOD's own code is never modified and the original addresses stay callable. Inline hooks
/// don't work here: they crash on the first call into the original function.
/// </summary>
internal sealed unsafe class ExportHook
{
    private const uint MEM_COMMIT_RESERVE = 0x3000;
    public const uint PAGE_READWRITE = 0x04, PAGE_EXECUTE_READ = 0x20;
    private const int StubSize = 16;

    [DllImport("kernel32", SetLastError = true)] private static extern IntPtr VirtualAlloc(IntPtr address, nuint size, uint type, uint protect);
    [DllImport("kernel32", SetLastError = true)] private static extern int VirtualProtect(IntPtr address, nuint size, uint protect, out uint old);

    private readonly byte* _module;
    private readonly uint _moduleSize;
    private readonly Dictionary<string, IntPtr> _slots = new(); // name -> its entry in the address table
    private readonly List<(IntPtr Slot, IntPtr Target)> _pending = new();
    private static readonly List<Delegate> KeepAlive = new();

    public ExportHook(IntPtr module)
    {
        _module = (byte*)module;
        byte* pe = _module + *(int*)(_module + 0x3C);
        if (*(ushort*)_module != 0x5A4D || *(uint*)pe != 0x4550 || *(ushort*)(pe + 24) != 0x20B)
            throw new InvalidOperationException("not a 64-bit Windows DLL");
        _moduleSize = *(uint*)(pe + 24 + 56);
        uint exports = *(uint*)(pe + 24 + 112);
        if (exports == 0) throw new InvalidOperationException("the DLL has no exports");

        byte* dir = _module + exports;
        uint count = *(uint*)(dir + 24);
        uint* functions = (uint*)(_module + *(uint*)(dir + 28));
        uint* names = (uint*)(_module + *(uint*)(dir + 32));
        ushort* ordinals = (ushort*)(_module + *(uint*)(dir + 36));
        for (uint i = 0; i < count; i++)
            _slots[Marshal.PtrToStringAnsi((IntPtr)(_module + names[i]))] = (IntPtr)(functions + ordinals[i]);
    }

    /// <summary>Queues a redirection and returns the original function. Nothing changes until Apply.</summary>
    public T Add<T>(string name, T target) where T : Delegate
    {
        if (!_slots.TryGetValue(name, out IntPtr slot)) throw new EntryPointNotFoundException(name);
        KeepAlive.Add(target);
        _pending.Add((slot, Marshal.GetFunctionPointerForDelegate(target)));
        return Marshal.GetDelegateForFunctionPointer<T>((IntPtr)(_module + *(uint*)slot));
    }

    public void Apply()
    {
        // Table entries are 32-bit offsets from the module, so they can only reach nearby memory:
        // point them at small jumps placed just above the module.
        byte* stubs = AllocateAbove();
        for (int i = 0; i < _pending.Count; i++)
        {
            byte* p = stubs + i * StubSize;
            p[0] = 0x48; p[1] = 0xB8; *(IntPtr*)(p + 2) = _pending[i].Target; // mov rax, target
            p[10] = 0xFF; p[11] = 0xE0;                                       // jmp rax
        }
        Protect((IntPtr)stubs, (nuint)(_pending.Count * StubSize), PAGE_EXECUTE_READ);

        // Make every entry writable before changing the first, so a failure leaves all of them alone.
        var old = new uint[_pending.Count];
        for (int i = 0; i < _pending.Count; i++) old[i] = Protect(_pending[i].Slot, 4, PAGE_READWRITE);
        for (int i = 0; i < _pending.Count; i++) *(uint*)_pending[i].Slot = (uint)(stubs + i * StubSize - _module);
        for (int i = _pending.Count - 1; i >= 0; i--) VirtualProtect(_pending[i].Slot, 4, old[i], out _);
    }

    private byte* AllocateAbove()
    {
        const ulong step = 0x100000;
        ulong start = ((ulong)_module + _moduleSize + step - 1) & ~(step - 1);
        for (ulong a = start; a - (ulong)_module < 0xFFF00000; a += step)
        {
            IntPtr p = VirtualAlloc((IntPtr)a, 4096, MEM_COMMIT_RESERVE, PAGE_READWRITE);
            if (p != IntPtr.Zero) return (byte*)p;
        }
        throw new OutOfMemoryException("no free memory near the FMOD library");
    }

    public static uint Protect(IntPtr address, nuint size, uint protect)
    {
        if (VirtualProtect(address, size, protect, out uint old) == 0)
            throw new InvalidOperationException($"VirtualProtect failed ({Marshal.GetLastWin32Error()})");
        return old;
    }
}
