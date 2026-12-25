// libstemcaller: who is on the other end of a loopback TCP connection, and is its running code who it should be.
// Flat C ABI (cl_*), used only by StemSplitter.Platform's MacCallerNative. docs/local-api.md, "Who may call", is the rule
// this serves; the decisions (which requirement, which openings are refused) are in MacCallerCheck.cs, not here.
//
// Nothing here trusts what the caller says. Every function returns a failure when it can't be sure.
#include <CoreFoundation/CoreFoundation.h>
#include <Security/Security.h>
#include <arpa/inet.h>
#include <errno.h>
#include <libproc.h>
#include <mach/mach.h>
#include <netinet/in.h>
#include <stdlib.h>
#include <string.h>
#include <sys/proc_info.h>
#include <unistd.h>

#define CL_ABI 1
#define EXPORT __attribute__((visibility("default")))

// What lets code in that Apple's checks would otherwise keep out (cl_code.openings).
enum {
    CL_OPEN_LIBRARIES = 1,  // com.apple.security.cs.disable-library-validation
    CL_OPEN_DYLD = 2,       // com.apple.security.cs.allow-dyld-environment-variables
    CL_OPEN_DEBUG = 4,      // com.apple.security.get-task-allow
    CL_OPEN_PAGES = 8,      // com.apple.security.cs.disable-executable-page-protection
    CL_OPEN_UNREADABLE = 1 << 30,
};

typedef struct {
    int32_t status;        // OSStatus of the check against the requirement; 0 is valid
    uint32_t flags;        // the signature's flags (kSecCodeSignatureRuntime = 0x10000)
    uint32_t running;      // the running process's status word (kSecCodeStatusDebugged = 0x10000000)
    uint32_t openings;     // CL_OPEN_*
} cl_code;

EXPORT int cl_abi_version(void) { return CL_ABI; }
EXPORT int cl_code_size(void) { return (int)sizeof(cl_code); }

static int is_loopback(const struct in_sockinfo *in) {
    return (in->insi_vflag & INI_IPV4)
        && in->insi_laddr.ina_46.i46a_addr4.s_addr == htonl(INADDR_LOOPBACK)
        && in->insi_faddr.ina_46.i46a_addr4.s_addr == htonl(INADDR_LOOPBACK);
}

static int holds(pid_t pid, uint16_t local, uint16_t remote) {
    int size = proc_pidinfo(pid, PROC_PIDLISTFDS, 0, NULL, 0);
    if (size <= 0) return 0; // another account's process, or gone
    for (int attempt = 0; attempt < 4; attempt++) {
        size += 32 * (int)PROC_PIDLISTFD_SIZE;
        struct proc_fdinfo *fds = malloc((size_t)size);
        if (!fds) return -1;
        int got = proc_pidinfo(pid, PROC_PIDLISTFDS, 0, fds, size);
        if (got >= size) { free(fds); size *= 2; continue; } // it opened more meanwhile
        int found = 0;
        for (int i = 0; i < got / (int)PROC_PIDLISTFD_SIZE && !found; i++) {
            if (fds[i].proc_fdtype != PROX_FDTYPE_SOCKET) continue;
            struct socket_fdinfo s;
            if (proc_pidfdinfo(pid, fds[i].proc_fd, PROC_PIDFDSOCKETINFO, &s, sizeof s) != (int)sizeof s) continue;
            if (s.psi.soi_kind != SOCKINFO_TCP) continue;
            const struct in_sockinfo *in = &s.psi.soi_proto.pri_tcp.tcpsi_ini;
            found = is_loopback(in) && ntohs((uint16_t)in->insi_lport) == local && ntohs((uint16_t)in->insi_fport) == remote;
        }
        free(fds);
        return found;
    }
    return -1;
}

// The processes of this account that hold the client's end (local port `client`, remote port `server`, both 127.0.0.1).
// Returns how many there are (at most `capacity` are written), or -1 when the list can't be read.
EXPORT int cl_owners(uint16_t client, uint16_t server, int32_t *pids, int capacity) {
    int count = proc_listpids(PROC_UID_ONLY, getuid(), NULL, 0);
    if (count <= 0) return -1;
    size_t size = (size_t)count + 256 * sizeof(pid_t);
    pid_t *all = malloc(size);
    if (!all) return -1;
    int got = proc_listpids(PROC_UID_ONLY, getuid(), all, (int)size);
    if (got <= 0 || (size_t)got >= size) { free(all); return -1; }
    int owners = 0;
    for (int i = 0; i < got / (int)sizeof(pid_t); i++) {
        if (all[i] <= 0) continue;
        int h = holds(all[i], client, server);
        if (h < 0) { free(all); return -1; }
        if (!h) continue;
        if (owners < capacity) pids[owners] = all[i];
        owners++;
    }
    free(all);
    return owners;
}

