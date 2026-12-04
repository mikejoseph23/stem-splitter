// M15 capture spike: a Core Audio process tap plus a private aggregate device behind a flat C ABI.
//
// Not product code. M17 part B turns the parts of this that worked into libstemcapture (see docs/live-capture-results.md).
//
// Threads:
//   - the aggregate device's IO proc (realtime): copies the tap's input into a single-producer single-consumer ring of
//     interleaved float frames and appends one timing record per callback; atomics only, no lock, no allocation.
//   - Core Audio property listeners (a private serial dispatch queue): format, device, default-output and process-list
//     changes are appended to an event list under a mutex.
//   - the .NET reader: scp_tap_read / scp_tap_read_timing / scp_poll_event.
//
// Also here, for the latency measurement and the "own playback is not captured" check: a tiny output generator on the
// default output device (scp_out_*), which records when each click it plays was written.

#import <Foundation/Foundation.h>
#import <CoreAudio/CoreAudio.h>
#import <CoreAudio/CATapDescription.h>
#import <CoreAudio/AudioHardwareTapping.h>
#import <AudioToolbox/AudioToolbox.h>
#include <mach/mach_time.h>
#include <stdatomic.h>
#include <pthread.h>
#include <dlfcn.h>
#include <string.h>

#define SCP_API __attribute__((visibility("default")))
#define SCP_ABI 4

// ---------------------------------------------------------------------------------------------------------------------
// time

static mach_timebase_info_data_t g_tb;
static uint64_t host_to_ns(uint64_t h)
{
    if (g_tb.denom == 0) mach_timebase_info(&g_tb);
    return h * g_tb.numer / g_tb.denom;
}

SCP_API int scp_abi(void) { return SCP_ABI; }
SCP_API uint64_t scp_now_ns(void) { return host_to_ns(mach_absolute_time()); }
SCP_API uint64_t scp_host_to_ns(uint64_t h) { return host_to_ns(h); }

// ---------------------------------------------------------------------------------------------------------------------
// events (non-realtime)

static pthread_mutex_t g_ev_lock = PTHREAD_MUTEX_INITIALIZER;
static NSMutableArray<NSString*>* g_events;

static void push_event(NSString* fmt, ...) NS_FORMAT_FUNCTION(1, 2);
static void push_event(NSString* fmt, ...)
{
    va_list ap;
    va_start(ap, fmt);
    NSString* s = [[NSString alloc] initWithFormat:fmt arguments:ap];
    va_end(ap);
    NSString* line = [NSString stringWithFormat:@"%.3f %@", scp_now_ns() / 1e9, s];
    pthread_mutex_lock(&g_ev_lock);
    if (g_events == nil) g_events = [NSMutableArray array];
    [g_events addObject:line];
    pthread_mutex_unlock(&g_ev_lock);
}

// Returns 1 and fills buf with the oldest pending event, or 0 when there is none.
SCP_API int scp_poll_event(char* buf, int len)
{
    NSString* s = nil;
    pthread_mutex_lock(&g_ev_lock);
    if (g_events.count > 0) { s = g_events[0]; [g_events removeObjectAtIndex:0]; }
    pthread_mutex_unlock(&g_ev_lock);
    if (s == nil) return 0;
    strlcpy(buf, s.UTF8String, (size_t)len);
    return 1;
}

static void set_err(char* err, int len, NSString* fmt, ...) NS_FORMAT_FUNCTION(3, 4);
static void set_err(char* err, int len, NSString* fmt, ...)
{
    if (err == NULL || len <= 0) return;
    va_list ap;
    va_start(ap, fmt);
    NSString* s = [[NSString alloc] initWithFormat:fmt arguments:ap];
    va_end(ap);
    strlcpy(err, s.UTF8String, (size_t)len);
}

static NSString* fourcc(OSStatus st)
{
    uint32_t v = (uint32_t)st;
    char c[5] = { (char)(v >> 24), (char)(v >> 16), (char)(v >> 8), (char)v, 0 };
    for (int i = 0; i < 4; i++) if (c[i] < 32 || c[i] > 126) return [NSString stringWithFormat:@"%d", (int)st];
    return [NSString stringWithFormat:@"'%s' (%d)", c, (int)st];
}

static dispatch_queue_t listener_queue(void)
{
    static dispatch_queue_t q;
    static dispatch_once_t once;
    dispatch_once(&once, ^{ q = dispatch_queue_create("stemcaptureprobe.listeners", DISPATCH_QUEUE_SERIAL); });
    return q;
}

// ---------------------------------------------------------------------------------------------------------------------
// HAL helpers

static OSStatus get_prop(AudioObjectID obj, AudioObjectPropertySelector sel, AudioObjectPropertyScope scope,
                         UInt32 qsize, const void* q, UInt32* size, void* data)
{
    AudioObjectPropertyAddress a = { sel, scope, kAudioObjectPropertyElementMain };
    return AudioObjectGetPropertyData(obj, &a, qsize, q, size, data);
}

static NSString* get_string(AudioObjectID obj, AudioObjectPropertySelector sel)
{
    CFStringRef s = NULL;
    UInt32 size = sizeof(s);
    if (get_prop(obj, sel, kAudioObjectPropertyScopeGlobal, 0, NULL, &size, &s) != noErr || s == NULL) return nil;
    return (__bridge_transfer NSString*)s;
}

static AudioObjectID default_output_device(int system)
{
    AudioObjectID dev = kAudioObjectUnknown;
    UInt32 size = sizeof(dev);
    get_prop(kAudioObjectSystemObject,
             system ? kAudioHardwarePropertyDefaultSystemOutputDevice : kAudioHardwarePropertyDefaultOutputDevice,
             kAudioObjectPropertyScopeGlobal, 0, NULL, &size, &dev);
    return dev;
}

