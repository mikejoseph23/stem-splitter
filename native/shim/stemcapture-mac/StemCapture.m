// libstemcapture: macOS capture for Stem Splitter. A Core Audio process tap and a private aggregate device behind a flat
// C ABI (sc_*), plus the process listing, the permission state and the leftover-tap reaper the product needs.
//
// Follows the design M15 recommended (docs/live-capture-results.md, "Capture spike (M15)"; the probe it grew from is in
// native/spikes/capture/probe/):
//
//   * Taps are PRIVATE and mute with CATapMutedWhenTapped. A private tap goes away with its creator, and a
//     muted-when-tapped tap silences its source only while somebody reads it, so a crash or a SIGKILL can never leave the
//     Mac silent. (A public CATapMuted tap does, until another process destroys it.) sc_reap still removes leftover PUBLIC
//     taps that carry this app's name, in case an older build or a tool made one.
//   * An app target is a list of Core Audio process objects the caller resolves (helpers included). sc_tap_set_processes
//     retargets the running tap with no rebuild. Taps made from bundle ids give no audio for Chrome, so none is used.
//   * sc_tap_create never blocks. sc_tap_start can block for up to 90 s while the permission prompt is up, so the caller
//     runs it on a worker thread, never the UI thread.
//   * The IO callback only copies into a lock-free single-producer single-consumer ring and bumps atomics.
//   * Everything else (property listeners, events) runs on a private serial queue under a mutex.
//
// No AppKit, no private API except two read-only, run-time-loaded lookups that fail soft: TCCAccessPreflight (the
// system-audio permission state, which has no public check) and responsibility_get_pid_responsible_for_pid (maps a WebKit
// helper to the app that owns it).

#import <Foundation/Foundation.h>
#import <AppKit/AppKit.h>
#import <AVFoundation/AVFoundation.h>
#import <CoreAudio/CoreAudio.h>
#import <CoreAudio/CATapDescription.h>
#import <CoreAudio/AudioHardwareTapping.h>
#import <AudioToolbox/AudioToolbox.h>
#include <libproc.h>
#include <mach/mach_time.h>
#include <signal.h>
#include <stdatomic.h>
#include <pthread.h>
#include <dlfcn.h>
#include <string.h>
#include <unistd.h>
#include <errno.h>

#define SC_API __attribute__((visibility("default")))
#define SC_ABI 3

// Every tap this library makes is named "<prefix><pid>", so a reaper can tell whose it is and whether its creator lives.
#define SC_TAP_PREFIX "net.iadev.stem-splitter capture "

// ---------------------------------------------------------------------------------------------------------------------
// time and small helpers

static mach_timebase_info_data_t g_tb;
static uint64_t now_ns(void)
{
    if (g_tb.denom == 0) mach_timebase_info(&g_tb);
    return mach_absolute_time() * g_tb.numer / g_tb.denom;
}

SC_API int sc_abi_version(void) { return SC_ABI; }
SC_API uint64_t sc_now_ns(void) { return now_ns(); }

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

// The name of the current default output device, for the "output changed to X" sentence.
SC_API int sc_default_output_name(char* name, int len)
{
    AudioObjectID dev = default_output_device(0);
    if (dev == kAudioObjectUnknown) return -1;
    NSString* n = get_string(dev, kAudioObjectPropertyName);
    if (name && len > 0) strlcpy(name, n ? n.UTF8String : "", (size_t)len);
    return 0;
}

// The process object of the calling process, or 0 when it has opened no audio yet (a process only has an object once it
// is a Core Audio client). The caller re-asks after the process list changes.
SC_API uint32_t sc_self_process(void) { return pid_to_process(getpid()); }

// ---------------------------------------------------------------------------------------------------------------------
// process listing

typedef struct {
    uint32_t object_id;
    int32_t pid;
    int32_t owned_by_user;      // 1 when the process runs as the calling user
    int32_t running;
    int32_t running_input;
    int32_t running_output;
    int32_t reserved[2];
    char bundle_id[256];        // Core Audio's bundle id for the process (a helper has its own), or ""
    char app_id[256];           // what groups processes into one app: the owning .app's bundle id, or the executable's name
    char app_name[256];         // what the user sees: the owning .app's display name, or the executable's name
} sc_proc;

SC_API int sc_proc_size(void) { return (int)sizeof(sc_proc); }

typedef int (*responsible_fn)(pid_t);

static pid_t responsible_pid(pid_t pid)
{
    static responsible_fn fn;
    static dispatch_once_t once;
    dispatch_once(&once, ^{ fn = (responsible_fn)dlsym(RTLD_DEFAULT, "responsibility_get_pid_responsible_for_pid"); });
    if (!fn) return pid;
    int r = fn(pid);
    return r > 0 ? (pid_t)r : pid;
}

// The first ".app" bundle in an executable's path (the outermost one, so Chrome's helpers belong to Chrome), or nil.
static NSString* outer_app_path(const char* path)
{
    const char* p = path;
    while ((p = strstr(p, ".app")) != NULL) {
        if (p[4] == '/' || p[4] == 0) return [[NSString alloc] initWithBytes:path length:(NSUInteger)(p + 4 - path) encoding:NSUTF8StringEncoding];
        p += 4;
    }
    return nil;
}

static void copy_str(char* dst, size_t cap, NSString* s) { strlcpy(dst, s ? s.UTF8String : "", cap); }

