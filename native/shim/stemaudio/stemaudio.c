/* stemaudio: the realtime audio shim behind StemSplitter.Platform's MiniAudioEngine.
 *
 * What it does
 * ------------
 * The device callback (miniaudio, on the OS audio thread) pulls interleaved stem frames from a lock-free
 * single-producer single-consumer ring that managed code fills, applies a ramped gain per stem, sums the stems to
 * stereo, adds the monitor input, applies the ramped master gain, updates peak meters, and writes the result to the
 * device and to the record tap. Nothing on the audio thread calls back into managed code, takes a lock, allocates or
 * makes a system call, so the .NET garbage collector can never cause a dropout.
 *
 * Threads and ownership
 * ---------------------
 *   managed feeder   sa_write, sa_flush                 producer of the stem ring (the caller serializes these)
 *   audio thread     process()                          consumer of the stem ring, producer of the record tap
 *   input thread     on_input() (separate input device) producer of the monitor ring and the input tap
 *   managed readers  sa_read_record, sa_read_input      consumers of the taps (one reader each)
 *   any thread       gains, levels, clock, stats        atomics only
 *   managed control  configure, open, start, stop, close, devices   the caller serializes these
 *
 * Every frame runs at 44.1 kHz on our side. miniaudio converts to and from the device rate (see README.md for which
 * resampler that is on Core Audio and why its filter order is raised).
 *
 * Generations
 * -----------
 * sa_flush(gen) never touches the consumer's read index while a callback may be running. It records the write index
 * as "discard until" and then publishes the new generation (release). The callback sees the new generation (acquire),
 * skips everything before the discard index, resets the played-frame counter and only then plays. So no frame queued
 * before a flush is ever played after it, and the clock never mixes two generations. While no callback can run (the
 * device is stopped or not open) the flush is applied at once.
 *
 * Speed
 * -----
 * sa_set_speed slows the stem mix down (or speeds it up) without changing its pitch: one Signalsmith Stretch instance
 * (stretch.cpp) on the summed stereo mix, after the stem faders and before the monitor input and the master. At speed
 * 1 the stretcher is bypassed and the mix is bit for bit what it was. Moving between 1 and any other speed fades the
 * old path out and the new one in over 128 frames (3 ms); moving between two speeds other than 1 just changes the ratio.
 * The clock stays in source frames: frames_played counts stem frames taken from the ring, as at speed 1, and the clock
 * also reports how many of those the stretcher holds and has not played yet (held) and the speed, so the managed side
 * computes the frame being heard as frames_played - held - output latency * speed. Leaving the stretcher rewinds the
 * ring by what it held, so nothing is skipped; the ring keeps SA_HISTORY frames behind its read index for that.
 *
 * One stem may be left out of the stretch (sa_set_unstretched_stem; the count-in's clicks). While stretching it is not
 * summed into the stretcher's input; instead it is read from the ring at the frame being heard (taken - held, so it stays
 * in step with the stretched music) and interpolated, and added after the stretcher. So it is neither smeared nor
 * delayed by the stretcher, but its frames pass at the speed: the producer writes it time-compressed by the speed (a
 * click that should last 40 ms of output spans 40 ms * speed of frames) when it wants it heard in output time.
 *
 * Transpose
 * ---------
 * sa_set_transpose shifts the pitch of the stem mix by semitones without changing its speed, on the same stretcher. The
 * stretcher runs whenever the speed is not 1 or the transpose is not 0, and is bypassed only when both are at rest, so
 * at speed 1 with a transpose it is entered and left exactly as for a change of speed (the same fades, priming and
 * rewind), and the clock reports what it holds at speed 1. A change between two transposes while stretching takes
 * effect on the stretcher's next block, with no fade. The unstretched stem is never transposed.
 *
 * Input
 * -----
 * Input and output on the same device: one duplex miniaudio device, the input frames arrive in the same callback and
 * feed the monitor directly. Different devices: a second capture device writes a monitor ring; the output callback
 * reads it through a fractional reader whose rate follows a slow PI controller on the ring's fill level, so the two
 * clocks may drift without the ring ever running dry or overflowing. The controller's integral is the measured drift
 * (sa_stats.drift_ppm). The raw input tap and the post-master record tap are separate rings read by managed threads.
 *
 * File decoding
 * -------------
 * sa_decode_* turns an audio file into float32 PCM at the file's own rate: AudioToolbox's ExtAudioFile on macOS, Media
 * Foundation's source reader on Windows, miniaudio's WAV, FLAC and MP3 decoders on Linux. It is independent of the
 * playback engine above (no engine handle) and is the built-in decoder behind the "Decoder" setting; the sections at
 * the end of this file describe what each OS handles and how it treats encoder delay.
 *
 * File encoding
 * -------------
 * sa_encode_* writes interleaved float32 PCM to an AAC file in an MPEG-4 container (.m4a) with the operating system's own
 * encoder: AudioToolbox's ExtAudioFile on macOS, Media Foundation's sink writer on Windows. Linux has no OS encoder and
 * reports sa_encode_available() == 0. Like decoding it shares nothing with the playback engine; it is how the app exports
 * stems as M4A.
 *
 * Conventions: functions return 0 (SA_OK) or a negative SA_E_*; counts are returned as non-negative ints. Bump
 * SA_ABI_VERSION together with StemAudioNative.AbiVersion whenever a signature, a constant or sa_stats changes.
 */

#define MINIAUDIO_IMPLEMENTATION
#if !defined(__linux__)
/* Only Linux decodes with miniaudio (WAV, FLAC and MP3; see "File decoding" at the end of this file). macOS and Windows
 * decode with the operating system, so they carry no decoder code. */
#define MA_NO_DECODING
#endif
#define MA_NO_ENCODING
#define MA_NO_GENERATION
#define MA_NO_RESOURCE_MANAGER
#define MA_NO_NODE_GRAPH
#define MA_NO_ENGINE
#include "miniaudio.h"

#include <stdatomic.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <math.h>

#if defined(__APPLE__)
#include <TargetConditionals.h>
#if TARGET_OS_OSX
#define SA_COREAUDIO 1
#include <CoreAudio/CoreAudio.h>
#endif
#endif

#if defined(_WIN32)
#define SA_API __declspec(dllexport)
#else
#define SA_API __attribute__((visibility("default")))
#endif

/* MSVC's <math.h> has no M_PI unless _USE_MATH_DEFINES came first, and glibc's has none under strict -std=c11;
 * miniaudio.h has already included it. */
#ifndef M_PI
#define M_PI 3.14159265358979323846
#endif

#define SA_ABI_VERSION 5

#define SA_OK            0
#define SA_E_FAIL       -1
#define SA_E_NO_CONTEXT -2
#define SA_E_BAD_ARG    -3
#define SA_E_NO_DEVICE  -4
#define SA_E_OPEN       -5
#define SA_E_OOM        -6
#define SA_E_STATE      -7
#define SA_E_LOST       -8

#define SA_STATE_CLOSED  0
#define SA_STATE_STOPPED 1
#define SA_STATE_RUNNING 2
#define SA_STATE_LOST    3

#define SA_KIND_OUTPUT 0
#define SA_KIND_INPUT  1

#define SA_TAP_RECORD 0
#define SA_TAP_INPUT  1

#define SA_NOTIFY_STOPPED  1
#define SA_NOTIFY_REROUTED 2
#define SA_NOTIFY_DEVICE_DIED 3

#define SA_RATE        44100
#define SA_MAX_STEMS   16
#define SA_BLOCK       2048          /* process() works in blocks of at most this many frames */
#define SA_RAMP_FRAMES ((SA_RATE * 15 + 500) / 1000)   /* 15 ms = 662 frames */
#define SA_ID_MAX      256
#define SA_NAME_MAX    256

#define SA_TAP_FRAMES      (SA_RATE * 4)   /* record and input taps: 4 s */

/* Speed (time stretch). */
#define SA_SPEED_MIN     0.25f
#define SA_SPEED_MAX     2.0f
#define SA_TRANSPOSE_MAX 24.0f           /* semitones either way (the player allows 6) */
#define SA_FADE_FRAMES   128             /* fade out and in when entering or leaving the stretcher */
#define SA_HISTORY       16384           /* played frames the stem ring keeps for a rewind; more than the stretcher holds at SA_SPEED_MAX */
#define SA_PRIME_WAIT    2048            /* output frames to wait for a full priming of the stretcher before priming with what there is */
#define SA_MODE_BYPASS   0
#define SA_MODE_STRETCH  1

/* stretch.cpp */
typedef struct sa_stretch sa_stretch;
sa_stretch* sas_create(int channels, int rate);
void sas_destroy(sa_stretch* st);
int sas_input_latency(const sa_stretch* st);
int sas_output_latency(const sa_stretch* st);
int sas_seek_length(const sa_stretch* st, float speed);
void sas_set_transpose(sa_stretch* st, float semitones);
void sas_output_seek(sa_stretch* st, const float* in, int frames);
void sas_process(sa_stretch* st, const float* in, int in_frames, float* out, int out_frames);
#define SA_MONITOR_FRAMES  (SA_RATE / 2)   /* monitor ring between two devices: 0.5 s */

/* Drift controller (separate input device). Units are seconds of fill and a dimensionless rate ratio.
 * Loop: d(fill)/dt = drift - (ratio - 1), ratio - 1 = KP * err + I, dI/dt = KI * err. Natural frequency
 * sqrt(KI) = 0.1 rad/s, damping KP / (2 sqrt(KI)) = 1: it settles in about 40 s and never rings. The fill is smoothed
 * over 1 s first, so the sawtooth from the two devices' callback sizes moves the ratio by a few ppm, not by percent. */
#define SA_DRIFT_KP        0.2
#define SA_DRIFT_KI        0.01
#define SA_DRIFT_EMA_S     1.0
#define SA_DRIFT_MAX       0.01      /* ratio clamp: +-1 % */
#define SA_DRIFT_RESYNC_S  0.25      /* fill this far above target: skip ahead instead of speeding up */

/* ---------------------------------------------------------------- rings */

typedef struct {
    float* buf;
    uint32_t channels;
    uint64_t cap;                    /* frames */
    uint64_t guard;                  /* frames behind the read index the producer leaves alone (the stem ring's history) */
    _Atomic uint64_t w;              /* frames ever written; owned by the producer */
    _Atomic uint64_t r;              /* frames ever read; owned by the consumer */
} sa_ring;

static int ring_alloc(sa_ring* rb, uint32_t channels, uint64_t frames)
{
    free(rb->buf);
    rb->buf = (float*)calloc((size_t)(frames * channels), sizeof(float));
    if (rb->buf == NULL) { rb->cap = 0; return SA_E_OOM; }
    rb->channels = channels;
    rb->cap = frames;
    atomic_store(&rb->w, 0);
    atomic_store(&rb->r, 0);
    return SA_OK;
}

static void ring_free(sa_ring* rb) { free(rb->buf); rb->buf = NULL; rb->cap = 0; }

/* Producer side. Writes up to n frames, returns how many fit. */
static uint32_t ring_write(sa_ring* rb, const float* src, uint32_t n)
{
    if (rb->cap == 0) return 0;
    uint64_t w = atomic_load_explicit(&rb->w, memory_order_relaxed);
    uint64_t r = atomic_load_explicit(&rb->r, memory_order_acquire);
    uint64_t used = w - r + rb->guard;
    uint64_t space = used < rb->cap ? rb->cap - used : 0;
    uint32_t todo = (uint32_t)(n < space ? n : space);
    uint64_t at = w % rb->cap;
    uint64_t first = rb->cap - at;
    if (first > todo) first = todo;
    size_t ch = rb->channels;
    memcpy(rb->buf + at * ch, src, (size_t)first * ch * sizeof(float));
    if (todo > first) memcpy(rb->buf, src + first * ch, (size_t)(todo - first) * ch * sizeof(float));
    atomic_store_explicit(&rb->w, w + todo, memory_order_release);
    return todo;
}

/* Consumer side. Reads up to n frames, returns how many were read. */
static uint32_t ring_read(sa_ring* rb, float* dst, uint32_t n)
{
    if (rb->cap == 0) return 0;
    uint64_t r = atomic_load_explicit(&rb->r, memory_order_relaxed);
    uint64_t w = atomic_load_explicit(&rb->w, memory_order_acquire);
    uint64_t avail = w - r;
    uint32_t todo = (uint32_t)(n < avail ? n : avail);
    uint64_t at = r % rb->cap;
    uint64_t first = rb->cap - at;
    if (first > todo) first = todo;
    size_t ch = rb->channels;
    memcpy(dst, rb->buf + at * ch, (size_t)first * ch * sizeof(float));
    if (todo > first) memcpy(dst + first * ch, rb->buf, (size_t)(todo - first) * ch * sizeof(float));
    atomic_store_explicit(&rb->r, r + todo, memory_order_release);
    return todo;
}

static inline const float* ring_frame(const sa_ring* rb, uint64_t index)
{
    return rb->buf + (index % rb->cap) * rb->channels;
}

/* ---------------------------------------------------------------- small atomics helpers */

static inline uint32_t f2u(float f) { uint32_t u; memcpy(&u, &f, 4); return u; }
static inline float u2f(uint32_t u) { float f; memcpy(&f, &u, 4); return f; }
static inline uint64_t d2u(double d) { uint64_t u; memcpy(&u, &d, 8); return u; }
static inline double u2d(uint64_t u) { double d; memcpy(&d, &u, 8); return d; }

/* Raise a peak meter (non-negative float stored as bits; the bit order of non-negative floats is their numeric order). */
static inline void peak_raise(_Atomic uint32_t* slot, float v)
{
    uint32_t nv = f2u(v);
    uint32_t cur = atomic_load_explicit(slot, memory_order_relaxed);
    while (nv > cur && !atomic_compare_exchange_weak_explicit(slot, &cur, nv, memory_order_relaxed, memory_order_relaxed)) { }
}

/* ---------------------------------------------------------------- gain ramp */

typedef struct {
    _Atomic uint32_t target_bits;    /* written by any thread */
    float target;                    /* audio thread only from here down */
    float current;
    float step;
    int remaining;
} sa_ramp;

static void ramp_reset(sa_ramp* g, float v)
{
    atomic_store(&g->target_bits, f2u(v));
    g->target = v; g->current = v; g->step = 0; g->remaining = 0;
}

/* Jumps to the target at once. Only for a ramp no callback can be using (the device is not running). */
static void ramp_snap(sa_ramp* g)
{
    g->target = g->current = u2f(atomic_load_explicit(&g->target_bits, memory_order_relaxed));
    g->step = 0; g->remaining = 0;
}

/* Once per block: pick up a new target and start a 15 ms linear ramp from wherever the gain is now. */
static inline void ramp_begin_block(sa_ramp* g)
{
    float t = u2f(atomic_load_explicit(&g->target_bits, memory_order_relaxed));
    if (t != g->target) {
        g->target = t;
        g->remaining = SA_RAMP_FRAMES;
        g->step = (t - g->current) / (float)SA_RAMP_FRAMES;
    }
}

static inline float ramp_next(sa_ramp* g)
{
    if (g->remaining > 0) {
        g->remaining--;
        g->current = g->remaining == 0 ? g->target : g->current + g->step;
    }
    return g->current;
}

/* ---------------------------------------------------------------- the engine */

typedef struct {
    char id[SA_ID_MAX];
    char name[SA_NAME_MAX];
    int32_t is_default;
    int32_t reserved;
} sa_device_rec;   /* 520 bytes, alignment 4, no padding; MiniAudioDevices reads it as bytes */

/* Every field is 8 bytes so the layout is the same on every target; StemAudioStats mirrors it. */
typedef struct {
    double device_rate_out;          /* the output device's own rate, Hz */
    double device_rate_in;           /* the input device's own rate (0 with no input) */
    double period_frames_out;        /* device callback period, in device frames */
    double period_frames_in;
    double output_latency_s;         /* reported by the device (Core Audio) or derived from the buffer */
    double drift_ppm;                /* input clock relative to output clock, separate devices only */
    double monitor_fill_s;           /* smoothed monitor ring fill */
    double monitor_target_s;
    int64_t callbacks;               /* output callbacks since open */
    int64_t cb_frames_min;           /* frames per output callback at 44.1 kHz */
    int64_t cb_frames_max;
    int64_t underruns;               /* episodes: the stem ring ran dry while playing */
    int64_t underrun_frames;         /* silent frames inserted during those episodes */
    int64_t monitor_underruns;
    int64_t monitor_overruns;
    int64_t monitor_resyncs;
    int64_t record_overruns;         /* frames the record tap had no room for */
    int64_t input_overruns;          /* frames the input tap had no room for */
    int64_t reroutes;                /* the OS moved us to a new default device */
    int64_t state;                   /* SA_STATE_* */
    int64_t duplex;                  /* 1 when input and output are one duplex device */
    int64_t stems;
    int64_t input_lost;              /* 1 when a separate input device went away (output keeps playing) */
} sa_stats;