static AudioObjectID pid_to_process(pid_t pid)
{
    AudioObjectID obj = kAudioObjectUnknown;
    UInt32 size = sizeof(obj);
    get_prop(kAudioObjectSystemObject, kAudioHardwarePropertyTranslatePIDToProcessObject, kAudioObjectPropertyScopeGlobal,
             sizeof(pid), &pid, &size, &obj);
    return obj;
}

SCP_API uint32_t scp_pid_to_process(int pid) { return pid_to_process((pid_t)pid); }

typedef struct {
    uint32_t object_id;
    int32_t pid;
    int32_t running;
    int32_t running_input;
    int32_t running_output;
    int32_t reserved;
    char bundle_id[256];
} scp_proc;

SCP_API int scp_proc_size(void) { return (int)sizeof(scp_proc); }

// Fills up to cap records with Core Audio's process objects. Returns the total number of process objects.
SCP_API int scp_list_processes(scp_proc* out, int cap)
{
    UInt32 size = 0;
    AudioObjectPropertyAddress a = { kAudioHardwarePropertyProcessObjectList, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };
    if (AudioObjectGetPropertyDataSize(kAudioObjectSystemObject, &a, 0, NULL, &size) != noErr) return -1;
    int n = (int)(size / sizeof(AudioObjectID));
    AudioObjectID* ids = calloc((size_t)n + 1, sizeof(AudioObjectID));
    if (AudioObjectGetPropertyData(kAudioObjectSystemObject, &a, 0, NULL, &size, ids) != noErr) { free(ids); return -1; }
    n = (int)(size / sizeof(AudioObjectID));
    for (int i = 0; i < n && i < cap; i++) {
        scp_proc* p = &out[i];
        memset(p, 0, sizeof(*p));
        p->object_id = ids[i];
        UInt32 s4 = sizeof(int32_t);
        get_prop(ids[i], kAudioProcessPropertyPID, kAudioObjectPropertyScopeGlobal, 0, NULL, &s4, &p->pid);
        UInt32 u = 0; s4 = sizeof(u);
        if (get_prop(ids[i], kAudioProcessPropertyIsRunning, kAudioObjectPropertyScopeGlobal, 0, NULL, &s4, &u) == noErr) p->running = (int32_t)u;
        u = 0; s4 = sizeof(u);
        if (get_prop(ids[i], kAudioProcessPropertyIsRunningInput, kAudioObjectPropertyScopeGlobal, 0, NULL, &s4, &u) == noErr) p->running_input = (int32_t)u;
        u = 0; s4 = sizeof(u);
        if (get_prop(ids[i], kAudioProcessPropertyIsRunningOutput, kAudioObjectPropertyScopeGlobal, 0, NULL, &s4, &u) == noErr) p->running_output = (int32_t)u;
        NSString* b = get_string(ids[i], kAudioProcessPropertyBundleID);
        if (b) strlcpy(p->bundle_id, b.UTF8String, sizeof(p->bundle_id));
    }
    free(ids);
    return n;
}

// Name and UID of the current default output device, for the log.
SCP_API int scp_default_output(char* uid, int uid_len, char* name, int name_len, double* nominal_rate)
{
    AudioObjectID dev = default_output_device(0);
    if (dev == kAudioObjectUnknown) return -1;
    NSString* u = get_string(dev, kAudioDevicePropertyDeviceUID);
    NSString* n = get_string(dev, kAudioObjectPropertyName);
    if (uid) strlcpy(uid, u ? u.UTF8String : "", (size_t)uid_len);
    if (name) strlcpy(name, n ? n.UTF8String : "", (size_t)name_len);
    Float64 r = 0; UInt32 size = sizeof(r);
    get_prop(dev, kAudioDevicePropertyNominalSampleRate, kAudioObjectPropertyScopeGlobal, 0, NULL, &size, &r);
    if (nominal_rate) *nominal_rate = r;
    return (int)dev;
}

// Private TCC preflight for kTCCServiceAudioCapture, read only, loaded at run time. 0 granted, 1 denied,
// 2 not determined (as observed); -1 when the symbol is missing. Recorded to see whether a check exists at all.
SCP_API int scp_tcc_preflight(const char* service)
{
    void* h = dlopen("/System/Library/PrivateFrameworks/TCC.framework/Versions/A/TCC", RTLD_LAZY);
    if (!h) return -1;
    typedef int (*preflight_fn)(CFStringRef, CFDictionaryRef);
    preflight_fn f = (preflight_fn)dlsym(h, "TCCAccessPreflight");
    if (!f) return -1;
    CFStringRef s = CFStringCreateWithCString(NULL, service, kCFStringEncodingUTF8);
    int r = f(s, NULL);
    CFRelease(s);
    return r;
}

// ---------------------------------------------------------------------------------------------------------------------
// ring and timing records

typedef struct {
    uint64_t first_frame;   // index of the callback's first frame in the stream
    uint32_t frames;
    uint32_t flags;         // bit 0: every sample was exactly zero
    uint64_t input_host_ns; // the input time stamp's host time (when the first frame was captured, per Core Audio)
    uint64_t now_host_ns;   // when the IO proc ran
    double input_sample_time;
} scp_timing;

#define TIMING_CAP 8192

