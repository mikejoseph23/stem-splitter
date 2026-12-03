/* stemcapturewin: WASAPI process loopback capture behind StemSplitter.Platform's WindowsCaptureProvider.
 *
 * What it does
 * ------------
 * One capture is one process loopback audio client (ActivateAudioInterfaceAsync on "VAD\Process_Loopback" with
 * AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK, Windows 10 version 2004 and later). A capture thread drains the client
 * on its event into a lock-free single-producer single-consumer ring of stereo float frames at 44.1 kHz, which managed
 * code reads with scw_read. Windows converts from whatever the processes play (AUTOCONVERTPCM), so the ring is always
 * 44.1 kHz stereo float32 and follows the default output device by itself.
 *
 *   app      INCLUDE the target process tree. Target the app's top process: a browser plays from a child process,
 *            and the tree holds it.
 *   system   EXCLUDE this process's tree: everything Windows plays except Stem Splitter itself, so the separated stems
 *            never feed back into the capture.
 *
 * Loopback never silences the source: Windows has no "muted when tapped". scw_set_app_mute changes the mute of a
 * process's audio sessions (the Volume Mixer's mute); README.md says what that does to a process loopback.
 *
 * miniaudio's process loopback (0.11.26) does not work on desktop Windows: it activates the virtual device through
 * IMMDevice::Activate, which refuses it (E_INVALIDARG on Windows 11 26H2). Process loopback needs
 * ActivateAudioInterfaceAsync, so this file talks to WASAPI directly and does not use miniaudio.
 *
 * scw_list_sessions lists the audio sessions of every active output device (process id, state, current peak), which is
 * how the provider finds the apps that are playing.
 *
 * Threads: the capture thread is the ring's producer and touches only atomics and the ring; one managed reader calls
 * scw_read; scw_get_stats and scw_poll_events may be called from any thread; open, start, stop and close are serialized
 * by the caller. Nothing calls back into managed code.
 *
 * Conventions: functions return 0 (SCW_OK) or a negative SCW_E_*; counts are non-negative ints. Bump SCW_ABI_VERSION
 * together with WindowsCaptureNative.AbiVersion whenever a signature, a constant or a struct changes.
 */

#define COBJMACROS
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <audiopolicy.h>
#include <endpointvolume.h>
#include <stdatomic.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <stdio.h>

#define SCW_API __declspec(dllexport)

#define SCW_ABI_VERSION 1

#define SCW_OK          0
#define SCW_E_FAIL     -1
#define SCW_E_BAD_ARG  -3
#define SCW_E_OOM      -6
#define SCW_E_STATE    -7
#define SCW_E_COM      -9

#define SCW_RATE 44100
#define SCW_ERR_MAX 512
#define SCW_BUFFER_HNS 2000000   /* the audio client's buffer: 200 ms in 100 ns units */
#define SCW_ACTIVATE_WAIT_MS 10000

/* scw_poll_events bits */
#define SCW_EV_STOPPED      1   /* the capture stopped on its own (device invalidated, or an error); start it again or reopen */
#define SCW_EV_DISCONTINUITY 2  /* Windows reported a gap in the captured audio */

/* Session states, as IAudioSessionControl reports them. */
#define SCW_SESSION_INACTIVE 0
#define SCW_SESSION_ACTIVE   1
#define SCW_SESSION_EXPIRED  2