// Fills app_id and app_name for a process: its owning .app when it lives inside one, otherwise (a command line tool, an XPC
// service) the executable's name. WebKit's helpers, which Safari and every WebKit app play audio through, belong to the app
// that launched them.
static void app_identity(pid_t pid, const char* bundle_id, sc_proc* p)
{
    char path[PROC_PIDPATHINFO_MAXSIZE] = { 0 };
    pid_t owner = pid;
    if (proc_pidpath(pid, path, sizeof(path)) <= 0) path[0] = 0;
    NSString* app = path[0] ? outer_app_path(path) : nil;
    if (app == nil && bundle_id && strncmp(bundle_id, "com.apple.WebKit.", 17) == 0) {
        pid_t r = responsible_pid(pid);
        if (r != pid) {
            char rpath[PROC_PIDPATHINFO_MAXSIZE] = { 0 };
            if (proc_pidpath(r, rpath, sizeof(rpath)) > 0) { app = outer_app_path(rpath); if (app) { owner = r; strlcpy(path, rpath, sizeof(path)); } }
        }
    }
    (void)owner;
    if (app != nil) {
        NSBundle* b = [NSBundle bundleWithPath:app];
        NSString* name = [b objectForInfoDictionaryKey:@"CFBundleDisplayName"];
        if (name.length == 0) name = [b objectForInfoDictionaryKey:@"CFBundleName"];
        if (name.length == 0) name = [[app lastPathComponent] stringByDeletingPathExtension];
        NSString* ident = b.bundleIdentifier;
        if (ident.length == 0) ident = [@"app:" stringByAppendingString:app];
        copy_str(p->app_name, sizeof(p->app_name), name);
        copy_str(p->app_id, sizeof(p->app_id), ident);
        return;
    }
    NSString* exe = path[0] ? [[NSString stringWithUTF8String:path] lastPathComponent] : nil;
    if (exe.length == 0) {
        char nm[64] = { 0 };
        proc_name(pid, nm, sizeof(nm));
        exe = nm[0] ? [NSString stringWithUTF8String:nm] : nil;
    }
    if (exe.length == 0) exe = bundle_id && bundle_id[0] ? @(bundle_id) : @"(unknown)";
    copy_str(p->app_name, sizeof(p->app_name), exe);
    copy_str(p->app_id, sizeof(p->app_id), [@"exe:" stringByAppendingString:exe]);
}

// Fills up to cap records with Core Audio's process objects. Returns the total number of process objects, or -1.
SC_API int sc_list_processes(sc_proc* out, int cap)
{
    @autoreleasepool {
        UInt32 size = 0;
        AudioObjectPropertyAddress a = { kAudioHardwarePropertyProcessObjectList, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };
        if (AudioObjectGetPropertyDataSize(kAudioObjectSystemObject, &a, 0, NULL, &size) != noErr) return -1;
        int n = (int)(size / sizeof(AudioObjectID));
        AudioObjectID* ids = calloc((size_t)n + 1, sizeof(AudioObjectID));
        if (AudioObjectGetPropertyData(kAudioObjectSystemObject, &a, 0, NULL, &size, ids) != noErr) { free(ids); return -1; }
        n = (int)(size / sizeof(AudioObjectID));
        uid_t me = getuid();
        for (int i = 0; i < n && i < cap; i++) {
            sc_proc* p = &out[i];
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
            struct proc_bsdinfo bsd;
            if (p->pid > 0 && proc_pidinfo(p->pid, PROC_PIDTBSDINFO, 0, &bsd, sizeof(bsd)) == (int)sizeof(bsd)) p->owned_by_user = bsd.pbi_uid == me ? 1 : 0;
            if (p->pid > 0) app_identity(p->pid, p->bundle_id, p);
        }
        free(ids);
        return n;
    }
}

// True when a bundle is an app a person opens: not an agent or a background-only program (menu bar extras, login items).
static int is_regular_app(NSBundle* b)
{
    NSDictionary* info = b.infoDictionary;
    if (info == nil) return 0;
    id type = info[@"CFBundlePackageType"];
    if ([type isKindOfClass:[NSString class]] && ![type isEqualToString:@"APPL"]) return 0;
    for (NSString* key in @[ @"LSUIElement", @"LSBackgroundOnly" ]) {
        id v = info[key];
        if ([v respondsToSelector:@selector(boolValue)] && [v boolValue]) return 0;
    }
    return 1;
}

// Fills up to cap records with the running apps of the calling user, whether or not they have opened audio: one record per
// process that is the main executable of an outermost .app bundle, with app_id and app_name as sc_list_processes gives them,
// so the two can be matched. object_id is 0 and the running fields are 0. Agents and background-only apps are left out.
// Reads the kernel's process table and each candidate's Info.plist; no AppKit, so it works without a run loop. Returns the
// number of apps found (which may exceed cap), or -1.
SC_API int sc_list_apps(sc_proc* out, int cap)
{
    @autoreleasepool {
        int count = proc_listallpids(NULL, 0); // a count of pids, not bytes
        if (count <= 0) return -1;
        int room = count + 64;
        pid_t* pids = calloc((size_t)room, sizeof(pid_t));
        int n = proc_listallpids(pids, room * (int)sizeof(pid_t));
        if (n < 0) { free(pids); return -1; }
        uid_t me = getuid();
        int found = 0;
        for (int i = 0; i < n; i++) {
            pid_t pid = pids[i];
            if (pid <= 0) continue;
            struct proc_bsdinfo bsd;
            if (proc_pidinfo(pid, PROC_PIDTBSDINFO, 0, &bsd, sizeof(bsd)) != (int)sizeof(bsd) || bsd.pbi_uid != me) continue;
            char path[PROC_PIDPATHINFO_MAXSIZE] = { 0 };
            if (proc_pidpath(pid, path, sizeof(path)) <= 0) continue;
            NSString* app = outer_app_path(path);
            if (app == nil) continue;
            // The system's own agents and services that happen to be bundled as apps (inside a framework or the system's
            // library) are not apps a person picks.
            if ([app rangeOfString:@".framework/"].location != NSNotFound || [app hasPrefix:@"/System/Library/"]) continue;
            // Only the app's own executable (X.app/Contents/MacOS/x), not a helper nested inside it.
            NSString* rest = [[NSString stringWithUTF8String:path] substringFromIndex:app.length];
            if (![rest hasPrefix:@"/Contents/MacOS/"] || [rest rangeOfString:@".app/"].location != NSNotFound) continue;
            NSBundle* b = [NSBundle bundleWithPath:app];
            if (b == nil || !is_regular_app(b)) continue;
            if (found < cap) {
                sc_proc* p = &out[found];
                memset(p, 0, sizeof(*p));
                p->pid = pid;
                p->owned_by_user = 1;
                NSString* name = [b objectForInfoDictionaryKey:@"CFBundleDisplayName"];
                if (name.length == 0) name = [b objectForInfoDictionaryKey:@"CFBundleName"];
                if (name.length == 0) name = [[app lastPathComponent] stringByDeletingPathExtension];
                NSString* ident = b.bundleIdentifier;
                if (ident.length == 0) ident = [@"app:" stringByAppendingString:app];
                copy_str(p->bundle_id, sizeof(p->bundle_id), b.bundleIdentifier);
                copy_str(p->app_id, sizeof(p->app_id), ident);
                copy_str(p->app_name, sizeof(p->app_name), name);
            }
            found++;
        }
        free(pids);
        return found;
    }
}