typedef struct scp_tap {
    AudioObjectID tap;
    AudioObjectID agg;
    AudioDeviceIOProcID proc;
    AudioStreamBasicDescription fmt;
    int channels;           // ring channel count (fixed at create)
    int running;
    int mute;

    float* ring;
    uint32_t cap;           // frames
    _Atomic uint64_t w, r;  // frames written / read
    _Atomic uint64_t overrun_frames;

    scp_timing timing[TIMING_CAP];
    _Atomic uint64_t tw, tr;

    _Atomic uint64_t callbacks, zero_callbacks, frames_total;
    _Atomic uint32_t cb_min, cb_max, cb_last;
    _Atomic uint32_t peak_bits;  // max |sample| since the last stats read, as float bits
    _Atomic uint32_t layout_mismatch;

    _Atomic uint32_t ev_format, ev_alive, ev_default_out, ev_proc_list, ev_rate, ev_streams, ev_overload, ev_tap_desc;
    AudioObjectPropertyListenerBlock lb_tap_fmt, lb_tap_desc, lb_alive, lb_rate, lb_streams, lb_overload, lb_def, lb_procs;
} scp_tap;

static OSStatus io_proc(AudioObjectID dev, const AudioTimeStamp* now, const AudioBufferList* in, const AudioTimeStamp* inTime,
                        AudioBufferList* out, const AudioTimeStamp* outTime, void* ctx)
{
    (void)dev; (void)out; (void)outTime;
    scp_tap* t = (scp_tap*)ctx;
    uint64_t now_ns = host_to_ns(mach_absolute_time());
    if (in == NULL || in->mNumberBuffers == 0) return noErr;

    const int ch = t->channels;
    uint32_t frames;
    int interleaved = in->mNumberBuffers == 1;
    if (interleaved) {
        int bch = (int)in->mBuffers[0].mNumberChannels;
        if (bch <= 0) return noErr;
        frames = in->mBuffers[0].mDataByteSize / (uint32_t)(sizeof(float) * (uint32_t)bch);
    } else {
        frames = in->mBuffers[0].mDataByteSize / (uint32_t)sizeof(float);
    }

    uint64_t w = atomic_load_explicit(&t->w, memory_order_relaxed);
    uint64_t r = atomic_load_explicit(&t->r, memory_order_acquire);
    uint64_t space = t->cap - (w - r);
    uint32_t n = frames <= space ? frames : (uint32_t)space;
    if (n < frames) atomic_fetch_add_explicit(&t->overrun_frames, frames - n, memory_order_relaxed);

    int all_zero = 1;
    float peak = 0.f;
    for (uint32_t i = 0; i < frames; i++) {
        for (int c = 0; c < ch; c++) {
            float v;
            if (interleaved) {
                int bch = (int)in->mBuffers[0].mNumberChannels;
                const float* src = (const float*)in->mBuffers[0].mData;
                v = src[i * (uint32_t)bch + (uint32_t)(c < bch ? c : bch - 1)];
            } else {
                uint32_t b = (uint32_t)c < in->mNumberBuffers ? (uint32_t)c : in->mNumberBuffers - 1;
                v = ((const float*)in->mBuffers[b].mData)[i];
            }
            if (v != 0.f) all_zero = 0;
            float a = v < 0 ? -v : v;
            if (a > peak) peak = a;
            if (i < n) t->ring[((w + i) % t->cap) * (uint32_t)ch + (uint32_t)c] = v;
        }
    }
    atomic_store_explicit(&t->w, w + n, memory_order_release);

    // timing record (dropped when the reader is behind; counts are in the stats)
    uint64_t tw = atomic_load_explicit(&t->tw, memory_order_relaxed);
    uint64_t tr = atomic_load_explicit(&t->tr, memory_order_acquire);
    if (tw - tr < TIMING_CAP) {
        scp_timing* rec = &t->timing[tw % TIMING_CAP];
        rec->first_frame = atomic_load_explicit(&t->frames_total, memory_order_relaxed);
        rec->frames = frames;
        rec->flags = all_zero ? 1u : 0u;
        rec->input_host_ns = (inTime && (inTime->mFlags & kAudioTimeStampHostTimeValid)) ? host_to_ns(inTime->mHostTime) : 0;
        rec->now_host_ns = now_ns;
        rec->input_sample_time = (inTime && (inTime->mFlags & kAudioTimeStampSampleTimeValid)) ? inTime->mSampleTime : -1;
        atomic_store_explicit(&t->tw, tw + 1, memory_order_release);
    }
    (void)now;

    atomic_fetch_add_explicit(&t->frames_total, frames, memory_order_relaxed);
    atomic_fetch_add_explicit(&t->callbacks, 1, memory_order_relaxed);
    if (all_zero) atomic_fetch_add_explicit(&t->zero_callbacks, 1, memory_order_relaxed);
    atomic_store_explicit(&t->cb_last, frames, memory_order_relaxed);
    uint32_t mn = atomic_load_explicit(&t->cb_min, memory_order_relaxed);
    if (frames < mn) atomic_store_explicit(&t->cb_min, frames, memory_order_relaxed);
    uint32_t mx = atomic_load_explicit(&t->cb_max, memory_order_relaxed);
    if (frames > mx) atomic_store_explicit(&t->cb_max, frames, memory_order_relaxed);
    uint32_t pb; memcpy(&pb, &peak, 4);
    uint32_t old = atomic_load_explicit(&t->peak_bits, memory_order_relaxed);
    while (pb > old && !atomic_compare_exchange_weak_explicit(&t->peak_bits, &old, pb, memory_order_relaxed, memory_order_relaxed)) {}
    return noErr;
}

static void add_listener(AudioObjectID obj, AudioObjectPropertySelector sel, AudioObjectPropertyScope scope,
                         AudioObjectPropertyListenerBlock __strong* slot, AudioObjectPropertyListenerBlock b)
{
    AudioObjectPropertyAddress a = { sel, scope, kAudioObjectPropertyElementMain };
    *slot = b;
    OSStatus st = AudioObjectAddPropertyListenerBlock(obj, &a, listener_queue(), b);
    if (st != noErr) push_event(@"listener %@ on %u failed: %@", fourcc((OSStatus)sel), obj, fourcc(st));
}