/* The ids this file uses, spelled out so nothing depends on which import library or SDK header defines them. */
static const GUID SCW_CLSID_MMDeviceEnumerator   = {0xBCDE0395, 0xE52F, 0x467C, {0x8E, 0x3D, 0xC4, 0x57, 0x92, 0x91, 0x69, 0x2E}};
static const GUID SCW_IID_IMMDeviceEnumerator    = {0xA95664D2, 0x9614, 0x4F35, {0xA7, 0x46, 0xDE, 0x8D, 0xB6, 0x36, 0x17, 0xE6}};
static const GUID SCW_IID_IAudioSessionManager2  = {0x77AA99A0, 0x1BD6, 0x484F, {0x8B, 0xC7, 0x2C, 0x65, 0x4C, 0x9A, 0x9B, 0x6F}};
static const GUID SCW_IID_IAudioSessionControl2  = {0xBFB7FF88, 0x7239, 0x4FC9, {0x8F, 0xA2, 0x07, 0xC9, 0x50, 0xBE, 0x9C, 0x6D}};
static const GUID SCW_IID_IAudioMeterInformation = {0xC02216F6, 0x8C67, 0x4B5B, {0x9D, 0x00, 0xD0, 0x08, 0xE7, 0x3E, 0x00, 0x64}};
static const GUID SCW_IID_ISimpleAudioVolume     = {0x87CE5498, 0x68D6, 0x44E5, {0x92, 0x15, 0x6D, 0xA4, 0x7E, 0xF8, 0x83, 0xD8}};
static const GUID SCW_IID_IAudioClient           = {0x1CB9AD4C, 0xDBFA, 0x4C32, {0xB1, 0x78, 0xC2, 0xF5, 0x68, 0xA7, 0x03, 0xB2}};
static const GUID SCW_IID_IAudioCaptureClient    = {0xC8ADBD64, 0xE71E, 0x48A0, {0xA4, 0xDE, 0x18, 0x5C, 0x39, 0x5C, 0xD3, 0x17}};
static const GUID SCW_IID_IUnknown               = {0x00000000, 0x0000, 0x0000, {0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46}};
static const GUID SCW_IID_IAgileObject           = {0x94EA2B94, 0xE9CC, 0x49E0, {0xC0, 0xFF, 0xEE, 0x64, 0xCA, 0x8F, 0x5B, 0x90}};
static const GUID SCW_IID_ActivateHandler        = {0x41D949AB, 0x9862, 0x444A, {0x80, 0xF6, 0xC2, 0x61, 0x33, 0x4D, 0xA5, 0xEB}};

/* AUDIOCLIENT_ACTIVATION_PARAMS (audioclientactivationparams.h), spelled out for older SDKs. */
typedef struct {
    DWORD ActivationType;       /* 1 = AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK */
    DWORD TargetProcessId;
    DWORD ProcessLoopbackMode;  /* 0 = include the target process tree, 1 = exclude it */
} scw_activation_params;

/* ---------------------------------------------------------------- clock */

static int64_t now_ns(void)
{
    static LARGE_INTEGER freq; /* written once, the same value from every thread */
    LARGE_INTEGER t;
    if (freq.QuadPart == 0) QueryPerformanceFrequency(&freq);
    QueryPerformanceCounter(&t);
    return (int64_t)((double)t.QuadPart * 1e9 / (double)freq.QuadPart);
}

static inline uint32_t f2u(float f) { uint32_t u; memcpy(&u, &f, 4); return u; }
static inline float u2f(uint32_t u) { float f; memcpy(&f, &u, 4); return f; }

static void put_error(char* err, int errcap, const char* what, HRESULT hr)
{
    if (err == NULL || errcap <= 0) return;
    const char* name = NULL;
    switch ((unsigned long)hr) {
        case 0x80070057UL: name = "invalid argument; Windows older than 10 version 2004 has no process loopback"; break;
        case 0x80070005UL: name = "access denied"; break;
        case 0x88890004UL: name = "the audio device is gone"; break;
        case 0x80070490UL: name = "not found"; break;
        case 0x800401F0UL: name = "COM is not initialized"; break;
        case 0x80004001UL: name = "not implemented on this Windows"; break;
        case 0x80070102UL: name = "Windows did not answer in time"; break;
        default: break;
    }
    if (name != NULL) snprintf(err, (size_t)errcap, "%s (0x%08lX, %s)", what, (unsigned long)hr, name);
    else snprintf(err, (size_t)errcap, "%s (0x%08lX)", what, (unsigned long)hr);
}

/* ---------------------------------------------------------------- activation */

/* IActivateAudioInterfaceCompletionHandler, agile (Windows calls it on a worker thread): it only signals an event. */
typedef struct {
    IActivateAudioInterfaceCompletionHandlerVtbl* lpVtbl;
    LONG refs;
    HANDLE done;
} activate_handler;

static HRESULT STDMETHODCALLTYPE h_query(IActivateAudioInterfaceCompletionHandler* self, REFIID riid, void** out)
{
    if (out == NULL) return E_POINTER;
    if (IsEqualIID(riid, &SCW_IID_IUnknown) || IsEqualIID(riid, &SCW_IID_ActivateHandler) || IsEqualIID(riid, &SCW_IID_IAgileObject)) {
        *out = self;
        InterlockedIncrement(&((activate_handler*)self)->refs);
        return S_OK;
    }
    *out = NULL;
    return E_NOINTERFACE;
}

static ULONG STDMETHODCALLTYPE h_addref(IActivateAudioInterfaceCompletionHandler* self)
{
    return (ULONG)InterlockedIncrement(&((activate_handler*)self)->refs);
}