// ---------------------------------------------------------------------------------------------------------------------
// app icons

// Draws an app's icon into `bgra` as premultiplied BGRA pixels, size x size, the top row first: the icon of a running app
// with this app id (a bundle id, as sc_list_apps and sc_list_processes give it), else the icon of the installed app the
// bundle id names; for an "app:<path>" id, the bundle at that path. Returns 1 when it drew an icon, 0 when there is none
// (an "exe:" id, an app that is gone), -1 for bad arguments. Any thread; it needs no run loop and no window.
SC_API int sc_app_icon(const char* app_id, int size, uint8_t* bgra, int cap)
{
    if (app_id == NULL || bgra == NULL || size <= 0 || size > 1024 || cap < size * size * 4) return -1;
    @autoreleasepool {
        NSString* ident = [NSString stringWithUTF8String:app_id];
        if (ident.length == 0 || [ident hasPrefix:@"exe:"]) return 0;
        NSWorkspace* ws = [NSWorkspace sharedWorkspace];
        NSImage* icon = nil;
        if ([ident hasPrefix:@"app:"]) {
            NSString* path = [ident substringFromIndex:4];
            if ([[NSFileManager defaultManager] fileExistsAtPath:path]) icon = [ws iconForFile:path];
        } else {
            for (NSRunningApplication* a in [NSRunningApplication runningApplicationsWithBundleIdentifier:ident]) {
                if (a.icon != nil) { icon = a.icon; break; }
            }
            if (icon == nil) {
                NSURL* url = [ws URLForApplicationWithBundleIdentifier:ident];
                if (url != nil) icon = [ws iconForFile:url.path];
            }
        }
        if (icon == nil) return 0;
        NSRect rect = NSMakeRect(0, 0, size, size);
        CGImageRef image = [icon CGImageForProposedRect:&rect context:nil hints:nil];
        if (image == NULL) return 0;
        memset(bgra, 0, (size_t)size * (size_t)size * 4);
        CGColorSpaceRef space = CGColorSpaceCreateWithName(kCGColorSpaceSRGB);
        CGContextRef ctx = CGBitmapContextCreate(bgra, (size_t)size, (size_t)size, 8, (size_t)size * 4, space,
                                                 (CGBitmapInfo)kCGImageAlphaPremultipliedFirst | kCGBitmapByteOrder32Little);
        CGColorSpaceRelease(space);
        if (ctx == NULL) return 0;
        CGContextSetInterpolationQuality(ctx, kCGInterpolationHigh);
        CGContextDrawImage(ctx, CGRectMake(0, 0, size, size), image);
        CGContextRelease(ctx);
        return 1;
    }
}

// The nominal rate of the default system output device, which is the clock a new tap's aggregate device runs on. 0 when
// there is no output device.
SC_API double sc_default_output_rate(void)
{
    AudioObjectID dev = default_output_device(1);
    if (dev == kAudioObjectUnknown) return 0;
    Float64 rate = 0; UInt32 size = sizeof(rate);
    get_prop(dev, kAudioDevicePropertyNominalSampleRate, kAudioObjectPropertyScopeGlobal, 0, NULL, &size, &rate);
    return rate;
}

// ---------------------------------------------------------------------------------------------------------------------
// watching for an app to open audio, or to quit, before there is a tap

enum { SC_WATCH_PROCESS_LIST = 1, SC_WATCH_EXITED = 2 };

static dispatch_queue_t listener_queue(void);

typedef struct sc_watch {
    _Atomic int flags;
    AudioObjectPropertyListenerBlock lb_procs;
    pthread_mutex_t lock;
    NSMutableArray* exits;      // dispatch sources, one per watched pid
} sc_watch;

static void cancel_exits(sc_watch* w)
{
    for (dispatch_source_t s in w->exits) dispatch_source_cancel(s);
    [w->exits removeAllObjects];
}

// Starts listening for changes to Core Audio's process list (a process opened or closed audio). Nothing is polled: the
// listener sets a flag that sc_watch_poll reads and clears. Returns NULL on failure.
SC_API sc_watch* sc_watch_create(void)
{
    @autoreleasepool {
        sc_watch* w = calloc(1, sizeof(sc_watch));
        pthread_mutex_init(&w->lock, NULL);
        w->exits = [NSMutableArray array]; // a strong field in zeroed memory, as the tap's listener blocks are
        sc_watch* wp = w;
        AudioObjectPropertyListenerBlock b = ^(UInt32 cnt, const AudioObjectPropertyAddress* a) {
            (void)cnt; (void)a; atomic_fetch_or(&wp->flags, SC_WATCH_PROCESS_LIST);
        };
        AudioObjectPropertyAddress addr = { kAudioHardwarePropertyProcessObjectList, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };
        if (AudioObjectAddPropertyListenerBlock(kAudioObjectSystemObject, &addr, listener_queue(), b) != noErr) {
            w->exits = nil;
            pthread_mutex_destroy(&w->lock);
            free(w);
            return NULL;
        }
        w->lb_procs = b;
        return w;
    }
}

