// A test source with a bundle id (net.iadev.stem-splitter.tone-source): plays a steady sine on the default output for a
// while and exits. Used for the quit-and-restart and restore-by-bundle-id checks, which need a source that has a bundle
// id (afplay has none). Needs no permission.
//
//   open -n "Tone Source.app" --args <freq Hz> <dBFS> <seconds>

#include <AudioToolbox/AudioToolbox.h>
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <unistd.h>

static double g_phase, g_step;
static float g_amp;

static OSStatus render(void* ctx, AudioUnitRenderActionFlags* flags, const AudioTimeStamp* ts, UInt32 bus, UInt32 frames, AudioBufferList* io)
{
    (void)ctx; (void)flags; (void)ts; (void)bus;
    float* out = (float*)io->mBuffers[0].mData;
    for (UInt32 i = 0; i < frames; i++) {
        float v = g_amp * (float)sin(g_phase);
        g_phase += g_step;
        if (g_phase > 2 * M_PI) g_phase -= 2 * M_PI;
        out[2 * i] = v;
        out[2 * i + 1] = v;
    }
    return noErr;
}

int main(int argc, char** argv)
{
    double freq = argc > 1 ? atof(argv[1]) : 440;
    double db = argc > 2 ? atof(argv[2]) : -20;
    double seconds = argc > 3 ? atof(argv[3]) : 30;
    double rate = 48000;
    g_amp = (float)pow(10, db / 20);
    g_step = 2 * M_PI * freq / rate;

    AudioComponentDescription cd = { kAudioUnitType_Output, kAudioUnitSubType_DefaultOutput, kAudioUnitManufacturer_Apple, 0, 0 };
    AudioComponentInstance unit;
    if (AudioComponentInstanceNew(AudioComponentFindNext(NULL, &cd), &unit) != noErr) return 1;
    AudioStreamBasicDescription f = { rate, kAudioFormatLinearPCM, kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked, 8, 1, 8, 2, 32, 0 };
    AudioUnitSetProperty(unit, kAudioUnitProperty_StreamFormat, kAudioUnitScope_Input, 0, &f, sizeof(f));
    AURenderCallbackStruct cb = { render, NULL };
    AudioUnitSetProperty(unit, kAudioUnitProperty_SetRenderCallback, kAudioUnitScope_Input, 0, &cb, sizeof(cb));
    if (AudioUnitInitialize(unit) != noErr || AudioOutputUnitStart(unit) != noErr) return 1;
    printf("tone source pid %d: %.0f Hz at %.1f dBFS for %.0f s\n", getpid(), freq, db, seconds);
    fflush(stdout);
    usleep((useconds_t)(seconds * 1e6));
    AudioOutputUnitStop(unit);
    AudioComponentInstanceDispose(unit);
    return 0;
}