static ULONG STDMETHODCALLTYPE h_release(IActivateAudioInterfaceCompletionHandler* self)
{
    activate_handler* h = (activate_handler*)self;
    LONG left = InterlockedDecrement(&h->refs);
    if (left == 0) {
        CloseHandle(h->done);
        free(h);
    }
    return (ULONG)left;
}

static HRESULT STDMETHODCALLTYPE h_completed(IActivateAudioInterfaceCompletionHandler* self, IActivateAudioInterfaceAsyncOperation* op)
{
    (void)op;
    SetEvent(((activate_handler*)self)->done);
    return S_OK;
}

static IActivateAudioInterfaceCompletionHandlerVtbl handler_vtbl = { h_query, h_addref, h_release, h_completed };

/* Activates a process loopback IAudioClient. */
static HRESULT activate_process_loopback(DWORD pid, int exclude, IAudioClient** client)
{
    *client = NULL;
    activate_handler* h = (activate_handler*)calloc(1, sizeof(activate_handler));
    if (h == NULL) return E_OUTOFMEMORY;
    h->lpVtbl = &handler_vtbl;
    h->refs = 1;
    h->done = CreateEventW(NULL, TRUE, FALSE, NULL);
    if (h->done == NULL) { free(h); return HRESULT_FROM_WIN32(GetLastError()); }

    scw_activation_params params;
    params.ActivationType = 1;
    params.TargetProcessId = pid;
    params.ProcessLoopbackMode = exclude ? 1 : 0;
    PROPVARIANT pv;
    PropVariantInit(&pv);
    pv.vt = VT_BLOB;
    pv.blob.cbSize = sizeof(params);
    pv.blob.pBlobData = (BYTE*)&params;

    IActivateAudioInterfaceAsyncOperation* op = NULL;
    HRESULT hr = ActivateAudioInterfaceAsync(L"VAD\\Process_Loopback", &SCW_IID_IAudioClient, &pv,
                                             (IActivateAudioInterfaceCompletionHandler*)h, &op);
    if (SUCCEEDED(hr)) {
        if (WaitForSingleObject(h->done, SCW_ACTIVATE_WAIT_MS) != WAIT_OBJECT_0) {
            hr = HRESULT_FROM_WIN32(WAIT_TIMEOUT);
        } else {
            HRESULT result = E_FAIL;
            IUnknown* unk = NULL;
            hr = IActivateAudioInterfaceAsyncOperation_GetActivateResult(op, &result, &unk);
            if (SUCCEEDED(hr)) hr = result;
            if (SUCCEEDED(hr) && unk != NULL) hr = IUnknown_QueryInterface(unk, &SCW_IID_IAudioClient, (void**)client);
            if (unk != NULL) IUnknown_Release(unk);
        }
    }
    if (op != NULL) IActivateAudioInterfaceAsyncOperation_Release(op);
    h_release((IActivateAudioInterfaceCompletionHandler*)h);
    return hr;
}

/* ---------------------------------------------------------------- capture */

typedef struct scw_stats {
    int64_t callbacks;        /* packets taken from Windows so far */
    int64_t frames;           /* frames delivered by Windows */
    int64_t overrun_frames;   /* frames dropped because the ring was full (the reader fell behind) */
    int64_t now_ns;           /* the shim's monotonic clock, now */
    int64_t last_callback_ns; /* when the last packet arrived (0: never) */
    int64_t last_nonzero_ns;  /* when the last non-zero sample arrived (0: never) */
    int64_t silent_packets;   /* packets Windows flagged as silent */
    float   peak;             /* largest absolute sample since the previous scw_get_stats */
    int32_t running;          /* 1 while the capture thread runs */
} scw_stats;

typedef struct scw_capture {
    IAudioClient* client;
    IAudioCaptureClient* capture;
    HANDLE ready;                  /* the audio client's event */
    HANDLE thread;
    _Atomic int stop;
    _Atomic int running;

    float* ring;                   /* stereo frames */
    uint64_t cap;                  /* frames */
    _Atomic uint64_t w;            /* frames ever written (producer) */
    _Atomic uint64_t r;            /* frames ever read (consumer) */
    float* zeros;                  /* a silent packet's frames */
    uint32_t zeros_frames;
    float* scratch;                /* scaled frames on their way into the ring */
    uint32_t scratch_frames;
    _Atomic uint32_t gain_bits;    /* the gain every captured sample gets (1 unless the source is turned down) */
    _Atomic int64_t zero_until_ns; /* packets arriving before this are written as silence */

    _Atomic int64_t callbacks;
    _Atomic int64_t frames;
    _Atomic int64_t overrun_frames;
    _Atomic int64_t last_callback_ns;
    _Atomic int64_t last_nonzero_ns;
    _Atomic int64_t silent_packets;
    _Atomic uint32_t peak_bits;
    _Atomic int events;
} scw_capture;

