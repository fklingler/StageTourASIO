using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace StageTourAsio;

/// <summary>The few FMOD C functions we need, bound to the game's own fmodstudio library.</summary>
internal static class Fmod
{
    private const string Lib = "fmodstudio";

    public const int OK = 0;
    public const int OUTPUT_AUTODETECT = 0, OUTPUT_NOSOUND = 2, OUTPUT_ASIO = 7;
    public const int ERR_INVALID_PARAM = 31, ERR_OUTPUT_INIT = 51, ERR_RECORD = 57;
    public const int FORMAT_PCM16 = 2, FORMAT_PCM24 = 3, FORMAT_PCM32 = 4, FORMAT_FLOAT = 5;
    public const uint TIMEUNIT_PCM = 2, DRIVER_CONNECTED = 1, DRIVER_DEFAULT = 2;
    public const int SPEAKER_NONE = -1, SPEAKER_FRONT_LEFT = 0, SPEAKER_FRONT_RIGHT = 1;

    /// <summary>Loads the game's copy of FMOD. The game later gets this same instance.</summary>
    public static IntPtr LoadLibrary(string path)
    {
        IntPtr handle = NativeLibrary.Load(path);
        NativeLibrary.SetDllImportResolver(typeof(Fmod).Assembly, (name, _, _) => name == Lib ? handle : IntPtr.Zero);
        return handle;
    }

    [DllImport(Lib)] public static extern int FMOD_Studio_System_GetCoreSystem(IntPtr studio, out IntPtr core);
    [DllImport(Lib)] public static extern int FMOD5_System_GetVersion(IntPtr system, out uint version, out uint build);
    [DllImport(Lib)] public static extern int FMOD5_System_SetOutput(IntPtr system, int output);
    [DllImport(Lib)] public static extern int FMOD5_System_GetOutput(IntPtr system, out int output);
    [DllImport(Lib)] public static extern int FMOD5_System_GetNumDrivers(IntPtr system, out int count);
    [DllImport(Lib)] public static extern int FMOD5_System_GetDriverInfo(IntPtr system, int id, byte[] name, int nameLen, out Guid guid, out int rate, out int speakerMode, out int channels);
    [DllImport(Lib)] public static extern int FMOD5_System_SetDriver(IntPtr system, int driver);
    [DllImport(Lib)] public static extern int FMOD5_System_GetDriver(IntPtr system, out int driver);
    [DllImport(Lib)] public static extern int FMOD5_System_SetSoftwareFormat(IntPtr system, int rate, int speakerMode, int rawSpeakers);
    [DllImport(Lib)] public static extern int FMOD5_System_GetSoftwareFormat(IntPtr system, out int rate, out int speakerMode, out int rawSpeakers);
    [DllImport(Lib)] public static extern int FMOD5_System_SetDSPBufferSize(IntPtr system, uint length, int count);
    [DllImport(Lib)] public static extern int FMOD5_System_GetDSPBufferSize(IntPtr system, out uint length, out int count);
    [DllImport(Lib)] public static extern int FMOD5_System_SetAdvancedSettings(IntPtr system, ref AdvancedSettings settings);
    [DllImport(Lib)] public static extern int FMOD5_System_GetAdvancedSettings(IntPtr system, ref AdvancedSettings settings);
    [DllImport(Lib)] public static extern int FMOD5_System_GetRecordNumDrivers(IntPtr system, out int count, out int connected);
    [DllImport(Lib)] public static extern int FMOD5_System_GetRecordDriverInfo(IntPtr system, int id, byte[] name, int nameLen, out Guid guid, out int rate, out int speakerMode, out int channels, out uint state);
    [DllImport(Lib)] public static extern int FMOD5_Sound_GetFormat(IntPtr sound, out int type, out int format, out int channels, out int bits);
    [DllImport(Lib)] public static extern int FMOD5_Sound_GetLength(IntPtr sound, out uint length, uint unit);
    [DllImport(Lib)] public static extern int FMOD5_Sound_GetDefaults(IntPtr sound, out float frequency, out int priority);
    [DllImport(Lib)] public static extern int FMOD5_Sound_Lock(IntPtr sound, uint offset, uint length, out IntPtr ptr1, out IntPtr ptr2, out uint len1, out uint len2);
    [DllImport(Lib)] public static extern int FMOD5_Sound_Unlock(IntPtr sound, IntPtr ptr1, IntPtr ptr2, uint len1, uint len2);
    [DllImport(Lib)] public static extern int FMOD5_Sound_Release(IntPtr sound);
    [DllImport(Lib)] public static extern int FMOD5_System_CreateSound(IntPtr system, byte[] nameUtf8, uint mode, IntPtr exInfo, out IntPtr sound);
    [DllImport(Lib)] public static extern int FMOD5_System_CreateSound(IntPtr system, IntPtr name, uint mode, ref CreateSoundExInfo exInfo, out IntPtr sound);
    [DllImport(Lib)] public static extern int FMOD5_System_PlaySound(IntPtr system, IntPtr sound, IntPtr group, int paused, out IntPtr channel);
    [DllImport(Lib)] public static extern int FMOD5_Channel_IsPlaying(IntPtr channel, out int playing);
    [DllImport(Lib)] public static extern int FMOD5_System_GetMasterChannelGroup(IntPtr system, out IntPtr group);
    [DllImport(Lib)] public static extern int FMOD5_ChannelGroup_GetDSPClock(IntPtr group, out ulong clock, out ulong parentClock);
    [DllImport(Lib)] public static extern int FMOD5_System_GetRecordPosition(IntPtr system, int id, out uint position);
    [DllImport(Lib)] public static extern int FMOD5_ChannelGroup_SetVolume(IntPtr group, float volume);
    [DllImport(Lib)] public static extern int FMOD5_Channel_Stop(IntPtr channel);
    [DllImport(Lib)] public static extern int FMOD5_System_RecordStart(IntPtr system, int id, IntPtr sound, int loop);
    [DllImport(Lib)] public static extern int FMOD5_System_RecordStop(IntPtr system, int id);
    [DllImport(Lib)] public static extern int FMOD5_System_IsRecording(IntPtr system, int id, out int recording);

