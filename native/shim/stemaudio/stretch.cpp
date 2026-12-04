/* stretch: a C face on Signalsmith Stretch (MIT, vendored unmodified in signalsmith/) for stemaudio.c.
 *
 * One stretcher per engine, on the summed stereo mix after the stem faders. It changes the speed without changing the
 * pitch, and transposes without changing the speed, both at once if asked. Everything here runs on the audio
 * thread except sas_create and sas_destroy: once configured, Signalsmith Stretch allocates nothing while processing
 * (its scratch vectors are sized in configure() and only resized within that capacity).
 *
 * Buffers are interleaved stereo floats, as the rest of the shim uses; the adapters below let the library index them
 * as [channel][frame] without copying.
 */

#include "signalsmith-stretch.h"

#include <new>

#if defined(_WIN32)
#define SAS_API extern "C"
#else
#define SAS_API extern "C" __attribute__((visibility("hidden")))
#endif

namespace {

struct InterleavedIn {
    const float* data;
    int channels;
    struct Channel {
        const float* data;
        int channels;
        int c;
        float operator[](int i) const { return data[(size_t)i * channels + c]; }
    };
    Channel operator[](int c) const { return {data, channels, c}; }
};

struct InterleavedOut {
    float* data;
    int channels;
    struct Channel {
        float* data;
        int channels;
        int c;
        float& operator[](int i) const { return data[(size_t)i * channels + c]; }
    };
    Channel operator[](int c) const { return {data, channels, c}; }
};

}  // namespace

struct sa_stretch {
    // A fixed seed: the library randomises phases only for stretches beyond 2x, but tests should be repeatable anyway.
    signalsmith::stretch::SignalsmithStretch<float> s{1234L};
    int channels = 2;
};

SAS_API sa_stretch* sas_create(int channels, int rate)
{
    try {
        sa_stretch* st = new sa_stretch();
        st->channels = channels;
        // The default preset (120 ms blocks, 30 ms interval) sounds best; split computation spreads each block's work
        // over the interval's callbacks instead of doing it in one, at the cost of one interval of latency (which the
        // clock accounts for).
        st->s.presetDefault(channels, (float)rate, true);
        return st;
    } catch (...) {
        return nullptr;
    }
}

SAS_API void sas_destroy(sa_stretch* st) { delete st; }

SAS_API int sas_input_latency(const sa_stretch* st) { return st->s.inputLatency(); }

SAS_API int sas_output_latency(const sa_stretch* st) { return st->s.outputLatency(); }

/* Input frames sas_output_seek wants at this speed. */
SAS_API int sas_seek_length(const sa_stretch* st, float speed) { return st->s.outputSeekLength(speed); }

/* Pitch shift in semitones (0 is none). Allocates nothing, so it is safe on the audio thread; it applies from the
 * stretcher's next block, and sas_output_seek primes at whatever was set last. */
SAS_API void sas_set_transpose(sa_stretch* st, float semitones) { st->s.setTransposeSemitones(semitones); }

/* Clears the stretcher and starts it at the first of `frames` input frames: the next sas_process output begins exactly
 * there. `frames` should be sas_seek_length(speed); the speed of what follows is inferred from it. */
SAS_API void sas_output_seek(sa_stretch* st, const float* in, int frames)
{
    InterleavedIn input{in, st->channels};
    st->s.outputSeek(input, frames);
}

/* Consumes in_frames, produces out_frames; the ratio is the speed of this block. */
SAS_API void sas_process(sa_stretch* st, const float* in, int in_frames, float* out, int out_frames)
{
    InterleavedIn input{in, st->channels};
    InterleavedOut output{out, st->channels};
    st->s.process(input, in_frames, output, out_frames);
}