static void ring_put(scw_capture* c, const float* src, uint32_t count)
{
    uint64_t w = atomic_load_explicit(&c->w, memory_order_relaxed);
    uint64_t r = atomic_load_explicit(&c->r, memory_order_acquire);
    uint64_t space = c->cap - (w - r);
    uint64_t todo = count < space ? count : space;
    uint64_t at = w % c->cap;
    uint64_t first = c->cap - at;
    if (first > todo) first = todo;
    memcpy(c->ring + at * 2, src, (size_t)first * 2 * sizeof(float));
    if (todo > first) memcpy(c->ring, src + first * 2, (size_t)(todo - first) * 2 * sizeof(float));
    atomic_store_explicit(&c->w, w + todo, memory_order_release);
    if (todo < count) atomic_fetch_add_explicit(&c->overrun_frames, (int64_t)(count - todo), memory_order_relaxed);
}

static void put_zeros(scw_capture* c, uint32_t count)
{
    uint32_t left = count;
    while (left > 0) {
        uint32_t n = left < c->zeros_frames ? left : c->zeros_frames;
        ring_put(c, c->zeros, n);
        left -= n;
    }
}

/* Scales by the gain (clamped to full scale) through the scratch buffer, then into the ring. */
static void put_scaled(scw_capture* c, const float* data, uint32_t count, float gain)
{
    uint32_t done = 0;
    while (done < count) {
        uint32_t n = count - done < c->scratch_frames ? count - done : c->scratch_frames;
        const float* src = data + (size_t)done * 2;
        for (uint32_t i = 0; i < n * 2; i++) {
            float v = src[i] * gain;
            c->scratch[i] = v > 1.0f ? 1.0f : v < -1.0f ? -1.0f : v;
        }
        ring_put(c, c->scratch, n);
        done += n;
    }
}

static void take_packet(scw_capture* c, const float* data, uint32_t count, DWORD flags)
{
    int64_t t = now_ns();
    float gain = u2f(atomic_load_explicit(&c->gain_bits, memory_order_relaxed));
    if (flags & AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY) atomic_fetch_or(&c->events, SCW_EV_DISCONTINUITY);
    if (t < atomic_load_explicit(&c->zero_until_ns, memory_order_relaxed)) {
        /* A volume change is settling: audio from before it would come out at the wrong gain. */
        put_zeros(c, count);
    } else if ((flags & AUDCLNT_BUFFERFLAGS_SILENT) || data == NULL) {
        atomic_fetch_add_explicit(&c->silent_packets, 1, memory_order_relaxed);
        put_zeros(c, count);
    } else {
        float peak = 0.0f;
        for (uint32_t i = 0; i < count * 2; i++) {
            float a = data[i] < 0 ? -data[i] : data[i];
            if (a > peak) peak = a;
        }
        if (peak > 0.0f) atomic_store_explicit(&c->last_nonzero_ns, t, memory_order_relaxed);
        peak *= gain;
        if (peak > 1.0f) peak = 1.0f;
        uint32_t nv = f2u(peak);
        uint32_t cur = atomic_load_explicit(&c->peak_bits, memory_order_relaxed);
        while (nv > cur && !atomic_compare_exchange_weak_explicit(&c->peak_bits, &cur, nv, memory_order_relaxed, memory_order_relaxed)) { }
        if (gain == 1.0f) ring_put(c, data, count);
        else put_scaled(c, data, count, gain);
    }
    atomic_fetch_add_explicit(&c->frames, (int64_t)count, memory_order_relaxed);
    atomic_store_explicit(&c->last_callback_ns, t, memory_order_relaxed);
    atomic_fetch_add_explicit(&c->callbacks, 1, memory_order_release);
}

