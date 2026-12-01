/* resampler-check: measures 44.1 kHz -> 48 kHz, the conversion Core Audio devices need here (see README.md), with
 * miniaudio's stock linear resampler (low-pass order 0, 4 and 8) and with the windowed sinc resampler stemaudio.c plugs
 * into the devices. For each test tone it resamples 2 s of a full-scale sine, removes the ideal sine at the output rate
 * (least-squares fit), and prints the residual (everything that is not the tone: aliasing, imaging,
 * interpolation error) in dB relative to the tone, plus the tone's gain. Not part of the library or the gate.
 *
 *   clang -std=c11 -O2 -o "$TMPDIR/resampler-check" native/shim/stemaudio/resampler-check.c \
 *     -framework CoreFoundation -framework CoreAudio -framework AudioToolbox && "$TMPDIR/resampler-check"
 */
#include "stemaudio.c"   /* miniaudio plus the sinc resampler the devices use */
#include <stdio.h>

#define IN_RATE 44100
#define OUT_RATE 48000
#define SECONDS 2

static void report(const char* label, double hz, const float* out, ma_uint64 fout);

static void measure(int order, double hz)
{
    ma_linear_resampler_config cfg = ma_linear_resampler_config_init(ma_format_f32, 1, IN_RATE, OUT_RATE);
    cfg.lpfOrder = (ma_uint32)order;
    ma_linear_resampler rs;
    if (ma_linear_resampler_init(&cfg, NULL, &rs) != MA_SUCCESS) { printf("init failed\n"); return; }

    ma_uint64 nin = IN_RATE * SECONDS, nout = (ma_uint64)OUT_RATE * SECONDS + 64;
    float* in = malloc(nin * sizeof(float));
    float* out = calloc(nout, sizeof(float));
    for (ma_uint64 i = 0; i < nin; i++) in[i] = (float)sin(2 * M_PI * hz * (double)i / IN_RATE);
    ma_uint64 fin = nin, fout = nout;
    ma_linear_resampler_process_pcm_frames(&rs, in, &fin, out, &fout);
    char label[32];
    snprintf(label, sizeof(label), "linear order %d", order);
    report(label, hz, out, fout);
    ma_linear_resampler_uninit(&rs, NULL);
    free(in); free(out);
}

static void measure_sinc(double hz)
{
    int nin = IN_RATE * SECONDS, nout = OUT_RATE * SECONDS + 64;
    float* in = malloc((size_t)nin * sizeof(float));
    float* out = calloc((size_t)nout, sizeof(float));
    for (int i = 0; i < nin; i++) in[i] = (float)sin(2 * M_PI * hz * (double)i / IN_RATE);
    int got = sa_test_resample(IN_RATE, OUT_RATE, in, nin, out, nout, 441);
    report("sinc (stemaudio)", hz, out, (ma_uint64)got);
    free(in); free(out);
}

static void report(const char* label, double hz, const float* out, ma_uint64 fout)
{
    /* Fit a*sin + b*cos at hz over the middle of the output, away from the filter's start-up. */
    ma_uint64 a0 = OUT_RATE / 4, a1 = fout - OUT_RATE / 4;
    double ss = 0, cc = 0, sc = 0, ys = 0, yc = 0;
    for (ma_uint64 i = a0; i < a1; i++) {
        double t = 2 * M_PI * hz * (double)i / OUT_RATE, s = sin(t), c = cos(t);
        ss += s * s; cc += c * c; sc += s * c; ys += out[i] * s; yc += out[i] * c;
    }
    double det = ss * cc - sc * sc, a = (ys * cc - yc * sc) / det, b = (yc * ss - ys * sc) / det;
    double sig = 0, res = 0;
    for (ma_uint64 i = a0; i < a1; i++) {
        double t = 2 * M_PI * hz * (double)i / OUT_RATE, fit = a * sin(t) + b * cos(t), r = out[i] - fit;
        sig += fit * fit; res += r * r;
    }
    printf("%-17s %6.0f Hz  gain %+6.2f dB  residual %7.1f dB\n", label, hz, 20 * log10(sqrt(a * a + b * b)), 10 * log10(res / sig));
}

int main(void)
{
    const double tones[] = { 1000, 5000, 10000, 15000, 18000, 20000 };
    for (int order = 0; order <= 8; order += 4)
        for (size_t i = 0; i < sizeof(tones) / sizeof(tones[0]); i++) measure(order, tones[i]);
    for (size_t i = 0; i < sizeof(tones) / sizeof(tones[0]); i++) measure_sinc(tones[i]);
    return 0;
}