// Replaces the set of processes whose exit is reported (the chosen app's own processes). A pid that is already gone is
// reported at once. Returns 0, or -1.
SC_API int sc_watch_pids(sc_watch* w, const int32_t* pids, int n)
{
    if (!w) return -1;
    @autoreleasepool {
        pthread_mutex_lock(&w->lock);
        cancel_exits(w);
        sc_watch* wp = w;
        for (int i = 0; i < n; i++) {
            if (pids[i] <= 0) continue;
            dispatch_source_t s = dispatch_source_create(DISPATCH_SOURCE_TYPE_PROC, (uintptr_t)pids[i], DISPATCH_PROC_EXIT, listener_queue());
            if (s == NULL) { atomic_fetch_or(&wp->flags, SC_WATCH_EXITED); continue; }
            dispatch_source_set_event_handler(s, ^{ atomic_fetch_or(&wp->flags, SC_WATCH_EXITED); });
            dispatch_resume(s);
            [w->exits addObject:s];
            if (kill((pid_t)pids[i], 0) != 0 && errno == ESRCH) atomic_fetch_or(&wp->flags, SC_WATCH_EXITED); // gone before the source armed
        }
        pthread_mutex_unlock(&w->lock);
        return 0;
    }
}

// What happened since the last call, as SC_WATCH_* bits (0 for nothing), and clears it.
SC_API int sc_watch_poll(sc_watch* w) { return w ? atomic_exchange(&w->flags, 0) : 0; }

SC_API void sc_watch_destroy(sc_watch* w)
{
    if (!w) return;
    @autoreleasepool {
        AudioObjectPropertyAddress addr = { kAudioHardwarePropertyProcessObjectList, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };
        AudioObjectRemovePropertyListenerBlock(kAudioObjectSystemObject, &addr, listener_queue(), w->lb_procs);
        w->lb_procs = nil;
        pthread_mutex_lock(&w->lock);
        cancel_exits(w);
        pthread_mutex_unlock(&w->lock);
        // A listener or exit handler may still be queued; let it drain before the memory goes.
        dispatch_sync(listener_queue(), ^{});
        w->exits = nil;
        pthread_mutex_destroy(&w->lock);
        free(w);
    }
}

// ---------------------------------------------------------------------------------------------------------------------
// permissions

// The system-audio capture permission, from the private TCCAccessPreflight (read only, loaded at run time): 0 granted,
// 1 denied, 2 not determined, -1 unknown (the symbol is missing). The value is cached per process: a process that was just
// granted keeps reading 2 until it is restarted, so the caller remembers a grant it saw itself.
SC_API int sc_tcc_system_audio(void)
{
    void* h = dlopen("/System/Library/PrivateFrameworks/TCC.framework/Versions/A/TCC", RTLD_LAZY);
    if (!h) return -1;
    typedef int (*preflight_fn)(CFStringRef, CFDictionaryRef);
    preflight_fn f = (preflight_fn)dlsym(h, "TCCAccessPreflight");
    if (!f) return -1;
    int r = f(CFSTR("kTCCServiceAudioCapture"), NULL);
    return (r == 0 || r == 1 || r == 2) ? r : -1;
}

// The microphone permission, from the public API: 0 granted, 1 denied or restricted, 2 not determined.
SC_API int sc_mic_status(void)
{
    switch ([AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeAudio]) {
        case AVAuthorizationStatusAuthorized: return 0;
        case AVAuthorizationStatusNotDetermined: return 2;
        default: return 1;
    }
}

// Asks for the microphone, which shows the OS prompt when the state is not determined. Waits for the answer for at most
// timeout_ms. Returns the state as sc_mic_status does, 2 if the user has not answered by then.
SC_API int sc_mic_request(int timeout_ms)
{
    if (sc_mic_status() != 2) return sc_mic_status();
    dispatch_semaphore_t sem = dispatch_semaphore_create(0);
    [AVCaptureDevice requestAccessForMediaType:AVMediaTypeAudio completionHandler:^(BOOL granted) { (void)granted; dispatch_semaphore_signal(sem); }];
    dispatch_semaphore_wait(sem, dispatch_time(DISPATCH_TIME_NOW, (int64_t)timeout_ms * NSEC_PER_MSEC));
    return sc_mic_status();
}

// ---------------------------------------------------------------------------------------------------------------------
// the tap

enum { SC_EV_DEFAULT_OUTPUT = 1, SC_EV_TAP_FORMAT = 2, SC_EV_AGGREGATE_DEAD = 3, SC_EV_PROCESS_LIST = 4, SC_EV_RATE = 5, SC_EV_OVERLOAD = 6 };

#define EVENT_CAP 64

typedef struct sc_tap {
    AudioObjectID tap;
    AudioObjectID agg;
    AudioDeviceIOProcID proc;
    AudioStreamBasicDescription fmt;
    double rate;                // the aggregate's nominal rate at create; the ring's rate
    int channels;               // ring channel count, 2
    int mute;
    _Atomic int running;
    _Atomic int in_start;       // a thread is inside AudioDeviceCreateIOProcID/AudioDeviceStart (the prompt may hold it)
    _Atomic int closing;

    float* ring;
    uint32_t cap;               // frames
    _Atomic uint64_t w, r;      // frames written / read
    _Atomic uint64_t overrun_frames;

    _Atomic uint64_t callbacks, zero_callbacks, frames_total;
    _Atomic uint64_t last_callback_ns, last_nonzero_ns;
    _Atomic uint32_t peak_bits; // max |sample| since the last stats read, as float bits

    pthread_mutex_t ev_lock;
    int ev_code[EVENT_CAP];
    int ev_head, ev_count;

    AudioObjectPropertyListenerBlock lb_tap_fmt, lb_alive, lb_rate, lb_overload, lb_def, lb_procs;
} sc_tap;