static DWORD WINAPI capture_thread(LPVOID arg)
{
    scw_capture* c = (scw_capture*)arg;
    HRESULT init = CoInitializeEx(NULL, COINIT_MULTITHREADED);
    int failed = 0;
    while (!atomic_load(&c->stop)) {
        DWORD wait = WaitForSingleObject(c->ready, 200);
        if (atomic_load(&c->stop)) break;
        if (wait != WAIT_OBJECT_0 && wait != WAIT_TIMEOUT) { failed = 1; break; }
        for (;;) {
            UINT32 next = 0;
            HRESULT hr = IAudioCaptureClient_GetNextPacketSize(c->capture, &next);
            if (FAILED(hr)) { failed = 1; break; }
            if (next == 0) break;
            BYTE* data = NULL;
            UINT32 count = 0;
            DWORD flags = 0;
            hr = IAudioCaptureClient_GetBuffer(c->capture, &data, &count, &flags, NULL, NULL);
            if (FAILED(hr)) { failed = 1; break; }
            if (hr == S_OK && count > 0) take_packet(c, (const float*)data, count, flags);
            IAudioCaptureClient_ReleaseBuffer(c->capture, count);
        }
        if (failed) break;
    }
    atomic_store(&c->running, 0);
    if (failed) atomic_fetch_or(&c->events, SCW_EV_STOPPED);
    if (SUCCEEDED(init)) CoUninitialize();
    return 0;
}

SCW_API int scw_abi_version(void) { return SCW_ABI_VERSION; }
SCW_API int scw_stats_size(void) { return (int)sizeof(scw_stats); }

SCW_API void scw_close(scw_capture* c);

/* Opens (does not start) a process loopback capture: with exclude 0 the process tree of pid, with exclude 1 everything
 * but it. ring_seconds sizes the ring. Returns NULL and a sentence in err when Windows refuses. Takes up to 10 s. */
SCW_API scw_capture* scw_open(uint32_t pid, int exclude, int ring_seconds, char* err, int errcap)
{
    if (err != NULL && errcap > 0) err[0] = 0;
    if (pid == 0) { if (err != NULL && errcap > 0) snprintf(err, (size_t)errcap, "no process id"); return NULL; }
    if (ring_seconds <= 0 || ring_seconds > 120) ring_seconds = 8;
    HRESULT init = CoInitializeEx(NULL, COINIT_MULTITHREADED);
    int ok_init = SUCCEEDED(init);

    scw_capture* c = (scw_capture*)calloc(1, sizeof(scw_capture));
    if (c == NULL) goto oom;
    c->cap = (uint64_t)SCW_RATE * (uint64_t)ring_seconds;
    c->ring = (float*)calloc((size_t)c->cap * 2, sizeof(float));
    c->zeros_frames = 4096;
    c->zeros = (float*)calloc((size_t)c->zeros_frames * 2, sizeof(float));
    c->scratch_frames = 4096;
    c->scratch = (float*)calloc((size_t)c->scratch_frames * 2, sizeof(float));
    if (c->ring == NULL || c->zeros == NULL || c->scratch == NULL) goto oom;
    atomic_store(&c->gain_bits, f2u(1.0f));

    HRESULT hr = activate_process_loopback(pid, exclude, &c->client);
    if (FAILED(hr)) { put_error(err, errcap, "Windows refused the process loopback capture", hr); goto fail; }

    WAVEFORMATEX wf;
    memset(&wf, 0, sizeof wf);
    wf.wFormatTag = WAVE_FORMAT_IEEE_FLOAT;
    wf.nChannels = 2;
    wf.nSamplesPerSec = SCW_RATE;
    wf.wBitsPerSample = 32;
    wf.nBlockAlign = (WORD)(wf.nChannels * wf.wBitsPerSample / 8);
    wf.nAvgBytesPerSec = wf.nSamplesPerSec * wf.nBlockAlign;
    hr = IAudioClient_Initialize(c->client, AUDCLNT_SHAREMODE_SHARED,
                                 AUDCLNT_STREAMFLAGS_LOOPBACK | AUDCLNT_STREAMFLAGS_EVENTCALLBACK | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM,
                                 SCW_BUFFER_HNS, 0, &wf, NULL);
    if (FAILED(hr)) { put_error(err, errcap, "The loopback capture could not be set up", hr); goto fail; }
    c->ready = CreateEventW(NULL, FALSE, FALSE, NULL);
    if (c->ready == NULL) { put_error(err, errcap, "No event for the capture", HRESULT_FROM_WIN32(GetLastError())); goto fail; }
    hr = IAudioClient_SetEventHandle(c->client, c->ready);
    if (FAILED(hr)) { put_error(err, errcap, "The loopback capture refused its event", hr); goto fail; }
    hr = IAudioClient_GetService(c->client, &SCW_IID_IAudioCaptureClient, (void**)&c->capture);
    if (FAILED(hr)) { put_error(err, errcap, "The loopback capture has no capture client", hr); goto fail; }
    if (ok_init) CoUninitialize();
    return c;

oom:
    if (err != NULL && errcap > 0) snprintf(err, (size_t)errcap, "out of memory");
fail:
    scw_close(c);
    if (ok_init) CoUninitialize();
    return NULL;
}