static void remove_listener(AudioObjectID obj, AudioObjectPropertySelector sel, AudioObjectPropertyScope scope,
                            AudioObjectPropertyListenerBlock __strong* slot)
{
    if (*slot == nil) return;
    AudioObjectPropertyAddress a = { sel, scope, kAudioObjectPropertyElementMain };
    AudioObjectRemovePropertyListenerBlock(obj, &a, listener_queue(), *slot);
    *slot = nil;
}

static NSString* describe_format(const AudioStreamBasicDescription* f)
{
    return [NSString stringWithFormat:@"%.0f Hz, %u ch, %u bits, flags 0x%x (%s%s%s), %u bytes/frame",
            f->mSampleRate, f->mChannelsPerFrame, f->mBitsPerChannel, f->mFormatFlags,
            (f->mFormatFlags & kAudioFormatFlagIsFloat) ? "float" : "int",
            (f->mFormatFlags & kAudioFormatFlagIsNonInterleaved) ? ", non-interleaved" : ", interleaved",
            (f->mFormatFlags & kAudioFormatFlagIsPacked) ? ", packed" : "", f->mBytesPerFrame];
}

static NSArray<NSString*>* split_lines(const char* s)
{
    if (s == NULL || *s == 0) return @[];
    NSMutableArray* out = [NSMutableArray array];
    for (NSString* part in [[NSString stringWithUTF8String:s] componentsSeparatedByString:@"\n"])
        if (part.length) [out addObject:part];
    return out;
}