static dispatch_queue_t listener_queue(void)
{
    static dispatch_queue_t q;
    static dispatch_once_t once;
    dispatch_once(&once, ^{ q = dispatch_queue_create("net.iadev.stemcapture.listeners", DISPATCH_QUEUE_SERIAL); });
    return q;
}

static void push_event(sc_tap* t, int code)
{
    pthread_mutex_lock(&t->ev_lock);
    // Repeats of one event while it is still waiting add nothing.
    int dup = 0;
    for (int i = 0; i < t->ev_count; i++) if (t->ev_code[(t->ev_head + i) % EVENT_CAP] == code) dup = 1;
    if (!dup) {
        if (t->ev_count == EVENT_CAP) { t->ev_head = (t->ev_head + 1) % EVENT_CAP; t->ev_count--; }
        t->ev_code[(t->ev_head + t->ev_count) % EVENT_CAP] = code;
        t->ev_count++;
    }
    pthread_mutex_unlock(&t->ev_lock);
}

// Returns 1 and the oldest pending event code, or 0 when there is none.
SC_API int sc_tap_poll_event(sc_tap* t, int* code)
{
    if (!t) return 0;
    int got = 0;
    pthread_mutex_lock(&t->ev_lock);
    if (t->ev_count > 0) {
        *code = t->ev_code[t->ev_head];
        t->ev_head = (t->ev_head + 1) % EVENT_CAP;
        t->ev_count--;
        got = 1;
    }
    pthread_mutex_unlock(&t->ev_lock);
    return got;
}

// Where the tap's samples sit inside the aggregate device's input buffers.
//
// The aggregate's input is the main sub-device's own input streams (the default output is an audio interface with
// inputs, say) followed by the tap, which comes last. Reading buffer 0 then captured the interface's microphone inputs
// (as two buffers read as planar, at twice the frame count). So the tap is the trailing buffer when that is interleaved
// (two channels), or the trailing two buffers when they are planar; inside one wide interleaved buffer it is the last
// channels. The tap is always stereo, so a mono trailing buffer means planar.
typedef struct {
    const float* data;   // interleaved: the buffer; planar: the left channel
    const float* right;  // planar only
    int interleaved;
    int stride;          // floats per frame in `data` (interleaved)
    int offset;          // first tap channel inside a frame (interleaved)
    int width;           // tap channels available inside a frame (interleaved)
    uint32_t frames;
} tap_view;

static int tap_view_of(const AudioBufferList* in, int ch, tap_view* v)
{
    if (in == NULL || in->mNumberBuffers == 0) return 0;
    uint32_t nb = in->mNumberBuffers;
    const AudioBuffer* tapBuf = &in->mBuffers[nb - 1];
    int interleaved = nb == 1 || tapBuf->mNumberChannels >= 2;
    int bch = interleaved ? (int)tapBuf->mNumberChannels : 1;
    if (bch <= 0 || tapBuf->mData == NULL) return 0;
    const AudioBuffer* left = nb >= 2 ? &in->mBuffers[nb - 2] : tapBuf;
    if (!interleaved && left->mData == NULL) return 0;
    v->interleaved = interleaved;
    v->stride = bch;
    v->offset = interleaved && bch > ch ? bch - ch : 0;
    v->width = bch - v->offset;
    v->data = (const float*)(interleaved ? tapBuf->mData : left->mData);
    v->right = (const float*)tapBuf->mData;
    v->frames = tapBuf->mDataByteSize / (uint32_t)(sizeof(float) * (uint32_t)bch);
    return 1;
}

static inline float tap_sample(const tap_view* v, uint32_t i, int c)
{
    if (v->interleaved) return v->data[i * (uint32_t)v->stride + (uint32_t)v->offset + (uint32_t)(c < v->width ? c : v->width - 1)];
    return (c == 0 ? v->data : v->right)[i];
}

// Test hook: runs the layout choice above on a caller-built AudioBufferList and writes `ch` floats per frame (the tap's
// samples, as the IO callback would put them in its ring). Returns the frames in the tap's buffer (at most max_frames are
// written), or 0 when the list holds no usable tap. No Core Audio, no permission.
SC_API uint32_t sc_extract_tap(const void* buffer_list, int ch, float* out, uint32_t max_frames)
{
    tap_view v;
    if (ch <= 0 || !tap_view_of((const AudioBufferList*)buffer_list, ch, &v)) return 0;
    for (uint32_t i = 0; i < v.frames && i < max_frames; i++)
        for (int c = 0; c < ch; c++) out[i * (uint32_t)ch + (uint32_t)c] = tap_sample(&v, i, c);
    return v.frames;
}

static OSStatus io_proc(AudioObjectID dev, const AudioTimeStamp* now, const AudioBufferList* in, const AudioTimeStamp* inTime,
                        AudioBufferList* out, const AudioTimeStamp* outTime, void* ctx)
{
    (void)dev; (void)now; (void)inTime; (void)out; (void)outTime;
    sc_tap* t = (sc_tap*)ctx;
    uint64_t t_ns = now_ns();
    if (in == NULL || in->mNumberBuffers == 0) return noErr;

    const int ch = t->channels;
    tap_view view;
    if (!tap_view_of(in, ch, &view)) return noErr;
    uint32_t frames = view.frames;

    uint64_t w = atomic_load_explicit(&t->w, memory_order_relaxed);
    uint64_t r = atomic_load_explicit(&t->r, memory_order_acquire);
    uint64_t space = t->cap - (w - r);
    uint32_t n = frames <= space ? frames : (uint32_t)space;
    if (n < frames) atomic_fetch_add_explicit(&t->overrun_frames, frames - n, memory_order_relaxed);

    int all_zero = 1;
    float peak = 0.f;
    for (uint32_t i = 0; i < frames; i++) {
        float* dst = t->ring + ((w + i) % t->cap) * (uint32_t)ch;
        for (int c = 0; c < ch; c++) {
            float v = tap_sample(&view, i, c);
            if (v != 0.f) all_zero = 0;
            float a = v < 0 ? -v : v;
            if (a > peak) peak = a;
            if (i < n) dst[c] = v;
        }
    }
    atomic_store_explicit(&t->w, w + n, memory_order_release);

    atomic_fetch_add_explicit(&t->frames_total, frames, memory_order_relaxed);
    atomic_fetch_add_explicit(&t->callbacks, 1, memory_order_relaxed);
    atomic_store_explicit(&t->last_callback_ns, t_ns, memory_order_relaxed);
    if (all_zero) atomic_fetch_add_explicit(&t->zero_callbacks, 1, memory_order_relaxed);
    else atomic_store_explicit(&t->last_nonzero_ns, t_ns, memory_order_relaxed);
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
    AudioObjectAddPropertyListenerBlock(obj, &a, listener_queue(), b);
}