SCW_API int scw_start(scw_capture* c)
{
    if (c == NULL || c->client == NULL) return SCW_E_BAD_ARG;
    if (atomic_load(&c->running)) return SCW_OK;
    if (c->thread != NULL) { WaitForSingleObject(c->thread, INFINITE); CloseHandle(c->thread); c->thread = NULL; }
    atomic_store(&c->stop, 0);
    atomic_store(&c->running, 1);
    c->thread = CreateThread(NULL, 0, capture_thread, c, 0, NULL);
    if (c->thread == NULL) { atomic_store(&c->running, 0); return SCW_E_FAIL; }
    HRESULT hr = IAudioClient_Start(c->client);
    if (FAILED(hr) && hr != AUDCLNT_E_NOT_STOPPED) {
        atomic_store(&c->stop, 1);
        SetEvent(c->ready);
        WaitForSingleObject(c->thread, INFINITE);
        CloseHandle(c->thread);
        c->thread = NULL;
        return SCW_E_FAIL;
    }
    return SCW_OK;
}

SCW_API int scw_stop(scw_capture* c)
{
    if (c == NULL || c->client == NULL) return SCW_E_BAD_ARG;
    IAudioClient_Stop(c->client);
    if (c->thread != NULL) {
        atomic_store(&c->stop, 1);
        SetEvent(c->ready);
        WaitForSingleObject(c->thread, INFINITE);
        CloseHandle(c->thread);
        c->thread = NULL;
    }
    atomic_store(&c->running, 0);
    return SCW_OK;
}

SCW_API void scw_close(scw_capture* c)
{
    if (c == NULL) return;
    if (c->client != NULL) scw_stop(c);
    if (c->capture != NULL) IAudioCaptureClient_Release(c->capture);
    if (c->client != NULL) IAudioClient_Release(c->client);
    if (c->ready != NULL) CloseHandle(c->ready);
    free(c->ring);
    free(c->zeros);
    free(c->scratch);
    free(c);
}

/* Sets the gain applied to every captured sample from now on (the result is clamped to full scale), and writes silence
 * for every packet that arrives in the next settle_ms milliseconds. Turning the source's session volume down to v and
 * the gain up to 1/v gives the original level back while the source is nearly inaudible; the settle time covers audio
 * Windows rendered before the volume change, which would otherwise come out 1/v too loud. */
SCW_API int scw_set_gain(scw_capture* c, float gain, int settle_ms)
{
    if (c == NULL || !(gain > 0.0f) || gain > 100000.0f || settle_ms < 0) return SCW_E_BAD_ARG;
    if (settle_ms > 0) atomic_store(&c->zero_until_ns, now_ns() + (int64_t)settle_ms * 1000000);
    atomic_store(&c->gain_bits, f2u(gain));
    return SCW_OK;
}

/* Reads up to max_frames stereo frames (2 * max_frames floats). Returns frames read. Non-blocking. */
SCW_API int scw_read(scw_capture* c, float* out, int max_frames)
{
    if (c == NULL || out == NULL || max_frames <= 0 || c->cap == 0) return 0;
    uint64_t r = atomic_load_explicit(&c->r, memory_order_relaxed);
    uint64_t w = atomic_load_explicit(&c->w, memory_order_acquire);
    uint64_t avail = w - r;
    uint64_t todo = (uint64_t)max_frames < avail ? (uint64_t)max_frames : avail;
    uint64_t at = r % c->cap;
    uint64_t first = c->cap - at;
    if (first > todo) first = todo;
    memcpy(out, c->ring + at * 2, (size_t)first * 2 * sizeof(float));
    if (todo > first) memcpy(out + first * 2, c->ring, (size_t)(todo - first) * 2 * sizeof(float));
    atomic_store_explicit(&c->r, r + todo, memory_order_release);
    return (int)todo;
}