// Creates a tap and a private aggregate device; does not start IO.
//   global:        0 = tap the listed processes (and bundle ids); 1 = tap everything except the listed processes
//   pids, npids:   process ids (translated to Core Audio process objects; a pid with no audio object is an error)
//   bundle_ids:    newline-separated bundle ids (macOS 26 and later; ignored when empty)
//   mute:          0 unmuted, 1 muted, 2 muted when tapped
//   restore:       processRestoreEnabled (macOS 26 and later)
//   subdevice:     1 = add the default output device as the aggregate's main sub-device (clock source); 0 = tap only
//   ring_frames:   ring size
SCP_API scp_tap* scp_tap_create(int global, const int* pids, int npids, const char* bundle_ids, int mute, int mono,
                                int restore, int private_tap, int subdevice, int ring_frames, char* err, int errlen)
{
    @autoreleasepool {
        NSMutableArray<NSNumber*>* objs = [NSMutableArray array];
        for (int i = 0; i < npids; i++) {
            AudioObjectID o = pid_to_process((pid_t)pids[i]);
            if (o == kAudioObjectUnknown) {
                set_err(err, errlen, @"pid %d has no Core Audio process object (has it played audio yet?)", pids[i]);
                return NULL;
            }
            [objs addObject:@(o)];
        }

        CATapDescription* d;
        if (global) d = mono ? [[CATapDescription alloc] initMonoGlobalTapButExcludeProcesses:objs]
                             : [[CATapDescription alloc] initStereoGlobalTapButExcludeProcesses:objs];
        else d = mono ? [[CATapDescription alloc] initMonoMixdownOfProcesses:objs]
                      : [[CATapDescription alloc] initStereoMixdownOfProcesses:objs];
        d.name = @"StemCaptureProbe tap";
        d.privateTap = private_tap ? YES : NO;
        d.muteBehavior = (CATapMuteBehavior)mute;
        NSArray* bids = split_lines(bundle_ids);
        if (@available(macOS 26.0, *)) {
            if (bids.count) d.bundleIDs = bids;
            if (restore) d.processRestoreEnabled = YES;
        } else if (bids.count || restore) {
            set_err(err, errlen, @"bundle ids and process restore need macOS 26");
            return NULL;
        }

        scp_tap* t = calloc(1, sizeof(scp_tap));
        t->mute = mute;
        uint64_t t0 = scp_now_ns();
        OSStatus st = AudioHardwareCreateProcessTap(d, &t->tap);
        push_event(@"AudioHardwareCreateProcessTap -> %@ tap=%u in %.1f ms (global=%d procs=%@ bundles=%@ mute=%d restore=%d private=%d)",
                   fourcc(st), t->tap, (scp_now_ns() - t0) / 1e6, global, objs, bids, mute, restore, private_tap);
        if (st != noErr) { set_err(err, errlen, @"AudioHardwareCreateProcessTap failed: %@", fourcc(st)); free(t); return NULL; }

        UInt32 size = sizeof(t->fmt);
        st = get_prop(t->tap, kAudioTapPropertyFormat, kAudioObjectPropertyScopeGlobal, 0, NULL, &size, &t->fmt);
        if (st != noErr) push_event(@"kAudioTapPropertyFormat failed: %@", fourcc(st));
        else push_event(@"tap format: %@", describe_format(&t->fmt));
        t->channels = t->fmt.mChannelsPerFrame > 0 ? (int)t->fmt.mChannelsPerFrame : 2;

        NSString* tapUID = get_string(t->tap, kAudioTapPropertyUID);
        if (tapUID == nil) tapUID = d.UUID.UUIDString;

        NSMutableDictionary* agg = [@{
            @kAudioAggregateDeviceNameKey: @"StemCaptureProbe",
            @kAudioAggregateDeviceUIDKey: [NSString stringWithFormat:@"net.iadev.stemcaptureprobe.%@", [NSUUID UUID].UUIDString],
            @kAudioAggregateDeviceIsPrivateKey: @YES,
            @kAudioAggregateDeviceIsStackedKey: @NO,
            @kAudioAggregateDeviceTapAutoStartKey: @YES,
            @kAudioAggregateDeviceTapListKey: @[ @{ @kAudioSubTapUIDKey: tapUID, @kAudioSubTapDriftCompensationKey: @YES } ],
        } mutableCopy];
        if (subdevice) {
            AudioObjectID out = default_output_device(1);
            NSString* outUID = out ? get_string(out, kAudioDevicePropertyDeviceUID) : nil;
            if (outUID) {
                agg[@kAudioAggregateDeviceMainSubDeviceKey] = outUID;
                agg[@kAudioAggregateDeviceSubDeviceListKey] = @[ @{ @kAudioSubDeviceUIDKey: outUID } ];
            }
        }
        t0 = scp_now_ns();
        st = AudioHardwareCreateAggregateDevice((__bridge CFDictionaryRef)agg, &t->agg);
        push_event(@"AudioHardwareCreateAggregateDevice -> %@ dev=%u in %.1f ms (subdevice=%d)", fourcc(st), t->agg, (scp_now_ns() - t0) / 1e6, subdevice);
        if (st != noErr) {
            AudioHardwareDestroyProcessTap(t->tap);
            set_err(err, errlen, @"AudioHardwareCreateAggregateDevice failed: %@", fourcc(st));
            free(t);
            return NULL;
        }

        Float64 rate = 0; size = sizeof(rate);
        get_prop(t->agg, kAudioDevicePropertyNominalSampleRate, kAudioObjectPropertyScopeGlobal, 0, NULL, &size, &rate);
        UInt32 bufsize = 0; size = sizeof(bufsize);
        get_prop(t->agg, kAudioDevicePropertyBufferFrameSize, kAudioObjectPropertyScopeGlobal, 0, NULL, &size, &bufsize);
        UInt32 lat = 0; size = sizeof(lat);
        get_prop(t->agg, kAudioDevicePropertyLatency, kAudioObjectPropertyScopeInput, 0, NULL, &size, &lat);
        UInt32 safety = 0; size = sizeof(safety);
        get_prop(t->agg, kAudioDevicePropertySafetyOffset, kAudioObjectPropertyScopeInput, 0, NULL, &size, &safety);
        push_event(@"aggregate: nominal %.0f Hz, buffer %u frames, input latency %u, input safety offset %u", rate, bufsize, lat, safety);

        t->cap = (uint32_t)(ring_frames > 0 ? ring_frames : 48000 * 4);
        t->ring = calloc((size_t)t->cap * (size_t)t->channels, sizeof(float));
        atomic_store(&t->cb_min, UINT32_MAX);

        // listeners
        scp_tap* tp = t;
        AudioObjectID tapID = t->tap, aggID = t->agg;
        add_listener(tapID, kAudioTapPropertyFormat, kAudioObjectPropertyScopeGlobal, &t->lb_tap_fmt, ^(UInt32 n, const AudioObjectPropertyAddress* a) {
            (void)n; (void)a;
            AudioStreamBasicDescription f; UInt32 s = sizeof(f);
            OSStatus e = get_prop(tapID, kAudioTapPropertyFormat, kAudioObjectPropertyScopeGlobal, 0, NULL, &s, &f);
            atomic_fetch_add(&tp->ev_format, 1);
            push_event(@"EVENT tap format changed: %@", e == noErr ? describe_format(&f) : fourcc(e));
        });
        add_listener(tapID, kAudioTapPropertyDescription, kAudioObjectPropertyScopeGlobal, &t->lb_tap_desc, ^(UInt32 n, const AudioObjectPropertyAddress* a) {
            (void)n; (void)a;
            atomic_fetch_add(&tp->ev_tap_desc, 1);
            CATapDescription* cur = nil; UInt32 s = sizeof(cur);
            CFTypeRef ref = NULL;
            s = sizeof(ref);
            OSStatus e = get_prop(tapID, kAudioTapPropertyDescription, kAudioObjectPropertyScopeGlobal, 0, NULL, &s, &ref);
            if (e == noErr && ref) {
                cur = (__bridge_transfer CATapDescription*)ref;
                push_event(@"EVENT tap description changed: processes=%@", cur.processes);
            } else push_event(@"EVENT tap description changed (read: %@)", fourcc(e));
        });
        add_listener(aggID, kAudioDevicePropertyDeviceIsAlive, kAudioObjectPropertyScopeGlobal, &t->lb_alive, ^(UInt32 n, const AudioObjectPropertyAddress* a) {
            (void)n; (void)a;
            atomic_fetch_add(&tp->ev_alive, 1);
            UInt32 alive = 0, s = sizeof(alive);
            get_prop(aggID, kAudioDevicePropertyDeviceIsAlive, kAudioObjectPropertyScopeGlobal, 0, NULL, &s, &alive);
            push_event(@"EVENT aggregate alive=%u", alive);
        });
        add_listener(aggID, kAudioDevicePropertyNominalSampleRate, kAudioObjectPropertyScopeGlobal, &t->lb_rate, ^(UInt32 n, const AudioObjectPropertyAddress* a) {
            (void)n; (void)a;
            atomic_fetch_add(&tp->ev_rate, 1);
            Float64 r = 0; UInt32 s = sizeof(r);
            get_prop(aggID, kAudioDevicePropertyNominalSampleRate, kAudioObjectPropertyScopeGlobal, 0, NULL, &s, &r);
            push_event(@"EVENT aggregate nominal rate %.0f", r);
        });
        add_listener(aggID, kAudioDevicePropertyStreamConfiguration, kAudioObjectPropertyScopeInput, &t->lb_streams, ^(UInt32 n, const AudioObjectPropertyAddress* a) {
            (void)n; (void)a;
            atomic_fetch_add(&tp->ev_streams, 1);
            push_event(@"EVENT aggregate input stream configuration changed");
        });
        add_listener(aggID, kAudioDeviceProcessorOverload, kAudioObjectPropertyScopeGlobal, &t->lb_overload, ^(UInt32 n, const AudioObjectPropertyAddress* a) {
            (void)n; (void)a;
            atomic_fetch_add(&tp->ev_overload, 1);
            push_event(@"EVENT processor overload");
        });
        add_listener(kAudioObjectSystemObject, kAudioHardwarePropertyDefaultOutputDevice, kAudioObjectPropertyScopeGlobal, &t->lb_def, ^(UInt32 n, const AudioObjectPropertyAddress* a) {
            (void)n; (void)a;
            atomic_fetch_add(&tp->ev_default_out, 1);
            AudioObjectID dev = default_output_device(0);
            Float64 r = 0; UInt32 s = sizeof(r);
            get_prop(dev, kAudioDevicePropertyNominalSampleRate, kAudioObjectPropertyScopeGlobal, 0, NULL, &s, &r);
            AudioStreamBasicDescription f; UInt32 fs = sizeof(f);
            OSStatus e = get_prop(tapID, kAudioTapPropertyFormat, kAudioObjectPropertyScopeGlobal, 0, NULL, &fs, &f);
            push_event(@"EVENT default output -> %@ (%.0f Hz); tap format now %@", get_string(dev, kAudioObjectPropertyName), r,
                       e == noErr ? describe_format(&f) : fourcc(e));
        });
        add_listener(kAudioObjectSystemObject, kAudioHardwarePropertyProcessObjectList, kAudioObjectPropertyScopeGlobal, &t->lb_procs, ^(UInt32 n, const AudioObjectPropertyAddress* a) {
            (void)n; (void)a;
            atomic_fetch_add(&tp->ev_proc_list, 1);
            push_event(@"EVENT process object list changed");
        });
        return t;
    }
}