// The process's audit token: eight words that name this process and this program, and are never used again (a reused
// process id, or the same process running another program, gives another token). 0 on success.
EXPORT int cl_token(int32_t pid, uint32_t token[8]) {
    mach_port_t task = MACH_PORT_NULL;
    if (task_name_for_pid(mach_task_self(), pid, &task) != KERN_SUCCESS) return -1;
    audit_token_t t;
    mach_msg_type_number_t n = TASK_AUDIT_TOKEN_COUNT;
    kern_return_t kr = task_info(task, TASK_AUDIT_TOKEN, (task_info_t)&t, &n);
    mach_port_deallocate(mach_task_self(), task);
    if (kr != KERN_SUCCESS) return -1;
    memcpy(token, t.val, sizeof t.val);
    return 0;
}

static uint32_t number(CFDictionaryRef info, CFStringRef key) {
    CFTypeRef v = CFDictionaryGetValue(info, key);
    int64_t n = 0;
    if (v && CFGetTypeID(v) == CFNumberGetTypeID()) CFNumberGetValue(v, kCFNumberSInt64Type, &n);
    return (uint32_t)n;
}

// An entitlement counts unless it is there and plainly false.
static uint32_t opening(CFDictionaryRef ents, CFStringRef key, uint32_t bit) {
    CFTypeRef v = CFDictionaryGetValue(ents, key);
    return v && v != kCFBooleanFalse ? bit : 0;
}

// Checks the running process named by `token` against `requirement` (the code requirement language), and reads what its
// signature allows. Returns 0 when `out` was filled in; `out->status` then says whether the check passed.
EXPORT int cl_check(const uint32_t token[8], const char *requirement, cl_code *out) {
    memset(out, 0, sizeof *out);
    out->status = errSecCSInternalError;
    out->openings = CL_OPEN_UNREADABLE;
    int result = -1;
    CFStringRef text = CFStringCreateWithCString(NULL, requirement, kCFStringEncodingUTF8);
    CFDataRef audit = CFDataCreate(NULL, (const UInt8 *)token, 8 * sizeof(uint32_t));
    CFDictionaryRef guest = NULL, info = NULL;
    SecRequirementRef req = NULL;
    SecCodeRef code = NULL;
    if (!text || !audit) goto done;
    if (SecRequirementCreateWithString(text, kSecCSDefaultFlags, &req) != errSecSuccess) goto done;
    guest = CFDictionaryCreate(NULL, (const void **)&kSecGuestAttributeAudit, (const void **)&audit, 1,
                               &kCFTypeDictionaryKeyCallBacks, &kCFTypeDictionaryValueCallBacks);
    if (!guest) goto done;
    out->status = SecCodeCopyGuestWithAttributes(NULL, guest, kSecCSDefaultFlags, &code);
    if (out->status != errSecSuccess) { result = 0; goto done; }
    out->status = SecCodeCheckValidity(code, kSecCSDefaultFlags, req);
    result = 0;
    if (out->status != errSecSuccess) goto done;

    OSStatus read = SecCodeCopySigningInformation(code, kSecCSSigningInformation | kSecCSRequirementInformation | kSecCSDynamicInformation, &info);
    if (read != errSecSuccess || !info) { out->status = read ? read : errSecCSInternalError; goto done; }
    out->flags = number(info, kSecCodeInfoFlags);
    out->running = number(info, kSecCodeInfoStatus);
    CFTypeRef blob = CFDictionaryGetValue(info, kSecCodeInfoEntitlements);
    CFTypeRef ents = CFDictionaryGetValue(info, kSecCodeInfoEntitlementsDict);
    if (ents && CFGetTypeID(ents) == CFDictionaryGetTypeID())
        out->openings = opening(ents, CFSTR("com.apple.security.cs.disable-library-validation"), CL_OPEN_LIBRARIES)
            | opening(ents, CFSTR("com.apple.security.cs.allow-dyld-environment-variables"), CL_OPEN_DYLD)
            | opening(ents, CFSTR("com.apple.security.get-task-allow"), CL_OPEN_DEBUG)
            | opening(ents, CFSTR("com.apple.security.cs.disable-executable-page-protection"), CL_OPEN_PAGES);
    else if (!ents && !blob) out->openings = 0; // signed with no entitlements at all
done:
    if (info) CFRelease(info);
    if (code) CFRelease(code);
    if (guest) CFRelease(guest);
    if (req) CFRelease(req);
    if (audit) CFRelease(audit);
    if (text) CFRelease(text);
    return result;
}