SCW_API int scw_get_stats(scw_capture* c, scw_stats* s)
{
    if (c == NULL || s == NULL) return SCW_E_BAD_ARG;
    s->callbacks = atomic_load_explicit(&c->callbacks, memory_order_acquire);
    s->frames = atomic_load_explicit(&c->frames, memory_order_relaxed);
    s->overrun_frames = atomic_load_explicit(&c->overrun_frames, memory_order_relaxed);
    s->last_callback_ns = atomic_load_explicit(&c->last_callback_ns, memory_order_relaxed);
    s->last_nonzero_ns = atomic_load_explicit(&c->last_nonzero_ns, memory_order_relaxed);
    s->silent_packets = atomic_load_explicit(&c->silent_packets, memory_order_relaxed);
    s->peak = u2f(atomic_exchange_explicit(&c->peak_bits, 0, memory_order_relaxed));
    s->running = atomic_load(&c->running);
    s->now_ns = now_ns();
    return SCW_OK;
}

/* Returns and clears the SCW_EV_* bits raised since the last call. */
SCW_API int scw_poll_events(scw_capture* c)
{
    if (c == NULL) return 0;
    return atomic_exchange(&c->events, 0);
}

/* The shim's monotonic clock, in nanoseconds (the clock scw_get_stats uses). */
SCW_API int64_t scw_now_ns(void) { return now_ns(); }

/* ---------------------------------------------------------------- sessions */

typedef struct scw_session {
    uint32_t pid;             /* 0 for a session shared by several processes */
    int32_t state;            /* SCW_SESSION_* */
    int32_t system_sounds;    /* 1 for the Windows system sounds session */
    float peak;               /* the session's current peak meter, 0 to 1 (-1 when it cannot be read) */
} scw_session;

typedef int (*session_visit)(IAudioSessionControl* control, IAudioSessionControl2* control2, DWORD pid, void* user);

/* Calls visit for every session of every active output device until it returns non-zero. Returns SCW_OK or SCW_E_COM. */
static int each_session(session_visit visit, void* user)
{
    HRESULT init = CoInitializeEx(NULL, COINIT_MULTITHREADED);
    int ok_init = SUCCEEDED(init); /* RPC_E_CHANGED_MODE: an STA thread; COM is usable, just not ours to uninitialize */
    IMMDeviceEnumerator* devices = NULL;
    IMMDeviceCollection* list = NULL;
    int rc = SCW_E_COM;
    HRESULT hr = CoCreateInstance(&SCW_CLSID_MMDeviceEnumerator, NULL, CLSCTX_ALL, &SCW_IID_IMMDeviceEnumerator, (void**)&devices);
    if (FAILED(hr)) goto done;
    hr = IMMDeviceEnumerator_EnumAudioEndpoints(devices, eRender, DEVICE_STATE_ACTIVE, &list);
    if (FAILED(hr)) goto done;
    UINT n = 0;
    IMMDeviceCollection_GetCount(list, &n);
    rc = SCW_OK;
    int stop = 0;
    for (UINT i = 0; i < n && !stop; i++) {
        IMMDevice* device = NULL;
        IAudioSessionManager2* manager = NULL;
        IAudioSessionEnumerator* sessions = NULL;
        if (FAILED(IMMDeviceCollection_Item(list, i, &device))) continue;
        if (SUCCEEDED(IMMDevice_Activate(device, &SCW_IID_IAudioSessionManager2, CLSCTX_ALL, NULL, (void**)&manager))
            && SUCCEEDED(IAudioSessionManager2_GetSessionEnumerator(manager, &sessions))) {
            int count = 0;
            IAudioSessionEnumerator_GetCount(sessions, &count);
            for (int k = 0; k < count && !stop; k++) {
                IAudioSessionControl* control = NULL;
                IAudioSessionControl2* control2 = NULL;
                if (FAILED(IAudioSessionEnumerator_GetSession(sessions, k, &control))) continue;
                if (SUCCEEDED(IAudioSessionControl_QueryInterface(control, &SCW_IID_IAudioSessionControl2, (void**)&control2))) {
                    DWORD pid = 0;
                    if (IAudioSessionControl2_GetProcessId(control2, &pid) != S_OK) pid = 0; /* several processes share it */
                    stop = visit(control, control2, pid, user);
                    IAudioSessionControl2_Release(control2);
                }
                IAudioSessionControl_Release(control);
            }
        }
        if (sessions) IAudioSessionEnumerator_Release(sessions);
        if (manager) IAudioSessionManager2_Release(manager);
        IMMDevice_Release(device);
    }
done:
    if (list) IMMDeviceCollection_Release(list);
    if (devices) IMMDeviceEnumerator_Release(devices);
    if (ok_init) CoUninitialize();
    return rc;
}