// Replaces the tap's process list while it runs (kAudioTapPropertyDescription is settable). Returns the OSStatus.
SCP_API int scp_tap_set_pids(scp_tap* t, const int* pids, int npids)
{
    if (!t) return -1;
    @autoreleasepool {
        CFTypeRef ref = NULL; UInt32 size = sizeof(ref);
        OSStatus st = get_prop(t->tap, kAudioTapPropertyDescription, kAudioObjectPropertyScopeGlobal, 0, NULL, &size, &ref);
        if (st != noErr || ref == NULL) { push_event(@"read tap description failed: %@", fourcc(st)); return st; }
        CATapDescription* d = (__bridge_transfer CATapDescription*)ref;
        NSMutableArray* objs = [NSMutableArray array];
        for (int i = 0; i < npids; i++) { AudioObjectID o = pid_to_process((pid_t)pids[i]); if (o) [objs addObject:@(o)]; }
        d.processes = objs;
        AudioObjectPropertyAddress a = { kAudioTapPropertyDescription, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };
        CFTypeRef nd = (__bridge CFTypeRef)d;
        uint64_t t0 = scp_now_ns();
        st = AudioObjectSetPropertyData(t->tap, &a, 0, NULL, sizeof(nd), &nd);
        push_event(@"set tap processes %@ -> %@ in %.1f ms", objs, fourcc(st), (scp_now_ns() - t0) / 1e6);
        return st;
    }
}

SCP_API int scp_tap_format(scp_tap* t, double* rate, int* channels, int* bits, uint32_t* flags)
{
    if (!t) return -1;
    if (rate) *rate = t->fmt.mSampleRate;
    if (channels) *channels = t->channels;
    if (bits) *bits = (int)t->fmt.mBitsPerChannel;
    if (flags) *flags = t->fmt.mFormatFlags;
    return 0;
}

SCP_API int scp_tap_start(scp_tap* t, char* err, int errlen)
{
    if (!t) return -1;
    if (t->running) return 0;
    uint64_t t0 = scp_now_ns();
    OSStatus st = AudioDeviceCreateIOProcID(t->agg, io_proc, t, &t->proc);
    push_event(@"AudioDeviceCreateIOProcID -> %@ in %.1f ms", fourcc(st), (scp_now_ns() - t0) / 1e6);
    if (st != noErr) { set_err(err, errlen, @"AudioDeviceCreateIOProcID failed: %@", fourcc(st)); return -1; }
    t0 = scp_now_ns();
    st = AudioDeviceStart(t->agg, t->proc);
    push_event(@"AudioDeviceStart -> %@ in %.1f ms", fourcc(st), (scp_now_ns() - t0) / 1e6);
    if (st != noErr) { set_err(err, errlen, @"AudioDeviceStart failed: %@", fourcc(st)); return -1; }
    t->running = 1;
    return 0;
}

SCP_API int scp_tap_stop(scp_tap* t)
{
    if (!t || !t->running) return 0;
    uint64_t t0 = scp_now_ns();
    OSStatus st = AudioDeviceStop(t->agg, t->proc);
    OSStatus st2 = AudioDeviceDestroyIOProcID(t->agg, t->proc);
    push_event(@"AudioDeviceStop -> %@, DestroyIOProcID -> %@ in %.1f ms", fourcc(st), fourcc(st2), (scp_now_ns() - t0) / 1e6);
    t->proc = NULL;
    t->running = 0;
    return st == noErr ? 0 : -1;
}