static void remove_listener(AudioObjectID obj, AudioObjectPropertySelector sel, AudioObjectPropertyScope scope,
                            AudioObjectPropertyListenerBlock __strong* slot)
{
    if (*slot == nil) return;
    AudioObjectPropertyAddress a = { sel, scope, kAudioObjectPropertyElementMain };
    AudioObjectRemovePropertyListenerBlock(obj, &a, listener_queue(), *slot);
    *slot = nil;
}

static NSArray<NSNumber*>* process_array(const uint32_t* objs, int n)
{
    NSMutableArray* a = [NSMutableArray array];
    for (int i = 0; i < n; i++) if (objs[i] != kAudioObjectUnknown) [a addObject:@(objs[i])];
    return a;
}

// Creates a private tap and a private aggregate device; does not start IO and never blocks.
//   global:   0 = mix down the listed process objects; 1 = everything except the listed process objects
//   objs:     Core Audio process object ids (from sc_list_processes / sc_self_process)
//   mute:     1 = silence the source while this tap is being read (CATapMutedWhenTapped), 0 = leave it playing
//   ring_frames: ring size in frames (0 = about 4 s at 48 kHz)
// The tap is always stereo. Returns NULL and fills err on failure.
SC_API sc_tap* sc_tap_create(int global, const uint32_t* objs, int n, int mute, int ring_frames, char* err, int errlen)
{
    @autoreleasepool {
        NSArray<NSNumber*>* procs = process_array(objs, n);
        if (!global && procs.count == 0) {
            set_err(err, errlen, @"There is nothing to capture: the app has no audio process.");
            return NULL;
        }
        CATapDescription* d = global ? [[CATapDescription alloc] initStereoGlobalTapButExcludeProcesses:procs]
                                     : [[CATapDescription alloc] initStereoMixdownOfProcesses:procs];
        d.name = [NSString stringWithFormat:@SC_TAP_PREFIX "%d", getpid()];
        d.privateTap = YES;
        d.muteBehavior = mute ? CATapMutedWhenTapped : CATapUnmuted;

        sc_tap* t = calloc(1, sizeof(sc_tap));
        pthread_mutex_init(&t->ev_lock, NULL);
        t->mute = mute;
        OSStatus st = AudioHardwareCreateProcessTap(d, &t->tap);
        if (st != noErr) { set_err(err, errlen, @"AudioHardwareCreateProcessTap failed: %@", fourcc(st)); free(t); return NULL; }

        UInt32 size = sizeof(t->fmt);
        if (get_prop(t->tap, kAudioTapPropertyFormat, kAudioObjectPropertyScopeGlobal, 0, NULL, &size, &t->fmt) != noErr)
            memset(&t->fmt, 0, sizeof(t->fmt));
        t->channels = 2;

        NSString* tapUID = get_string(t->tap, kAudioTapPropertyUID);
        if (tapUID == nil) tapUID = d.UUID.UUIDString;

        NSMutableDictionary* agg = [@{
            @kAudioAggregateDeviceNameKey: @"Stem Splitter capture",
            @kAudioAggregateDeviceUIDKey: [NSString stringWithFormat:@"net.iadev.stem-splitter.capture.%@", [NSUUID UUID].UUIDString],
            @kAudioAggregateDeviceIsPrivateKey: @YES,
            @kAudioAggregateDeviceIsStackedKey: @NO,
            @kAudioAggregateDeviceTapAutoStartKey: @YES,
            @kAudioAggregateDeviceTapListKey: @[ @{ @kAudioSubTapUIDKey: tapUID, @kAudioSubTapDriftCompensationKey: @YES } ],
        } mutableCopy];
        // The default system output is the main sub-device: it is the clock the tapped audio is rendered on.
        AudioObjectID out = default_output_device(1);
        NSString* outUID = out ? get_string(out, kAudioDevicePropertyDeviceUID) : nil;
        if (outUID) {
            agg[@kAudioAggregateDeviceMainSubDeviceKey] = outUID;
            agg[@kAudioAggregateDeviceSubDeviceListKey] = @[ @{ @kAudioSubDeviceUIDKey: outUID } ];
        }
        st = AudioHardwareCreateAggregateDevice((__bridge CFDictionaryRef)agg, &t->agg);
        if (st != noErr) {
            AudioHardwareDestroyProcessTap(t->tap);
            set_err(err, errlen, @"AudioHardwareCreateAggregateDevice failed: %@", fourcc(st));
            pthread_mutex_destroy(&t->ev_lock);
            free(t);
            return NULL;
        }

        Float64 rate = 0; size = sizeof(rate);
        get_prop(t->agg, kAudioDevicePropertyNominalSampleRate, kAudioObjectPropertyScopeGlobal, 0, NULL, &size, &rate);
        t->rate = rate > 0 ? rate : (t->fmt.mSampleRate > 0 ? t->fmt.mSampleRate : 48000);

        t->cap = (uint32_t)(ring_frames > 0 ? ring_frames : 48000 * 4);
        t->ring = calloc((size_t)t->cap * (size_t)t->channels, sizeof(float));
        atomic_store(&t->last_nonzero_ns, now_ns());

        sc_tap* tp = t;
        AudioObjectID tapID = t->tap, aggID = t->agg;
        add_listener(tapID, kAudioTapPropertyFormat, kAudioObjectPropertyScopeGlobal, &t->lb_tap_fmt, ^(UInt32 cnt, const AudioObjectPropertyAddress* a) {
            (void)cnt; (void)a; push_event(tp, SC_EV_TAP_FORMAT);
        });
        add_listener(aggID, kAudioDevicePropertyDeviceIsAlive, kAudioObjectPropertyScopeGlobal, &t->lb_alive, ^(UInt32 cnt, const AudioObjectPropertyAddress* a) {
            (void)cnt; (void)a;
            UInt32 alive = 1, s = sizeof(alive);
            get_prop(aggID, kAudioDevicePropertyDeviceIsAlive, kAudioObjectPropertyScopeGlobal, 0, NULL, &s, &alive);
            if (!alive) push_event(tp, SC_EV_AGGREGATE_DEAD);
        });
        add_listener(aggID, kAudioDevicePropertyNominalSampleRate, kAudioObjectPropertyScopeGlobal, &t->lb_rate, ^(UInt32 cnt, const AudioObjectPropertyAddress* a) {
            (void)cnt; (void)a; push_event(tp, SC_EV_RATE);
        });
        add_listener(aggID, kAudioDeviceProcessorOverload, kAudioObjectPropertyScopeGlobal, &t->lb_overload, ^(UInt32 cnt, const AudioObjectPropertyAddress* a) {
            (void)cnt; (void)a; push_event(tp, SC_EV_OVERLOAD);
        });
        add_listener(kAudioObjectSystemObject, kAudioHardwarePropertyDefaultOutputDevice, kAudioObjectPropertyScopeGlobal, &t->lb_def, ^(UInt32 cnt, const AudioObjectPropertyAddress* a) {
            (void)cnt; (void)a; push_event(tp, SC_EV_DEFAULT_OUTPUT);
        });
        add_listener(kAudioObjectSystemObject, kAudioHardwarePropertyProcessObjectList, kAudioObjectPropertyScopeGlobal, &t->lb_procs, ^(UInt32 cnt, const AudioObjectPropertyAddress* a) {
            (void)cnt; (void)a; push_event(tp, SC_EV_PROCESS_LIST);
        });
        return t;
    }
}