typedef struct sa_engine {
    /* configuration (control thread, set while closed) */
    int stems;
    sa_ring main;                    /* stems * 2 channels */
    sa_ring record;                  /* stereo, post-master */
    sa_ring input;                   /* stereo, raw input */
    sa_ring monitor;                 /* stereo, input device -> output callback (separate devices) */
    float scratch_monitor[SA_BLOCK * 2];

    /* gains */
    sa_ramp stem_gain[SA_MAX_STEMS];
    sa_ramp master_gain;
    sa_ramp monitor_gain;

    /* meters */
    _Atomic uint32_t stem_peak[SA_MAX_STEMS];
    _Atomic uint32_t monitor_peak;
    _Atomic uint32_t master_peak;

    /* generations: producer side */
    _Atomic uint32_t write_gen;
    _Atomic uint64_t discard_until;
    _Atomic uint32_t pending_gen;
    /* consumer side */
    uint32_t play_gen;
    int64_t frames_played;
    int armed;                       /* a frame of this generation has played */
    int starved;                     /* inside an underrun episode */

    /* clock, published with a seqlock by whichever side owns the consumer */
    _Atomic uint32_t clock_seq;
    _Atomic int64_t clock_frames;
    _Atomic uint32_t clock_gen;
    _Atomic uint64_t clock_held_bits;   /* double: source frames the stretcher holds and has not played */
    _Atomic uint32_t clock_speed_bits;  /* float: the speed being played */

    /* speed: the target from any thread, the rest on the audio thread (or the control thread while none runs) */
    sa_stretch* st;                  /* NULL when it could not be made: speed stays 1 */
    _Atomic uint32_t speed_bits;     /* float */
    _Atomic uint32_t transpose_bits; /* float: semitones */
    float st_transpose;              /* semitones the stretcher was last set to */
    int st_mode;                     /* SA_MODE_* */
    int st_primed;                   /* stretching, and the stretcher was started on audio of this generation */
    int st_wait;                     /* output frames spent waiting for enough audio to prime */
    int st_fade_out;                 /* frames left of the fade before switching mode */
    int st_fade_in;                  /* frames left of the fade after it */
    int st_in_lat, st_out_lat;
    float st_speed;                  /* speed of the running stretch */
    double st_acc;                   /* fractional input frames carried to the next block */
    double st_dry;                   /* source frames of silence fed since the ring ran dry */
    double st_out_held;              /* source frames in the stretcher's output side (its output latency, at the speeds it was made) */
    int unstretched;                 /* the stem left out of the stretch, or -1 (set while closed) */
    double st_lane_pos;              /* ring index being heard at the start of the next stretched block (the unstretched stem's reader) */
    uint64_t st_lane_floor;          /* first ring index of this stretch: the reader never goes before it */
    float* st_in;                    /* mixed stereo input for the stretcher */
    uint32_t st_in_cap;              /* frames */

    /* counters */
    _Atomic int64_t underruns, underrun_frames;
    _Atomic int64_t callbacks, cb_min, cb_max;
    _Atomic int64_t mon_underruns, mon_overruns, mon_resyncs;
    _Atomic int64_t record_overruns, input_overruns;
    _Atomic int64_t reroutes;

    /* taps */
    _Atomic int record_on, input_on;

    /* drift reader (audio thread) */
    int mon_primed;
    double mon_frac, mon_ema, mon_integ, mon_target_s;   /* mon_target_s is the floor; the target grows with block sizes */
    uint32_t mon_out_max;                                 /* largest output block seen (audio thread) */
    _Atomic uint32_t mon_in_max;                          /* largest input block seen (input thread) */
    _Atomic uint64_t drift_ppm_bits, mon_fill_bits, mon_target_bits;

    /* devices */
    ma_context ctx;
    int ctx_ok;
    ma_device out_dev, in_dev;
    int out_ok, in_ok, duplex;
    _Atomic int device_running;      /* a device callback may be running */
    _Atomic int want_running;
    _Atomic int lost;
    _Atomic int input_lost;
    int test_running;
    _Atomic uint64_t latency_bits;
    _Atomic int latency_dirty;
#if SA_COREAUDIO
    AudioObjectID ca_out, ca_in;
#endif
    char last_error[256];
} sa_engine;

static void set_error(sa_engine* e, const char* msg)
{
    strncpy(e->last_error, msg, sizeof(e->last_error) - 1);
    e->last_error[sizeof(e->last_error) - 1] = 0;
}

static float speed_target(sa_engine* e)
{
    if (e->st == NULL) return 1.0f;
    return u2f(atomic_load_explicit(&e->speed_bits, memory_order_relaxed));
}

static float transpose_target(sa_engine* e)
{
    if (e->st == NULL) return 0.0f;
    return u2f(atomic_load_explicit(&e->transpose_bits, memory_order_relaxed));
}

/* The stretcher is needed for a speed other than 1 or any transpose; both at rest bypass it. */
static int stretch_wanted(sa_engine* e) { return speed_target(e) != 1.0f || transpose_target(e) != 0.0f; }

/* Hands the target transpose to the stretcher when it changed. Only the consumer's owner calls this. */
static void stretch_follow_transpose(sa_engine* e)
{
    if (e->st == NULL) return;
    float t = transpose_target(e);
    if (t != e->st_transpose) { sas_set_transpose(e->st, t); e->st_transpose = t; }
}

/* Source frames taken from the ring that the stretcher has not played yet: its input latency plus what its output side
 * holds, less the silence fed in since the ring ran dry (that pushes the held audio out). The output side holds
 * st_out_lat output frames; after a change of speed the frames made at the old speed leave it over that many frames, so
 * st_out_held follows the new speed gradually rather than jumping (a jump would move the playhead). */
static double stretch_held(const sa_engine* e)
{
    if (e->st_mode != SA_MODE_STRETCH || !e->st_primed) return 0;
    double held = e->st_in_lat + e->st_out_held - e->st_dry;
    return held > 0 ? held : 0;
}

/* Picks the mode for the target speed at once, with no fade and nothing held: after a flush, or before a start. */
static void stretch_snap(sa_engine* e)
{
    e->st_mode = stretch_wanted(e) ? SA_MODE_STRETCH : SA_MODE_BYPASS;
    e->st_speed = speed_target(e);
    stretch_follow_transpose(e);
    e->st_primed = 0; e->st_wait = 0;
    e->st_fade_out = 0; e->st_fade_in = 0;
    e->st_acc = 0; e->st_dry = 0;
}

/* Seqlock writer: only the side that currently owns the consumer calls this (the audio thread while a callback can
 * run, the control thread otherwise). */
static void publish_clock(sa_engine* e)
{
    uint32_t s = atomic_load_explicit(&e->clock_seq, memory_order_relaxed);
    atomic_store_explicit(&e->clock_seq, s + 1, memory_order_relaxed);
    atomic_thread_fence(memory_order_release);
    atomic_store_explicit(&e->clock_frames, e->frames_played, memory_order_relaxed);
    atomic_store_explicit(&e->clock_gen, e->play_gen, memory_order_relaxed);
    atomic_store_explicit(&e->clock_held_bits, d2u(stretch_held(e)), memory_order_relaxed);
    atomic_store_explicit(&e->clock_speed_bits, f2u(e->st_mode == SA_MODE_STRETCH ? e->st_speed : 1.0f), memory_order_relaxed);
    atomic_store_explicit(&e->clock_seq, s + 2, memory_order_release);
}

/* Consumer side: honour a pending flush. */
static void apply_flush(sa_engine* e)
{
    uint32_t pg = atomic_load_explicit(&e->pending_gen, memory_order_acquire);
    if (pg == e->play_gen) return;
    uint64_t du = atomic_load_explicit(&e->discard_until, memory_order_relaxed);
    uint64_t r = atomic_load_explicit(&e->main.r, memory_order_relaxed);
    if (du > r) atomic_store_explicit(&e->main.r, du, memory_order_release);
    e->play_gen = pg;
    e->frames_played = 0;
    e->armed = 0;
    e->starved = 0;
    stretch_snap(e);
    publish_clock(e);
}

/* ---------------------------------------------------------------- monitor reader with drift control */

static void monitor_pull(sa_engine* e, float* dst, uint32_t n)
{
    sa_ring* rb = &e->monitor;
    memset(dst, 0, (size_t)n * 2 * sizeof(float));
    if (rb->cap == 0) return;
    uint64_t r = atomic_load_explicit(&rb->r, memory_order_relaxed);
    uint64_t w = atomic_load_explicit(&rb->w, memory_order_acquire);
    uint64_t avail = w - r;

    /* Keep enough queued to absorb one block from each side with room to spare. */
    if (n > e->mon_out_max) e->mon_out_max = n;
    double target = 1.5 * ((double)atomic_load_explicit(&e->mon_in_max, memory_order_relaxed) + e->mon_out_max);
    if (target < e->mon_target_s * SA_RATE) target = e->mon_target_s * SA_RATE;
    atomic_store_explicit(&e->mon_target_bits, d2u(target / SA_RATE), memory_order_relaxed);

    if (!e->mon_primed) {
        if ((double)avail < target) return;
        e->mon_primed = 1;
        e->mon_ema = (double)avail;
        e->mon_frac = 0;
    }

    double dt = (double)n / SA_RATE;
    double alpha = dt / SA_DRIFT_EMA_S;
    if (alpha > 1) alpha = 1;
    e->mon_ema += ((double)avail - e->mon_ema) * alpha;

    if ((double)avail > target + SA_DRIFT_RESYNC_S * SA_RATE) {
        uint64_t skip = avail - (uint64_t)target;
        r += skip; avail -= skip;
        e->mon_ema = (double)avail;
        e->mon_frac = 0;
        atomic_fetch_add_explicit(&e->mon_resyncs, 1, memory_order_relaxed);
    }

    double err = (e->mon_ema - target) / SA_RATE;
    e->mon_integ += SA_DRIFT_KI * err * dt;
    if (e->mon_integ > SA_DRIFT_MAX) e->mon_integ = SA_DRIFT_MAX;
    if (e->mon_integ < -SA_DRIFT_MAX) e->mon_integ = -SA_DRIFT_MAX;
    double ratio = 1.0 + SA_DRIFT_KP * err + e->mon_integ;
    if (ratio > 1 + SA_DRIFT_MAX) ratio = 1 + SA_DRIFT_MAX;
    if (ratio < 1 - SA_DRIFT_MAX) ratio = 1 - SA_DRIFT_MAX;

    double pos = e->mon_frac;
    for (uint32_t i = 0; i < n; i++) {
        uint64_t ip = (uint64_t)pos;
        if (ip + 1 >= avail) {
            /* Ran dry: the rest stays silent and the reader primes again. */
            e->mon_primed = 0;
            atomic_fetch_add_explicit(&e->mon_underruns, 1, memory_order_relaxed);
            break;
        }
        const float* a = ring_frame(rb, r + ip);
        const float* b = ring_frame(rb, r + ip + 1);
        float t = (float)(pos - (double)ip);
        dst[2 * i]     = a[0] + t * (b[0] - a[0]);
        dst[2 * i + 1] = a[1] + t * (b[1] - a[1]);
        pos += ratio;
    }
    uint64_t used = (uint64_t)pos;
    if (used > avail) used = avail;
    e->mon_frac = e->mon_primed ? pos - (double)used : 0;
    atomic_store_explicit(&rb->r, r + used, memory_order_release);
    atomic_store_explicit(&e->drift_ppm_bits, d2u(e->mon_integ * 1e6), memory_order_relaxed);
    atomic_store_explicit(&e->mon_fill_bits, d2u(e->mon_ema / SA_RATE), memory_order_relaxed);
}

/* ---------------------------------------------------------------- the mix */

/* Takes up to count stem frames from the ring, applies the ramped stem gains and sums them to stereo in dst (count
 * frames; what the ring did not have is silence), leaving out stem `skip` (-1 for none). Updates the stem peaks, the
 * played-frame clock and the underrun counters (unless count_underrun is 0). Returns the frames taken. */
static uint32_t mix_from_ring(sa_engine* e, float* dst, uint32_t count, float* speak, int count_underrun, int skip)
{
    int stems = e->stems;
    sa_ring* rb = &e->main;
    uint64_t r = atomic_load_explicit(&rb->r, memory_order_relaxed);
    uint64_t w = atomic_load_explicit(&rb->w, memory_order_acquire);
    uint64_t avail = w - r;
    uint32_t take = (uint32_t)(count < avail ? count : avail);
    uint64_t at = rb->cap ? r % rb->cap : 0;
    uint32_t width = (uint32_t)stems * 2;

    for (uint32_t i = 0; i < count; i++) {
        float L = 0, R = 0;
        if (i < take) {
            const float* f = rb->buf + at * width;
            if (++at == rb->cap) at = 0;
            for (int s = 0; s < stems; s++) {
                float g = ramp_next(&e->stem_gain[s]);
                if (s == skip) continue;
                float l = f[2 * s] * g, rr = f[2 * s + 1] * g;
                float p = fabsf(l) > fabsf(rr) ? fabsf(l) : fabsf(rr);
                if (p > speak[s]) speak[s] = p;
                L += l; R += rr;
            }
        } else {
            for (int s = 0; s < stems; s++) (void)ramp_next(&e->stem_gain[s]);
        }
        dst[2 * i] = L;
        dst[2 * i + 1] = R;
    }

    if (take > 0) {
        atomic_store_explicit(&rb->r, r + take, memory_order_release);
        e->armed = 1;
    }
    if (take < count) {
        if (e->armed && count_underrun) {
            atomic_fetch_add_explicit(&e->underrun_frames, count - take, memory_order_relaxed);
            if (!e->starved) {
                e->starved = 1;
                atomic_fetch_add_explicit(&e->underruns, 1, memory_order_relaxed);
            }
        }
    } else {
        e->starved = 0;
    }
    e->frames_played += take;
    return take;
}

/* Adds the unstretched stem to n frames the stretcher just made: read from the ring at the frame being heard, which
 * moves from where the last block left it to taken - held now, linearly interpolated between frames. Frames before this
 * stretch began (another generation, or what bypass already played) and frames not yet written read as silence. */
static void add_unstretched(sa_engine* e, float* out, uint32_t n, float* speak)
{
    int s = e->unstretched;
    sa_ring* rb = &e->main;
    uint64_t r = atomic_load_explicit(&rb->r, memory_order_relaxed);
    uint64_t w = atomic_load_explicit(&rb->w, memory_order_acquire);
    double p0 = e->st_lane_pos;
    double p1 = (double)r - stretch_held(e);
    if (p1 < p0) p1 = p0; /* the heard frame never moves back within a stretch */
    uint64_t lo = r > rb->guard ? r - rb->guard : 0;
    if (lo < e->st_lane_floor) lo = e->st_lane_floor;
    float g = e->stem_gain[s].current;
    float peak = 0;
    for (uint32_t i = 0; i < n; i++) {
        double p = p0 + (p1 - p0) * (double)i / (double)n;
        if (p < (double)lo) continue;
        uint64_t ia = (uint64_t)p;
        float t = (float)(p - (double)ia);
        if (ia >= w) continue;
        const float* fa = ring_frame(rb, ia);
        float l = fa[2 * s], rr = fa[2 * s + 1];
        if (ia + 1 < w) {
            const float* fb = ring_frame(rb, ia + 1);
            l += t * (fb[2 * s] - l);
            rr += t * (fb[2 * s + 1] - rr);
        }
        l *= g; rr *= g;
        float pk = fabsf(l) > fabsf(rr) ? fabsf(l) : fabsf(rr);
        if (pk > peak) peak = pk;
        out[2 * i] += l;
        out[2 * i + 1] += rr;
    }
    if (peak > speak[s]) speak[s] = peak;
    e->st_lane_pos = p1;
}