typedef struct { scw_session* out; int cap; int n; } list_state;

static int visit_list(IAudioSessionControl* control, IAudioSessionControl2* control2, DWORD pid, void* user)
{
    list_state* st = (list_state*)user;
    if (st->n >= st->cap) return 1;
    scw_session* s = &st->out[st->n++];
    AudioSessionState state = AudioSessionStateInactive;
    IAudioSessionControl_GetState(control, &state);
    s->pid = pid;
    s->state = state == AudioSessionStateActive ? SCW_SESSION_ACTIVE : state == AudioSessionStateExpired ? SCW_SESSION_EXPIRED : SCW_SESSION_INACTIVE;
    s->system_sounds = IAudioSessionControl2_IsSystemSoundsSession(control2) == S_OK ? 1 : 0;
    s->peak = -1.0f;
    IAudioMeterInformation* meter = NULL;
    if (SUCCEEDED(IAudioSessionControl_QueryInterface(control, &SCW_IID_IAudioMeterInformation, (void**)&meter))) {
        float p = 0;
        if (SUCCEEDED(IAudioMeterInformation_GetPeakValue(meter, &p))) s->peak = p;
        IAudioMeterInformation_Release(meter);
    }
    return 0;
}

/* Fills out with up to cap sessions. Returns how many, or SCW_E_COM when the session list cannot be read. */
SCW_API int scw_list_sessions(scw_session* out, int cap)
{
    if (out == NULL || cap <= 0) return SCW_E_BAD_ARG;
    list_state st = { out, cap, 0 };
    int rc = each_session(visit_list, &st);
    return rc == SCW_OK ? st.n : rc;
}

SCW_API int scw_session_size(void) { return (int)sizeof(scw_session); }

typedef struct { DWORD pid; BOOL mute; int changed; } mute_state;

static int visit_mute(IAudioSessionControl* control, IAudioSessionControl2* control2, DWORD pid, void* user)
{
    (void)control2;
    mute_state* st = (mute_state*)user;
    if (pid != st->pid) return 0;
    ISimpleAudioVolume* volume = NULL;
    if (SUCCEEDED(IAudioSessionControl_QueryInterface(control, &SCW_IID_ISimpleAudioVolume, (void**)&volume))) {
        if (SUCCEEDED(ISimpleAudioVolume_SetMute(volume, st->mute, NULL))) st->changed++;
        ISimpleAudioVolume_Release(volume);
    }
    return 0;
}

/* Sets the mute of every audio session of one process (the Volume Mixer's mute). Returns how many sessions changed. */
SCW_API int scw_set_app_mute(uint32_t pid, int mute)
{
    if (pid == 0) return SCW_E_BAD_ARG;
    mute_state st = { (DWORD)pid, mute ? TRUE : FALSE, 0 };
    int rc = each_session(visit_mute, &st);
    return rc == SCW_OK ? st.changed : rc;
}

typedef struct { DWORD pid; float set; float previous; int changed; } volume_state;

static int visit_volume(IAudioSessionControl* control, IAudioSessionControl2* control2, DWORD pid, void* user)
{
    (void)control2;
    volume_state* st = (volume_state*)user;
    if (pid != st->pid) return 0;
    ISimpleAudioVolume* volume = NULL;
    if (SUCCEEDED(IAudioSessionControl_QueryInterface(control, &SCW_IID_ISimpleAudioVolume, (void**)&volume))) {
        float level = -1.0f;
        if (st->previous < 0 && SUCCEEDED(ISimpleAudioVolume_GetMasterVolume(volume, &level))) st->previous = level;
        if (st->set >= 0 && SUCCEEDED(ISimpleAudioVolume_SetMasterVolume(volume, st->set, NULL))) st->changed++;
        ISimpleAudioVolume_Release(volume);
    }
    return 0;
}

/* Reads (set < 0) or sets (0 to 1) the volume of every audio session of one process (the Volume Mixer's slider, a linear
 * gain). *previous gets the first session's level before any change (-1 when the process has no session). Returns how
 * many sessions changed. */
SCW_API int scw_app_volume(uint32_t pid, float set, float* previous)
{
    if (pid == 0 || set > 1.0f) return SCW_E_BAD_ARG;
    volume_state st = { (DWORD)pid, set, -1.0f, 0 };
    int rc = each_session(visit_volume, &st);
    if (previous != NULL) *previous = st.previous;
    return rc == SCW_OK ? st.changed : rc;
}