// Replaces the tap's process list while it runs (kAudioTapPropertyDescription is settable): the tapped processes of an app
// tap, the excluded ones of a whole-system tap. Takes effect at once, with no break in the callbacks. Returns 0 or an OSStatus.
SC_API int sc_tap_set_processes(sc_tap* t, const uint32_t* objs, int n)
{
    if (!t) return -1;
    @autoreleasepool {
        CFTypeRef ref = NULL; UInt32 size = sizeof(ref);
        OSStatus st = get_prop(t->tap, kAudioTapPropertyDescription, kAudioObjectPropertyScopeGlobal, 0, NULL, &size, &ref);
        if (st != noErr || ref == NULL) return st != noErr ? st : -1;
        CATapDescription* d = (__bridge_transfer CATapDescription*)ref;
        d.processes = process_array(objs, n);
        AudioObjectPropertyAddress a = { kAudioTapPropertyDescription, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };
        CFTypeRef nd = (__bridge CFTypeRef)d;
        return AudioObjectSetPropertyData(t->tap, &a, 0, NULL, sizeof(nd), &nd);
    }
}

// The ring's rate and channel count. The rate is the aggregate's nominal rate when the tap was created.
SC_API int sc_tap_format(sc_tap* t, double* rate, int* channels)
{
    if (!t) return -1;
    if (rate) *rate = t->rate;
    if (channels) *channels = t->channels;
    return 0;
}

// Starts the IO. BLOCKS while the permission prompt is up (up to about 90 s in the spike), so call it from a worker
// thread. A denied or not yet answered permission is not an error here: no callbacks arrive (see sc_tap_stats).
SC_API int sc_tap_start(sc_tap* t, char* err, int errlen)
{
    if (!t) return -1;
    if (atomic_load(&t->running)) return 0;
    atomic_store(&t->in_start, 1);
    int rc = 0;
    OSStatus st = AudioDeviceCreateIOProcID(t->agg, io_proc, t, &t->proc);
    if (st != noErr) { set_err(err, errlen, @"AudioDeviceCreateIOProcID failed: %@", fourcc(st)); rc = -1; }
    else if (atomic_load(&t->closing)) { AudioDeviceDestroyIOProcID(t->agg, t->proc); t->proc = NULL; rc = -2; }
    else {
        st = AudioDeviceStart(t->agg, t->proc);
        if (st != noErr) { set_err(err, errlen, @"AudioDeviceStart failed: %@", fourcc(st)); rc = -1; }
        else atomic_store(&t->running, 1);
    }
    atomic_store(&t->in_start, 0);
    return rc;
}

SC_API int sc_tap_stop(sc_tap* t)
{
    if (!t || !atomic_exchange(&t->running, 0)) return 0;
    OSStatus st = AudioDeviceStop(t->agg, t->proc);
    AudioDeviceDestroyIOProcID(t->agg, t->proc);
    t->proc = NULL;
    return st == noErr ? 0 : -1;
}

