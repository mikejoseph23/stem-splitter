// tapctl: inspects and cleans up process taps from outside the process that made them. Needs no permission.
//
//   tapctl list               public taps (id, name, mute, exclusive, processes) and the default output device
//   tapctl reap [prefix]      destroys every public tap whose name starts with prefix (default "StemCaptureProbe")
//   tapctl defout             prints the default output device's name
//
// Found in M15: a public tap outlives a SIGKILLed creator with its mute still applied, and a global tap that excluded
// the dead process then mutes everything. Any process can destroy it with AudioHardwareDestroyProcessTap.

#import <Foundation/Foundation.h>
#import <CoreAudio/CoreAudio.h>
#import <CoreAudio/CATapDescription.h>
#import <CoreAudio/AudioHardwareTapping.h>
#include <string.h>

static NSArray<NSNumber*>* taps(void)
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

static CATapDescription* describe(AudioObjectID tap)
{
    AudioObjectPropertyAddress a = { kAudioTapPropertyDescription, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };
    CFTypeRef ref = NULL;
    UInt32 size = sizeof(ref);
    if (AudioObjectGetPropertyData(tap, &a, 0, NULL, &size, &ref) != noErr || ref == NULL) return nil;
    return (__bridge_transfer CATapDescription*)ref;
}

static NSString* default_output(void)
{
    AudioObjectPropertyAddress a = { kAudioHardwarePropertyDefaultOutputDevice, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };
    AudioObjectID dev = 0;
    UInt32 size = sizeof(dev);
    AudioObjectGetPropertyData(kAudioObjectSystemObject, &a, 0, NULL, &size, &dev);
    a.mSelector = kAudioObjectPropertyName;
    CFStringRef name = NULL;
    size = sizeof(name);
    if (AudioObjectGetPropertyData(dev, &a, 0, NULL, &size, &name) != noErr || name == NULL) return @"?";
    return (__bridge_transfer NSString*)name;
}

int main(int argc, char** argv)
{
    @autoreleasepool {
        const char* cmd = argc > 1 ? argv[1] : "list";
        if (strcmp(cmd, "defout") == 0) { printf("%s\n", default_output().UTF8String); return 0; }
        NSString* prefix = argc > 2 ? @(argv[2]) : @"StemCaptureProbe";
        int reap = strcmp(cmd, "reap") == 0;
        NSArray* list = taps();
        printf("%lu public taps; default output %s\n", (unsigned long)list.count, default_output().UTF8String);
        for (NSNumber* n in list) {
            AudioObjectID t = n.unsignedIntValue;
            CATapDescription* d = describe(t);
            printf("tap %u name=\"%s\" mute=%ld exclusive=%d processes=%lu\n", t, d.name.UTF8String, (long)d.muteBehavior,
                   d.exclusive, (unsigned long)d.processes.count);
            if (reap && [d.name hasPrefix:prefix]) printf("  destroy -> %d\n", (int)AudioHardwareDestroyProcessTap(t));
        }
        return 0;
    }
}
