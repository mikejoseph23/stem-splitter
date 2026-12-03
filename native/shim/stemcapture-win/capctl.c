/* capctl: a small command-line probe over stemcapturewin.dll, for looking at Windows loopback capture by hand.
 *
 *   capctl sessions                      every audio session on every active output: pid, state, peak
 *   capctl capture <pid> <seconds>       process loopback of that process tree; prints a line per second
 *   capctl system <seconds>              everything but this process (process loopback, exclude)
 *   capctl mute <pid> <0|1>              the Volume Mixer mute of that process's sessions
 *   capctl mutetest <pid> <seconds>      capture for N s, mute the process halfway, unmute at the end: does the capture go silent?
 *   capctl ducktest <pid> <s> <level>    the same with the session volume set to level (0 to 1) halfway, restored at the end
 *
 * Built next to the DLL by build.ps1; links stemcapturewin.lib. Nothing here plays sound.
 */
#include <windows.h>
#include <stdio.h>
#include <stdlib.h>
#include <stdint.h>
#include <string.h>
#include <math.h>

typedef struct scw_capture scw_capture;
typedef struct scw_stats {
    int64_t callbacks, frames, overrun_frames, now_ns, last_callback_ns, last_nonzero_ns, silent_packets;
    float peak;
    int32_t running;
} scw_stats;
typedef struct scw_session { uint32_t pid; int32_t state; int32_t system_sounds; float peak; } scw_session;

__declspec(dllimport) int scw_abi_version(void);
__declspec(dllimport) scw_capture* scw_open(uint32_t pid, int exclude, int ring_seconds, char* err, int errcap);
__declspec(dllimport) int scw_start(scw_capture* c);
__declspec(dllimport) int scw_stop(scw_capture* c);
__declspec(dllimport) void scw_close(scw_capture* c);
__declspec(dllimport) int scw_read(scw_capture* c, float* out, int max_frames);
__declspec(dllimport) int scw_get_stats(scw_capture* c, scw_stats* s);
__declspec(dllimport) int scw_poll_events(scw_capture* c);
__declspec(dllimport) int scw_list_sessions(scw_session* out, int cap);
__declspec(dllimport) int scw_set_app_mute(uint32_t pid, int mute);
__declspec(dllimport) int scw_app_volume(uint32_t pid, float set, float* previous);

static int run(uint32_t pid, int exclude, int seconds, uint32_t mute_pid, float duck)
{
    float before = -1;
    char err[512];
    scw_capture* c = scw_open(pid, exclude, 8, err, sizeof err);
    if (c == NULL) { printf("open failed: %s\n", err); return 1; }
    if (scw_start(c) != 0) { printf("start failed\n"); scw_close(c); return 1; }
    static float buf[44100 * 2];
    int64_t total = 0;
    for (int s = 0; s < seconds; s++) {
        if (mute_pid != 0 && s == seconds / 2) {
            if (duck >= 0) { int n = scw_app_volume(mute_pid, duck, &before); printf("volume %.4f -> %.4f on %d sessions\n", before, duck, n); }
            else printf("mute -> %d sessions\n", scw_set_app_mute(mute_pid, 1));
        }
        double sum = 0; int64_t got = 0;
        for (int k = 0; k < 10; k++) {
            Sleep(100);
            int n;
            while ((n = scw_read(c, buf, 44100)) > 0) {
                for (int i = 0; i < n * 2; i++) sum += (double)buf[i] * buf[i];
                got += n;
            }
        }
        total += got;
        scw_stats st;
        scw_get_stats(c, &st);
        double rms = got > 0 ? sqrt(sum / (double)(got * 2)) : 0;
        printf("t=%2d frames=%6lld rms=%.3e peak=%.3e callbacks=%lld overrun=%lld silent=%lld nonzero_age_ms=%lld events=%d running=%d\n",
               s + 1, (long long)got, rms, st.peak, (long long)st.callbacks, (long long)st.overrun_frames, (long long)st.silent_packets,
               st.last_nonzero_ns ? (long long)((st.now_ns - st.last_nonzero_ns) / 1000000) : -1LL, scw_poll_events(c), st.running);
        fflush(stdout);
    }
    if (mute_pid != 0 && duck >= 0) printf("volume back to %.4f on %d sessions\n", before, scw_app_volume(mute_pid, before, NULL));
    else if (mute_pid != 0) printf("unmute -> %d sessions\n", scw_set_app_mute(mute_pid, 0));
    scw_stop(c);
    scw_close(c);
    printf("total frames %lld (%.2f s)\n", (long long)total, total / 44100.0);
    return 0;
}

int main(int argc, char** argv)
{
    printf("stemcapturewin abi %d\n", scw_abi_version());
    if (argc >= 2 && strcmp(argv[1], "sessions") == 0) {
        scw_session s[256];
        int n = scw_list_sessions(s, 256);
        if (n < 0) { printf("sessions failed: %d\n", n); return 1; }
        for (int i = 0; i < n; i++)
            printf("pid=%u state=%d system=%d peak=%.4f\n", s[i].pid, s[i].state, s[i].system_sounds, s[i].peak);
        return 0;
    }
    if (argc >= 4 && strcmp(argv[1], "capture") == 0) return run((uint32_t)atoi(argv[2]), 0, atoi(argv[3]), 0, -1);
    if (argc >= 3 && strcmp(argv[1], "system") == 0) return run(GetCurrentProcessId(), 1, atoi(argv[2]), 0, -1);
    if (argc >= 4 && strcmp(argv[1], "mute") == 0) { printf("%d sessions\n", scw_set_app_mute((uint32_t)atoi(argv[2]), atoi(argv[3]))); return 0; }
    if (argc >= 4 && strcmp(argv[1], "mutetest") == 0) return run((uint32_t)atoi(argv[2]), 0, atoi(argv[3]), (uint32_t)atoi(argv[2]), -1);
    if (argc >= 5 && strcmp(argv[1], "ducktest") == 0) return run((uint32_t)atoi(argv[2]), 0, atoi(argv[3]), (uint32_t)atoi(argv[2]), (float)atof(argv[4]));
    printf("usage: capctl sessions | capture <pid> <s> | system <s> | mute <pid> <0|1> | mutetest <pid> <s> | ducktest <pid> <s> <level>\n");
    return 2;
}