/* n output frames of the stretched mix. Until the stretcher is primed on this generation's audio it plays silence and
 * takes nothing (nothing is heard yet, so the clock reports nothing held). */
static void render_stretch(sa_engine* e, float* out, uint32_t n, float speed, float* speak)
{
    stretch_follow_transpose(e); /* before priming too: the pre-roll is made at the transpose that follows */
    if (!e->st_primed) {
        uint64_t avail = atomic_load_explicit(&e->main.w, memory_order_acquire) - atomic_load_explicit(&e->main.r, memory_order_relaxed);
        uint32_t need = (uint32_t)sas_seek_length(e->st, speed);
        if (need > e->st_in_cap) need = e->st_in_cap;
        if (avail < need && (avail == 0 || e->st_wait < SA_PRIME_WAIT)) {
            /* Wait for the feeder to queue enough (right after a flush that is the next callback); near the end of a
             * track there may never be enough, so after a short wait it starts with what there is. */
            memset(out, 0, (size_t)n * 2 * sizeof(float));
            e->st_wait += (int)n;
            return;
        }
        uint64_t first = atomic_load_explicit(&e->main.r, memory_order_relaxed);
        uint32_t took = mix_from_ring(e, e->st_in, need, speak, 0, e->unstretched);
        sas_output_seek(e->st, e->st_in, (int)need);
        e->st_primed = 1;
        e->st_wait = 0;
        e->st_speed = speed;
        e->st_acc = 0;
        e->st_dry = (double)(need - took);
        e->st_out_held = (double)e->st_out_lat * speed;
        e->st_fade_in = SA_FADE_FRAMES;
        e->st_lane_floor = first;
        e->st_lane_pos = (double)first; /* the stretcher's output starts at the first frame it was primed with */
    }
    e->st_speed = speed;
    double want = e->st_acc + (double)n * speed;
    uint32_t in_n = (uint32_t)want;
    if (in_n > e->st_in_cap) in_n = e->st_in_cap;
    e->st_acc = want - (double)in_n;
    uint32_t took = mix_from_ring(e, e->st_in, in_n, speak, 1, e->unstretched);
    if (took < in_n) e->st_dry += (double)(in_n - took);
    else if (in_n > 0) e->st_dry = 0;
    sas_process(e->st, e->st_in, (int)in_n, out, (int)n);
    double a = e->st_out_lat > 0 ? (double)n / e->st_out_lat : 1;
    if (a > 1) a = 1;
    e->st_out_held += ((double)e->st_out_lat * speed - e->st_out_held) * a;
    if (e->unstretched >= 0) add_unstretched(e, out, n, speak);
}

/* Changes mode once the old one has faded out. Leaving the stretcher rewinds the ring by what it held, so playback at
 * speed 1 picks up at the frame that was being heard. */
static void switch_mode(sa_engine* e, int mode)
{
    if (mode == e->st_mode) return;
    if (e->st_mode == SA_MODE_STRETCH && e->st_primed) {
        double held = stretch_held(e);
        uint64_t back = (uint64_t)(held + 0.5);
        if (back > e->main.guard) back = e->main.guard;
        if ((int64_t)back > e->frames_played) back = (uint64_t)e->frames_played;
        if (back > 0) {
            uint64_t r = atomic_load_explicit(&e->main.r, memory_order_relaxed);
            atomic_store_explicit(&e->main.r, r - back, memory_order_release);
            e->frames_played -= (int64_t)back;
        }
    }
    e->st_mode = mode;
    e->st_primed = 0; e->st_wait = 0; e->st_acc = 0; e->st_dry = 0;
    e->st_speed = speed_target(e);
}

/* n frames of the stem mix (stereo, before the monitor and the master) into out: straight from the ring at speed 1 with
 * no transpose, through the stretcher otherwise, with a short fade wherever it moves between the two. */
static void render_music(sa_engine* e, float* out, uint32_t n, float* speak)
{
    uint32_t done = 0;
    while (done < n) {
        float speed = speed_target(e);
        int want = stretch_wanted(e) ? SA_MODE_STRETCH : SA_MODE_BYPASS;
        if (want != e->st_mode && e->st_fade_out == 0) e->st_fade_out = SA_FADE_FRAMES;

        uint32_t k = n - done;
        if (e->st_fade_out > 0 && k > (uint32_t)e->st_fade_out) k = (uint32_t)e->st_fade_out;
        float* o = out + 2 * done;
        if (e->st_mode == SA_MODE_STRETCH) render_stretch(e, o, k, speed, speak);
        else (void)mix_from_ring(e, o, k, speak, 1, -1);

        int fading_out = e->st_fade_out > 0;
        if (fading_out || e->st_fade_in > 0) {
            for (uint32_t i = 0; i < k; i++) {
                float g = 1.0f;
                if (e->st_fade_out > 0) g = (float)(e->st_fade_out--) / SA_FADE_FRAMES;
                else if (e->st_fade_in > 0) g = (float)(SA_FADE_FRAMES - --e->st_fade_in) / SA_FADE_FRAMES;
                o[2 * i] *= g;
                o[2 * i + 1] *= g;
            }
            if (fading_out && e->st_fade_out == 0) {
                /* Faded out: switch (unless the speed or transpose went back meanwhile) and fade the new path in. */
                switch_mode(e, want);
                e->st_fade_in = SA_FADE_FRAMES;
            }
        }
        done += k;
    }
}

static void process_block(sa_engine* e, float* out, uint32_t n, const float* duplex_in)
{
    int stems = e->stems;
    float speak[SA_MAX_STEMS];
    float mpeak = 0, opeak = 0;

    for (int s = 0; s < stems; s++) { ramp_begin_block(&e->stem_gain[s]); speak[s] = 0; }
    ramp_begin_block(&e->master_gain);
    ramp_begin_block(&e->monitor_gain);

    /* Monitor source: the duplex input, or the drift-controlled ring from a second device. */
    const float* mon = duplex_in;
    if (mon == NULL && e->monitor.cap != 0) {
        monitor_pull(e, e->scratch_monitor, n);
        mon = e->scratch_monitor;
    }

    render_music(e, out, n, speak);

    for (uint32_t i = 0; i < n; i++) {
        float L = out[2 * i], R = out[2 * i + 1];

        float mg = ramp_next(&e->monitor_gain);
        if (mon != NULL) {
            float ml = mon[2 * i] * mg, mr = mon[2 * i + 1] * mg;
            float p = fabsf(ml) > fabsf(mr) ? fabsf(ml) : fabsf(mr);
            if (p > mpeak) mpeak = p;
            L += ml; R += mr;
        }

        float g = ramp_next(&e->master_gain);
        L *= g; R *= g;
        float p = fabsf(L) > fabsf(R) ? fabsf(L) : fabsf(R);
        if (p > opeak) opeak = p;
        out[2 * i] = L;
        out[2 * i + 1] = R;
    }

    for (int s = 0; s < stems; s++) peak_raise(&e->stem_peak[s], speak[s]);
    peak_raise(&e->monitor_peak, mpeak);
    peak_raise(&e->master_peak, opeak);

    if (atomic_load_explicit(&e->record_on, memory_order_relaxed)) {
        uint32_t wrote = ring_write(&e->record, out, n);
        if (wrote < n) atomic_fetch_add_explicit(&e->record_overruns, n - wrote, memory_order_relaxed);
    }
}

/* The whole output callback: n frames of interleaved stereo at 44.1 kHz. */
static void process(sa_engine* e, float* out, uint32_t n, const float* duplex_in)
{
    apply_flush(e);
    if (duplex_in != NULL && atomic_load_explicit(&e->input_on, memory_order_relaxed)) {
        uint32_t wrote = ring_write(&e->input, duplex_in, n);
        if (wrote < n) atomic_fetch_add_explicit(&e->input_overruns, n - wrote, memory_order_relaxed);
    }
    uint32_t done = 0;
    while (done < n) {
        uint32_t k = n - done;
        if (k > SA_BLOCK) k = SA_BLOCK;
        process_block(e, out + 2 * done, k, duplex_in ? duplex_in + 2 * done : NULL);
        done += k;
    }
    publish_clock(e);

    atomic_fetch_add_explicit(&e->callbacks, 1, memory_order_relaxed);
    int64_t mn = atomic_load_explicit(&e->cb_min, memory_order_relaxed);
    int64_t mx = atomic_load_explicit(&e->cb_max, memory_order_relaxed);
    if (mn == 0 || (int64_t)n < mn) atomic_store_explicit(&e->cb_min, n, memory_order_relaxed);
    if ((int64_t)n > mx) atomic_store_explicit(&e->cb_max, n, memory_order_relaxed);
}

/* Input from a second device (or a test): feeds the monitor ring and the raw input tap. */
static void on_input_frames(sa_engine* e, const float* in, uint32_t n)
{
    if (n > atomic_load_explicit(&e->mon_in_max, memory_order_relaxed)) atomic_store_explicit(&e->mon_in_max, n, memory_order_relaxed);
    uint32_t wrote = ring_write(&e->monitor, in, n);
    if (wrote < n) atomic_fetch_add_explicit(&e->mon_overruns, n - wrote, memory_order_relaxed);
    if (atomic_load_explicit(&e->input_on, memory_order_relaxed)) {
        wrote = ring_write(&e->input, in, n);
        if (wrote < n) atomic_fetch_add_explicit(&e->input_overruns, n - wrote, memory_order_relaxed);
    }
}

static void on_data(ma_device* dev, void* out, const void* in, ma_uint32 n)
{
    sa_engine* e = (sa_engine*)dev->pUserData;
    process(e, (float*)out, n, e->duplex ? (const float*)in : NULL);
}

static void on_input(ma_device* dev, void* out, const void* in, ma_uint32 n)
{
    (void)out;
    on_input_frames((sa_engine*)dev->pUserData, (const float*)in, n);
}

/* ---------------------------------------------------------------- device events */

/* is_input: the event is about a separate input device, whose loss silences the monitor but not the output. */
static void handle_notify(sa_engine* e, int type, int is_input)
{
    if (type == SA_NOTIFY_REROUTED) {
        if (!is_input) {
            atomic_fetch_add(&e->reroutes, 1);
            atomic_store(&e->latency_dirty, 1);
        }
    } else if (type == SA_NOTIFY_STOPPED || type == SA_NOTIFY_DEVICE_DIED) {
        /* A stop we did not ask for: the device went away (or the OS stopped it for good). */
        if (atomic_load(&e->want_running) || type == SA_NOTIFY_DEVICE_DIED) atomic_store(is_input ? &e->input_lost : &e->lost, 1);
    }
}

static void on_notify(const ma_device_notification* note)
{
    sa_engine* e = (sa_engine*)note->pDevice->pUserData;
    int is_input = note->pDevice == &e->in_dev;
    if (note->type == ma_device_notification_type_rerouted) handle_notify(e, SA_NOTIFY_REROUTED, is_input);
    else if (note->type == ma_device_notification_type_stopped) handle_notify(e, SA_NOTIFY_STOPPED, is_input);
}

#if SA_COREAUDIO
static const AudioObjectPropertyAddress k_alive = {
    kAudioDevicePropertyDeviceIsAlive, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };

static OSStatus on_alive(AudioObjectID obj, UInt32 count, const AudioObjectPropertyAddress* addrs, void* user)
{
    (void)count; (void)addrs;
    UInt32 alive = 1, size = sizeof(alive);
    sa_engine* e = (sa_engine*)user;
    if (AudioObjectGetPropertyData(obj, &k_alive, 0, NULL, &size, &alive) != noErr || !alive)
        handle_notify(e, SA_NOTIFY_DEVICE_DIED, obj != e->ca_out);
    return noErr;
}

static UInt32 ca_u32(AudioObjectID obj, AudioObjectPropertySelector sel, AudioObjectPropertyScope scope)
{
    AudioObjectPropertyAddress a = { sel, scope, kAudioObjectPropertyElementMain };
    UInt32 v = 0, size = sizeof(v);
    if (AudioObjectGetPropertyData(obj, &a, 0, NULL, &size, &v) != noErr) return 0;
    return v;
}

/* Output latency the way Core Audio reports it: device latency + safety offset + stream latency + buffer. */
static double ca_output_latency(AudioObjectID dev)
{
    AudioObjectPropertyAddress ar = { kAudioDevicePropertyNominalSampleRate, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };
    Float64 rate = 0; UInt32 size = sizeof(rate);
    if (AudioObjectGetPropertyData(dev, &ar, 0, NULL, &size, &rate) != noErr || rate <= 0) return 0;
    UInt32 frames = ca_u32(dev, kAudioDevicePropertyLatency, kAudioObjectPropertyScopeOutput)
                  + ca_u32(dev, kAudioDevicePropertySafetyOffset, kAudioObjectPropertyScopeOutput)
                  + ca_u32(dev, kAudioDevicePropertyBufferFrameSize, kAudioObjectPropertyScopeOutput);
    AudioObjectPropertyAddress as = { kAudioDevicePropertyStreams, kAudioObjectPropertyScopeOutput, kAudioObjectPropertyElementMain };
    AudioStreamID streams[8]; size = sizeof(streams);
    if (AudioObjectGetPropertyData(dev, &as, 0, NULL, &size, streams) == noErr && size >= sizeof(AudioStreamID))
        frames += ca_u32(streams[0], kAudioStreamPropertyLatency, kAudioObjectPropertyScopeGlobal);
    return (double)frames / rate;
}
#endif

static double compute_latency(sa_engine* e)
{
    if (!e->out_ok) return 0;
    ma_device* d = &e->out_dev;
    double conv = 0;
    if (d->playback.internalSampleRate != 0)
        conv = (double)ma_data_converter_get_output_latency(&d->playback.converter) / d->playback.internalSampleRate;
#if SA_COREAUDIO
    if (e->ca_out != 0) {
        double l = ca_output_latency(e->ca_out);
        if (l > 0) return l + conv;
    }
#endif
    if (d->playback.internalSampleRate == 0) return 0;
    return (double)d->playback.internalPeriodSizeInFrames * d->playback.internalPeriods / d->playback.internalSampleRate + conv;
}

/* ---------------------------------------------------------------- devices */

static void id_to_string(ma_backend backend, const ma_device_id* id, char* out, size_t cap)
{
    const char* s = NULL;
    switch (backend) {
        case ma_backend_coreaudio:  s = id->coreaudio; break;
        case ma_backend_pulseaudio: s = id->pulse; break;
        case ma_backend_alsa:       s = id->alsa; break;
#if defined(_WIN32)
        case ma_backend_wasapi: {
            /* The endpoint id ("{0.0.0.00000000}.{guid}") is a UTF-16 string; hand managed code UTF-8, the same text. */
            int n = WideCharToMultiByte(CP_UTF8, 0, (LPCWCH)id->wasapi, -1, out, (int)cap, NULL, NULL);
            if (n <= 0) out[0] = 0;
            return;
        }
#endif
        default: break;
    }
    if (s != NULL) {
        strncpy(out, s, cap - 1);
        out[cap - 1] = 0;
        return;
    }
    /* Other backends: the id's bytes in hex, which is as stable as the id itself. */
    static const char hex[] = "0123456789abcdef";
    const unsigned char* b = (const unsigned char*)id;
    size_t len = sizeof(*id), o = 0;
    while (len > 0 && b[len - 1] == 0) len--;
    for (size_t i = 0; i < len && o + 2 < cap; i++) { out[o++] = hex[b[i] >> 4]; out[o++] = hex[b[i] & 15]; }
    out[o] = 0;
}

static int ensure_context(sa_engine* e)
{
    if (e->ctx_ok) return SA_OK;
    ma_context_config cfg = ma_context_config_init();
#if defined(__linux__)
    /* The name PulseAudio and PipeWire show for this client. miniaudio tries PulseAudio first, then ALSA, then JACK. */
    cfg.pulse.pApplicationName = "Stem Splitter";
#endif
    if (ma_context_init(NULL, 0, &cfg, &e->ctx) != MA_SUCCESS) {
        set_error(e, "The audio system could not be started.");
        return SA_E_NO_CONTEXT;
    }
    e->ctx_ok = 1;
    return SA_OK;
}

