// Stands in for the game's fmodstudio.dll. The core functions go to a real FMOD (TEST_DIR\fmod.dll);
// the few Studio functions the mod uses are imitated. TEST_FAIL makes the start go wrong:
//   refuse   ASIO isn't accepted as an output        nodrivers  no ASIO drivers are found
//   init     starting with ASIO fails                 initonce   and so does trying again at once
#include <stdio.h>
#include <windows.h>

typedef long long Arg;
typedef Arg (*Function)(Arg, Arg, Arg, Arg, Arg, Arg, Arg, Arg, Arg, Arg);
static HMODULE fmod;
static void *core;
static int asio, failed;

static Function find(const char *name) {
    char path[300];
    sprintf(path, "%s\\fmod.dll", getenv("TEST_DIR"));
    if (!fmod) fmod = LoadLibraryA(path);
    return (Function)GetProcAddress(fmod, name);
}
static int fails(const char *how) { const char *f = getenv("TEST_FAIL"); return f && !strcmp(f, how); }

#define EXPORT __declspec(dllexport)
#define PASS(name) \
    EXPORT Arg name(Arg a, Arg b, Arg c, Arg d, Arg e, Arg f, Arg g, Arg h, Arg i, Arg j) { \
        static Function real; \
        if (!real) real = find(#name); \
        return real(a, b, c, d, e, f, g, h, i, j); \
    }

PASS(FMOD5_System_GetOutput)
PASS(FMOD5_System_GetDriverInfo)
PASS(FMOD5_System_SetDriver)
PASS(FMOD5_System_GetDriver)
PASS(FMOD5_System_SetSoftwareFormat)
PASS(FMOD5_System_GetSoftwareFormat)
PASS(FMOD5_System_SetDSPBufferSize)
PASS(FMOD5_System_GetDSPBufferSize)
PASS(FMOD5_System_SetAdvancedSettings)
PASS(FMOD5_System_GetAdvancedSettings)
PASS(FMOD5_System_GetRecordNumDrivers)
PASS(FMOD5_System_GetRecordDriverInfo)
PASS(FMOD5_System_RecordStart)
PASS(FMOD5_System_RecordStop)
PASS(FMOD5_System_IsRecording)
PASS(FMOD5_System_GetRecordPosition)
PASS(FMOD5_System_CreateSound)
PASS(FMOD5_System_PlaySound)
PASS(FMOD5_System_GetMasterChannelGroup)
PASS(FMOD5_Sound_GetFormat)
PASS(FMOD5_Sound_GetLength)
PASS(FMOD5_Sound_GetDefaults)
PASS(FMOD5_Sound_Lock)
PASS(FMOD5_Sound_Unlock)
PASS(FMOD5_Sound_Release)
PASS(FMOD5_Channel_IsPlaying)
PASS(FMOD5_Channel_Stop)
PASS(FMOD5_ChannelGroup_GetDSPClock)
EXPORT int FMOD5_ChannelGroup_SetVolume(void *group, float volume) { return ((int (*)(void *, float))find("FMOD5_ChannelGroup_SetVolume"))(group, volume); }

EXPORT int FMOD5_System_SetOutput(void *system, int output) {
    if (output == 7 && fails("refuse")) return 48;
    asio = output == 7;
    return find("FMOD5_System_SetOutput")((Arg)system, output, 0, 0, 0, 0, 0, 0, 0, 0);
}
EXPORT int FMOD5_System_GetNumDrivers(void *system, int *count) {
    int result = find("FMOD5_System_GetNumDrivers")((Arg)system, (Arg)count, 0, 0, 0, 0, 0, 0, 0, 0);
    if (asio && fails("nodrivers")) *count = 0;
    return result;
}
// The version the game has: the mod checks it before it uses FMOD's advanced settings.
EXPORT int FMOD5_System_GetVersion(void *system, unsigned *version, unsigned *build) { *version = 0x20314; *build = 1; return 0; }

EXPORT int FMOD_Studio_System_GetCoreSystem(void *studio, void **out) { *out = core; return 0; }
EXPORT int FMOD_Studio_System_Initialize(void *studio, int channels, unsigned studioFlags, unsigned flags, void *extra) {
    if (asio && (fails("init") || fails("initonce"))) { failed = 1; return 51; }
    if (failed && fails("initonce")) { failed = 0; return 26; }
    return find("FMOD5_System_Init")((Arg)core, channels, flags, 0, 0, 0, 0, 0, 0, 0);
}
EXPORT int FMOD_Studio_System_Update(void *studio) { return find("FMOD5_System_Update")((Arg)core, 0, 0, 0, 0, 0, 0, 0, 0, 0); }
EXPORT int FMOD_Studio_System_Release(void *studio) { return find("FMOD5_System_Release")((Arg)core, 0, 0, 0, 0, 0, 0, 0, 0, 0); }

// Only for the tests.
EXPORT void *TestCreate(void) {
    const char *version = getenv("FMOD_VERSION");
    core = 0;
    find("FMOD5_System_Create")((Arg)&core, version ? strtol(version, 0, 16) : 0x20022, 0, 0, 0, 0, 0, 0, 0, 0);
    return core;
}
