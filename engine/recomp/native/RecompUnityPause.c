// Unity ports only (copied with the other top-level files of recomp/native; the Unreal
// shim does not build it): UnityPause, which UnityFramework keeps to itself, under a
// name RecompLicense.m can find with dlsym.
//
// Pausing before the engine has started crashes (AudioManager::SetApplicationPause on a null
// manager): on Unity 2021.3 the trampoline starts Unity one run-loop turn after the app becomes
// active, after the license gate has already asked for a pause. So a request made too early is
// kept and applied once RecompUnityReady (appended to UnityAppController.mm by the engine) says
// the player runs. Only the last request counts.
#include <dispatch/dispatch.h>
#include <dlfcn.h>
#include <stdio.h>

void UnityPause(int pause);

static int gWanted = -1;     // pending request, -1 = none
static int gWaiting = 0;     // a retry is scheduled

static int UnityReady(void) {
    static int (*ready)(void);
    static int looked;
    if (!looked) { looked = 1; ready = (int (*)(void))dlsym(RTLD_DEFAULT, "RecompUnityReady"); }
    return ready ? ready() : 1;   // trampolines without the hook: as before
}

static void Apply(void *ctx) {
    (void)ctx;
    gWaiting = 0;
    if (gWanted < 0) return;
    if (!UnityReady()) {
        gWaiting = 1;
        dispatch_after_f(dispatch_time(DISPATCH_TIME_NOW, NSEC_PER_SEC / 4), dispatch_get_main_queue(), NULL, Apply);
        return;
    }
    int pause = gWanted;
    gWanted = -1;
    printf("[recomp] UnityPause(%d)\n", pause);
    UnityPause(pause);
}

__attribute__((used, visibility("default"))) void RecompUnityPause(int pause) {
    gWanted = pause;
    if (gWaiting) return;
    if (!UnityReady()) printf("[recomp] Unity not started yet: pause(%d) waits for it\n", pause);
    Apply(NULL);
}
