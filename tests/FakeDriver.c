// Two fake ASIO drivers, 8 outputs each: 0 = "Voicemeeter Virtual ASIO", 1 = "FLOW ASIO Driver".
// Every input is a sine at 0.1; the last one is at 0.5. Tests steer them with files in TEST_DIR,
// where N is the driver's number:
//   goneN     unplugged: asks for a reset, stops calling back, and init fails
//   stallN    stops calling back until it's started again, init still works
//   busyN     refuses to create buffers
//   fixedN    only accepts its own buffer size
//   nopanelN  has no control panel
//   norate    stays at 44100 Hz
//   inputs    contains the number of inputs (10 without it)
// It writes panelN when its panel is opened, and peaksN (the 8 output peaks) when it stops.
#include <math.h>
#include <stdio.h>
#include <windows.h>

#pragma pack(push, 4)
typedef struct { int isInput, channel; void *buffers[2]; } BufferInfo;
typedef struct { int channel, isInput, isActive, group, type; char name[32]; } ChannelInfo;
#pragma pack(pop)
typedef struct {
    void (*bufferSwitch)(int, int);
    void (*rateChanged)(double);
    int (*message)(int, int, void *, double *);
    void *(*bufferSwitchTimeInfo)(void *, int, int);
} Callbacks;
typedef struct {
    void **vtable;
    int id, size, running, dead, refs, channels, inputs;
    double rate;
    BufferInfo info[600];
    Callbacks callbacks;
    HANDLE thread;
    float peaks[32];
} Driver;

static Driver drivers[2];
#define SELF Driver *d = (Driver *)self

static void path(char *text, const char *name, int id) {
    if (id < 0) sprintf(text, "%s\\%s", getenv("TEST_DIR"), name);
    else sprintf(text, "%s\\%s%d", getenv("TEST_DIR"), name, id);
}
static int flag(const char *name, int id) {
    char text[300];
    path(text, name, id);
    return GetFileAttributesA(text) != INVALID_FILE_ATTRIBUTES;
}
static FILE *open(const char *name, int id, const char *mode) {
    char text[300];
    path(text, name, id);
    return fopen(text, mode);
}

static HRESULT queryInterface(void *self, void *iid, void **out) { SELF; d->refs++; *out = d; return 0; }
static ULONG addRef(void *self) { SELF; return ++d->refs; }
static ULONG release(void *self) { SELF; return --d->refs; }
static int init(void *self, void *window) { SELF; return !flag("gone", d->id); }
static void driverName(void *self, char *text) { strcpy(text, "fake"); }
static int driverVersion(void *self) { return 1; }
static void errorMessage(void *self, char *text) { *text = 0; }