SCP_API void scp_tap_destroy(scp_tap* t)
{
    if (!t) return;
    scp_tap_stop(t);
    remove_listener(t->tap, kAudioTapPropertyFormat, kAudioObjectPropertyScopeGlobal, &t->lb_tap_fmt);
    remove_listener(t->tap, kAudioTapPropertyDescription, kAudioObjectPropertyScopeGlobal, &t->lb_tap_desc);
    remove_listener(t->agg, kAudioDevicePropertyDeviceIsAlive, kAudioObjectPropertyScopeGlobal, &t->lb_alive);
    remove_listener(t->agg, kAudioDevicePropertyNominalSampleRate, kAudioObjectPropertyScopeGlobal, &t->lb_rate);
    remove_listener(t->agg, kAudioDevicePropertyStreamConfiguration, kAudioObjectPropertyScopeInput, &t->lb_streams);
    remove_listener(t->agg, kAudioDeviceProcessorOverload, kAudioObjectPropertyScopeGlobal, &t->lb_overload);
    remove_listener(kAudioObjectSystemObject, kAudioHardwarePropertyDefaultOutputDevice, kAudioObjectPropertyScopeGlobal, &t->lb_def);
    remove_listener(kAudioObjectSystemObject, kAudioHardwarePropertyProcessObjectList, kAudioObjectPropertyScopeGlobal, &t->lb_procs);
    uint64_t t0 = scp_now_ns();
    OSStatus a = t->agg ? AudioHardwareDestroyAggregateDevice(t->agg) : noErr;
    OSStatus b = t->tap ? AudioHardwareDestroyProcessTap(t->tap) : noErr;
    push_event(@"DestroyAggregateDevice -> %@, DestroyProcessTap -> %@ in %.1f ms", fourcc(a), fourcc(b), (scp_now_ns() - t0) / 1e6);
    // A listener block may still be queued; let it drain before the memory goes.
    dispatch_sync(listener_queue(), ^{});
    free(t->ring);
    free(t);
}

// Reads up to max_frames interleaved frames (channels() floats each). Non-blocking.
SCP_API int scp_tap_read(scp_tap* t, float* out, int max_frames)
{
    if (!t || !out || max_frames <= 0) return 0;
    uint64_t r = atomic_load_explicit(&t->r, memory_order_relaxed);
    uint64_t w = atomic_load_explicit(&t->w, memory_order_acquire);
    uint64_t avail = w - r;
    uint32_t n = avail < (uint64_t)max_frames ? (uint32_t)avail : (uint32_t)max_frames;
    const int ch = t->channels;
    for (uint32_t i = 0; i < n; i++)
        memcpy(out + (size_t)i * (size_t)ch, t->ring + ((r + i) % t->cap) * (uint32_t)ch, sizeof(float) * (size_t)ch);
    atomic_store_explicit(&t->r, r + n, memory_order_release);
    return (int)n;
}

SCP_API int scp_timing_size(void) { return (int)sizeof(scp_timing); }

SCP_API int scp_tap_read_timing(scp_tap* t, scp_timing* out, int max)
{
    if (!t || !out || max <= 0) return 0;
    uint64_t r = atomic_load_explicit(&t->tr, memory_order_relaxed);
    uint64_t w = atomic_load_explicit(&t->tw, memory_order_acquire);
    int n = 0;
    while (r < w && n < max) { out[n++] = t->timing[r % TIMING_CAP]; r++; }
    atomic_store_explicit(&t->tr, r, memory_order_release);
    return n;
}

typedef struct {
    uint64_t callbacks, zero_callbacks, frames_total, overrun_frames;
    uint32_t cb_min, cb_max, cb_last;
    float peak;
    uint32_t ev_format, ev_alive, ev_default_out, ev_proc_list, ev_rate, ev_streams, ev_overload, ev_tap_desc;
} scp_stats;

SCP_API int scp_stats_size(void) { return (int)sizeof(scp_stats); }

// Peak is reset by each read.
SCP_API int scp_tap_stats(scp_tap* t, scp_stats* s)
{
    if (!t || !s) return -1;
    s->callbacks = atomic_load(&t->callbacks);
    s->zero_callbacks = atomic_load(&t->zero_callbacks);
    s->frames_total = atomic_load(&t->frames_total);
    s->overrun_frames = atomic_load(&t->overrun_frames);
    uint32_t mn = atomic_load(&t->cb_min);
    s->cb_min = mn == UINT32_MAX ? 0 : mn;
    s->cb_max = atomic_load(&t->cb_max);
    s->cb_last = atomic_load(&t->cb_last);
    uint32_t pb = atomic_exchange(&t->peak_bits, 0);
    memcpy(&s->peak, &pb, 4);
    s->ev_format = atomic_load(&t->ev_format);
    s->ev_alive = atomic_load(&t->ev_alive);
    s->ev_default_out = atomic_load(&t->ev_default_out);
    s->ev_proc_list = atomic_load(&t->ev_proc_list);
    s->ev_rate = atomic_load(&t->ev_rate);
    s->ev_streams = atomic_load(&t->ev_streams);
    s->ev_overload = atomic_load(&t->ev_overload);
    s->ev_tap_desc = atomic_load(&t->ev_tap_desc);
    return 0;
}

// ---------------------------------------------------------------------------------------------------------------------
// output generator on the default output device (the probe's own playback)

typedef struct {
    uint64_t index;
    uint64_t render_now_ns;     // when the render callback that wrote the click ran
    uint64_t render_ts_ns;      // the render callback's time stamp (host time of the buffer's first frame)
    uint32_t offset;            // the click's frame offset inside that buffer
    uint32_t buffer_frames;
} scp_click;

#define CLICK_CAP 4096

static struct {
    AudioComponentInstance unit;
    double rate, freq, phase, period_s;
    float amp;
    int mode;                   // 0 steady tone, 1 click train, 2 beeps (0.15 s on, 0.35 s off)
    uint64_t frame;             // frames rendered
    uint64_t clicks;
    scp_click click[CLICK_CAP];
    _Atomic uint64_t cw, cr;
    int on;
} g_out;