    public const uint MODE_LOOP_OFF = 1, MODE_LOOP_NORMAL = 2, MODE_2D = 8, MODE_CREATESAMPLE = 0x100, MODE_OPENUSER = 0x400;

    /// <summary>FMOD_CREATESOUNDEXINFO (2.03). Only the first fields are used, the rest stays zero.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct CreateSoundExInfo
    {
        public int cbsize;
        public uint length, fileoffset;
        public int numchannels, defaultfrequency, format;
        public uint decodebuffersize;
        public int initialsubsound, numsubsounds;
        public IntPtr inclusionlist;
        public int inclusionlistnum;
        public IntPtr pcmread, pcmsetpos, nonblock, dlsname, encryptionkey;
        public int maxpolyphony;
        public IntPtr userdata;
        public int suggestedsoundtype;
        public IntPtr fileuseropen, fileuserclose, fileuserread, fileuserseek, fileuserasyncread, fileuserasynccancel, fileuserdata;
        public int filebuffersize, channelorder;
        public IntPtr initialsoundgroup;
        public uint initialseekposition, initialseekpostype;
        public int ignoresetfilesystem;
        public uint audioqueuepolicy, minmidigranularity;
        public int nonblockthreadid;
        public IntPtr fsbguid;
    }

    /// <summary>FMOD_ADVANCEDSETTINGS as laid out in FMOD 2.03, the version the game ships.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct AdvancedSettings
    {
        public int cbSize, maxMPEGCodecs, maxADPCMCodecs, maxXMACodecs, maxVorbisCodecs, maxAT9Codecs, maxFADPCMCodecs, maxOpusCodecs;
        public int ASIONumChannels;
        public IntPtr ASIOChannelList, ASIOSpeakerList;
        public float vol0virtualvol;
        public uint defaultDecodeBufferSize;
        public ushort profilePort;
        public uint geometryMaxFadeTime;
        public float distanceFilterCenterFreq;
        public int reverb3Dinstance, DSPBufferPoolSize, resamplerMethod;
        public uint randomSeed;
        public int maxConvolutionThreads, maxSpatialObjects;
    }

    public readonly record struct Device(int Id, string Name, int Rate, int Channels, Guid Guid, bool IsDefault);

    /// <summary>What we record from a device of FMOD's: all it has, up to the 32 that fit in one FMOD sound.</summary>
    public static int FmodChannels(Device d) => Math.Clamp(d.Channels, 1, 32);

    public static List<Device> OutputDevices(IntPtr system)
    {
        var list = new List<Device>();
        if (FMOD5_System_GetNumDrivers(system, out int n) != OK) return list;
        var buf = new byte[256];
        for (int i = 0; i < n; i++)
            if (FMOD5_System_GetDriverInfo(system, i, buf, buf.Length, out Guid guid, out int rate, out _, out int ch) == OK)
                list.Add(new Device(i, Text(buf), rate, ch, guid, false));
        return list;
    }

    public static List<Device> InputDevices(IntPtr system)
    {
        var list = new List<Device>();
        if (FMOD5_System_GetRecordNumDrivers(system, out int n, out _) != OK) return list;
        var buf = new byte[256];
        for (int i = 0; i < n; i++)
            if (FMOD5_System_GetRecordDriverInfo(system, i, buf, buf.Length, out Guid guid, out int rate, out _, out int ch, out uint state) == OK && (state & DRIVER_CONNECTED) != 0)
                list.Add(new Device(i, Text(buf), rate, ch, guid, (state & DRIVER_DEFAULT) != 0));
        return list;
    }

    private static string Text(byte[] buf)
    {
        int len = Array.IndexOf(buf, (byte)0);
        return Encoding.UTF8.GetString(buf, 0, len < 0 ? buf.Length : len);
    }
}