/* Finds a device by its string id. Returns SA_OK and fills *out, or SA_E_NO_DEVICE. */
static int find_device(sa_engine* e, int kind, const char* want, ma_device_id* out, int* is_default)
{
    ma_device_info *play, *cap;
    ma_uint32 nplay, ncap;
    if (ma_context_get_devices(&e->ctx, &play, &nplay, &cap, &ncap) != MA_SUCCESS) return SA_E_NO_DEVICE;
    ma_device_info* list = kind == SA_KIND_OUTPUT ? play : cap;
    ma_uint32 n = kind == SA_KIND_OUTPUT ? nplay : ncap;
    char id[SA_ID_MAX];
    for (ma_uint32 i = 0; i < n; i++) {
        id_to_string(e->ctx.backend, &list[i].id, id, sizeof(id));
        if ((want != NULL && strcmp(id, want) == 0) || (want == NULL && list[i].isDefault)) {
            *out = list[i].id;
            if (is_default) *is_default = list[i].isDefault ? 1 : 0;
            return SA_OK;
        }
    }
    return SA_E_NO_DEVICE;
}

/* ---------------------------------------------------------------- public API */

SA_API int sa_abi_version(void) { return SA_ABI_VERSION; }
SA_API int sa_stats_size(void) { return (int)sizeof(sa_stats); }
SA_API int sa_device_rec_size(void) { return (int)sizeof(sa_device_rec); }
SA_API int sa_ramp_frames(void) { return SA_RAMP_FRAMES; }

static void reset_mixer(sa_engine* e)
{
    for (int s = 0; s < SA_MAX_STEMS; s++) { ramp_reset(&e->stem_gain[s], 1.0f); atomic_store(&e->stem_peak[s], 0); }
    ramp_reset(&e->master_gain, 1.0f);
    ramp_reset(&e->monitor_gain, 0.0f);
    atomic_store(&e->monitor_peak, 0);
    atomic_store(&e->master_peak, 0);
    atomic_store(&e->main.w, 0);   atomic_store(&e->main.r, 0);
    atomic_store(&e->record.w, 0); atomic_store(&e->record.r, 0);
    atomic_store(&e->input.w, 0);  atomic_store(&e->input.r, 0);
    atomic_store(&e->monitor.w, 0); atomic_store(&e->monitor.r, 0);
    atomic_store(&e->write_gen, 0);
    atomic_store(&e->discard_until, 0);
    atomic_store(&e->pending_gen, 0);
    e->play_gen = 0; e->frames_played = 0; e->armed = 0; e->starved = 0;
    publish_clock(e);
    atomic_store(&e->underruns, 0); atomic_store(&e->underrun_frames, 0);
    atomic_store(&e->callbacks, 0); atomic_store(&e->cb_min, 0); atomic_store(&e->cb_max, 0);
    atomic_store(&e->mon_underruns, 0); atomic_store(&e->mon_overruns, 0); atomic_store(&e->mon_resyncs, 0);
    atomic_store(&e->record_overruns, 0); atomic_store(&e->input_overruns, 0);
    atomic_store(&e->reroutes, 0);
    e->mon_primed = 0; e->mon_frac = 0; e->mon_ema = 0; e->mon_integ = 0;
    e->mon_target_s = 0.02;
    e->mon_out_max = 0;
    atomic_store(&e->mon_in_max, 0);
    atomic_store(&e->drift_ppm_bits, d2u(0)); atomic_store(&e->mon_fill_bits, d2u(0)); atomic_store(&e->mon_target_bits, d2u(0.02));
    e->test_running = 0;
    stretch_snap(e);
    publish_clock(e);
}

SA_API sa_engine* sa_create(void)
{
    sa_engine* e = (sa_engine*)calloc(1, sizeof(sa_engine));
    if (e == NULL) return NULL;
    atomic_store(&e->speed_bits, f2u(1.0f));
    e->unstretched = -1;
    /* The stretcher is optional: without it (out of memory) the speed stays 1 and sa_set_speed says so. */
    e->st = sas_create(2, SA_RATE);
    if (e->st != NULL) {
        e->st_in_lat = sas_input_latency(e->st);
        e->st_out_lat = sas_output_latency(e->st);
        uint32_t seek = (uint32_t)sas_seek_length(e->st, SA_SPEED_MAX);
        uint32_t block = (uint32_t)(SA_BLOCK * SA_SPEED_MAX) + 2;
        e->st_in_cap = seek > block ? seek : block;
        e->st_in = (float*)calloc((size_t)e->st_in_cap * 2, sizeof(float));
        if (e->st_in == NULL) { sas_destroy(e->st); e->st = NULL; e->st_in_cap = 0; }
    }
    reset_mixer(e);
    return e;
}

SA_API void sa_close(sa_engine* e);

SA_API void sa_destroy(sa_engine* e)
{
    if (e == NULL) return;
    sa_close(e);
    if (e->ctx_ok) ma_context_uninit(&e->ctx);
    ring_free(&e->main); ring_free(&e->record); ring_free(&e->input); ring_free(&e->monitor);
    if (e->st != NULL) sas_destroy(e->st);
    free(e->st_in);
    free(e);
}

SA_API const char* sa_last_error(sa_engine* e) { return e ? e->last_error : "no engine"; }

/* Sets the stem count and the stem ring size (frames), and resets the mixer. Only while closed. The monitor ring is
 * allocated here too so tests can drive the separate-device path through sa_test_push_input. */
SA_API int sa_configure(sa_engine* e, int stems, int ring_frames)
{
    if (e == NULL || stems <= 0 || stems > SA_MAX_STEMS || ring_frames <= 0) return SA_E_BAD_ARG;
    if (e->out_ok || e->in_ok) { set_error(e, "Close the audio device before reconfiguring it."); return SA_E_STATE; }
    e->stems = stems;
    /* The stem ring holds ring_frames queued plus SA_HISTORY already played, which leaving the stretcher may replay. */
    if (ring_alloc(&e->main, (uint32_t)stems * 2, (uint64_t)ring_frames + SA_HISTORY) != SA_OK
        || ring_alloc(&e->record, 2, SA_TAP_FRAMES) != SA_OK
        || ring_alloc(&e->input, 2, SA_TAP_FRAMES) != SA_OK
        || ring_alloc(&e->monitor, 2, SA_MONITOR_FRAMES) != SA_OK) {
        set_error(e, "Out of memory for the audio buffers.");
        return SA_E_OOM;
    }
    e->main.guard = SA_HISTORY;
    e->unstretched = -1;
    reset_mixer(e);
    return SA_OK;
}

/* Leaves one stem (0 based, or -1 for none) out of the time stretch; see "Speed" above. Only while closed; sa_configure
 * clears it. */
SA_API int sa_set_unstretched_stem(sa_engine* e, int stem)
{
    if (e == NULL || stem < -1 || stem >= e->stems) return SA_E_BAD_ARG;
    if (e->out_ok || e->in_ok) { set_error(e, "Close the audio device before reconfiguring it."); return SA_E_STATE; }
    e->unstretched = stem;
    return SA_OK;
}

SA_API const char* sa_backend_name(sa_engine* e)
{
    if (e == NULL || ensure_context(e) != SA_OK) return "none";
    return ma_get_backend_name(e->ctx.backend);
}

/* Lists devices of one kind into out (cap records). Returns the number written, or a negative SA_E_*. */
SA_API int sa_devices(sa_engine* e, int kind, sa_device_rec* out, int cap)
{
    if (e == NULL || (kind != SA_KIND_OUTPUT && kind != SA_KIND_INPUT) || cap < 0) return SA_E_BAD_ARG;
    int rc = ensure_context(e);
    if (rc != SA_OK) return rc;
    ma_device_info *play, *capd;
    ma_uint32 nplay, ncap;
    if (ma_context_get_devices(&e->ctx, &play, &nplay, &capd, &ncap) != MA_SUCCESS) {
        set_error(e, "The audio devices could not be listed.");
        return SA_E_FAIL;
    }
    ma_device_info* list = kind == SA_KIND_OUTPUT ? play : capd;
    int n = (int)(kind == SA_KIND_OUTPUT ? nplay : ncap);
    if (n > cap) n = cap;
    for (int i = 0; i < n; i++) {
        memset(&out[i], 0, sizeof(out[i]));
        id_to_string(e->ctx.backend, &list[i].id, out[i].id, sizeof(out[i].id));
        strncpy(out[i].name, list[i].name, sizeof(out[i].name) - 1);
        out[i].is_default = list[i].isDefault ? 1 : 0;
    }
    return n;
}

/* ---------------------------------------------------------------- sample rate conversion
 *
 * miniaudio converts between our 44.1 kHz and the device's own rate (48 kHz on this Mac Studio's speakers). Its stock
 * converter is a linear interpolator: measured with resampler-check.c on 44.1 -> 48 kHz it loses 1.5 dB at 10 kHz and
 * 3.4 dB at 15 kHz and leaves interpolation images only 20 dB down at 10 kHz, and its low-pass order changes neither.
 * So the devices use this windowed-sinc resampler instead, through miniaudio's own custom-resampler vtable (miniaudio
 * stays unmodified). Kaiser window (beta 8.96, about 90 dB stopband), 32 zero crossings each side, cutoff at half the
 * lower rate, kernel tabulated at 512 points per input sample and interpolated. Its delay is 32 input frames
 * (0.7 ms) and is reported to miniaudio as the converter latency. The heap holds the state, the table and the input
 * history, so nothing is allocated on the audio thread. */

#define SA_SINC_ZEROS 32
#define SA_SINC_RES   512
#define SA_SINC_BETA  8.96
#define SA_SINC_MAX_HALF 512
#define SA_SINC_SLACK 16384     /* input frames the history holds beyond the kernel */

typedef struct {
    ma_format format;
    uint32_t channels, rate_in, rate_out;
    uint32_t half;              /* taps each side, in input frames */
    double half_t;              /* kernel support, in input frames */
    double scale;               /* min(1, out/in): cutoff relative to the input Nyquist */
    uint32_t table_len;
    float* table;               /* h(t) for t = i / SA_SINC_RES input frames, t >= 0 */
    uint32_t cap;               /* history capacity, frames */
    float* buf;                 /* history, interleaved float */
    int64_t base;               /* stream index of buf[0] */
    uint32_t count;             /* frames held */
    int64_t ipos;               /* stream index left of the next output */
    uint64_t frac;              /* next output is at ipos + frac / rate_out */
} sa_sinc;

static double bessel_i0(double x)
{
    double sum = 1, term = 1, q = x * x / 4;
    for (int k = 1; k < 64; k++) { term *= q / ((double)k * k); sum += term; if (term < sum * 1e-17) break; }
    return sum;
}

static int sinc_dims(const ma_resampler_config* c, uint32_t* half, uint32_t* table_len, uint32_t* cap)
{
    if (c->sampleRateIn == 0 || c->sampleRateOut == 0 || c->channels == 0) return 0;
    double scale = c->sampleRateOut < c->sampleRateIn ? (double)c->sampleRateOut / c->sampleRateIn : 1.0;
    double half_t = SA_SINC_ZEROS / scale;
    uint32_t h = (uint32_t)ceil(half_t);
    if (h > SA_SINC_MAX_HALF) return 0;
    *half = h;
    *table_len = h * SA_SINC_RES + 2;
    *cap = 2 * h + SA_SINC_SLACK;
    return 1;
}

static size_t align16(size_t n) { return (n + 15) & ~(size_t)15; }

static ma_result sinc_heap_size(void* user, const ma_resampler_config* c, size_t* bytes)
{
    (void)user;
    uint32_t half, tlen, cap;
    if (!sinc_dims(c, &half, &tlen, &cap)) return MA_INVALID_ARGS;
    if (c->format != ma_format_f32 && c->format != ma_format_s16) return MA_INVALID_ARGS;
    *bytes = align16(sizeof(sa_sinc)) + align16((size_t)tlen * sizeof(float)) + (size_t)cap * c->channels * sizeof(float);
    return MA_SUCCESS;
}

static void sinc_reset_state(sa_sinc* s)
{
    /* half - 1 frames of silence before the stream, so the first output sits on input frame 0. */
    memset(s->buf, 0, (size_t)s->cap * s->channels * sizeof(float));
    s->base = -(int64_t)s->half + 1;
    s->count = s->half - 1;
    s->ipos = 0;
    s->frac = 0;
}

static ma_result sinc_init(void* user, const ma_resampler_config* c, void* heap, ma_resampling_backend** out)
{
    (void)user;
    uint32_t half, tlen, cap;
    if (!sinc_dims(c, &half, &tlen, &cap)) return MA_INVALID_ARGS;
    sa_sinc* s = (sa_sinc*)heap;
    memset(s, 0, sizeof(*s));
    s->format = c->format;
    s->channels = c->channels;
    s->rate_in = c->sampleRateIn;
    s->rate_out = c->sampleRateOut;
    s->scale = c->sampleRateOut < c->sampleRateIn ? (double)c->sampleRateOut / c->sampleRateIn : 1.0;
    s->half_t = SA_SINC_ZEROS / s->scale;
    s->half = half;
    s->table_len = tlen;
    s->cap = cap;
    s->table = (float*)((char*)heap + align16(sizeof(sa_sinc)));
    s->buf = (float*)((char*)s->table + align16((size_t)tlen * sizeof(float)));
    double i0b = bessel_i0(SA_SINC_BETA);
    for (uint32_t i = 0; i < tlen; i++) {
        double t = (double)i / SA_SINC_RES;
        double v = 0;
        if (t < s->half_t) {
            double x = s->scale * t;
            double sinc = x == 0 ? 1.0 : sin(M_PI * x) / (M_PI * x);
            double r = t / s->half_t;
            v = s->scale * sinc * bessel_i0(SA_SINC_BETA * sqrt(1 - r * r)) / i0b;
        }
        s->table[i] = (float)v;
    }
    sinc_reset_state(s);
    *out = (ma_resampling_backend*)s;
    return MA_SUCCESS;
}

static void sinc_uninit(void* user, ma_resampling_backend* b, const ma_allocation_callbacks* a) { (void)user; (void)b; (void)a; }

static void sinc_compact(sa_sinc* s)
{
    int64_t keep_from = s->ipos - (int64_t)s->half + 1;
    if (keep_from <= s->base) return;
    uint32_t drop = (uint32_t)(keep_from - s->base);
    if (drop > s->count) drop = s->count;
    memmove(s->buf, s->buf + (size_t)drop * s->channels, (size_t)(s->count - drop) * s->channels * sizeof(float));
    s->base += drop;
    s->count -= drop;
}

static uint32_t sinc_append(sa_sinc* s, const void* in, uint64_t offset, uint64_t avail)
{
    uint32_t space = s->cap - s->count;
    uint32_t k = (uint32_t)(avail < space ? avail : space);
    float* dst = s->buf + (size_t)s->count * s->channels;
    size_t n = (size_t)k * s->channels;
    if (in == NULL) memset(dst, 0, n * sizeof(float));
    else if (s->format == ma_format_f32) memcpy(dst, (const float*)in + offset * s->channels, n * sizeof(float));
    else {
        const int16_t* src = (const int16_t*)in + offset * s->channels;
        for (size_t i = 0; i < n; i++) dst[i] = src[i] / 32768.0f;
    }
    s->count += k;
    return k;
}

static void sinc_produce(sa_sinc* s, void* out, uint64_t index)
{
    float w[2 * SA_SINC_MAX_HALF];
    double mu = (double)s->frac / s->rate_out;
    int taps = 2 * (int)s->half;
    for (int j = 0; j < taps; j++) {
        /* tap j is stream frame ipos - half + 1 + j, at distance t from the output position */
        double t = fabs((double)(j - (int)s->half + 1) - mu);
        double p = t * SA_SINC_RES;
        uint32_t i = (uint32_t)p;
        if (i + 1 >= s->table_len) { w[j] = 0; continue; }
        float f = (float)(p - i);
        w[j] = s->table[i] + f * (s->table[i + 1] - s->table[i]);
    }
    const float* x = s->buf + (size_t)(s->ipos - s->half + 1 - s->base) * s->channels;
    for (uint32_t ch = 0; ch < s->channels; ch++) {
        float acc = 0;
        for (int j = 0; j < taps; j++) acc += w[j] * x[(size_t)j * s->channels + ch];
        if (out == NULL) continue;
        if (s->format == ma_format_f32) ((float*)out)[index * s->channels + ch] = acc;
        else {
            float v = acc * 32768.0f;
            v = v > 32767.0f ? 32767.0f : v < -32768.0f ? -32768.0f : v;
            ((int16_t*)out)[index * s->channels + ch] = (int16_t)lrintf(v);
        }
    }
}