static DWORD WINAPI play(void *self) {
    SELF;
    long long position = 0;
    int half = 0;
    timeBeginPeriod(1);
    DWORD started = timeGetTime();
    while (d->running) {
        if (flag("gone", d->id) && !d->dead) { d->dead = 1; d->callbacks.message(3, 0, 0, 0); }
        if (flag("stall", d->id)) d->dead = 1;
        if (d->dead) { Sleep(20); continue; }
        for (int c = 0; c < d->channels; c++) {
            int *samples = d->info[c].buffers[half], channel = d->info[c].channel;
            if (d->info[c].isInput) {
                double volume = channel == d->inputs - 1 ? 0.5 : 0.1, step = 2 * M_PI * 250 * (channel % 30 + 1) / d->rate;
                for (int i = 0; i < d->size; i++) samples[i] = volume * sin(step * (position + i)) * 2147483647.0;
            } else
                for (int i = 0; i < d->size; i++) d->peaks[channel] = fmaxf(d->peaks[channel], fabs(samples[i] / 2147483648.0));
        }
        d->callbacks.bufferSwitch(half, 1);
        half ^= 1;
        position += d->size;
        while (d->running && (timeGetTime() - started) * d->rate / 1000 < position) Sleep(1);
    }
    return 0;
}
static int start(void *self) {
    SELF;
    d->dead = 0;
    d->running = 1;
    memset(d->peaks, 0, sizeof d->peaks);
    d->thread = CreateThread(0, 0, play, d, 0, 0);
    return 0;
}
static int stop(void *self) {
    SELF;
    if (!d->running) return 0;
    d->running = 0;
    WaitForSingleObject(d->thread, 2000);
    FILE *f = open("peaks", d->id, "w");
    for (int i = 0; i < 8; i++) fprintf(f, "%.2f ", d->peaks[i]);
    fclose(f);
    return 0;
}
static int getChannels(void *self, int *inputs, int *outputs) {
    SELF;
    FILE *f = open("inputs", -1, "r");
    d->inputs = 10;
    if (f) { fscanf(f, "%d", &d->inputs); fclose(f); }
    *inputs = d->inputs;
    *outputs = 8;
    return 0;
}
static int getLatencies(void *self, int *input, int *output) { SELF; *input = d->size + 160; *output = d->size + 480; return 0; }
static int getBufferSize(void *self, int *min, int *max, int *preferred, int *step) { SELF; *min = 64; *max = 2048; *preferred = d->id ? 512 : 480; *step = 8; return 0; }
static int canSampleRate(void *self, double rate) { return 0; }
static int getSampleRate(void *self, double *rate) { SELF; *rate = d->rate; return 0; }
static int setSampleRate(void *self, double rate) {
    SELF;
    int locked = flag("norate", -1);
    d->rate = locked ? 44100 : rate;
    return locked ? -995 : 0;
}
static int getChannelInfo(void *self, ChannelInfo *info) {
    info->type = 18; // 32-bit integers
    info->isActive = info->group = 0;
    sprintf(info->name, "%s %d", info->isInput ? "IN" : "OUT", info->channel + 1);
    return 0;
}
static int createBuffers(void *self, BufferInfo *info, int channels, int size, Callbacks *callbacks) {
    SELF;
    if (flag("busy", d->id) || (flag("fixed", d->id) && size != (d->id ? 512 : 480))) return -997;
    d->channels = channels;
    d->size = size;
    d->callbacks = *callbacks;
    for (int i = 0; i < channels; i++) {
        info[i].buffers[0] = VirtualAlloc(0, size * 8, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
        info[i].buffers[1] = VirtualAlloc(0, size * 8, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
        d->info[i] = info[i];
    }
    return 0;
}
static int disposeBuffers(void *self) { SELF; for (int i = 0; i < d->channels; i++) for (int h = 0; h < 2; h++) VirtualFree(d->info[i].buffers[h], 0, MEM_RELEASE); d->channels = 0; return 0; }
static int controlPanel(void *self) {
    SELF;
    if (flag("nopanel", d->id)) return -1000;
    fclose(open("panel", d->id, "w"));
    CreateWindowA("STATIC", "fake panel", WS_VISIBLE | WS_OVERLAPPEDWINDOW, 0, 0, 100, 50, 0, 0, 0, 0);
    return 0;
}
static int unsupported(void *self) { return -1000; }
static int outputReady(void *self) { return 0; }

static void *vtable[] = {queryInterface, addRef, release, init, driverName, driverVersion, errorMessage, start, stop, getChannels, getLatencies, getBufferSize,
    canSampleRate, getSampleRate, setSampleRate, unsupported, unsupported, unsupported, getChannelInfo, createBuffers, disposeBuffers, controlPanel, unsupported, outputReady};

typedef struct { void **vtable; int id; } Factory;
static HRESULT createInstance(void *self, void *outer, void *iid, void **out) {
    int id = ((Factory *)self)->id;
    Driver *d = &drivers[id];
    if (!d->vtable) { d->vtable = vtable; d->id = id; d->rate = 48000; }
    d->refs++;
    *out = d;
    return 0;
}
static HRESULT lockServer(void *self, int lock) { return 0; }
static HRESULT factoryQuery(void *self, void *iid, void **out) { *out = self; return 0; }
static ULONG one(void *self) { return 1; }
static void *factoryVtable[] = {factoryQuery, one, one, createInstance, lockServer};
static Factory factories[2] = {{factoryVtable, 0}, {factoryVtable, 1}};

__declspec(dllexport) HRESULT WINAPI DllGetClassObject(REFCLSID clsid, REFIID iid, void **out) { *out = &factories[clsid->Data1 & 1]; return 0; }
__declspec(dllexport) HRESULT WINAPI DllCanUnloadNow(void) { return drivers[0].refs + drivers[1].refs ? S_FALSE : S_OK; }