static OSStatus render(void* ctx, AudioUnitRenderActionFlags* flags, const AudioTimeStamp* ts, UInt32 bus, UInt32 frames, AudioBufferList* io)
{
    (void)ctx; (void)flags; (void)bus;
    uint64_t now_ns = host_to_ns(mach_absolute_time());
    float* out = (float*)io->mBuffers[0].mData;
    uint32_t period = (uint32_t)(g_out.period_s * g_out.rate);
    for (UInt32 i = 0; i < frames; i++) {
        float v = 0.f;
        uint64_t f = g_out.frame + i;
        if (g_out.mode == 0) {
            v = g_out.amp * (float)sin(g_out.phase);
            g_out.phase += 2.0 * M_PI * g_out.freq / g_out.rate;
            if (g_out.phase > 2.0 * M_PI) g_out.phase -= 2.0 * M_PI;
        } else if (g_out.mode == 1) {
            uint32_t pos = (uint32_t)(f % period);
            if (f >= (uint64_t)(0.5 * g_out.rate) && pos < 48) {
                if (pos == 0) {
                    uint64_t cw = atomic_load_explicit(&g_out.cw, memory_order_relaxed);
                    uint64_t cr = atomic_load_explicit(&g_out.cr, memory_order_acquire);
                    if (cw - cr < CLICK_CAP) {
                        scp_click* c = &g_out.click[cw % CLICK_CAP];
                        c->index = g_out.clicks;
                        c->render_now_ns = now_ns;
                        c->render_ts_ns = (ts->mFlags & kAudioTimeStampHostTimeValid) ? host_to_ns(ts->mHostTime) : 0;
                        c->offset = i;
                        c->buffer_frames = frames;
                        atomic_store_explicit(&g_out.cw, cw + 1, memory_order_release);
                    }
                    g_out.clicks++;
                }
                v = g_out.amp * (pos < 24 ? 1.f : -1.f);
            }
        } else {
            double t = fmod((double)f / g_out.rate, 0.5);
            if (t < 0.15) v = g_out.amp * (float)sin(g_out.phase);
            g_out.phase += 2.0 * M_PI * g_out.freq / g_out.rate;
            if (g_out.phase > 2.0 * M_PI) g_out.phase -= 2.0 * M_PI;
        }
        out[2 * i] = v;
        out[2 * i + 1] = v;
    }
    g_out.frame += frames;
    return noErr;
}

SCP_API int scp_out_start(int mode, double freq, float amp, double period_s, char* err, int errlen)
{
    if (g_out.on) return 0;
    AudioComponentDescription cd = { kAudioUnitType_Output, kAudioUnitSubType_DefaultOutput, kAudioUnitManufacturer_Apple, 0, 0 };
    AudioComponent comp = AudioComponentFindNext(NULL, &cd);
    if (!comp) { set_err(err, errlen, @"no default output unit"); return -1; }
    OSStatus st = AudioComponentInstanceNew(comp, &g_out.unit);
    if (st != noErr) { set_err(err, errlen, @"AudioComponentInstanceNew: %@", fourcc(st)); return -1; }
    double rate = 0;
    scp_default_output(NULL, 0, NULL, 0, &rate);
    if (rate <= 0) rate = 48000;
    AudioStreamBasicDescription f = {0};
    f.mSampleRate = rate;
    f.mFormatID = kAudioFormatLinearPCM;
    f.mFormatFlags = kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked;
    f.mChannelsPerFrame = 2;
    f.mBitsPerChannel = 32;
    f.mBytesPerFrame = 8;
    f.mFramesPerPacket = 1;
    f.mBytesPerPacket = 8;
    st = AudioUnitSetProperty(g_out.unit, kAudioUnitProperty_StreamFormat, kAudioUnitScope_Input, 0, &f, sizeof(f));
    if (st != noErr) { set_err(err, errlen, @"stream format: %@", fourcc(st)); return -1; }
    AURenderCallbackStruct cb = { render, NULL };
    st = AudioUnitSetProperty(g_out.unit, kAudioUnitProperty_SetRenderCallback, kAudioUnitScope_Input, 0, &cb, sizeof(cb));
    if (st != noErr) { set_err(err, errlen, @"render callback: %@", fourcc(st)); return -1; }
    g_out.rate = rate; g_out.freq = freq; g_out.amp = amp; g_out.mode = mode; g_out.period_s = period_s > 0 ? period_s : 0.25;
    g_out.phase = 0; g_out.frame = 0; g_out.clicks = 0;
    atomic_store(&g_out.cw, 0); atomic_store(&g_out.cr, 0);
    if ((st = AudioUnitInitialize(g_out.unit)) != noErr) { set_err(err, errlen, @"AudioUnitInitialize: %@", fourcc(st)); return -1; }
    if ((st = AudioOutputUnitStart(g_out.unit)) != noErr) { set_err(err, errlen, @"AudioOutputUnitStart: %@", fourcc(st)); return -1; }
    g_out.on = 1;
    push_event(@"own output started: mode %d, %.0f Hz, amp %.3f, device rate %.0f", mode, freq, amp, rate);
    return 0;
}

SCP_API int scp_out_read_clicks(scp_click* out, int max)
{
    uint64_t r = atomic_load_explicit(&g_out.cr, memory_order_relaxed);
    uint64_t w = atomic_load_explicit(&g_out.cw, memory_order_acquire);
    int n = 0;
    while (r < w && n < max) { out[n++] = g_out.click[r % CLICK_CAP]; r++; }
    atomic_store_explicit(&g_out.cr, r, memory_order_release);
    return n;
}

SCP_API int scp_click_size(void) { return (int)sizeof(scp_click); }

SCP_API void scp_out_stop(void)
{
    if (!g_out.on) return;
    AudioOutputUnitStop(g_out.unit);
    AudioUnitUninitialize(g_out.unit);
    AudioComponentInstanceDispose(g_out.unit);
    g_out.unit = NULL;
    g_out.on = 0;
    push_event(@"own output stopped");
}