static inline int sinc_ready(const sa_sinc* s) { return s->ipos + (int64_t)s->half < s->base + (int64_t)s->count; }

static inline void sinc_advance(sa_sinc* s)
{
    s->frac += s->rate_in;
    while (s->frac >= s->rate_out) { s->frac -= s->rate_out; s->ipos++; }
}

/* Consumes every input frame it is given (up to the history's slack, which the required-input count never exceeds),
 * because miniaudio's playback path does not keep frames a resampler leaves behind. */
static ma_result sinc_process(void* user, ma_resampling_backend* b, const void* in, ma_uint64* nin, void* out, ma_uint64* nout)
{
    (void)user;
    sa_sinc* s = (sa_sinc*)b;
    uint64_t in_total = *nin, out_total = *nout, used = 0, made = 0;
    for (;;) {
        while (made < out_total && sinc_ready(s)) { sinc_produce(s, out, made); made++; sinc_advance(s); }
        if (used == in_total) break;
        sinc_compact(s);
        uint32_t k = sinc_append(s, in, used, in_total - used);
        used += k;
        if (k == 0 || (made == out_total && used == in_total)) break;
    }
    *nin = used;
    *nout = made;
    return MA_SUCCESS;
}

static ma_uint64 sinc_in_latency(void* user, const ma_resampling_backend* b) { (void)user; return ((const sa_sinc*)b)->half; }

static ma_uint64 sinc_out_latency(void* user, const ma_resampling_backend* b)
{
    (void)user;
    const sa_sinc* s = (const sa_sinc*)b;
    return (ma_uint64)s->half * s->rate_out / s->rate_in;
}

static ma_result sinc_required_input(void* user, const ma_resampling_backend* b, ma_uint64 outc, ma_uint64* inc)
{
    (void)user;
    const sa_sinc* s = (const sa_sinc*)b;
    if (outc == 0) { *inc = 0; return MA_SUCCESS; }
    int64_t last = s->ipos + (int64_t)((s->frac + (outc - 1) * (uint64_t)s->rate_in) / s->rate_out);
    int64_t need = last + (int64_t)s->half + 1 - (s->base + (int64_t)s->count);
    *inc = need > 0 ? (ma_uint64)need : 0;
    return MA_SUCCESS;
}

static ma_result sinc_expected_output(void* user, const ma_resampling_backend* b, ma_uint64 inc, ma_uint64* outc)
{
    (void)user;
    const sa_sinc* s = (const sa_sinc*)b;
    int64_t m = s->base + (int64_t)s->count + (int64_t)inc - (int64_t)s->half - 1 - s->ipos;   /* largest allowed offset */
    if (m < 0) { *outc = 0; return MA_SUCCESS; }
    uint64_t num = (uint64_t)(m + 1) * s->rate_out;
    *outc = num > s->frac ? (num - s->frac + s->rate_in - 1) / s->rate_in : 0;
    return MA_SUCCESS;
}

static ma_result sinc_reset(void* user, ma_resampling_backend* b) { (void)user; sinc_reset_state((sa_sinc*)b); return MA_SUCCESS; }

static ma_resampling_backend_vtable g_sinc_vtable = {
    sinc_heap_size, sinc_init, sinc_uninit, sinc_process, NULL,
    sinc_in_latency, sinc_out_latency, sinc_required_input, sinc_expected_output, sinc_reset,
};

static ma_device_config base_config(sa_engine* e, ma_device_type type)
{
    ma_device_config c = ma_device_config_init(type);
    c.sampleRate = SA_RATE;
    c.playback.format = ma_format_f32;
    c.playback.channels = 2;
    c.capture.format = ma_format_f32;
    c.capture.channels = 2;
    c.performanceProfile = ma_performance_profile_low_latency;
    c.noPreSilencedOutputBuffer = MA_TRUE;   /* process() writes every frame */
    c.noFixedSizedCallback = MA_TRUE;        /* no intermediary buffer: less latency; process() takes any size */
#if defined(_WIN32)
    /* WASAPI: do not let Windows convert 44.1 kHz to the mix rate (AUTOCONVERTPCM). Our sinc resampler does it, the same
     * quality as on the Mac, and miniaudio can then use low-latency shared mode (IAudioClient3), which AUTOCONVERTPCM
     * disables. The audio thread asks MMCSS for pro-audio scheduling so a busy CPU does not starve the callback. */
    c.wasapi.noAutoConvertSRC = MA_TRUE;
    c.wasapi.usage = ma_wasapi_usage_pro_audio;
#endif
#if defined(__linux__)
    /* PulseAudio (and PipeWire's Pulse server): name the streams so the system's volume mixer shows them by what they are. */
    c.pulse.pStreamNamePlayback = "Stem Splitter";
    c.pulse.pStreamNameCapture = "Stem Splitter input";
#endif
    c.resampling.algorithm = ma_resample_algorithm_custom;   /* windowed sinc, not miniaudio's linear default */
    c.resampling.pBackendVTable = &g_sinc_vtable;
    c.notificationCallback = on_notify;
    c.pUserData = e;
    return c;
}

/* Opens the output device (NULL id: the system default, followed when it changes) and, when in_id is not NULL, an
 * input device. Same device for both: one duplex device; otherwise a second capture device. Does not start. */
SA_API int sa_open(sa_engine* e, const char* out_id, const char* in_id)
{
    if (e == NULL) return SA_E_BAD_ARG;
    if (e->stems == 0) { set_error(e, "Configure the stem count before opening a device."); return SA_E_STATE; }
    if (e->out_ok) { set_error(e, "The audio device is already open."); return SA_E_STATE; }
    int rc = ensure_context(e);
    if (rc != SA_OK) return rc;

    ma_device_id out_dev_id, in_dev_id;
    char out_resolved[SA_ID_MAX] = {0};
    if (out_id != NULL) {
        if (find_device(e, SA_KIND_OUTPUT, out_id, &out_dev_id, NULL) != SA_OK) {
            set_error(e, "The chosen output device is not available.");
            return SA_E_NO_DEVICE;
        }
        strncpy(out_resolved, out_id, sizeof(out_resolved) - 1);
    } else if (find_device(e, SA_KIND_OUTPUT, NULL, &out_dev_id, NULL) == SA_OK) {
        id_to_string(e->ctx.backend, &out_dev_id, out_resolved, sizeof(out_resolved));
    }
    if (in_id != NULL && find_device(e, SA_KIND_INPUT, in_id, &in_dev_id, NULL) != SA_OK) {
        set_error(e, "The chosen input device is not available.");
        return SA_E_NO_DEVICE;
    }

    reset_mixer(e);
    atomic_store(&e->lost, 0);
    atomic_store(&e->input_lost, 0);
    atomic_store(&e->want_running, 0);
    e->duplex = in_id != NULL && out_resolved[0] != 0 && strcmp(in_id, out_resolved) == 0;

    ma_device_config c = base_config(e, e->duplex ? ma_device_type_duplex : ma_device_type_playback);
    c.dataCallback = on_data;
    c.playback.pDeviceID = out_id != NULL ? &out_dev_id : NULL;
    if (e->duplex) c.capture.pDeviceID = &in_dev_id;
    if (ma_device_init(&e->ctx, &c, &e->out_dev) != MA_SUCCESS) {
        set_error(e, "The output device could not be opened.");
        return SA_E_OPEN;
    }
    e->out_ok = 1;

    if (in_id != NULL && !e->duplex) {
        ma_device_config ci = base_config(e, ma_device_type_capture);
        ci.dataCallback = on_input;
        ci.capture.pDeviceID = &in_dev_id;
        if (ma_device_init(&e->ctx, &ci, &e->in_dev) != MA_SUCCESS) {
            ma_device_uninit(&e->out_dev);
            e->out_ok = 0;
            set_error(e, "The input device could not be opened.");
            return SA_E_OPEN;
        }
        e->in_ok = 1;
        /* Keep enough in the monitor ring to absorb both devices' periods, and at least 20 ms; the reader raises the
         * target further if the callbacks turn out larger than the periods. */
        double pin = e->in_dev.capture.internalSampleRate ? (double)e->in_dev.capture.internalPeriodSizeInFrames / e->in_dev.capture.internalSampleRate : 0.01;
        double pout = e->out_dev.playback.internalSampleRate ? (double)e->out_dev.playback.internalPeriodSizeInFrames / e->out_dev.playback.internalSampleRate : 0.01;
        double t = 1.5 * (pin + pout);
        e->mon_target_s = t > 0.02 ? t : 0.02;
    }

#if SA_COREAUDIO
    e->ca_out = (AudioObjectID)e->out_dev.coreaudio.deviceObjectIDPlayback;
    if (e->ca_out != 0) AudioObjectAddPropertyListener(e->ca_out, &k_alive, on_alive, e);
    e->ca_in = 0;
    if (e->in_ok) e->ca_in = (AudioObjectID)e->in_dev.coreaudio.deviceObjectIDCapture;
    else if (e->duplex) e->ca_in = (AudioObjectID)e->out_dev.coreaudio.deviceObjectIDCapture;
    if (e->ca_in != 0 && e->ca_in != e->ca_out) AudioObjectAddPropertyListener(e->ca_in, &k_alive, on_alive, e);
#endif
    atomic_store(&e->latency_bits, d2u(compute_latency(e)));
    atomic_store(&e->latency_dirty, 0);
    return SA_OK;
}

SA_API int sa_start(sa_engine* e)
{
    if (e == NULL) return SA_E_BAD_ARG;
    if (!e->out_ok) { set_error(e, "Open the audio device before starting it."); return SA_E_STATE; }
    if (atomic_load(&e->lost)) { set_error(e, "The audio device is no longer available."); return SA_E_LOST; }
    if (!atomic_load(&e->device_running)) {
        /* Gains set while nothing was running (a fader at -60 dB, a muted stem, loaded before the first play) apply from
         * the first frame. Without this the callback ramps to them from unity over 15 ms, and that 15 ms is heard. */
        for (int s = 0; s < SA_MAX_STEMS; s++) ramp_snap(&e->stem_gain[s]);
        ramp_snap(&e->master_gain);
        ramp_snap(&e->monitor_gain);
        /* Likewise the speed and transpose: no fade from whatever it was when nothing was playing. */
        stretch_snap(e);
        publish_clock(e);
    }
    atomic_store(&e->want_running, 1);
    atomic_store(&e->device_running, 1);
    if (e->in_ok && ma_device_start(&e->in_dev) != MA_SUCCESS) {
        atomic_store(&e->want_running, 0);
        atomic_store(&e->device_running, 0);
        set_error(e, "The input device could not be started.");
        return SA_E_OPEN;
    }
    if (ma_device_start(&e->out_dev) != MA_SUCCESS) {
        atomic_store(&e->want_running, 0);
        if (e->in_ok) ma_device_stop(&e->in_dev);
        atomic_store(&e->device_running, 0);
        set_error(e, "The output device could not be started.");
        return SA_E_OPEN;
    }
    return SA_OK;
}

SA_API int sa_stop(sa_engine* e)
{
    if (e == NULL) return SA_E_BAD_ARG;
    atomic_store(&e->want_running, 0);
    if (e->out_ok && ma_device_get_state(&e->out_dev) == ma_device_state_started) ma_device_stop(&e->out_dev);
    if (e->in_ok && ma_device_get_state(&e->in_dev) == ma_device_state_started) ma_device_stop(&e->in_dev);
    atomic_store(&e->device_running, 0);
    /* No callback runs now, so a flush that was waiting for one is applied here. */
    apply_flush(e);
    return SA_OK;
}

SA_API void sa_close(sa_engine* e)
{
    if (e == NULL) return;
    atomic_store(&e->want_running, 0);
#if SA_COREAUDIO
    if (e->ca_out != 0) AudioObjectRemovePropertyListener(e->ca_out, &k_alive, on_alive, e);
    if (e->ca_in != 0 && e->ca_in != e->ca_out) AudioObjectRemovePropertyListener(e->ca_in, &k_alive, on_alive, e);
    e->ca_out = e->ca_in = 0;
#endif
    if (e->out_ok) { ma_device_uninit(&e->out_dev); e->out_ok = 0; }
    if (e->in_ok) { ma_device_uninit(&e->in_dev); e->in_ok = 0; }
    e->duplex = 0;
    atomic_store(&e->device_running, 0);
    atomic_store(&e->lost, 0);
    apply_flush(e);
}

SA_API int sa_state(sa_engine* e)
{
    if (e == NULL || !e->out_ok) return SA_STATE_CLOSED;
    if (atomic_load(&e->lost)) return SA_STATE_LOST;
    return atomic_load(&e->want_running) ? SA_STATE_RUNNING : SA_STATE_STOPPED;
}

/* Queues whole frames of stems*2 floats. Returns frames accepted; 0 for a stale generation. */
SA_API int sa_write(sa_engine* e, const float* frames, int count, uint32_t gen)
{
    if (e == NULL || e->stems == 0 || frames == NULL || count < 0) return SA_E_BAD_ARG;
    if (gen != atomic_load_explicit(&e->write_gen, memory_order_relaxed)) return 0;
    return (int)ring_write(&e->main, frames, (uint32_t)count);
}

/* Drops queued audio and starts generation gen. */
SA_API void sa_flush(sa_engine* e, uint32_t gen)
{
    if (e == NULL) return;
    atomic_store_explicit(&e->write_gen, gen, memory_order_relaxed);
    atomic_store_explicit(&e->discard_until, atomic_load_explicit(&e->main.w, memory_order_relaxed), memory_order_relaxed);
    atomic_store_explicit(&e->pending_gen, gen, memory_order_release);
    if (!atomic_load(&e->device_running) && !e->test_running) apply_flush(e);
}

SA_API void sa_set_stem_gain(sa_engine* e, int stem, float linear)
{
    if (e == NULL || stem < 0 || stem >= SA_MAX_STEMS || !(linear >= 0)) return;
    atomic_store_explicit(&e->stem_gain[stem].target_bits, f2u(linear), memory_order_relaxed);
}

SA_API void sa_set_master_gain(sa_engine* e, float linear)
{
    if (e == NULL || !(linear >= 0)) return;
    atomic_store_explicit(&e->master_gain.target_bits, f2u(linear), memory_order_relaxed);
}

/* Playback speed of the stem mix, pitch unchanged: 1 is normal, 0.5 half speed. SA_E_BAD_ARG outside
 * SA_SPEED_MIN..SA_SPEED_MAX; SA_E_FAIL when the stretcher could not be made (only 1 is accepted then). */
SA_API int sa_set_speed(sa_engine* e, float speed)
{
    if (e == NULL || !(speed >= SA_SPEED_MIN && speed <= SA_SPEED_MAX)) return SA_E_BAD_ARG;
    if (e->st == NULL && speed != 1.0f) { set_error(e, "The time stretcher is not available."); return SA_E_FAIL; }
    atomic_store_explicit(&e->speed_bits, f2u(speed), memory_order_relaxed);
    if (!atomic_load(&e->device_running) && !e->test_running) { stretch_snap(e); publish_clock(e); }
    return SA_OK;
}

SA_API int sa_has_stretch(sa_engine* e) { return e != NULL && e->st != NULL; }

/* Pitch of the stem mix in semitones, speed unchanged: 0 is none, -1 a half step down. Works with any speed. SA_E_BAD_ARG
 * outside -SA_TRANSPOSE_MAX..SA_TRANSPOSE_MAX; SA_E_FAIL when the stretcher could not be made (only 0 is accepted then). */
SA_API int sa_set_transpose(sa_engine* e, float semitones)
{
    if (e == NULL || !(semitones >= -SA_TRANSPOSE_MAX && semitones <= SA_TRANSPOSE_MAX)) return SA_E_BAD_ARG;
    if (e->st == NULL && semitones != 0.0f) { set_error(e, "The time stretcher is not available."); return SA_E_FAIL; }
    atomic_store_explicit(&e->transpose_bits, f2u(semitones), memory_order_relaxed);
    if (!atomic_load(&e->device_running) && !e->test_running) { stretch_snap(e); publish_clock(e); }
    return SA_OK;
}