// Stops, removes the listeners, destroys the aggregate device and then the tap (which releases the mute), and frees the
// ring. Safe while sc_tap_start is blocked on another thread: destroying the devices lets it return. If that thread does
// not come back within 5 s the memory is left alone rather than freed under it.
SC_API void sc_tap_destroy(sc_tap* t)
{
    if (!t) return;
    atomic_store(&t->closing, 1);
    sc_tap_stop(t);
    remove_listener(t->tap, kAudioTapPropertyFormat, kAudioObjectPropertyScopeGlobal, &t->lb_tap_fmt);
    remove_listener(t->agg, kAudioDevicePropertyDeviceIsAlive, kAudioObjectPropertyScopeGlobal, &t->lb_alive);
    remove_listener(t->agg, kAudioDevicePropertyNominalSampleRate, kAudioObjectPropertyScopeGlobal, &t->lb_rate);
    remove_listener(t->agg, kAudioDeviceProcessorOverload, kAudioObjectPropertyScopeGlobal, &t->lb_overload);
    remove_listener(kAudioObjectSystemObject, kAudioHardwarePropertyDefaultOutputDevice, kAudioObjectPropertyScopeGlobal, &t->lb_def);
    remove_listener(kAudioObjectSystemObject, kAudioHardwarePropertyProcessObjectList, kAudioObjectPropertyScopeGlobal, &t->lb_procs);
    if (t->agg) AudioHardwareDestroyAggregateDevice(t->agg);
    if (t->tap) AudioHardwareDestroyProcessTap(t->tap);
    // A listener block may still be queued; let it drain before the memory goes.
    dispatch_sync(listener_queue(), ^{});
    for (int i = 0; i < 500 && atomic_load(&t->in_start); i++) usleep(10000);
    if (atomic_load(&t->in_start)) return;
    free(t->ring);
    pthread_mutex_destroy(&t->ev_lock);
    free(t);
}

// Reads up to max_frames stereo frames (interleaved floats). Non-blocking.
SC_API int sc_tap_read(sc_tap* t, float* out, int max_frames)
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

typedef struct {
    uint64_t callbacks, zero_callbacks, frames_total, overrun_frames;
    uint64_t now_ns, last_callback_ns, last_nonzero_ns;     // one clock (sc_now_ns); last_* are 0 until the first callback / the tap's creation
    float peak;                                              // loudest sample since the last read of the stats
    int32_t running;
    int32_t reserved;
} sc_stats;

SC_API int sc_stats_size(void) { return (int)sizeof(sc_stats); }

SC_API int sc_tap_stats(sc_tap* t, sc_stats* s)
{
    if (!t || !s) return -1;
    s->callbacks = atomic_load(&t->callbacks);
    s->zero_callbacks = atomic_load(&t->zero_callbacks);
    s->frames_total = atomic_load(&t->frames_total);
    s->overrun_frames = atomic_load(&t->overrun_frames);
    s->now_ns = now_ns();
    s->last_callback_ns = atomic_load(&t->last_callback_ns);
    s->last_nonzero_ns = atomic_load(&t->last_nonzero_ns);
    uint32_t pb = atomic_exchange(&t->peak_bits, 0);
    memcpy(&s->peak, &pb, 4);
    s->running = atomic_load(&t->running);
    s->reserved = 0;
    return 0;
}

// ---------------------------------------------------------------------------------------------------------------------
// leftover taps

static NSArray<NSNumber*>* public_taps(void)
{
    AudioObjectPropertyAddress a = { kAudioHardwarePropertyTapList, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };
    UInt32 size = 0;
    if (AudioObjectGetPropertyDataSize(kAudioObjectSystemObject, &a, 0, NULL, &size) != noErr || size == 0) return @[];
    AudioObjectID* ids = calloc(size / sizeof(AudioObjectID) + 1, sizeof(AudioObjectID));
    AudioObjectGetPropertyData(kAudioObjectSystemObject, &a, 0, NULL, &size, ids);
    NSMutableArray* out = [NSMutableArray array];
    for (UInt32 i = 0; i < size / sizeof(AudioObjectID); i++) [out addObject:@(ids[i])];
    free(ids);
    return out;
}

// Destroys public taps this app's name is on whose creating process is gone (or, with dead_only 0, any of them except
// the calling process's own). The name carries the creator's pid. Private taps are invisible here and need no reaping: they
// die with their creator. Returns how many were destroyed. No permission is needed.
SC_API int sc_reap(int dead_only)
{
    @autoreleasepool {
        int destroyed = 0;
        for (NSNumber* n in public_taps()) {
            AudioObjectID tap = n.unsignedIntValue;
            CFTypeRef ref = NULL; UInt32 size = sizeof(ref);
            if (get_prop(tap, kAudioTapPropertyDescription, kAudioObjectPropertyScopeGlobal, 0, NULL, &size, &ref) != noErr || ref == NULL) continue;
            CATapDescription* d = (__bridge_transfer CATapDescription*)ref;
            NSString* name = d.name ?: @"";
            if (![name hasPrefix:@SC_TAP_PREFIX]) continue;
            int pid = [[name substringFromIndex:strlen(SC_TAP_PREFIX)] intValue];
            if (pid == getpid()) continue;
            int alive = pid > 0 && (kill((pid_t)pid, 0) == 0 || errno == EPERM);
            if (dead_only && alive) continue;
            if (AudioHardwareDestroyProcessTap(tap) == noErr) destroyed++;
        }
        return destroyed;
    }
}

// How many public taps carry this app's name (for tests and diagnostics).
SC_API int sc_count_public_taps(void)
{
    @autoreleasepool {
        int count = 0;
        for (NSNumber* n in public_taps()) {
            CFTypeRef ref = NULL; UInt32 size = sizeof(ref);
            if (get_prop(n.unsignedIntValue, kAudioTapPropertyDescription, kAudioObjectPropertyScopeGlobal, 0, NULL, &size, &ref) != noErr || ref == NULL) continue;
            CATapDescription* d = (__bridge_transfer CATapDescription*)ref;
            if ([d.name hasPrefix:@SC_TAP_PREFIX]) count++;
        }
        return count;
    }
}
