// Starts the Meru server (.NET) inside Android: launcher <server folder> <app.dll> [arguments]
// Android marks heap pointers with a tag in their top byte, and the .NET host turns a pointer into text and back, which loses it
// and crashes. The tag is turned off before the runtime loads.
#include <dlfcn.h>
#include <malloc.h>
#include <stdio.h>
#include <sys/prctl.h>
#include <signal.h>
#include <unistd.h>

typedef int (*hostfxr_main_startupinfo)(int, const char **, const char *, const char *, const char *);

int main(int argc, char **argv) {
    if (argc < 3) return 64;
    mallopt(M_BIONIC_SET_HEAP_TAGGING_LEVEL, M_HEAP_TAGGING_LEVEL_NONE);
    // The server ends with the game: never left running in the background.
    prctl(PR_SET_PDEATHSIG, SIGKILL);
    static char fxr[4096], app[4096], host[4096];
    snprintf(fxr, sizeof fxr, "%s/libhostfxr.so", argv[1]);
    snprintf(app, sizeof app, "%s/%s", argv[1], argv[2]);
    snprintf(host, sizeof host, "%s/Meru", argv[1]);
    void *lib = dlopen(fxr, RTLD_NOW);
    if (!lib) { fprintf(stderr, "%s\n", dlerror()); return 65; }
    hostfxr_main_startupinfo run = (hostfxr_main_startupinfo)dlsym(lib, "hostfxr_main_startupinfo");
    if (!run) { fprintf(stderr, "%s\n", dlerror()); return 66; }
    argv[2] = host;
    return run(argc - 2, (const char **)argv + 2, host, argv[1], app);
}