SA_API void sa_set_monitor(sa_engine* e, int on, float linear)
{
    if (e == NULL || !(linear >= 0)) return;
    atomic_store_explicit(&e->monitor_gain.target_bits, f2u(on ? linear : 0.0f), memory_order_relaxed);
}

/* Reads and resets the peak meters. */
SA_API void sa_read_levels(sa_engine* e, float* stem_peaks, int n, float* monitor_peak, float* master_peak)
{
    if (e == NULL) return;
    for (int s = 0; s < n && s < SA_MAX_STEMS; s++)
        stem_peaks[s] = u2f(atomic_exchange_explicit(&e->stem_peak[s], 0, memory_order_relaxed));
    if (monitor_peak) *monitor_peak = u2f(atomic_exchange_explicit(&e->monitor_peak, 0, memory_order_relaxed));
    if (master_peak) *master_peak = u2f(atomic_exchange_explicit(&e->master_peak, 0, memory_order_relaxed));
}

/* frames: stem frames taken from the ring in this generation; held: how many of those the stretcher has not played yet
 * (0 while it is bypassed: speed 1 and no transpose); speed: the speed being played. The frame being heard is frames - held - latency * 44100 * speed. */
SA_API void sa_get_clock(sa_engine* e, int64_t* frames, uint32_t* gen, int64_t* underruns, double* latency, double* held, double* speed)
{
    if (e == NULL) return;
    uint32_t s1, s2, g;
    int64_t f;
    double h, sp;
    do {
        s1 = atomic_load_explicit(&e->clock_seq, memory_order_acquire);
        f = atomic_load_explicit(&e->clock_frames, memory_order_relaxed);
        g = atomic_load_explicit(&e->clock_gen, memory_order_relaxed);
        h = u2d(atomic_load_explicit(&e->clock_held_bits, memory_order_relaxed));
        sp = u2f(atomic_load_explicit(&e->clock_speed_bits, memory_order_relaxed));
        atomic_thread_fence(memory_order_acquire);
        s2 = atomic_load_explicit(&e->clock_seq, memory_order_relaxed);
    } while (s1 != s2 || (s1 & 1));
    uint32_t pending = atomic_load_explicit(&e->pending_gen, memory_order_acquire);
    if (pending != g) { f = 0; g = pending; h = 0; }   /* flushed; nothing of the new generation has played yet */
    if (frames) *frames = f;
    if (held) *held = h;
    if (speed) *speed = sp;
    if (gen) *gen = g;
    if (underruns) *underruns = atomic_load_explicit(&e->underruns, memory_order_relaxed);
    if (latency) {
        if (atomic_exchange(&e->latency_dirty, 0)) atomic_store(&e->latency_bits, d2u(compute_latency(e)));
        *latency = u2d(atomic_load(&e->latency_bits));
    }
}

/* Turns a tap on or off. Turning it on discards whatever it held (consumer side, so it is safe at any time). */
SA_API void sa_enable_tap(sa_engine* e, int which, int on)
{
    if (e == NULL) return;
    sa_ring* rb = which == SA_TAP_RECORD ? &e->record : &e->input;
    _Atomic int* flag = which == SA_TAP_RECORD ? &e->record_on : &e->input_on;
    if (on) atomic_store_explicit(&rb->r, atomic_load_explicit(&rb->w, memory_order_acquire), memory_order_release);
    atomic_store(flag, on ? 1 : 0);
}

SA_API int sa_read_record(sa_engine* e, float* out, int max_frames)
{
    if (e == NULL || out == NULL || max_frames < 0) return SA_E_BAD_ARG;
    return (int)ring_read(&e->record, out, (uint32_t)max_frames);
}

SA_API int sa_read_input(sa_engine* e, float* out, int max_frames)
{
    if (e == NULL || out == NULL || max_frames < 0) return SA_E_BAD_ARG;
    return (int)ring_read(&e->input, out, (uint32_t)max_frames);
}

SA_API int sa_queued_frames(sa_engine* e)
{
    if (e == NULL) return 0;
    uint64_t w = atomic_load(&e->main.w), r = atomic_load(&e->main.r);
    return (int)(w - r);
}

SA_API int sa_get_stats(sa_engine* e, sa_stats* s)
{
    if (e == NULL || s == NULL) return SA_E_BAD_ARG;
    memset(s, 0, sizeof(*s));
    if (e->out_ok) {
        s->device_rate_out = e->out_dev.playback.internalSampleRate;
        s->period_frames_out = e->out_dev.playback.internalPeriodSizeInFrames;
        if (e->duplex) {
            s->device_rate_in = e->out_dev.capture.internalSampleRate;
            s->period_frames_in = e->out_dev.capture.internalPeriodSizeInFrames;
        }
    }
    if (e->in_ok) {
        s->device_rate_in = e->in_dev.capture.internalSampleRate;
        s->period_frames_in = e->in_dev.capture.internalPeriodSizeInFrames;
    }
    sa_get_clock(e, NULL, NULL, NULL, &s->output_latency_s, NULL, NULL);
    s->drift_ppm = u2d(atomic_load(&e->drift_ppm_bits));
    s->monitor_fill_s = u2d(atomic_load(&e->mon_fill_bits));
    s->monitor_target_s = u2d(atomic_load(&e->mon_target_bits));
    s->callbacks = atomic_load(&e->callbacks);
    s->cb_frames_min = atomic_load(&e->cb_min);
    s->cb_frames_max = atomic_load(&e->cb_max);
    s->underruns = atomic_load(&e->underruns);
    s->underrun_frames = atomic_load(&e->underrun_frames);
    s->monitor_underruns = atomic_load(&e->mon_underruns);
    s->monitor_overruns = atomic_load(&e->mon_overruns);
    s->monitor_resyncs = atomic_load(&e->mon_resyncs);
    s->record_overruns = atomic_load(&e->record_overruns);
    s->input_overruns = atomic_load(&e->input_overruns);
    s->reroutes = atomic_load(&e->reroutes);
    s->state = sa_state(e);
    s->duplex = e->duplex;
    s->stems = e->stems;
    s->input_lost = atomic_load(&e->input_lost);
    return SA_OK;
}

/* ---------------------------------------------------------------- offline (tests) */

/* Runs the output callback's mix on n frames without a device. duplex_in (n stereo frames) stands in for a duplex
 * input; NULL uses the monitor ring that sa_test_push_input feeds, as a second input device would. From the first
 * call on, flushes wait for the next render, as they wait for the next callback on a running device. */
SA_API int sa_test_render(sa_engine* e, float* out, int n, const float* duplex_in)
{
    if (e == NULL || e->stems == 0 || out == NULL || n < 0) return SA_E_BAD_ARG;
    if (e->out_ok) { set_error(e, "Close the device before rendering offline."); return SA_E_STATE; }
    e->test_running = 1;
    process(e, out, (uint32_t)n, duplex_in);
    return n;
}

/* Feeds n stereo frames as if a second input device had captured them. */
SA_API int sa_test_push_input(sa_engine* e, const float* in, int n)
{
    if (e == NULL || e->stems == 0 || in == NULL || n < 0) return SA_E_BAD_ARG;
    on_input_frames(e, in, (uint32_t)n);
    return n;
}

/* Delivers a device event as if the OS had sent it (SA_NOTIFY_*) about the output (is_input 0) or a separate input
 * device (1), with want_running set as given. */
SA_API void sa_test_notify(sa_engine* e, int type, int want_running, int is_input)
{
    if (e == NULL) return;
    atomic_store(&e->want_running, want_running ? 1 : 0);
    handle_notify(e, type, is_input);
}

/* Resamples n_in mono float frames from rate_in to rate_out with the devices' resampler, feeding it in blocks of
 * `block` input frames as a device would. Returns the frames written to out (at most cap_out), or a negative SA_E_*. */
SA_API int sa_test_resample(int rate_in, int rate_out, const float* in, int n_in, float* out, int cap_out, int block)
{
    if (rate_in <= 0 || rate_out <= 0 || in == NULL || out == NULL || n_in < 0 || cap_out < 0 || block <= 0) return SA_E_BAD_ARG;
    ma_resampler_config c = ma_resampler_config_init(ma_format_f32, 1, (ma_uint32)rate_in, (ma_uint32)rate_out, ma_resample_algorithm_custom);
    c.pBackendVTable = &g_sinc_vtable;
    ma_resampler rs;
    if (ma_resampler_init(&c, NULL, &rs) != MA_SUCCESS) return SA_E_FAIL;
    int done_in = 0, done_out = 0;
    while (done_in < n_in && done_out < cap_out) {
        ma_uint64 fin = (ma_uint64)(n_in - done_in < block ? n_in - done_in : block);
        ma_uint64 fout = (ma_uint64)(cap_out - done_out);
        ma_resampler_process_pcm_frames(&rs, in + done_in, &fin, out + done_out, &fout);
        if (fin == 0 && fout == 0) break;
        done_in += (int)fin;
        done_out += (int)fout;
    }
    ma_resampler_uninit(&rs, NULL);
    return done_out;
}

SA_API int sa_test_lost(sa_engine* e) { return e ? atomic_load(&e->lost) : 0; }

/* ---------------------------------------------------------------- file decoding */

/* A decoder is opened on one thread, read and closed on that same thread (the managed caller does all three inside one
 * call), and shares nothing with the playback engine. Output is interleaved float32 at the file's own sample rate with
 * one or two channels; the managed side resamples to 44.1 kHz and copies mono to both sides, so the rate conversion is
 * the same code on every OS. A file with more than two channels is refused (the caller falls back to ffmpeg, which
 * downmixes). Failures return SA_E_DECODE with a short reason in `err`.
 *
 * Encoder delay and padding (gapless): the three decoders are asked for exactly the samples the file's own metadata says
 * are music, which is what ffmpeg does. macOS: ExtAudioFile applies the packet table's priming and remainder frames
 * (iTunSMPB, the LAME tag, the edit list). Linux: dr_mp3 reads the LAME tag's delay and padding. Windows: see the
 * Media Foundation section for what the source reader does and what is added here.
 */

#define SA_E_DECODE -9

static void dec_err(char* err, int cap, const char* text)
{
    if (err == NULL || cap <= 0) return;
    size_t n = strlen(text);
    if (n >= (size_t)cap) n = (size_t)cap - 1;
    memcpy(err, text, n);
    err[n] = 0;
}

static void dec_err_code(char* err, int cap, const char* what, long code)
{
    char text[160];
    snprintf(text, sizeof text, "%s (error %ld)", what, code);
    dec_err(err, cap, text);
}

#if defined(SA_COREAUDIO)
/* ---- macOS: AudioToolbox ExtAudioFile (MP3, AAC and M4A, ALAC, WAV, AIFF, FLAC, CAF; whatever the OS reads) */

#include <AudioToolbox/AudioToolbox.h>
#include <CoreFoundation/CoreFoundation.h>

typedef struct sa_decoder { ExtAudioFileRef file; int channels; } sa_decoder;

static CFURLRef dec_url(const char* path)
{
    return CFURLCreateFromFileSystemRepresentation(NULL, (const UInt8*)path, (CFIndex)strlen(path), false);
}

SA_API int sa_decode_available(void) { return 1; }

SA_API int sa_decode_open(const char* path, int* rate, int* channels, int64_t* frames, void** out, char* err, int err_cap)
{
    if (path == NULL || rate == NULL || channels == NULL || frames == NULL || out == NULL) return SA_E_BAD_ARG;
    *out = NULL;
    CFURLRef url = dec_url(path);
    if (url == NULL) { dec_err(err, err_cap, "the file name could not be read"); return SA_E_DECODE; }
    ExtAudioFileRef file = NULL;
    OSStatus st = ExtAudioFileOpenURL(url, &file);
    CFRelease(url);
    if (st != noErr || file == NULL) {
        dec_err_code(err, err_cap, "macOS cannot open this file", (long)st);
        return SA_E_DECODE;
    }
    AudioStreamBasicDescription fmt;
    UInt32 size = sizeof fmt;
    st = ExtAudioFileGetProperty(file, kExtAudioFileProperty_FileDataFormat, &size, &fmt);
    if (st != noErr || fmt.mSampleRate < 1 || fmt.mChannelsPerFrame < 1) {
        ExtAudioFileDispose(file);
        dec_err_code(err, err_cap, "macOS cannot read the format of this file", (long)st);
        return SA_E_DECODE;
    }
    if (fmt.mChannelsPerFrame > 2) {
        ExtAudioFileDispose(file);
        dec_err(err, err_cap, "more than two channels");
        return SA_E_DECODE;
    }
    AudioStreamBasicDescription client;
    memset(&client, 0, sizeof client);
    client.mSampleRate = fmt.mSampleRate;
    client.mFormatID = kAudioFormatLinearPCM;
    client.mFormatFlags = kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked;
    client.mChannelsPerFrame = fmt.mChannelsPerFrame;
    client.mBitsPerChannel = 32;
    client.mBytesPerFrame = 4 * fmt.mChannelsPerFrame;
    client.mFramesPerPacket = 1;
    client.mBytesPerPacket = client.mBytesPerFrame;
    st = ExtAudioFileSetProperty(file, kExtAudioFileProperty_ClientDataFormat, sizeof client, &client);
    if (st != noErr) {
        ExtAudioFileDispose(file);
        dec_err_code(err, err_cap, "macOS cannot decode this file", (long)st);
        return SA_E_DECODE;
    }
    SInt64 length = -1;
    size = sizeof length;
    if (ExtAudioFileGetProperty(file, kExtAudioFileProperty_FileLengthFrames, &size, &length) != noErr) length = -1;
    sa_decoder* d = (sa_decoder*)calloc(1, sizeof *d);
    if (d == NULL) { ExtAudioFileDispose(file); return SA_E_OOM; }
    d->file = file;
    d->channels = (int)fmt.mChannelsPerFrame;
    *rate = (int)(fmt.mSampleRate + 0.5);
    *channels = d->channels;
    *frames = (int64_t)length;
    *out = d;
    return SA_OK;
}

SA_API int sa_decode_read(void* handle, float* out, int max_frames, char* err, int err_cap)
{
    sa_decoder* d = (sa_decoder*)handle;
    if (d == NULL || out == NULL || max_frames < 0) return SA_E_BAD_ARG;
    if (max_frames == 0) return 0;
    AudioBufferList list;
    list.mNumberBuffers = 1;
    list.mBuffers[0].mNumberChannels = (UInt32)d->channels;
    list.mBuffers[0].mDataByteSize = (UInt32)max_frames * 4u * (UInt32)d->channels;
    list.mBuffers[0].mData = out;
    UInt32 frames = (UInt32)max_frames;
    OSStatus st = ExtAudioFileRead(d->file, &frames, &list);
    if (st != noErr) {
        dec_err_code(err, err_cap, "macOS stopped reading the file", (long)st);
        return SA_E_DECODE;
    }
    return (int)frames;
}

SA_API void sa_decode_close(void* handle)
{
    sa_decoder* d = (sa_decoder*)handle;
    if (d == NULL) return;
    if (d->file != NULL) ExtAudioFileDispose(d->file);
    free(d);
}

static void dec_copy_cf(CFDictionaryRef dict, const char* key, char* dst, int cap)
{
    if (dst == NULL || cap <= 0) return;
    dst[0] = 0;
    CFStringRef k = CFStringCreateWithCString(NULL, key, kCFStringEncodingUTF8);
    if (k == NULL) return;
    CFTypeRef v = CFDictionaryGetValue(dict, k);
    if (v != NULL && CFGetTypeID(v) == CFStringGetTypeID()) CFStringGetCString((CFStringRef)v, dst, cap, kCFStringEncodingUTF8);
    CFRelease(k);
}

/* The title and artist from the file's info dictionary (ID3, the iTunes atoms, RIFF INFO). Empty strings when absent. */
SA_API int sa_decode_tags(const char* path, char* title, int title_cap, char* artist, int artist_cap)
{
    if (title != NULL && title_cap > 0) title[0] = 0;
    if (artist != NULL && artist_cap > 0) artist[0] = 0;
    if (path == NULL) return SA_E_BAD_ARG;
    CFURLRef url = dec_url(path);
    if (url == NULL) return SA_E_DECODE;
    AudioFileID af = NULL;
    OSStatus st = AudioFileOpenURL(url, kAudioFileReadPermission, 0, &af);
    CFRelease(url);
    if (st != noErr || af == NULL) return SA_E_DECODE;
    CFDictionaryRef dict = NULL;
    UInt32 size = sizeof dict;
    st = AudioFileGetProperty(af, kAudioFilePropertyInfoDictionary, &size, &dict);
    if (st == noErr && dict != NULL) {
        dec_copy_cf(dict, "title", title, title_cap);
        dec_copy_cf(dict, "artist", artist, artist_cap);
        CFRelease(dict);
    }
    AudioFileClose(af);
    return SA_OK;
}

/* ---- macOS encoding: ExtAudioFile writes AAC into an .m4a (MPEG-4) file. The encoder's priming is recorded in the file,
 * so players trim it. */

typedef struct sa_encoder { ExtAudioFileRef file; int channels; } sa_encoder;

SA_API int sa_encode_available(void) { return 1; }

SA_API int sa_encode_m4a_open(const char* path, int rate, int channels, int bitrate, void** out, char* err, int err_cap)
{
    if (path == NULL || out == NULL || rate < 8000 || channels < 1 || channels > 2 || bitrate < 32000) return SA_E_BAD_ARG;
    *out = NULL;
    CFURLRef url = dec_url(path);
    if (url == NULL) { dec_err(err, err_cap, "the file name could not be read"); return SA_E_DECODE; }
    AudioStreamBasicDescription dst;
    memset(&dst, 0, sizeof dst);
    dst.mFormatID = kAudioFormatMPEG4AAC;
    dst.mSampleRate = rate;
    dst.mChannelsPerFrame = (UInt32)channels;
    ExtAudioFileRef file = NULL;
    OSStatus st = ExtAudioFileCreateWithURL(url, kAudioFileM4AType, &dst, NULL, kAudioFileFlags_EraseFile, &file);
    CFRelease(url);
    if (st != noErr || file == NULL) { dec_err_code(err, err_cap, "macOS cannot create the AAC file", (long)st); return SA_E_DECODE; }
    AudioStreamBasicDescription client;
    memset(&client, 0, sizeof client);
    client.mSampleRate = rate;
    client.mFormatID = kAudioFormatLinearPCM;
    client.mFormatFlags = kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked;
    client.mChannelsPerFrame = (UInt32)channels;
    client.mBitsPerChannel = 32;
    client.mBytesPerFrame = 4u * (UInt32)channels;
    client.mFramesPerPacket = 1;
    client.mBytesPerPacket = client.mBytesPerFrame;
    st = ExtAudioFileSetProperty(file, kExtAudioFileProperty_ClientDataFormat, sizeof client, &client);
    if (st != noErr) { ExtAudioFileDispose(file); dec_err_code(err, err_cap, "macOS cannot encode this audio as AAC", (long)st); return SA_E_DECODE; }
    AudioConverterRef conv = NULL;
    UInt32 size = sizeof conv;
    if (ExtAudioFileGetProperty(file, kExtAudioFileProperty_AudioConverter, &size, &conv) == noErr && conv != NULL) {
        UInt32 br = (UInt32)bitrate;
        if (AudioConverterSetProperty(conv, kAudioConverterEncodeBitRate, sizeof br, &br) == noErr) {
            CFArrayRef config = NULL; /* the converter's settings changed: ExtAudioFile picks them up */
            ExtAudioFileSetProperty(file, kExtAudioFileProperty_ConverterConfig, sizeof config, &config);
        }
    }
    sa_encoder* e = (sa_encoder*)calloc(1, sizeof *e);
    if (e == NULL) { ExtAudioFileDispose(file); return SA_E_OOM; }
    e->file = file;
    e->channels = channels;
    *out = e;
    return SA_OK;
}

SA_API int sa_encode_write(void* handle, const float* interleaved, int frames, char* err, int err_cap)
{
    sa_encoder* e = (sa_encoder*)handle;
    if (e == NULL || (interleaved == NULL && frames > 0) || frames < 0) return SA_E_BAD_ARG;
    if (frames == 0) return SA_OK;
    AudioBufferList list;
    list.mNumberBuffers = 1;
    list.mBuffers[0].mNumberChannels = (UInt32)e->channels;
    list.mBuffers[0].mDataByteSize = (UInt32)frames * 4u * (UInt32)e->channels;
    list.mBuffers[0].mData = (void*)interleaved;
    OSStatus st = ExtAudioFileWrite(e->file, (UInt32)frames, &list);
    if (st != noErr) { dec_err_code(err, err_cap, "macOS stopped writing the AAC file", (long)st); return SA_E_DECODE; }
    return SA_OK;
}

SA_API int sa_encode_finish(void* handle, char* err, int err_cap)
{
    sa_encoder* e = (sa_encoder*)handle;
    if (e == NULL) return SA_E_BAD_ARG;
    OSStatus st = ExtAudioFileDispose(e->file);
    free(e);
    if (st != noErr) { dec_err_code(err, err_cap, "macOS could not finish the AAC file", (long)st); return SA_E_DECODE; }
    return SA_OK;
}

SA_API void sa_encode_discard(void* handle)
{
    sa_encoder* e = (sa_encoder*)handle;
    if (e == NULL) return;
    ExtAudioFileDispose(e->file);
    free(e);
}

#elif defined(__linux__)
/* ---- Linux: miniaudio's own decoders (WAV, FLAC, MP3). There is no OS decoder; AAC and M4A fall back to ffmpeg. */

typedef struct sa_decoder { ma_decoder dec; int channels; } sa_decoder;

SA_API int sa_decode_available(void) { return 1; }

SA_API int sa_decode_open(const char* path, int* rate, int* channels, int64_t* frames, void** out, char* err, int err_cap)
{
    if (path == NULL || rate == NULL || channels == NULL || frames == NULL || out == NULL) return SA_E_BAD_ARG;
    *out = NULL;
    sa_decoder* d = (sa_decoder*)calloc(1, sizeof *d);
    if (d == NULL) return SA_E_OOM;
    /* Native channels and rate (0, 0); float32 out. Only the built-in WAV, FLAC and MP3 decoders exist in this build. */
    ma_decoder_config cfg = ma_decoder_config_init(ma_format_f32, 0, 0);
    ma_result r = ma_decoder_init_file(path, &cfg, &d->dec);
    if (r != MA_SUCCESS) {
        free(d);
        dec_err(err, err_cap, "this file is not a WAV, FLAC or MP3 file");
        return SA_E_DECODE;
    }
    ma_format format; ma_uint32 ch = 0, sr = 0;
    if (ma_decoder_get_data_format(&d->dec, &format, &ch, &sr, NULL, 0) != MA_SUCCESS || ch < 1 || sr < 1) {
        ma_decoder_uninit(&d->dec);
        free(d);
        dec_err(err, err_cap, "the format of this file could not be read");
        return SA_E_DECODE;
    }
    if (ch > 2) {
        ma_decoder_uninit(&d->dec);
        free(d);
        dec_err(err, err_cap, "more than two channels");
        return SA_E_DECODE;
    }
    d->channels = (int)ch;
    *rate = (int)sr;
    *channels = (int)ch;
    *frames = -1;   /* an MP3's length is only known by scanning it; the reader does not need it */
    *out = d;
    return SA_OK;
}

SA_API int sa_decode_read(void* handle, float* out, int max_frames, char* err, int err_cap)
{
    sa_decoder* d = (sa_decoder*)handle;
    if (d == NULL || out == NULL || max_frames < 0) return SA_E_BAD_ARG;
    if (max_frames == 0) return 0;
    ma_uint64 got = 0;
    ma_result r = ma_decoder_read_pcm_frames(&d->dec, out, (ma_uint64)max_frames, &got);
    if (r != MA_SUCCESS && r != MA_AT_END) {
        dec_err(err, err_cap, "the file ended unexpectedly or is damaged");
        return SA_E_DECODE;
    }
    return (int)got;
}

SA_API void sa_decode_close(void* handle)
{
    sa_decoder* d = (sa_decoder*)handle;
    if (d == NULL) return;
    ma_decoder_uninit(&d->dec);
    free(d);
}

/* miniaudio does not read tags; the managed side parses ID3 and FLAC comments (Core's EmbeddedTags). */
SA_API int sa_decode_tags(const char* path, char* title, int title_cap, char* artist, int artist_cap)
{
    (void)path;
    if (title != NULL && title_cap > 0) title[0] = 0;
    if (artist != NULL && artist_cap > 0) artist[0] = 0;
    return SA_OK;
}

/* Linux has no operating system AAC encoder; exports there are WAV (or MP3 through the user's ffmpeg). */
SA_API int sa_encode_available(void) { return 0; }
SA_API int sa_encode_m4a_open(const char* path, int rate, int channels, int bitrate, void** out, char* err, int err_cap)
{
    (void)path; (void)rate; (void)channels; (void)bitrate; if (out) *out = NULL;
    dec_err(err, err_cap, "Linux has no built-in AAC encoder");
    return SA_E_DECODE;
}
SA_API int sa_encode_write(void* h, const float* x, int n, char* err, int cap) { (void)h; (void)x; (void)n; (void)err; (void)cap; return SA_E_DECODE; }
SA_API int sa_encode_finish(void* h, char* err, int cap) { (void)h; (void)err; (void)cap; return SA_E_DECODE; }
SA_API void sa_encode_discard(void* h) { (void)h; }

#elif defined(_WIN32)
/* ---- Windows: Media Foundation's source reader (MP3, AAC and M4A, WAV, FLAC, WMA; whatever the OS has codecs for). Its
 * functions are looked up at run time, so the library still loads on a Windows N edition that has no Media Foundation. */

#define COBJMACROS
#include <objbase.h>
#include <initguid.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <propsys.h>
#include <propkey.h>
#include <propvarutil.h>

typedef HRESULT (WINAPI *mf_startup_fn)(ULONG, DWORD);
typedef HRESULT (WINAPI *mf_shutdown_fn)(void);
typedef HRESULT (WINAPI *mf_create_type_fn)(IMFMediaType**);
typedef HRESULT (WINAPI *mf_create_reader_fn)(LPCWSTR, IMFAttributes*, IMFSourceReader**);
typedef HRESULT (WINAPI *mf_create_writer_fn)(LPCWSTR, IMFByteStream*, IMFAttributes*, IMFSinkWriter**);
typedef HRESULT (WINAPI *mf_create_attributes_fn)(IMFAttributes**, UINT32);
typedef HRESULT (WINAPI *mf_create_sample_fn)(IMFSample**);
typedef HRESULT (WINAPI *mf_create_memory_buffer_fn)(DWORD, IMFMediaBuffer**);

static struct {
    int tried, ok;
    mf_startup_fn startup;
    mf_shutdown_fn shutdown;
    mf_create_type_fn create_type;
    mf_create_reader_fn create_reader;
    mf_create_writer_fn create_writer;            /* the encoder's; may be missing without the decoder caring */
    mf_create_attributes_fn create_attributes;
    mf_create_sample_fn create_sample;
    mf_create_memory_buffer_fn create_memory_buffer;
} g_mf;

static int mf_load(void)
{
    if (g_mf.tried) return g_mf.ok;
    g_mf.tried = 1;
    HMODULE plat = LoadLibraryW(L"mfplat.dll");
    HMODULE rw = LoadLibraryW(L"mfreadwrite.dll");
    if (plat == NULL || rw == NULL) return 0;
    g_mf.startup = (mf_startup_fn)(void*)GetProcAddress(plat, "MFStartup");
    g_mf.shutdown = (mf_shutdown_fn)(void*)GetProcAddress(plat, "MFShutdown");
    g_mf.create_type = (mf_create_type_fn)(void*)GetProcAddress(plat, "MFCreateMediaType");
    g_mf.create_reader = (mf_create_reader_fn)(void*)GetProcAddress(rw, "MFCreateSourceReaderFromURL");
    g_mf.create_writer = (mf_create_writer_fn)(void*)GetProcAddress(rw, "MFCreateSinkWriterFromURL");
    g_mf.create_attributes = (mf_create_attributes_fn)(void*)GetProcAddress(plat, "MFCreateAttributes");
    g_mf.create_sample = (mf_create_sample_fn)(void*)GetProcAddress(plat, "MFCreateSample");
    g_mf.create_memory_buffer = (mf_create_memory_buffer_fn)(void*)GetProcAddress(plat, "MFCreateMemoryBuffer");
    g_mf.ok = g_mf.startup && g_mf.shutdown && g_mf.create_type && g_mf.create_reader;
    return g_mf.ok;
}

typedef struct sa_decoder {
    IMFSourceReader* reader;
    int channels, rate;
    int started, com;
    float* pending;          /* decoded frames not yet handed out */
    size_t pending_frames, pending_pos, pending_cap;
    int ended;
} sa_decoder;

SA_API int sa_decode_available(void) { return mf_load(); }

static int wide_path(const char* utf8, wchar_t** out)
{
    int n = MultiByteToWideChar(CP_UTF8, 0, utf8, -1, NULL, 0);
    if (n <= 0) return 0;
    wchar_t* w = (wchar_t*)malloc((size_t)n * sizeof(wchar_t));
    if (w == NULL) return 0;
    MultiByteToWideChar(CP_UTF8, 0, utf8, -1, w, n);
    *out = w;
    return 1;
}

static void win_close(sa_decoder* d)
{
    if (d == NULL) return;
    if (d->reader != NULL) IMFSourceReader_Release(d->reader);
    if (d->started) g_mf.shutdown();
    if (d->com) CoUninitialize();
    free(d->pending);
    free(d);
}

SA_API int sa_decode_open(const char* path, int* rate, int* channels, int64_t* frames, void** out, char* err, int err_cap)
{
    if (path == NULL || rate == NULL || channels == NULL || frames == NULL || out == NULL) return SA_E_BAD_ARG;
    *out = NULL;
    if (!mf_load()) { dec_err(err, err_cap, "Windows Media Foundation is not installed"); return SA_E_DECODE; }
    wchar_t* wpath = NULL;
    if (!wide_path(path, &wpath)) { dec_err(err, err_cap, "the file name could not be read"); return SA_E_DECODE; }
    sa_decoder* d = (sa_decoder*)calloc(1, sizeof *d);
    if (d == NULL) { free(wpath); return SA_E_OOM; }
    HRESULT hr = CoInitializeEx(NULL, COINIT_MULTITHREADED);
    d->com = SUCCEEDED(hr);   /* RPC_E_CHANGED_MODE: the thread already has COM in another mode; use it as it is */
    hr = g_mf.startup(MF_VERSION, MFSTARTUP_LITE);
    if (FAILED(hr)) { free(wpath); win_close(d); dec_err_code(err, err_cap, "Media Foundation did not start", (long)hr); return SA_E_DECODE; }
    d->started = 1;
    hr = g_mf.create_reader(wpath, NULL, &d->reader);
    free(wpath);
    if (FAILED(hr) || d->reader == NULL) {
        win_close(d);
        dec_err_code(err, err_cap, "Windows cannot open this file", (long)hr);
        return SA_E_DECODE;
    }
    IMFSourceReader_SetStreamSelection(d->reader, (DWORD)MF_SOURCE_READER_ALL_STREAMS, FALSE);
    IMFSourceReader_SetStreamSelection(d->reader, (DWORD)MF_SOURCE_READER_FIRST_AUDIO_STREAM, TRUE);
    IMFMediaType* want = NULL;
    hr = g_mf.create_type(&want);
    if (SUCCEEDED(hr)) {
        IMFMediaType_SetGUID(want, &MF_MT_MAJOR_TYPE, &MFMediaType_Audio);
        IMFMediaType_SetGUID(want, &MF_MT_SUBTYPE, &MFAudioFormat_Float);
        hr = IMFSourceReader_SetCurrentMediaType(d->reader, (DWORD)MF_SOURCE_READER_FIRST_AUDIO_STREAM, NULL, want);
        IMFMediaType_Release(want);
    }
    if (FAILED(hr)) {
        win_close(d);
        dec_err_code(err, err_cap, "Windows has no decoder for this file", (long)hr);
        return SA_E_DECODE;
    }
    IMFMediaType* got = NULL;
    hr = IMFSourceReader_GetCurrentMediaType(d->reader, (DWORD)MF_SOURCE_READER_FIRST_AUDIO_STREAM, &got);
    UINT32 ch = 0, sr = 0;
    if (SUCCEEDED(hr)) {
        IMFMediaType_GetUINT32(got, &MF_MT_AUDIO_NUM_CHANNELS, &ch);
        IMFMediaType_GetUINT32(got, &MF_MT_AUDIO_SAMPLES_PER_SECOND, &sr);
        IMFMediaType_Release(got);
    }
    if (ch < 1 || sr < 1) { win_close(d); dec_err(err, err_cap, "the format of this file could not be read"); return SA_E_DECODE; }
    if (ch > 2) { win_close(d); dec_err(err, err_cap, "more than two channels"); return SA_E_DECODE; }
    d->channels = (int)ch;
    d->rate = (int)sr;
    *rate = d->rate;
    *channels = d->channels;
    *frames = -1;
    *out = d;
    return SA_OK;
}

/* Fetches the next decoded sample into d->pending. Returns 1 when there is data, 0 at the end, a negative SA_E_* on error. */
static int win_fill(sa_decoder* d, char* err, int err_cap)
{
    while (!d->ended) {
        DWORD flags = 0;
        IMFSample* sample = NULL;
        HRESULT hr = IMFSourceReader_ReadSample(d->reader, (DWORD)MF_SOURCE_READER_FIRST_AUDIO_STREAM, 0, NULL, &flags, NULL, &sample);
        if (FAILED(hr)) { dec_err_code(err, err_cap, "Windows stopped reading the file", (long)hr); return SA_E_DECODE; }
        if (flags & MF_SOURCE_READERF_ENDOFSTREAM) d->ended = 1;
        if (flags & MF_SOURCE_READERF_ERROR) { if (sample) IMFSample_Release(sample); dec_err(err, err_cap, "Windows stopped reading the file"); return SA_E_DECODE; }
        if (sample == NULL) continue;
        IMFMediaBuffer* buf = NULL;
        hr = IMFSample_ConvertToContiguousBuffer(sample, &buf);
        if (SUCCEEDED(hr)) {
            BYTE* data = NULL; DWORD len = 0;
            hr = IMFMediaBuffer_Lock(buf, &data, NULL, &len);
            if (SUCCEEDED(hr)) {
                size_t frames = (size_t)len / ((size_t)d->channels * sizeof(float));
                if (frames > d->pending_cap) {
                    float* bigger = (float*)realloc(d->pending, frames * (size_t)d->channels * sizeof(float));
                    if (bigger == NULL) { IMFMediaBuffer_Unlock(buf); IMFMediaBuffer_Release(buf); IMFSample_Release(sample); return SA_E_OOM; }
                    d->pending = bigger;
                    d->pending_cap = frames;
                }
                memcpy(d->pending, data, frames * (size_t)d->channels * sizeof(float));
                d->pending_frames = frames;
                d->pending_pos = 0;
                IMFMediaBuffer_Unlock(buf);
            }
            IMFMediaBuffer_Release(buf);
        }
        IMFSample_Release(sample);
        if (d->pending_frames > 0) return 1;
    }
    return 0;
}

SA_API int sa_decode_read(void* handle, float* out, int max_frames, char* err, int err_cap)
{
    sa_decoder* d = (sa_decoder*)handle;
    if (d == NULL || out == NULL || max_frames < 0) return SA_E_BAD_ARG;
    int done = 0;
    while (done < max_frames) {
        if (d->pending_pos >= d->pending_frames) {
            d->pending_frames = d->pending_pos = 0;
            int r = win_fill(d, err, err_cap);
            if (r < 0) return r;
            if (r == 0) break;
        }
        size_t avail = d->pending_frames - d->pending_pos;
        size_t take = avail < (size_t)(max_frames - done) ? avail : (size_t)(max_frames - done);
        memcpy(out + (size_t)done * (size_t)d->channels, d->pending + d->pending_pos * (size_t)d->channels, take * (size_t)d->channels * sizeof(float));
        d->pending_pos += take;
        done += (int)take;
    }
    return done;
}

SA_API void sa_decode_close(void* handle) { win_close((sa_decoder*)handle); }

static void win_copy_prop(IPropertyStore* store, const PROPERTYKEY* key, char* dst, int cap)
{
    if (dst == NULL || cap <= 0) return;
    dst[0] = 0;
    PROPVARIANT pv;
    PropVariantInit(&pv);
    if (SUCCEEDED(IPropertyStore_GetValue(store, key, &pv))) {
        if (pv.vt == VT_LPWSTR && pv.pwszVal != NULL) {
            WideCharToMultiByte(CP_UTF8, 0, pv.pwszVal, -1, dst, cap, NULL, NULL);
            dst[cap - 1] = 0;
        } else if (pv.vt == (VT_VECTOR | VT_LPWSTR) && pv.calpwstr.cElems > 0 && pv.calpwstr.pElems[0] != NULL) {
            WideCharToMultiByte(CP_UTF8, 0, pv.calpwstr.pElems[0], -1, dst, cap, NULL, NULL);
            dst[cap - 1] = 0;
        }
    }
    PropVariantClear(&pv);
}

/* The title and artist from Media Foundation's property handler for the file. Empty strings when absent. */
SA_API int sa_decode_tags(const char* path, char* title, int title_cap, char* artist, int artist_cap)
{
    if (title != NULL && title_cap > 0) title[0] = 0;
    if (artist != NULL && artist_cap > 0) artist[0] = 0;
    if (path == NULL) return SA_E_BAD_ARG;
    if (!mf_load()) return SA_E_DECODE;
    wchar_t* wpath = NULL;
    if (!wide_path(path, &wpath)) return SA_E_DECODE;
    int com = SUCCEEDED(CoInitializeEx(NULL, COINIT_MULTITHREADED));
    int rc = SA_E_DECODE;
    if (SUCCEEDED(g_mf.startup(MF_VERSION, MFSTARTUP_LITE))) {
        IMFSourceReader* reader = NULL;
        if (SUCCEEDED(g_mf.create_reader(wpath, NULL, &reader)) && reader != NULL) {
            IPropertyStore* store = NULL;
            if (SUCCEEDED(IMFSourceReader_GetServiceForStream(reader, (DWORD)MF_SOURCE_READER_MEDIASOURCE, &MF_PROPERTY_HANDLER_SERVICE, &IID_IPropertyStore, (void**)&store)) && store != NULL) {
                win_copy_prop(store, &PKEY_Title, title, title_cap);
                win_copy_prop(store, &PKEY_Music_Artist, artist, artist_cap);
                IPropertyStore_Release(store);
                rc = SA_OK;
            }
            IMFSourceReader_Release(reader);
        }
        g_mf.shutdown();
    }
    if (com) CoUninitialize();
    free(wpath);
    return rc;
}

/* ---- Windows encoding: Media Foundation's sink writer, the Microsoft AAC encoder, an MPEG-4 (.m4a) container. That
 * encoder takes 16-bit PCM only and offers 96, 128, 160 or 192 kbps; the float samples are converted here, and the
 * bitrate asked for is rounded down to one of those. */

typedef struct sa_encoder {
    IMFSinkWriter* writer;
    DWORD stream;
    int channels, rate, started, com;
    LONGLONG written;   /* frames handed to the writer, for the samples' times */
    int16_t* pcm;
    size_t pcm_cap;
} sa_encoder;

SA_API int sa_encode_available(void)
{
    return mf_load() && g_mf.create_writer && g_mf.create_attributes && g_mf.create_sample && g_mf.create_memory_buffer;
}

static void win_enc_free(sa_encoder* e)
{
    if (e == NULL) return;
    if (e->writer != NULL) IMFSinkWriter_Release(e->writer);
    if (e->started) g_mf.shutdown();
    if (e->com) CoUninitialize();
    free(e->pcm);
    free(e);
}

SA_API int sa_encode_m4a_open(const char* path, int rate, int channels, int bitrate, void** out, char* err, int err_cap)
{
    if (path == NULL || out == NULL || rate < 8000 || channels < 1 || channels > 2 || bitrate < 32000) return SA_E_BAD_ARG;
    *out = NULL;
    if (!sa_encode_available()) { dec_err(err, err_cap, "Windows Media Foundation is not installed"); return SA_E_DECODE; }
    wchar_t* wpath = NULL;
    if (!wide_path(path, &wpath)) { dec_err(err, err_cap, "the file name could not be read"); return SA_E_DECODE; }
    sa_encoder* e = (sa_encoder*)calloc(1, sizeof *e);
    if (e == NULL) { free(wpath); return SA_E_OOM; }
    e->channels = channels;
    e->rate = rate;
    HRESULT hr = CoInitializeEx(NULL, COINIT_MULTITHREADED);
    e->com = SUCCEEDED(hr);
    hr = g_mf.startup(MF_VERSION, MFSTARTUP_LITE);
    if (FAILED(hr)) { free(wpath); win_enc_free(e); dec_err_code(err, err_cap, "Media Foundation did not start", (long)hr); return SA_E_DECODE; }
    e->started = 1;

    IMFAttributes* attrs = NULL;
    if (SUCCEEDED(g_mf.create_attributes(&attrs, 1))) IMFAttributes_SetGUID(attrs, &MF_TRANSCODE_CONTAINERTYPE, &MFTranscodeContainerType_MPEG4);
    hr = g_mf.create_writer(wpath, NULL, attrs, &e->writer);
    if (attrs != NULL) IMFAttributes_Release(attrs);
    free(wpath);
    if (FAILED(hr) || e->writer == NULL) { win_enc_free(e); dec_err_code(err, err_cap, "Windows cannot create the AAC file", (long)hr); return SA_E_DECODE; }

    UINT32 bytes_per_sec = bitrate >= 192000 ? 24000 : bitrate >= 160000 ? 20000 : bitrate >= 128000 ? 16000 : 12000;
    IMFMediaType* outType = NULL;
    IMFMediaType* inType = NULL;
    hr = g_mf.create_type(&outType);
    if (SUCCEEDED(hr)) {
        IMFMediaType_SetGUID(outType, &MF_MT_MAJOR_TYPE, &MFMediaType_Audio);
        IMFMediaType_SetGUID(outType, &MF_MT_SUBTYPE, &MFAudioFormat_AAC);
        IMFMediaType_SetUINT32(outType, &MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
        IMFMediaType_SetUINT32(outType, &MF_MT_AUDIO_SAMPLES_PER_SECOND, (UINT32)rate);
        IMFMediaType_SetUINT32(outType, &MF_MT_AUDIO_NUM_CHANNELS, (UINT32)channels);
        IMFMediaType_SetUINT32(outType, &MF_MT_AUDIO_AVG_BYTES_PER_SECOND, bytes_per_sec);
        hr = IMFSinkWriter_AddStream(e->writer, outType, &e->stream);
    }
    if (SUCCEEDED(hr)) hr = g_mf.create_type(&inType);
    if (SUCCEEDED(hr)) {
        IMFMediaType_SetGUID(inType, &MF_MT_MAJOR_TYPE, &MFMediaType_Audio);
        IMFMediaType_SetGUID(inType, &MF_MT_SUBTYPE, &MFAudioFormat_PCM);
        IMFMediaType_SetUINT32(inType, &MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
        IMFMediaType_SetUINT32(inType, &MF_MT_AUDIO_SAMPLES_PER_SECOND, (UINT32)rate);
        IMFMediaType_SetUINT32(inType, &MF_MT_AUDIO_NUM_CHANNELS, (UINT32)channels);
        IMFMediaType_SetUINT32(inType, &MF_MT_AUDIO_BLOCK_ALIGNMENT, (UINT32)(2 * channels));
        IMFMediaType_SetUINT32(inType, &MF_MT_AUDIO_AVG_BYTES_PER_SECOND, (UINT32)(2 * channels * rate));
        hr = IMFSinkWriter_SetInputMediaType(e->writer, e->stream, inType, NULL);
    }
    if (outType != NULL) IMFMediaType_Release(outType);
    if (inType != NULL) IMFMediaType_Release(inType);
    if (SUCCEEDED(hr)) hr = IMFSinkWriter_BeginWriting(e->writer);
    if (FAILED(hr)) { win_enc_free(e); dec_err_code(err, err_cap, "Windows has no AAC encoder for this audio", (long)hr); return SA_E_DECODE; }
    *out = e;
    return SA_OK;
}

SA_API int sa_encode_write(void* handle, const float* interleaved, int frames, char* err, int err_cap)
{
    sa_encoder* e = (sa_encoder*)handle;
    if (e == NULL || (interleaved == NULL && frames > 0) || frames < 0) return SA_E_BAD_ARG;
    if (frames == 0) return SA_OK;
    size_t n = (size_t)frames * (size_t)e->channels;
    DWORD bytes = (DWORD)(n * sizeof(int16_t));
    IMFMediaBuffer* buf = NULL;
    HRESULT hr = g_mf.create_memory_buffer(bytes, &buf);
    if (FAILED(hr)) { dec_err_code(err, err_cap, "Windows stopped writing the AAC file", (long)hr); return SA_E_DECODE; }
    BYTE* data = NULL;
    hr = IMFMediaBuffer_Lock(buf, &data, NULL, NULL);
    if (SUCCEEDED(hr)) {
        int16_t* pcm = (int16_t*)data;
        for (size_t i = 0; i < n; i++) {
            float v = interleaved[i];
            if (v > 1.0f) v = 1.0f; else if (v < -1.0f) v = -1.0f;
            pcm[i] = (int16_t)lrintf(v * 32767.0f);
        }
        IMFMediaBuffer_Unlock(buf);
        IMFMediaBuffer_SetCurrentLength(buf, bytes);
    }
    IMFSample* sample = NULL;
    if (SUCCEEDED(hr)) hr = g_mf.create_sample(&sample);
    if (SUCCEEDED(hr)) hr = IMFSample_AddBuffer(sample, buf);
    if (SUCCEEDED(hr)) {
        /* Times in 100 ns units. */
        IMFSample_SetSampleTime(sample, e->written * 10000000LL / e->rate);
        IMFSample_SetSampleDuration(sample, (LONGLONG)frames * 10000000LL / e->rate);
        hr = IMFSinkWriter_WriteSample(e->writer, e->stream, sample);
    }
    if (sample != NULL) IMFSample_Release(sample);
    IMFMediaBuffer_Release(buf);
    if (FAILED(hr)) { dec_err_code(err, err_cap, "Windows stopped writing the AAC file", (long)hr); return SA_E_DECODE; }
    e->written += frames;
    return SA_OK;
}

SA_API int sa_encode_finish(void* handle, char* err, int err_cap)
{
    sa_encoder* e = (sa_encoder*)handle;
    if (e == NULL) return SA_E_BAD_ARG;
    HRESULT hr = IMFSinkWriter_Finalize(e->writer);
    win_enc_free(e);
    if (FAILED(hr)) { dec_err_code(err, err_cap, "Windows could not finish the AAC file", (long)hr); return SA_E_DECODE; }
    return SA_OK;
}

SA_API void sa_encode_discard(void* handle) { win_enc_free((sa_encoder*)handle); }

#else
SA_API int sa_decode_available(void) { return 0; }
SA_API int sa_decode_open(const char* path, int* rate, int* channels, int64_t* frames, void** out, char* err, int err_cap)
{
    (void)path; (void)rate; (void)channels; (void)frames; if (out) *out = NULL;
    dec_err(err, err_cap, "this operating system has no built-in decoder");
    return SA_E_DECODE;
}
SA_API int sa_decode_read(void* h, float* out, int n, char* err, int cap) { (void)h; (void)out; (void)n; (void)err; (void)cap; return SA_E_DECODE; }
SA_API void sa_decode_close(void* h) { (void)h; }
SA_API int sa_decode_tags(const char* p, char* t, int tc, char* a, int ac) { (void)p; (void)t; (void)tc; (void)a; (void)ac; return SA_E_DECODE; }
SA_API int sa_encode_available(void) { return 0; }
SA_API int sa_encode_m4a_open(const char* path, int rate, int channels, int bitrate, void** out, char* err, int err_cap)
{
    (void)path; (void)rate; (void)channels; (void)bitrate; if (out) *out = NULL;
    dec_err(err, err_cap, "this operating system has no built-in AAC encoder");
    return SA_E_DECODE;
}
SA_API int sa_encode_write(void* h, const float* x, int n, char* err, int cap) { (void)h; (void)x; (void)n; (void)err; (void)cap; return SA_E_DECODE; }
SA_API int sa_encode_finish(void* h, char* err, int cap) { (void)h; (void)err; (void)cap; return SA_E_DECODE; }
SA_API void sa_encode_discard(void* h) { (void)h; }
#endif
